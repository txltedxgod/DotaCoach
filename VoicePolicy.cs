namespace DotaCoach;

record VoiceCue(string Line, string Identity, bool Urgent);

static class VoicePolicy
{
    public static VoiceCue? Choose(Status state, Advice advice, TimeSpan packetAge, bool urgentEnabled, bool optionalEnabled)
    {
        if (state.Alive != true || state.Paused || state.Seconds is not > 0
            || packetAge < TimeSpan.Zero || packetAge > TimeSpan.FromSeconds(2.5)) return null;

        if (advice.Urgent)
        {
            if (!urgentEnabled || !state.UnderPressure || state.Health is not int hp) return null;
            if (hp <= 22 && advice.Voice == "health" && state.LossPerSecond >= 8)
                return new("health", "critical-health", true);
            if (hp <= 48 && state.Stunned != true && state.Hexed != true && state.Muted != true
                && advice.Voice is "stick" or "manta" or "bkb" or "dispel" or "greaves" or "heal"
                && advice.ActionItem is string item && state.ReadyItems?.Contains(item) == true)
                return new(advice.Voice, item, true);
            return null;
        }

        if (!optionalEnabled || state.Seconds < 180 || advice.Laning || state.UnderPressure) return null;
        if (advice.Buy.ItemKey is string key &&
            (advice.Buy.Detail.StartsWith("Enough", StringComparison.Ordinal) ||
             advice.Buy.Detail.StartsWith("Вистачає", StringComparison.Ordinal)))
            return new("buy", key, false);
        if (advice.Voice == "cooldown" && state.UltimateCooldown is >= 6 and <= 12)
            return new("cooldown", "ultimate", false);
        return null;
    }
}

sealed class CueGate
{
    private VoiceCue? pending;
    private DateTime since, last;
    private bool played;
    private readonly Dictionary<string, DateTime> urgentLines = new();
    private readonly HashSet<string> optionalLines = new();

    public bool CanPlay(VoiceCue? cue, int volume, DateTime now)
    {
        if (pending != cue)
        {
            pending = cue;
            since = now;
            played = false;
        }
        if (cue is null || volume <= 0 || played) return false;
        if (now - since < TimeSpan.FromMilliseconds(cue.Urgent ? 220 : 1600)) return false;
        if (now - last < TimeSpan.FromSeconds(cue.Urgent ? 10 : 55)) return false;
        return cue.Urgent
            ? !urgentLines.TryGetValue(cue.Line, out DateTime sameLine) || now - sameLine >= TimeSpan.FromSeconds(40)
            : !optionalLines.Contains(cue.Identity);
    }

    public void MarkPlayed(DateTime now)
    {
        if (pending is null) return;
        played = true;
        last = now;
        if (pending.Urgent) urgentLines[pending.Line] = now;
        else optionalLines.Add(pending.Identity);
    }

    public void Interrupt()
    {
        pending = null;
        played = false;
    }

    public void Reset()
    {
        Interrupt();
        urgentLines.Clear();
        optionalLines.Clear();
        last = default;
    }
}
