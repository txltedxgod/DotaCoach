namespace DotaCoach;

sealed partial class Coach
{
    private static readonly HashSet<string> AttackItems =
        ["bfury", "butterfly", "desolator", "diffusal_blade", "disperser", "dragon_lance",
         "greater_crit", "lesser_crit", "maelstrom", "manta", "mjollnir", "radiance", "satanic", "silver_edge"];

    private sealed record ResponseOption(string Key, string Goal, string Reason, int Score, int Remaining, MatchupSignal Signal, string[] Parts, int Personal);

    private Purchase? SituationalPurchase(Hero hero, Status state, Build build, Position role,
        HashSet<string> owned, bool hasBoots, MatchupSignal[] signals, bool magicAttackRisk, bool dangerousRoot, DeathCause? cause, CoachingStyle style)
    {
        if (!state.InventoryKnown || state.Seconds is not >= 120 || signals.Length == 0) return null;
        int clock = state.Seconds.Value;
        bool support = role == Position.Support;
        bool front = role == Position.Offlane;
        bool attacks = UsesAttacks(hero, build, role, owned);
        var fights = RecentFights(state);
        bool repeatedDamage = fights.Count(fight => fight.Severe) >= 2;
        bool repeatedControl = fights.Count(fight => fight.Controlled) >= 2;
        bool underPressure = state.Alive == false || state.UnderPressure || state.ShoppingPressure || repeatedDamage || repeatedControl;
        bool Has(string key) => owned.Contains(key) || owned.Any(item => Includes(item, key));
        bool HasAny(params string[] keys) => keys.Any(Has);
        bool movement = HasAny("force_staff", "wind_waker");
        bool attackSave = HasAny("ghost", "pavise", "heavens_halberd", "assault", "crimson_guard");
        bool magicSave = HasAny("black_king_bar", "glimmer_cape", "pipe", "eternal_shroud");
        bool areaPierce = signals.Any(s => s.Threat == Threat.Piercing && (s.Selected || s.UnderPressure || s == signals[0])
            && s.Hero.Key is "npc_dota_hero_faceless_void" or "npc_dota_hero_enigma" or "npc_dota_hero_axe" or "npc_dota_hero_magnataur");
        bool needFarm = (role is Position.Carry or Position.Mid) && StalledFarm(state, role) && clock < 1500;
        var relevant = cause is DeathCause feedback ? signals.Where(s => feedback.Matches(s.Threat)).ToArray() : signals;
        if (relevant.Length == 0) return null;
        List<ResponseOption> options = [];
        foreach (var signal in relevant)
        {
            if (signal.Weight < relevant[0].Weight - 16) continue;
            bool losing = (underPressure || signal.UnderPressure || cause is not null)
                && (signal.UnderPressure || signal.Selected || signal == relevant[0]);
            string key = signal.Hero.Key;
            void Add(string item, int first, int score, string goal, string reason, params string[] parts)
            {
                if (clock < first || Has(item) || !catalog.Data.Items.TryGetValue(item, out var data) || data.Cost <= 0)
                    return;
                if (!hasBoots && clock < 720 && data.Cost > 1300) return;
                var outstanding = Remaining(item, state);
                if (data.Cost >= 3500 && !losing && needFarm && !build.Core.Contains(item) && outstanding > 1000) return;
                if (support && data.Cost >= 4000 && clock < 1500 && state.Gold < outstanding - 700) return;
                int near = state.Gold >= outstanding ? (losing ? 10 : 5) : outstanding <= data.Cost / 2 ? 4 : 0;
                int fit = build.Core.Contains(item) ? 3 : 0;
                int cheap = support && data.Cost <= 2300 ? 4 : 0;
                int history = repeatedControl && DefensiveItems.IsControl(signal.Threat) ? 8
                    : repeatedDamage && DefensiveItems.RespondsToDamage(signal.Threat) ? 5 : 0;
                int affordability = style.FavorAffordable && state.Gold >= outstanding ? 4 : 0;
                // Personal outcomes only break ties among already valid counters; they cannot create or remove a counter.
                int personal = UseHistory ? History.Evidence(state, role, item, [signal.Hero.Key]).Score : 0;
                options.Add(new(item, goal, reason, score + signal.Weight + near + fit + cheap + history + affordability,
                    outstanding, signal, parts, personal));
            }

            switch (signal.Threat)
            {
                case Threat.Magic:
                case Threat.MagicAttacks:
                    if (losing && clock < 600 && !magicSave)
                        Add("cloak", 120, 14, "Переживи магический урон", "Начни с сопротивления магии для следующего размена.");
                    if (!magicSave)
                    {
                        if (support || !attacks && !front)
                            Add("glimmer_cape", 480, 19, "Подготовь магический сейв", "Готовь барьер до фокуса. Вражеский обзор может раскрыть невидимость.", "shawl");
                        if (front && signal.Threat == Threat.Magic)
                            Add("pipe", 720, 20, "Прикрой команду от магии", "Активируй барьер перед прокастом по нескольким героям.", "cloak");
                        if (!support)
                            Add("black_king_bar", 540, 19, "Переживи прокаст", "Активируй до урона и блокируемого контроля. Сверяй способности, пробивающие BKB.", "ogre_axe");
                    }
                    if (signal.Threat == Threat.Magic && attacks && clock >= 660 && !magicSave)
                        Add("mage_slayer", 660, 13, "Ослабь кастера первым ударом", "Выбирай, если можешь надёжно ударить кастера до того, как он даст прокаст.", "cloak");
                    if (signal.Threat == Threat.MagicAttacks && !movement && !dangerousRoot)
                        Add("force_staff", 540, 16, "Выйди из радиуса магических атак", "Отходи на время ульта. Ghost не защищает от магических атак Muerta в её форме.", "fluffy_hat");
                    break;
                case Threat.Physical:
                    if (magicAttackRisk && key == "npc_dota_hero_muerta") break;
                    if ((losing || signal.Selected) && clock < 660 && !attackSave && !HasAny("ring_of_protection", "chainmail", "phase_boots"))
                        Add("ring_of_protection", 180, 20, "Добавь брони на линии", "Дешёвая броня уменьшит физический урон в повторном размене.");
                    if (!attackSave)
                    {
                        if (!attacks && !magicAttackRisk && (losing || support))
                            Add("ghost", 600, 22, "Переживи физический фокус", "Жми против атак и выходи к команде. Ghost повышает уязвимость к магии.");
                        if (support)
                            Add("pavise", 420, 18, "Дай физический барьер", "Прикрой себя или союзника от физического фокуса.", "fluffy_hat", "ring_of_protection");
                        if (front || attacks && !hero.Ranged && losing)
                            Add("heavens_halberd", 660, 18, "Разорви серию атак", "Разоружи цель, пока она уязвима к эффекту.", "helm_of_iron_will");
                    }
                    if (hero.Ranged && Has("dragon_lance") && Has("force_staff") && !dangerousRoot)
                        Add("hurricane_pike", 660, 20, "Восстанови дистанцию", "Дострой Pike, чтобы создать дистанцию после сближения.", "force_staff");
                    if (!movement && !dangerousRoot && hero.Ranged && losing)
                        Add("force_staff", 540, 17, "Выиграй дистанцию", "Развернись к своей команде и используй Force, пока перемещение доступно.", "fluffy_hat");
                    break;
                case Threat.Silence:
                    if (key is "npc_dota_hero_riki" or "npc_dota_hero_night_stalker" or "npc_dota_hero_disruptor")
                    {
                        if (!movement && !dangerousRoot)
                            Add("force_staff", 540, 19, "Выйди из зоны сайленса", "Сместись до контроля или повторного наложения эффекта, если предметы ещё доступны.", "fluffy_hat");
                        if (!support && !magicSave)
                            Add("black_king_bar", 660, 18, "Подготовь выход из зоны", "Нажми BKB до зоны, если эффект блокируется. Из мута предмет на себе уже не активировать.", "ogre_axe");
                        break;
                    }
                    if (HasAny("manta", "cyclone", "lotus_orb", "guardian_greaves", "black_king_bar", "disperser")) break;
                    if (attacks && (build.Core.Contains("manta") || hero.Roles.Contains("Carry")))
                        Add("manta", 540, 21, "Сними обычный сайленс", "Применяй базовое развеивание после снимаемого сайленса.", "yasha", "blade_of_alacrity");
                    if (front || support && clock >= 1080)
                        Add("lotus_orb", 720, 18, "Добавь развеивание для команды", "Сними обычный сайленс с себя или союзника, пока доступна активация.", "platemail");
                    if (!attacks || support)
                        Add("cyclone", 480, 20, "Сними обычный сайленс", "Eul’s на себя даёт базовое развеивание. Оцени, где приземлишься после циклона.", "wind_lace");
                    break;
                case Threat.Control:
                case Threat.Piercing:
                case Threat.TargetLock:
                case Threat.Leash:
                    if (signal.Threat == Threat.TargetLock && !Has("sphere"))
                        Add("sphere", 840, key is "npc_dota_hero_doom_bringer" or "npc_dota_hero_legion_commander" ? 26 : 16,
                            "Заблокируй первый точечный каст", "Linken’s может заблокировать подходящую способность. Враг может снять блок другим кастом.", "ultimate_orb");
                    if ((signal.Threat is Threat.Piercing or Threat.TargetLock || losing && signal.Threat == Threat.Leash)
                        && !Has("aeon_disk"))
                        Add("aeon_disk", 720, losing ? 23 : 15, "Переживи первый фокус", "Диск даёт окно против входящего урона после срабатывания. Заранее выбери, куда отойти после контроля.", "vitality_booster");
                    if (signal.Threat == Threat.Control && !areaPierce && !support && !magicSave)
                        Add("black_king_bar", 540, 19, "Зайди под защитой", "Включай до блокируемого контроля. Проверяй, какая способность начала драку.", "ogre_axe");
                    if (signal.Threat == Threat.Control && !areaPierce && !movement && !dangerousRoot)
                        Add("force_staff", 540, 19, "Оставь выход из контроля", "Используй выход из-под инициации или сейв снаружи, пока перемещение доступно.", "fluffy_hat");
                    if (support && signal.Threat is Threat.Piercing or Threat.TargetLock && !Has("aether_lens"))
                        Add("aether_lens", 600, 15, "Останься вне зоны захвата", "Дальность помогает держать позицию для своих точечных сейвов или прерываний.", "energy_booster");
                    break;
                case Threat.Healing:
                    if (HasAny("spirit_vessel", "skadi")) break;
                    if (front)
                        Add("spirit_vessel", 600, 17, "Ограничь восстановление", "Нужны заряды и цель без готового развеивания. Сверь, собирает ли Vessel союзник.", "urn_of_shadows");
                    if (support || !attacks)
                        Add("spirit_vessel", 480, 21, "Сбей лечение и реген", "Проверь заряды и развеивание цели. Согласуй Vessel с командой.", "urn_of_shadows");
                    if (attacks && !support)
                        Add("skadi", 960, 20, "Ограничь лечение атаками", "Поддерживай эффекты автоатаками, пока цель доступна.", "ultimate_orb");
                    break;
                case Threat.Invisible:
                    if (state.Vision is { Dust: > 0 } or { Gem: true } || Has("dust")) break;
                    if (support && state.Vision?.Sentries == 0)
                        Add("ward_sentry", 120, 17, "Закрой детектом точку драки", "Поставь Sentry на линии или у статичной цели, где будет размен.");
                    if (support || losing || signal.Selected)
                        Add("dust", 180, 19, "Возьми детект для драки", "Используй Dust для обычной невидимости. Для статичной зоны используй Sentry.");
                    break;
                case Threat.Illusions:
                    if (HasAny("maelstrom", "mjollnir", "bfury", "radiance", "crimson_guard")) break;
                    if (attacks)
                    {
                        if (build.Core.Contains("bfury"))
                            Add("bfury", 540, 21, "Ускорь зачистку копий", "Заверши свой предмет с cleave для волн и групп целей.", "broadsword");
                        Add("maelstrom", 540, 20, "Ускорь зачистку копий", "Цепные молнии полезны против группы, если ты стабильно атакуешь.", "gloves");
                    }
                    if (front)
                        Add("crimson_guard", 720, 18, "Прикрой команду от частых ударов", "Блок урона полезен против многочисленных атак. Уточни, уже ли есть Crimson у союзника.", "vanguard");
                    break;
                case Threat.Evasion:
                    if (key == "npc_dota_hero_enchantress") break;
                    if (attacks && (!losing || attackSave || movement) && !Has("monkey_king_bar"))
                        Add("monkey_king_bar", 900, 22, "Попадай сквозь уклонение", "Бери, когда можешь безопасно атаковать и промахи мешают добить цель.", "quarterstaff", "blitz_knuckles");
                    break;
                case Threat.Mobility:
                    if (!HasAny("sheepstick", "orchid", "bloodthorn", "abyssal_blade", "gungir"))
                    {
                        if (support)
                            Add("rod_of_atos", 660, 15, "Задержи цель до отхода", "Дай Root заранее, если нужный рывок им блокируется и у цели нет быстрого развеивания.");
                        if (!support && key != "npc_dota_hero_antimage")
                            Add("orchid", 720, 16, "Закрой окно для рывка", "Дай сайленс между прыжками, пока нет готового развеивания.");
                        if (!support && attacks && !hero.Ranged)
                            Add("basher", 720, 15, "Удержи цель в ближнем бою", "Подходит, если реально успеваешь начать атаковать цель до её отхода.");
                        if (!attacks)
                            Add("sheepstick", 1020, 14, "Поймай мгновенным Hex", "Держи Hex для момента, когда цель доступна и не защищена.");
                    }
                    break;
                case Threat.ManaShield:
                    if (attacks && !Has("diffusal_blade"))
                        Add("diffusal_blade", 540, 27, "Сжигай ману Medusa", "На герое с частыми атаками сжигание маны давит на Mana Shield. Разойдись от Stone Gaze.", "blade_of_alacrity");
                    break;
                case Threat.Passive:
                    if (!support && attacks && !Has("silver_edge"))
                        Add("silver_edge", 1020, 24, "Создай окно Break", "Согласуй первый удар с командой, чтобы успеть нанести урон во время отключения пассивки.", "invis_sword");
                    break;
                case Threat.Save:
                    if (attacks && !Has("nullifier") && key is
                        "npc_dota_hero_necrolyte" or "npc_dota_hero_pugna" or "npc_dota_hero_winter_wyvern" or "npc_dota_hero_omniknight")
                        Add("nullifier", 1020, 24, "Сними развеиваемый сейв", "Nullifier нужен против снимаемого защитного эффекта. Сверь конкретный бафф перед фокусом.", "demon_edge");
                    break;
            }
        }
        var ranked = options.OrderByDescending(o => o.Signal.Selected).ThenByDescending(o => o.Score)
            .ThenByDescending(o => o.Personal).ThenBy(o => o.Remaining).ToArray();
        if (ranked.FirstOrDefault() is not { } best) return null;
        PurchaseStep? later = null;
        if ((underPressure || style.FavorAffordable) && state.Gold is int budget && best.Remaining > budget
            && DefensiveItems.RespondsToDamage(best.Signal.Threat))
        {
            var feasible = ranked.FirstOrDefault(option => option.Remaining <= budget && option.Score >= best.Score - 13
                && option.Signal.Threat == best.Signal.Threat && option.Signal.Selected == best.Signal.Selected);
            if (feasible is not null)
            {
                later = new(catalog.Data.Items[best.Key].Name, "если первого сейва мало", $"сейчас осталось {best.Remaining:N0} зол.");
                best = feasible;
            }
        }
        if (later is null && (underPressure || style.FavorAffordable) && state.Gold is int available
            && best.Remaining <= available && DefensiveItems.RespondsToDamage(best.Signal.Threat))
        {
            var upgrade = ranked.FirstOrDefault(option => option.Remaining > available && option.Score >= best.Score - 13
                && option.Signal.Threat == best.Signal.Threat && option.Signal.Hero == best.Signal.Hero);
            if (upgrade is not null)
                later = new(catalog.Data.Items[upgrade.Key].Name, "если первого сейва мало", $"сейчас осталось {upgrade.Remaining:N0} зол.");
        }
        bool urgent = underPressure && (best.Signal.UnderPressure || repeatedDamage || repeatedControl);
        if (cause is null && !urgent && !best.Signal.Selected && clock < 1260 && !support && !build.Core.Contains(best.Key)
            && ranked[0].Score < 29)
            return null;
        var alternate = ranked.FirstOrDefault(o => o.Key != best.Key && o.Goal != best.Goal && o.Score >= best.Score - 10);
        var matchup = catalog.Matchup(best.Signal.Hero);
        string reason = best.Key == "ghost" && Has("black_king_bar")
            ? $"{best.Reason} Ghost Form не действует во время BKB."
            : best.Reason;
        return Plan(best.Key, state, $"{reason} {matchup.Tactic}", best.Parts) with
        {
            Category = $"Против {best.Signal.Hero.Name}",
            Summary = best.Goal,
            Purpose = best.Reason,
            Evidence = DefensiveItems.RespondsToDamage(best.Signal.Threat)
                ? PurchaseEvidence(state, best.Signal.Hero.Key) ?? $"По способностям соперника · {EnemyMatchups.Label(best.Signal.Threat)}."
                : null,
            FollowUp = later,
            Alternative = alternate is null || catalog.Data.Items[alternate.Key].Name == later?.Name
                ? null : $"{catalog.Data.Items[alternate.Key].Name} · {alternate.Goal}"
        };
    }

    private int Remaining(string item, Status state) =>
        Missing(item, state.Items.GroupBy(key => key).ToDictionary(group => group.Key, group => group.Count()), true).Sum(part => part.Cost);

    private static bool UsesAttacks(Hero hero, Build build, Position role, HashSet<string> owned) =>
        role != Position.Support && hero.Roles.Contains("Carry")
        && (role == Position.Carry || build.Core.Any(AttackItems.Contains) || owned.Count(AttackItems.Contains) >= 2);
}
