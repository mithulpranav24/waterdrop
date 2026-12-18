using WaterDrop.Core.Transfer;
using Xunit;

namespace WaterDrop.Core.Tests;

public sealed class TransferPathValidatorTests
{
    [Fact]
    public void ResolveSafeDestinationPathAllowsNestedRelativePaths()
    {
        string root = Path.Combine(Path.GetTempPath(), "waterdrop-path-test");
        string resolved = TransferPathValidator.ResolveSafeDestinationPath(root, @"Photos\2026/Trip\beach.jpg");

        Assert.StartsWith(Path.GetFullPath(root), resolved, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(Path.Combine("Photos", "2026", "Trip", "beach.jpg"), resolved, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("../secret.txt")]
    [InlineData(@"foo\..\..\secret.txt")]
    [InlineData("./file.txt")]
    [InlineData("/etc/passwd")]
    [InlineData(@"\Windows\System32\cmd.exe")]
    [InlineData(@"C:\temp\evil.txt")]
    [InlineData(@"\\server\share\file.txt")]
    [InlineData("CON")]
    [InlineData("folder/NUL.txt")]
    [InlineData("folder/file.")]
    [InlineData("folder/file ")]
    [InlineData("folder//file.txt")]
    [InlineData("folder/bad:stream.txt")]
    public void ResolveSafeDestinationPathRejectsUnsafePaths(string unsafeRelativePath)
    {
        string root = Path.Combine(Path.GetTempPath(), "waterdrop-path-test");
        Assert.Throws<InvalidDataException>(() =>
            TransferPathValidator.ResolveSafeDestinationPath(root, unsafeRelativePath));
    }

    [Fact]
    public void ResolveUniquePathAppendsIncrementalSuffixWhenFileExists()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"waterdrop-unique-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            string baseFile = Path.Combine(tempDir, "report.pdf");
            File.WriteAllText(baseFile, "v1");
            File.WriteAllText(Path.Combine(tempDir, "report (1).pdf"), "v2");

            string unique = TransferPathValidator.ResolveUniquePath(baseFile);
            Assert.Equal(Path.Combine(tempDir, "report (2).pdf"), unique);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
