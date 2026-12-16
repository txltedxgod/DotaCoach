using System.IO;
using System.Text.Json;
using System.Security.Cryptography;

namespace DotaCoach;

record HabitItem(string Key, int Matches, double SeenAt, int Wins = 0, int Losses = 0, int TimingMatches = 0);
record FarmBaseline(double PerMinute, int Matches);
record PlayProfile(string Hero, Position Role, bool? Turbo, int Matches, HabitItem[] Items,
    FarmBaseline? EarlyFarm, FarmBaseline? MidFarm, int Wins = 0, int Losses = 0)
{
    public int Unknown => Matches - Wins - Losses;
    public FarmBaseline? FarmAt(int clock) => clock is >= 360 and < 720 ? EarlyFarm : clock is >= 720 and <= 1380 ? MidFarm : null;
}
record RecordedGame(string? MatchId, string Hero, string? Side, DateTime At, bool? Won, bool? Turbo);
record ReplayIdentity(string FileName, string Sha256, string MatchId, string Hero, string Side, int[]? Enemies = null);
record ItemEvidence(int Wins, int Losses, int WithoutWins, int WithoutLosses, bool OpponentMatched)
{
    public int WithCount => Wins + Losses;
    public int WithoutCount => WithoutWins + WithoutLosses;
    public bool Comparable => WithCount >= 2 && WithoutCount >= 2
        && Wins + WithoutWins > 0 && Losses + WithoutLosses > 0;
    public int Score => !Comparable ? 0 : (int)Math.Clamp(Math.Round(12 *
        ((double)Wins / WithCount - (double)WithoutWins / WithoutCount)
        * Math.Min(WithCount, WithoutCount) / (Math.Min(WithCount, WithoutCount) + 2)), -4, 4);
    public string Describe() => Loc.T(
        $"By this minute: with item {Wins}W / {Losses}L, without it {WithoutWins}W / {WithoutLosses}L. " +
        (OpponentMatched ? "Common opponent matched. " : "") +
        (!Comparable ? "Not enough data to compare." : ""),
        $"На цю хвилину: з предметом {Wins} пер. / {Losses} пор., без нього {WithoutWins} пер. / {WithoutLosses} пор. " +
        (OpponentMatched ? "Є спільний суперник. " : "") +
        (!Comparable ? "Замало даних для порівняння." : ""));
}

sealed class PlayHistory
{
    private sealed record Sample(string Hero, Position Role, bool? Turbo, string? Side, string? MatchId,
        DateTime At, int Clock, int? Hits, string[] Items, bool InventoryKnown, string[] Enemies);
    private sealed record Game(string Hero, Position Role, bool? Turbo, Sample[] Frames, bool? Won);
    private readonly Dictionary<(string, Position, bool?), PlayProfile> profiles;
    private readonly Game[] games;
    private readonly Catalog? catalog;

    private PlayHistory(IEnumerable<PlayProfile> profiles, PlayProfile? latest, int matches, Game[]? games = null, Catalog? catalog = null)
    {
        this.games = games ?? [];
        this.catalog = catalog;
        this.profiles = profiles.ToDictionary(x => (x.Hero, x.Role, x.Turbo));
        Latest = latest;
        Matches = matches;
    }

    public static PlayHistory Empty { get; } = new([], null, 0);
    public PlayProfile? Latest { get; }
    public int Matches { get; }
    public int Wins => games.Count(game => game.Won == true);
    public int Losses => games.Count(game => game.Won == false);
    public RecordedGame[] RecentGames => games.Select(game => new RecordedGame(game.Frames[0].MatchId,
        game.Hero, game.Frames[0].Side, game.Frames[0].At, game.Won, game.Turbo)).ToArray();

    public static ReplayIdentity? Identify(string path)
    {
        string file = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "identities.json");
        if (!File.Exists(file)) return null;
        try
        {
            var identity = (JsonSerializer.Deserialize<ReplayIdentity[]>(File.ReadAllText(file)) ?? [])
                .FirstOrDefault(x => x.FileName == Path.GetFileName(path) && MatchResults.ValidId(x.MatchId));
            if (identity is null) return null;
            using var stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream)).Equals(identity.Sha256, StringComparison.OrdinalIgnoreCase) ? identity : null;
        }
        catch (JsonException) { return null; }
    }

    public ItemEvidence Evidence(Status state, Position role, string item, IEnumerable<string>? opponents = null)
    {
        if (state.Seconds is not int clock || catalog is null) return new(0, 0, 0, 0, false);
        var profile = For(state.Hero, role, state.Turbo);
        if (profile is null) return new(0, 0, 0, 0, false);
        var enemyKeys = (opponents ?? state.SeenEnemies ?? []).ToHashSet(StringComparer.Ordinal);
        bool Includes(string owned, string target, int depth = 0) => owned == target || depth < 8
            && catalog.Data.Items.TryGetValue(owned, out var data) && data.Components.Any(part => Includes(part, target, depth + 1));
        var candidates = games.Where(game => game.Hero == state.Hero && game.Role == role && game.Won.HasValue
                && (profile.Turbo is null ? game.Turbo != true : game.Turbo == profile.Turbo))
            .Select(game => (Game: game, Frame: game.Frames
                .LastOrDefault(frame => frame.InventoryKnown && frame.Clock >= clock - 30 && frame.Clock <= clock)))
            .Where(x => x.Frame is not null).Select(x => (Won: x.Game.Won == true,
                Has: x.Frame!.Items.Any(owned => Includes(owned, item)),
                Shared: x.Game.Frames.Any(frame => frame.Enemies.Any(enemyKeys.Contains)))).ToArray();
        var shared = candidates.Where(x => x.Shared).ToArray();
        bool matched = shared.Count(x => x.Has) >= 2 && shared.Count(x => !x.Has) >= 2
            && shared.Any(x => x.Won) && shared.Any(x => !x.Won);
        if (matched) candidates = shared;
        return new(candidates.Count(x => x.Has && x.Won), candidates.Count(x => x.Has && !x.Won),
            candidates.Count(x => !x.Has && x.Won), candidates.Count(x => !x.Has && !x.Won), matched);
    }

    public PlayProfile? For(string hero, Position role, bool? turbo)
    {
        if (profiles.TryGetValue((hero, role, turbo), out var exact) && exact.Matches >= 2) return exact;
        // Older recordings often omit mode. Never mix confirmed Turbo samples into normal games.
        return turbo != true && profiles.TryGetValue((hero, role, null), out var normal) ? normal : exact;
    }

    public static PlayHistory Load(string folder, Catalog catalog, string? activePath, DateTime now, string? activeMatchId = null)
    {
        if (!Directory.Exists(folder)) return Empty;
        var results = MatchResults.Load(folder);
        var identitiesFile = Path.Combine(folder, "identities.json");
        ReplayIdentity[] identities = [];
        if (File.Exists(identitiesFile))
        {
            try { identities = JsonSerializer.Deserialize<ReplayIdentity[]>(File.ReadAllText(identitiesFile)) ?? []; }
            catch (JsonException) { }
        }
        var segments = new List<Sample[]>();
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*.jsonl").OrderByDescending(f => f.LastWriteTimeUtc).Take(256))
        {
            if (file.FullName.Equals(activePath, StringComparison.OrdinalIgnoreCase)
                || now - file.LastWriteTimeUtc < TimeSpan.FromSeconds(75) || file.Length is <= 0 or > 32_000_000) continue;
            try
            {
                var identity = identities.FirstOrDefault(x => x.FileName == file.Name && MatchResults.ValidId(x.MatchId));
                if (identity is not null)
                {
                    using var stream = file.OpenRead();
                    if (!Convert.ToHexString(SHA256.HashData(stream)).Equals(identity.Sha256, StringComparison.OrdinalIgnoreCase)) identity = null;
                }
                var samples = Read(file.FullName, catalog, activeMatchId, identity);
                if (samples.Length > 0) segments.Add(samples);
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { }
        }
        var groups = new List<List<Sample>>();
        foreach (var segment in segments.OrderBy(s => s[0].At))
        {
            var first = segment[0];
            var prior = groups.LastOrDefault(group => SameMatch(group, first));
            if (prior is null) groups.Add([.. segment]);
            else prior.AddRange(segment);
        }
        var games = groups.Select(group => group.OrderBy(f => f.Clock).ThenBy(f => f.At).DistinctBy(f => f.Clock).ToArray())
            .Where(frames => frames[^1].Clock >= 360 && frames[^1].Clock - frames[0].Clock >= 180)
            .Select(frames => new Game(frames[0].Hero, frames.GroupBy(f => f.Role).MaxBy(g => g.Count())!.Key,
                results.ResultFor(frames[0].MatchId, frames[0].Side)?.GameMode is int mode ? mode == 23
                    : frames.Select(f => f.Turbo).FirstOrDefault(t => t.HasValue), frames,
                results.TryGet(frames[0].MatchId, frames[0].Side)))
            .OrderByDescending(game => game.Frames.Max(f => f.At)).ToArray();
        if (games.Length == 0) return Empty;

        var result = games.GroupBy(game => (game.Hero, game.Role, game.Turbo))
            .Select(group => Profile(group.Key.Hero, group.Key.Role, group.Key.Turbo, group.ToArray(), catalog)).ToList();
        // An unknown client mode may use the available standard/unspecified sample, but not confirmed Turbo.
        foreach (var group in games.Where(g => g.Turbo != true).GroupBy(g => (g.Hero, g.Role)))
        {
            result.RemoveAll(p => p.Hero == group.Key.Hero && p.Role == group.Key.Role && p.Turbo is null);
            result.Add(Profile(group.Key.Hero, group.Key.Role, null, group.ToArray(), catalog));
        }
        var latest = games[0];
        return new(result, result.FirstOrDefault(x => x.Hero == latest.Hero && x.Role == latest.Role && x.Turbo == latest.Turbo), games.Length, games, catalog);
    }

    private static bool SameMatch(List<Sample> group, Sample sample)
    {
        var previous = group[^1];
        if (previous.Hero != sample.Hero || previous.Side is not null && sample.Side is not null && previous.Side != sample.Side)
            return false;
        if (previous.MatchId is not null && sample.MatchId is not null) return previous.MatchId == sample.MatchId;
        return sample.At >= previous.At && (sample.At - previous.At).TotalSeconds <= 150
            && sample.Clock >= previous.Clock - 12 && sample.Clock - previous.Clock <= 150;
    }

    private static Sample[] Read(string file, Catalog catalog, string? activeMatchId, ReplayIdentity? identity)
    {
        var result = new List<Sample>();
        foreach (string line in File.ReadLines(file))
        {
            if (line.Length > 150_000) continue;
            try
            {
                using var document = JsonDocument.Parse(line);
                var frame = document.RootElement;
                var state = frame.Field("State");
                string? match = frame.Str("MatchId");
                if (match is null && identity is not null && state.Str("Hero") == identity.Hero && state.Str("Side") == identity.Side)
                    match = identity.MatchId;
                if (activeMatchId is not null && match == activeMatchId) return [];
                if (state.Str("Hero") is not string hero || !catalog.Builds.ContainsKey(hero)
                    || state.Num("Seconds") is not (> 0 and <= 12000) || frame.Num("Role") is not (>= 1 and <= 4)
                    || frame.Field("At").ValueKind != JsonValueKind.String || !frame.Field("At").TryGetDateTime(out DateTime at))
                    continue;

                int clock = state.Num("Seconds")!.Value;
                var last = result.LastOrDefault();
                if (last is not null && (last.Hero != hero || clock < last.Clock - 5 || last.MatchId != match)) break;
                if (last?.Clock == clock) continue;
                var slots = state.Field("Items");
                string[] items = state.Bool("InventoryKnown") == true && slots.ValueKind == JsonValueKind.Array
                    ? slots.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String)
                        .Select(item => item.GetString()!).Where(catalog.Data.Items.ContainsKey).Distinct().Take(32).ToArray()
                    : [];
                var enemies = state.Field("SeenEnemies").ValueKind == JsonValueKind.Array
                    ? state.Field("SeenEnemies").EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String)
                        .Select(x => x.GetString()!).Where(catalog.Builds.ContainsKey).Distinct().ToArray() : [];
                if (identity is not null && match == identity.MatchId && hero == identity.Hero && state.Str("Side") == identity.Side)
                    enemies = enemies.Concat((identity.Enemies ?? []).Select(catalog.Find).OfType<Hero>().Select(x => x.Key)).Distinct().ToArray();
                result.Add(new(hero, (Position)frame.Num("Role")!.Value, state.Bool("Turbo"), state.Str("Side"), match,
                    at, clock, state.Num("LastHits"), items, state.Bool("InventoryKnown") == true,
                    enemies));
            }
            catch (JsonException) { }
        }
        return result.ToArray();
    }

    private static PlayProfile Profile(string hero, Position role, bool? turbo, Game[] games, Catalog catalog)
    {
        var milestones = games.SelectMany(game => game.Frames.Where(frame => frame.InventoryKnown && frame.Clock is >= 90 and <= 3600)
            .SelectMany(frame => frame.Items.Where(key => catalog.Data.Items[key].Cost >= 1500 && !key.StartsWith("recipe_", StringComparison.Ordinal)
                && (catalog.Data.Items[key].Components.Length >= 2 || key is "blink" or "ghost")).Select(key => (Key: key, frame.Clock)))
            .GroupBy(item => item.Key).Select(item =>
            {
                int first = item.Min(x => x.Clock);
                var before = game.Frames.LastOrDefault(frame => frame.InventoryKnown && frame.Clock < first);
                bool timed = before is not null && first - before.Clock <= 60 && !before.Items.Contains(item.Key);
                return (Key: item.Key, At: (double)first, game.Won, Timed: timed);
            }))
            .GroupBy(item => item.Key).Where(group => group.Count() >= 2)
            .Select(group => new HabitItem(group.Key, group.Count(), Median(group.Select(x => x.At)),
                group.Count(x => x.Won == true), group.Count(x => x.Won == false), group.Count(x => x.Timed)))
            .OrderBy(item => item.SeenAt).ThenByDescending(item => item.Matches).ToArray();
        return new(hero, role, turbo, games.Length, milestones, Rate(games, 240, 720), Rate(games, 720, 1380),
            games.Count(game => game.Won == true), games.Count(game => game.Won == false));
    }

    private static FarmBaseline? Rate(Game[] games, int start, int end)
    {
        var rates = new List<double>();
        foreach (var game in games)
        {
            var candidates = game.Frames.Where(frame => frame.Clock >= start && frame.Clock <= end && frame.Hits >= 0).ToArray();
            if (candidates.Length < 2) continue;
            var first = candidates[0];
            var last = candidates[^1];
            if (last.Clock - first.Clock >= 110 && last.Hits >= first.Hits)
                rates.Add((last.Hits!.Value - first.Hits!.Value) * 60.0 / (last.Clock - first.Clock));
        }
        return rates.Count >= 2 ? new(Median(rates), rates.Count) : null;
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        return (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2;
    }
}
