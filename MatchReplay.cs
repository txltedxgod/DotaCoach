using System.IO;
using System.Text.Json;

namespace DotaCoach;

record ReplayFrame(DateTime At, Status State, Position Role, Threat Threat, string Action,
    string? Focus = null, string? Purchase = null, int[]? Enemies = null, int[]? NamedEnemies = null,
    Threat? ThreatOverride = null, DeathCause? Cause = null, OpeningLane? StartLane = null, CoachingStyle? Style = null, string? MatchId = null);
sealed class MatchReplay
{
    private readonly string folder;
    private readonly Queue<ReplayFrame> lead = new();
    private DateTime written, through, seen;
    private int? lastSnapshotClock;
    private string? lastAction, lastPurchase, match;
    private string path = "";
    public static string DefaultFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DotaCoach", "replays");
    public string? CurrentPath => path.Length == 0 ? null : path;
    public MatchReplay(string? directory = null) => folder = directory ?? DefaultFolder;

    public void Observe(string id, DateTime packet, Status s, Position role, Threat threat, string action,
        string? focus = null, string? purchase = null, int[]? enemies = null, int[]? namedEnemies = null, Threat? threatOverride = null, DeathCause? cause = null, OpeningLane? startLane = null, CoachingStyle? style = null, bool sampleOnly = false)
    {
        if (match != id)
        {
            lead.Clear(); match = id; lastAction = lastPurchase = null; written = seen = through = default;
            lastSnapshotClock = null;
            path = Path.Combine(folder, $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.jsonl");
        }
        if (packet <= seen) return;
        seen = packet;
        var frame = new ReplayFrame(packet,s,role,threat,action,focus,purchase,enemies,namedEnemies,threatOverride,cause,
            startLane,style,ulong.TryParse(id, out _) ? id : null);
        bool due = s.Seconds is >= 0 && (lastSnapshotClock is null || s.Seconds - lastSnapshotClock >= 12);
        if (sampleOnly)
        {
            if (due) WriteFrames([frame]);
            return;
        }

        lead.Enqueue(frame);
        while (lead.TryPeek(out var f) && (packet-f.At).TotalSeconds > 4) lead.Dequeue();
        if (lastAction != action || lastPurchase != purchase)
        {
            through = packet.AddSeconds(5);
            lastAction = action;
            lastPurchase = purchase;
        }
        if (packet <= through) WriteFrames(lead.Where(x => x.At > written));
        else if (due) WriteFrames([frame]);
    }

    private void WriteFrames(IEnumerable<ReplayFrame> frames)
    {
        Directory.CreateDirectory(folder);
        using var writer = new StreamWriter(path, true);
        foreach (var frame in frames)
        {
            writer.WriteLine(JsonSerializer.Serialize(frame));
            written = frame.At;
            if (frame.State.Seconds is >= 0) lastSnapshotClock = frame.State.Seconds;
        }
    }

    public string? LatestPath() => Directory.Exists(folder)
        ? new DirectoryInfo(folder).EnumerateFiles("*.jsonl").OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()?.FullName : null;

    public static void Compare(string path, string report, Catalog catalog)
    {
        if (string.Equals(Path.GetFullPath(path),Path.GetFullPath(report),StringComparison.OrdinalIgnoreCase))
            throw new IOException(Loc.T("Comparison report requires a separate file.", "Для звіту порівняння потрібен окремий файл."));
        var coach = new Coach(catalog);
        var firstFrame = File.ReadLines(path).Where(line => !string.IsNullOrWhiteSpace(line))
            .Select(line => JsonSerializer.Deserialize<ReplayFrame>(line)).FirstOrDefault(frame => frame is not null);
        var identity = PlayHistory.Identify(path);
        string? matchId = firstFrame?.MatchId ?? identity?.MatchId;
        string folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        coach.History = PlayHistory.Load(folder, catalog, Path.GetFullPath(path), DateTime.UtcNow, matchId);
        var result = MatchResults.Load(folder).ResultFor(matchId, firstFrame?.State.Side);
        var intel = new MatchIntel(catalog, coach);
        var opponents = new EnemyTracker();
        var plan = new RotationFollowup();
        using var output = new StreamWriter(report);
        output.WriteLine(Loc.T(
            $"History: {coach.History.Matches} other matches; current match and its fragments excluded by ID if known.",
            $"Історія: {coach.History.Matches} інших матчів; поточний матч і його фрагменти виключено за ID, якщо ID відомий."));
        int total = 0, differences = 0, purchases = 0;
        string? lastPurchaseChange = null;
        DateTime previous = default;
        foreach (var line in File.ReadLines(path))
        {
            var f = JsonSerializer.Deserialize<ReplayFrame>(line) ?? throw new InvalidDataException(Loc.T("Empty frame", "Порожній кадр"));
            if (catalog.Find(f.State.Hero) is not Hero hero) continue;
            if ((f.At-previous).TotalSeconds > 3) plan.Reset();
            var state = f.State;
            if (state.Turbo is null && result?.GameMode is int mode) state = state with { Turbo = mode == 23 };
            var threat = f.Threat;
            var focus = f.Focus is null ? null : catalog.Find(f.Focus);
            MatchupSignal[]? signals = null;
            if (f.Cause is not null || f.Enemies is not null || f.Purchase is null && f.Threat == Threat.Auto
                || f.ThreatOverride is null && focus is not null)
            {
                if (f.Purchase is null) state = opponents.Observe(state, f.At);
                var situation = intel.Analyze(hero, state, f.Role, f.ThreatOverride ?? Threat.Auto,
                    f.Enemies ?? (focus is null ? [] : [focus.Id]), namedEnemies: f.NamedEnemies, cause: f.Cause);
                threat = situation.Priority;
                focus = situation.Focus;
                signals = situation.Matchups;
            }
            var opening = f.StartLane is OpeningLane lane ? new OpeningContext(f.Enemies ?? [], f.NamedEnemies ?? [], lane) : null;
            var current = coach.Explain(hero, state, f.Role, threat, focus, signals, f.Cause, opening, f.Style.GetValueOrDefault());
            var a = plan.Observe(state, current, f.At, catalog);
            total++;
            if (a.Action != f.Action)
            { differences++; output.WriteLine(Loc.T($"{f.State.Seconds}s | {f.Action} → {a.Action}", $"{f.State.Seconds} с | {f.Action} → {a.Action}")); }
            string? purchaseChange = f.Purchase is not null && f.Purchase != a.Buy.Title
                ? $"{f.Purchase} → {a.Buy.Title}"
                : f.Purchase is null && a.Buy.Summary is not null ? a.Buy.Title : null;
            if (purchaseChange is not null && purchaseChange != lastPurchaseChange)
            {
                purchases++;
                output.WriteLine(Loc.T(
                    $"{f.State.Seconds}s | Buy · {purchaseChange} · {a.Buy.Detail} · {a.Buy.Evidence}",
                    $"{f.State.Seconds} с | Покупка · {purchaseChange} · {a.Buy.Detail} · {a.Buy.Evidence}"));
            }
            lastPurchaseChange = purchaseChange;
            previous = f.At;
        }
        output.WriteLine(Loc.T(
            $"Frames: {total}, differing decisions: {differences}",
            $"Кадрів: {total}, відмінних рішень: {differences}"));
        if (purchases > 0) output.WriteLine(Loc.T(
            $"Episodes with new purchase advice: {purchases}",
            $"Епізодів із новою порадою щодо покупки: {purchases}"));
    }
}
