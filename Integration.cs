using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace DotaCoach;

sealed class Preferences
{
    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DotaCoach");
    private static readonly string FilePath = Path.Combine(Folder, "preferences.json");

    public string Token { get; set; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    public string? GamePath { get; set; }
    public int Corner { get; set; } = 1;
    public double? HudX { get; set; }
    public double? HudY { get; set; }
    public int HudScale { get; set; } = 100;
    public int Role { get; set; }
    public int Threat { get; set; }
    public bool Voice { get; set; } = true;
    public bool UrgentVoice { get; set; } = true;
    public bool OtherVoice { get; set; } = false;
    public bool BindingsMigrated { get; set; }
    public bool[] ManualKeys { get; set; } = new bool[6];
    public string[] ItemKeys { get; set; } = new string[6];
    public int CardStyle { get; set; }
    public bool Monochrome { get; set; }
    public bool? SmoothInterface { get; set; }
    public bool UrgentPanel { get; set; } = true;
    public int Volume { get; set; } = 72;
    public bool Overlay { get; set; }
    public bool AutoAccept { get; set; }
    public bool AutoDraftPick { get; set; }
    public bool AutoDraftBan { get; set; }
    public string DraftPick { get; set; } = AutoDraft.Pick;
    public string[] DraftBans { get; set; } = [.. AutoDraft.Bans];
    public Dictionary<string, DraftTarget> DraftTargets { get; set; } = new(StringComparer.Ordinal);
    public bool AutoStartingBuy { get; set; }
    public string[]? StarterLoadout { get; set; }
    public StarterShopLayout? StarterShop { get; set; }
    public bool ObjectiveHud { get; set; } = true;
    public bool TurboTimers { get; set; }
    public bool UsePlayHistory { get; set; } = true;
    public Dictionary<string, string[]> PersonalBuilds { get; set; } = new(StringComparer.Ordinal);
    public string Language { get; set; } = "en";
    public bool Welcomed { get; set; }

    public static Preferences Load()
    {
        try
        {
            if (File.Exists(FilePath) && JsonSerializer.Deserialize<Preferences>(File.ReadAllText(FilePath)) is { } prefs
                && prefs.Token.Length == 48 && prefs.Token.All(Uri.IsHexDigit))
            {
                if (prefs.ManualKeys is not { Length: 6 }) prefs.ManualKeys = new bool[6];
                if (prefs.ItemKeys is not { Length: 6 }) prefs.ItemKeys = new string[6];
                prefs.CardStyle = Math.Clamp(prefs.CardStyle, 0, 2);
                prefs.Corner = Math.Clamp(prefs.Corner, 0, 3);
                if (!HudPlacement.IsCustom(prefs.HudX, prefs.HudY)) prefs.HudX = prefs.HudY = null;
                prefs.HudScale = HudPlacement.ClampScale(prefs.HudScale);
                prefs.Role = Math.Clamp(prefs.Role, 0, 4);
                prefs.Threat = Math.Clamp(prefs.Threat, 0, 9);
                prefs.Volume = Math.Clamp(prefs.Volume, 0, 100);
                prefs.PersonalBuilds ??= new(StringComparer.Ordinal);
                prefs.DraftTargets ??= new(StringComparer.Ordinal);
                prefs.DraftPick ??= AutoDraft.Pick;
                prefs.DraftBans ??= [.. AutoDraft.Bans];
                prefs.Language = Loc.Normalize(prefs.Language);
                return prefs;
            }
        }
        catch (JsonException) { }
        catch (IOException) { }
        return new Preferences();
    }

    public void Save()
    {
        Directory.CreateDirectory(Folder);
        var staging = FilePath + ".tmp";
        File.WriteAllText(staging, JsonSerializer.Serialize(this));
        File.Move(staging, FilePath, true);
    }
}

sealed class Receiver : IAsyncDisposable
{
    public const int Port = 41752;
    public const string Address = "http://127.0.0.1:41752/dota";
    private readonly WebApplication app;
    private readonly object gate = new();
    private (Status? State, DateTime Seen, DraftContext? Draft, long Session) last;
    private readonly MatchIdentity identity = new();
    private readonly MatchTelemetry telemetry = new();
    private readonly MatchResultTracker results;

    public Receiver(string token, int port = Port, Catalog? catalog = null, string? resultsFolder = null)
    {
        results = new(resultsFolder ?? MatchReplay.DefaultFolder);
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server =>
        {
            server.Listen(IPAddress.Loopback, port);
            server.Limits.MaxRequestBodySize = 128 * 1024;
        });
        app = builder.Build();
        app.MapPost("/dota", async (HttpRequest request, CancellationToken cancel) =>
        {
            try
            {
                using var document = await JsonDocument.ParseAsync(request.Body,
                    new JsonDocumentOptions { MaxDepth = 32 }, cancel);
                var data = document.RootElement;
                var actual = data.Field("auth").Str("token");
                if (actual is null || actual.Length != token.Length
                    || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(actual), Encoding.UTF8.GetBytes(token)))
                    return Results.Unauthorized();
                var state = Gsi.Parse(data);
                var draft = Gsi.Draft(data, catalog);
                bool ended = Gsi.IsEnded(data.Field("map"));
                lock (gate)
                {
                    var now = DateTime.UtcNow;
                    results.Observe(data, state, now);
                    bool changed = identity.Observe(draft, state, ended);
                    if (changed) telemetry.Reset();
                    state = telemetry.Observe(state, now);
                    if (!changed && draft is not null && last.Draft is { } previous &&
                        (draft.Side is null || previous.Side is null || draft.Side == previous.Side) &&
                        (draft.MatchId == previous.MatchId || draft.MatchId is not null && previous.MatchId is null && previous.Drafting))
                    {
                        draft = draft with
                        {
                            Allies = previous.Allies.Concat(draft.Allies).Distinct().Take(5).ToArray(),
                            Enemies = previous.Enemies.Concat(draft.Enemies).Distinct().Take(5).ToArray(),
                            Bans = previous.Bans.Concat(draft.Bans).Distinct().ToArray(),
                            Side = draft.Side ?? previous.Side
                        };
                    }
                    last = (state, now, draft, identity.Session);
                }
                return Results.Ok();
            }
            catch (JsonException) { return Results.BadRequest(); }
        });
    }

    public (Status? State, DateTime Seen, DraftContext? Draft, long Session) Latest
    {
        get { lock (gate) return last; }
    }

    public Task StartAsync() => app.StartAsync();
    public string? ResultError { get { lock (gate) return results.Error; } }
    public ValueTask DisposeAsync() => app.DisposeAsync();
}

static class GameSetup
{
    public static string? Locate()
    {
        var steam = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
        var home = steam?.GetValue("SteamPath") as string;
        steam?.Dispose();
        if (home is null) return null;
        var roots = new List<string> { home };
        var libraries = Path.Combine(home, "steamapps", "libraryfolders.vdf");
        if (File.Exists(libraries))
            foreach (System.Text.RegularExpressions.Match match in
                     System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(libraries), @"""path""\s+""([^""]+)"""))
                roots.Add(match.Groups[1].Value.Replace(@"\\", @"\"));
        return roots.Select(x => Path.Combine(x, @"steamapps\common\dota 2 beta"))
            .FirstOrDefault(IsGame);
    }

    public static bool IsGame(string root) =>
        File.Exists(Path.Combine(root, @"game\bin\win64\dota2.exe"));

    public static string Install(string root, string token)
    {
        if (!IsGame(root)) throw new DirectoryNotFoundException(Loc.T("Specify the 'dota 2 beta' folder from your Steam library.", "Вкажи теку 'dota 2 beta' з бібліотеки Steam."));
        var directory = Path.Combine(root, @"game\dota\cfg\gamestate_integration");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "gamestate_integration_dota_coach_local.cfg");
        var config = $$"""
            "Dota Coach Local"
            {
                "uri" "{{Receiver.Address}}"
                "timeout" "3.0"
                "buffer" "0.1"
                "throttle" "0.25"
                "heartbeat" "5.0"
                "auth"
                {
                    "token" "{{token}}"
                }
                "data"
                {
                    "provider" "1"
                    "map" "1"
                    "hero" "1"
                    "player" "1"
                    "couriers" "1"
                    "buildings" "1"
                    "minimap" "1"
                    "abilities" "1"
                    "items" "1"
                    "draft" "1"
                }
            }
            """;
        var staging = path + ".tmp";
        File.WriteAllText(staging, config);
        File.Move(staging, path, true);
        return path;
    }
}
