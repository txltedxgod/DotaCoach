namespace DotaCoach;

record SaveSnapshot(string Item, string Location, int? Cooldown, bool Ready);

record FightEpisode(int At, int HealthLoss, bool Controlled, bool Died, SaveSnapshot[] Saves)
{
    public bool Severe => HealthLoss >= 50 || Died;
}

sealed class FightMemory
{
    private readonly List<FightEpisode> episodes = [];
    public const int WindowSeconds = 180;

    public void Observe(Status state, Status before, HealthDrop? drop, Status start)
    {
        if (state.Paused || state.Seconds is not int clock || clock < 0 || before.Alive != true) return;
        int loss = drop?.Points ?? 0;
        bool died = state.Alive == false;
        bool controlled = Disabled(state) || Disabled(before);
        var last = episodes.LastOrDefault();
        if (clock - last?.At is >= 0 and < 18)
        {
            if (loss >= 25 || died || clock - last!.At <= 3 && controlled)
                episodes[^1] = last! with
                {
                    HealthLoss = Math.Max(last.HealthLoss, loss), Controlled = last.Controlled || controlled, Died = last.Died || died
                };
            return;
        }

        if (loss < 35 && !(loss >= 25 && controlled) && !died) return;
        episodes.Add(new(clock, loss, controlled, died, DefensiveItems.Read(start)));
        if (episodes.Count > 8) episodes.RemoveAt(0);
    }

    public FightEpisode[] Recent(int? clock) =>
        episodes.Where(episode => clock - episode.At is >= 0 and <= WindowSeconds).ToArray();

    public void Reset() => episodes.Clear();

    private static bool Disabled(Status state) =>
        state.Stunned == true || state.Rooted == true || state.Hexed == true || state.Silenced == true || state.Muted == true;
}

static class DefensiveItems
{
    private static readonly string[] Known =
    [
        "ghost", "pavise", "solar_crest", "glimmer_cape", "pipe", "black_king_bar", "force_staff",
        "hurricane_pike", "aeon_disk", "sphere", "lotus_orb", "manta", "cyclone", "guardian_greaves"
    ];

    public static bool IsControl(Threat threat) =>
        threat is Threat.Control or Threat.Piercing or Threat.TargetLock or Threat.Leash or Threat.Silence;

    public static bool RespondsToDamage(Threat threat) =>
        IsControl(threat) || threat is Threat.Physical or Threat.Magic or Threat.MagicAttacks;

    public static SaveSnapshot[] Read(Status state) => state.ItemLocations is null ? [] : Known
        .Where(key => state.ItemLocations.ContainsKey(key))
        .Select(key => new SaveSnapshot(key, state.ItemLocations[key],
            state.Cooldowns?.TryGetValue(key, out int time) == true ? time : null,
            state.ReadyItems?.Contains(key) == true)).ToArray();
}
