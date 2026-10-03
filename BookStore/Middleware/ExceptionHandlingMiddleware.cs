using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Hosting;
using System.Text.Json;

namespace BookStore.Middleware
{
    /// <summary>
    /// Catches unhandled exceptions from any layer, logs them as errors, and handles
    /// them appropriately for development, API/AJAX, and production environments.
    /// </summary>
    public class ExceptionHandlingMiddleware(
        RequestDelegate next,
        ILogger<ExceptionHandlingMiddleware> logger,
        IHostEnvironment env)
    {
        public async Task InvokeAsync(HttpContext context)
        {
            try
            {
                await next(context);
            }
            catch (Exception ex)
            {
                logger.LogError(ex,
                    "Unhandled exception on {Method} {Path}",
                    context.Request.Method,
                    context.Request.Path);

                if (env.IsDevelopment())
                {
                    // In Development, rethrow so developer diagnostics and stack traces are displayed
                    throw;
                }

                if (context.Response.HasStarted)
                {
                    return;
                }

                // If request is an AJAX or API/Webhook request, return JSON 500 error instead of 302 redirect
                var isAjax = context.Request.Headers["X-Requested-With"] == "XMLHttpRequest";
                var isJson = context.Request.Headers.Accept.Any(a => a?.Contains("application/json") == true)
                             || context.Request.ContentType?.Contains("application/json") == true
                             || context.Request.Path.StartsWithSegments("/Payment/Webhook");

                if (isAjax || isJson)
                {
                    context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                    context.Response.ContentType = "application/json";
                    await context.Response.WriteAsync(JsonSerializer.Serialize(new
                    {
                        success = false,
                        message = "An unexpected server error occurred. Please try again later."
                    }));
                    return;
                }

                context.Response.Redirect("/Home/Error");
            }
        }
    }
}
