using System.Runtime.InteropServices;

namespace DotaCoach;

readonly record struct ReadyPoint(int X, int Y);

sealed class ReadyGate
{
    private ReadyPoint? previous;
    private int matches, misses, clicks;
    private DateTime retryAt;

    public bool Observe(ReadyPoint? point, DateTime now)
    {
        // A popup can disappear while Dota is in the background, without a single negative frame.
        if (clicks > 0 && now - retryAt > TimeSpan.FromSeconds(30))
        {
            clicks = 0;
            Interrupt();
        }
        if (point is not { } current)
        {
            previous = null;
            matches = 0;
            if (++misses >= 4) clicks = 0;
            return false;
        }
        misses = 0;
        matches = previous is { } last && Math.Abs(last.X - current.X) <= 8 && Math.Abs(last.Y - current.Y) <= 8
            ? matches + 1 : 1;
        previous = current;
        return matches >= 2 && (clicks == 0 || clicks == 1 && now >= retryAt);
    }

    public void MarkClicked(DateTime now)
    {
        clicks++;
        retryAt = now.AddMilliseconds(600);
    }

    public void Interrupt()
    {
        previous = null;
        matches = 0;
    }
}

static class ReadyButton
{
    public const double CropLeft = .30, CropTop = .19, CropWidth = .40, CropHeight = .46;
    // Normalized white letter masks for the native English and Russian labels.
    internal static readonly string[] English =
    [
        "000010000000111100001111000111110011100001111111",
        "000010000001111100001111000111110011110001111111",
        "000111000001111100011111000111100011111001111111",
        "000111000011000000111000000110000011011000011000",
        "000111000011000000110000000111000011011000011000",
        "000101100011000000110000000111100011011000011000",
        "001101100011000000110000000111100011110000011000",
        "001101100011000000110000000110000011110000011000",
        "011111110011000000111000000110000011000000011000",
        "011111110011100100111101000110000011000000011000",
        "011000111001111100011111000111110011000000011000",
        "110000011000111100001111000111110011000000011000",
    ];
    internal static readonly string[] Russian =
    [
        "011111001110001000010010001100011100111110011000",
        "111111001111001100010010001100111100111110011000",
        "110011001011001100110010001100110100001000011000",
        "110011001001001101110010001100100100001000011000",
        "110011001001001101110010001100100100001000011000",
        "110011001011001111010011111100110100001000011110",
        "110011001111001110010011111100011100001000011110",
        "110011001110001110010010001100010100001000011011",
        "110011001000001110010010001100010100001000011011",
        "110011001000001100010010001100110100001000011011",
        "110011001000001100010010001100100100001000011110",
        "110011001000001000010010001101100100001000011100",
    ];

    public static ReadyPoint? Find(byte[] bgra, int width, int height, int clientWidth, int clientHeight)
    {
        if (width <= 0 || height <= 0 || (long)width * height * 4 != bgra.Length) return null;
        int center = width / 2, best = 0;
        ReadyPoint? found = null;
        for (int row = 3; row < height - 3; row += 2)
        {
            int left = center, right = center;
            while (left > 0 && Green(left - 1, row)) left--;
            while (right < width - 1 && Green(right + 1, row)) right++;
            int span = right - left;
            if (span < clientWidth * .09 || span > clientWidth * .30 || Math.Abs(left + right - width) > clientWidth * .06)
                continue;
            if (left < 4 || right + 4 >= width || Green(left - 4, row) || Green(right + 4, row)) continue;
            int wing = left + span / 8;
            int top = row, bottom = row;
            while (top > 0 && Green(wing, top - 1)) top--;
            while (bottom < height - 1 && Green(wing, bottom + 1)) bottom++;
            int tall = bottom - top;
            if (tall < clientHeight * .025 || tall > clientHeight * .10 || span < tall * 3 || span > tall * 9) continue;
            if (row - top < 3 || bottom - row < 3) continue;

            int minX = width, maxX = 0, minY = height, maxY = 0;
            for (int y = top + tall / 6; y <= bottom - tall / 6; y++)
            for (int x = left + span / 6; x <= right - span / 6; x++)
            {
                if (!White(x, y)) continue;
                minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
                minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
            }
            int textWidth = maxX - minX, textHeight = maxY - minY;
            if (textHeight < 7 || textWidth < textHeight * 4 || textWidth > textHeight * 10
                || textWidth < span * .24 || textWidth > span * .65 || Math.Abs(minX + maxX - left - right) > span * .13)
                continue;
            int score = Math.Max(Score(English), Score(Russian));
            int threshold = textHeight < 12 ? 57 : 67;
            if (score < threshold || score <= best) continue;
            best = score;
            found = new((left + right) / 2, (top + bottom) / 2);

            int Score(string[] template)
            {
                int common = 0, union = 0;
                for (int y = 0; y < template.Length; y++)
                for (int x = 0; x < template[y].Length; x++)
                {
                    bool mask = template[y][x] == '1';
                    bool white = White(minX + (int)Math.Round(x * textWidth / 47.0), minY + (int)Math.Round(y * textHeight / 11.0));
                    if (mask && white) common++;
                    if (mask || white) union++;
                }
                return union == 0 ? 0 : common * 100 / union;
            }
        }
        return found;

        bool Green(int x, int y)
        {
            int i = (y * width + x) * 4;
            int b = bgra[i], g = bgra[i + 1], r = bgra[i + 2];
            return g >= 54 && g - r >= 14 && g - b >= 6 && g * 5 >= r * 6;
        }

        bool White(int x, int y)
        {
            int i = (y * width + x) * 4;
            return bgra[i] >= 177 && bgra[i + 1] >= 177 && bgra[i + 2] >= 177;
        }
    }
}

sealed class AutoAccept
{
    private readonly ReadyGate gate = new();
    private nint lastWindow;
    private DateTime lastPoll;
    private string status = Loc.T("Waiting for match invite", "Очікую на запрошення");
    private readonly string? diagnostics = Environment.GetEnvironmentVariable("DOTA_COACH_ACCEPT_TRACE");
    public string Status
    {
        get => status;
        private set
        {
            if (value == status) return;
            status = value;
            Trace(value);
        }
    }

    private void Trace(string message)
    {
        if (diagnostics is null) return;
        try { System.IO.File.AppendAllText(diagnostics, $"{DateTime.UtcNow:O} {message}{Environment.NewLine}"); }
        catch (Exception problem) when (problem is System.IO.IOException or UnauthorizedAccessException) { }
    }

    public void Poll(bool enabled, bool matchInProgress)
    {
        if (!enabled) { Status = Loc.T("Disabled", "Вимкнено"); gate.Interrupt(); lastWindow = 0; return; }
        var now = DateTime.UtcNow;
        if (now - lastPoll < TimeSpan.FromMilliseconds(95)) return;
        lastPoll = now;
        if (matchInProgress) { Status = Loc.T("Match in progress", "Матч триває"); gate.Observe(null, now); return; }
        nint window = GetForegroundWindow();
        if (window == 0 || !IsDota(window) || IsIconic(window))
        {
            gate.Interrupt();
            Status = Loc.T("Bring Dota 2 to foreground", "Виведи Dota 2 на передній план");
            return;
        }
        if (lastWindow != window) { gate.Interrupt(); lastWindow = window; }
        if (!GetClientRect(window, out var rect) || rect.Right < 640 || rect.Bottom < 400)
        {
            Status = Loc.T("Dota 2 window is too small", "Вікно Dota 2 занадто мале");
            return;
        }
        var origin = new Point();
        if (!ClientToScreen(window, ref origin)) { gate.Interrupt(); return; }
        int left = origin.X + (int)(rect.Right * ReadyButton.CropLeft), top = origin.Y + (int)(rect.Bottom * ReadyButton.CropTop);
        int width = (int)(rect.Right * ReadyButton.CropWidth), height = (int)(rect.Bottom * ReadyButton.CropHeight);
        var pixels = Capture(left, top, width, height);
        if (pixels is null) { gate.Interrupt(); Status = Loc.T("Failed to read Dota 2 window", "Не вдалося прочитати вікно Dota 2"); return; }
        var point = ReadyButton.Find(pixels, width, height, rect.Right, rect.Bottom);
        if (!gate.Observe(point, now))
        {
            if (point is null) Status = Loc.T("Waiting for match invite", "Очікую на запрошення");
            return;
        }
        if (point is { } p && Click(window, left + p.X, top + p.Y, leaveCursorForFrame: true))
        {
            gate.MarkClicked(now);
            Trace(Loc.T($"Click 'Accept' · {rect.Right}×{rect.Bottom} · {left + p.X},{top + p.Y}.", $"Клік по «Прийняти» · {rect.Right}×{rect.Bottom} · {left + p.X},{top + p.Y}."));
            Status = Loc.T("Clicked 'Accept'", "Клік по «Прийняти» надіслано");
            System.Media.SystemSounds.Asterisk.Play();
        }
        else Status = Loc.T("Button covered by another window or mouse busy", "Кнопка перекрита іншим вікном або миша зайнята");
    }

    internal static bool IsDotaForeground()
    {
        nint window = GetForegroundWindow();
        return window != 0 && !IsIconic(window) && IsDota(window);
    }

    internal static DraftViewport? ForegroundViewport()
    {
        nint window = GetForegroundWindow();
        if (window == 0 || !IsDota(window) || IsIconic(window) || !GetClientRect(window, out var rect)
            || rect.Right < 640 || rect.Bottom < 400) return null;
        var origin = new Point();
        return ClientToScreen(window, ref origin) ? new(window, origin.X, origin.Y, rect.Right, rect.Bottom) : null;
    }

    internal static bool CalibrationChord() => GetAsyncKeyState(0x11) < 0 && GetAsyncKeyState(0x12) < 0 && GetAsyncKeyState(0x78) < 0;
    internal static ReadyPoint? Cursor(DraftViewport view) => GetCursorPos(out var point) && WindowFromPoint(point) == view.Window
        ? new(point.X - view.Left, point.Y - view.Top) : null;
    internal static bool DraftClick(DraftViewport view, int x, int y, bool right = false) => ForegroundViewport() == view
        && Click(view.Window, view.Left + x, view.Top + y, right, leaveCursorForFrame: !right);
    internal static byte[]? DraftPixels(DraftViewport view, int x, int y, int width, int height) =>
        x >= 0 && y >= 0 && width > 0 && height > 0 && x <= view.Width - width && y <= view.Height - height
        && WindowFromPoint(new Point { X = view.Left + x + width / 2, Y = view.Top + y + height / 2 }) == view.Window
        ? Capture(view.Left + x, view.Top + y, width, height) : null;

    private static bool IsDota(nint window)
    {
        GetWindowThreadProcessId(window, out uint pid);
        if (pid == 0) return false;
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById((int)pid);
            return string.Equals(process.ProcessName, "dota2", StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    private static bool Click(nint window, int x, int y, bool right = false, bool leaveCursorForFrame = false)
    {
        var target = new Point { X = x, Y = y };
        if (GetForegroundWindow() != window || WindowFromPoint(target) != window || GetAsyncKeyState(1) < 0 || GetAsyncKeyState(2) < 0
            || !GetCursorPos(out var previous) || !SetCursorPos(x, y)) return false;

        // Send down/up together. A partial OS result still needs an explicit button release.
        bool restoreAfterFrame = false;
        try
        {
            if (GetForegroundWindow() != window || WindowFromPoint(target) != window) return false;
            Input[] input = [new() { Mouse = new() { Flags = right ? 8u : 2u } }, new() { Mouse = new() { Flags = right ? 16u : 4u } }];
            int size = Marshal.SizeOf<Input>();
            uint sent = SendInput((uint)input.Length, input, size);
            if (sent == 1) SendInput(1, [input[1]], size);
            restoreAfterFrame = sent > 0 && leaveCursorForFrame;
            return sent == 2;
        }
        finally
        {
            if (restoreAfterFrame)
                _ = RestoreAfterFrame();
            else
                RestoreCursor();
        }

        async Task RestoreAfterFrame()
        {
            await Task.Delay(90);
            if (GetForegroundWindow() == window && GetAsyncKeyState(1) >= 0 && GetAsyncKeyState(2) >= 0)
                RestoreCursor();
        }

        void RestoreCursor()
        {
            if (GetCursorPos(out var current) && current.X == x && current.Y == y) SetCursorPos(previous.X, previous.Y);
        }
    }

    private static byte[]? Capture(int x, int y, int width, int height)
    {
        if (width > 4096 || height > 2304) return null;
        nint screen = GetDC(0);
        if (screen == 0) return null;
        nint dc = 0, image = 0, old = 0;
        try
        {
            dc = CreateCompatibleDC(screen);
            if (dc == 0) return null;
            var info = new BitmapInfo { Size = 40, Width = width, Height = -height, Planes = 1, Bits = 32 };
            image = CreateDIBSection(dc, ref info, 0, out nint bits, 0, 0);
            if (image == 0 || bits == 0) return null;
            old = SelectObject(dc, image);
            if (old == 0 || old == -1 || !BitBlt(dc, 0, 0, width, height, screen, x, y, 0x00CC0020)) return null;
            var buffer = new byte[width * height * 4];
            Marshal.Copy(bits, buffer, 0, buffer.Length);
            return buffer;
        }
        finally
        {
            if (old != 0 && old != -1) SelectObject(dc, old);
            if (image != 0) DeleteObject(image);
            if (dc != 0) DeleteDC(dc);
            ReleaseDC(0, screen);
        }
    }

    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, Bits;
        public uint Compression, ImageBytes;
        public int XPels, YPels;
        public uint ColorsUsed, ColorsImportant;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput { public int X, Y; public uint Data, Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Input { public uint Type; public MouseInput Mouse; }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint window, out Rect rect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint window, ref Point point);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, Input[] input, int size);
    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint dc, ref BitmapInfo info, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint value);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint value);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(nint to, int x, int y, int width, int height, nint from, int sx, int sy, uint op);
}
