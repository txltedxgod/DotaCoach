using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;

namespace DotaCoach;

static class MatchResultsTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("Match result test: " + message);
    }

    private static object Packet(string id, string phase, string winner = "none", string? side = "radiant",
        string? activity = "playing", bool hero = true) => new
        {
            map = new { matchid = id, game_state = phase, win_team = winner, clock_time = 1800, game_mode = 23 },
            player = new { team_name = side, activity },
            hero = hero ? new { name = "npc_dota_hero_axe", alive = true } : null
        };

    private static void Observe(MatchResultTracker tracker, object packet, DateTime now)
    {
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(packet));
        tracker.Observe(document.RootElement, Gsi.Parse(document.RootElement), now);
    }

    public static void Run()
    {
        string folder = Directory.CreateTempSubdirectory("coach-results-").FullName;
        const string live = "DOTA_GAMERULES_STATE_GAME_IN_PROGRESS";
        const string end = "DOTA_GAMERULES_STATE_POST_GAME";
        DateTime now = DateTime.UtcNow;
        try
        {
            var tracker = new MatchResultTracker(folder);
            Observe(tracker, Packet("101", live), now);
            Observe(tracker, Packet("101", end, "radiant", null, null, false), now.AddSeconds(1));
            var results = MatchResults.Load(folder);
            Check(results.TryGet("101", "radiant") == true && results.TryGet("101", "dire") is null,
                "A sparse final packet uses the established local side only");
            Check(results.ResultFor("101", "radiant")?.GameMode == 23, "Save observed mode");
            string path = Path.Combine(folder, "results", "101-radiant.json");
            string original = File.ReadAllText(path);
            Observe(tracker, Packet("101", end, "radiant", null, null, false), now.AddSeconds(2));
            Check(File.ReadAllText(path) == original, "Duplicate outcome is idempotent");

            Observe(tracker, Packet("102", live, side: "dire"), now);
            Observe(tracker, Packet("102", end, "radiant", side: "dire"), now.AddSeconds(1));
            Check(MatchResults.Load(folder).TryGet("102", "dire") == false, "Loss compares winner to own side");
            Observe(tracker, Packet("103", end, "radiant"), now);
            Check(MatchResults.Load(folder).TryGet("103", "radiant") is null, "Cannot bind a player after a match ends");
            Observe(tracker, Packet("104", live, activity: "spectating"), now);
            Observe(tracker, Packet("104", end, "radiant"), now.AddSeconds(1));
            Check(MatchResults.Load(folder).TryGet("104", "radiant") is null, "Spectating never creates a result");
            Observe(tracker, Packet("0", live), now);
            Observe(tracker, Packet("0", end, "radiant"), now.AddSeconds(1));
            Check(MatchResults.Load(folder).TryGet("0", "radiant") is null, "Demo match zero is excluded");
            Observe(tracker, Packet("105", live), now);
            Observe(tracker, Packet("106", end, "radiant"), now.AddSeconds(1));
            Check(MatchResults.Load(folder).TryGet("106", "radiant") is null, "Mismatched id cannot inherit prior player");
            Observe(tracker, Packet("107", live), now);
            Observe(tracker, Packet("107", "DOTA_GAMERULES_STATE_DISCONNECT", "dire"), now.AddSeconds(1));
            Check(MatchResults.Load(folder).TryGet("107", "radiant") is null, "Disconnect is not a loss");
            Observe(tracker, Packet("108", live), now);
            Observe(tracker, Packet("108", end, "none"), now.AddSeconds(1));
            Check(MatchResults.Load(folder).TryGet("108", "radiant") is null, "Unknown winner remains unknown");
            Observe(tracker, Packet("109", live), now);
            Observe(tracker, Packet("109", end, "radiant"), now.AddMinutes(6));
            Check(MatchResults.Load(folder).TryGet("109", "radiant") is null, "Expired player binding cannot tag a replay");
            Observe(tracker, Packet("110", live), now);
            Observe(tracker, Packet("110", end, "radiant", "dire"), now.AddSeconds(1));
            Check(MatchResults.Load(folder).TryGet("110", "radiant") is null, "Conflicting final side is rejected");

            MatchResults.SaveManual(folder, "111", "radiant", true);
            Check(MatchResults.Load(folder).TryGet("111", "radiant") == true, "Manual result is readable");
            MatchResults.SaveVerified(folder, "111", "radiant", false, 23);
            Check(MatchResults.Load(folder).TryGet("111", "radiant") == false, "Verified result replaces manual error");
            bool rejected = false;
            try { MatchResults.SaveManual(folder, "111", "radiant", true); }
            catch (InvalidDataException) { rejected = true; }
            Check(rejected, "Manual result cannot overwrite a contradictory verified result");
            File.WriteAllText(Path.Combine(folder, "results", "broken.json"), "{");
            Check(MatchResults.Load(folder).Entries.Count == 3, "Malformed sidecar does not discard good matches");

            string blocked = Path.Combine(folder, "blocked");
            File.WriteAllText(blocked, "This file prevents directory creation.");
            var failing = new MatchResultTracker(blocked);
            Observe(failing, Packet("112", live), now);
            Observe(failing, Packet("112", end, "radiant"), now.AddSeconds(1));
            Check(failing.Error?.Contains("0x") == true, "Persistence error is exposed with the OS error code");
        }
        finally { Directory.Delete(folder, true); }
    }

    public static async Task RunReceiverAsync()
    {
        string folder = Directory.CreateTempSubdirectory("coach-result-http-").FullName;
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        const string token = "CCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCC";
        try
        {
            await using var receiver = new Receiver(token, port, resultsFolder: folder);
            await receiver.StartAsync();
            using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}"), Timeout = TimeSpan.FromSeconds(4) };
            var live = new
            {
                auth = new { token },
                map = new { matchid = "90001", game_state = "DOTA_GAMERULES_STATE_GAME_IN_PROGRESS", clock_time = 1800 },
                player = new { team_name = "dire", activity = "playing" },
                hero = new { name = "npc_dota_hero_axe", alive = true }
            };
            Check((await http.PostAsJsonAsync("/dota", live)).IsSuccessStatusCode, "HTTP live packet accepted");
            var end = new
            {
                auth = new { token },
                map = new { matchid = "90001", game_state = "DOTA_GAMERULES_STATE_POST_GAME", win_team = "radiant" }
            };
            Check((await http.PostAsJsonAsync("/dota", end)).IsSuccessStatusCode, "HTTP final packet accepted");
            Check(receiver.Latest.State is null && MatchResults.Load(folder).TryGet("90001", "dire") == false,
                "Outcome survives even though live HUD state is cleared on POST_GAME");
            Check(receiver.ResultError is null, "Receiver persisted the outcome without an error");
        }
        finally { Directory.Delete(folder, true); }
    }
}
