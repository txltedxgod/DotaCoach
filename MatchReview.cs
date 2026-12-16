using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace DotaCoach;

enum ReviewEvent { Death, Health, Level, Items, Advice, Enemy, Farm, Gold }

record ReviewMoment(int Clock, ReviewEvent Kind, string Detail)
{
    public override string ToString() => $"{MatchReview.Time(Clock)}   {Detail}";
}

record ReviewGame(string Key, string? Id, string Hero, string HeroName, string? Side, Position Role,
    bool? Turbo, MatchResult? Result, string[] Paths, ReplayFrame[] Frames)
{
    public DateTime At => Frames[0].At;
    public int Start => Frames[0].State.Seconds!.Value;
    public int End => Frames[^1].State.Seconds!.Value;
    public override string ToString() =>
        $"{HeroName}  ·  {At.ToLocalTime():dd.MM HH:mm}  ·  {MatchReview.Time(End)}  ·  {ResultLabel}";
    public string ResultLabel => Result is null ? Loc.T("Unknown outcome", "Результат невідомий") : Result.Won ? Loc.T("Victory", "Перемога") : Loc.T("Defeat", "Поразка");
    public ReplayFrame? AtOrBefore(int clock) => Frames.LastOrDefault(frame => frame.State.Seconds <= clock);
}

record ReviewNote(string Text = "", bool Favorite = false, int? Bookmark = null);

sealed class MatchReview(string folder)
{
    private readonly string notePath = Path.Combine(folder, "review-notes.json");

    public (ReviewGame[] Games, int Skipped) Load(Catalog catalog, string? activePath, CancellationToken token)
    {
        if (!Directory.Exists(folder)) return ([], 0);
        var results = MatchResults.Load(folder);
        var fragments = new List<(string Key, string? Id, string Path, ReplayFrame[] Frames)>();
        int skipped = 0;
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*.jsonl")
                     .OrderByDescending(file => file.LastWriteTimeUtc).Take(256))
        {
            token.ThrowIfCancellationRequested();
            if (string.Equals(file.FullName, activePath, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                var frames = new List<ReplayFrame>();
                using var input = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(input);
                while (reader.ReadLine() is { } line)
                {
                    token.ThrowIfCancellationRequested();
                    if (line.Length == 0) continue;
                    try
                    {
                        if (JsonSerializer.Deserialize<ReplayFrame>(line) is { State.Seconds: >= 0 and <= 43200 } frame &&
                            catalog.Find(frame.State.Hero) is not null)
                            frames.Add(frame);
                    }
                    catch (JsonException) { skipped++; }
                }
                if (frames.Count == 0) continue;
                var first = frames[0];
                var supplied = frames.Select(frame => frame.MatchId).FirstOrDefault(MatchResults.ValidId);
                var identity = supplied is null ? PlayHistory.Identify(file.FullName) : null;
                string? id = supplied ?? identity?.MatchId;
                string? side = first.State.Side ?? identity?.Side;
                string key = id is null ? file.Name : $"{id}/{side}/{first.State.Hero}";
                if (side is not null && first.State.Side is null)
                    frames = frames.Select(frame => frame with { State = frame.State with { Side = side } }).ToList();
                fragments.Add((key, id, file.FullName, frames.Where(frame => frame.State.Hero == first.State.Hero).ToArray()));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { skipped++; }
        }
        var games = fragments.GroupBy(fragment => fragment.Key, StringComparer.Ordinal).Select(group =>
        {
            var frames = group.SelectMany(fragment => fragment.Frames).OrderBy(frame => frame.At)
                .GroupBy(frame => frame.State.Seconds).Select(second => second.Last())
                .OrderBy(frame => frame.State.Seconds).ToArray();
            var first = frames[0];
            var result = results.ResultFor(group.First().Id, first.State.Side);
            var turbo = result?.GameMode is int mode ? mode == 23
                : frames.Select(frame => frame.State.Turbo).FirstOrDefault(value => value.HasValue);
            return new ReviewGame(group.Key, group.First().Id, first.State.Hero, catalog.Find(first.State.Hero)!.Name,
                first.State.Side, frames.GroupBy(frame => frame.Role).MaxBy(role => role.Count())!.Key,
                turbo, result, group.Select(fragment => fragment.Path).ToArray(), frames);
        }).OrderByDescending(game => game.At).ToArray();
        return (games, skipped);
    }

    public Dictionary<string, ReviewNote> ReadNotes()
    {
        if (!File.Exists(notePath)) return new(StringComparer.Ordinal);
        return JsonSerializer.Deserialize<Dictionary<string, ReviewNote>>(File.ReadAllText(notePath)) ?? new(StringComparer.Ordinal);
    }

    public void SaveNotes(Dictionary<string, ReviewNote> notes)
    {
        Directory.CreateDirectory(folder);
        string temporary = notePath + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(notes));
            File.Move(temporary, notePath, true);
        }
        finally { File.Delete(temporary); }
    }

    public static IEnumerable<ReviewMoment> Events(ReviewGame game, Catalog catalog)
    {
        ReplayFrame? previous = null;
        Status? inventory = null;
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (var frame in game.Frames)
        {
            var state = frame.State;
            int clock = state.Seconds!.Value;
            if (previous is { State: var before })
            {
                // Mortality and damage transitions require nearby samples.
                int gap = clock - before.Seconds!.Value;
                if (gap <= 20 && before.Alive == true && state.Alive == false)
                    yield return new(clock, ReviewEvent.Death, Loc.T("Death", "Смерть"));
                if (gap <= 20 && before.Alive == true && state.Alive == true &&
                    before.Health - state.Health is int loss && loss >= 35)
                    yield return new(clock, ReviewEvent.Health, Loc.T($"HP {before.Health}% → {state.Health}% in {gap}s", $"HP {before.Health}% → {state.Health}% за {gap} с"));
                if (state.Level > before.Level)
                    yield return new(clock, ReviewEvent.Level, Loc.T($"Level {state.Level}", $"Рівень {state.Level}"));
                if (!string.IsNullOrWhiteSpace(frame.Action) && frame.Action != previous.Action)
                    yield return new(clock, ReviewEvent.Advice, frame.Action);
                if (gap <= 45 && state.LastHits - before.LastHits is int hits && hits >= 8)
                    yield return new(clock, ReviewEvent.Farm, Loc.T($"+{hits} last hits in {gap}s", $"+{hits} добивань за {gap} с"));
                if (state.Gold is >= 2500 && before.Gold is < 2500)
                    yield return new(clock, ReviewEvent.Gold, Loc.T($"Gold ≥ 2500 for the first time in interval · {state.Gold}", $"Золото вперше за інтервал ≥ 2500 · {state.Gold}"));
            }
            if (state.InventoryKnown && state.Items is { } items)
            {
                if (inventory?.Items is { } oldItems)
                    foreach (var item in items.GroupBy(item => item, StringComparer.Ordinal))
                    {
                        int added = item.Count() - oldItems.Count(old => old == item.Key);
                        if (added > 0) yield return new(clock, ReviewEvent.Items,
                            Loc.T($"In inventory +{added} {ItemName(catalog, item.Key)}", $"В інвентарі +{added} {ItemName(catalog, item.Key)}"));
                    }
                inventory = state;
            }
            foreach (string enemy in state.SeenEnemies ?? [])
                if (catalog.Find(enemy) is { } hero && seen.Add(enemy))
                    yield return new(clock, ReviewEvent.Enemy, Loc.T($"First spotted · {hero.Name}", $"Перше спостереження · {hero.Name}"));
            previous = frame;
        }
    }

    public static string ItemName(Catalog catalog, string key) => catalog.Data.Items.GetValueOrDefault(key)?.Name ?? key;

    public static string Time(int clock) => $"{clock / 60}:{clock % 60:00}";

    public static double? FarmRate(ReviewGame game, int clock, int window = 300)
    {
        var end = game.AtOrBefore(clock)?.State;
        if (end?.LastHits is not int last || end.Seconds is not int endTime) return null;
        var start = game.Frames.FirstOrDefault(frame => frame.State.Seconds >= clock - window &&
            frame.State.LastHits.HasValue)?.State;
        if (start?.Seconds is not int startTime || start.LastHits > last || endTime - startTime < 60) return null;
        return (last - start.LastHits!.Value) * 60d / (endTime - startTime);
    }

    public static string Csv(ReviewGame game)
    {
        static string Number(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "";
        static string Text(string? value)
        {
            value ??= "";
            if (value.TrimStart().FirstOrDefault() is '=' or '+' or '-' or '@') value = "'" + value;
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }
        var csv = new StringBuilder("seconds,hp_percent,mana_percent,gold,last_hits,level,inventory,advice").AppendLine();
        foreach (var frame in game.Frames)
        {
            var s = frame.State;
            csv.AppendLine(string.Join(',', Number(s.Seconds), Number(s.Health), Number(s.Mana), Number(s.Gold),
                Number(s.LastHits), Number(s.Level), Text(s.InventoryKnown ? string.Join("|", s.Items ?? []) : null), Text(frame.Action)));
        }
        return csv.ToString();
    }
}
