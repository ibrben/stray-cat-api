using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace StrayCat.API.Filters
{
    /// <summary>
    /// Replaces the automatic [ApiController] validation response (which echoes field details) with the
    /// generic OAuth <c>invalid_grant</c> error. Runs before ModelStateInvalidFilter (Order -2000).
    /// </summary>
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class InvalidGrantOnInvalidModelAttribute : ActionFilterAttribute
    {
        public InvalidGrantOnInvalidModelAttribute()
        {
            Order = -3000;
        }

        public override void OnActionExecuting(ActionExecutingContext context)
        {
            if (!context.ModelState.IsValid)
                context.Result = new BadRequestObjectResult(new { error = "invalid_grant" });
        }
    }
}
