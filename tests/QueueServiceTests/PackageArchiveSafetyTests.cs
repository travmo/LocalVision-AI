using System;
using System.IO;
using System.IO.Compression;
using CodeProject.AI.Server.Security;
using Xunit;

public class PackageArchiveSafetyTests
{
    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("nested/../../outside.txt")]
    [InlineData("..\\outside.txt")]
    [InlineData("/absolute.txt")]
    [InlineData("C:/absolute.txt")]
    public void RejectsUnsafePathsBeforeWritingAnyFiles(string name)
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            using var data = new MemoryStream();
            using (var zip = new ZipArchive(data, ZipArchiveMode.Create, true))
            {
                zip.CreateEntry("safe.txt");
                zip.CreateEntry(name);
            }
            data.Position = 0;
            using var archive = new ZipArchive(data, ZipArchiveMode.Read);
            Assert.Throws<InvalidDataException>(() => PackageArchiveSafety.Extract(archive, root));
            Assert.False(Directory.Exists(root));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void ExtractsNestedFilesAndRejectsDuplicatePaths()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            using var data = new MemoryStream();
            using (var zip = new ZipArchive(data, ZipArchiveMode.Create, true))
            {
                using var writer = new StreamWriter(zip.CreateEntry("nested/file.txt").Open());
                writer.Write("hello");
            }
            data.Position = 0;
            using (var archive = new ZipArchive(data, ZipArchiveMode.Read, true))
                Assert.Single(PackageArchiveSafety.Extract(archive, root));
            Assert.Equal("hello", File.ReadAllText(Path.Combine(root, "nested", "file.txt")));

            using var duplicate = new MemoryStream();
            using (var zip = new ZipArchive(duplicate, ZipArchiveMode.Create, true))
            {
                zip.CreateEntry("a.txt");
                zip.CreateEntry("A.txt");
            }
            duplicate.Position = 0;
            using var bad = new ZipArchive(duplicate, ZipArchiveMode.Read);
            Assert.Throws<InvalidDataException>(() => PackageArchiveSafety.Extract(bad, root));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void RejectsSymbolicLinkArchiveEntries()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        using var data = new MemoryStream();
        using (var zip = new ZipArchive(data, ZipArchiveMode.Create, true))
            zip.CreateEntry("link").ExternalAttributes = unchecked((int)0xA0000000);
        data.Position = 0;
        using var archive = new ZipArchive(data, ZipArchiveMode.Read);
        Assert.Throws<InvalidDataException>(() => PackageArchiveSafety.Extract(archive, root));
        Assert.False(Directory.Exists(root));
    }

    [Theory]
    [InlineData("ObjectDetectionYOLOv5Net", true)]
    [InlineData("module-1.2", true)]
    [InlineData("../outside", false)]
    [InlineData("..", false)]
    [InlineData("/absolute", false)]
    [InlineData("folder\\child", false)]
    public void ValidatesModuleIds(string id, bool expected) =>
        Assert.Equal(expected, PackageArchiveSafety.IsSafeModuleId(id));
}
