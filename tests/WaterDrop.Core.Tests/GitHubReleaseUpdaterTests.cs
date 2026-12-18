using System.Net;
using System.Security.Cryptography;
using System.Text;
using WaterDrop.Core.Updates;
using Xunit;

namespace WaterDrop.Core.Tests;

public sealed class GitHubReleaseUpdaterTests : IDisposable
{
    private readonly string _tempDir;

    public GitHubReleaseUpdaterTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"waterdrop-upd-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void ParseReleaseJsonDetectsNewerVersionAndInstallerAssets()
    {
        const string json = """
            {
              "tag_name": "v1.2.0",
              "html_url": "https://github.com/mithulpranav24/waterdrop/releases/tag/v1.2.0",
              "body": "Faster Wi-Fi transfers.",
              "assets": [
                {
                  "name": "WaterDrop-Setup-1.2.0.exe",
                  "browser_download_url": "https://example.test/WaterDrop-Setup-1.2.0.exe"
                },
                {
                  "name": "SHA256SUMS.txt",
                  "browser_download_url": "https://example.test/SHA256SUMS.txt"
                }
              ]
            }
            """;

        UpdateCheckResult newer = GitHubReleaseUpdater.ParseReleaseJson(json, "1.0.0+abcdef");
        Assert.True(newer.IsUpdateAvailable);
        Assert.Equal("1.0.0", newer.CurrentVersion);
        Assert.Equal("1.2.0", newer.LatestVersion);
        Assert.Equal("WaterDrop-Setup-1.2.0.exe", newer.InstallerFileName);
        Assert.Equal("https://example.test/SHA256SUMS.txt", newer.ChecksumsDownloadUrl);

        UpdateCheckResult same = GitHubReleaseUpdater.ParseReleaseJson(json, "1.2.0");
        Assert.False(same.IsUpdateAvailable);
    }

    [Fact]
    public async Task CheckForUpdatesAsyncTreatsHttp404AsNoReleasePublishedYet()
    {
        using HttpClient client = new(new StubHttpHandler(string.Empty, []));
        UpdateCheckResult result = await GitHubReleaseUpdater.CheckForUpdatesAsync(client, "1.0.0");

        Assert.False(result.IsUpdateAvailable);
        Assert.Null(result.ErrorMessage);
        Assert.Equal("1.0.0", result.CurrentVersion);
    }

    [Fact]
    public async Task DownloadAndVerifyInstallerAsyncSucceedsOnValidHashAndRejectsMismatch()
    {
        byte[] validBytes = "MZ-fake-installer-binary"u8.ToArray();
        string validHash = Convert.ToHexStringLower(SHA256.HashData(validBytes));
        string validSums = $"{validHash}  WaterDrop-Setup-1.2.0.exe\n";

        UpdateCheckResult update = new(
            true,
            "1.0.0",
            "1.2.0",
            "Notes",
            "https://example.test/release",
            "https://example.test/WaterDrop-Setup-1.2.0.exe",
            "WaterDrop-Setup-1.2.0.exe",
            "https://example.test/SHA256SUMS.txt");

        using HttpClient goodClient = new(new StubHttpHandler(
            validSums,
            validBytes));

        string verifiedPath = await GitHubReleaseUpdater.DownloadAndVerifyInstallerAsync(
            goodClient,
            update,
            _tempDir);

        Assert.True(File.Exists(verifiedPath));
        Assert.Equal(validBytes, await File.ReadAllBytesAsync(verifiedPath));

        string sumsWithBom = $"\uFEFF{validHash}  WaterDrop-Setup-1.2.0.exe\n";
        Assert.Equal(validHash, GitHubReleaseUpdater.ParseSha256Sums(sumsWithBom, "WaterDrop-Setup-1.2.0.exe"));

        string badSums = $"{new string('0', 64)}  WaterDrop-Setup-1.2.0.exe\n";
        using HttpClient tamperedClient = new(new StubHttpHandler(
            badSums,
            validBytes));

        string mismatchDir = Path.Combine(_tempDir, "mismatch");
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            GitHubReleaseUpdater.DownloadAndVerifyInstallerAsync(tamperedClient, update, mismatchDir));
        Assert.Empty(Directory.EnumerateFiles(mismatchDir));
    }

    [Fact]
    public async Task LoopbackHttpServerEndToEndCheckAndDownloadReportsProgressAndVerifiesHash()
    {
        byte[] installerPayload = new byte[256 * 1024];
        Random.Shared.NextBytes(installerPayload);
        string sha256 = Convert.ToHexStringLower(SHA256.HashData(installerPayload));
        string sumsBody = $"{sha256}  WaterDrop-Setup-1.1.0.exe\n";

        using HttpListener listener = new();
        int port;
        for (port = 48900; port < 49000; port++)
        {
            listener.Prefixes.Clear();
            listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            try
            {
                listener.Start();
                break;
            }
            catch (HttpListenerException)
            {
            }
        }

        string baseUrl = $"http://127.0.0.1:{port}/";
        string releaseJson = $$"""
            {
              "tag_name": "v1.1.0",
              "html_url": "{{baseUrl}}release",
              "body": "Loopback test release",
              "assets": [
                {
                  "name": "WaterDrop-Setup-1.1.0.exe",
                  "browser_download_url": "{{baseUrl}}WaterDrop-Setup-1.1.0.exe"
                },
                {
                  "name": "SHA256SUMS.txt",
                  "browser_download_url": "{{baseUrl}}SHA256SUMS.txt"
                }
              ]
            }
            """;

        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(10));
        Task serverTask = Task.Run(async () =>
        {
            for (int i = 0; i < 3; i++)
            {
                HttpListenerContext ctx = await listener.GetContextAsync().WaitAsync(cts.Token);
                string path = ctx.Request.Url?.AbsolutePath ?? "/";
                byte[] body = path switch
                {
                    "/latest.json" => Encoding.UTF8.GetBytes(releaseJson),
                    "/SHA256SUMS.txt" => Encoding.UTF8.GetBytes(sumsBody),
                    "/WaterDrop-Setup-1.1.0.exe" => installerPayload,
                    _ => []
                };

                ctx.Response.StatusCode = body.Length > 0 ? 200 : 404;
                ctx.Response.ContentLength64 = body.Length;
                await ctx.Response.OutputStream.WriteAsync(body, cts.Token);
                ctx.Response.Close();
            }
        }, cts.Token);

        using HttpClient httpClient = new();
        UpdateCheckResult check = await GitHubReleaseUpdater.CheckForUpdatesAsync(
            httpClient,
            "1.0.0",
            $"{baseUrl}latest.json",
            cts.Token);

        Assert.True(check.IsUpdateAvailable);
        Assert.Equal("1.1.0", check.LatestVersion);

        List<double> progressReports = [];
        string downloadedPath = await GitHubReleaseUpdater.DownloadAndVerifyInstallerAsync(
            httpClient,
            check,
            Path.Combine(_tempDir, "loopback-dl"),
            new SyncProgress<double>(progressReports.Add),
            cts.Token);

        await serverTask;
        Assert.True(File.Exists(downloadedPath));
        Assert.Equal(installerPayload, await File.ReadAllBytesAsync(downloadedPath));
        Assert.Contains(100.0, progressReports);
    }

    private sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private sealed class StubHttpHandler(string sumsContent, byte[] installerBytes) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string url = request.RequestUri?.ToString() ?? string.Empty;
            if (url.EndsWith("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(sumsContent, Encoding.UTF8, "text/plain")
                });
            }

            if (url.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(installerBytes)
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
