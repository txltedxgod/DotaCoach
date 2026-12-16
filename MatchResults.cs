using System.IO;
using System.Text.Json;

namespace DotaCoach;

record MatchResult(string MatchId, string Side, string Winner, string Source, DateTime At, int? GameMode = null)
{
    public bool Won => Side == Winner;
}

sealed class MatchResults
{
    private static readonly object FileGate = new();
    private readonly Dictionary<(string Match, string Side), MatchResult> entries;
    private MatchResults(IEnumerable<MatchResult> results) => entries = results
        .GroupBy(result => (result.MatchId, result.Side)).ToDictionary(group => group.Key, group => group.Last());
    public IReadOnlyCollection<MatchResult> Entries => entries.Values;
    public bool? TryGet(string? matchId, string? side) => matchId is not null && side is not null
        && entries.TryGetValue((matchId, side), out var result) ? result.Won : null;
    public MatchResult? ResultFor(string? matchId, string? side) => matchId is not null && side is not null
        && entries.TryGetValue((matchId, side), out var result) ? result : null;

    public static bool ValidId(string? id) => id is { Length: > 0 and <= 20 }
        && id.All(char.IsAsciiDigit) && ulong.TryParse(id, out ulong value) && value > 0;
    internal static bool ValidSide(string? side) => side is "radiant" or "dire";
    private static bool Valid(MatchResult result) => ValidId(result.MatchId) && ValidSide(result.Side)
        && ValidSide(result.Winner) && result.Source is "gsi" or "manual" or "opendota"
        && (result.GameMode is null or >= 0 and <= 100);

    public static MatchResults Load(string folder)
    {
        string directory = Path.Combine(folder, "results");
        if (!Directory.Exists(directory)) return new([]);
        var results = new List<MatchResult>();
        lock (FileGate)
        {
            foreach (var file in new DirectoryInfo(directory).EnumerateFiles("*.json"))
            {
                if (file.Length is <= 0 or > 16384) continue;
                try
                {
                    var result = JsonSerializer.Deserialize<MatchResult>(File.ReadAllText(file.FullName));
                    if (result is not null && Valid(result)
                        && file.Name == $"{result.MatchId}-{result.Side}.json") results.Add(result);
                }
                catch (JsonException) { }
                catch (FileNotFoundException) { }
            }
        }
        return new(results);
    }

    public static void SaveManual(string folder, string id, string side, bool won) =>
        Save(folder, new(id, side, won ? side : side == "radiant" ? "dire" : "radiant", "manual", DateTime.UtcNow));

    public static void SaveVerified(string folder, string id, string side, bool won, int? gameMode = null, string source = "opendota")
    {
        if (source is not ("gsi" or "opendota")) throw new ArgumentException("Expected a verified result source.", nameof(source));
        Save(folder, new(id, side, won ? side : side == "radiant" ? "dire" : "radiant", source, DateTime.UtcNow, gameMode));
    }

    internal static void Save(string folder, MatchResult result)
    {
        if (!Valid(result)) throw new ArgumentException("Invalid match result identity or winner.", nameof(result));
        lock (FileGate)
        {
            string directory = Path.Combine(folder, "results");
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, $"{result.MatchId}-{result.Side}.json");
            if (File.Exists(path))
            {
                var previous = JsonSerializer.Deserialize<MatchResult>(File.ReadAllText(path));
                if (previous is not null && Valid(previous))
                {
                    if (previous.Winner == result.Winner)
                    {
                        if (result.Source == "manual" || previous.Source != "manual"
                            && (result.GameMode is null || result.GameMode == previous.GameMode)) return;
                        result = result with { GameMode = result.GameMode ?? previous.GameMode };
                    }
                    else if (previous.Source is "gsi" or "opendota")
                        throw new InvalidDataException(Loc.T("Result conflicts with the saved confirmed winner.", "Результат суперечить збереженому підтвердженому переможцю."));
                }
            }
            string staging = path + ".tmp";
            try
            {
                File.WriteAllText(staging, JsonSerializer.Serialize(result));
                File.Move(staging, path, true);
            }
            finally
            {
                if (File.Exists(staging)) File.Delete(staging);
            }
        }
    }
}

sealed class MatchResultTracker(string folder)
{
    private string? participantMatch, participantSide, participantHero;
    private int? gameMode;
    private DateTime liveAt;
    public string? Error { get; private set; }

    public void Observe(JsonElement data, Status? state, DateTime now)
    {
        var map = data.Field("map");
        var player = data.Field("player");
        string? phase = map.Str("game_state");
        var rawId = map.Field("matchid");
        string? id = map.Str("matchid") ?? (rawId.ValueKind == JsonValueKind.Number ? rawId.GetRawText() : null);
        string? activity = player.Str("activity");
        if (activity is "spectating" or "menu" && phase != "DOTA_GAMERULES_STATE_POST_GAME"
            || player.Str("team_name") is "spectator" or "spectators"
            || activity == "spectating"
            || data.Field("provider").Num("appid") is int appId && appId != 570
            || map.Str("customgamename") is { Length: > 0 }
            || phase == "DOTA_GAMERULES_STATE_DISCONNECT"
            || rawId.ValueKind != JsonValueKind.Undefined && !MatchResults.ValidId(id))
        {
            Clear();
            return;
        }

        if (MatchResults.ValidId(id) && participantMatch is not null && id != participantMatch) Clear();
        if (phase is "DOTA_GAMERULES_STATE_PRE_GAME" or "DOTA_GAMERULES_STATE_GAME_IN_PROGRESS"
            && MatchResults.ValidId(id) && activity == "playing" && state is not null && MatchResults.ValidSide(state.Side))
        {
            // Only a live local player can establish ownership. Watching a match cannot establish it.
            if (participantMatch == id && (participantSide != state.Side || participantHero != state.Hero))
            {
                Clear();
                return;
            }
            participantMatch = id;
            participantSide = state.Side;
            participantHero = state.Hero;
            if (map.Num("game_mode") is >= 0 and <= 100 and int observedMode) gameMode = observedMode;
            liveAt = now;
            return;
        }

        string? winner = map.Str("win_team");
        if (phase != "DOTA_GAMERULES_STATE_POST_GAME" || !MatchResults.ValidSide(winner)
            || participantMatch is null || id != participantMatch || participantSide is null
            || now < liveAt || now - liveAt > TimeSpan.FromMinutes(5)) return;
        string? endSide = player.Str("team_name") switch
        {
            "radiant" or "goodguys" or "team2" => "radiant",
            "dire" or "badguys" or "team3" => "dire",
            _ => player.Num("team") switch { 2 => "radiant", 3 => "dire", _ => null }
        };
        string? endHero = data.Field("hero").Str("name");
        if (endSide is not null && endSide != participantSide || endHero is not null && endHero != participantHero)
        {
            Clear();
            return;
        }
        try
        {
            MatchResults.Save(folder, new(participantMatch, participantSide, winner!, "gsi", now, gameMode));
            Error = null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            // Keep the participant binding so the next post-game packet can retry an I/O failure.
            Error = Loc.T(
                $"Failed to save match result: {error.Message} (0x{error.HResult:X8})",
                $"Не вдалося зберегти результат матчу: {error.Message} (0x{error.HResult:X8})");
        }
    }

    private void Clear()
    {
        participantMatch = participantSide = participantHero = null;
        gameMode = null;
        liveAt = default;
    }
}
