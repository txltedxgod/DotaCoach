namespace DotaCoach;

record Situation(Position Role, string RoleEvidence, string? Area, Threat Priority, string ThreatEvidence,
    Hero? Focus = null, MatchupSignal[]? Matchups = null);
record CounterPick(Hero Hero, string Reason, int Score, string Fit = "");
record DraftRecommendation(string Hero, string Reason, int Score, string Evidence);

sealed class MatchIntel(Catalog catalog, Coach coach)
{
    private readonly RoleTracker roles = new();
    private static readonly (Threat Threat, string Heroes, string Reason)[] CounterRules =
    [
        (Threat.Illusions, "earthshaker sand_king ember_spirit sven axe jakiro leshrac","массовый урон и зачистка иллюзий или призывных юнитов"),
        (Threat.Healing, "ancient_apparition doom_bringer venomancer","ограничение восстановления или быстрый выход в предмет на лечение"),
        (Threat.Invisible, "slardar bounty_hunter zuus","способность раскрывать часть скрытых целей или продолжать преследование"),
        (Threat.Silence, "abaddon oracle legion_commander omniknight","сейв или развеивание для союзника, если сам стоишь вне зоны контроля"),
        (Threat.Evasion, "axe lion leshrac zuus lina","урон и контроль заклинаниями, которые не зависят от точности обычных атак"),
        (Threat.Physical, "winter_wyvern pugna omniknight razor axe","ответ на фокус обычными атаками"),
        (Threat.Magic, "antimage oracle pugna rubick abaddon","сейв, сопротивление или возможность наказать кастера за прокаст"),
        (Threat.Mobility, "puck disruptor bloodseeker silencer lion doom_bringer","контроль или сайленс, мешающий цели уйти способностью"),
        (Threat.Control, "abaddon oracle dazzle vengefulspirit rubick","ответ на инициацию из второй линии"),
        (Threat.Piercing, "vengefulspirit rubick winter_wyvern","сейв или прерывание из-за границы зоны"),
        (Threat.TargetLock, "vengefulspirit dazzle oracle shadow_demon","сейв союзника из второй линии"),
        (Threat.Leash, "abaddon oracle dazzle","может прикрыть союзника, пока тот ограничен в движении"),
        (Threat.MagicAttacks, "oracle abaddon pugna","может прикрыть союзника от магического фокуса"),
        (Threat.ManaShield, "antimage","выжигание маны против Mana Shield")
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
            ? $"Твоя оценка: {feedback.Label()}" + (focus is null ? "" : $" · возможная угроза от {focus.Name}")
            : overrideThreat != Threat.Auto
                ? "Угроза выбрана вручную"
            : focus is not null
                ? $"{focus.Name} · {(primary!.Selected ? "цель указана вручную" : primary.UnderPressure ? "рядом при недавней потере здоровья" : EnemyMatchups.Label(chosen))}"
                : candidates.Length == 0 ? "Жду пики или видимых соперников" : "Угроза по составу пока не выделяется";
        var evidenceRole = selected != Position.Auto ? "роль вручную"
            : role != baseline ? "роль по устойчивым признакам на линии" : "роль по герою";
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
                    .Select(rule => (rule.Reason, Weight: threat.Hits.Length * 4 + 2, threat.Hits)))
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
                    counterScore >= 12 ? "сильная контра" : counterScore > 0 ? "есть ответ" : null,
                    exactRole ? "подходит по роли" : "гибкий выбор",
                    suppliesSupport ? "закрывает поддержку" : null,
                    suppliesFront ? "добавляет переднюю линию" : null
                }.Where(part => part is not null));
                if (answers.Length == 0)
                {
                    var help = suppliesSupport ? "добавит поддержку в твой состав"
                        : suppliesFront ? "добавит героя для передней линии" : "базовый вариант для роли";
                    return new CounterPick(hero, help, bonus, fit);
                }
                var answer = answers[0];
                var targets = string.Join(", ", answer.Hits.Take(2).Select(enemy => enemy.Name));
                return new CounterPick(hero, $"{answer.Reason} · против {targets}",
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
                    ? "мало ответов в текущем составе: " + string.Join(", ", exposed.Take(2).Select(EnemyMatchups.Label))
                    : "у союзников есть подходящие ответы";
                return new CounterPick(hero, reason, score, exposed.Length > 0 ? "опасная угроза" : "низкий приоритет бана");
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
                if (exactRole > 0) evidence.Add("твоя роль");
                if (counter > 0) evidence.Add("контра соперникам");
                if (synergy + composition > 0) evidence.Add("баланс союзников");
                if (personal > 0) evidence.Add("есть личная история");
                return new DraftRecommendation(hero.Key["npc_dota_hero_".Length..], hero.Name, score,
                    evidence.Count == 0 ? "подходит по доступным данным" : string.Join(" · ", evidence));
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
            if (perMinute >= 4.0 && area == "центр") return Position.Mid;
            if (perMinute >= 4.0 && baseline == Position.Support && hero.Roles.Contains("Carry"))
                return area == "сложная линия" ? Position.Offlane : Position.Carry;
        }
        if (state.Seconds is >= 60 and <= 480 && baseline != Position.Support)
        {
            if (area == "центр") return Position.Mid;
            if (area == "сложная линия" && hero.Roles.Any(role => role is "Initiator" or "Durable")) return Position.Offlane;
        }
        return area is "лёгкая линия" or "сложная линия" or "центр" ? baseline : null;
    }

    public static string? Area(Status state)
    {
        if (state.X is not int x || state.Y is not int y || state.Side is not ("radiant" or "dire")
            || Math.Abs((long)x) > 16000 || Math.Abs((long)y) > 16000)
            return null;
        bool radiant = state.Side == "radiant";
        if (x < -4950 && y < -4450) return radiant ? "своя база" : "вражеская база";
        if (x > 4950 && y > 4450) return radiant ? "вражеская база" : "своя база";
        if (Math.Abs(y - x) <= 1650) return "центр";
        if (y - x > 6300) return radiant ? "сложная линия" : "лёгкая линия";
        if (x - y > 6300) return radiant ? "лёгкая линия" : "сложная линия";
        return "между линиями";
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
