namespace DotaCoach;

enum DeathCause { Attacks, Spells, Control }

sealed record DeathFeedback(DeathCause Cause, string Hero, long? Session, int Clock)
{
    public const int Duration = 120;

    public bool AppliesTo(Status state, long? session) =>
        state.Hero == Hero && session == Session
        && (session is null || state.Seconds - Clock is >= 0 and < Duration);
}

static class DeathCauses
{
    public static string Label(this DeathCause cause) => cause switch
    {
        DeathCause.Attacks => Loc.T("Right-click", "З руки"),
        DeathCause.Spells => Loc.T("Spell burst", "Прокаст"),
        _ => Loc.T("Control", "Контроль")
    };

    public static Threat DefaultThreat(this DeathCause cause) => cause switch
    {
        DeathCause.Attacks => Threat.Physical,
        DeathCause.Spells => Threat.Magic,
        _ => Threat.Control
    };

    public static bool Matches(this DeathCause cause, Threat threat) => cause switch
    {
        DeathCause.Attacks => threat is Threat.Physical or Threat.MagicAttacks,
        DeathCause.Spells => threat is Threat.Magic,
        _ => threat is Threat.Control or Threat.Piercing or Threat.TargetLock or Threat.Leash or Threat.Silence
    };
}
