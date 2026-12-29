using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace Stackroot.App.Services.AppUpdate;

public sealed record AppReleaseInfo(
    string Version,
    string InstallerDownloadUrl,
    string TagName,
    string? ExpectedSha256 = null);

public sealed class GitHubAppReleaseClient
{
    private const string DefaultRepo = "mngez/stackroot";
    private static readonly TimeSpan MetadataTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ReadStallTimeout = TimeSpan.FromSeconds(60);
    private static readonly HttpClient HttpClient = new()
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    static GitHubAppReleaseClient()
    {
        HttpClient.DefaultRequestHeaders.UserAgent.ParseAdd("Stackroot");
        HttpClient.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    public async Task<AppReleaseInfo?> GetLatestReleaseAsync(
        string repo = DefaultRepo,
        CancellationToken cancellationToken = default)
    {
        using var metadataCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        metadataCts.CancelAfter(MetadataTimeout);
        var token = metadataCts.Token;

        using var response = await HttpClient
            .GetAsync($"https://api.github.com/repos/{repo}/releases/latest", token)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: token)
            .ConfigureAwait(false);

        var root = document.RootElement;
        if (!root.TryGetProperty("tag_name", out var tagElement))
        {
            return null;
        }

        var tagName = tagElement.GetString();
        if (string.IsNullOrWhiteSpace(tagName))
        {
            return null;
        }

        if (!AppVersion.TryParse(tagName, out var version))
        {
            return null;
        }

        var versionLabel = version.Build >= 0
            ? version.ToString(3)
            : $"{version.Major}.{version.Minor}.0";
        string? downloadUrl = null;
        string? expectedSha256 = null;
        string? checksumsUrl = null;
        var expectedName = $"Stackroot-Setup-{versionLabel}.exe";

        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                if (!asset.TryGetProperty("name", out var nameElement))
                {
                    continue;
                }

                var name = nameElement.GetString();
                if (string.Equals(name, expectedName, StringComparison.OrdinalIgnoreCase))
                {
                    if (asset.TryGetProperty("browser_download_url", out var urlElement))
                    {
                        downloadUrl = urlElement.GetString();
                    }

                    if (asset.TryGetProperty("digest", out var digestElement)
                        && digestElement.ValueKind == JsonValueKind.String)
                    {
                        var digest = digestElement.GetString();
                        if (!string.IsNullOrWhiteSpace(digest)
                            && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                        {
                            expectedSha256 = digest["sha256:".Length..].Trim();
                        }
                    }
                }
                else if (string.Equals(name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase)
                         && asset.TryGetProperty("browser_download_url", out var sumsElement))
                {
                    checksumsUrl = sumsElement.GetString();
                }
            }
        }

        if (string.IsNullOrWhiteSpace(downloadUrl) || !IsAllowedReleaseDownloadUrl(downloadUrl))
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(expectedSha256)
            && !string.IsNullOrWhiteSpace(checksumsUrl)
            && IsAllowedReleaseDownloadUrl(checksumsUrl))
        {
            expectedSha256 = await TryFetchExpectedSha256Async(checksumsUrl, expectedName, token)
                .ConfigureAwait(false);
        }

        if (string.IsNullOrWhiteSpace(expectedSha256))
        {
            return null;
        }

        return new AppReleaseInfo(versionLabel, downloadUrl, tagName.Trim(), expectedSha256);
    }

    public async Task DownloadInstallerAsync(
        string downloadUrl,
        string destinationPath,
        IProgress<double>? progress = null,
        string? expectedSha256 = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(downloadUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);

        if (!IsAllowedReleaseDownloadUrl(downloadUrl))
        {
            throw new InvalidOperationException("Update download URL must use HTTPS from GitHub.");
        }

        var directory = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = $"{destinationPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            using var stallCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            stallCts.CancelAfter(ReadStallTimeout);

            using var response = await HttpClient
                .GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead, stallCts.Token)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            var totalBytes = response.Content.Headers.ContentLength ?? -1;
            await using (var source = await response.Content.ReadAsStreamAsync(stallCts.Token).ConfigureAwait(false))
            await using (var destination = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None))
            {
                var buffer = new byte[81920];
                long downloaded = 0;
                int read;
                while (true)
                {
                    stallCts.CancelAfter(ReadStallTimeout);
                    read = await source.ReadAsync(buffer, stallCts.Token).ConfigureAwait(false);
                    if (read <= 0)
                    {
                        break;
                    }

                    await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    downloaded += read;
                    if (totalBytes > 0)
                    {
                        progress?.Report(downloaded / (double)totalBytes);
                    }
                }

                stallCts.CancelAfter(Timeout.InfiniteTimeSpan);

                if (totalBytes > 0 && downloaded != totalBytes)
                {
                    throw new IOException("Update download ended before all bytes were received.");
                }

                await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            if (!IsValidInstallerFile(tempPath, expectedSha256))
            {
                throw new InvalidOperationException("Downloaded update installer failed integrity verification.");
            }

            File.Move(tempPath, destinationPath, overwrite: true);
            progress?.Report(1);
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            throw;
        }
    }

    public static bool IsValidInstallerFile(string filePath, string? expectedSha256)
    {
        try
        {
            if (!File.Exists(filePath))
            {
                return false;
            }

            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length < 64)
            {
                return false;
            }

            var mz = new byte[2];
            if (stream.Read(mz, 0, 2) != 2 || mz[0] != (byte)'M' || mz[1] != (byte)'Z')
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(expectedSha256))
            {
                return false;
            }

            stream.Position = 0;
            var hashBytes = SHA256.HashData(stream);
            var actualHex = Convert.ToHexString(hashBytes);
            if (!string.Equals(actualHex, expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsAllowedReleaseDownloadUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        return uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<string?> TryFetchExpectedSha256Async(
        string checksumsUrl,
        string expectedFileName,
        CancellationToken cancellationToken)
    {
        try
        {
            var content = await HttpClient.GetStringAsync(checksumsUrl, cancellationToken).ConfigureAwait(false);
            foreach (var rawLine in content.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = rawLine.Trim().Split([' ', '\t', '*'], StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2
                    && parts[0].Length == 64
                    && string.Equals(Path.GetFileName(parts[^1]), expectedFileName, StringComparison.OrdinalIgnoreCase))
                {
                    return parts[0];
                }
            }
        }
        catch
        {
            // Optional manifest lookup.
        }

        return null;
    }
}
