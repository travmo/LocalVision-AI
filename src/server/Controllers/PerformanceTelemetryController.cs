using Microsoft.AspNetCore.Mvc;
using CodeProject.AI.Server.Backend;

namespace CodeProject.AI.Server.Controllers
{
    /// <summary>Read-only process-lifetime vision performance statistics.</summary>
    [ApiController]
    [Route("v1/server/telemetry")]
    public sealed class PerformanceTelemetryController : ControllerBase
    {
        private readonly PerformanceTelemetry _telemetry;

        /// <summary>Initializes the telemetry endpoint.</summary>
        public PerformanceTelemetryController(PerformanceTelemetry telemetry)
        {
            _telemetry = telemetry;
        }

        /// <summary>Returns a bounded aggregate snapshot; no request content is included.</summary>
        [HttpGet]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public IActionResult Get() => Ok(_telemetry.Snapshot());
    }
}
