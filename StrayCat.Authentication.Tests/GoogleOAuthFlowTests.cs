using System.IdentityModel.Tokens.Jwt;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using StrayCat.Application.Common;
using StrayCat.Application.DTOs;
using StrayCat.Application.Interfaces;
using StrayCat.Application.Services;
using Xunit;

namespace StrayCat.Authentication.Tests;

[CollectionDefinition("Auth database", DisableParallelization = true)]
public class AuthDatabaseCollection { }

/// <summary>Database-backed (PostgreSQL) tests of the bound Google OAuth flow and handoff exchange.</summary>
[Collection("Auth database")]
public class GoogleOAuthFlowTests
{
    [Fact]
    public async Task Valid_flow_binds_pkce_nonce_and_state_and_issues_session_only_on_exchange()
    {
        await using var f = await AuthDb.Create();
        var browser = Browser.New();

        var google = await f.Start(browser);
        Assert.Equal("client-id", google["client_id"]);
        Assert.Equal(AuthDb.ApiUrl + "/auth/google/callback", google["redirect_uri"]);
        Assert.Equal("code", google["response_type"]);
        Assert.Equal("S256", google["code_challenge_method"]);
        Assert.Matches("^[A-Za-z0-9_-]{43}$", google["code_challenge"]);
        Assert.Matches("^[A-Za-z0-9_-]{43}$", google["state"]);
        Assert.Matches("^[A-Za-z0-9_-]{43}$", google["nonce"]);
        Assert.NotEqual(browser.State, google["state"]);           // provider state is distinct from frontend state
        Assert.NotEqual(browser.Challenge, google["code_challenge"]); // Google PKCE is distinct from handoff challenge

        // Only hashes of compared secrets are stored.
        var stored = await f.Db.OAuthTransactions.AsNoTracking().SingleAsync();
        Assert.Equal(OAuthCrypto.Sha256Hex(google["state"]), stored.ProviderStateHash);
        Assert.Equal(OAuthCrypto.Sha256Hex(google["nonce"]), stored.NonceHash);
        Assert.Equal(OAuthProviders.Google, stored.Provider);
        Assert.Equal(TimeSpan.FromMinutes(5), stored.ExpiresAt - stored.CreatedAt);

        var redirect = await f.Callback(f.Google.Authorize(google), google["state"]);
        var query = AuthDb.Query(redirect);
        Assert.Equal(browser.State, query["state"]);
        Assert.Matches("^[A-Za-z0-9_-]{43}$", query["code"]);
        stored = await f.Db.OAuthTransactions.AsNoTracking().SingleAsync();
        Assert.Equal(OAuthCrypto.Sha256Hex(query["code"]), stored.HandoffCodeHash);
        Assert.Equal(f.Active.Id, stored.HandoffUserId);
        Assert.Equal(TimeSpan.FromSeconds(60), stored.HandoffExpiresAt - f.Clock.Now.UtcDateTime);

        var ok = Assert.IsType<OkObjectResult>(await f.Exchange(query["code"], browser.State, browser.Verifier));
        var session = Assert.IsType<GoogleAuthResponseDto>(ok.Value);
        Assert.Equal(f.Active.Id, session.User.Id);
        Assert.Equal(f.Active.Id.ToString(), new JwtSecurityTokenHandler().ReadJwtToken(session.Token).Claims.First(c => c.Type == "nameid").Value);
    }

    [Fact]
    public async Task Callback_rejects_missing_unknown_expired_and_replayed_provider_state()
    {
        await using var f = await AuthDb.Create();
        var google = await f.Start(Browser.New());
        var googleCode = f.Google.Authorize(google);

        Assert.EndsWith("?error=auth_failed", await f.Callback(googleCode, null));
        Assert.EndsWith("?error=auth_failed", await f.Callback(googleCode, OAuthCrypto.RandomToken(32)));
        Assert.EndsWith("?error=auth_failed", await f.Callback(googleCode, "short"));
        Assert.Equal(0, f.Google.ExchangeCalls);

        Assert.Contains("?code=", await f.Callback(googleCode, google["state"]));
        Assert.EndsWith("?error=auth_failed", await f.Callback(f.Google.Authorize(google), google["state"])); // replay
        Assert.Equal(1, f.Google.ExchangeCalls);

        var expired = await f.Start(Browser.New());
        f.Clock.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));
        Assert.EndsWith("?error=auth_failed", await f.Callback(f.Google.Authorize(expired), expired["state"]));
        Assert.Equal(1, f.Google.ExchangeCalls);
    }

    [Fact]
    public async Task Provider_error_or_cancellation_issues_nothing_and_burns_the_transaction()
    {
        await using var f = await AuthDb.Create();
        var google = await f.Start(Browser.New());
        Assert.EndsWith("?error=access_denied", await f.Callback(null, google["state"], "access_denied"));
        Assert.EndsWith("?error=auth_failed", await f.Callback(f.Google.Authorize(google), google["state"]));

        var other = await f.Start(Browser.New());
        Assert.EndsWith("?error=auth_failed", await f.Callback(null, other["state"], "server_error<script>"));
        Assert.Equal(0, f.Google.ExchangeCalls);
        Assert.Null(await f.Db.OAuthTransactions.AsNoTracking().Select(t => t.HandoffCodeHash).FirstOrDefaultAsync(h => h != null));
    }

    [Fact]
    public async Task Google_code_injected_into_another_transaction_fails_pkce()
    {
        await using var f = await AuthDb.Create();
        var attacker = await f.Start(Browser.New());
        var victim = await f.Start(Browser.New());
        // Attacker's Google code paired with the victim's provider state: Google rejects the victim's PKCE verifier.
        Assert.EndsWith("?error=auth_failed", await f.Callback(f.Google.Authorize(attacker, "active@example.test"), victim["state"]));
        Assert.Equal(1, f.Google.ExchangeCalls);
    }

    [Fact]
    public async Task Id_token_nonce_validation_failure_and_unverified_email_fail()
    {
        await using var f = await AuthDb.Create();
        var google = await f.Start(Browser.New());
        f.Google.NonceOverride = OAuthCrypto.RandomToken(32);
        Assert.EndsWith("?error=auth_failed", await f.Callback(f.Google.Authorize(google), google["state"]));

        f.Google.NonceOverride = null;
        f.Google.RejectIdToken = true; // signature/issuer/audience/expiry failure from GoogleJsonWebSignature
        google = await f.Start(Browser.New());
        Assert.EndsWith("?error=auth_failed", await f.Callback(f.Google.Authorize(google), google["state"]));

        f.Google.RejectIdToken = false;
        f.Google.EmailVerified = false;
        google = await f.Start(Browser.New());
        Assert.EndsWith("?error=auth_failed", await f.Callback(f.Google.Authorize(google), google["state"]));
        Assert.Equal(0, await f.Db.OAuthTransactions.CountAsync(t => t.HandoffCodeHash != null));
    }

    [Fact]
    public async Task Inactive_and_unknown_users_get_generic_account_inactive_without_handoff()
    {
        await using var f = await AuthDb.Create();
        var google = await f.Start(Browser.New());
        Assert.EndsWith("?error=account_inactive", await f.Callback(f.Google.Authorize(google, "inactive@example.test"), google["state"]));

        google = await f.Start(Browser.New());
        Assert.EndsWith("?error=account_inactive", await f.Callback(f.Google.Authorize(google, "new@example.test"), google["state"]));
        Assert.False((await f.Db.Organizers.AsNoTracking().SingleAsync(o => o.Email == "new@example.test")).IsActive); // existing behaviour kept
        Assert.Equal(0, await f.Db.OAuthTransactions.CountAsync(t => t.HandoffCodeHash != null));
    }

    [Fact]
    public async Task Exchange_rejects_missing_or_wrong_state_and_verifier_and_burns_the_code()
    {
        await using var f = await AuthDb.Create();
        var browser = Browser.New();

        var code = await f.SignIn(browser);
        AuthDb.AssertInvalidGrant(await f.Exchange(code, null, browser.Verifier));
        AuthDb.AssertInvalidGrant(await f.Exchange(code, browser.State, browser.Verifier)); // any attempt with a code burns it

        code = await f.SignIn(browser);
        AuthDb.AssertInvalidGrant(await f.Exchange(code, Browser.New().State, browser.Verifier));
        AuthDb.AssertInvalidGrant(await f.Exchange(code, browser.State, browser.Verifier)); // burned by the failed attempt

        code = await f.SignIn(browser);
        AuthDb.AssertInvalidGrant(await f.Exchange(code, browser.State, null));
        AuthDb.AssertInvalidGrant(await f.Exchange(code, browser.State, Browser.New().Verifier));
        AuthDb.AssertInvalidGrant(await f.Exchange(code, browser.State, browser.Verifier));
    }

    [Fact]
    public async Task Exchange_rejects_expired_reused_unknown_and_raw_google_codes()
    {
        await using var f = await AuthDb.Create();
        var browser = Browser.New();

        var code = await f.SignIn(browser);
        f.Clock.Advance(TimeSpan.FromSeconds(61));
        AuthDb.AssertInvalidGrant(await f.Exchange(code, browser.State, browser.Verifier));

        code = await f.SignIn(browser);
        Assert.IsType<OkObjectResult>(await f.Exchange(code, browser.State, browser.Verifier));
        AuthDb.AssertInvalidGrant(await f.Exchange(code, browser.State, browser.Verifier));

        AuthDb.AssertInvalidGrant(await f.Exchange(OAuthCrypto.RandomToken(32), browser.State, browser.Verifier));

        // A raw Google authorization code is never accepted by the application exchange.
        var google = await f.Start(Browser.New());
        AuthDb.AssertInvalidGrant(await f.Exchange(f.Google.Authorize(google), browser.State, browser.Verifier));
        AuthDb.AssertInvalidGrant(await f.Exchange("4/0AeanS0abcdefghijklmnopqrstuvwxyz0123456789ABCDEFG", browser.State, browser.Verifier));
        Assert.Equal(2, f.Google.ExchangeCalls); // only the two successful sign-ins reached Google
    }

    [Fact]
    public async Task Exchange_rejects_wrong_provider_binding()
    {
        await using var f = await AuthDb.Create();
        var browser = Browser.New();
        var code = await f.SignIn(browser);
        var result = await f.Transactions().RedeemHandoffAsync("github", code, browser.State, browser.Verifier);
        Assert.Equal(HandoffFailureReason.ProviderMismatch, result.Failure);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task Code_from_browser_A_cannot_be_redeemed_with_browser_B_transaction()
    {
        await using var f = await AuthDb.Create();
        var a = Browser.New();
        var b = Browser.New();
        var codeA = await f.SignIn(a);
        var codeB = await f.SignIn(b);
        Assert.NotEqual(codeA, codeB);

        AuthDb.AssertInvalidGrant(await f.Exchange(codeA, b.State, b.Verifier)); // A's code + B's valid transaction
        var codeA2 = await f.SignIn(a);
        AuthDb.AssertInvalidGrant(await f.Exchange(codeA2, a.State, b.Verifier)); // A's code + A's state + B's verifier
        var codeA3 = await f.SignIn(a);
        AuthDb.AssertInvalidGrant(await f.Exchange(codeA3, b.State, a.Verifier)); // A's code + B's state + A's verifier

        Assert.IsType<OkObjectResult>(await f.Exchange(codeB, b.State, b.Verifier)); // B unaffected
    }

    [Fact]
    public async Task Exchange_requires_user_still_active_at_issuance()
    {
        await using var f = await AuthDb.Create();
        var browser = Browser.New();
        var code = await f.SignIn(browser);
        await f.Db.Organizers.Where(o => o.Id == f.Active.Id).ExecuteUpdateAsync(u => u.SetProperty(o => o.IsActive, false));
        AuthDb.AssertInvalidGrant(await f.Exchange(code, browser.State, browser.Verifier));
    }

    [Fact]
    public async Task Concurrent_redemptions_yield_at_most_one_success()
    {
        await using var f = await AuthDb.Create();
        for (var round = 0; round < 5; round++)
        {
            var browser = Browser.New();
            var code = await f.SignIn(browser);
            // Each attempt uses its own DbContext/connection, as separate backend instances would.
            var services = Enumerable.Range(0, 16).Select(_ => f.Transactions()).ToArray();
            using var gate = new ManualResetEventSlim(false);
            var attempts = services.Select(s => Task.Run(async () =>
            {
                gate.Wait();
                return await s.RedeemHandoffAsync(OAuthProviders.Google, code, browser.State, browser.Verifier);
            })).ToArray();
            gate.Set();
            var results = await Task.WhenAll(attempts);
            Assert.Equal(1, results.Count(r => r.Succeeded));
            Assert.All(results.Where(r => !r.Succeeded), r => Assert.Equal(HandoffFailureReason.AlreadyUsed, r.Failure));
        }
    }

    [Fact]
    public async Task Concurrent_callbacks_consume_provider_state_at_most_once()
    {
        await using var f = await AuthDb.Create();
        var google = await f.Start(Browser.New());
        var services = Enumerable.Range(0, 16).Select(_ => f.Transactions()).ToArray();
        var results = await Task.WhenAll(services.Select(s => Task.Run(() => s.ConsumeProviderStateAsync(OAuthProviders.Google, google["state"]))));
        Assert.Single(results, r => r != null);
    }

    [Fact]
    public async Task Migration_creates_the_oauth_transactions_table()
    {
        await using var f = await AuthDb.Create();
        var migration = new StrayCat.Infrastructure.Migrations.AddOAuthTransactions();
        var generator = Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrationsSqlGenerator>(f.Db);
        await f.Db.Database.ExecuteSqlRawAsync("DROP TABLE oauth_transactions");
        foreach (var command in generator.Generate(migration.UpOperations, f.Db.Model))
            await f.Db.Database.ExecuteSqlRawAsync(command.CommandText);
        var code = await f.SignIn(Browser.New());
        Assert.NotEmpty(code);
    }
}
