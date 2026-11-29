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

        /// <summary>Returns up to 24 hours of one-minute performance aggregates for a series.</summary>
        [HttpGet("history")]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public IActionResult History([FromQuery] string series, [FromQuery] int minutes = 60)
        {
            if (string.IsNullOrWhiteSpace(series) || series.Length > 100 || minutes < 1 || minutes > 1440)
                return BadRequest("Specify a series name and a window from 1 to 1440 minutes.");
            return Ok(_telemetry.History(series, minutes));
        }
    }
}
