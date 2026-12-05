using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;

namespace CodeProject.AI.Server.Security
{
    /// <summary>
    /// Rejects cross-origin browser requests to management and diagnostic routes.
    /// This is defense in depth, not client authentication.
    /// </summary>
    public sealed class ManagementOriginGuard
    {
        private readonly RequestDelegate _next;

        /// <summary>Creates the management origin guard.</summary>
        public ManagementOriginGuard(RequestDelegate next) => _next = next;

        /// <summary>Checks sensitive requests before invoking the next middleware.</summary>
        public async Task InvokeAsync(HttpContext context)
        {
            bool sensitive = IsSensitive(context.Request.Path);
            if (sensitive)
            {
                // Set at response start so downstream middleware cannot accidentally cache diagnostics.
                context.Response.OnStarting(() =>
                {
                    context.Response.Headers["Cache-Control"] = "no-store";
                    return Task.CompletedTask;
                });
                // Also set immediately for non-hosted tests and early responses.
                context.Response.Headers["Cache-Control"] = "no-store";
            }
            if (sensitive && !IsAllowed(context.Request))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync("{\"success\":false,\"error\":\"Cross-origin management request blocked\"}");
                return;
            }

            await _next(context);
        }

        private static bool IsSensitive(PathString path) =>
            path.StartsWithSegments("/v1/module") ||
            path.StartsWithSegments("/v1/model") ||
            path.StartsWithSegments("/v1/settings") ||
            path.StartsWithSegments("/v1/server/settings") ||
            path.StartsWithSegments("/v1/server/mesh") ||
            path.StartsWithSegments("/v1/server/telemetry") ||
            path.StartsWithSegments("/v1/log") ||
            path.StartsWithSegments("/v1/status/paths") ||
            path.StartsWithSegments("/v1/server/status/paths") ||
            path.StartsWithSegments("/v1/status/system-status") ||
            path.StartsWithSegments("/v1/server/status/system-status");

        private static bool IsAllowed(HttpRequest request)
        {
            var fetchSite = request.Headers["Sec-Fetch-Site"];
            // Same-site is not necessarily same-origin (e.g. a different port).
            if (fetchSite.Count > 1 ||
                string.Equals(fetchSite.ToString(), "cross-site", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fetchSite.ToString(), "same-site", StringComparison.OrdinalIgnoreCase))
                return false;

            if (!request.Headers.TryGetValue("Origin", out var origins))
                return true; // Preserve existing non-browser clients and module workers.

            if (origins.Count != 1 ||
                !Uri.TryCreate(origins[0], UriKind.Absolute, out var origin) ||
                !Uri.TryCreate(request.Scheme + "://" + request.Host.Value, UriKind.Absolute, out var target))
                return false;

            return (origin.Scheme == "http" || origin.Scheme == "https") &&
                string.Equals(origin.Scheme, target.Scheme, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(origin.IdnHost, target.IdnHost, StringComparison.OrdinalIgnoreCase) &&
                origin.Port == target.Port &&
                origin.UserInfo.Length == 0 && origin.AbsolutePath == "/" &&
                origin.Query.Length == 0 && origin.Fragment.Length == 0;
        }
    }
}
