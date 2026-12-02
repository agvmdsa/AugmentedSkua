using System;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms.Integration;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Skua.WPF;

// TEMPORARY maximize diagnostics. Exists only on the throwaway branch diag/maximize-logging and is never merged.
// Writes %AppData%\Skua\maximize-diagnostics.log. Plain DllImport on purpose: nothing here depends on NativeMethods.txt.
internal static class WindowDiagnostics
{
    private static readonly object _lock = new();
    private static readonly string _path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Skua", "maximize-diagnostics.log");
    private const long MaxFileBytes = 2L * 1024 * 1024;
    private const long MaxProcessBytes = 1024L * 1024;
    private static readonly BlockingCollection<string> _queue = new(2000);
    private static Thread? _writer;
    private static long _enqueuedBytes;
    private static bool _capReported;
    private static int _sequence;
    private static bool _headerWritten;
    private static int _lastCx = -1;
    private static int _lastCy = -1;
    private static IntPtr _lastMonitor = IntPtr.Zero;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left; public int Top; public int Right; public int Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO { public POINT ptReserved; public POINT ptMaxSize; public POINT ptMaxPosition; public POINT ptMinTrackSize; public POINT ptMaxTrackSize; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPOS { public IntPtr hwnd; public IntPtr hwndInsertAfter; public int x; public int y; public int cx; public int cy; public uint flags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPLACEMENT { public int length; public int flags; public int showCmd; public POINT ptMinPosition; public POINT ptMaxPosition; public RECT rcNormalPosition; }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, ref RECT rect, IntPtr data);

    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT pt, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO info);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr hwnd, ref WINDOWPLACEMENT placement);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetWindowDpiAwarenessContext(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int GetAwarenessFromDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr hMonitor, int dpiType, out uint dpiX, out uint dpiY);

    // Called once per window from CustomWindow_SourceInitialized, after the real WindowChromePatch hook was added.
    // The hook added last runs first, so this one sees every message before WindowChromePatch, WindowChrome and WPF's own handler.
    public static void Attach(Window window, HwndSource source)
    {
        try
        {
            string name = Describe(window);
            WriteHeader(source.Handle);
            Log("ATTACH", $"{name} hwnd=0x{source.Handle.ToInt64():X} awareness={AwarenessName(source.Handle)} wpfDpi={VisualTreeHelper.GetDpi(window).PixelsPerInchX:0}");

            // observe only: never sets handled and never touches a message
            source.AddHook((IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
            {
                try
                {
                    OnMessage(name, hwnd, msg, wParam, lParam);
                }
                catch
                {
                    // diagnostics must never break the window
                }
                return IntPtr.Zero;
            });

            window.StateChanged += (_, _) =>
            {
                try
                {
                    LogState(window, "STATE", $"WindowState={window.WindowState}");
                    LogLater(window, "SETTLED");
                }
                catch
                {
                    // diagnostics must never break the window
                }
            };
            window.LocationChanged += (_, _) => LogState(window, "LOCATION", string.Empty);
            window.DpiChanged += (_, e) =>
            {
                try
                {
                    Log("DPI-WPF", $"{name} old={e.OldDpi.PixelsPerInchX:0} new={e.NewDpi.PixelsPerInchX:0}");
                }
                catch
                {
                    // diagnostics must never break the window
                }
            };
        }
        catch
        {
            // diagnostics must never break the window
        }
    }

    public static void LogMinMax(string name, IntPtr hwnd, IntPtr lParam, string stage)
    {
        try
        {
            LogMinMaxCore(name, hwnd, lParam, stage);
        }
        catch
        {
            // diagnostics must never break the window
        }
    }

    private static void LogMinMaxCore(string name, IntPtr hwnd, IntPtr lParam, string stage)
    {
        MINMAXINFO m = Marshal.PtrToStructure<MINMAXINFO>(lParam);
        IntPtr monitor = MonitorFromWindow(hwnd, 2);
        MONITORINFO mi = new() { cbSize = Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfo(monitor, ref mi);
        Log(stage, $"{name} maxSize={m.ptMaxSize.X}x{m.ptMaxSize.Y} maxPos={m.ptMaxPosition.X},{m.ptMaxPosition.Y} maxTrack={m.ptMaxTrackSize.X}x{m.ptMaxTrackSize.Y} minTrack={m.ptMinTrackSize.X}x{m.ptMinTrackSize.Y} monitor=0x{monitor.ToInt64():X} rcMonitor={Text(mi.rcMonitor)} rcWork={Text(mi.rcWork)} windowDpi={GetDpiForWindow(hwnd)} monitorDpi={MonitorDpi(monitor)}");
    }

    public static void Log(string tag, string text)
    {
        try
        {
            lock (_lock)
            {
                if (_enqueuedBytes >= MaxProcessBytes)
                {
                    if (_capReported)
                        return;
                    _capReported = true;
                    tag = "CAPPED";
                    text = "per-process log cap reached, further lines of this process are dropped";
                }

                string line = $"{DateTime.Now:HH:mm:ss.fff} #{++_sequence:D4} T{Environment.CurrentManagedThreadId} {tag} {text}{Environment.NewLine}";
                _enqueuedBytes += line.Length;
                EnsureWriter();
                _queue.TryAdd(line);
            }
        }
        catch
        {
            // diagnostics must never break the window
        }
    }

    // The UI thread only enqueues; one background thread does the file I/O.
    private static void EnsureWriter()
    {
        if (_writer is not null)
            return;

        _writer = new Thread(WriterLoop) { IsBackground = true, Name = "WindowDiagnostics" };
        _writer.Start();
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try
            {
                _queue.CompleteAdding();
                _writer?.Join(500);
            }
            catch
            {
                // diagnostics must never break the window
            }
        };
    }

    private static void WriterLoop()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            // bound: a file above 2 MB from earlier runs is replaced by a single .old copy at the start of this process
            FileInfo info = new(_path);
            if (info.Exists && info.Length > MaxFileBytes)
                File.Move(_path, _path + ".old", true);
        }
        catch
        {
            // diagnostics must never break the window
        }

        foreach (string line in _queue.GetConsumingEnumerable())
        {
            try
            {
                using FileStream stream = new(_path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                byte[] bytes = Encoding.UTF8.GetBytes(line);
                stream.Write(bytes, 0, bytes.Length);
            }
            catch
            {
                // diagnostics must never break the window
            }
        }
    }

    private static void OnMessage(string name, IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case 0x0024:
                LogMinMax(name, hwnd, lParam, "MMI-IN");
                break;

            case 0x0112:
                int command = (int)(wParam.ToInt64() & 0xFFF0);
                if (command is 0xF030 or 0xF120 or 0xF010)
                    Log("SYSCMD", $"{name} {(command == 0xF030 ? "MAXIMIZE" : command == 0xF120 ? "RESTORE" : "MOVE")}");
                break;

            case 0x0005:
                Log("WM_SIZE", $"{name} type={wParam.ToInt64()} client={(int)(lParam.ToInt64() & 0xFFFF)}x{(int)((lParam.ToInt64() >> 16) & 0xFFFF)}");
                break;

            case 0x0046:
            case 0x0047:
                WINDOWPOS wp = Marshal.PtrToStructure<WINDOWPOS>(lParam);
                IntPtr monitor = MonitorFromWindow(hwnd, 2);
                if (wp.cx != _lastCx || wp.cy != _lastCy || monitor != _lastMonitor)
                {
                    _lastCx = wp.cx;
                    _lastCy = wp.cy;
                    _lastMonitor = monitor;
                    Log(msg == 0x0046 ? "POSCHANGING" : "POSCHANGED", $"{name} x={wp.x} y={wp.y} cx={wp.cx} cy={wp.cy} flags=0x{wp.flags:X} monitor=0x{monitor.ToInt64():X}");
                }
                break;

            case 0x02E0:
                RECT suggested = Marshal.PtrToStructure<RECT>(lParam);
                Log("DPICHANGED", $"{name} newDpi={(int)(wParam.ToInt64() & 0xFFFF)} suggested={Text(suggested)}");
                break;

            case 0x007E:
                Log("DISPCHANGE", $"{name} bpp={wParam.ToInt64()} size={(int)(lParam.ToInt64() & 0xFFFF)}x{(int)((lParam.ToInt64() >> 16) & 0xFFFF)}");
                break;
        }
    }

    private static void LogState(Window window, string tag, string extra)
    {
        try
        {
            LogStateCore(window, tag, extra);
        }
        catch
        {
            // diagnostics must never break the window
        }
    }

    private static void LogStateCore(Window window, string tag, string extra)
    {
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
            return;

        GetWindowRect(hwnd, out RECT w);
        GetClientRect(hwnd, out RECT c);
        IntPtr byWindow = MonitorFromWindow(hwnd, 2);
        POINT center = new() { X = (w.Left + w.Right) / 2, Y = (w.Top + w.Bottom) / 2 };
        IntPtr byCenter = MonitorFromPoint(center, 2);
        MONITORINFO a = new() { cbSize = Marshal.SizeOf<MONITORINFO>() };
        MONITORINFO b = new() { cbSize = Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfo(byWindow, ref a);
        GetMonitorInfo(byCenter, ref b);
        WINDOWPLACEMENT p = new() { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
        GetWindowPlacement(hwnd, ref p);
        string overshoot = $"overshootL={a.rcWork.Left - w.Left} overshootT={a.rcWork.Top - w.Top} overshootR={w.Right - a.rcWork.Right} overshootB={w.Bottom - a.rcWork.Bottom}";
        Log(tag, $"{Describe(window)} {extra} state={window.WindowState} winRect={Text(w)} ({w.Right - w.Left}x{w.Bottom - w.Top}) client={c.Right - c.Left}x{c.Bottom - c.Top} monitorByWindow=0x{byWindow.ToInt64():X} work={Text(a.rcWork)} monitorByCenter=0x{byCenter.ToInt64():X} workByCenter={Text(b.rcWork)} {overshoot} windowDpi={GetDpiForWindow(hwnd)} wpfDpi={VisualTreeHelper.GetDpi(window).PixelsPerInchX:0} placementShow={p.showCmd} placementNormal={Text(p.rcNormalPosition)} dip={window.Left:0.#},{window.Top:0.#} {window.Width:0.#}x{window.Height:0.#} actual={window.ActualWidth:0.#}x{window.ActualHeight:0.#}");
    }

    private static void LogLater(Window window, string tag)
    {
        DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
        timer.Tick += (_, _) =>
        {
            try
            {
                timer.Stop();
                LogState(window, tag, "after 500 ms");
                LogFlashHost(window);
            }
            catch
            {
                // diagnostics must never break the window
            }
        };
        timer.Start();
    }

    private static void LogFlashHost(Window window)
    {
        try
        {
            LogFlashHostCore(window);
        }
        catch
        {
            // diagnostics must never break the window
        }
    }

    private static void LogFlashHostCore(Window window)
    {
        WindowsFormsHost? host = Find<WindowsFormsHost>(window);
        if (host is null)
            return;

        string child = host.Child is null ? "no child" : $"child={host.Child.Width}x{host.Child.Height} childHandle=0x{host.Child.Handle.ToInt64():X} childDpi={(host.Child.IsHandleCreated ? GetDpiForWindow(host.Child.Handle) : 0)}";
        Log("FLASH", $"{Describe(window)} hostActual={host.ActualWidth:0.#}x{host.ActualHeight:0.#} {child}");
    }

    private static T? Find<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is T found)
                return found;
            T? nested = Find<T>(child);
            if (nested is not null)
                return nested;
        }
        return default;
    }

    private static void WriteHeader(IntPtr hwnd)
    {
        try
        {
            WriteHeaderCore(hwnd);
        }
        catch
        {
            // diagnostics must never break the window
        }
    }

    private static void WriteHeaderCore(IntPtr hwnd)
    {
        lock (_lock)
        {
            if (_headerWritten)
                return;
            _headerWritten = true;
        }

        Log("HDR", $"process={Environment.ProcessPath} pid={Environment.ProcessId} os={Environment.OSVersion} dotnet={Environment.Version} time={DateTimeOffset.Now:O}");
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr monitor, IntPtr hdc, ref RECT rect, IntPtr data) =>
        {
            MONITORINFO mi = new() { cbSize = Marshal.SizeOf<MONITORINFO>() };
            GetMonitorInfo(monitor, ref mi);
            Log("MON", $"monitor=0x{monitor.ToInt64():X} primary={(mi.dwFlags & 1) != 0} rcMonitor={Text(mi.rcMonitor)} ({mi.rcMonitor.Right - mi.rcMonitor.Left}x{mi.rcMonitor.Bottom - mi.rcMonitor.Top}) rcWork={Text(mi.rcWork)} dpi={MonitorDpi(monitor)}");
            return true;
        }, IntPtr.Zero);
    }

    private static string MonitorDpi(IntPtr monitor)
    {
        return GetDpiForMonitor(monitor, 0, out uint x, out uint y) == 0 ? $"{x}x{y}" : "?";
    }

    private static string AwarenessName(IntPtr hwnd)
    {
        return GetAwarenessFromDpiAwarenessContext(GetWindowDpiAwarenessContext(hwnd)) switch
        {
            0 => "unaware",
            1 => "system",
            2 => "per-monitor",
            var other => $"unknown({other})"
        };
    }

    private static string Describe(Window window)
    {
        return $"{window.GetType().Name}[{window.Title}]";
    }

    private static string Text(RECT r)
    {
        return $"({r.Left},{r.Top},{r.Right},{r.Bottom})";
    }
}
