using System.Security.Cryptography;
using System.Text.Json;

namespace WaterDrop.Core.Updates;

/// <summary>
/// Result of querying GitHub Releases for a newer WaterDrop release.
/// </summary>
public sealed record UpdateCheckResult(
    bool IsUpdateAvailable,
    string CurrentVersion,
    string? LatestVersion = null,
    string? ReleaseNotes = null,
    string? ReleasePageUrl = null,
    string? InstallerDownloadUrl = null,
    string? InstallerFileName = null,
    string? ChecksumsDownloadUrl = null,
    string? ErrorMessage = null);

/// <summary>
/// Checks GitHub Releases for newer WaterDrop versions and verifies downloaded installers via SHA256SUMS.txt.
/// </summary>
public static class GitHubReleaseUpdater
{
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/mithulpranav24/waterdrop/releases/latest";
    public const string ReleasesPageUrl = "https://github.com/mithulpranav24/waterdrop/releases";

    /// <summary>
    /// Queries GitHub Releases for the latest release and compares it against <paramref name="currentVersion"/>.
    /// </summary>
    public static async Task<UpdateCheckResult> CheckForUpdatesAsync(
        HttpClient httpClient,
        string currentVersion,
        string? releaseApiUrl = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(httpClient);

        string targetUrl = string.IsNullOrWhiteSpace(releaseApiUrl) ? LatestReleaseApiUrl : releaseApiUrl;

        try
        {
            using HttpRequestMessage request = new(HttpMethod.Get, targetUrl);
            request.Headers.UserAgent.ParseAdd($"WaterDrop/{NormalizeVersionString(currentVersion)}");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");

            using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                return new UpdateCheckResult(
                    false,
                    NormalizeVersionString(currentVersion));
            }

            if (!response.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(
                    false,
                    currentVersion,
                    ErrorMessage: $"GitHub update check returned HTTP {(int)response.StatusCode}.");
            }

            string json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return ParseReleaseJson(json, currentVersion);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return new UpdateCheckResult(
                false,
                currentVersion,
                ErrorMessage: $"Unable to check for updates: {ex.Message}");
        }
    }

    /// <summary>
    /// Parses a GitHub release JSON payload and determines whether a newer installer is available.
    /// </summary>
    public static UpdateCheckResult ParseReleaseJson(string json, string currentVersion)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;

        string? tagName = root.TryGetProperty("tag_name", out JsonElement tagEl) ? tagEl.GetString() : null;
        string? htmlUrl = root.TryGetProperty("html_url", out JsonElement htmlEl) ? htmlEl.GetString() : ReleasesPageUrl;
        string? body = root.TryGetProperty("body", out JsonElement bodyEl) ? bodyEl.GetString() : null;

        if (string.IsNullOrWhiteSpace(tagName))
        {
            return new UpdateCheckResult(false, currentVersion, ErrorMessage: "Release response did not include a tag_name.");
        }

        string normalizedLatest = NormalizeVersionString(tagName);
        bool isNewer = IsNewerVersion(currentVersion, normalizedLatest);

        string? installerUrl = null;
        string? installerName = null;
        string? sumsUrl = null;

        if (root.TryGetProperty("assets", out JsonElement assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement asset in assetsEl.EnumerateArray())
            {
                string? name = asset.TryGetProperty("name", out JsonElement nameEl) ? nameEl.GetString() : null;
                string? downloadUrl = asset.TryGetProperty("browser_download_url", out JsonElement urlEl) ? urlEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(downloadUrl))
                {
                    continue;
                }

                if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                    name.Contains("WaterDrop-Setup", StringComparison.OrdinalIgnoreCase))
                {
                    installerName = name;
                    installerUrl = downloadUrl;
                }
                else if (string.Equals(name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                {
                    sumsUrl = downloadUrl;
                }
            }
        }

        return new UpdateCheckResult(
            isNewer,
            NormalizeVersionString(currentVersion),
            normalizedLatest,
            body,
            htmlUrl,
            installerUrl,
            installerName,
            sumsUrl);
    }

    /// <summary>
    /// Downloads the installer and SHA256SUMS.txt, verifies the SHA-256 digest, and returns the verified local .exe path.
    /// </summary>
    public static async Task<string> DownloadAndVerifyInstallerAsync(
        HttpClient httpClient,
        UpdateCheckResult update,
        string destinationDirectory,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(update);

        if (string.IsNullOrWhiteSpace(update.InstallerDownloadUrl) || string.IsNullOrWhiteSpace(update.InstallerFileName))
        {
            throw new InvalidOperationException("Release does not include a Windows installer asset.");
        }

        if (string.IsNullOrWhiteSpace(update.ChecksumsDownloadUrl))
        {
            throw new InvalidOperationException("Release does not include SHA256SUMS.txt for installer verification.");
        }

        Directory.CreateDirectory(destinationDirectory);
        string safeFileName = Path.GetFileName(update.InstallerFileName);
        string finalPath = Path.Combine(destinationDirectory, safeFileName);
        string partPath = $"{finalPath}.{Guid.NewGuid():N}.download";

        try
        {
            using HttpRequestMessage sumsRequest = new(HttpMethod.Get, update.ChecksumsDownloadUrl);
            sumsRequest.Headers.UserAgent.ParseAdd($"WaterDrop/{NormalizeVersionString(update.CurrentVersion)}");
            using HttpResponseMessage sumsResponse = await httpClient.SendAsync(sumsRequest, cancellationToken).ConfigureAwait(false);
            sumsResponse.EnsureSuccessStatusCode();
            string sumsContent = await sumsResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            string? expectedHash = ParseSha256Sums(sumsContent, safeFileName);
            if (string.IsNullOrWhiteSpace(expectedHash))
            {
                throw new InvalidDataException($"SHA256SUMS.txt does not contain an entry for '{safeFileName}'.");
            }

            using HttpRequestMessage installerRequest = new(HttpMethod.Get, update.InstallerDownloadUrl);
            installerRequest.Headers.UserAgent.ParseAdd($"WaterDrop/{NormalizeVersionString(update.CurrentVersion)}");
            using HttpResponseMessage response = await httpClient.SendAsync(
                installerRequest,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            long? totalBytes = response.Content.Headers.ContentLength;
            await using Stream remoteStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (FileStream fileStream = new(
                partPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                byte[] buffer = new byte[81920];
                long downloaded = 0;
                int lastReportedPercent = -1;
                int read;
                while ((read = await remoteStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await fileStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    downloaded += read;
                    if (totalBytes is > 0 && progress is not null)
                    {
                        double pct = Math.Clamp((double)downloaded / totalBytes.Value * 100.0, 0.0, 100.0);
                        int wholePct = (int)pct;
                        if (wholePct != lastReportedPercent)
                        {
                            lastReportedPercent = wholePct;
                            progress.Report(pct);
                        }
                    }
                }
            }

            string actualHash;
            await using (FileStream verifyStream = File.OpenRead(partPath))
            {
                byte[] digest = await SHA256.HashDataAsync(verifyStream, cancellationToken).ConfigureAwait(false);
                actualHash = Convert.ToHexStringLower(digest);
            }

            if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Downloaded update failed SHA-256 integrity verification.");
            }

            File.Move(partPath, finalPath, overwrite: true);
            progress?.Report(100.0);
            return finalPath;
        }
        catch
        {
            TryDeleteFile(partPath);
            throw;
        }
    }

    /// <summary>
    /// Extracts the expected SHA-256 hex digest for <paramref name="targetFileName"/> from a SHA256SUMS.txt file.
    /// </summary>
    public static string? ParseSha256Sums(string sumsContent, string targetFileName)
    {
        if (string.IsNullOrWhiteSpace(sumsContent) || string.IsNullOrWhiteSpace(targetFileName))
        {
            return null;
        }

        string[] lines = sumsContent.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        foreach (string rawLine in lines)
        {
            string line = rawLine.Trim().TrimStart('\uFEFF');
            if (line.Length < 66)
            {
                continue;
            }

            int separatorIndex = line.IndexOf(' ', StringComparison.Ordinal);
            if (separatorIndex != 64)
            {
                continue;
            }

            string hashPart = line[..64];
            string filePart = line[(separatorIndex + 1)..].Trim().TrimStart('*');
            if (string.Equals(Path.GetFileName(filePart), targetFileName, StringComparison.OrdinalIgnoreCase))
            {
                return hashPart.ToLowerInvariant();
            }
        }

        return null;
    }

    /// <summary>
    /// Returns true if <paramref name="latestVersion"/> is strictly greater than <paramref name="currentVersion"/>.
    /// </summary>
    public static bool IsNewerVersion(string currentVersion, string latestVersion) =>
        TryParseSemanticVersion(currentVersion, out Version? current) &&
        TryParseSemanticVersion(latestVersion, out Version? latest) &&
        latest > current;

    /// <summary>
    /// Normalizes a tag/version string (strips leading 'v' and '+commit' metadata).
    /// </summary>
    public static string NormalizeVersionString(string version)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return "0.0.0";
        }

        string trimmed = version.Trim().TrimStart('v', 'V');
        int plusIndex = trimmed.IndexOf('+', StringComparison.Ordinal);
        if (plusIndex >= 0)
        {
            trimmed = trimmed[..plusIndex];
        }

        int dashIndex = trimmed.IndexOf('-', StringComparison.Ordinal);
        if (dashIndex >= 0)
        {
            trimmed = trimmed[..dashIndex];
        }

        return trimmed;
    }

    /// <summary>
    /// Parses a major.minor.patch(.build) version string into a <see cref="Version"/>.
    /// </summary>
    public static bool TryParseSemanticVersion(string versionText, out Version? version)
    {
        string normalized = NormalizeVersionString(versionText);
        if (Version.TryParse(normalized, out Version? parsed))
        {
            int build = parsed.Build < 0 ? 0 : parsed.Build;
            int rev = parsed.Revision < 0 ? 0 : parsed.Revision;
            version = new Version(parsed.Major, parsed.Minor, build, rev);
            return true;
        }

        version = null;
        return false;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Ignore best-effort temp cleanup failures.
        }
    }
}
