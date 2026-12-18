using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using StrayCat.API.Controllers;
using StrayCat.Application.Common;
using StrayCat.Application.Interfaces;
using StrayCat.Application.Services;
using StrayCat.Infrastructure.Data;
using Xunit;

namespace StrayCat.Authentication.Tests;

/// <summary>Records calls; used where no database is needed.</summary>
public sealed class StubTransactions : IOAuthTransactionService
{
    public int StartCalls, RedeemCalls;
    public Task<OAuthStartResult> StartAsync(string provider, string frontendState, string handoffChallenge, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref StartCalls);
        return Task.FromResult(new OAuthStartResult(OAuthCrypto.RandomToken(), OAuthCrypto.RandomToken(), OAuthCrypto.RandomToken()));
    }
    public Task<OAuthCallbackTransaction?> ConsumeProviderStateAsync(string provider, string? providerState, CancellationToken cancellationToken = default)
        => Task.FromResult<OAuthCallbackTransaction?>(null);
    public Task<string> IssueHandoffCodeAsync(Guid transactionId, int userId, CancellationToken cancellationToken = default)
        => throw new NotSupportedException();
    public Task<HandoffRedemptionResult> RedeemHandoffAsync(string provider, string? code, string? state, string? verifier, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref RedeemCalls);
        return Task.FromResult(new HandoffRedemptionResult(HandoffFailureReason.UnknownCode));
    }
}

public class AuthStartValidationTests
{
    private static readonly string State = OAuthCrypto.RandomToken(32);
    private static readonly string Challenge = OAuthCrypto.S256Challenge(OAuthCrypto.RandomToken(32));

    private static (AuthController Controller, StubTransactions Stub) Controller(string query)
    {
        var stub = new StubTransactions();
        var controller = new AuthController(null!, AuthDb.Urls(), stub, NullLogger<AuthController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        controller.HttpContext.Request.QueryString = new QueryString(query);
        return (controller, stub);
    }

    public static IEnumerable<object?[]> InvalidStarts() => new[]
    {
        new object?[] { null, Challenge, "S256" },
        new object?[] { "", Challenge, "S256" },
        new object?[] { new string('a', 42), Challenge, "S256" },
        new object?[] { new string('a', 129), Challenge, "S256" },
        new object?[] { State[..42] + "+", Challenge, "S256" },
        new object?[] { State[..42] + "=", Challenge, "S256" },
        new object?[] { State + "\n", Challenge, "S256" },
        new object?[] { State, null, "S256" },
        new object?[] { State, Challenge[..42], "S256" },
        new object?[] { State, Challenge + "A", "S256" },
        new object?[] { State, Challenge[..42] + "/", "S256" },
        new object?[] { State, Challenge, null },
        new object?[] { State, Challenge, "plain" },
        new object?[] { State, Challenge, "s256" },
    };

    [Theory]
    [MemberData(nameof(InvalidStarts))]
    public async Task Start_rejects_invalid_parameters_without_redirect(string? state, string? challenge, string? method)
    {
        var (controller, stub) = Controller("");
        var result = await controller.GoogleStart(state, challenge, method, default);
        var bad = Assert.IsType<BadRequestObjectResult>(result);
        Assert.Equal("{\"error\":\"invalid_request\"}", System.Text.Json.JsonSerializer.Serialize(bad.Value));
        Assert.Equal(0, stub.StartCalls);
    }

    [Fact]
    public async Task Start_rejects_duplicate_parameters()
    {
        var (controller, stub) = Controller($"?state={State}&state={OAuthCrypto.RandomToken()}&code_challenge={Challenge}&code_challenge_method=S256");
        Assert.IsType<BadRequestObjectResult>(await controller.GoogleStart(State, Challenge, "S256", default));
        Assert.Equal(0, stub.StartCalls);
    }

    [Fact]
    public async Task Start_accepts_valid_parameters_and_redirects_to_google_with_pkce()
    {
        var (controller, stub) = Controller($"?state={State}&code_challenge={Challenge}&code_challenge_method=S256");
        var redirect = Assert.IsType<RedirectResult>(await controller.GoogleStart(State, Challenge, "S256", default));
        var query = AuthDb.Query(redirect.Url);
        Assert.Equal("S256", query["code_challenge_method"]);
        Assert.Equal(AuthDb.ApiUrl + "/auth/google/callback", query["redirect_uri"]);
        Assert.DoesNotContain(State, redirect.Url);
        Assert.Equal(1, stub.StartCalls);
    }

    [Fact]
    public void Legacy_unbound_initiation_is_rejected()
    {
        var (controller, _) = Controller("");
        Assert.IsType<BadRequestObjectResult>(controller.GoogleAuth());
    }

    [Fact]
    public void Legacy_verify_endpoint_and_token_redirect_builder_are_gone()
    {
        var routes = typeof(AuthController).GetMethods()
            .SelectMany(m => m.GetCustomAttributes<HttpMethodAttribute>())
            .Select(a => a.Template)
            .ToArray();
        Assert.DoesNotContain("google/verify", routes);
        Assert.Contains("google/start", routes);
        Assert.Contains("google/exchange", routes);
        Assert.Null(typeof(IUrlService).GetMethod("BuildAuthCallbackUrl"));
        Assert.Null(typeof(IAuthService).GetMethod("AuthenticateWithGoogleAsync"));
    }

    [Fact]
    public void Frontend_error_redirect_only_carries_whitelisted_codes()
    {
        var urls = AuthDb.Urls();
        Assert.Equal(AuthDb.FrontendUrl + "/auth/callback?error=access_denied", urls.BuildFrontendCallbackErrorUrl("access_denied"));
        Assert.Equal(AuthDb.FrontendUrl + "/auth/callback?error=account_inactive", urls.BuildFrontendCallbackErrorUrl("account_inactive"));
        Assert.Equal(AuthDb.FrontendUrl + "/auth/callback?error=auth_failed", urls.BuildFrontendCallbackErrorUrl("Npgsql exception: secret detail"));
    }

    [Fact]
    public void Crypto_helpers_match_rfc7636_s256()
    {
        // RFC 7636 Appendix B test vector.
        Assert.Equal("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", OAuthCrypto.S256Challenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"));
        Assert.Matches("^[A-Za-z0-9_-]{43}$", OAuthCrypto.RandomToken(32));
        Assert.NotEqual(OAuthCrypto.RandomToken(32), OAuthCrypto.RandomToken(32));
        Assert.True(OAuthCrypto.FixedTimeEquals("abc", "abc"));
        Assert.False(OAuthCrypto.FixedTimeEquals("abc", "abd"));
        Assert.False(OAuthCrypto.FixedTimeEquals(null, "abc"));
    }
}

/// <summary>HTTP pipeline tests (routing, headers, rate limiting) with the database replaced by stubs.</summary>
public class AuthPipelineTests : IClassFixture<AuthPipelineTests.Factory>
{
    public sealed class Factory : WebApplicationFactory<Program>
    {
        public readonly StubTransactions Stub = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = "Host=127.0.0.1;Port=1;Database=none;Username=none;Password=none;Timeout=1",
                ["RateLimiting:AuthStartPerMinute"] = "3",
                ["RateLimiting:AuthExchangePerMinute"] = "3",
                ["Authentication:Google:ClientId"] = "client-id",
                ["Authentication:Google:CallbackUri"] = AuthDb.ApiUrl,
                ["Frontend:Url"] = AuthDb.FrontendUrl,
            }));
            builder.ConfigureTestServices(services =>
            {
                // Never touch a real database or run background workers from these tests.
                foreach (var hosted in services.Where(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType?.Namespace == "StrayCat.API.Workers").ToList())
                    services.Remove(hosted);
                services.RemoveAll<DbContextOptions<StrayCatDbContext>>();
                services.AddScoped(_ => new DbContextOptionsBuilder<StrayCatDbContext>()
                    .UseNpgsql("Host=127.0.0.1;Port=1;Database=none;Username=none;Password=none;Timeout=1").Options);
                services.RemoveAll<IOAuthTransactionService>();
                services.AddSingleton<IOAuthTransactionService>(Stub);
                services.AddSingleton<IStartupFilter, TestClientIpFilter>();
            });
        }
    }

    /// <summary>TestServer has no remote IP; take it from a test header so rate-limit partitions are isolated per test.</summary>
    private sealed class TestClientIpFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                if (IPAddress.TryParse(context.Request.Headers["X-Test-Ip"], out var ip))
                    context.Connection.RemoteIpAddress = ip;
                return nextMiddleware(context);
            });
            next(app);
        };
    }

    private readonly Factory _factory;
    public AuthPipelineTests(Factory factory) => _factory = factory;

    private HttpClient Client(string ip)
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Add("X-Test-Ip", ip);
        return client;
    }

    private static void AssertNoStore(HttpResponseMessage response)
    {
        Assert.True(response.Headers.CacheControl?.NoStore, "Cache-Control: no-store missing");
        Assert.Contains("no-cache", response.Headers.Pragma.Select(p => p.Name));
    }

    [Fact]
    public async Task Legacy_endpoints_do_not_issue_anything()
    {
        var client = Client("10.0.0.1");
        var verify = await client.PostAsJsonAsync("/auth/google/verify", new { code = "4/raw-google-code" });
        Assert.True(verify.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed, verify.StatusCode.ToString());
        var legacy = await client.GetAsync("/auth/google");
        Assert.Equal(HttpStatusCode.BadRequest, legacy.StatusCode);
        Assert.Null(legacy.Headers.Location);
        AssertNoStore(legacy);
    }

    [Fact]
    public async Task Start_redirect_and_errors_are_not_cacheable()
    {
        var client = Client("10.0.0.2");
        var state = OAuthCrypto.RandomToken();
        var challenge = OAuthCrypto.S256Challenge(OAuthCrypto.RandomToken());
        var ok = await client.GetAsync($"/auth/google/start?state={state}&code_challenge={challenge}&code_challenge_method=S256");
        Assert.Equal(HttpStatusCode.Redirect, ok.StatusCode);
        Assert.StartsWith("https://accounts.google.com/", ok.Headers.Location!.ToString());
        AssertNoStore(ok);

        var bad = await client.GetAsync($"/auth/google/start?state={state}&code_challenge={challenge}&code_challenge_method=plain");
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Null(bad.Headers.Location);
        AssertNoStore(bad);
    }

    [Fact]
    public async Task Callback_without_valid_state_redirects_with_generic_error()
    {
        var response = await Client("10.0.0.3").GetAsync("/auth/google/callback?code=abc&state=unknown");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(AuthDb.FrontendUrl + "/auth/callback?error=auth_failed", response.Headers.Location!.ToString());
        AssertNoStore(response);
    }

    [Theory]
    [InlineData("10.0.1.1", "")]
    [InlineData("10.0.1.2", "{")]
    [InlineData("10.0.1.3", "{\"code\":\"x\"}")]
    [InlineData("10.0.1.4", "{\"code\":1,\"state\":[],\"verifier\":{}}")]
    public async Task Exchange_malformed_bodies_get_generic_invalid_grant(string ip, string body)
    {
        var response = await Client(ip).PostAsync("/auth/google/exchange",
            new StringContent(body, System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("{\"error\":\"invalid_grant\"}", await response.Content.ReadAsStringAsync());
        AssertNoStore(response);
    }

    [Fact]
    public async Task Login_and_me_are_not_cacheable()
    {
        var client = Client("10.0.0.4");
        AssertNoStore(await client.GetAsync("/auth/me"));
        AssertNoStore(await client.PostAsJsonAsync("/auth/login", new { email = "", password = "" }));
    }

    [Fact]
    public async Task Start_and_exchange_are_rate_limited_per_client()
    {
        var client = Client("10.9.9.9");
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 5; i++)
            statuses.Add((await client.GetAsync("/auth/google/start?state=x")).StatusCode);
        Assert.Contains(HttpStatusCode.TooManyRequests, statuses);

        var exchange = new List<HttpResponseMessage>();
        for (var i = 0; i < 5; i++)
            exchange.Add(await client.PostAsJsonAsync("/auth/google/exchange", new { code = "a", state = "b", verifier = "c" }));
        var limited = exchange.First(r => r.StatusCode == HttpStatusCode.TooManyRequests);
        AssertNoStore(limited);
    }
}
