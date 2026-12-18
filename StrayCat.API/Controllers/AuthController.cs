using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.RateLimiting;
using System.Security.Claims;
using StrayCat.API.Filters;
using StrayCat.Application.Common;
using StrayCat.Application.Services;
using StrayCat.Application.DTOs;
using StrayCat.Application.Interfaces;

namespace StrayCat.API.Controllers
{
    [ApiController]
    [Route("auth")]
    public class AuthController : ControllerBase
    {
        private readonly IAuthService _authService;
        private readonly IUrlService _urlService;
        private readonly IOAuthTransactionService _oauthTransactions;
        private readonly ILogger<AuthController> _logger;

        public AuthController(
            IAuthService authService,
            IUrlService urlService,
            IOAuthTransactionService oauthTransactions,
            ILogger<AuthController> logger)
        {
            _authService = authService;
            _urlService = urlService;
            _oauthTransactions = oauthTransactions;
            _logger = logger;
        }

        // POST: /api/auth/login
        [HttpPost("login")]
        public async Task<IActionResult> Login([FromBody] LoginRequestDto loginRequest)
        {
            try
            {
                if (string.IsNullOrEmpty(loginRequest.Email) || string.IsNullOrEmpty(loginRequest.Password))
                    return BadRequest("Email and password are required.");

                var response = await _authService.LoginAsync(loginRequest);
                
                if (response == null)
                    return Unauthorized("Invalid email or password.");

                return Ok(response);
            }
            catch
            {
                return StatusCode(500, "An error occurred during login.");
            }
        }

        // POST: /api/auth/register (placeholder - not implemented in IAuthService)
        [HttpPost("register")]
        public IActionResult Register()
        {
            return BadRequest("Registration not implemented in current AuthService.");
        }

        // POST: /api/auth/refresh (placeholder - not implemented in IAuthService)
        [HttpPost("refresh")]
        public IActionResult RefreshToken()
        {
            return BadRequest("Token refresh not implemented in current AuthService.");
        }

        // POST: /api/auth/logout (placeholder - not implemented in IAuthService)
        [HttpPost("logout")]
        [Authorize]
        public IActionResult Logout()
        {
            return BadRequest("Logout not implemented in current AuthService.");
        }

        // GET: /api/auth/me
        [HttpGet("me")]
        [Authorize]
        public async Task<IActionResult> GetCurrentUser()
        {
            try
            {
                var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier);
                if (userIdClaim == null)
                    return BadRequest("User ID not found in token.");

                var userId = int.Parse(userIdClaim.Value);
                var user = await _authService.GetUserByIdAsync(userId);
                
                if (user == null)
                    return NotFound("User not found.");

                if (!user.IsActive) return Forbid();
                return Ok(user);
            }
            catch
            {
                return StatusCode(500, "An error occurred while fetching user information.");
            }
        }

        // GET: /api/auth/google
        // Legacy unbound initiation (no frontend state / handoff challenge). Retired.
        [HttpGet("google")]
        public IActionResult GoogleAuth()
        {
            return BadRequest(new { error = "invalid_request" });
        }

        // GET: /api/auth/google/start?state=..&code_challenge=..&code_challenge_method=S256
        [HttpGet("google/start")]
        [EnableRateLimiting(AuthRateLimiting.StartPolicy)]
        public async Task<IActionResult> GoogleStart(
            [FromQuery(Name = "state")] string? state,
            [FromQuery(Name = "code_challenge")] string? codeChallenge,
            [FromQuery(Name = "code_challenge_method")] string? codeChallengeMethod,
            CancellationToken cancellationToken)
        {
            if (HasDuplicateQueryValues("state", "code_challenge", "code_challenge_method") ||
                !OAuthCrypto.IsValidState(state) ||
                !OAuthCrypto.IsValid43(codeChallenge) ||
                !string.Equals(codeChallengeMethod, "S256", StringComparison.Ordinal))
            {
                _logger.LogInformation("Google sign-in start rejected: {Reason}", "invalid_parameters");
                return BadRequest(new { error = "invalid_request" });
            }

            var start = await _oauthTransactions.StartAsync(OAuthProviders.Google, state!, codeChallenge!, cancellationToken);
            return Redirect(_urlService.BuildGoogleAuthUrl(start.ProviderState, start.CodeChallenge, start.Nonce));
        }

        // GET: /api/auth/google/callback (exact redirect URI registered with Google)
        [HttpGet("google/callback")]
        public async Task<IActionResult> GoogleCallback(
            [FromQuery(Name = "code")] string? code,
            [FromQuery(Name = "state")] string? state,
            [FromQuery(Name = "error")] string? error,
            CancellationToken cancellationToken)
        {
            try
            {
                if (HasDuplicateQueryValues("code", "state", "error"))
                    return CallbackFailure("duplicate_parameters", OAuthCallbackErrors.AuthFailed);

                // Consume the transaction first so a provider state can never be used twice,
                // including when the provider reports an error.
                var transaction = await _oauthTransactions.ConsumeProviderStateAsync(OAuthProviders.Google, state, cancellationToken);

                if (!string.IsNullOrEmpty(error))
                    return CallbackFailure("provider_error",
                        error == OAuthCallbackErrors.AccessDenied ? OAuthCallbackErrors.AccessDenied : OAuthCallbackErrors.AuthFailed);

                if (transaction == null)
                    return CallbackFailure("invalid_state", OAuthCallbackErrors.AuthFailed);

                if (string.IsNullOrEmpty(code))
                    return CallbackFailure("missing_code", OAuthCallbackErrors.AuthFailed);

                var result = await _authService.ResolveGoogleUserAsync(code, transaction.ProviderCodeVerifier, transaction.NonceHash, cancellationToken);
                if (result.Status == GoogleSignInStatus.AccountInactive)
                    return CallbackFailure("account_inactive", OAuthCallbackErrors.AccountInactive);
                if (result.Status != GoogleSignInStatus.Success || result.UserId is null)
                    return CallbackFailure("provider_validation_failed", OAuthCallbackErrors.AuthFailed);

                var handoffCode = await _oauthTransactions.IssueHandoffCodeAsync(transaction.Id, result.UserId.Value, cancellationToken);
                return Redirect(_urlService.BuildFrontendCallbackUrl(handoffCode, transaction.FrontendState));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Google sign-in callback failed: {Reason}", "unexpected_error");
                return Redirect(_urlService.BuildFrontendCallbackErrorUrl(OAuthCallbackErrors.AuthFailed));
            }
        }

        // POST: /api/auth/google/exchange  { code, state, verifier }
        // Redeems the single-use application handoff code. Never accepts a Google authorization code.
        [HttpPost("google/exchange")]
        [EnableRateLimiting(AuthRateLimiting.ExchangePolicy)]
        [InvalidGrantOnInvalidModel]
        [ProducesResponseType(typeof(GoogleAuthResponseDto), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
        public async Task<IActionResult> GoogleExchange(
            [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] GoogleExchangeRequestDto? request,
            CancellationToken cancellationToken)
        {
            var redemption = await _oauthTransactions.RedeemHandoffAsync(
                OAuthProviders.Google, request?.Code, request?.State, request?.Verifier, cancellationToken);
            if (!redemption.Succeeded)
            {
                _logger.LogWarning("Google handoff exchange rejected: {Reason}", redemption.Failure);
                return InvalidGrant();
            }

            var session = await _authService.IssueGoogleSessionAsync(redemption.UserId!.Value);
            if (session == null)
            {
                _logger.LogWarning("Google handoff exchange rejected: {Reason}", "account_unavailable");
                return InvalidGrant();
            }

            return Ok(session);
        }

        private IActionResult InvalidGrant() => BadRequest(new { error = "invalid_grant" });

        private IActionResult CallbackFailure(string reason, string publicError)
        {
            _logger.LogWarning("Google sign-in callback rejected: {Reason}", reason);
            return Redirect(_urlService.BuildFrontendCallbackErrorUrl(publicError));
        }

        private bool HasDuplicateQueryValues(params string[] names) =>
            names.Any(name => Request.Query.TryGetValue(name, out var values) && values.Count > 1);
    }
}
