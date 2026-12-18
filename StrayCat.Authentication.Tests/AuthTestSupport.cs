using System.Collections.Concurrent;
using Google.Apis.Auth;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using StrayCat.API.Controllers;
using StrayCat.Application.Common;
using StrayCat.Application.DTOs;
using StrayCat.Application.Interfaces;
using StrayCat.Application.Services;
using StrayCat.Application.Settings;
using StrayCat.Domain.Entities;
using StrayCat.Infrastructure.Data;
using Xunit;

namespace StrayCat.Authentication.Tests;

public sealed class MutableClock : TimeProvider
{
    public DateTimeOffset Now = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()); // DB-precision safe
    public override DateTimeOffset GetUtcNow() => Now;
    public void Advance(TimeSpan by) => Now += by;
}

/// <summary>A browser-side transaction: frontend state + handoff verifier.</summary>
public sealed record Browser(string State, string Verifier)
{
    public string Challenge => OAuthCrypto.S256Challenge(Verifier);
    public static Browser New() => new(OAuthCrypto.RandomToken(32), OAuthCrypto.RandomToken(32));
}

/// <summary>
/// Simulates Google: authorization codes are bound to the nonce and PKCE challenge of the authorization
/// request that produced them; the token endpoint enforces PKCE like Google does.
/// </summary>
public sealed class FakeGoogle : IGoogleOAuthClient
{
    private readonly ConcurrentDictionary<string, (string Nonce, string Challenge, string Email)> _codes = new();
    public string Email = "active@example.test";
    public bool EmailVerified = true;
    public bool RejectIdToken;
    public string? NonceOverride;
    public int ExchangeCalls;

    /// <summary>"User approves" the authorization request described by the Google redirect URL.</summary>
    public string Authorize(IDictionary<string, string> googleQuery, string? email = null)
    {
        var code = "google-" + OAuthCrypto.RandomToken(16);
        _codes[code] = (googleQuery["nonce"], googleQuery["code_challenge"], email ?? Email);
        return code;
    }

    public Task<GoogleTokenResponseDto?> ExchangeCodeAsync(string code, string codeVerifier, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref ExchangeCalls);
        if (!_codes.TryRemove(code, out var issued) || OAuthCrypto.S256Challenge(codeVerifier) != issued.Challenge)
            return Task.FromResult<GoogleTokenResponseDto?>(null); // invalid_grant at Google (incl. PKCE mismatch)
        _codes[code + ".id"] = issued;
        return Task.FromResult<GoogleTokenResponseDto?>(new GoogleTokenResponseDto { AccessToken = "ya29.fake", Id_token = code + ".id" });
    }

    public Task<GoogleJsonWebSignature.Payload?> ValidateIdTokenAsync(string idToken, CancellationToken cancellationToken = default)
    {
        if (RejectIdToken || !_codes.TryRemove(idToken, out var issued))
            return Task.FromResult<GoogleJsonWebSignature.Payload?>(null);
        return Task.FromResult<GoogleJsonWebSignature.Payload?>(new GoogleJsonWebSignature.Payload
        {
            Subject = "google-sub-" + issued.Email,
            Email = issued.Email,
            EmailVerified = EmailVerified,
            Name = "Google User",
            Nonce = NonceOverride ?? issued.Nonce
        });
    }
}

public sealed class AuthDb : IAsyncDisposable
{
    public const string FrontendUrl = "https://app.example.test";
    public const string ApiUrl = "https://api.example.test";
    private readonly List<StrayCatDbContext> _contexts = new();
    private string _admin = "", _connection = "", _schema = "";
    public MutableClock Clock = new();
    public FakeGoogle Google = new();
    public StrayCatDbContext Db = null!;
    public Organizer Active = null!, Inactive = null!;

    public static readonly IConfiguration Config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Jwt:Key"] = "TestOnlyJwtSigningKeyThatIsLongEnough_0123456789",
        ["Jwt:Issuer"] = "StrayCatAPI",
        ["Jwt:Audience"] = "StrayCatClient",
    }).Build();

    public static async Task<AuthDb> Create()
    {
        var original = Environment.GetEnvironmentVariable("OG_TEST_CONNECTION")
            ?? throw new Exception("Run: python3 tests/run_blog_social_images.py --project StrayCat.Authentication.Tests");
        Assert.Contains("straycat_og_tests", original);
        var f = new AuthDb { _admin = original, _schema = "auth_" + Guid.NewGuid().ToString("N") };
        await using (var admin = new NpgsqlConnection(original))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE SCHEMA {f._schema}", admin);
            await create.ExecuteNonQueryAsync();
        }
        f._connection = new NpgsqlConnectionStringBuilder(original) { SearchPath = f._schema }.ConnectionString;
        f.Db = f.NewContext();
        await f.Db.Database.ExecuteSqlRawAsync(f.Db.Database.GenerateCreateScript());
        f.Active = new Organizer { Name = "Active", Email = "active@example.test", IsActive = true };
        f.Inactive = new Organizer { Name = "Inactive", Email = "inactive@example.test", IsActive = false };
        f.Db.Organizers.AddRange(f.Active, f.Inactive);
        await f.Db.SaveChangesAsync();
        f.Db.ChangeTracker.Clear();
        return f;
    }

    public StrayCatDbContext NewContext()
    {
        var db = new StrayCatDbContext(new DbContextOptionsBuilder<StrayCatDbContext>().UseNpgsql(_connection).Options);
        _contexts.Add(db);
        return db;
    }

    public OAuthTransactionService Transactions(StrayCatDbContext? db = null) => new(db ?? NewContext(), Clock);

    public static UrlService Urls() => new(
        new FrontendSettings { Url = FrontendUrl },
        new GoogleAuthSettings { ClientId = "client-id", ClientSecret = "secret", CallbackUri = ApiUrl });

    public AuthController Controller(string queryString = "")
    {
        var db = NewContext();
        var controller = new AuthController(new AuthService(db, Config, Google), Urls(), Transactions(db), NullLogger<AuthController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        controller.HttpContext.Request.QueryString = new QueryString(queryString);
        return controller;
    }

    public static Dictionary<string, string> Query(string url) =>
        QueryHelpers.ParseQuery(new Uri(url).Query).ToDictionary(kv => kv.Key, kv => kv.Value.ToString());

    /// <summary>Calls /auth/google/start for the browser and returns the Google authorization request parameters.</summary>
    public async Task<Dictionary<string, string>> Start(Browser browser)
    {
        var result = await Controller($"?state={browser.State}&code_challenge={browser.Challenge}&code_challenge_method=S256")
            .GoogleStart(browser.State, browser.Challenge, "S256", default);
        var redirect = Assert.IsType<RedirectResult>(result);
        Assert.StartsWith("https://accounts.google.com/o/oauth2/v2/auth?", redirect.Url);
        return Query(redirect.Url);
    }

    /// <summary>Calls /auth/google/callback and returns the frontend redirect URL.</summary>
    public async Task<string> Callback(string? code, string? state, string? error = null)
    {
        var parts = new List<string>();
        if (code != null) parts.Add("code=" + Uri.EscapeDataString(code));
        if (state != null) parts.Add("state=" + Uri.EscapeDataString(state));
        if (error != null) parts.Add("error=" + Uri.EscapeDataString(error));
        var result = await Controller(parts.Count == 0 ? "" : "?" + string.Join("&", parts)).GoogleCallback(code, state, error, default);
        var redirect = Assert.IsType<RedirectResult>(result);
        AssertNoCredentials(redirect.Url);
        return redirect.Url;
    }

    /// <summary>Runs start + Google approval + callback; returns the application handoff code.</summary>
    public async Task<string> SignIn(Browser browser, string? email = null)
    {
        var google = await Start(browser);
        var redirect = await Callback(Google.Authorize(google, email), google["state"]);
        Assert.StartsWith(FrontendUrl + "/auth/callback?", redirect);
        var query = Query(redirect);
        Assert.Equal(new[] { "code", "state" }, query.Keys.OrderBy(k => k).ToArray());
        Assert.Equal(browser.State, query["state"]);
        return query["code"];
    }

    public async Task<IActionResult> Exchange(string? code, string? state, string? verifier) =>
        await Controller().GoogleExchange(new GoogleExchangeRequestDto { Code = code!, State = state!, Verifier = verifier! }, default);

    public static void AssertInvalidGrant(IActionResult result)
    {
        var bad = Assert.IsType<BadRequestObjectResult>(result);
        Assert.Equal("{\"error\":\"invalid_grant\"}", System.Text.Json.JsonSerializer.Serialize(bad.Value));
    }

    /// <summary>Frontend redirects may only carry code/state or a generic error; never a JWT or provider token.</summary>
    public static void AssertNoCredentials(string url)
    {
        Assert.StartsWith(FrontendUrl + "/auth/callback?", url);
        var query = Query(url);
        Assert.All(query.Keys, key => Assert.Contains(key, new[] { "code", "state", "error" }));
        Assert.All(query.Values, value => Assert.DoesNotContain('.', value)); // JWTs and Google tokens contain dots
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var context in _contexts) await context.DisposeAsync();
        await using var admin = new NpgsqlConnection(_admin);
        await admin.OpenAsync();
        await using var drop = new NpgsqlCommand($"DROP SCHEMA IF EXISTS {_schema} CASCADE", admin);
        await drop.ExecuteNonQueryAsync();
    }
}
