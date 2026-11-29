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
        private readonly ResourceTelemetry _resources;

        /// <summary>Initializes the telemetry endpoint.</summary>
        public PerformanceTelemetryController(PerformanceTelemetry telemetry, ResourceTelemetry resources)
        {
            _telemetry = telemetry;
            _resources = resources;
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

        /// <summary>Returns server-process CPU and memory history.</summary>
        [HttpGet("resources")]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public IActionResult Resources([FromQuery] int minutes = 60)
        {
            if (minutes < 1 || minutes > 1440)
                return BadRequest("Specify a window from 1 to 1440 minutes.");
            return Ok(_resources.Snapshot(minutes));
        }
    }
}
