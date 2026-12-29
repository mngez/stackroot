using System.Drawing;
using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Stackroot.App.Services;

public sealed class AppToastService : Core.Services.IToastService, IDisposable
{
    private readonly Core.Abstractions.IDiagnosticsReporter? _diagnostics;
    private Forms.NotifyIcon? _trayIcon;
    private DispatcherTimer? _hideTimer;
    private bool _disposed;

    public AppToastService(Core.Abstractions.IDiagnosticsReporter? diagnostics = null)
    {
        _diagnostics = diagnostics;
    }

    public void Show(string title, string message)
    {
        _diagnostics?.LogActivity("Toast", $"{title}: {message}");

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
        {
            return;
        }

        dispatcher.BeginInvoke(() =>
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                _trayIcon ??= new Forms.NotifyIcon
                {
                    Icon = SystemIcons.Application
                };
                _trayIcon.Visible = true;
                _trayIcon.BalloonTipTitle = title;
                _trayIcon.BalloonTipText = message;
                _trayIcon.BalloonTipIcon = Forms.ToolTipIcon.Info;
                _trayIcon.ShowBalloonTip(5000);

                if (_hideTimer is null)
                {
                    _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(7) };
                    _hideTimer.Tick += (_, _) =>
                    {
                        _hideTimer?.Stop();
                        if (_trayIcon is not null)
                        {
                            _trayIcon.Visible = false;
                        }
                    };
                }

                _hideTimer.Stop();
                _hideTimer.Start();
            }
            catch
            {
                // Silently fail
            }
        });
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try { _hideTimer?.Stop(); } catch { }
        _hideTimer = null;
        try
        {
            if (_trayIcon is not null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _trayIcon = null;
            }
        }
        catch { }
    }
}
