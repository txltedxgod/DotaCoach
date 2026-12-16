namespace DotaCoach;

enum OpeningLane { Auto, Safe, Mid, Off }

record OpeningContext(int[] Enemies, int[] NamedEnemies, OpeningLane Lane = OpeningLane.Auto);
record OpeningPlan(string Heading, string Position, Purchase? Buy);

sealed partial class Coach
{
    private static readonly HashSet<string> FrequentLaneSpells =
    [
        "bristleback", "skywrath_mage", "zuus", "lina", "queenofpain",
        "batrider", "viper", "jakiro", "death_prophet", "undying", "venomancer"
    ];

    private OpeningPlan? Opening(Hero hero, Status state, Position role, OpeningContext context)
    {
        var lane = context.Lane != OpeningLane.Auto ? context.Lane : role switch
        {
            Position.Mid => OpeningLane.Mid,
            Position.Offlane => OpeningLane.Off,
            Position.Support when state.Seconds >= 20 && MatchIntel.Area(state) == MatchIntel.AreaOfflane
                && TeamMap.Allies(state).Any(ally => LaneAt(state, ally) == OpeningLane.Off) => OpeningLane.Off,
            _ => OpeningLane.Safe
        };
        var laneName = lane switch
        {
            OpeningLane.Mid => Loc.T("Mid", "Мід"),
            OpeningLane.Safe when state.Side == "radiant" => Loc.T("Bot · safelane", "Низ · легка"),
            OpeningLane.Safe when state.Side == "dire" => Loc.T("Top · safelane", "Верх · легка"),
            OpeningLane.Off when state.Side == "radiant" => Loc.T("Top · offlane", "Верх · складна"),
            OpeningLane.Off when state.Side == "dire" => Loc.T("Bot · offlane", "Низ · складна"),
            OpeningLane.Safe => Loc.T("Safelane", "Легка лінія"),
            _ => Loc.T("Offlane", "Складна лінія")
        };
        var seen = VisibleLaneEnemies(state, lane);
        var named = context.NamedEnemies.Where(id => id != hero.Id).Select(catalog.Find).OfType<Hero>().Take(2).ToArray();
        var expectedRole = lane switch
        {
            OpeningLane.Mid => Position.Mid,
            OpeningLane.Safe => Position.Offlane,
            _ => Position.Carry
        };
        var predicted = context.Enemies.Where(id => id != hero.Id).Select(catalog.Find).OfType<Hero>()
            .Where(enemy => MatchIntel.FitsRole(enemy, expectedRole, DefaultRole(enemy)))
            .OrderByDescending(enemy => DefaultRole(enemy) == expectedRole).Take(1).ToArray();
        var opponents = seen.Length > 0 ? seen : named.Length > 0 ? named : predicted;
        var label = seen.Length > 0 ? Loc.T("in lane", "на лінії") : named.Length > 0 ? Loc.T("from your mark", "за твоєю позначкою") : Loc.T("likely", "імовірно");
        var heading = opponents.Length == 0 ? laneName : $"{laneName} · {label} {string.Join(" + ", opponents.Select(enemy => enemy.Name))}";
        var names = opponents.Select(enemy => enemy.Key["npc_dota_hero_".Length..]).ToHashSet();
        var profiles = opponents.Select(catalog.Matchup).ToArray();
        bool physical = profiles.Any(profile => profile.Threats.FirstOrDefault() == Threat.Physical);
        bool physicalGapCloser = profiles.Any(profile => profile.Threats.FirstOrDefault() == Threat.Physical
            && profile.Threats.Contains(Threat.Mobility));
        bool spellSpam = names.Overlaps(FrequentLaneSpells);
        bool control = opponents.Any(enemy => catalog.Matchup(enemy).Threats.FirstOrDefault() is Threat.Control or Threat.Piercing or Threat.TargetLock);

        string basicPosition = role == Position.Support
            ? Loc.T("Take a side angle near trees on your side of the wave. Keep your core in save range.", "Займи бічний кут біля дерев на своєму боці хвилі. Тримай кора в радіусі сейву.")
            : lane == OpeningLane.Mid ? Loc.T("Hold your high ground. Step down to the river for last hits when safe.", "Тримай свій хайграунд. На річку спускайся по добивання, коли вихід безпечний.")
            : Loc.T("Keep the wave near your T1. Step up to creeps for last hits with a short path back.", "Тримай хвилю біля своєї Т1. Підходь до кріпів на добивання з коротким шляхом назад.");
        string position = names switch
        {
            _ when names.Contains("pudge") => Loc.T("Stand behind your creeps on the tower side. Stay clear of trees where Pudge can Hook.", "Стій за своїми кріпами з боку вежі. Відходь від дерев, з яких Pudge може дати Hook."),
            _ when names.Contains("axe") => Loc.T("Stand to the side of the wave and back off when Axe steps into creeps to avoid Counter Helix.", "Стій збоку від хвилі й відходь, коли Axe входить у кріпів: так рідше зачепить Counter Helix."),
            _ when physicalGapCloser => Loc.T("Stay on your tower side within ally help range. Save control for enemy gap-close.", "Тримайся з боку своєї вежі в радіусі допомоги союзника. Залиш контроль на зближення суперника."),
            _ when names.Overlaps(["lina", "jakiro", "zuus"]) =>
                Loc.T("Stand to the side of your wave so the enemy can't hit both you and creeps with one nuke.", "Стій збоку від своєї хвилі. Так супернику складніше зачепити тебе й кріпів одним прокастом."),
            _ when names.Contains("mirana") =>
                Loc.T("Stand behind your creeps on the tower side so they intercept Sacred Arrow.", "Стій за своїми кріпами з боку вежі, щоб вони перехопили Sacred Arrow."),
            _ when names.Contains("clockwerk") =>
                Loc.T("Stay closer to the wave and keep a path to tower. Alone in trees Clockwerk can trap you.", "Тримайся ближче до хвилі й залиш вихід до вежі. Наодинці між деревами Clockwerk простіше тебе відрізати."),
            _ when control => Loc.T("Stand on your side of the wave near an ally. Step up after the enemy spends control.", "Стій на своєму боці хвилі поруч із союзником. Підходь після того, як суперник витратить контроль."),
            _ => basicPosition
        };
        if (state.Seconds < 0 && opponents.Length == 0)
            position += Loc.T(" Verify actual lane matchups once creeps meet.", " Звір фактичні пари після виходу кріпів.");
        var change = LaneSituation(state, lane, role);
        if (state.Seconds > 180 && change is null) return null;
        if (change is not null) position = change;
        bool shopping = state.Seconds <= 45 || state.Seconds <= 80 && state.Level is null or <= 1
            && state.LastHits is null or <= 2 && state.Items.Length <= 1;
        var buy = shopping ? StartingItems(hero, state, role, physical, spellSpam, lane == OpeningLane.Mid) : null;
        return new(heading, position, buy);
    }

    private string? LaneSituation(Status state, OpeningLane lane, Position role)
    {
        if (state.Seconds is not >= 35 || state.Paused || state.Alive != true || !state.MapFeed || state.Units is null
            || state.Side is not ("radiant" or "dire") || state.X is not int x || state.Y is not int y) return null;

        int team = state.Side == "radiant" ? 2 : 3;
        if (LaneAt(state, new(state.Hero, team, x, y)) != lane) return null;
        var nearby = state.Units.Where(unit => !unit.Tower && unit.Key != state.Hero && unit.Range(x, y) <= 1350).ToArray();
        int enemies = nearby.Count(unit => unit.Team != team);
        int allies = nearby.Count(unit => unit.Team == team);
        bool laneData = state.Units.Any(unit => unit.Team == team && unit.Range(x, y) <= 2200);
        var missing = laneData ? (state.EnemySightings ?? []).FirstOrDefault(sight => sight.Samples >= 2
            && state.Seconds - sight.At is >= 5 and <= 20 && LaneAt(state, sight.Unit) == lane && sight.Unit.Range(x, y) <= 1550
            && !state.Units.Any(unit => unit.Team == sight.Unit.Team && unit.Key == sight.Unit.Key)) : null;
        if (missing is not null && catalog.Find(missing.Unit.Key) is Hero opponent)
            return Loc.T($"{opponent.Name} was recently seen in lane and is now missing. Check jungle approaches.", $"{opponent.Name} нещодавно був помічений на лінії. Зараз його не видно. Перевір підходи з боку лісу.");
        if (allies == 0 && (enemies >= 2 || enemies == 1 && state.UnderPressure))
            return Loc.T("You have no visible ally nearby. Pull the wave closer to your T1 and don't overextend.", "Ти без видимого союзника поруч. Прийми хвилю ближче до своєї Т1 і не заходь за кріпів.");
        if (allies >= 1 && enemies == 1 && state.Health >= 65 && !state.UnderPressure && !state.Incoming)
            return role == Position.Support
                ? Loc.T("Ally nearby and one visible enemy. Cover your core from the flank if safe.", "Поруч союзник і один видимий ворог. Прикрий кора з флангу, якщо обстановка дозволяє.")
                : Loc.T("Two against one visible. You can hold the edge of the wave with an escape path to tower.", "Удвох проти одного видимого. Можна зайняти край хвилі, зберігаючи шлях відходу до вежі.");
        return null;
    }

    private Hero[] VisibleLaneEnemies(Status state, OpeningLane lane)
    {
        if (state.Seconds is not >= 15 || state.Side is not ("radiant" or "dire")) return [];
        int enemyTeam = state.Side == "radiant" ? 3 : 2;
        return (state.Units ?? []).Where(unit => !unit.Tower && unit.Team == enemyTeam && unit.Key != state.Hero
                && LaneAt(state, unit) == lane)
            .Select(unit => catalog.Find(unit.Key)).OfType<Hero>().Distinct().Take(lane == OpeningLane.Mid ? 1 : 2).ToArray();
    }

    private static OpeningLane LaneAt(Status state, MapUnit unit)
    {
        var area = MatchIntel.Area(state with { X = unit.X, Y = unit.Y });
        if (area == MatchIntel.AreaMid) return OpeningLane.Mid;
        if (area == MatchIntel.AreaSafelane) return OpeningLane.Safe;
        if (area == MatchIntel.AreaOfflane) return OpeningLane.Off;
        return OpeningLane.Auto;
    }

    private Purchase StartingItems(Hero hero, Status state, Position role, bool physical, bool spellSpam, bool mid)
    {
        bool estimate = state.Gold is null || state.Seconds < 0 && state.Gold == 0 && state.Items.Length == 0;
        int budget = estimate ? 600 : Math.Max(0, state.Gold.GetValueOrDefault());
        var owned = state.Items.GroupBy(key => key).ToDictionary(group => group.Key, group => group.Count());
        bool support = role == Position.Support && !mid;
        bool medusa = hero.Key == "npc_dota_hero_medusa";
        bool bottle = mid && hero.Key is "npc_dota_hero_storm_spirit" or "npc_dota_hero_queenofpain"
            or "npc_dota_hero_puck" or "npc_dota_hero_ember_spirit" or "npc_dota_hero_void_spirit";
        string stat = hero.PrimaryAttribute switch
        {
            0 => "gauntlets", 1 => "slippers", 2 => "mantle", _ => "circlet"
        };
        var candidates = new List<string> { medusa ? "enchanted_mango" : "tango" };
        if (spellSpam && !owned.ContainsKey("magic_wand")) candidates.Add("magic_stick");
        if (physical && !spellSpam && !owned.ContainsKey("phase_boots")) candidates.Add("ring_of_protection");

        if (support)
        {
            if (state.Vision is not { Observers: > 0 }) candidates.Add("ward_observer");
            candidates.AddRange(["blood_grenade", "branches", "branches"]);
            if (physical && !spellSpam) candidates.Add("flask");
        }
        else
        {
            if (!hero.Ranged) candidates.Add("quelling_blade");
            if (mid) candidates.Add("faerie_fire");
            if (!bottle) candidates.Add(stat);
            candidates.AddRange(["branches", "branches"]);
        }

        int reserve = bottle && !physical && !spellSpam && budget >= 450 && !owned.ContainsKey("bottle") ? 150 : 0;
        var picks = new List<string>();
        int remaining = budget;
        int freeSlots = Math.Max(0, 6 - state.OccupiedSlots.GetValueOrDefault(state.Items.Length));
        foreach (var key in candidates)
        {
            int existing = owned.GetValueOrDefault(key);
            if (existing > 0)
            {
                owned[key] = existing - 1;
                continue;
            }
            if (picks.Count >= freeSlots) break;
            int cost = catalog.Data.Items[key].Cost;
            if (cost > remaining - reserve) continue;
            picks.Add(key);
            remaining -= cost;
        }

        string detail = picks.Count == 0
            ? Loc.T("Nothing left to buy from the starting pack right now.", "Зараз докуповувати з набору нічого.")
            : string.Join(" · ", picks.GroupBy(key => key).Select(group =>
                catalog.Data.Items[group.Key].Name + (group.Count() > 1 ? $" ×{group.Count()}" : "")));
        string purpose = picks.Contains("magic_stick") ? Loc.T("Stick gains charges when enemies cast spells nearby.", "Stick набирає заряди, коли суперники часто використовують здібності поруч.")
            : picks.Contains("ring_of_protection") ? Loc.T("Ring softens physical harass in early trades.", "Кільце пом'якшить фізичний харас у перших розмінах.")
            : reserve > 0 ? Loc.T($"Save {remaining} gold for an early Bottle.", $"Залиш {remaining} золота на ранній Bottle.")
            : support ? Loc.T("Coordinate Observer with your partner and keep regen for early trades.", "Узгодь Observer із напарником і залиш реген на перші розміни.")
            : medusa ? Loc.T("Mango restores mana for Mana Shield.", "Манго відновить ману для Mana Shield.")
            : Loc.T("Regen keeps you in lane and cheap stats help with early last hits.", "Реген допоможе лишитися на лінії, а дешеві стати полегшать перші добивання.");
        string price = estimate ? Loc.T($"{budget - remaining} of {budget}g · budget est.", $"{budget - remaining} з {budget} зол. · приклад бюджету") : Loc.T($"{budget - remaining} of {budget}g", $"{budget - remaining} з {budget} зол.");
        return new(Loc.T("Starting items", "Стартовий закуп"), detail, purpose, price, Purpose: purpose, StarterItems: picks.ToArray());
    }
}
