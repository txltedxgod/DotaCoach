namespace DotaCoach;

readonly record struct DraftViewport(nint Window, int Left, int Top, int Width, int Height);
record DraftPatch(int X, int Y, int Width, int Height, int Radius, byte[] Pixels)
{
    public bool Matches(DraftViewport view, bool redButton = false) => Observe(view, redButton) == true;

    public bool? ObservePhase(DraftViewport view)
    {
        if (Width != view.Width || Height != view.Height || Radius is < 8 or > 36) return null;
        int size = 2 * Radius + 1;
        var current = AutoAccept.DraftPixels(view, X - Radius, Y - Radius, size, size);
        return current is null || Pixels is null ? null : Similar(Pixels, current) || MatchesPhaseText(Pixels, current);
    }

    internal bool SelectedName(DraftViewport view)
    {
        if (Width != view.Width || Height != view.Height || Radius is < 8 or > 36) return false;
        int n = Radius * 2 + 1;
        if (Pixels is null || Pixels.Length != n * n * 4) return false;
        const int pad = 6;
        int width = n + 2 * pad;
        var image = AutoAccept.DraftPixels(view, X - Radius - pad, Y - Radius - pad, width, width);
        return image is not null && MatchesNearbyText(image, width);
    }

    internal bool MatchesNearbyText(byte[] image, int width)
    {
        int n = Radius * 2 + 1;
        if (width < n || image.Length != width * width * 4) return false;
        byte[] candidate = new byte[n * n * 4];
        for (int y = 0; y <= width - n; y++)
        for (int x = 0; x <= width - n; x++)
        {
            for (int row = 0; row < n; row++)
                Buffer.BlockCopy(image, ((row + y) * width + x) * 4, candidate, row * n * 4, n * 4);
            if (MatchesPhaseText(Pixels, candidate)) return true;
        }
        return false;
    }

    internal static bool MatchesPhaseText(byte[] reference, byte[] current)
    {
        if (reference.Length != current.Length || current.Length % 4 != 0) return false;
        int expected = 0, actual = 0, overlap = 0;
        bool Bright(byte[] pixels, int i) => pixels[i] >= 120 && pixels[i + 1] >= 120 && pixels[i + 2] >= 120;
        for (int i = 0; i < reference.Length; i += 4)
        {
            bool a = Bright(reference, i), b = Bright(current, i);
            if (a) expected++;
            if (b) actual++;
            if (a && b) overlap++;
        }
        return expected >= 20 && overlap >= expected * .85 && overlap >= actual * .85;
    }

    public bool? Observe(DraftViewport view, bool redButton = false)
    {
        if (Width != view.Width || Height != view.Height || Radius is < 8 or > 36
            || Pixels is null || Pixels.Length != (2 * Radius + 1) * (2 * Radius + 1) * 4) return null;
        int size = 2 * Radius + 1;
        var current = AutoAccept.DraftPixels(view, X - Radius, Y - Radius, size, size);
        return current is null ? null : Similar(Pixels, current) || redButton && MatchesRedButtonText(Pixels, current);
    }

    public bool MatchesIcon(DraftViewport view)
    {
        if (Width != view.Width || Height != view.Height || Radius is < 8 or > 16) return false;
        int size = 2 * Radius + 1;
        var current = AutoAccept.DraftPixels(view, X - Radius, Y - Radius, size, size);
        if (current is null || Pixels is null || current.Length != Pixels.Length) return false;
        if (Similar(Pixels, current)) return true;
        double covariance = 0, varianceA = 0, varianceB = 0;
        int count = size * size;
        for (int channel = 0; channel < 3; channel++)
        {
            double a = 0, b = 0, ab = 0, aa = 0, bb = 0;
            for (int i = channel; i < current.Length; i += 4)
            {
                int first = Pixels[i], second = current[i];
                a += first;
                b += second;
                ab += first * second;
                aa += first * first;
                bb += second * second;
            }
            covariance += ab - a * b / count;
            varianceA += aa - a * a / count;
            varianceB += bb - b * b / count;
        }
        return varianceA > 10000 && varianceB > 10000
            && covariance >= .92 * Math.Sqrt(varianceA * varianceB);
    }

    internal static bool Similar(byte[] reference, byte[]? current)
    {
        if (current is null || reference.Length != current.Length || current.Length < 4) return false;
        int difference = 0, changed = 0;
        for (int i = 0; i < reference.Length; i += 4)
        {
            int pixel = Math.Abs(reference[i] - current[i]) + Math.Abs(reference[i + 1] - current[i + 1])
                + Math.Abs(reference[i + 2] - current[i + 2]);
            difference += pixel;
            if (pixel > 45) changed++;
        }
        int count = current.Length / 4;
        return difference <= 15 * count && changed <= count / 10;
    }

    private static bool MatchesRedButtonText(byte[] reference, byte[]? current)
    {
        if (current is null || reference.Length != current.Length) return false;
        int red = 0, expected = 0, overlap = 0, unexpected = 0;
        bool Bright(byte[] pixels, int i) => pixels[i] >= 180 && pixels[i + 1] >= 185 && pixels[i + 2] >= 190;
        for (int i = 0; i < reference.Length; i += 4)
        {
            if (current[i + 2] > current[i + 1] + 45 && current[i + 2] > current[i] + 65) red++;
            bool a = Bright(reference, i), b = Bright(current, i);
            if (a) expected++;
            if (a && b) overlap++;
            if (!a && b) unexpected++;
        }
        return red >= current.Length / 8 && expected >= 20
            && overlap >= expected * .85 && unexpected <= expected * .20;
    }
}

record DraftTarget(DraftPatch? Tile = null, DraftPatch? Name = null, DraftPatch? Action = null, DraftPatch? Phase = null, bool? IsPick = null)
{
    public bool Complete => Tile is not null && Name is not null && Action is not null;
}

sealed class AutoDraft(
    Catalog catalog,
    Preferences prefs,
    Func<DraftViewport?>? foreground = null,
    Func<DraftPatch, DraftViewport, bool, bool?>? observe = null,
    Func<DraftViewport, int, int, bool>? click = null,
    Func<DraftPatch, DraftViewport, bool?>? observePhase = null)
{
    internal static readonly string[] Bans = ["phantom_lancer", "sniper", "riki"];
    internal const string Pick = "nevermore";
    private (string Hero, int Step)? calibration;
    private DraftTarget calibrationTarget = new();
    private (DraftViewport View, ReadyPoint Point, DateTime At)? capture;
    private record Attempt(string Hero, bool Pick, DateTime At, DraftViewport View, DateTime? SentAt = null, int Clicks = 0, ReadyPoint? BanMark = null);
    private Attempt? pending;
    private long matchSession;
    private bool keyHeld, banSent, pickSent, pickStarted, pickClicked;
    private string? manualPickReason;
    private readonly Queue<string> recent = new();
    public string Recent => string.Join(Environment.NewLine, recent);
    private string? lastBanStatus, lastPickStatus;
    private readonly HashSet<string> skippedBans = [];
    private DateTime? bexSearchStarted;
    private readonly Func<DraftViewport?> getViewport = foreground ?? AutoAccept.ForegroundViewport;
    private readonly Func<DraftPatch, DraftViewport, bool, bool?> readPatch = observe ?? ((patch, view, red) => patch.Observe(view, red));
    private readonly Func<DraftPatch, DraftViewport, bool?> readPhase = observePhase ?? ((patch, view) => patch.ObservePhase(view));
    private readonly Func<DraftViewport, int, int, bool> sendClick = click ?? ((view, x, y) => AutoAccept.DraftClick(view, x, y));
    private readonly string? diagnostics = Environment.GetEnvironmentVariable("DOTA_COACH_DRAFT_TRACE");
    private string status = Loc.T("Auto-draft is disabled.", "Автодрафт вимкнено.");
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
        if (recent.Count == 24) recent.Dequeue();
        recent.Enqueue($"{DateTime.Now:HH:mm:ss.fff}  {message}");
        if (diagnostics is null) return;
        try { System.IO.File.AppendAllText(diagnostics, $"{DateTime.UtcNow:O} {message}{Environment.NewLine}"); }
        catch (Exception problem) when (problem is System.IO.IOException or UnauthorizedAccessException) { }
    }

    public static string Key(Hero hero) => hero.Key["npc_dota_hero_".Length..];

    internal DraftTarget? Target(string key, bool pick)
    {
        bool LegacyRole(string hero) => pick ? hero == Pick : Bans.Contains(hero);
        if (prefs.DraftTargets.TryGetValue(key, out var saved) && saved is { Complete: true }
            && (saved.IsPick == pick || saved.IsPick is null && LegacyRole(key)))
            return saved;
        if (!pick && key == "bex") return AutomationPresets.BexBan;
        return LegacyRole(key) ? AutomationPresets.Draft.GetValueOrDefault(key) : null;
    }

    public string Name(string key) => catalog.Find("npc_dota_hero_" + key)?.Name ?? key;
    private int Id(string key) => catalog.Find("npc_dota_hero_" + key)?.Id ?? -1;
    internal static string? NextBan(IEnumerable<string> queue, Func<string, bool> available) => queue.FirstOrDefault(available);
    internal static bool Eligible(DraftContext? draft, DateTime packetAt, DateTime now, bool verifiedScreen = false) =>
        draft is { SelectingHero: true, Side: "radiant" or "dire" } && (MatchResults.ValidId(draft.MatchId) || verifiedScreen)
        && now >= packetAt && now - packetAt <= TimeSpan.FromSeconds(6);

    internal static bool TurnAllows(DraftContext draft, bool pick) =>
        (draft.ActiveTeam is not (2 or 3) || draft.ActiveTeam == (draft.Side == "radiant" ? 2 : 3))
        && (draft.Picking is null || draft.Picking == pick);

    internal static bool ActionAllows(DraftContext draft, bool pick, bool visualPhase = false) =>
        TurnAllows(draft, pick) && (visualPhase ||
            draft.ActiveTeam is 2 or 3 && draft.Picking is not null && MatchResults.ValidId(draft.MatchId));

    public void Arm(string hero)
    {
        if (hero != prefs.DraftPick && !prefs.DraftBans.Contains(hero)) return;
        calibration = (hero, 0);
        calibrationTarget = new();
        capture = null;
        pending = null;
        Status = Loc.T($"{Name(hero)} · hover over portrait in grid and press Ctrl+Alt+F9. Then move cursor away.", $"{Name(hero)} · наведи на портрет у сітці й натисни Ctrl+Alt+F9. Потім прибери курсор.");
    }

    public void Cancel()
    {
        calibration = null;
        capture = null;
        pending = null;
        Status = Loc.T("Calibration cancelled.", "Налаштування скасовано.");
    }

    public void Poll(DraftContext? draft, long session, DateTime packetAt, DateTime now, bool preview, Action save, string? localHero = null)
    {
        if (preview) { pending = null; return; }
        if (calibration is { } config)
        {
            CaptureStep(config, now, save);
            return;
        }
        if (!prefs.AutoDraftBan && !prefs.AutoDraftPick) { pending = null; Status = Loc.T("Auto-draft is disabled.", "Автодрафт вимкнено."); return; }
        if (session != 0 && matchSession != session)
        {
            matchSession = session;
            banSent = pickSent = pickStarted = pickClicked = false;
            manualPickReason = null;
            pending = null;
            skippedBans.Clear();
            bexSearchStarted = null;
            lastBanStatus = lastPickStatus = null;
        }
        if (session != 0 && draft?.Strategy == true && localHero == "npc_dota_hero_" + prefs.DraftPick && pickClicked && !pickSent)
        {
            pickSent = true;
            pending = null;
            lastPickStatus = Loc.T($"Pick {Name(prefs.DraftPick)} confirmed in strategy.", $"Пік {Name(prefs.DraftPick)} підтверджено в плануванні.");
            Status = lastPickStatus;
        }
        if (session == 0 || !Eligible(draft, packetAt, now, verifiedScreen: true) || draft is null)
        {
            Status = lastPickStatus ?? lastBanStatus ?? Loc.T("Waiting for confirmed hero selection screen.", "Очікую підтверджений екран вибору героїв.");
            return;
        }
        bool Free(string key)
        {
            int id = Id(key);
            return id > 0 && !draft.Bans.Contains(id) && !draft.Allies.Contains(id) && !draft.Enemies.Contains(id);
        }
        var pick = prefs.DraftPick;
        var bans = prefs.DraftBans;
        if (prefs.AutoDraftPick && !pickSent && !Free(pick))
        {
            if (pickClicked && localHero == "npc_dota_hero_" + pick)
            {
                pickSent = true;
                lastPickStatus = Loc.T($"Pick {Name(pick)} confirmed by GSI.", $"Пік {Name(pick)} підтверджено GSI.");
            }
            if (pending is { Pick: true }) pending = null;
            if (!pickSent) manualPickReason = draft.Bans.Contains(Id(pick)) ? Loc.T($"{Name(pick)} is banned.", $"{Name(pick)} забанений.") : Loc.T($"{Name(pick)} is already taken.", $"{Name(pick)} вже зайнятий.");
        }
        if (getViewport() is not { } view)
        {
            Status = Loc.T("Bring Dota 2 window to foreground.", "Виведи вікно Dota 2 на передній план.");
            return;
        }
        bool? pickPhase = null, banPhase = null;
        bool CorrectPhase(DraftTarget target, bool isPick)
        {
            if (!TurnAllows(draft, isPick)) return false;
            if (ActionAllows(draft, isPick) ||
                target.Phase is { } phase && readPhase(phase, view) == true)
                return true;
            ref bool? observed = ref (isPick ? ref pickPhase : ref banPhase);
            observed ??= readPhase(AutomationPresets.DraftPhases[isPick ? "pick" : "ban"], view) == true;
            return observed.Value;
        }

        void Complete(Attempt action, bool visualBan = false)
        {
            pending = null;
            if (action.Pick) return; // Local hero is confirmed by GSI in the planning phase.
            banSent = true;
            lastBanStatus = draft.Bans.Contains(Id(action.Hero))
                ? Loc.T($"Ban {Name(action.Hero)} confirmed by GSI.", $"Бан {Name(action.Hero)} підтверджено GSI.")
                : visualBan ? Loc.T($"Ban {Name(action.Hero)} confirmed on grid.", $"Бан {Name(action.Hero)} підтверджено на сітці.")
                : Loc.T($"Ban {Name(action.Hero)} sent. Confirmation not received.", $"Бан {Name(action.Hero)} надіслано. Підтвердження не отримано.");
            Trace(lastBanStatus);
        }

        bool? ButtonReady(DraftTarget target, bool isPick)
        {
            bool selected = ReferenceEquals(target, AutomationPresets.BexBan)
                ? BexPortrait.Selected(view, target.Name!)
                : readPhase(target.Name!, view) == true ||
                    observePhase is null && target.Name!.SelectedName(view);
            return selected ? readPatch(target.Action!, view, !isPick) : null;
        }

        void TryConfirm(Attempt action, DraftTarget target)
        {
            var button = target.Action!;
            if (!sendClick(view, button.X, button.Y))
            {
                Trace(Loc.T($"Click on button {Name(action.Hero)} not sent.", $"Клік по кнопці {Name(action.Hero)} не надіслано."));
                if (now - action.At >= TimeSpan.FromMilliseconds(1100)) pending = null;
                return;
            }
            if (action.Pick) pickStarted = pickClicked = true;
            pending = action with { SentAt = now, Clicks = action.Clicks + 1 };
            Status = Loc.T($"Click sent · {(action.Pick ? "pick" : "ban")} {Name(action.Hero)}.", $"Клік надіслано · {(action.Pick ? "пік" : "бан")} {Name(action.Hero)}.");
        }

        if (pending is { } action)
        {
            var target = Target(action.Hero, action.Pick);
            bool enabled = action.Pick ? prefs.AutoDraftPick && pick == action.Hero : prefs.AutoDraftBan && bans.Contains(action.Hero);
            if (!action.Pick && action.SentAt is not null && draft.Bans.Contains(Id(action.Hero))) Complete(action);
            else if (!enabled || view != action.View || target is not { Complete: true } || !Free(action.Hero))
                pending = null;
            else
            {
                bool phase = CorrectPhase(target, action.Pick);
                bool? ready = phase ? ButtonReady(target, action.Pick) : null;
                if (action.SentAt is DateTime sentAt)
                {
                    var since = now - sentAt;
                    var retryWindow = TimeSpan.FromMilliseconds(action.Pick ? 480 : 650);
                    if (!action.Pick && action.BanMark is ReadyPoint mark && HasBanMark(view, mark))
                        Complete(action, visualBan: true);
                    else if (since < TimeSpan.FromMilliseconds(240) &&
                        (phase || !CorrectPhase(target with { Phase = null }, !action.Pick))) return;
                    else if (phase && ready == true && action.Clicks < (action.Pick ? 2 : 3)
                        && since < retryWindow)
                    {
                        TryConfirm(action, target);
                        return;
                    }
                    else if (since < retryWindow &&
                        (phase || !CorrectPhase(target with { Phase = null }, !action.Pick))) return;
                    else if (!action.Pick && phase && ready == true)
                    {
                        // The same verified ban remains actionable after retries. Try the next queued hero.
                        pending = null;
                        skippedBans.Add(action.Hero);
                        Trace(Loc.T($"Active ban button {Name(action.Hero)} remained after clicks · checking queue.", $"Активна кнопка бану {Name(action.Hero)} залишилася після кліків · перевіряю чергу."));
                    }
                    else Complete(action);
                }
                else if (phase && ready == true)
                {
                    TryConfirm(action, target);
                    return;
                }
                else if (now - action.At < TimeSpan.FromMilliseconds(1100)
                    && (phase || !CorrectPhase(target with { Phase = null }, !action.Pick))) return;
                else
                {
                    pending = null;
                    if (!action.Pick && phase) skippedBans.Add(action.Hero);
                    Trace(Loc.T($"Portrait or button {Name(action.Hero)} not confirmed · phase={phase}, button={ready}.", $"Портрет або кнопка {Name(action.Hero)} не підтвердилися · фаза={phase}, кнопка={ready}."));
                }
            }
        }

        bool TryStart(string key, bool isPick)
        {
            if (!Free(key) || !isPick && skippedBans.Contains(key) ||
                Target(key, isPick) is not { Complete: true, Tile: { } tile } target ||
                tile.Width != view.Width || tile.Height != view.Height || !CorrectPhase(target, isPick))
                return false;

            var attempt = new Attempt(key, isPick, now, view);
            if (ButtonReady(target, isPick) == true)
            {
                pending = attempt;
                TryConfirm(attempt, target);
                return true;
            }
            if (target.Phase is null && readPatch(tile, view, false) != true) return false;
            var point = new ReadyPoint(tile.X, tile.Y);
            if (foreground is null && view.Width == 1920 && view.Height == 1080 && key is ("nevermore" or "sniper" or "phantom_lancer"))
            {
                var location = LocateTile(view, tile);
                Trace($"Grid {key}: {location?.ToString() ?? "no match"}");
                if (location is not null)
                {
                    point = location.Value;
                    if (!isPick && !HasBanMark(view, point))
                        attempt = attempt with { BanMark = point };
                }
                else if (readPatch(tile, view, false) != true) return false;
            }
            if (ReferenceEquals(target, AutomationPresets.BexBan))
            {
                var location = BexPortrait.Find(view, tile);
                if (location is null)
                {
                    bexSearchStarted ??= now;
                    if (now - bexSearchStarted.Value < TimeSpan.FromMilliseconds(400)) return true;
                    Trace(Loc.T("Bex & Bogg · portrait unavailable, checking next hero.", "Bex & Bogg · портрет недоступний, перевіряю наступного героя."));
                    skippedBans.Add(key);
                    return false;
                }
                point = location.Value;
            }
            if (sendClick(view, point.X, point.Y))
            {
                if (isPick) pickStarted = true;
                pending = attempt;
                Status = Loc.T($"Checking name and button for {Name(key)}.", $"Перевіряю ім'я та кнопку для {Name(key)}.");
            }
            else Status = Loc.T($"Click on portrait {Name(key)} not sent.", $"Клік по портрету {Name(key)} не надіслано.");
            return true;
        }

        if (prefs.AutoDraftPick && !pickStarted && manualPickReason is null && TryStart(pick, true)) return;
        if (prefs.AutoDraftBan && !banSent && NextBan(bans, key => TryStart(key, false)) is not null) return;
        if (prefs.AutoDraftPick && !pickSent && (manualPickReason is not null || pickStarted))
            Status = manualPickReason is null && pickClicked
                ? Loc.T($"Pick {Name(pick)} sent. If selection is still open, pick hero manually.", $"Вибір {Name(pick)} надіслано. Якщо вибір ще відкрито, обери героя вручну.")
                : Loc.T($"{manualPickReason ?? $"Pick {Name(pick)} not confirmed."} Pick hero manually.", $"{manualPickReason ?? $"Пік {Name(pick)} не підтвердився."} Обери героя вручну.");
        else if (lastBanStatus is not null || lastPickStatus is not null)
            Status = string.Join("  ", new[] { lastBanStatus, lastPickStatus }.OfType<string>());
        else
            Status = Loc.T($"Waiting for phase & calibration · {view.Width}×{view.Height} · GSI {draft.Picking?.ToString() ?? "—"}/{draft.ActiveTeam?.ToString() ?? "—"}.", $"Очікую фазу і калібрування · {view.Width}×{view.Height} · GSI {draft.Picking?.ToString() ?? "—"}/{draft.ActiveTeam?.ToString() ?? "—"}.");
    }

    private static bool HasBanMark(DraftViewport view, ReadyPoint point) =>
        AutoAccept.DraftPixels(view, point.X - 23, point.Y - 31, 47, 63) is { } pixels && MatchesBanMark(pixels);

    internal static bool MatchesBanMark(byte[] pixels)
    {
        const int width = 47;
        if (pixels.Length != width * 63 * 4) return false;
        int RedTint(int x, int y)
        {
            int i = ((y + 31) * width + x + 23) * 4;
            return Math.Min(pixels[i + 2] - pixels[i + 1], pixels[i + 2] - pixels[i] + 7);
        }

        // Turbo dims the portrait and paints a thin red slash from lower left to upper right.
        for (int shift = -5; shift <= 5; shift++)
        {
            int top = 0, middle = 0, bottom = 0;
            for (int y = -27; y <= 21; y += 6)
            {
                int x = shift - (int)Math.Round(.44 * y);
                int center = Math.Max(RedTint(x, y), Math.Max(RedTint(x - 1, y), RedTint(x + 1, y)));
                if (center < 9 || center < Math.Max(RedTint(x - 6, y), RedTint(x + 6, y)) + 8) continue;
                if (y <= -15) top++;
                else if (y >= 9) bottom++;
                else middle++;
            }
            if (top >= 2 && bottom >= 2 && top + middle + bottom >= 7) return true;
        }
        return false;
    }

    private static ReadyPoint? LocateTile(DraftViewport view, DraftPatch tile)
    {
        if (tile.Radius != 13 || tile.Pixels?.Length != 27 * 27 * 4) return null;
        const int left = 450, top = 200, width = 320, height = 530;
        if (tile.X < left || tile.X >= left + width || tile.Y < top || tile.Y >= top + height) return null;
        var image = AutoAccept.DraftPixels(view, left, top, width, height);
        if (image is null) return null;
        ReadyPoint? best = null;
        double score = .82;
        for (int y = 247; y < 700; y += 83)
        for (int x = 477; x < 760; x += 51)
        for (int dy = -6; dy <= 6; dy++)
        for (int dx = -5; dx <= 5; dx++)
        {
            double current = BexPortrait.Correlation(image, width, x + dx - left, y + dy - top, tile);
            if (current <= score) continue;
            score = current;
            best = new(x + dx, y + dy);
        }
        return best;
    }

    private void CaptureStep((string Hero, int Step) config, DateTime now, Action save)
    {
        bool chord = AutoAccept.CalibrationChord();
        if (chord && !keyHeld && capture is null && AutoAccept.ForegroundViewport() is { } view
            && AutoAccept.Cursor(view) is { } point)
            capture = (view, point, now);
        keyHeld = chord;
        if (capture is not { } shot || now - shot.At < TimeSpan.FromMilliseconds(850)) return;
        capture = null;
        if (AutoAccept.ForegroundViewport() != shot.View)
        { Status = Loc.T("Focus changed. Press Ctrl+Alt+F9 again inside the Dota window.", "Фокус змінився. Повтори Ctrl+Alt+F9 у вікні Dota."); return; }
        int radius = config.Step is 0 or 3 ? 13 : 26;
        int size = 2 * radius + 1;
        var pixels = AutoAccept.DraftPixels(shot.View, shot.Point.X - radius, shot.Point.Y - radius, size, size);
        if (pixels is null || pixels.Where((value, i) => i % 4 != 3).Distinct().Take(32).Count() < 32)
        { Status = Loc.T("Region is unreadable. Hover over the center of the target text or portrait and try again.", "Область не читається. Наведи на центр потрібного тексту чи портрета й повтори."); return; }
        var patch = new DraftPatch(shot.Point.X, shot.Point.Y, shot.View.Width, shot.View.Height, radius, pixels);
        calibrationTarget = config.Step switch
        {
            0 => new(Tile: patch),
            1 => calibrationTarget with { Name = patch },
            2 => calibrationTarget with { Action = patch },
            _ => calibrationTarget with { Phase = patch },
        };
        if (config.Step == 3)
        {
            calibration = null;
            prefs.DraftTargets[config.Hero] = calibrationTarget with { IsPick = config.Hero == prefs.DraftPick };
            save();
            Status = Loc.T($"{Name(config.Hero)} · calibration saved.", $"{Name(config.Hero)} · калібрування збережено.");
            return;
        }
        calibration = (config.Hero, config.Step + 1);
        Status = config.Step switch
        {
            0 => Loc.T("Select the portrait manually. Record the selected hero's name.", "Обери портрет вручну. Запиши ім'я вибраного героя."),
            1 => Loc.T(
                $"Record the text of the active {(config.Hero == prefs.DraftPick ? "pick" : "ban")} button.",
                $"Запиши текст активної кнопки {(config.Hero == prefs.DraftPick ? "піку" : "бану")}."),
            _ => Loc.T(
                "Record the current pick or ban phase title next to the timer. Avoid changing digits.",
                "Запиши заголовок поточної фази піку чи бану поруч із таймером. Не захоплюй змінні цифри.")
        };
        Status += Loc.T(" Press Ctrl+Alt+F9 in Dota and move cursor away.", " Натисни Ctrl+Alt+F9 у Dota й прибери курсор.");
        System.Media.SystemSounds.Asterisk.Play();
    }
}
