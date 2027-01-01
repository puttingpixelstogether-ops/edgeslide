using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace EdgeSlide;

/// <summary>
/// Opens Windows' own volume/brightness slider (the one the keyboard keys show). Windows
/// keeps that slider in sync with the real system level, so we only have to open it and
/// keep it open while the finger slides.
///
/// There is no public API for this: it goes through the shell's undocumented flyout
/// interface. When that isn't usable, <see cref="Show"/> returns false and the caller
/// draws EdgeSlide's own HUD instead.
/// </summary>
public sealed class NativeFlyout
{
    // First build with the current flyout design. The flyout numbers below are only known
    // to be right for that design, and a wrong number opens an unrelated flyout.
    private const int MinBuild = 22621;

    private const int FlyoutVolume = 0;
    private const int FlyoutBrightness = 3;

    // Windows closes the flyout about 2 s after the last request, so ask again during a slide.
    private const int KeepAliveMs = 500;

    private readonly bool _supported = OperatingSystem.IsWindowsVersionAtLeast(10, 0, MinBuild);

    private IShellFlyoutDisplay? _display; // only touched by the single in-flight request
    private int _requestInFlight;          // 0/1, via Interlocked
    private volatile bool _failed;         // result of the last request

    private StripAction _lastAction = StripAction.Disabled;
    private long _lastRequestTicks;

    /// <summary>
    /// Open the Windows slider for this control, or keep it open. Call on every slide update;
    /// it never blocks. Returns false if the Windows slider can't be used right now.
    /// </summary>
    public bool Show(StripAction action, bool sessionStart)
    {
        if (!_supported) return false;
        if (_failed && !sessionStart) return false; // try again on the next slide

        bool due = sessionStart
            || action != _lastAction
            || Stopwatch.GetElapsedTime(_lastRequestTicks).TotalMilliseconds >= KeepAliveMs;

        // Explorer does the work, so a busy Explorer must not stall the slide: run the call
        // in the background, one at a time.
        if (due && Interlocked.CompareExchange(ref _requestInFlight, 1, 0) == 0)
        {
            _lastAction = action;
            _lastRequestTicks = Stopwatch.GetTimestamp();
            int flyout = action == StripAction.Brightness ? FlyoutBrightness : FlyoutVolume;
            Task.Run(() => Request(flyout));
        }

        return !_failed;
    }

    private void Request(int flyout)
    {
        try
        {
            // The cached interface dies when Explorer restarts, so retry once with a new one.
            bool ok = _display != null && TryShow(flyout);
            if (!ok)
            {
                _display = Connect();
                ok = TryShow(flyout);
            }

            if (!ok && !_failed)
                Logger.Warn("Windows slider unavailable; using EdgeSlide's own overlay.");
            _failed = !ok;
        }
        finally
        {
            Volatile.Write(ref _requestInFlight, 0);
        }
    }

    private bool TryShow(int flyout)
    {
        try
        {
            return _display != null && _display.ShowFlyout(flyout, 0) >= 0;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or InvalidComObjectException)
        {
            return false;
        }
    }

    private static IShellFlyoutDisplay? Connect()
    {
        try
        {
            Type? shellType = Type.GetTypeFromCLSID(ImmersiveShellClsid);
            if (shellType == null || Activator.CreateInstance(shellType) is not IShellServiceProvider shell)
                return null;

            Guid id = typeof(IShellFlyoutDisplay).GUID; // the service and interface IDs are the same
            return shell.QueryService(ref id, ref id, out object? service) >= 0
                ? service as IShellFlyoutDisplay
                : null;
        }
        catch (Exception ex)
        {
            Logger.Warn($"Could not reach the Windows shell flyouts: {ex.Message}");
            return null;
        }
    }

    private static readonly Guid ImmersiveShellClsid = new("C2F03A33-21F5-47FA-B4BB-156362A2F239");

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellServiceProvider
    {
        [PreserveSig]
        int QueryService(ref Guid service, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object? result);
    }

    [ComImport, Guid("41F9D2FB-7834-4AB6-8B1B-73E74064B465"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellFlyoutDisplay
    {
        [PreserveSig]
        int ShowFlyout(int flyout, uint reserved);
    }
}
