using System.IO;
using System.Text.Json;

namespace DotaCoach;

static class ReviewTests
{
    public static void Run(Catalog catalog)
    {
        var directory = Directory.CreateTempSubdirectory("coach-review-").FullName;
        try
        {
            var hero = catalog.Search("Shadow Fiend")!;
            var enemy = catalog.Search("Sniper")!;
            var since = DateTime.UtcNow.AddMinutes(-60);
            var active = Path.Combine(directory, "active.jsonl");
            var one = Path.Combine(directory, "one.jsonl");
            var two = Path.Combine(directory, "two.jsonl");
            ReplayFrame Frame(int clock, int hits, int hp, bool alive, string[] items, string action, int level, int gold) =>
                new(since.AddSeconds(clock), SettingsWindow.DemoState(hero) with { Seconds = clock, LastHits = hits, Health = hp,
                    Level = level, Gold = gold, Alive = alive, Side = "radiant", Turbo = null, Items = items,
                    InventoryKnown = true, SeenEnemies = clock >= 180 ? [enemy.Key] : [] },
                    Position.Mid, Threat.Auto, action, MatchId: "12345");
            void Write(string path, params ReplayFrame[] frames) =>
                File.WriteAllLines(path, frames.Select(frame => JsonSerializer.Serialize(frame)));
            var first = Frame(120, 10, 95, true, ["boots"], "Фарм", 2, 300);
            var middle = Frame(170, 20, 85, true, ["boots"], "Фарм", 3, 250);
            var hit = Frame(180, 32, 35, true, ["boots", "phase_boots"], "Уходи", 4, 2510);
            var death = Frame(190, 33, 0, false, ["phase_boots"], "=unsafe", 4, 2500);
            var later = Frame(300, 55, 100, true, ["phase_boots"], "Фарм", 7, 300);
            Write(one, first, middle, hit);
            Write(two, hit, death, later);
            Write(active, later with { MatchId = "456" });
            File.AppendAllText(two, "{ broken");
            MatchResults.SaveVerified(directory, "12345", "radiant", true, 23);
            var store = new MatchReview(directory);
            var loaded = store.Load(catalog, active, CancellationToken.None);
            var game = loaded.Games.Single();
            Check(game.Paths.Length == 2 && game.Frames.Length == 5 && loaded.Skipped == 1 && game.Result?.Won == true &&
                game.Turbo == true && game.Role == Position.Mid, "Group fragments, deduplicate frames, read outcome, skip malformed and active");
            Check(game.AtOrBefore(185) == game.Frames[2] && game.AtOrBefore(119) is null && MatchReview.FarmRate(game, 180) == 22,
                "Never read future frames; farm rate uses observed interval");
            var events = MatchReview.Events(game, catalog).ToArray();
            Check(Enum.GetValues<ReviewEvent>().All(kind => events.Any(item => item.Kind == kind)) &&
                events.Count(item => item.Kind == ReviewEvent.Death) == 1, "Timeline covers all event types");
            Check(MatchReview.Csv(game).Contains("\"'=unsafe\"") && MatchReview.Csv(game).Contains("180,35,"), "CSV escaping");
            store.SaveNotes(new() { [game.Key] = new("Разобрать мид", true, 180) });
            Check(store.ReadNotes()[game.Key] == new ReviewNote("Разобрать мид", true, 180), "Persist notes, favorites and bookmarks");
        }
        finally { Directory.Delete(directory, true); }
    }

    private static void Check(bool result, string title)
    {
        if (!result) throw new InvalidOperationException(title);
    }
}
