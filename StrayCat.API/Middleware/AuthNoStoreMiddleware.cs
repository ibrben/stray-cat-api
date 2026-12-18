namespace StrayCat.API.Middleware
{
    /// <summary>
    /// Marks every /auth/* response (including redirects, errors and rate-limit rejections) as non-cacheable.
    /// </summary>
    public class AuthNoStoreMiddleware
    {
        private readonly RequestDelegate _next;

        public AuthNoStoreMiddleware(RequestDelegate next)
        {
            _next = next;
        }

        public static bool IsAuthPath(PathString path) =>
            path.StartsWithSegments("/auth", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWithSegments("/api/auth", StringComparison.OrdinalIgnoreCase);

        public Task InvokeAsync(HttpContext context)
        {
            if (IsAuthPath(context.Request.Path))
            {
                context.Response.OnStarting(() =>
                {
                    context.Response.Headers.CacheControl = "no-store";
                    context.Response.Headers.Pragma = "no-cache";
                    return Task.CompletedTask;
                });
            }
            return _next(context);
        }
    }
}
