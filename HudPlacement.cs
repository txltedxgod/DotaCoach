using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;

namespace DotaCoach;

record struct HudViewport(int Left, int Top, int Width, int Height, uint Dpi, bool GameWindow, bool Minimized = false)
{
    public bool CanShowHud(bool gameInForeground) => GameWindow && !Minimized && gameInForeground;
}
record struct HudSize(int Width, int Height);
record struct HudCoordinates(int X, int Y);

static class HudPlacement
{
    public const int MinimumScale = 60;
    public const int MaximumScale = 150;
    public const int DefaultWidth = 340;

    public static int ClampScale(int percent) => Math.Clamp(percent, MinimumScale, MaximumScale);

    public static bool IsCustom(double? x, double? y) =>
        x is >= 0 and <= 1 && y is >= 0 and <= 1;

    public static HudCoordinates Resolve(HudViewport viewport, HudSize card, int corner, double? x, double? y)
    {
        if (IsCustom(x, y))
            return Clamp(viewport, card, x.GetValueOrDefault() * viewport.Width, y.GetValueOrDefault() * viewport.Height);

        double scale = viewport.Dpi / 96.0;
        double left = corner % 2 == 0 ? 14 * scale : viewport.Width - card.Width - 14 * scale;
        double top = corner < 2 ? 76 * scale : viewport.Height - card.Height - 22 * scale;
        return Clamp(viewport, card, left, top);
    }

    public static HudCoordinates Clamp(HudViewport viewport, HudSize card, double x, double y) => new(
        (int)Math.Round(Math.Clamp(x, 0, Math.Max(0, viewport.Width - card.Width))),
        (int)Math.Round(Math.Clamp(y, 0, Math.Max(0, viewport.Height - card.Height))));
}

sealed class GameViewportLocator
{
    private nint game;
    private long checkedAt = -1000;

    public HudViewport Current()
    {
        long now = Environment.TickCount64;
        if (now - checkedAt >= 1000)
        {
            checkedAt = now;
            game = 0;
            foreach (var process in Process.GetProcessesByName("dota2"))
            {
                using (process)
                {
                    if (game != 0) continue;
                    try { game = process.MainWindowHandle; }
                    catch (InvalidOperationException) { }
                    catch (Win32Exception) { }
                }
            }
        }

        return OverlayWindowNative.ClientViewport(game) ?? OverlayWindowNative.PrimaryWorkArea();
    }
}

static class OverlayWindowNative
{
    private const int ExtendedStyle = -20;
    private const int PassThrough = 0x00000020 | 0x00000080 | 0x00080000 | 0x08000000;
    private const uint NoSize = 0x0001, NoMove = 0x0002, NoZOrder = 0x0004, NoActivate = 0x0010, FrameChanged = 0x0020;

    public static void EnablePassThrough(nint window)
    {
        int style = GetWindowLong(window, ExtendedStyle);
        if ((style & PassThrough) == PassThrough) return;
        Marshal.SetLastPInvokeError(0);
        int previous = SetWindowLong(window, ExtendedStyle, style | PassThrough);
        int error = Marshal.GetLastPInvokeError();
        if (previous == 0 && error != 0) throw new Win32Exception(error, Loc.T("Failed to make the overlay card click-through.", "Не вдалося зробити картку прозорою для кліків."));
        if (!SetWindowPos(window, 0, 0, 0, 0, 0, NoSize | NoMove | NoZOrder | NoActivate | FrameChanged))
            throw new Win32Exception(Marshal.GetLastPInvokeError(), Loc.T("Failed to update the overlay card window style.", "Не вдалося оновити стиль вікна картки."));
        if (!PassesInput(window)) throw new InvalidOperationException(Loc.T("Windows did not apply mouse transparency to the overlay card.", "Windows не застосувала прозорість картки для миші."));
    }

    public static bool PassesInput(nint window) => (GetWindowLong(window, ExtendedStyle) & PassThrough) == PassThrough;

    public static HudViewport? ClientViewport(nint window)
    {
        if (window == 0 || !GetClientRect(window, out var rect) || rect.Right <= 0 || rect.Bottom <= 0)
            return null;
        uint dpi = Math.Max(96u, GetDpiForWindow(window));
        if (IsIconic(window))
        {
            var work = WorkArea(window);
            return new(work.Left, work.Top, rect.Right, rect.Bottom, dpi, true, Minimized: true);
        }
        var origin = new NativePoint();
        if (!ClientToScreen(window, ref origin)) return null;
        return new(origin.X, origin.Y, rect.Right, rect.Bottom, dpi, true);
    }

    public static HudViewport PrimaryWorkArea() => WorkArea(0);

    private static HudViewport WorkArea(nint window)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        uint dpi = Math.Max(96u, GetDpiForSystem());
        var monitor = MonitorFromWindow(window, window == 0 ? 1u : 2u);
        if (GetMonitorInfo(monitor, ref info) && info.Work.Right > info.Work.Left && info.Work.Bottom > info.Work.Top)
            return new(info.Work.Left, info.Work.Top, info.Work.Right - info.Work.Left, info.Work.Bottom - info.Work.Top, dpi, false);
        var work = SystemParameters.WorkArea;
        return new((int)work.Left, (int)work.Top, Math.Max(1, (int)work.Width), Math.Max(1, (int)work.Height), dpi, false);
    }

    public static HudSize? WindowSize(nint window) => window != 0 && GetWindowRect(window, out var rect)
        && rect.Right > rect.Left && rect.Bottom > rect.Top
        ? new(rect.Right - rect.Left, rect.Bottom - rect.Top) : null;

    public static bool Move(nint window, int x, int y)
    {
        if (GetWindowRect(window, out var rect) && rect.Left == x && rect.Top == y) return true;
        return SetWindowPos(window, 0, x, y, 0, 0, NoSize | NoZOrder | NoActivate);
    }

    public static nint HitAt(int x, int y) => WindowFromPoint(new NativePoint { X = x, Y = y });
    public static nint Foreground => GetForegroundWindow();

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public NativeRect Screen, Work; public uint Flags; }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLong(nint window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong(nint window, int index, int value);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out NativeRect rect);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint window, out NativeRect rect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint window, ref NativePoint point);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")] private static extern uint GetDpiForSystem();
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(NativePoint position);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
}
