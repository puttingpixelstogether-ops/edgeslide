using System;
using static EdgeSlide.NativeMethods;

namespace EdgeSlide;

/// <summary>
/// Windows turns a tap on the touchpad into a mouse click, even on an edge strip, so a
/// double tap to mute would also double-click whatever is under the cursor. This swallows
/// that click with a low-level mouse hook.
///
/// The hook sees all mouse input, so it is only installed for a moment around a strip tap,
/// never permanently. Use from the UI thread only.
/// </summary>
public sealed class TapClickBlocker : IDisposable
{
    // Covers the longest tap plus the delay before Windows sends its click.
    private const int ArmedMs = 500;

    private readonly System.Windows.Forms.Timer _expiry = new() { Interval = ArmedMs };
    private readonly LowLevelMouseProc _proc; // keep a reference so the GC won't collect it
    private IntPtr _hook = IntPtr.Zero;
    private bool _armed;
    private int _expectedUp; // button-up message matching a swallowed button-down, or 0
    private int _blocked;

    public TapClickBlocker()
    {
        _proc = HookCallback;
        _expiry.Tick += (_, _) => Unhook();
    }

    /// <summary>Swallow clicks for the next moment. Call again to extend.</summary>
    public void Arm()
    {
        if (_hook == IntPtr.Zero)
        {
            _hook = SetWindowsHookEx(WH_MOUSE_LL, _proc, GetModuleHandle(null), 0);
            if (_hook == IntPtr.Zero)
            {
                Logger.Warn("Failed to install mouse hook; taps on the strip will still click.");
                return;
            }
        }
        _armed = true;
        _expiry.Stop();
        _expiry.Start();
    }

    /// <summary>The touch wasn't a tap after all: let clicks through again.</summary>
    public void Disarm()
    {
        _armed = false;
        if (_expectedUp == 0) // otherwise stay hooked to swallow the matching button-up
            Unhook();
    }

    private void Unhook()
    {
        _expiry.Stop();
        _armed = false;
        _expectedUp = 0;
        if (_hook == IntPtr.Zero) return;

        UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
        if (_blocked > 0)
            Logger.Info($"Blocked {_blocked} click(s) caused by tapping the strip.");
        _blocked = 0;
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int msg = (int)wParam;
            if (_armed && msg is (WM_LBUTTONDOWN or WM_RBUTTONDOWN))
            {
                _expectedUp = msg == WM_LBUTTONDOWN ? WM_LBUTTONUP : WM_RBUTTONUP;
                _blocked++;
                return 1;
            }
            if (_expectedUp != 0 && msg == _expectedUp)
            {
                _expectedUp = 0;
                return 1;
            }
        }
        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        Unhook();
        _expiry.Dispose();
    }
}
