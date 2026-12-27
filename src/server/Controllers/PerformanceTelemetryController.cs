using System;
using System.Threading;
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

        /// <summary>Returns older archived points separately from the live 24-hour API.</summary>
        [HttpGet("archive")]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public IActionResult Archive([FromServices] TelemetryHistoryReader reader, [FromQuery] string? series = null,
            [FromQuery] int minutes = 60, CancellationToken cancellationToken = default)
        {
            if (minutes < 1 || minutes > 43200 || (series is not null && series.Length > 100))
                return BadRequest("Specify a window from 1 to 43200 minutes and an optional series.");
            var now = DateTime.UtcNow;
            var live = System.Text.Json.JsonSerializer.SerializeToElement(_telemetry.Snapshot());
            try
            {
                return Ok(reader.Read(series, minutes, now, live.GetProperty("startedUtc").GetDateTime(), cancellationToken));
            }
            catch (InvalidOperationException) { return StatusCode(503, "Historical query temporarily unavailable."); }
        }

        /// <summary>Returns advisory seven-day memory trends for the currently observed worker identities.</summary>
        [HttpGet("memory-trends")]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public IActionResult MemoryTrends([FromServices] TelemetryHistoryReader reader, CancellationToken cancellationToken = default)
        {
            var live = System.Text.Json.JsonSerializer.SerializeToElement(_resources.Snapshot(1440));
            var captured = live.GetProperty("capturedUtc").GetDateTime();
            try { return Ok(reader.MemoryTrends(live, captured, cancellationToken)); }
            catch (InvalidOperationException) { return StatusCode(503, "Historical query temporarily unavailable."); }
        }

        /// <summary>Downloads raw minute-level telemetry for a bounded time window.</summary>
        [HttpGet("export")]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public IActionResult Export([FromServices] TelemetryHistoryReader reader, [FromQuery] string kind = "resources",
            [FromQuery] string? series = null, [FromQuery] int minutes = 60, CancellationToken cancellationToken = default)
        {
            if (minutes < 1 || minutes > 43200 || (kind != "resources" && kind != "workers" && kind != "inference") ||
                (kind == "inference" && (string.IsNullOrWhiteSpace(series) || series.Length > 100)))
                return BadRequest("Invalid telemetry export type, series or window.");
            var live = System.Text.Json.JsonSerializer.SerializeToElement(kind == "inference"
                ? _telemetry.History(series!, Math.Min(minutes,1440)) : _resources.Snapshot(Math.Min(minutes,1440)));
            var summary = System.Text.Json.JsonSerializer.SerializeToElement(_telemetry.Snapshot());
            var captured = live.GetProperty("capturedUtc").GetDateTime();
            try
            {
                var bytes = reader.ExportCsv(kind,series,minutes,captured,summary.GetProperty("startedUtc").GetDateTime(),
                    live.GetProperty("points"),cancellationToken);
                return File(bytes,"text/csv; charset=utf-8","localvision-"+kind+"-"+captured.ToString("yyyyMMdd-HHmmss")+".csv");
            }
            catch (InvalidOperationException) { return StatusCode(503,"Telemetry export temporarily unavailable."); }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Text.Json.JsonException
                or FormatException or System.Collections.Generic.KeyNotFoundException)
            { return StatusCode(503,"Telemetry export incomplete or exceeds limits; try a shorter window."); }
        }

        /// <summary>
        /// The soak-test report: one row per day and how each stability criterion stands, built
        /// from the telemetry archive and stability events kept in the data folder. The window
        /// starts at the last server start unless <paramref name="since"/> is given.
        /// </summary>
        [HttpGet("~/v1/server/stability")]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public IActionResult Stability([FromServices] StabilityReportReader reader, [FromQuery] DateTime? since = null,
            [FromQuery] string? tz = null, [FromQuery] int days = 7, [FromQuery] string? format = null,
            CancellationToken cancellationToken = default)
        {
            if (days < 1 || days > 30 || (tz?.Length ?? 0) > 64)
                return BadRequest("Use days from 1 to 30 and a valid time zone name.");

            try
            {
                DateTime? sinceUtc = since is DateTime s ? (s.Kind == DateTimeKind.Unspecified
                    ? DateTime.SpecifyKind(s, DateTimeKind.Utc) : s.ToUniversalTime()) : null;
                StabilityReportResult report = reader.Build(sinceUtc, tz, days, cancellationToken);
                if (string.Equals(format, "csv", StringComparison.OrdinalIgnoreCase))
                    return File(System.Text.Encoding.UTF8.GetBytes(StabilityReport.ToCsv(report)), "text/csv; charset=utf-8",
                                "localvision-stability-" + report.GeneratedUtc.ToString("yyyyMMdd-HHmm") + ".csv");
                return Ok(report);
            }
            catch (InvalidOperationException)
            {
                return StatusCode(503, "A stability report is already being built; try again shortly.");
            }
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
