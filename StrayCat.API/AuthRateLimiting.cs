using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace StrayCat.API
{
    /// <summary>Per-client-IP fixed-window limits for the OAuth start and handoff exchange endpoints.</summary>
    public static class AuthRateLimiting
    {
        public const string StartPolicy = "auth-start";
        public const string ExchangePolicy = "auth-exchange";

        public static IServiceCollection AddAuthRateLimiting(this IServiceCollection services)
        {
            return services.AddRateLimiter(options =>
            {
                options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
                options.AddPolicy(StartPolicy, context => Partition(context, "RateLimiting:AuthStartPerMinute", 20));
                options.AddPolicy(ExchangePolicy, context => Partition(context, "RateLimiting:AuthExchangePerMinute", 20));
            });
        }

        private static RateLimitPartition<string> Partition(HttpContext context, string key, int defaultLimit)
        {
            var configuration = context.RequestServices.GetRequiredService<IConfiguration>();
            var limit = configuration.GetValue(key, defaultLimit);
            // NOTE: behind a reverse proxy RemoteIpAddress is the proxy unless ForwardedHeaders is configured.
            var client = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            return RateLimitPartition.GetFixedWindowLimiter(client, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = Math.Max(1, limit),
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            });
        }
    }
}
