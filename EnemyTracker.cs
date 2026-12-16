namespace DotaCoach;

record HealthDrop(int From, int To, double Seconds)
{
    public int Points => From - To;

    public static HealthDrop? Between(int? before, int? after, double seconds) =>
        before is >= 1 and <= 100 && after is >= 0 and <= 99 && before > after && seconds is > 0 and <= 3
            ? new(before.Value, after.Value, seconds) : null;
}

record EnemyPressure(string Key, int At, int Encounters, double? Distance = null, HealthDrop? Drop = null);

record EnemySight(MapUnit Unit, int At, int Samples = 1);

sealed class EnemyTracker
{
    private readonly Dictionary<string, (EnemySight Sight, int Count)> sightings = new();
    private readonly HashSet<string> allies = new();
    private readonly Dictionary<string, EnemyPressure> pressure = new();
    private Status? previous;
    private DateTime previousAt;

    public Status Observe(Status state, DateTime now, HealthDrop? measuredDrop = null)
    {
        if (state.Seconds is not >= 0 || state.Side is not ("radiant" or "dire"))
            return state;

        int clock = state.Seconds.Value;
        int ownTeam = state.Side == "radiant" ? 2 : 3;
        var units = state.Units ?? [];
        foreach (var ally in units.Where(u => u.Team == ownTeam && !u.Tower))
        {
            allies.Add(ally.Key);
            sightings.Remove(ally.Key);
            pressure.Remove(ally.Key);
        }
        var enemies = units.Where(u => u.Team == (5 - ownTeam) && !u.Tower && !allies.Contains(u.Key)).ToArray();
        foreach (var enemy in enemies)
        {
            var entry = sightings.GetValueOrDefault(enemy.Key);
            int count = entry.Sight?.At == clock ? entry.Count : entry.Count + 1;
            int samples = entry.Sight is { } last && clock - last.At is >= 0 and <= 2
                ? Math.Min(last.Samples + (clock == last.At ? 0 : 1), 5) : 1;
            sightings[enemy.Key] = (new(enemy, clock, samples), count);
        }

        double dt = (now - previousAt).TotalSeconds;
        if (!state.Paused && previous is { Alive: true, X: int x, Y: int y } before
            && dt is > 0 and <= 3 && clock - before.Seconds is >= 0 and <= 3)
        {
            var drop = measuredDrop ?? HealthDrop.Between(before.Health, state.Health, dt);
            if (state.Alive == false || drop is { Points: >= 15, To: <= 70 }
                || state.LossPerSecond >= 16 && state.Health <= 60)
                RememberEncounter(before, state, enemies, ownTeam, clock, x, y, drop);
        }
        previous = state.Paused ? null : state;
        previousAt = now;
        return state with
        {
            SeenEnemies = sightings.Where(x => x.Value.Count >= 2).OrderByDescending(x => x.Value.Count)
                .ThenBy(x => x.Key).Take(5).Select(x => x.Key).ToArray(),
            EnemySightings = sightings.Values.Where(x => clock - x.Sight.At is >= 0 and <= 30)
                .OrderByDescending(x => x.Sight.At).Select(x => x.Sight).Take(5).ToArray(),
            EnemyPressure = pressure.Values.Where(x => clock - x.At <= 360).ToArray()
        };
    }

    private void RememberEncounter(Status before, Status state, MapUnit[] enemies, int ownTeam,
        int clock, int x, int y, HealthDrop? drop)
    {
        // Keep the last live location when the death frame omits the enemy marker.
        var nearby = CloseEnemies(before.Units ?? [], x, y, 5 - ownTeam)
            .Concat(CloseEnemies(enemies, state.X ?? x, state.Y ?? y, 5 - ownTeam))
            .GroupBy(enemy => enemy.Key);
        foreach (var encounter in nearby)
        {
            var key = encounter.Key;
            if (allies.Contains(key)) continue;
            var prior = pressure.GetValueOrDefault(key);
            var distance = encounter.Min(enemy => enemy.Distance);
            if (prior is not null && clock - prior.At < 18)
            {
                if (clock - prior.At <= 3 && drop is not null && drop.Points > (prior.Drop?.Points ?? 0))
                    pressure[key] = prior with { Distance = distance, Drop = drop };
                continue;
            }

            int count = prior is not null && clock - prior.At <= 360 ? prior.Encounters + 1 : 1;
            pressure[key] = new(key, clock, count, distance, drop);
        }
    }

    private static IEnumerable<(string Key, double Distance)> CloseEnemies(MapUnit[] units, int x, int y, int team) =>
        units.Where(u => u.Team == team && !u.Tower).Select(u => (u.Key, Distance: u.Range(x, y)))
            .Where(enemy => enemy.Distance <= 700);

    public void Reset()
    {
        sightings.Clear();
        allies.Clear();
        pressure.Clear();
        previous = null;
    }
}
