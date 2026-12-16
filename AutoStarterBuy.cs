namespace DotaCoach;

record StarterShopLayout(DraftPatch Heading, DraftPatch[] EmptySlots, Dictionary<string, DraftPatch> Items,
    DraftPatch[]? Columns = null);

sealed class AutoStarterBuy(Catalog catalog, Preferences prefs)
{
    private long session;
    private List<(string Label, int Radius, string? Item)>? calibration;
    private readonly List<DraftPatch> recorded = [];
    private (DraftViewport View, ReadyPoint Point, DateTime At)? shot;
    private bool keyHeld;
    public bool Calibrating => calibration is not null;
    public StarterShopLayout Layout => prefs.StarterShop ?? AutomationPresets.Starter;
    private Queue<string>? queue;
    private string? hero;
    private int? expectedGold;
    private int lastGold;
    private int ownedBefore;
    private DateTime sentAt;
    private DateTime next;
    private bool finished;
    private static string WaitingStatus => Loc.T("Waiting for strategy screen.", "Очікую екран планування.");
    private static string DisabledStatus => Loc.T("Auto-buy is disabled.", "Автозакуп вимкнено.");
    private string status = prefs.AutoStartingBuy ? WaitingStatus : DisabledStatus;
    public string Status
    {
        get => status;
        private set
        {
            if (value == status) return;
            status = value;
            if (Environment.GetEnvironmentVariable("DOTA_COACH_DRAFT_TRACE") is not { } trace) return;
            try { System.IO.File.AppendAllText(trace, $"{DateTime.UtcNow:O} Start: {value}{Environment.NewLine}"); }
            catch (Exception problem) when (problem is System.IO.IOException or UnauthorizedAccessException) { }
        }
    }

    internal static string[] Missing(IEnumerable<string> selected, IEnumerable<string> current)
    {
        var owned = current.GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        return selected.Where(key =>
        {
            int count = owned.GetValueOrDefault(key);
            if (count < 1) return true;
            owned[key] = count - 1;
            return false;
        }).ToArray();
    }

    public void SetEnabled(bool enabled)
    {
        prefs.AutoStartingBuy = enabled;
        if (!Calibrating) Status = enabled ? WaitingStatus : DisabledStatus;
    }

    public void Arm(string[] items)
    {
        calibration = [(Loc.T("'Starting Items' header", "заголовок «Початкові предмети»"), 16, null)];
        for (int i = 1; i <= 6; i++)
            calibration.Add((Loc.T($"center of empty slot {i} (left to right, top to bottom)", $"центр порожнього слота {i} (зліва направо, зверху вниз)"), 8, null));
        calibration.AddRange(items.Distinct().Select(key => (Loc.T($"{catalog.Data.Items[key].Name} icon", $"значок {catalog.Data.Items[key].Name}"), 8, (string?)key)));
        recorded.Clear();
        shot = null;
        Prompt();
    }

    public void Cancel()
    {
        if (!Calibrating) return;
        calibration = null;
        shot = null;
        Status = Loc.T("Shop calibration cancelled.", "Калібрування магазину скасовано.");
    }

    private void Prompt() => Status = Loc.T(
        $"Record {calibration![recorded.Count].Label}. Press Ctrl+Alt+F9, then move cursor away.",
        $"Запиши {calibration![recorded.Count].Label}. Ctrl+Alt+F9, потім прибери курсор.");

    public void Capture(DateTime now, long matchSession, bool strategy, Action save)
    {
        if (calibration is null) return;
        bool chord = AutoAccept.CalibrationChord();
        if (chord && !keyHeld && shot is null)
        {
            if (strategy && AutoAccept.ForegroundViewport() is { } view && AutoAccept.Cursor(view) is { } point)
                shot = (view, point, now);
            else Status = Loc.T("Open the starting shop on the strategy screen and press Ctrl+Alt+F9 again.", "Відкрий стартовий магазин на екрані планування і повтори Ctrl+Alt+F9.");
        }
        keyHeld = chord;
        if (shot is not { } target || now - target.At < TimeSpan.FromMilliseconds(850)) return;
        shot = null;
        if (!strategy || AutoAccept.ForegroundViewport() != target.View)
        {
            Status = Loc.T("Screen changed. Return to the starting shop and repeat this point.", "Екран змінився. Повернися до стартового магазину і повтори точку.");
            return;
        }
        if (recorded.Count > 0 && (recorded[0].Width != target.View.Width || recorded[0].Height != target.View.Height))
        {
            recorded.Clear();
            Prompt();
            return;
        }
        var step = calibration[recorded.Count];
        if (recorded.Any(patch => Math.Abs(patch.X - target.Point.X) < 12 && Math.Abs(patch.Y - target.Point.Y) < 12))
        {
            Status = Loc.T("This point is already recorded. Choose the next slot or item.", "Цю точку вже записано. Обери наступний слот або предмет.");
            return;
        }
        int size = 2 * step.Radius + 1;
        var pixels = AutoAccept.DraftPixels(target.View, target.Point.X - step.Radius, target.Point.Y - step.Radius, size, size);
        if (pixels is null) { Prompt(); return; }
        recorded.Add(new(target.Point.X, target.Point.Y, target.View.Width, target.View.Height, step.Radius, pixels));
        if (recorded.Count < calibration.Count)
        {
            Prompt();
            System.Media.SystemSounds.Asterisk.Play();
            return;
        }
        var itemPatches = new Dictionary<string, DraftPatch>(StringComparer.Ordinal);
        for (int i = 7; i < calibration.Count; i++)
            itemPatches.Add(calibration[i].Item!, recorded[i]);
        prefs.StarterShop = new(recorded[0], recorded.Skip(1).Take(6).ToArray(), itemPatches);
        calibration = null;
        save();
        Status = Loc.T("Shop calibrated. Auto-buy is ready for the next strategy phase.", "Магазин відкалібровано. Автозакуп готовий до наступного планування.");
        session = matchSession;
        finished = true;
    }

    public void Poll(Status state, string[]? suggested, DraftContext? draft, long matchSession, DateTime seen, DateTime now)
    {
        if (Calibrating) return;
        if (!prefs.AutoStartingBuy) { Status = DisabledStatus; return; }
        if (matchSession == 0) return;
        if (session != matchSession)
        {
            session = matchSession;
            queue = null;
            expectedGold = null;
            hero = null;
            finished = false;
            next = default;
        }
        if (finished || now < next) return;
        next = now.AddMilliseconds(120);
        if (draft is not { Strategy: true, Side: "radiant" or "dire" } || state.Seconds is not (< 0 and >= -120)
            || now - seen > TimeSpan.FromSeconds(2) || state.Gold is null or < 0)
        {
            if (queue is null) Status = WaitingStatus;
            return;
        }
        var shop = Layout;
        if (AutoAccept.ForegroundViewport() is not { } view || !shop.Heading.Matches(view))
        { Status = Loc.T("Waiting for open Dota starting shop.", "Очікую відкритий стартовий магазин Dota."); return; }
        if (queue is null)
        {
            var chosen = prefs.StarterLoadout is { Length: > 0 } custom ? Missing(custom, state.Items) : suggested ?? [];
            if (chosen.Length == 0) return;
            if (chosen.Length > 6 || (state.OccupiedSlots ?? state.Items.Length) + chosen.Length > 6
                || chosen.Any(key => !shop.Items.ContainsKey(key) || !catalog.Data.Items.ContainsKey(key)))
            { Stop(Loc.T("Pack doesn't fit or item not found in starting shop.", "Набір не вміщується або предмет не знайдено в стартовому магазині.")); return; }
            if (chosen.Sum(key => catalog.Data.Items[key].Cost) > state.Gold)
            { Stop(Loc.T("Not enough gold for the full selected pack.", "На весь вибраний набір бракує золота.")); return; }
            if (shop.EmptySlots.Length != 6 || !shop.EmptySlots.All(slot => slot.Matches(view)))
            { Stop(Loc.T("Starting inventory already has items. Finish buying manually.", "У стартовому інвентарі вже є предмети. Закінчи закуп вручну.")); return; }
            queue = new(chosen);
            hero = state.Hero;
        }
        if (hero != state.Hero) { Stop(Loc.T("Hero changed. Auto-buy stopped.", "Герой змінився. Автозакуп зупинено.")); return; }
        int gold = state.Gold.Value;
        if (expectedGold is int expected)
        {
            bool freePurchaseConfirmed = expected != lastGold || queue.TryPeek(out var awaiting)
                && state.Items.Count(key => key == awaiting) > ownedBefore;
            if (gold != expected || seen <= sentAt || !freePurchaseConfirmed)
            {
                if (now - sentAt > TimeSpan.FromSeconds(2.5) || gold < lastGold && gold != expected)
                    Stop(Loc.T("Price or purchase not confirmed. Check inventory.", "Ціна або покупка не підтвердилася. Перевір інвентар."));
                return;
            }
            expectedGold = null;
            queue.Dequeue();
        }
        if (!queue.TryPeek(out string? item)) { Stop(Loc.T("Starting pack purchased.", "Стартовий набір куплено.")); return; }
        var patch = shop.Items[item];
        int cost = catalog.Data.Items[item].Cost;
        if (cost > gold) { Stop(Loc.T($"Not enough gold for {catalog.Data.Items[item].Name}.", $"Бракує золота на {catalog.Data.Items[item].Name}.")); return; }
        bool knownGrid = shop.Columns is { Length: >= 3 } columns && columns.All(column => column.Matches(view));
        if (!patch.MatchesIcon(view) && !knownGrid)
        { Status = Loc.T($"Waiting for {catalog.Data.Items[item].Name} icon in shop.", $"Очікую значок {catalog.Data.Items[item].Name} у магазині."); return; }
        if (!AutoAccept.DraftClick(view, patch.X, patch.Y, right: true)) return;
        lastGold = gold;
        ownedBefore = state.Items.Count(key => key == item);
        expectedGold = gold - cost;
        sentAt = now;
        Status = Loc.T($"Buying {catalog.Data.Items[item].Name}…", $"Купую {catalog.Data.Items[item].Name}…");
    }

    private void Stop(string message)
    {
        finished = true;
        Status = message;
    }
}
