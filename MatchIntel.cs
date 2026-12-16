namespace DotaCoach;

record Situation(Position Role, string RoleEvidence, string? Area, Threat Priority, string ThreatEvidence,
    Hero? Focus = null, MatchupSignal[]? Matchups = null);
record CounterPick(Hero Hero, string Reason, int Score, string Fit = "");
record DraftRecommendation(string Hero, string Reason, int Score, string Evidence);

sealed class MatchIntel(Catalog catalog, Coach coach)
{
    public static string AreaOwnBase => Loc.T("our base", "наша база");
    public static string AreaEnemyBase => Loc.T("enemy base", "їхня база");
    public static string AreaMid => Loc.T("mid", "мід");
    public static string AreaOfflane => Loc.T("offlane", "складна лінія");
    public static string AreaSafelane => Loc.T("safelane", "легка лінія");

    private readonly RoleTracker roles = new();
    private static readonly (Threat Threat, string Heroes, string En, string Uk)[] CounterRules =
    [
        (Threat.Illusions, "earthshaker sand_king ember_spirit sven axe jakiro leshrac",
            "AoE damage and clearing illusions or summoned units",
            "масова шкода й зачистка ілюзій або прикликаних юнітів"),
        (Threat.Healing, "ancient_apparition doom_bringer venomancer",
            "healing reduction or fast rush into anti-heal",
            "обмеження відновлення або швидкий вихід у предмет проти лікування"),
        (Threat.Invisible, "slardar bounty_hunter zuus",
            "ability to reveal hidden targets or maintain pursuit",
            "здатність розкривати приховані цілі або продовжувати переслідування"),
        (Threat.Silence, "abaddon oracle legion_commander omniknight",
            "save or dispel for an ally when positioned outside control range",
            "сейв або розвіювання для союзника, якщо сам стоїш поза зоною контролю"),
        (Threat.Evasion, "axe lion leshrac zuus lina",
            "spell damage and control that ignore attack accuracy",
            "шкода й контроль заклинаннями, що не залежать від влучності звичайних атак"),
        (Threat.Physical, "winter_wyvern pugna omniknight razor axe",
            "answer to right-click focus",
            "відповідь на фокус звичайними атаками"),
        (Threat.Magic, "antimage oracle pugna rubick abaddon",
            "save, magic resistance, or punishing a caster's combo",
            "сейв, опір магії або можливість покарати кастера за прокаст"),
        (Threat.Mobility, "puck disruptor bloodseeker silencer lion doom_bringer",
            "control or silence that stops the target from escaping with spells",
            "контроль або сайленс, що заважає цілі втекти здібністю"),
        (Threat.Control, "abaddon oracle dazzle vengefulspirit rubick",
            "backline answer to enemy initiation",
            "відповідь на ініціацію з другої лінії"),
        (Threat.Piercing, "vengefulspirit rubick winter_wyvern",
            "save or interrupt from outside the area",
            "сейв або переривання з-за меж зони"),
        (Threat.TargetLock, "vengefulspirit dazzle oracle shadow_demon",
            "backline ally save",
            "сейв союзника з другої лінії"),
        (Threat.Leash, "abaddon oracle dazzle",
            "can cover an ally while their movement is leashed",
            "може прикрити союзника, поки його рух обмежено"),
        (Threat.MagicAttacks, "oracle abaddon pugna",
            "can protect an ally from magic attack focus",
            "може прикрити союзника від фокуса магічними атаками"),
        (Threat.ManaShield, "antimage",
            "mana burn against Mana Shield",
            "випалювання мани проти Mana Shield")
    ];

    public Situation Analyze(Hero hero, Status state, Position selected, Threat overrideThreat, int[] enemies,
        long? session = null, int[]? namedEnemies = null, DeathCause? cause = null)
    {
        var area = Area(state);
        var baseline = coach.DefaultRole(hero);
        var role = session is long id
            ? roles.Observe(id, hero.Key, state.Alive == true ? state.Seconds : null, baseline, InferRole(hero, state, area))
            : baseline;
        if (selected != Position.Auto) role = selected;
        var recent = (state.EnemyPressure ?? []).Where(x => state.Seconds - x.At is >= 0 and <= 150).ToDictionary(x => x.Key);
        var observed = (state.SeenEnemies ?? []).Concat(recent.Keys).Select(catalog.Find).OfType<Hero>();
        var candidates = enemies.Concat(namedEnemies ?? []).Concat(observed.Select(enemy => enemy.Id))
            .Where(id => id != hero.Id).Distinct().Select(catalog.Find).OfType<Hero>().ToArray();
        var signals = candidates.SelectMany(enemy => catalog.Matchup(enemy).Threats.Select((kind, index) =>
        {
            bool named = namedEnemies?.Contains(enemy.Id) == true;
            bool pressured = recent.TryGetValue(enemy.Key, out var risk);
            int weight = 8 - index * 2 + (named ? 16 : 0);
            if (pressured)
            {
                weight += state.Seconds - risk!.At <= 90 ? Math.Min(3, risk.Encounters) * 4 : 2;
                if (state.Seconds - risk.At <= 45)
                    weight += risk.Distance switch { <= 250 => 3, <= 450 => 2, <= 700 => 1, _ => 0 };
                if (kind == Threat.Silence && (state.Silenced == true || state.ShoppingSilence)) weight += 7;
                if (kind is Threat.Control or Threat.Piercing && (state.ShoppingControl || state.Stunned == true || state.Hexed == true)) weight += 5;
                if (kind is Threat.Evasion or Threat.Healing or Threat.Mobility or Threat.Invisible) weight -= 2;
            }
            return new MatchupSignal(enemy, kind, weight, pressured, named);
        })).ToArray();
        var counts = signals.GroupBy(signal => signal.Threat).ToDictionary(group => group.Key, group => group.Count());
        var ranked = signals.Select(signal => signal with { Weight = signal.Weight + Math.Min(3, counts[signal.Threat] - 1) * 2 })
            .OrderByDescending(signal => signal.Selected).ThenByDescending(signal => signal.Weight)
            .ThenBy(signal => signal.Hero.Id).ToArray();
        var primary = ranked.FirstOrDefault(signal => cause is null || cause.Value.Matches(signal.Threat));
        bool usesProfiles = cause is not null || overrideThreat == Threat.Auto;
        var chosen = usesProfiles ? primary?.Threat ?? cause?.DefaultThreat() ?? Threat.Auto : overrideThreat;
        var focus = usesProfiles ? primary?.Hero : null;
        var evidence = cause is DeathCause feedback
            ? Loc.T($"Your call: {feedback.Label()}", $"Твоя оцінка: {feedback.Label()}")
                + (focus is null ? "" : Loc.T($" · possible threat from {focus.Name}", $" · можлива загроза від {focus.Name}"))
            : overrideThreat != Threat.Auto
                ? Loc.T("Threat selected manually", "Загрозу обрано вручну")
            : focus is not null
                ? $"{focus.Name} · {(primary!.Selected ? Loc.T("target selected manually", "ціль вказано вручну") : primary.UnderPressure ? Loc.T("nearby during recent health loss", "поруч під час недавньої втрати здоров'я") : EnemyMatchups.Label(chosen))}"
                : candidates.Length == 0 ? Loc.T("Waiting for picks or visible enemies", "Очікую піки або видимих суперників") : Loc.T("No clear lineup threat yet", "Загроза за складом поки не виділяється");
        var evidenceRole = selected != Position.Auto ? Loc.T("manual role", "роль вручну")
            : role != baseline ? Loc.T("role inferred from lane patterns", "роль за стійкими ознаками на лінії") : Loc.T("hero default role", "роль за героєм");
        return new(role, evidenceRole, area, chosen, evidence, focus, usesProfiles ? ranked : null);
    }

    private static readonly (Position Role, string Heroes)[] FirstPicks =
    [
        (Position.Carry, "juggernaut skeleton_king sven"),
        (Position.Mid, "dragon_knight lina queenofpain"),
        (Position.Offlane, "centaur axe tidehunter"),
        (Position.Support, "jakiro lion crystal_maiden")
    ];

    public bool FitsRole(Hero hero, Position role) => FitsRole(hero, role, coach.DefaultRole(hero));

    internal static bool FitsRole(Hero hero, Position role, Position natural)
    {
        if (role == Position.Auto || natural == role) return true;
        if (FirstPicks.Any(pool => pool.Role == role && HasHero(pool.Heroes, hero))) return true;
        bool Has(string capability) => hero.Roles.Contains(capability);
        return role switch
        {
            Position.Support => Has("Support"),
            Position.Offlane => !Has("Support") && (Has("Initiator") || Has("Durable")),
            Position.Mid => !Has("Support") && Has("Nuker") && (Has("Escape") || Has("Carry")),
            Position.Carry => Has("Carry") && !Has("Support"),
            _ => false
        };
    }

    public CounterPick[] Suggest(DraftContext draft, Position requested)
    {
        var threats = Threats(draft.Enemies);
        var occupied = draft.Allies.Concat(draft.Enemies).Concat(draft.Bans).ToHashSet();
        var allies = draft.Allies.Select(catalog.Find).OfType<Hero>().Distinct().ToArray();
        bool needsSupport = allies.Length >= 2 && !allies.Any(hero => FitsRole(hero, Position.Support));
        bool needsFront = allies.Length >= 2 && !allies.Any(hero => hero.Roles.Contains("Durable"));
        return catalog.Data.Heroes.Where(hero => !occupied.Contains(hero.Id) && FitsRole(hero, requested))
            .Select(hero =>
            {
                var answers = threats.SelectMany(threat => CounterRules
                    .Where(rule => rule.Threat == threat.Kind && HasHero(rule.Heroes, hero))
                    .Select(rule => (Reason: Loc.T(rule.En, rule.Uk), Weight: threat.Hits.Length * 4 + 2, threat.Hits)))
                    .OrderByDescending(rule => rule.Weight).ToArray();
                var natural = coach.DefaultRole(hero);
                bool suppliesSupport = needsSupport && FitsRole(hero, Position.Support) && requested is Position.Auto or Position.Support;
                bool suppliesFront = needsFront && hero.Roles.Contains("Durable");
                bool stablePick = FirstPicks.Any(pool => (requested == Position.Auto || pool.Role == requested)
                    && HasHero(pool.Heroes, hero));
                bool exactRole = requested == Position.Auto || requested == natural;
                int counterScore = answers.Length == 0 ? 0 : answers[0].Weight
                    + answers.Skip(1).Take(2).Sum(rule => Math.Min(4, rule.Weight));
                int bonus = (suppliesSupport ? 7 : 0) + (suppliesFront ? 5 : 0)
                    + (stablePick ? 2 : 0) + (exactRole ? 5 : -7);
                string fit = string.Join(" · ", new[]
                {
                    counterScore >= 12 ? Loc.T("strong counter", "сильна контра") : counterScore > 0 ? Loc.T("has answer", "є відповідь") : null,
                    exactRole ? Loc.T("fits role", "підходить за роллю") : Loc.T("flexible pick", "гнучкий вибір"),
                    suppliesSupport ? Loc.T("covers support", "закриває підтримку") : null,
                    suppliesFront ? Loc.T("adds frontline", "додає передню лінію") : null
                }.Where(part => part is not null));
                if (answers.Length == 0)
                {
                    var help = suppliesSupport ? Loc.T("adds support to your lineup", "додасть підтримку до твого складу")
                        : suppliesFront ? Loc.T("adds a frontline hero", "додасть героя на передню лінію") : Loc.T("solid baseline for this role", "базовий варіант для ролі");
                    return new CounterPick(hero, help, bonus, fit);
                }
                var answer = answers[0];
                var targets = string.Join(", ", answer.Hits.Take(2).Select(enemy => enemy.Name));
                return new CounterPick(hero, Loc.T($"{answer.Reason} · vs {targets}", $"{answer.Reason} · проти {targets}"),
                    counterScore + bonus, fit);
            })
            .OrderByDescending(pick => pick.Score).ThenBy(pick => pick.Hero.Name)
            .Take(3).ToArray();
    }

    public CounterPick[] SuggestBans(DraftContext draft, Position requested, int? excludedHero = null)
    {
        var allies = draft.Allies.Select(catalog.Find).OfType<Hero>().ToArray();
        var occupied = draft.Allies.Concat(draft.Enemies).Concat(draft.Bans)
            .Concat(excludedHero is int pick ? [pick] : []).ToHashSet();
        var covered = CounterRules.Where(rule => allies.Any(hero => HasHero(rule.Heroes, hero)))
            .Select(rule => rule.Threat).ToHashSet();
        return catalog.Data.Heroes.Where(hero => !occupied.Contains(hero.Id)
                && (requested == Position.Auto || FitsRole(hero, requested) || coach.DefaultRole(hero) == requested))
            .Select(hero =>
            {
                var exposed = catalog.Matchup(hero).Threats.Where(threat => !covered.Contains(threat)).Distinct().ToArray();
                int score = exposed.Length * 5 + (requested != Position.Auto && coach.DefaultRole(hero) == requested ? 2 : 0);
                string reason = exposed.Length > 0
                    ? Loc.T("few answers in current lineup: ", "мало відповідей у поточному складі: ") + string.Join(", ", exposed.Take(2).Select(EnemyMatchups.Label))
                    : Loc.T("allies have solid answers", "у союзників є потрібні відповіді");
                return new CounterPick(hero, reason, score, exposed.Length > 0 ? Loc.T("high-risk threat", "небезпечна загроза") : Loc.T("low ban priority", "низький пріоритет бану"));
            })
            .OrderByDescending(pick => pick.Score).ThenBy(pick => pick.Hero.Name).Take(3).ToArray();
    }

    public DraftRecommendation[] RecommendAutopick(DraftContext draft, Position requested, PlayProfile? history)
    {
        var allies = draft.Allies.Select(catalog.Find).OfType<Hero>().ToArray();
        var enemies = Threats(draft.Enemies);
        var occupied = draft.Allies.Concat(draft.Enemies).Concat(draft.Bans).ToHashSet();
        bool needsSupport = allies.Length >= 2 && !allies.Any(hero => FitsRole(hero, Position.Support));
        bool needsFront = allies.Length >= 2 && !allies.Any(hero => hero.Roles.Contains("Durable"));
        var candidates = catalog.Data.Heroes.Where(hero => !occupied.Contains(hero.Id)
                && FitsRole(hero, requested, coach.DefaultRole(hero)))
            .Select(hero =>
            {
                int exactRole = requested == Position.Auto || coach.DefaultRole(hero) == requested ? 8 : -8;
                int counter = enemies.Sum(enemy => enemy.Hits.Length * (HasHero(CounterRules
                    .Where(rule => rule.Threat == enemy.Kind).Select(rule => rule.Heroes).FirstOrDefault() ?? "", hero) ? 7 : 0));
                int synergy = allies.Sum(ally =>
                    (hero.Roles.Contains("Durable") && !ally.Roles.Contains("Durable") ? 2 : 0)
                    + (FitsRole(hero, Position.Support) && !FitsRole(ally, Position.Support) ? 1 : 0));
                int composition = (needsSupport && FitsRole(hero, Position.Support) ? 7 : 0)
                    + (needsFront && hero.Roles.Contains("Durable") ? 5 : 0);
                int personal = history is { Matches: >= 5 } profile && profile.Hero == hero.Key
                    && profile.Role == requested ? 7 : 0;
                int score = exactRole + counter + synergy + composition + personal;
                var evidence = new List<string>();
                if (exactRole > 0) evidence.Add(Loc.T("your role", "твоя роль"));
                if (counter > 0) evidence.Add(Loc.T("counters enemies", "контра суперникам"));
                if (synergy + composition > 0) evidence.Add(Loc.T("team balance", "баланс союзників"));
                if (personal > 0) evidence.Add(Loc.T("personal match history", "є особиста історія"));
                return new DraftRecommendation(hero.Key["npc_dota_hero_".Length..], hero.Name, score,
                    evidence.Count == 0 ? Loc.T("fits available data", "підходить за доступними даними") : string.Join(" · ", evidence));
            })
            .OrderByDescending(item => item.Score).ThenBy(item => item.Hero, StringComparer.Ordinal)
            .Take(8).ToArray();
        return candidates;
    }

    private (Threat Kind, string Label, Hero[] Hits)[] Threats(int[] ids)
    {
        var heroes = ids.Distinct().Select(catalog.Find).OfType<Hero>().ToArray();
        return heroes.SelectMany(hero => catalog.Matchup(hero).Threats.Select(kind => (kind, hero)))
            .GroupBy(entry => entry.kind).Select(group => (group.Key, EnemyMatchups.Label(group.Key), group.Select(x => x.hero).ToArray()))
            .OrderByDescending(x => x.Item3.Length).ToArray();
    }

    private static bool HasHero(string list, Hero hero) =>
        (" " + list + " ").Contains(" " + hero.Key["npc_dota_hero_".Length..] + " ", StringComparison.Ordinal);

    private Position? InferRole(Hero hero, Status state, string? area)
    {
        var baseline = coach.DefaultRole(hero);
        if (state.Seconds is >= 360 and <= 900 && state.LastHits is int lastHits)
        {
            double perMinute = lastHits / (state.Seconds.Value / 60.0);
            if (perMinute <= 1.8 && hero.Roles.Contains("Support")) return Position.Support;
            if (perMinute >= 4.0 && area == AreaMid) return Position.Mid;
            if (perMinute >= 4.0 && baseline == Position.Support && hero.Roles.Contains("Carry"))
                return area == AreaOfflane ? Position.Offlane : Position.Carry;
        }
        if (state.Seconds is >= 60 and <= 480 && baseline != Position.Support)
        {
            if (area == AreaMid) return Position.Mid;
            if (area == AreaOfflane && hero.Roles.Any(role => role is "Initiator" or "Durable")) return Position.Offlane;
        }
        return area == AreaSafelane || area == AreaOfflane || area == AreaMid ? baseline : null;
    }

    public static string? Area(Status state)
    {
        if (state.X is not int x || state.Y is not int y || state.Side is not ("radiant" or "dire")
            || Math.Abs((long)x) > 16000 || Math.Abs((long)y) > 16000)
            return null;
        bool radiant = state.Side == "radiant";
        if (x < -4950 && y < -4450) return radiant ? AreaOwnBase : AreaEnemyBase;
        if (x > 4950 && y > 4450) return radiant ? AreaEnemyBase : AreaOwnBase;
        if (Math.Abs(y - x) <= 1650) return AreaMid;
        if (y - x > 6300) return radiant ? AreaOfflane : AreaSafelane;
        if (x - y > 6300) return radiant ? AreaSafelane : AreaOfflane;
        return Loc.T("between lanes", "між лініями");
    }
}

sealed class RoleTracker
{
    private long match;
    private string? hero;
    private Position? confirmed;
    private Position? candidate;
    private int since;

    public Position Observe(long session, string key, int? clock, Position baseline, Position? evidence)
    {
        if (match != session || hero != key)
        {
            match = session;
            hero = key;
            candidate = null;
            confirmed = null;
        }
        if (confirmed is Position final) return final;
        if (clock is not (>= 60 and <= 900) || evidence is null)
        {
            candidate = null;
            return baseline;
        }
        if (candidate != evidence || clock < since)
        {
            candidate = evidence;
            since = clock.Value;
        }
        else if (clock - since >= 50)
            confirmed = evidence;
        return confirmed ?? baseline;
    }
}
