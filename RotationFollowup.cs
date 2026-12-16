namespace DotaCoach;

sealed class RescueTracker
{
    private string? ally;
    private MapUnit[] baseline = [];
    private DateTime since, last;

    public void Reset() { ally = null; baseline = []; }

    public string? Observe(Status state, DateTime now)
    {
        if (state.Seconds is not >= 35 || state.X is null || state.Y is null || state.Health is not >= 50 || state.Alive != true ||
            state.UnderPressure || state.Paused || state.BaseUnderAttack || state.Stunned == true || state.Hexed == true)
        { Reset(); return null; }

        var allies = TeamMap.Allies(state);
        foreach (var friend in allies.OrderBy(a => a.Range(state.X.Value, state.Y.Value)))
        {
            if (TeamMap.Arrival(state, friend).Seconds > 6) continue;
            var enemies = (state.Units ?? []).Where(e => !e.Tower && e.Team != friend.Team && e.Range(friend.X, friend.Y) < 1400).ToArray();
            int friendly = allies.Count(a => a.Range(friend.X, friend.Y) < 1200)
                + (friend.Range(state.X.Value, state.Y.Value) < 850 ? 1 : 0);
            if (enemies.Length < 2 || enemies.Length <= friendly) continue;
            if (friend.Key != ally || now < last || (now - last).TotalSeconds > 3 || (now - since).TotalSeconds > 3.5)
            {
                ally = friend.Key;
                since = last = now;
                baseline = enemies;
                return null;
            }
            last = now;
            var close = enemies.Where(enemy => enemy.Range(friend.X, friend.Y) <= 1050);
            return (now - since).TotalSeconds >= 1.2 && TeamMap.CountApproaching(close, baseline, friend.X, friend.Y) >= 2
                ? ally : null;
        }
        Reset();
        return null;
    }
}

sealed class RotationFollowup
{
    private Rotation? offered;
    private double firstDistance;
    private DateTime start, until;
    private string? reason, pendingReason;
    private DateTime changedAt;
    private double nearest;
    private MapUnit? destination;

    public void Reset() { offered = null; reason = pendingReason = null; }
    public Advice Observe(Status s, Advice advice, DateTime now, Catalog catalog)
    {
        if (s.Alive != true || s.Paused || s.Units is not { Length: > 0 } || s.X is not int x || s.Y is not int y || advice.Urgent)
        { Reset(); return advice; }
        if (offered is { } plan)
        {
            var target = s.Units.FirstOrDefault(u => u.Key == plan.Target);
            var ally = TeamMap.Allies(s).FirstOrDefault(u => u.Key == plan.Ally);
            if (destination is not null) nearest = Math.Min(nearest, destination.Range(x, y));
            bool moving = (now-start).TotalSeconds >= 1.5 && firstDistance-nearest >= 150;
            string? why = target is null ? Loc.T("Target is no longer visible.", "Ціль більше не видна.") :
                ally is null || ally.Range(target.X, target.Y) > 1400 ? Loc.T($"{catalog.Find(plan.Ally)?.Name} is no longer visible near the target.", $"{catalog.Find(plan.Ally)?.Name} більше не видно поруч із ціллю.") :
                s.Units.Count(u => !u.Tower && u.Team == target.Team && u.Range(target.X,target.Y) <= 1600) > plan.NearbyEnemies
                    ? Loc.T("More enemies are now visible near the target.", "Біля цілі стало більше видимих ворогів.") : null;
            if (why != pendingReason)
            {
                pendingReason = why;
                changedAt = now;
            }
            if (why is not null && moving)
            {
                if (now - changedAt >= TimeSpan.FromSeconds(1))
                {
                    reason = why;
                    until = now.AddSeconds(3);
                    offered = null;
                }
            }
            else if (!advice.OffersGank || why is not null)
                offered = null;
        }
        if (reason is not null && now < until)
            return advice with { Action = Loc.T("Re-evaluate gank", "Перевір ганг"), Why = reason, Voice = null, Urgent = false, ActionItem = null, OffersGank = false };
        reason = null;
        if (advice.OffersGank && s.Gank is { } next && (offered?.Target != next.Target || offered.Ally != next.Ally))
        {
            var target = s.Units.FirstOrDefault(u => u.Key == next.Target);
            if (target is not null) { offered = next; destination = target; start = now; firstDistance = nearest = target.Range(x,y); pendingReason = null; }
        }
        return advice;
    }
}

static class ItemBinding
{
    public static Advice Apply(Advice advice, Status state, string[] keys)
    {
        if (advice.ActionItem is null || state.ReadySlots is null) return advice;
        int slot = advice.Voice == "stick" && state.ChargedSlot is int best ? best : Array.IndexOf(state.ReadySlots, advice.ActionItem);
        return slot >= 0 && slot < keys.Length && !string.IsNullOrWhiteSpace(keys[slot])
            ? advice with { Action = $"[{keys[slot]}] {advice.Action}" } : advice;
    }
}
