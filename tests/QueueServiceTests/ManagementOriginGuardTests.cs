using System.Threading.Tasks;
using CodeProject.AI.Server.Security;
using Microsoft.AspNetCore.Http;
using Xunit;

public class ManagementOriginGuardTests
{
    private static async Task AssertRequest(string path, string? origin, string? site, bool allowed,
                                            string method = "POST")
    {
        var context = new DefaultHttpContext();
        context.Request.Scheme = "http";
        context.Request.Host = new HostString("localvision.test", 32168);
        context.Request.Path = path;
        context.Request.Method = method;
        if (origin != null) context.Request.Headers["Origin"] = origin;
        if (site != null) context.Request.Headers["Sec-Fetch-Site"] = site;
        bool reached = false;
        var guard = new ManagementOriginGuard(_ => { reached = true; return Task.CompletedTask; });
        await guard.InvokeAsync(context);
        Assert.Equal(allowed, reached);
        Assert.Equal(allowed ? 200 : 403, context.Response.StatusCode);
        bool sensitive = path.StartsWith("/v1/module/", System.StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/v1/model/") || path.StartsWith("/v1/settings") ||
            path.StartsWith("/v1/server/settings") || path.StartsWith("/v1/server/mesh/") ||
            path.StartsWith("/v1/log/") || path.StartsWith("/v1/status/paths") ||
            path.StartsWith("/v1/server/status/system-status") || path.StartsWith("/v1/server/telemetry");
        Assert.Equal(sensitive ? "no-store" : "", context.Response.Headers["Cache-Control"].ToString());
    }

    [Theory]
    [InlineData("/v1/module/install/example/1.0")]
    [InlineData("/v1/MODULE/upload")]
    [InlineData("/v1/model/download/example/file/models")]
    [InlineData("/v1/settings")]
    [InlineData("/v1/server/settings/example")]
    [InlineData("/v1/server/mesh/setting")]
    [InlineData("/v1/log/list")]
    [InlineData("/v1/status/paths")]
    [InlineData("/v1/server/status/system-status")]
    [InlineData("/v1/server/telemetry/export")]
    public async Task RejectsForeignOriginsOnSensitiveRoutes(string path)
    {
        await AssertRequest(path, "https://other.test", "cross-site", false);
        await AssertRequest(path, "http://localvision.test:32169", "same-site", false);
        await AssertRequest(path, "null", null, false);
        await AssertRequest(path, null, "cross-site", false);
        await AssertRequest(path, "http://localvision.test:32168", "same-origin", true);
        await AssertRequest(path, null, null, true);
    }

    [Theory]
    [InlineData("/v1/vision/detection")]
    [InlineData("/v1/vision/custom/IPcam-general")]
    [InlineData("/v1/queue/example")]
    [InlineData("/v1/server/status/ping")]
    [InlineData("/v1/module-other")]
    public async Task LeavesOtherRoutesUnchanged(string path) =>
        await AssertRequest(path, "https://other.test", "cross-site", true);

    [Fact]
    public async Task RejectsForeignPreflightAndAllowsSameOriginDiagnostics()
    {
        await AssertRequest("/v1/server/settings", "https://other.test", null, false, "OPTIONS");
        await AssertRequest("/v1/server/telemetry", "http://localvision.test:32168", "same-origin", true, "GET");
        await AssertRequest("/v1/server/telemetry", null, null, true, "GET");
        await AssertRequest("/v1/server/settings", "http://localvision.test:32168/path", null, false);
        await AssertRequest("/v1/server/settings", "http://localvision.test:32168@other.test", null, false);
    }
}
