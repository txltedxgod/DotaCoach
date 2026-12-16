using System.Text.Json;

namespace DotaCoach;

static class AutomationPresets
{
    internal static readonly Dictionary<string, DraftTarget> Draft = Read<Dictionary<string, DraftTarget>>("draft");
    internal static readonly DraftTarget BexBan = Read<DraftTarget>("bex") with
    {
        Action = Draft["phantom_lancer"].Action,
        Phase = Draft["phantom_lancer"].Phase
    };
    internal static readonly Dictionary<string, DraftPatch> DraftPhases = Read<Dictionary<string, DraftPatch>>("draft-phases");
    internal static readonly StarterShopLayout Starter = Read<StarterShopLayout>("starter");

    private static T Read<T>(string name)
    {
        using var stream = typeof(AutomationPresets).Assembly.GetManifestResourceStream($"DotaCoach.Data.Automation.{name}.json")
            ?? throw new InvalidOperationException($"Missing calibration preset: {name}");
        return JsonSerializer.Deserialize<T>(stream)
            ?? throw new InvalidOperationException($"Empty calibration preset: {name}");
    }
}
