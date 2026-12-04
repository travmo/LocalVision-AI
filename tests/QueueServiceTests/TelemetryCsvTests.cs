using System.Text;
using System.Text.Json;
using CodeProject.AI.Server.Backend;
using Xunit;
namespace QueueServiceTests
{
    public class TelemetryCsvTests
    {
        [Fact]
        public void ExportsOriginalCountsAndEscapesFormulaText()
        {
            var csv = new TelemetryCsv("inference","=test");
            csv.Add(JsonSerializer.SerializeToElement(new { minuteUtc="2026-12-04T12:00:00Z",
                series="=test",requests=3,successes=2,totalMs=450,maxMs=200 }),"archive");
            string result = Encoding.UTF8.GetString(csv.ToBytes());
            Assert.Contains("archive,\"'=test\",3,2,1,150,200",result);
            Assert.Equal("\"a,\"\"b\"\"\"",TelemetryCsv.Escape("a,\"b\""));
        }

        [Fact]
        public void MissingWorkerCpuIsBlankAndIdentityIsPreserved()
        {
            var csv = new TelemetryCsv("workers",null);
            csv.Add(JsonSerializer.SerializeToElement(new { timestampUtc="2026-12-04T12:00:00Z",
                workers=new[] { new { moduleId="YOLO",pid=45,startedUtc="2026-12-04T10:00:00Z",
                    workingSetBytes=123, cpuPercent=(double?)null,observedReplacements=0 } } }),"live");
            string result = Encoding.UTF8.GetString(csv.ToBytes());
            Assert.Contains("live,\"YOLO\",45,\"2026-12-04T10:00:00Z\",123,,0",result);
        }
    }
}
