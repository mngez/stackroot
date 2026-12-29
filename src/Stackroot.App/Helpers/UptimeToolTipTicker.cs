using System.Windows.Threading;

namespace Stackroot.App.Helpers;

public static class UptimeToolTipTicker
{
    private static readonly List<WeakReference<IUptimeTooltipTarget>> Active = [];
    private static DispatcherTimer? _timer;

    public static void Register(IUptimeTooltipTarget target)
    {
        PruneAndRemove(target);
        Active.Add(new WeakReference<IUptimeTooltipTarget>(target));
        target.RefreshUptimeDisplay();
        EnsureTimer();
    }

    public static void Unregister(IUptimeTooltipTarget target)
    {
        PruneAndRemove(target);
        if (Active.Count == 0)
        {
            StopTimer();
        }
    }

    private static void PruneAndRemove(IUptimeTooltipTarget? toRemove = null)
    {
        for (var i = Active.Count - 1; i >= 0; i--)
        {
            if (!Active[i].TryGetTarget(out var current) || ReferenceEquals(current, toRemove))
            {
                Active.RemoveAt(i);
            }
        }
    }

    private static void EnsureTimer()
    {
        if (_timer is not null)
        {
            return;
        }

        _timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _timer.Tick += OnTick;
        _timer.Start();
    }

    private static void OnTick(object? sender, EventArgs e)
    {
        for (var i = Active.Count - 1; i >= 0; i--)
        {
            if (Active[i].TryGetTarget(out var target))
            {
                target.RefreshUptimeDisplay();
            }
            else
            {
                Active.RemoveAt(i);
            }
        }

        if (Active.Count == 0)
        {
            StopTimer();
        }
    }

    private static void StopTimer()
    {
        if (_timer is null)
        {
            return;
        }

        _timer.Tick -= OnTick;
        _timer.Stop();
        _timer = null;
    }
}
