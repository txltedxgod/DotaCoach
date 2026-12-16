namespace DotaCoach;

sealed class MatchTelemetry
{
    private readonly Queue<(DateTime At, int Loss)> damage = new();
    private readonly Queue<DateTime> controls = new();
    private readonly Queue<(int Clock, int Hits)> farm = new();
    private readonly RescueTracker rescue = new();
    private readonly RotationTracker rotations = new();
    private readonly EnemyTracker opponents = new();
    private readonly FightMemory fights = new();
    private readonly Queue<(Status State, DateTime At)> trail = new();
    private int silenceDeaths;
    private DateTime lastSilenced;
    private Status? previous;
    private DateTime previousAt;
    private DateTime pressuredUntil;
    private DateTime? approachSince;
    private DateTime lastApproachFrame;

    private int? fortHp, fortClock;
    private DateTime fortSeen;
    private int? pressureClock, controlClock, silenceClock;

    public void Reset()
    {
        silenceDeaths = 0; lastSilenced = default;
        fortHp = fortClock = null;
        pressureClock = controlClock = silenceClock = null;
        opponents.Reset();
        fights.Reset();
        ClearSamples();
    }

    private void ClearSamples()
    {
        rescue.Reset();
        rotations.Observe(null, default);
        previous = null;
        trail.Clear();
        damage.Clear();
        controls.Clear();
        farm.Clear();
        pressuredUntil = default;
        approachSince = null;
        lastApproachFrame = default;
    }

    public Status? Observe(Status? state, DateTime now)
    {
        if (state is not null)
        {
            if (previous is not null && (previous.Hero != state.Hero || state.Seconds < previous.Seconds))
                Reset();
            if (state.AncientHp > 0 && state.AncientHp < fortHp && now - fortSeen <= TimeSpan.FromSeconds(7))
                fortClock = state.Seconds;
            fortHp = state.AncientHp;
            fortSeen = now;
            state = state with { BaseUnderAttack = fortHp > 0 && state.Seconds - fortClock is >= 0 and <= 6 };
        }
        if (state?.Paused == true) { ClearSamples(); return opponents.Observe(WithShopping(state), now); }
        if (state is not { Alive: true })
        {
            if (state is null) { Reset(); return null; }
            if (state.Alive == false && previous?.Alive == true && now - lastSilenced < TimeSpan.FromSeconds(2)
                && now - previousAt < TimeSpan.FromSeconds(3)) silenceDeaths++;
            lastSilenced = default;
            var finalDrop = MeasureHealthDrop(state, now);
            RecordFight(state, now, finalDrop);
            ClearSamples();
            return opponents.Observe(WithShopping(state with { SilenceDeaths = silenceDeaths }), now, finalDrop);
        }

        if (previous is not null && (previous.Hero != state.Hero || state.Seconds < previous.Seconds))
            Reset();
        else if (now - previousAt > TimeSpan.FromSeconds(4) || now < previousAt)
            ClearSamples();

        if (now - previousAt > TimeSpan.FromSeconds(2))
            pressuredUntil = default;
        if (previous?.Health is int oldHp && state.Health is int hp && oldHp > hp)
            damage.Enqueue((now, oldHp - hp));
        if (IsControlled(state) && previous is not null && !IsControlled(previous))
            controls.Enqueue(now);
        while (damage.TryPeek(out var hit) && now - hit.At > TimeSpan.FromSeconds(12)) damage.Dequeue();
        while (controls.TryPeek(out var control) && now - control > TimeSpan.FromSeconds(20)) controls.Dequeue();
        if (damage.Where(hit => now - hit.At <= TimeSpan.FromSeconds(2)).Sum(hit => hit.Loss) >= 15)
            pressuredUntil = now.AddSeconds(2.5);

        double? rate = null;
        if (state.Seconds is >= 0 and int clock && state.LastHits is >= 0 and int hits)
        {
            if (previous?.LastHits > hits) farm.Clear();
            if (farm.Count == 0 || previous?.Seconds != clock)
                farm.Enqueue((clock, hits));
            while (farm.TryPeek(out var sample) && clock - sample.Clock > 90) farm.Dequeue();
            if (farm.TryPeek(out var first) && clock - first.Clock >= 40)
                rate = (hits - first.Hits) * 60.0 / (clock - first.Clock);
        }
        if (state.Silenced == true) lastSilenced = now;
        while (trail.TryPeek(out var old) && (now-old.At).TotalSeconds > 2.5) trail.Dequeue();
        if (trail.TryPeek(out var baseline) && (now-baseline.At).TotalSeconds >= .45)
        {
            var old = baseline.State;
            double dt = (now-baseline.At).TotalSeconds;
            double vx = ((state.X-old.X) ?? 0)/dt, vy = ((state.Y-old.Y) ?? 0)/dt;
            var speed = Math.Sqrt(vx*vx+vy*vy);
            state = state with { LossPerSecond = Math.Max(0, ((old.Health-state.Health) ?? 0)/dt),
                WalkSpeed = speed is >= 220 and <= 550 ? speed : 310, Vx = vx, Vy = vy,
                Incoming = ConfirmApproach(state, old, now) };
        }
        var healthDrop = MeasureHealthDrop(state, now);
        RecordFight(state, now, healthDrop);
        trail.Enqueue((state,now));
        state = state with { SilenceDeaths = silenceDeaths };
        previous = state;
        previousAt = now;
        bool harassed = damage.Count >= 3 && damage.Sum(hit => hit.Loss) >= 18;
        if (harassed || now < pressuredUntil) pressureClock = state.Seconds;
        if (controls.Count >= 2) controlClock = state.Seconds;
        if (state.Silenced == true) silenceClock = state.Seconds;
        var enriched = WithShopping(state) with
        {
            UnderPressure = now < pressuredUntil,
            Harassed = harassed,
            RecentControls = controls.Count,
            RecentFarmRate = rate
        };
        enriched = opponents.Observe(enriched, now, healthDrop);
        return enriched with { Gank = rotations.Observe(TeamMap.Find(enriched), now), RescueAlly = rescue.Observe(enriched, now) };
    }

    private bool ConfirmApproach(Status state, Status old, DateTime now)
    {
        bool approaching = false;
        if (state.Seconds is >= 35 && state.Side is "radiant" or "dire" && state.X is int x && state.Y is int y
            && state.Units is { Length: > 0 } && old.Units is { Length: > 0 })
        {
            int enemyTeam = state.Side == "radiant" ? 3 : 2;
            var nearby = state.Units.Where(unit => !unit.Tower && unit.Team == enemyTeam && unit.Range(x, y) <= 1250);
            int converging = TeamMap.CountApproaching(nearby, old.Units, x, y);
            approaching = converging >= 2 && TeamMap.Allies(state).Count(ally => ally.Range(x, y) <= 1150) < converging - 1;
        }
        if (!approaching)
        {
            approachSince = null;
            return false;
        }
        if (approachSince is null || now - lastApproachFrame > TimeSpan.FromSeconds(2))
            approachSince = now;
        lastApproachFrame = now;
        return now - approachSince >= TimeSpan.FromMilliseconds(950);
    }

    private void RecordFight(Status state, DateTime now, HealthDrop? drop)
    {
        if (previous is not { Alive: true } before || (now - previousAt).TotalSeconds is not (> 0 and <= 3)
            || state.Seconds - before.Seconds is not (>= 0 and <= 3)) return;
        var start = trail.TryPeek(out var sample) && (now - sample.At).TotalSeconds <= 3 ? sample.State : before;
        fights.Observe(state, before, drop ?? HealthDrop.Between(before.Health, state.Health,
            (now - previousAt).TotalSeconds), start);
    }

    private HealthDrop? MeasureHealthDrop(Status state, DateTime now)
    {
        HealthDrop? strongest = null;
        foreach (var (sample, at) in trail)
        {
            if (state.Seconds - sample.Seconds is not (>= 0 and <= 3)) continue;
            var drop = HealthDrop.Between(sample.Health, state.Health, (now - at).TotalSeconds);
            if (drop is not null && drop.Points > (strongest?.Points ?? 0))
                strongest = drop;
        }
        return strongest;
    }

    private Status WithShopping(Status state)
    {
        bool Recent(int? at) => state.Seconds - at is >= 0 and <= 90;
        return state with { ShoppingPressure = Recent(pressureClock), ShoppingControl = Recent(controlClock),
            ShoppingSilence = Recent(silenceClock), Fights = fights.Recent(state.Seconds) };
    }

    private static bool IsControlled(Status state) =>
        state.Stunned == true || state.Hexed == true || state.Rooted == true;
}

sealed class MatchIdentity
{
    public long Session { get; private set; }
    private bool inSession;
    private bool wasDrafting;
    private string? matchId;
    private int? clock;

    public bool Observe(DraftContext? draft, Status? state, bool ended)
    {
        if (ended)
        {
            inSession = false;
            return false;
        }
        if (draft is null && state is null) return false;

        bool newId = matchId is not null && draft?.MatchId is not null && draft.MatchId != matchId;
        bool newDraft = draft?.Drafting == true && !wasDrafting && clock is > 30;
        bool clearedClock = clock is int old && state?.Seconds is int current && old - (long)current > 30;
        bool changed = !inSession || newId || newDraft || clearedClock;
        if (changed)
        {
            Session++;
            matchId = null;
            clock = null;
            inSession = true;
        }
        matchId = draft?.MatchId ?? matchId;
        clock = state?.Seconds ?? clock;
        wasDrafting = draft?.Drafting == true;
        return changed;
    }
}
