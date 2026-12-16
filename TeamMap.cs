using System.Text.Json;

namespace DotaCoach;

record MapUnit(string Key, int Team, int X, int Y, bool Tower = false)
{
    public double Range(int x, int y) => Math.Sqrt(Math.Pow(X - x, 2) + Math.Pow(Y - y, 2));
}

record Rotation(string Target, string Ally, string Area, int NearbyAllies, int NearbyEnemies, string Route = "on foot");

static class TeamMap
{
    public static MapUnit[] Read(JsonElement map)
    {
        if (map.ValueKind != JsonValueKind.Object) return [];
        var units = new List<MapUnit>();
        foreach (var obj in map.EnumerateObject())
        {
            var node = obj.Value;
            var key = node.Str("unitname");
            var tower = key?.StartsWith("npc_dota_goodguys_tower") == true || key?.StartsWith("npc_dota_badguys_tower") == true;
            if (key is null || (!tower && !key.StartsWith("npc_dota_hero_", StringComparison.Ordinal))) continue;
            var team = node.Num("team") ?? (int.TryParse(node.Str("team"), out var t) ? t : 0);
            if (team is not (2 or 3) || node.Num("xpos") is not int x || node.Num("ypos") is not int y
                || Math.Abs((long)x) > 16000 || Math.Abs((long)y) > 16000) continue;
            units.Add(new(key, team, x, y, tower));
        }
        // Multiple markers for one hero can be illusions or clones. Do not count them as extra players.
        return units.GroupBy(u => (u.Team, u.Key)).Where(g => g.Count() == 1).Select(g => g.First()).ToArray();
    }

    public static string Area(Status state, MapUnit unit)
    {
        var area = MatchIntel.Area(state with { X = unit.X, Y = unit.Y });
        if (area == MatchIntel.AreaMid) return Loc.T("mid", "мід");
        if (area == MatchIntel.AreaOwnBase) return Loc.T("our base", "наша база");
        if (area == MatchIntel.AreaEnemyBase) return Loc.T("enemy base", "їхня база");
        if (area == MatchIntel.AreaSafelane || area == MatchIntel.AreaOfflane)
            return unit.Y > unit.X ? Loc.T("top", "верх") : Loc.T("bot", "низ");
        return Loc.T("between lanes", "між лініями");
    }

    public static MapUnit[] Allies(Status state)
    {
        int team = state.Side switch { "radiant" => 2, "dire" => 3, _ => 0 };
        return (state.Units ?? []).Where(u => !u.Tower && u.Team == team && u.Key != state.Hero).ToArray();
    }

    public static int CountApproaching(IEnumerable<MapUnit> current, IReadOnlyList<MapUnit> before, int x, int y)
    {
        return current.Count(unit => before.Any(prior => prior.Key == unit.Key && prior.Team == unit.Team
            && prior.Range(x, y) - unit.Range(x, y) >= 160 && prior.Range(unit.X, unit.Y) <= 1400));
    }

    public static string AllySituation(Status state, MapUnit ally)
    {
        var visible = (state.Units ?? []).Where(u => !u.Tower && u.Team != ally.Team && u.Range(ally.X, ally.Y) <= 1400).ToArray();
        if (visible.Length == 0) return Loc.T("no enemies visible nearby", "ворогів поруч не видно");
        int friends = Allies(state).Count(u => u.Range(ally.X, ally.Y) <= 1400);
        if (state.Alive == true && state.X is int x && state.Y is int y && ally.Range(x, y) <= 1400) friends++;
        return friends < visible.Length
            ? Loc.T($"outnumbered, {friends} vs {visible.Length} visible", $"у меншості, {friends} проти {visible.Length} видимих")
            : Loc.T($"enemies nearby: {visible.Length}", $"ворогів поруч: {visible.Length}");
    }

    public static (double Seconds, string Route) Arrival(Status s, MapUnit target)
    {
        if (s.X is not int x || s.Y is not int y) return (double.PositiveInfinity, "");
        double distance = Math.Max(1, target.Range(x,y));
        double heading = ((target.X-x)*s.Vx + (target.Y-y)*s.Vy) / distance;
        double speed = Math.Clamp(s.WalkSpeed, 220, 550);
        double detour = (x > y) != (target.X > target.Y) ? 1.4 : 1.18;
        double seconds = distance * detour / speed + (heading < -80 ? 1 : 0);
        string route = Loc.T("on foot", "пішки");
        if (s.ReadySpells?.Any(a => a is "antimage_blink" or "queenofpain_blink") == true || s.ReadyItems?.Contains("blink") == true)
        { seconds = Math.Max(1, seconds - Math.Min(750,distance)/speed); route = Loc.T("with blink", "з блінком"); }
        if (s.TeleportReady && s.Muted != true && s.Rooted != true)
            foreach (var tower in (s.Units ?? []).Where(u => u.Tower && u.Team == (s.Side == "radiant" ? 2 : 3)))
            {
                double fromTower = tower.Range(target.X,target.Y);
                if (fromTower < 700 || fromTower > 1800) continue;
                double travel = 5 + fromTower * 1.25 / speed;
                if (travel < seconds) { seconds = travel; route = Loc.T("via TP to tower", "через ТП до вежі"); }
            }
        return (seconds, route);
    }

    public static Rotation? Find(Status s)
    {
        if (s.Side is not ("radiant" or "dire") || s.X is not int x || s.Y is not int y ||
            s.Alive != true || s.Paused || s.Seconds is not >= 90 || s.Health is not >= 58 ||
            (s.MaxMana != 0 && s.Mana is not >= 27) || s.UnderPressure || s.RecentControls >= 2 ||
            s.Stunned == true || s.Hexed == true || s.Rooted == true || s.Silenced == true || s.BaseUnderAttack) return null;
        var allies = Allies(s);
        int enemyTeam = s.Side == "radiant" ? 3 : 2;
        var opponents = (s.Units ?? []).Where(u => u.Team == enemyTeam).ToArray();
        foreach (var target in opponents.Where(u => !u.Tower).OrderBy(u => u.Range(x, y)))
        {
            var arrival = Arrival(s,target);
            if (target.Range(x, y) < 650 || arrival.Seconds > 10 || Area(s, target) == Loc.T("enemy base", "їхня база") ||
                opponents.Any(u => u.Tower && u.Range(target.X, target.Y) <= 950)) continue;
            var nearby = allies.Where(a => a.Range(target.X, target.Y) <= 1200).OrderBy(a => a.Range(target.X,target.Y)).ToArray();
            int enemies = opponents.Count(e => !e.Tower && e.Range(target.X, target.Y) <= 1600);
            bool enemyMissing = (s.EnemySightings ?? []).Any(sight => sight.Samples >= 2 && s.Seconds - sight.At is >= 2 and <= 16
                && sight.Unit.Range(target.X, target.Y) <= 1700 && opponents.All(unit => unit.Key != sight.Unit.Key));
            if (nearby.Length > 0 && !enemyMissing && nearby.Length + 1 > enemies)
                return new(target.Key, nearby[0].Key, Area(s, target), nearby.Length, enemies, arrival.Route);
        }
        return null;
    }
}

sealed class RotationTracker
{
    private Rotation? pending;
    private DateTime first, last;

    public Rotation? Observe(Rotation? candidate, DateTime now)
    {
        if (candidate is null || pending != candidate || now - last > TimeSpan.FromSeconds(3) || now < last)
            first = now;
        pending = candidate;
        last = now;
        return now - first >= TimeSpan.FromMilliseconds(1500) ? candidate : null;
    }
}
