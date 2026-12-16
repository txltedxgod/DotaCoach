using System.Text;

namespace DotaCoach;

record ToolLine(string Label, string Value, bool Attention = false);
record Objective(string Name, int First, int Interval, int Last = int.MaxValue)
{
    public int? Next(int clock)
    {
        if (clock < First) return First;
        int next = Interval == 0 ? First : First + (clock - First + Interval - 1) / Interval * Interval;
        return next >= clock && next <= Last ? next : null;
    }
}

sealed class MatchTools(Catalog catalog)
{
    internal static Objective[] Objectives =>
    [
        new(Loc.T("Water Runes", "Водяні руни"), 120, 120, 240),
        new(Loc.T("Power Rune", "Руна сили"), 360, 120),
        new(Loc.T("Bounty Runes", "Руни багатства"), 0, 240),
        new(Loc.T("Lotuses", "Лотоси"), 180, 180),
        new(Loc.T("Shrine of Wisdom", "Святилище мудрості"), 420, 420),
        new(Loc.T("Siege Wave", "Осадна хвиля"), 300, 300),
        new(Loc.T("First Tormentor", "Перший Tormentor"), 900, 0)
    ];
    private readonly Queue<(int Clock, int Gold, int? Hits)> economy = new();
    private readonly List<(int Clock, string[] Nearby)> deaths = [];
    private readonly List<(int Clock, string Item)> acquisitions = [];
    private Status? previous;
    private int? buybackCost;
    private long session;
    public bool HasReport => previous is not null;

    public void Observe(long id, Status state)
    {
        if (state.Seconds is not (>= -300 and <= 21600) || state.Paused) return;
        int clock = state.Seconds.Value;
        if (previous is { } prior && (id != session || state.Hero != prior.Hero || clock < prior.Seconds - 3))
        {
            economy.Clear();
            deaths.Clear();
            acquisitions.Clear();
            buybackCost = null;
            previous = null;
        }
        session = id;
        if (state.BuybackCost > 0) buybackCost = state.BuybackCost;
        if (previous is { } before)
        {
            if (before.Alive == true && state.Alive == false && clock - before.Seconds is >= 0 and <= 3)
            {
                var nearby = Nearby(before, 900).Where(u => u.Team != Team(before))
                    .OrderBy(u => u.Range(before.X!.Value, before.Y!.Value)).Select(u => Name(u.Key)).Distinct().Take(3);
                if (deaths.Count == 100) deaths.RemoveAt(0);
                deaths.Add((clock, nearby.ToArray()));
                economy.Clear();
            }
            if (before.InventoryKnown && state.InventoryKnown && clock - before.Seconds is >= 0 and <= 10)
            {
                var old = before.Items.ToHashSet();
                var newGear = state.Items.Distinct().Where(k => !old.Contains(k) &&
                    catalog.Data.Items.GetValueOrDefault(k) is { Cost: >= 1100 } && k is not "rapier" and not "gem");
                foreach (string key in newGear)
                {
                    string item = ItemName(key);
                    if (acquisitions.Any(x => x.Item == item && clock - x.Clock <= 15)) continue;
                    if (acquisitions.Count == 100) acquisitions.RemoveAt(0);
                    acquisitions.Add((clock, item));
                }
            }
        }
        if (state.Alive == true && state.Gold is >= 0 and int gold && (economy.Count == 0 || clock > economy.Last().Clock))
        {
            economy.Enqueue((clock, gold, state.LastHits));
            while (economy.TryPeek(out var first) && clock - first.Clock > 60) economy.Dequeue();
        }
        previous = state;
    }

    public ToolLine[] Timers(int clock, bool turbo = false) => Objectives.Select(baseObjective =>
    {
        var objective = ForMode(baseObjective, turbo);
        if (Next(objective, clock) is not int next)
            return new ToolLine(objective.Name, objective.Interval == 0 ? Loc.T("First timing passed", "Перший таймінг минув") : Loc.T("First two timings passed", "Перші два таймінги минули"));
        int wait = next - clock;
        return new ToolLine(objective.Name, wait == 0 ? Loc.T($"Now · {Clock(next)}", $"Зараз · {Clock(next)}") : Loc.T($"{Clock(next)} · in {Clock(wait)}", $"{Clock(next)} · через {Clock(wait)}"), wait <= 20);
    }).ToArray();

    public string Upcoming(int clock, bool turbo)
    {
        var next = Objectives.Select(baseObjective => ForMode(baseObjective, turbo))
            .Select(o => (o.Name, At: Next(o, clock))).Where(o => o.At - clock is >= 0 and <= 18)
            .OrderBy(o => o.At).FirstOrDefault();
        return next.At is int at ? at == clock ? Loc.T($"{next.Name} · now", $"{next.Name} · зараз") : Loc.T($"{next.Name} · in {at - clock}s", $"{next.Name} · через {at - clock} с") : "";
    }

    private static Objective ForMode(Objective objective, bool turbo)
    {
        if (!turbo) return objective;
        return (objective.First, objective.Interval) switch
        {
            (180, 180) or (420, 420) => objective with { First = objective.First / 2, Interval = objective.Interval / 2 },
            (900, 0) => objective with { First = 450 },
            _ => objective
        };
    }

    private static int? Next(Objective objective, int clock) =>
        objective.First == 300 && objective.Interval == 300 && clock >= 1800
            ? (objective with { First = 1800, Interval = 150 }).Next(clock)
            : objective.Next(clock);

    public ToolLine[] Live(Status state, Advice? advice)
    {
        int clock = state.Seconds ?? 0;
        int? goldRate = null, lastHits = null;
        if (economy.TryPeek(out var first) && state.Seconds is int now && now - first.Clock >= 25)
        {
            if (state.Gold.HasValue) goldRate = (int)((state.Gold.Value - first.Gold) * 60L / (now - first.Clock));
            if (state.LastHits is int hits && first.Hits is int start && hits >= start) lastHits = hits - start;
        }
        string timing = advice?.Buy.Shortfall is > 0 and int missing && goldRate is > 0 and int perMinute
            ? $"{advice.Buy.Title} · ≈ {Clock((int)Math.Min(35999, Math.Ceiling(missing * 60.0 / perMinute)))}"
            : advice is null ? Loc.T("Waiting for buy advice", "Очікую на пораду щодо купівлі")
            : advice.Buy.Detail.StartsWith("Хватает") || advice.Buy.Detail.StartsWith("Enough gold") || advice.Buy.Detail.StartsWith("Вистачає")
                ? Loc.T($"{advice.Buy.Title} · enough gold", $"{advice.Buy.Title} · золота вистачає")
            : advice.Buy.Shortfall is not > 0 ? advice.Buy.Detail
            : Loc.T($"Need {advice.Buy.Shortfall:N0} more gold for {advice.Buy.Title}", $"До {advice.Buy.Title} бракує {advice.Buy.Shortfall:N0} зол.");
        int? cost = state.BuybackCost > 0 ? state.BuybackCost : buybackCost;
        int? spendable = cost is int price && state.Gold is int gold ? Math.Max(0, gold - price) : null;
        var nearby = Nearby(state, 1450).ToArray();
        int own = nearby.Count(u => u.Team == Team(state)) + 1;
        int enemy = nearby.Count(u => u.Team != Team(state));
        int? activeSlots = state.OccupiedSlots;
        string[] saves = ["black_king_bar", "ghost", "force_staff", "hurricane_pike", "manta", "cyclone", "wind_waker", "glimmer_cape", "lotus_orb", "guardian_greaves", "pavise", "solar_crest"];
        string ready = string.Join(", ", saves.Where(k => state.ReadyItems?.Contains(k) == true).Select(ItemName));
        string recharge = string.Join(", ", saves.Where(k => state.Cooldowns?.GetValueOrDefault(k) > 0)
            .Select(k => Loc.T($"{ItemName(k)} {state.Cooldowns![k]}s", $"{ItemName(k)} {state.Cooldowns![k]}с")));
        string hitsDelta = lastHits is int delta
            ? Loc.T($" · +{delta} in {clock - first.Clock}s", $" · +{delta} за {clock - first.Clock} с")
            : "";
        return
        [
            new(Loc.T("Last hits", "Добивання"), state.LastHits is int total && clock > 0
                ? $"{total} · {total * 60.0 / clock:0.0}/{Loc.T("min", "хв")}{hitsDelta}"
                : Loc.T("Waiting for data", "Очікую дані")),
            new(Loc.T("Gold pace", "Темп накопичення"), goldRate is int rate
                ? Loc.T($"{rate:+#;-#;0} gold/min incl. spending", $"{rate:+#;-#;0} зол./хв з урахуванням витрат")
                : Loc.T("Need 25s of data", "Потрібно 25 с даних")),
            new(Loc.T("Until purchase", "До покупки"), timing),
            new(Loc.T("Buyback", "Викуп"), state.BuybackCooldown > 0 ? Loc.T($"Ready in {Clock(state.BuybackCooldown.Value)}", $"Готовий через {Clock(state.BuybackCooldown.Value)}")
                : state.BuybackCooldown != 0 || spendable is null ? Loc.T("Waiting for cost and cooldown", "Очікую ціну й перезарядку")
                : state.Gold < cost ? Loc.T($"Need {cost - state.Gold:N0} more gold", $"Бракує {cost - state.Gold:N0} зол.")
                : Loc.T($"{cost:N0} gold · {spendable:N0} spare after reserve", $"{cost:N0} зол. · після резерву {spendable:N0}")),
            new(Loc.T("Inventory slots", "Місце в інвентарі"), activeSlots.HasValue ? Loc.T($"{activeSlots}/6 used", $"{activeSlots}/6 зайнято") : Loc.T("Waiting for slots", "Очікую слоти"), activeSlots == 6),
            new(Loc.T("Nearby heroes", "Герої поруч"), state.Alive == true && Team(state) > 0 && state.X.HasValue && state.Y.HasValue && state.Units is not null
                ? Loc.T($"{own} allies · {enemy} visible enemies", $"{own} своїх · {enemy} видимих ворогів") : Loc.T("Waiting for map data", "Очікую дані карти"), state.Alive == true && enemy > own),
            new(Loc.T("Saves", "Сейви"), ready.Length > 0 ? Loc.T($"Ready: {ready}", $"Готові: {ready}") : recharge.Length > 0 ? recharge : Loc.T("No ready saves in data", "Готових сейвів у даних немає")),
            new(Loc.T("Teleport", "Телепорт"), state.TeleportCharges is int charges ? Loc.T($"{charges} · {(state.TeleportReady ? "ready" : "unavailable now")}", $"{charges} шт. · {(state.TeleportReady ? "готовий" : "зараз недоступний")}") : Loc.T("Waiting for data", "Очікую дані"), state.TeleportCharges == 0),
            new(Loc.T("Vision & detection", "Огляд і детект"), state.Vision is { } vision
                ? $"{vision.Observers} Observer · {vision.Sentries} Sentry · {vision.Dust} Dust{(vision.Gem ? " · Gem" : "")}" : Loc.T("Waiting for active slots", "Очікую активні слоти"))
        ];
    }

    public ToolLine[] Recap()
    {
        var recent = deaths.TakeLast(5).Select(e => $"{Clock(e.Clock)} · {(e.Nearby.Length > 0 ? string.Join(", ", e.Nearby) : Loc.T("no enemies visible nearby", "поруч нікого не було видно"))}");
        var repeated = deaths.SelectMany(e => e.Nearby).GroupBy(x => x).Where(g => g.Count() > 1)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Take(4).Select(g => $"{g.Key} ×{g.Count()}");
        var items = acquisitions.TakeLast(6).Select(e => $"{Clock(e.Clock)} · {e.Item}");
        return
        [
            new(Loc.T("Recorded deaths", "Смерті в записі"), deaths.Count == 0 ? Loc.T("None yet", "Поки немає") : Loc.T($"{deaths.Count} observed\n{string.Join("\n", recent)}", $"{deaths.Count} зафіксовано\n{string.Join("\n", recent)}")),
            new(Loc.T("Frequently nearby", "Часто були поруч"), TextOr(repeated, Loc.T("No repeats yet", "Поки немає повторів"))),
            new(Loc.T("Major items acquired", "Поява великих предметів"), TextOr(items, Loc.T("No purchase changes yet", "Поки немає змін у закупі")))
        ];
    }

    public string Report() => previous is null ? Loc.T("No match data yet.", "Поки немає даних матчу.") : new StringBuilder("Dota Coach · ")
        .AppendLine(Name(previous.Hero)).AppendLine(Clock(previous.Seconds ?? 0))
        .AppendJoin(Environment.NewLine + Environment.NewLine, Recap().Select(row => $"{row.Label}\n{row.Value}")).ToString();

    private static string TextOr(IEnumerable<string> values, string fallback) =>
        string.Join("\n", values) is { Length: > 0 } result ? result : fallback;
    private string Name(string key) => catalog.Find(key)?.Name ?? key;
    private string ItemName(string key) => catalog.Data.Items.GetValueOrDefault(key)?.Name ?? key;
    private static int Team(Status state) => state.Side switch { "radiant" => 2, "dire" => 3, _ => 0 };
    private static IEnumerable<MapUnit> Nearby(Status state, int range) =>
        state.X is int x && state.Y is int y && Team(state) > 0
            ? (state.Units ?? []).Where(u => !u.Tower && u.Key != state.Hero && u.Range(x, y) <= range) : [];
    internal static string Clock(int seconds) => $"{(seconds < 0 ? "−" : "")}{Math.Abs((long)seconds) / 60}:{Math.Abs((long)seconds) % 60:00}";
}

record VisionStock(int Observers, int Sentries, int Dust, bool Gem);
