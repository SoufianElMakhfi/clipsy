using System.Diagnostics;
using System.Text;

namespace Clipsy;

/// <summary>Was aufgenommen wird: ein Spielfenster (Hwnd ≠ 0) oder ein ganzer Monitor.</summary>
public sealed record CaptureTarget(IntPtr Hwnd, IntPtr Monitor, string Name, int OutputIndex)
{
    public bool IsWindow => Hwnd != IntPtr.Zero;
}

/// <summary>Erkennt Spiele: Vordergrundfenster, das seinen ganzen Monitor bedeckt (Vollbild / randloses Fenster).</summary>
internal static class TargetTracker
{
    static readonly HashSet<string> ignoredClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow", "XamlExplorerHostIslandWindow", "TopLevelWindowForOverflowXamlIsland",
    };

    /// <summary>Windows-Werkzeuge mit Vollbild-Overlay – sind keine Spiele.</summary>
    static readonly HashSet<string> ignoredProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "SnippingTool", "ScreenClippingHost", "ScreenSketch", "ShellExperienceHost", "StartMenuExperienceHost",
        "SearchHost", "LockApp", "ShellHost",
    };

    static readonly int ownPid = Environment.ProcessId;

    public static CaptureTarget? FindFullscreenForeground()
    {
        var hwnd = Native.GetForegroundWindow();
        if (hwnd == IntPtr.Zero || !Native.IsWindowVisible(hwnd) || Native.IsIconic(hwnd)) return null;

        var cls = new StringBuilder(256);
        Native.GetClassName(hwnd, cls, cls.Capacity);
        if (ignoredClasses.Contains(cls.ToString())) return null;

        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == ownPid) return null;
        var name = ProcessName(pid);
        if (ignoredProcesses.Contains(name)) return null;

        if (!Native.GetWindowRect(hwnd, out var r)) return null;
        var mon = Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONEAREST);
        var mi = new Native.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFO>() };
        if (!Native.GetMonitorInfo(mon, ref mi)) return null;

        var m = mi.rcMonitor;
        bool fullscreen = r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom;
        if (!fullscreen) return null;

        return new CaptureTarget(hwnd, mon, name, OutputIndex(m));
    }

    /// <summary>Monitor für die Desktop-Aufnahme: der gewählte, sonst (oder wenn abgesteckt) der Hauptmonitor.</summary>
    public static CaptureTarget DesktopMonitor(string choice)
    {
        var screen = Screen.AllScreens.FirstOrDefault(s => s.DeviceName == choice) ?? Screen.PrimaryScreen ?? Screen.AllScreens[0];
        var b = screen.Bounds;
        var mon = Native.MonitorFromPoint(new Native.POINT { X = b.Left + b.Width / 2, Y = b.Top + b.Height / 2 }, Native.MONITOR_DEFAULTTOPRIMARY);
        var mi = new Native.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFO>() };
        int idx = Native.GetMonitorInfo(mon, ref mi) ? OutputIndex(mi.rcMonitor) : 0;
        return new CaptureTarget(IntPtr.Zero, mon, "Desktop", idx);
    }

    /// <summary>Bildschirm, auf dem ein Ziel liegt (für Meldung und Status-Punkt).</summary>
    public static Screen ScreenOf(CaptureTarget? t)
    {
        var fallback = Screen.PrimaryScreen ?? Screen.AllScreens[0];
        if (t is null) return fallback;
        var mi = new Native.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFO>() };
        if (!Native.GetMonitorInfo(t.Monitor, ref mi)) return fallback;
        var m = mi.rcMonitor;
        return Screen.AllScreens.FirstOrDefault(s => s.Bounds.Left == m.Left && s.Bounds.Top == m.Top) ?? fallback;
    }

    /// <summary>Für die Einstellungen: alle Monitore, Hauptmonitor zuerst.</summary>
    public static List<(string Id, string Name, bool Primary)> Monitors()
    {
        var all = Screen.AllScreens;
        var p = (Screen.PrimaryScreen ?? all[0]).Bounds;
        // Nach Lage benennen – die Nummern von Windows passen oft nicht zu DISPLAY1/2
        string Where(Rectangle b) =>
            b.Right <= p.Left ? "links" : b.Left >= p.Right ? "rechts" : b.Bottom <= p.Top ? "oben" : b.Top >= p.Bottom ? "unten" : "";
        return all.Select(s =>
            {
                var w = Where(s.Bounds);
                var name = s.Primary ? $"{s.Bounds.Width}×{s.Bounds.Height}"
                         : $"Monitor {(w.Length > 0 ? w : s.DeviceName.TrimStart('\\', '.'))} – {s.Bounds.Width}×{s.Bounds.Height}";
                return (s.DeviceName, name, s.Primary);
            })
            .OrderByDescending(x => x.Primary).ThenBy(x => x.name).ToList();
    }

    static int OutputIndex(Native.RECT m)
    {
        var screens = Screen.AllScreens;
        for (int i = 0; i < screens.Length; i++)
        {
            var b = screens[i].Bounds;
            if (b.Left == m.Left && b.Top == m.Top && b.Right == m.Right && b.Bottom == m.Bottom) return i;
        }
        return 0;
    }

    static string ProcessName(uint pid)
    {
        try { using var p = Process.GetProcessById((int)pid); return p.ProcessName; }
        catch { return "Spiel"; }
    }
}
