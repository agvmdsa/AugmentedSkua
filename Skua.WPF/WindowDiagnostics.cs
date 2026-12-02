using System;
using System.Collections.Concurrent;
using System.IO;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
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
    private const long MaxFileBytes = 8L * 1024 * 1024;
    private const long MaxProcessBytes = 4L * 1024 * 1024;
    private static readonly BlockingCollection<string> _queue = new(2000);
    private static Thread? _writer;
    private static long _enqueuedBytes;
    private static bool _capReported;
    private const long ThrottleMs = 250;
    private static readonly ConditionalWeakTable<Window, Probe> _probes = new();
    private static int _sequence;
    private static long _dropped;
    private static bool _headerWritten;

    // One per window. The window keeps it (and therefore the hook delegate) alive: HwndSource holds public hooks weakly.
    private sealed class Probe
    {
        public Window Window = null!;
        public string Name = string.Empty;
        public HwndSourceHook? Hook;
        public DispatcherTimer? Timer;
        public string? TimerTag;
        public int ChangingCx = -1, ChangingCy = -1, ChangedCx = -1, ChangedCy = -1;
        public IntPtr ChangingMonitor, ChangedMonitor;
        public long LastSizeMs, LastLocationMs;
        public long LastSizeType = -1;
        public IntPtr LastSizeMonitor, LastLocationMonitor;
        public string? PendingSuggested;
    }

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
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT pt);
    [DllImport("user32.dll")] private static extern IntPtr GetThreadDpiAwarenessContext();
    [DllImport("user32.dll")] private static extern bool AreDpiAwarenessContextsEqual(IntPtr a, IntPtr b);
    [DllImport("user32.dll")] private static extern int GetSystemMetricsForDpi(int index, uint dpi);
    [DllImport("shcore.dll")] private static extern int GetProcessDpiAwareness(IntPtr process, out int awareness);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr hMonitor, int dpiType, out uint dpiX, out uint dpiY);

    // Called once per window from CustomWindow_SourceInitialized, after the real WindowChromePatch hook was added.
    // AddHook inserts at the front of the PUBLIC hook list, so this hook sees a message before WindowChromePatch. The order of
    // WPF's internal handlers and of WindowChrome's worker hook is NOT guaranteed: MMI-IN is "as it reaches the first public hook".
    // The final applied outcome is only known from POSCHANGING / POSCHANGED / SETTLED.
    public static void Attach(Window window, HwndSource source)
    {
        Probe? probe = null;
        try
        {
            probe = new Probe { Window = window, Name = Describe(window) };
            _probes.Add(window, probe);
            Probe p = probe;

            // observe only: never sets handled and never touches a message
            p.Hook = (IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
            {
                try
                {
                    OnMessage(p, hwnd, msg, wParam, lParam);
                }
                catch
                {
                    // diagnostics must never break the window
                }
                return IntPtr.Zero;
            };
            source.AddHook(p.Hook);
        }
        catch
        {
            // diagnostics must never break the window
        }

        try
        {
            WriteHeader();
            string name = probe?.Name ?? Describe(window);
            Log("ATTACH", $"{name} hwnd=0x{source.Handle.ToInt64():X} awareness={ContextName(GetWindowDpiAwarenessContext(source.Handle))} windowDpi={GetDpiForWindow(source.Handle)} wpfDpi={VisualTreeHelper.GetDpi(window).PixelsPerInchX:0}");
        }
        catch
        {
            // diagnostics must never break the window
        }

        if (probe is null)
            return;

        try
        {
            Probe p = probe;
            window.StateChanged += (_, _) =>
            {
                try
                {
                    LogState(window, "STATE", $"WindowState={window.WindowState}");
                    Schedule(p, "SETTLED");
                }
                catch
                {
                    // diagnostics must never break the window
                }
            };
            window.LocationChanged += (_, _) =>
            {
                try
                {
                    IntPtr hwnd = new WindowInteropHelper(window).Handle;
                    IntPtr monitor = hwnd == IntPtr.Zero ? IntPtr.Zero : MonitorFromWindow(hwnd, 2);
                    long now = Environment.TickCount64;
                    if (monitor != p.LastLocationMonitor || now - p.LastLocationMs >= ThrottleMs)
                    {
                        p.LastLocationMonitor = monitor;
                        p.LastLocationMs = now;
                        LogState(window, "LOCATION", string.Empty);
                    }
                }
                catch
                {
                    // diagnostics must never break the window
                }
            };
            window.SizeChanged += (_, _) =>
            {
                try
                {
                    Schedule(p, "SETTLED-SIZE");
                }
                catch
                {
                    // diagnostics must never break the window
                }
            };
            window.DpiChanged += (_, e) =>
            {
                try
                {
                    Log("DPI-WPF", $"{p.Name} old={e.OldDpi.PixelsPerInchX:0} new={e.NewDpi.PixelsPerInchX:0} windowDpi={GetDpiForWindow(new WindowInteropHelper(window).Handle)}");
                    Schedule(p, "SETTLED-DPI");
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
        Log(stage, $"{name} maxSize={m.ptMaxSize.X}x{m.ptMaxSize.Y} maxPos={m.ptMaxPosition.X},{m.ptMaxPosition.Y} maxTrack={m.ptMaxTrackSize.X}x{m.ptMaxTrackSize.Y} minTrack={m.ptMinTrackSize.X}x{m.ptMinTrackSize.Y} monitor=0x{monitor.ToInt64():X} cursorMonitor=0x{CursorMonitor().ToInt64():X} rcMonitor={Text(mi.rcMonitor)} rcWork={Text(mi.rcWork)} windowDpi={GetDpiForWindow(hwnd)} monitorDpi={MonitorDpi(monitor)}");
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
                    text = $"per-process log cap reached, further lines of this process are dropped (queue-dropped before: {_dropped})";
                }

                if (_dropped > 0 && _queue.TryAdd($"{DateTime.Now:HH:mm:ss.fff} #---- T{Environment.CurrentManagedThreadId} DROPPED {_dropped} lines were lost because the writer queue was full{Environment.NewLine}"))
                    _dropped = 0;

                string line = $"{DateTime.Now:HH:mm:ss.fff} #{++_sequence:D4} T{Environment.CurrentManagedThreadId} {tag} {text}{Environment.NewLine}";
                _enqueuedBytes += line.Length;
                EnsureWriter();
                if (!_queue.TryAdd(line))
                    _dropped++;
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

    private static IntPtr CursorMonitor()
    {
        return GetCursorPos(out POINT pt) ? MonitorFromPoint(pt, 2) : IntPtr.Zero;
    }

    private static void OnMessage(Probe probe, IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam)
    {
        string name = probe.Name;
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
                {
                    // maximize/restore and monitor changes are always logged; during an interactive resize at most every 250 ms
                    IntPtr sizeMonitor = MonitorFromWindow(hwnd, 2);
                    long type = wParam.ToInt64();
                    long now = Environment.TickCount64;
                    if (type != probe.LastSizeType || sizeMonitor != probe.LastSizeMonitor || now - probe.LastSizeMs >= ThrottleMs)
                    {
                        probe.LastSizeType = type;
                        probe.LastSizeMonitor = sizeMonitor;
                        probe.LastSizeMs = now;
                        Log("WM_SIZE", $"{name} type={type} client={(int)(lParam.ToInt64() & 0xFFFF)}x{(int)((lParam.ToInt64() >> 16) & 0xFFFF)} monitor=0x{sizeMonitor.ToInt64():X}");
                    }
                    break;
                }

            case 0x0046:
            case 0x0047:
                {
                    bool changing = msg == 0x0046;
                    WINDOWPOS wp = Marshal.PtrToStructure<WINDOWPOS>(lParam);
                    IntPtr monitor = MonitorFromWindow(hwnd, 2);
                    int lastCx = changing ? probe.ChangingCx : probe.ChangedCx;
                    int lastCy = changing ? probe.ChangingCy : probe.ChangedCy;
                    IntPtr lastMonitor = changing ? probe.ChangingMonitor : probe.ChangedMonitor;
                    if (wp.cx != lastCx || wp.cy != lastCy || monitor != lastMonitor)
                    {
                        if (changing)
                        {
                            probe.ChangingCx = wp.cx;
                            probe.ChangingCy = wp.cy;
                            probe.ChangingMonitor = monitor;
                        }
                        else
                        {
                            probe.ChangedCx = wp.cx;
                            probe.ChangedCy = wp.cy;
                            probe.ChangedMonitor = monitor;
                        }
                        Log(changing ? "POSCHANGING" : "POSCHANGED", $"{name} x={wp.x} y={wp.y} cx={wp.cx} cy={wp.cy} flags=0x{wp.flags:X} monitor=0x{monitor.ToInt64():X} cursorMonitor=0x{CursorMonitor().ToInt64():X}");
                    }

                    if (!changing && probe.PendingSuggested is not null)
                    {
                        Log("DPI-APPLIED", $"{name} suggested={probe.PendingSuggested} applied=({wp.x},{wp.y},{wp.x + wp.cx},{wp.y + wp.cy}) windowDpi={GetDpiForWindow(hwnd)} wpfDpi={VisualTreeHelper.GetDpi(probe.Window).PixelsPerInchX:0}");
                        probe.PendingSuggested = null;
                    }
                    break;
                }

            case 0x02E0:
                {
                    RECT suggested = Marshal.PtrToStructure<RECT>(lParam);
                    probe.PendingSuggested = Text(suggested);
                    Log("DPICHANGED", $"{name} newDpi={(int)(wParam.ToInt64() & 0xFFFF)} suggested={Text(suggested)} windowDpi={GetDpiForWindow(hwnd)} wpfDpiStillSeen={VisualTreeHelper.GetDpi(probe.Window).PixelsPerInchX:0}");
                    break;
                }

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
        string overshootCenter = $"overshootCenterL={b.rcWork.Left - w.Left} overshootCenterT={b.rcWork.Top - w.Top} overshootCenterR={w.Right - b.rcWork.Right} overshootCenterB={w.Bottom - b.rcWork.Bottom}";
        uint dpi = GetDpiForWindow(hwnd);
        string frame = $"sizeFrame={GetSystemMetricsForDpi(32, dpi)} paddedBorder={GetSystemMetricsForDpi(92, dpi)}";
        Log(tag, $"{Describe(window)} {extra} state={window.WindowState} winRect={Text(w)} ({w.Right - w.Left}x{w.Bottom - w.Top}) client={c.Right - c.Left}x{c.Bottom - c.Top} monitorByWindow=0x{byWindow.ToInt64():X} work={Text(a.rcWork)} monitorByCenter=0x{byCenter.ToInt64():X} workByCenter={Text(b.rcWork)} {overshoot} {overshootCenter} {frame} windowDpi={dpi} wpfDpi={VisualTreeHelper.GetDpi(window).PixelsPerInchX:0} placementShow={p.showCmd} placementNormal={Text(p.rcNormalPosition)} dip={window.Left:0.#},{window.Top:0.#} {window.Width:0.#}x{window.Height:0.#} actual={window.ActualWidth:0.#}x{window.ActualHeight:0.#}");
    }

    // Debounced: logs the window state and the Flash host 500 ms after the last state, size or DPI change.
    private static void Schedule(Probe probe, string tag)
    {
        if (probe.TimerTag is null || tag != "SETTLED-SIZE")
            probe.TimerTag = tag;

        if (probe.Timer is null)
        {
            probe.Timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            probe.Timer.Tick += (_, _) =>
            {
                try
                {
                    probe.Timer.Stop();
                    string fired = probe.TimerTag ?? "SETTLED";
                    probe.TimerTag = null;
                    LogState(probe.Window, fired, "after 500 ms");
                    LogFlashHost(probe.Window);
                }
                catch
                {
                    // diagnostics must never break the window
                }
            };
        }

        probe.Timer.Stop();
        probe.Timer.Start();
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

        string child = "no child";
        if (host.Child is not null)
        {
            // never touch Handle unless it exists: reading it would force the handle to be created
            if (host.Child.IsHandleCreated)
            {
                IntPtr childHandle = host.Child.Handle;
                GetClientRect(childHandle, out RECT cc);
                child = $"child={host.Child.Width}x{host.Child.Height} childClient={cc.Right - cc.Left}x{cc.Bottom - cc.Top} childHandle=0x{childHandle.ToInt64():X} childDpi={GetDpiForWindow(childHandle)}";
            }
            else
            {
                child = $"child={host.Child.Width}x{host.Child.Height} childHandle=none";
            }
        }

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

    private static void WriteHeader()
    {
        try
        {
            WriteHeaderCore();
        }
        catch
        {
            // diagnostics must never break the window
        }
    }

    private static void WriteHeaderCore()
    {
        lock (_lock)
        {
            if (_headerWritten)
                return;
            _headerWritten = true;
        }

        Log("HDR", $"process={Path.GetFileName(Environment.ProcessPath)} pid={Environment.ProcessId} os={Environment.OSVersion} dotnet={Environment.Version} time={DateTimeOffset.Now:O}");
        string process = GetProcessDpiAwareness(IntPtr.Zero, out int awareness) == 0 ? awareness switch { 0 => "unaware", 1 => "system", 2 => "per-monitor", _ => $"unknown({awareness})" } : "?";
        Log("AWARE", $"processAwareness={process} threadContext={ContextName(GetThreadDpiAwarenessContext())}");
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
        // effective DPI is virtualized for a DPI-unaware caller; raw DPI (MDT_RAW_DPI = 2) is the real monitor value
        string effective = GetDpiForMonitor(monitor, 0, out uint x, out uint y) == 0 ? $"{x}x{y}" : "?";
        string raw = GetDpiForMonitor(monitor, 2, out uint rx, out uint ry) == 0 ? $"{rx}x{ry}" : "?";
        return $"{effective} raw={raw}";
    }

    private static string ContextName(IntPtr context)
    {
        // DPI_AWARENESS_CONTEXT handles are the small negative constants below; compare with the API, never by value
        (long value, string label)[] known = { (-4, "per-monitor-v2"), (-3, "per-monitor-v1"), (-2, "system"), (-1, "unaware"), (-5, "unaware-gdi-scaled") };
        foreach ((long value, string label) in known)
        {
            if (AreDpiAwarenessContextsEqual(context, new IntPtr(value)))
                return label;
        }
        return $"unknown(0x{context.ToInt64():X})";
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
