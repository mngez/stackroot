using System.IO;
using Microsoft.Playwright;
using Stackroot.Core.Abstractions;

namespace Stackroot.Core.Services;

public sealed class SiteThumbnailService : IAsyncDisposable, IDisposable
{
    private readonly string _browsersPath;
    private readonly IDiagnosticsReporter? _diagnostics;
    private IBrowser? _browser;
    private IPlaywright? _playwright;
    private bool _initialized;
    private readonly SemaphoreSlim _captureLock = new(1, 1);
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private static readonly TimeSpan ThumbnailCacheTtl = TimeSpan.FromHours(24);

    public SiteThumbnailService(StackrootPaths? paths = null, IDiagnosticsReporter? diagnostics = null)
    {
        _browsersPath = Path.Combine(
            paths?.RuntimeRoot ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Stackroot", "runtime"),
            "playwright-browsers");
        _diagnostics = diagnostics;
    }

    /// <param name="forceRefresh">When true, always capture a new screenshot and replace the saved file (user refresh).</param>
    public async Task<string?> CaptureAsync(string siteUrl, string savePath, bool forceRefresh = false)
    {
        if (!Uri.TryCreate(siteUrl, UriKind.Absolute, out var parsedUri)
            || (parsedUri.Scheme != Uri.UriSchemeHttp && parsedUri.Scheme != Uri.UriSchemeHttps))
        {
            return null;
        }

        if (!forceRefresh && IsCached(savePath))
        {
            return savePath;
        }

        await _captureLock.WaitAsync();
        var tmpPath = savePath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            if (!forceRefresh && IsCached(savePath))
            {
                return savePath;
            }

            await EnsureBrowserAsync();
            if (_browser is null) return null;
            var dir = Path.GetDirectoryName(savePath);
            if (dir is not null) Directory.CreateDirectory(dir);

            var page = await _browser.NewPageAsync();
            await using var _ = page.ConfigureAwait(false);

            await page.SetViewportSizeAsync(1280, 1024);
            await page.GotoAsync(siteUrl, new PageGotoOptions
            {
                WaitUntil = WaitUntilState.NetworkIdle,
                Timeout = 15_000
            });

            await page.ScreenshotAsync(new PageScreenshotOptions
            {
                Path = tmpPath,
                FullPage = false,
                Type = ScreenshotType.Png
            });

            File.Move(tmpPath, savePath, overwrite: true);

            return savePath;
        }
        catch (Exception ex)
        {
            _diagnostics?.LogException("Thumbnails", ex);
            return null;
        }
        finally
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            _captureLock.Release();
        }
    }

    private static bool IsCached(string savePath)
        => File.Exists(savePath)
           && File.GetLastWriteTimeUtc(savePath) > DateTime.UtcNow.Add(-ThumbnailCacheTtl);

    private async Task EnsureBrowserAsync()
    {
        if (_initialized && _browser is { IsConnected: true }) return;

        await _initLock.WaitAsync();
        try
        {
            if (_initialized && _browser is { IsConnected: true }) return;

            if (_browser is not null)
            {
                try { await _browser.DisposeAsync(); } catch { }
                _browser = null;
            }
            _playwright?.Dispose();
            _playwright = null;
            _initialized = false;

            // Set custom browsers path so Chromium lives under Stackroot's runtime directory
            Environment.SetEnvironmentVariable("PLAYWRIGHT_BROWSERS_PATH", _browsersPath);

            var alreadyInstalled = Directory.Exists(_browsersPath)
                && Directory.EnumerateFiles(_browsersPath, "chrome.exe", SearchOption.AllDirectories).Any();

            if (!alreadyInstalled)
            {
                _diagnostics?.LogActivity("Thumbnails", "Downloading Chromium browser (~300 MB) for site screenshots…");

                // Run browser install on a background thread to avoid blocking UI
                await Task.Run(() =>
                {
                    Microsoft.Playwright.Program.Main(["install", "chromium"]);
                });

                _diagnostics?.LogActivity("Thumbnails", "Chromium browser ready");
            }

            _playwright = await Playwright.CreateAsync();
            _browser = await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
            {
                Headless = true,
                Args = ["--disable-gpu"]
            });
            _initialized = true;
        }
        finally
        {
            _initLock.Release();
        }
    }

    public void Dispose()
    {
        var browser = Interlocked.Exchange(ref _browser, null);
        if (browser is not null)
        {
            try
            {
                Task.Run(async () =>
                {
                    try { await browser.DisposeAsync().ConfigureAwait(false); } catch { }
                }).Wait(TimeSpan.FromSeconds(3));
            }
            catch
            {
                // Best-effort synchronous cleanup.
            }
        }

        var playwright = Interlocked.Exchange(ref _playwright, null);
        try { playwright?.Dispose(); } catch { }
        _initialized = false;
    }

    public async ValueTask DisposeAsync()
    {
        var browser = Interlocked.Exchange(ref _browser, null);
        if (browser is not null)
        {
            try { await browser.DisposeAsync().ConfigureAwait(false); } catch { }
        }

        var playwright = Interlocked.Exchange(ref _playwright, null);
        try { playwright?.Dispose(); } catch { }
        _initialized = false;
    }
}
