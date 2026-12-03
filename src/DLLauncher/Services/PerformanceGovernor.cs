using System;

namespace DLLauncher.Services;

/// <summary>
/// Coordinates foreground/background/tray power states across all animation controls
/// so DL Launcher consumes ~0% CPU when minimized or hidden in the system tray.
/// </summary>
public static class PerformanceGovernor
{
    public static bool IsSuspended { get; private set; }
    public static bool IsBackgroundThrottled { get; private set; }

    public static event Action? StateChanged;

    public static void SetSuspended(bool suspended)
    {
        if (IsSuspended == suspended) return;
        IsSuspended = suspended;
        StateChanged?.Invoke();
    }

    public static void SetBackgroundThrottled(bool throttled)
    {
        if (IsBackgroundThrottled == throttled) return;
        IsBackgroundThrottled = throttled;
        StateChanged?.Invoke();
    }
}
