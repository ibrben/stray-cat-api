using StrayCat.Application.SocialImages;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using System.Text;
using Microsoft.Extensions.Options;
using StrayCat.Application.Interfaces;
using StrayCat.Application.Services;
using StrayCat.Application.Settings;
using StrayCat.Infrastructure.Data;
using StrayCat.Domain.Entities;
using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Http;
using Microsoft.OpenApi;
using StrayCat.API;
using StrayCat.API.Middleware;
using StrayCat.API.Workers;
using StrayCat.Application.DTOs;

var builder = WebApplication.CreateBuilder(args);
if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("Frontend__Url")) &&
    Environment.GetEnvironmentVariable("FRONTEND_URL") is { Length: > 0 } legacyFrontend)
    builder.Configuration["Frontend:Url"] = legacyFrontend;


// Add services to the container.
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "StrayCat API",
        Version = "v1",
        Description = "API for managing StrayCat trips, bookings, blogs, payments, and authentication."
    });

    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        Description = "Enter the JWT access token returned by the authentication endpoint."
    });

    options.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference("Bearer", document)] = []
    });
});

// Configure strongly-typed settings
builder.Services.Configure<FrontendSettings>(builder.Configuration.GetSection("Frontend"));
builder.Services.Configure<GoogleAuthSettings>(builder.Configuration.GetSection("Authentication:Google"));
builder.Services.Configure<R2StorageSettings>(builder.Configuration.GetSection("CloudflareR2"));
builder.Services.AddOptions<BookingPaymentSettings>()
    .Bind(builder.Configuration.GetSection(BookingPaymentSettings.SectionName))
    .Validate(settings => settings.IsValid(), "BookingPayment durations must be positive and within supported limits; BatchSize must be 1–1000.")
    .ValidateOnStart();
builder.Services.AddSingleton(TimeProvider.System);
var bookingPaymentSettings = builder.Configuration.GetSection(BookingPaymentSettings.SectionName).Get<BookingPaymentSettings>() ?? new();
if (bookingPaymentSettings.ExpirationEnabled && bookingPaymentSettings.WorkerEnabled)
    builder.Services.AddHostedService<BookingExpirationWorker>();


// Register settings as services for injection
builder.Services.AddSingleton(sp => sp.GetRequiredService<IOptions<FrontendSettings>>().Value);
builder.Services.AddSingleton(sp => sp.GetRequiredService<IOptions<GoogleAuthSettings>>().Value);

// Configure CORS
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowSpecificOrigins", policy =>
    {
        var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
        policy.AllowAnyOrigin()//WithOrigins(allowedOrigins)
              .AllowAnyMethod()
              .AllowAnyHeader();
    });
});

// Register DbContext
builder.Services.AddDbContext<StrayCatDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("DefaultConnection")));

// Register TripService
builder.Services.AddScoped<ITripService, TripService>();
builder.Services.AddScoped<CheckoutPricingService>();
builder.Services.AddScoped<PromotionService>();

// Register HighlightService
builder.Services.AddScoped<IHighlightService, HighlightService>();

// Register BlogService
builder.Services.AddScoped<IBlogService, BlogService>();
builder.Services.AddScoped<ISocialImageStore, R2SocialImageStore>();
builder.Services.AddScoped<IBlogSocialImageGenerator, BlogSocialImages>();

// Register BlogWritingInvitationService
builder.Services.AddScoped<IBlogWritingInvitationService, BlogWritingInvitationService>();

// Register Booking services
builder.Services.AddScoped<BookingService>();
builder.Services.AddScoped<IBookingService>(sp => sp.GetRequiredService<BookingService>());
builder.Services.AddScoped<IBookingExpirationService, BookingExpirationService>();
builder.Services.AddScoped<IReferenceCodeGenerator, ReferenceCodeGenerator>();

// Register AuthService
builder.Services.AddScoped<IAuthService, AuthService>();

// Register UrlService
builder.Services.AddScoped<IUrlService, UrlService>();

// Google OAuth: provider client + shared (database-backed) transaction/handoff store
builder.Services.AddScoped<IGoogleOAuthClient, GoogleOAuthClient>();
builder.Services.AddScoped<IOAuthTransactionService, OAuthTransactionService>();
builder.Services.AddAuthRateLimiting();

// TripImage Service
builder.Services.AddScoped<ITripImageService, TripImageService>();
builder.Services.AddScoped<IStorageService, R2StorageService>();

// BlogImage Service
builder.Services.AddScoped<IBlogImageService, BlogImageService>();

// Add HttpContextAccessor
builder.Services.AddHttpContextAccessor();

// Add HttpClient for Google authentication
builder.Services.AddHttpClient();

// Register HealthCheckService
builder.Services.AddScoped<IHealthCheckService, HealthCheckService>();

// Register LINE messaging service
builder.Services.AddScoped<ILineMessagingService, LineMessagingService>();

// Register payment service
builder.Services.AddScoped<IPaymentService, BeamPaymentService>();

// Add Authentication
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = builder.Configuration["Jwt:Issuer"],
            ValidAudience = builder.Configuration["Jwt:Audience"],
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(builder.Configuration["Jwt:Key"]!)),
            ClockSkew = TimeSpan.Zero
        };
    });

var app = builder.Build();
if (args.Contains("--backfill-booking-payment-deadlines"))
{
    await using var scope = app.Services.CreateAsyncScope();
    var changed = await BookingDeadlineBackfill.RunAsync(
        scope.ServiceProvider.GetRequiredService<StrayCatDbContext>(),
        scope.ServiceProvider.GetRequiredService<IOptions<BookingPaymentSettings>>().Value,
        scope.ServiceProvider.GetRequiredService<TimeProvider>());
    Console.WriteLine($"Payment deadlines assigned to {changed} existing waiting bookings. No bookings cancelled.");
    return;
}

if (args.Contains("--backfill-blog-social-images"))
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<StrayCatDbContext>();
    var generator = scope.ServiceProvider.GetRequiredService<IBlogSocialImageGenerator>();
    var last = 0;
    while (true)
    {
        var batch = await db.Blogs.Where(b => b.IsPublished && b.Id > last).OrderBy(b => b.Id).Take(50).ToListAsync();
        if (batch.Count == 0) break;
        foreach (var blog in batch)
        {
            await generator.GenerateAsync(blog, CancellationToken.None);
            await db.SaveChangesAsync();
            last = blog.Id;
            Console.WriteLine($"Social image checked for blog {last}");
        }
        db.ChangeTracker.Clear();
    }
    return;
}

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/swagger/v1/swagger.json", "StrayCat API v1");
        options.RoutePrefix = "swagger";
        options.DisplayRequestDuration();
    });
}

app.Use(async (context, next) =>
{
    try { await next(); }
    catch (SocialImageException ex)
    {
        context.Response.StatusCode = 503;
        await context.Response.WriteAsJsonAsync(new ProblemDetails { Status = 503, Title = "social_image_generation_failed", Detail = ex.Message });
    }
});
app.UseHttpsRedirection();

// Use Request Logging Middleware
app.UseMiddleware<RequestLoggingMiddleware>();

// Auth responses must never be cached
app.UseMiddleware<AuthNoStoreMiddleware>();

// Use CORS
app.UseCors("AllowSpecificOrigins");

// Use Authentication
app.UseAuthentication();
app.UseAuthorization();

app.UseRateLimiter();


// Seed data
using (var scope = app.Services.CreateScope())
{
    try
    {
        var context = scope.ServiceProvider.GetRequiredService<StrayCatDbContext>();
        await DataSeeder.SeedDataAsync(context);
    }
    catch (Exception ex)
    {
        var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
        logger.LogWarning(ex, "Database seeding failed. Database might not exist yet.");
    }
}

app.MapControllers();

app.Run();
