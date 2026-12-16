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
    private const string WaitingStatus = "Жду экран планирования.";
    private const string DisabledStatus = "Автозакуп выключен.";
    private string status = prefs.AutoStartingBuy ? WaitingStatus : DisabledStatus;
    public string Status
    {
        get => status;
        private set
        {
            if (value == status) return;
            status = value;
            if (Environment.GetEnvironmentVariable("DOTA_COACH_DRAFT_TRACE") is not { } trace) return;
            try { System.IO.File.AppendAllText(trace, $"{DateTime.UtcNow:O} Старт: {value}{Environment.NewLine}"); }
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
        calibration = [("заголовок «Начальные предметы»", 16, null)];
        for (int i = 1; i <= 6; i++)
            calibration.Add(($"центр пустого слота {i} (слева направо, сверху вниз)", 8, null));
        calibration.AddRange(items.Distinct().Select(key => ($"значок {catalog.Data.Items[key].Name}", 8, (string?)key)));
        recorded.Clear();
        shot = null;
        Prompt();
    }

    public void Cancel()
    {
        if (!Calibrating) return;
        calibration = null;
        shot = null;
        Status = "Калибровка магазина отменена.";
    }

    private void Prompt() => Status = $"Запиши {calibration![recorded.Count].Label}. Ctrl+Alt+F9, затем убери курсор.";

    public void Capture(DateTime now, long matchSession, bool strategy, Action save)
    {
        if (calibration is null) return;
        bool chord = AutoAccept.CalibrationChord();
        if (chord && !keyHeld && shot is null)
        {
            if (strategy && AutoAccept.ForegroundViewport() is { } view && AutoAccept.Cursor(view) is { } point)
                shot = (view, point, now);
            else Status = "Открой стартовый магазин на экране планирования и повтори Ctrl+Alt+F9.";
        }
        keyHeld = chord;
        if (shot is not { } target || now - target.At < TimeSpan.FromMilliseconds(850)) return;
        shot = null;
        if (!strategy || AutoAccept.ForegroundViewport() != target.View)
        {
            Status = "Экран изменился. Вернись в стартовый магазин и повтори точку.";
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
            Status = "Эта точка уже записана. Выбери следующий слот или предмет.";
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
        Status = "Магазин откалиброван. Автозакуп готов к следующему планированию.";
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
        { Status = "Жду открытый стартовый магазин Dota."; return; }
        if (queue is null)
        {
            var chosen = prefs.StarterLoadout is { Length: > 0 } custom ? Missing(custom, state.Items) : suggested ?? [];
            if (chosen.Length == 0) return;
            if (chosen.Length > 6 || (state.OccupiedSlots ?? state.Items.Length) + chosen.Length > 6
                || chosen.Any(key => !shop.Items.ContainsKey(key) || !catalog.Data.Items.ContainsKey(key)))
            { Stop("Набор не помещается или предмет не найден в стартовом магазине."); return; }
            if (chosen.Sum(key => catalog.Data.Items[key].Cost) > state.Gold)
            { Stop("На весь выбранный набор не хватает золота."); return; }
            if (shop.EmptySlots.Length != 6 || !shop.EmptySlots.All(slot => slot.Matches(view)))
            { Stop("В стартовом инвентаре уже есть предметы. Закончи закуп вручную."); return; }
            queue = new(chosen);
            hero = state.Hero;
        }
        if (hero != state.Hero) { Stop("Герой сменился. Автозакуп остановлен."); return; }
        int gold = state.Gold.Value;
        if (expectedGold is int expected)
        {
            bool freePurchaseConfirmed = expected != lastGold || queue.TryPeek(out var awaiting)
                && state.Items.Count(key => key == awaiting) > ownedBefore;
            if (gold != expected || seen <= sentAt || !freePurchaseConfirmed)
            {
                if (now - sentAt > TimeSpan.FromSeconds(2.5) || gold < lastGold && gold != expected)
                    Stop("Цена или покупка не подтвердилась. Проверь инвентарь.");
                return;
            }
            expectedGold = null;
            queue.Dequeue();
        }
        if (!queue.TryPeek(out string? item)) { Stop("Стартовый набор куплен."); return; }
        var patch = shop.Items[item];
        int cost = catalog.Data.Items[item].Cost;
        if (cost > gold) { Stop($"Не хватает золота на {catalog.Data.Items[item].Name}."); return; }
        bool knownGrid = shop.Columns is { Length: >= 3 } columns && columns.All(column => column.Matches(view));
        if (!patch.MatchesIcon(view) && !knownGrid)
        { Status = $"Жду значок {catalog.Data.Items[item].Name} в магазине."; return; }
        if (!AutoAccept.DraftClick(view, patch.X, patch.Y, right: true)) return;
        lastGold = gold;
        ownedBefore = state.Items.Count(key => key == item);
        expectedGold = gold - cost;
        sentAt = now;
        Status = $"Покупаю {catalog.Data.Items[item].Name}…";
    }

    private void Stop(string message)
    {
        finished = true;
        Status = message;
    }
}
