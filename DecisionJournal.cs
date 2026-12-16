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
            if (suggestedItem is string item && s.Alive == true && before.ItemLocations?.GetValueOrDefault(item) == "инвентарь"
                && s.ItemLocations?.GetValueOrDefault(item) == "инвентарь" &&
                ((before.Cooldowns?.GetValueOrDefault(item) == 0 && s.Cooldowns?.GetValueOrDefault(item) > 0) ||
                 (item is "magic_wand" or "magic_stick" && before.WandCharges > 0 && s.WandCharges < before.WandCharges)))
                outcome = "Предмет применён после подсказки";
            else if (active.Action.StartsWith("Ганг:") && a.Action == "Перепроверь ганг") outcome = "Видимость или число целей изменились";
            else if (suggestedItem is not null && before.Alive == true && s.Alive == false)
                outcome = s.Seconds - active.Clock <= 1 ? "Смерть в течение секунды после подсказки" : "Герой погиб; применение не подтверждено";
            if (outcome is not null) { active = active with { Outcome = outcome }; Write(active); }
        }
        lastState = s;
        string action = a.Action.StartsWith("Возрождение через") ? "Возрождение" : a.Action;
        string key = string.Join("|", match, s.Hero, action, a.Buy.Title, a.Buy.FollowUp?.Name, a.ActionItem, a.OffersGank ? a.Why : "");
        if (signature == key) { lastClock = s.Seconds; return; }
        End();
        int allies = TeamMap.Allies(s).Length;
        string evidence = $"Роль {role}, угроза {threat}, здоровье {s.Health}%, мана {s.Mana}%, золото {s.Gold}. " +
            $"Давление: {(s.UnderPressure ? "да" : "нет")}, контроль: {s.RecentControls}, союзников на карте: {allies}. " +
            $"Готовые предметы: {string.Join(", ", s.ReadyItems ?? [])}.";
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

    public CoachingStyle ReadStyle()
    {
        var rated = ReadEntries().Where(entry => entry.Rating is "Вовремя" or "Поздно" or "Дорого" or "Помогло")
            .DistinctBy(entry => (entry.Match, entry.Purchase)).Take(24).ToArray();
        int late = rated.Count(entry => entry.Rating == "Поздно");
        int timely = rated.Count(entry => entry.Rating == "Вовремя");
        int costly = rated.Count(entry => entry.Rating == "Дорого");
        int helped = rated.Count(entry => entry.Rating == "Помогло");
        return new(late >= 2 && late > timely, costly >= 2 && costly > helped);
    }

    public IReadOnlySet<(string Hero, string Item)> ReadOverpricedPurchases() => ReadEntries()
        .Where(entry => entry.Rating is "Дорого" or "Помогло")
        .DistinctBy(entry => (entry.Match, entry.Hero, entry.Purchase))
        .Take(60).GroupBy(entry => (entry.Hero, Item: entry.Purchase))
        .Where(group => group.Count(entry => entry.Rating == "Дорого") >= 2
            && group.Count(entry => entry.Rating == "Дорого") > group.Count(entry => entry.Rating == "Помогло"))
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
