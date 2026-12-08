using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace BadWolfRepoSync;

// Keep the existing session-local mutex, and identify the owning window by
// a registered property rather than its title, version or process name.
internal sealed class SingleInstance : IDisposable
{
    private const int WmNcDestroy = 0x0082;
    private const int SwRestore = 9;
    private readonly Mutex mutex;
    private readonly string windowProperty;
    private readonly uint activationMessage;
    private bool ownsMutex;
    private Window? window;
    private HwndSource? source;
    private nint windowHandle;
    private Action? activate;

    internal SingleInstance(string name)
    {
        windowProperty = name + ".SingleInstance.Window.v1";
        activationMessage = RegisterWindowMessageW(name + ".ActivateExistingWindow.v1");
        if (activationMessage == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        mutex = new Mutex(false, @"Local\" + name);
    }

    // True means this process owns the mutex and must create the main window.
    // False means activation was queued in the existing process; exit silently.
    internal bool StartOrActivate(TimeSpan? timeout = null)
    {
        var clock = Stopwatch.StartNew();
        var limit = timeout ?? TimeSpan.FromSeconds(5);
        do
        {
            if (TryAcquireMutex()) return true;
            if (TrySignalExistingWindow()) return false;
            // Another instance may still be constructing its main window, or
            // closing it. Recheck both the mutex and the window before retrying.
            Thread.Sleep(50);
        }
        while (clock.Elapsed < limit);

        throw new TimeoutException("BadWolfRepoSync is already running, but its window could not be activated.");
    }

    private bool TryAcquireMutex()
    {
        if (ownsMutex) return true;
        try { ownsMutex = mutex.WaitOne(0); }
        catch (AbandonedMutexException) { ownsMutex = true; }
        return ownsMutex;
    }

    private bool TrySignalExistingWindow()
    {
        nint target = 0;
        uint processId = 0;
        EnumWindows((hwnd, _) =>
        {
            if (GetPropW(hwnd, windowProperty) != (nint)1) return true;
            GetWindowThreadProcessId(hwnd, out processId);
            if (processId == 0 || processId == (uint)Environment.ProcessId) return true;
            target = hwnd;
            return false;
        }, 0);

        if (target == 0) return false;

        // Transfer foreground permission from this user-initiated launch,
        // when Windows allows it. The primary restores its own WPF window.
        AllowSetForegroundWindow(processId);
        return PostMessageW(target, activationMessage, 0, 0);
    }

    internal void RegisterWindow(Window primaryWindow, Action activation)
    {
        if (!ownsMutex || window != null)
            throw new InvalidOperationException("Only the primary instance can register one window.");

        window = primaryWindow;
        activate = activation;
        window.SourceInitialized += OnSourceInitialized;
        if (new WindowInteropHelper(window).Handle != 0)
            OnSourceInitialized(window, EventArgs.Empty);
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        if (window == null || windowHandle != 0) return;
        windowHandle = new WindowInteropHelper(window).Handle;
        source = HwndSource.FromHwnd(windowHandle)
            ?? throw new InvalidOperationException("The main window has no native message source.");
        source.AddHook(WindowMessage);
        if (!SetPropW(windowHandle, windowProperty, (nint)1))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    private nint WindowMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == WmNcDestroy)
        {
            RemovePropW(hwnd, windowProperty);
            windowHandle = 0;
        }
        else if ((uint)message == activationMessage)
        {
            handled = true;
            // Avoid reentrancy during native window creation/dispatch.
            window?.Dispatcher.BeginInvoke(DispatcherPriority.Normal,
                new Action(() => activate?.Invoke()));
        }

        return 0;
    }

    internal static void BringToForeground(Window window)
    {
        if (!window.IsVisible) window.Show();
        nint hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0) return;

        if (IsIconic(hwnd)) ShowWindow(hwnd, SwRestore);

        // Respect an existing modal WPF or native dialog instead of trying
        // to enable the owner or dismiss the dialog.
        nint popup = GetLastActivePopup(hwnd);
        nint target = popup != 0 && IsWindowVisible(popup) && IsWindowEnabled(popup)
            ? popup : hwnd;
        if (IsIconic(target)) ShowWindow(target, SwRestore);

        bool activated = target == hwnd ? window.Activate() : SetForegroundWindow(target);
        if (!activated && GetForegroundWindow() != target)
        {
            // Foreground activation is subject to Windows policy. Signal the
            // taskbar if focus is refused, without an always-on-top workaround.
            var flash = new FlashInfo
            {
                Size = (uint)Marshal.SizeOf<FlashInfo>(),
                Window = hwnd,
                Flags = 3 | 12,
                Count = 3
            };
            FlashWindowEx(ref flash);
        }
    }

    public void Dispose()
    {
        activate = null;
        if (window != null) window.SourceInitialized -= OnSourceInitialized;
        if (windowHandle != 0) RemovePropW(windowHandle, windowProperty);
        if (source is { IsDisposed: false }) source.RemoveHook(WindowMessage);
        if (ownsMutex)
        {
            mutex.ReleaseMutex();
            ownsMutex = false;
        }
        mutex.Dispose();
    }

    private delegate bool EnumWindowsCallback(nint hwnd, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo
    {
        public uint Size;
        public nint Window;
        public uint Flags;
        public uint Count;
        public uint Timeout;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern uint RegisterWindowMessageW(string message);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool SetPropW(nint hwnd, string name, nint value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint GetPropW(nint hwnd, string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint RemovePropW(nint hwnd, string name);
    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsCallback callback, nint lParam);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);
    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(uint processId);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool PostMessageW(nint hwnd, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hwnd, int command);
    [DllImport("user32.dll")]
    private static extern nint GetLastActivePopup(nint hwnd);
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(nint hwnd);
    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern bool FlashWindowEx(ref FlashInfo info);
}
