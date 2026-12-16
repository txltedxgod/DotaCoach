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
            Position.Support when state.Seconds >= 20 && MatchIntel.Area(state) == "сложная линия"
                && TeamMap.Allies(state).Any(ally => LaneAt(state, ally) == OpeningLane.Off) => OpeningLane.Off,
            _ => OpeningLane.Safe
        };
        var laneName = lane switch
        {
            OpeningLane.Mid => "Мид",
            OpeningLane.Safe when state.Side == "radiant" => "Низ · лёгкая",
            OpeningLane.Safe when state.Side == "dire" => "Верх · лёгкая",
            OpeningLane.Off when state.Side == "radiant" => "Верх · сложная",
            OpeningLane.Off when state.Side == "dire" => "Низ · сложная",
            OpeningLane.Safe => "Лёгкая линия",
            _ => "Сложная линия"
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
        var label = seen.Length > 0 ? "на линии" : named.Length > 0 ? "по твоей отметке" : "вероятно";
        var heading = opponents.Length == 0 ? laneName : $"{laneName} · {label} {string.Join(" + ", opponents.Select(enemy => enemy.Name))}";
        var names = opponents.Select(enemy => enemy.Key["npc_dota_hero_".Length..]).ToHashSet();
        var profiles = opponents.Select(catalog.Matchup).ToArray();
        bool physical = profiles.Any(profile => profile.Threats.FirstOrDefault() == Threat.Physical);
        bool physicalGapCloser = profiles.Any(profile => profile.Threats.FirstOrDefault() == Threat.Physical
            && profile.Threats.Contains(Threat.Mobility));
        bool spellSpam = names.Overlaps(FrequentLaneSpells);
        bool control = opponents.Any(enemy => catalog.Matchup(enemy).Threats.FirstOrDefault() is Threat.Control or Threat.Piercing or Threat.TargetLock);

        string basicPosition = role == Position.Support
            ? "Займи боковой угол у деревьев на своей стороне волны. Держи кора в радиусе сейва."
            : lane == OpeningLane.Mid ? "Держи свой хайграунд. На реку спускайся за добиванием, когда выход безопасен."
            : "Держи волну у своей Т1. Подходи к крипам на добивание с коротким путём назад.";
        string position = names switch
        {
            _ when names.Contains("pudge") => "Стой за своими крипами на стороне башни. Отходи от деревьев, из которых Pudge может дать Hook.",
            _ when names.Contains("axe") => "Стой сбоку от волны и отходи, когда Axe входит в крипов: так реже заденет Counter Helix.",
            _ when physicalGapCloser => "Держись со стороны своей башни в радиусе помощи союзника. Оставь контроль на сближение соперника.",
            _ when names.Overlaps(["lina", "jakiro", "zuus"]) =>
                "Стой сбоку от своей волны. Так сопернику сложнее задеть тебя и крипов одним прокастом.",
            _ when names.Contains("mirana") =>
                "Стой за своими крипами со стороны башни, чтобы они перехватили Sacred Arrow.",
            _ when names.Contains("clockwerk") =>
                "Держись ближе к волне и оставь выход к башне. В одиночку между деревьями Clockwerk проще тебя отрезать.",
            _ when control => "Стой на своей стороне волны рядом с союзником. Подходи после того, как соперник потратит контроль.",
            _ => basicPosition
        };
        if (state.Seconds < 0 && opponents.Length == 0)
            position += " Сверь фактические пары после выхода крипов.";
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
            return $"{opponent.Name} недавно был виден на линии. Сейчас его не видно. Проверь подходы со стороны леса.";
        if (allies == 0 && (enemies >= 2 || enemies == 1 && state.UnderPressure))
            return "Ты без видимого союзника рядом. Прими волну ближе к своей Т1 и не заходи за крипов.";
        if (allies >= 1 && enemies == 1 && state.Health >= 65 && !state.UnderPressure && !state.Incoming)
            return role == Position.Support
                ? "Рядом союзник и один видимый враг. Прикрой кора с фланга, если обстановка позволяет."
                : "Вдвоём против одного видимого. Можно занять край волны, сохраняя путь отхода к башне.";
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

    private static OpeningLane LaneAt(Status state, MapUnit unit) =>
        MatchIntel.Area(state with { X = unit.X, Y = unit.Y }) switch
        {
            "центр" => OpeningLane.Mid,
            "лёгкая линия" => OpeningLane.Safe,
            "сложная линия" => OpeningLane.Off,
            _ => OpeningLane.Auto
        };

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
            ? "Сейчас докупать из набора нечего."
            : string.Join(" · ", picks.GroupBy(key => key).Select(group =>
                catalog.Data.Items[group.Key].Name + (group.Count() > 1 ? $" ×{group.Count()}" : "")));
        string purpose = picks.Contains("magic_stick") ? "Stick набирает заряды, когда соперники часто используют способности рядом."
            : picks.Contains("ring_of_protection") ? "Кольцо смягчит физический харасс в первых разменах."
            : reserve > 0 ? $"Оставь {remaining} золота на ранний Bottle."
            : support ? "Согласуй Observer с напарником и оставь реген на первые размены."
            : medusa ? "Манго восстановит ману для Mana Shield."
            : "Реген поможет остаться на линии, а дешёвые статы облегчат первые добивания.";
        string price = estimate ? $"{budget - remaining} из {budget} зол. · пример бюджета" : $"{budget - remaining} из {budget} зол.";
        return new("Стартовый закуп", detail, purpose, price, Purpose: purpose, StarterItems: picks.ToArray());
    }
}
