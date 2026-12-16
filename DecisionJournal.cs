using System.IO;
using System.Text.Json;

namespace DotaCoach;

record DecisionEntry(Guid Id, DateTime At, string Match, int? Clock, string Hero, string Action, string Why,
    string Purchase, string Cost, string Evidence, int? End = null, string? Rating = null, string? Outcome = null,
    string? PurchaseReason = null, string? FollowUp = null, string? SaveCheck = null)
{
    public override string ToString() => $"{At.ToLocalTime():dd.MM HH:mm}  ·  {Clock / 60:00}:{Math.Abs(Clock.GetValueOrDefault() % 60):00}  ·  {Action}";
}

sealed class DecisionJournal
{
    private readonly string file;
    private DecisionEntry? active;
    private string? signature, suggestedItem;
    private Status? lastState;
    private int? lastClock;

    public DecisionJournal(string? path = null) => file = path ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DotaCoach", "decisions.jsonl");

    private void Write(DecisionEntry e)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.AppendAllText(file, JsonSerializer.Serialize(e) + Environment.NewLine);
    }

    public void Observe(string match, Status s, Advice a, Position role, Threat threat)
    {
        if (active is not null && active.Match == match && active.Outcome is null && lastState is { } before &&
            before.Hero == s.Hero && s.Seconds - lastClock is >= 0 and <= 3)
        {
            string? outcome = null;
            if (suggestedItem is string item && s.Alive == true && before.ItemLocations?.GetValueOrDefault(item) == "inventory"
                && s.ItemLocations?.GetValueOrDefault(item) == "inventory" &&
                ((before.Cooldowns?.GetValueOrDefault(item) == 0 && s.Cooldowns?.GetValueOrDefault(item) > 0) ||
                 (item is "magic_wand" or "magic_stick" && before.WandCharges > 0 && s.WandCharges < before.WandCharges)))
                outcome = Loc.T("Item used after hint", "Предмет застосовано після підказки");
            else if ((active.Action.StartsWith("Gank:", StringComparison.Ordinal) || active.Action.StartsWith("Ганг:", StringComparison.Ordinal))
                && a.Action == Loc.T("Re-evaluate gank", "Перевір ганг"))
                outcome = Loc.T("Visibility or target count changed", "Видимість або кількість цілей змінилися");
            else if (suggestedItem is not null && before.Alive == true && s.Alive == false)
                outcome = s.Seconds - active.Clock <= 1
                    ? Loc.T("Died within a second after hint", "Смерть протягом секунди після підказки")
                    : Loc.T("Hero died; item use not confirmed", "Герой загинув; застосування не підтверджено");
            if (outcome is not null) { active = active with { Outcome = outcome }; Write(active); }
        }
        lastState = s;
        string action = a.Action.StartsWith("Respawn in", StringComparison.Ordinal) || a.Action.StartsWith("Відродження через", StringComparison.Ordinal)
            ? Loc.T("Respawn", "Відродження") : a.Action;
        string key = string.Join("|", match, s.Hero, action, a.Buy.Title, a.Buy.FollowUp?.Name, a.ActionItem, a.OffersGank ? a.Why : "");
        if (signature == key) { lastClock = s.Seconds; return; }
        End();
        int allies = TeamMap.Allies(s).Length;
        string evidence = Loc.T(
            $"Role {role}, threat {threat}, health {s.Health}%, mana {s.Mana}%, gold {s.Gold}. " +
            $"Pressure: {(s.UnderPressure ? "yes" : "no")}, control: {s.RecentControls}, allies on map: {allies}. " +
            $"Ready items: {string.Join(", ", s.ReadyItems ?? [])}.",
            $"Роль {role}, загроза {threat}, здоров'я {s.Health}%, мана {s.Mana}%, золото {s.Gold}. " +
            $"Тиск: {(s.UnderPressure ? "так" : "ні")}, контроль: {s.RecentControls}, союзників на карті: {allies}. " +
            $"Готові предмети: {string.Join(", ", s.ReadyItems ?? [])}.");
        var entry = new DecisionEntry(Guid.NewGuid(), DateTime.UtcNow, match, s.Seconds, s.Hero, a.Action,
            a.Why, a.Buy.Title, a.Buy.Detail, evidence, PurchaseReason: a.Buy.Why,
            FollowUp: a.Buy.FollowUp?.Describe(), SaveCheck: a.Buy.SaveCheck);
        Write(entry);
        signature = key; active = entry; suggestedItem = a.ActionItem; lastState = s; lastClock = s.Seconds;
    }

    public void End()
    {
        if (active is not null) Write(active with { End = lastClock });
        active = null; signature = null; suggestedItem = null; lastState = null;
    }

    public static IEnumerable<DecisionEntry> Highlights(List<DecisionEntry> rows)
    {
        if (rows.Count == 0) return [];
        return rows.Where(r => r.Match == rows[0].Match)
            .OrderByDescending(r => r.Outcome != null).DistinctBy(r => r.Outcome ?? r.Action).Take(3);
    }

    public List<DecisionEntry> Read() => ReadEntries().Take(250).ToList();

    private static bool IsTimely(string? r) => r is "Timely" or "Вчасно" or "Вовремя";
    private static bool IsLate(string? r) => r is "Late" or "Запізно" or "Поздно";
    private static bool IsCostly(string? r) => r is "Costly" or "Дорого";
    private static bool IsHelped(string? r) => r is "Helped" or "Допомогло" or "Помогло";

    public CoachingStyle ReadStyle()
    {
        var rated = ReadEntries().Where(entry => IsTimely(entry.Rating) || IsLate(entry.Rating) || IsCostly(entry.Rating) || IsHelped(entry.Rating))
            .DistinctBy(entry => (entry.Match, entry.Purchase)).Take(24).ToArray();
        int late = rated.Count(entry => IsLate(entry.Rating));
        int timely = rated.Count(entry => IsTimely(entry.Rating));
        int costly = rated.Count(entry => IsCostly(entry.Rating));
        int helped = rated.Count(entry => IsHelped(entry.Rating));
        return new(late >= 2 && late > timely, costly >= 2 && costly > helped);
    }

    public IReadOnlySet<(string Hero, string Item)> ReadOverpricedPurchases() => ReadEntries()
        .Where(entry => IsCostly(entry.Rating) || IsHelped(entry.Rating))
        .DistinctBy(entry => (entry.Match, entry.Hero, entry.Purchase))
        .Take(60).GroupBy(entry => (entry.Hero, Item: entry.Purchase))
        .Where(group => group.Count(entry => IsCostly(entry.Rating)) >= 2
            && group.Count(entry => IsCostly(entry.Rating)) > group.Count(entry => IsHelped(entry.Rating)))
        .Select(group => group.Key).ToHashSet();

    private IEnumerable<DecisionEntry> ReadEntries()
    {
        var entries = new Dictionary<Guid,DecisionEntry>();
        if (File.Exists(file))
            foreach (var line in File.ReadLines(file))
            {
                try
                {
                    if (JsonSerializer.Deserialize<DecisionEntry>(line) is { } e)
                    {
                        if (entries.TryGetValue(e.Id, out var previous))
                            e = e with { Rating = e.Rating ?? previous.Rating, Outcome = e.Outcome ?? previous.Outcome, End = e.End ?? previous.End };
                        entries[e.Id] = e;
                    }
                }
                catch (JsonException) { }
            }
        return entries.Values.OrderByDescending(e => e.At);
    }

    public void Rate(DecisionEntry entry, string rating)
    {
        Write(entry with { Rating = rating });
        if (active?.Id == entry.Id) active = active with { Rating = rating };
    }
}
