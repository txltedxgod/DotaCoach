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
                        Add("cloak", 120, 14, Loc.T("Survive magic damage", "Переживи магічну шкоду"), Loc.T("Start with magic resistance for the next trade.", "Почни з опору магії для наступного розміну."));
                    if (!magicSave)
                    {
                        if (support || !attacks && !front)
                            Add("glimmer_cape", 480, 19, Loc.T("Prepare a magic save", "Підготуй магічний сейв"), Loc.T("Ready the barrier before focus. Enemy detection can reveal invisibility.", "Готуй бар'єр до фокуса. Ворожий огляд може розкрити невидимість."), "shawl");
                        if (front && signal.Threat == Threat.Magic)
                            Add("pipe", 720, 20, Loc.T("Shield the team from magic", "Прикрий команду від магії"), Loc.T("Activate the barrier before multi-hero spell burst.", "Активуй бар'єр перед прокастом по кількох героях."), "cloak");
                        if (!support)
                            Add("black_king_bar", 540, 19, Loc.T("Survive spell burst", "Переживи прокаст"), Loc.T("Activate before incoming damage and blockable control. Check spells that pierce BKB.", "Активуй до шкоди й контролю, що блокується. Звіряй здібності, які пробивають BKB."), "ogre_axe");
                    }
                    if (signal.Threat == Threat.Magic && attacks && clock >= 660 && !magicSave)
                        Add("mage_slayer", 660, 13, Loc.T("Weaken the caster first", "Послаб кастера першим ударом"), Loc.T("Pick this if you can reliably hit the caster before they unleash their combo.", "Обирай, якщо можеш надійно вдарити кастера до того, як він дасть прокаст."), "cloak");
                    if (signal.Threat == Threat.MagicAttacks && !movement && !dangerousRoot)
                        Add("force_staff", 540, 16, Loc.T("Get out of magic attack range", "Вийди з радіуса магічних атак"), Loc.T("Disengage during her ultimate. Ghost does not block Muerta's magic attacks in her form.", "Відходь на час ульта. Ghost не захищає від магічних атак Muerta в її формі."), "fluffy_hat");
                    break;
                case Threat.Physical:
                    if (magicAttackRisk && key == "npc_dota_hero_muerta") break;
                    if ((losing || signal.Selected) && clock < 660 && !attackSave && !HasAny("ring_of_protection", "chainmail", "phase_boots"))
                        Add("ring_of_protection", 180, 20, Loc.T("Add lane armor", "Додай броні на лінії"), Loc.T("Cheap armor reduces physical damage in the next trade.", "Дешева броня зменшить фізичну шкоду в повторному розміні."));
                    if (!attackSave)
                    {
                        if (!attacks && !magicAttackRisk && (losing || support))
                            Add("ghost", 600, 22, Loc.T("Survive physical focus", "Переживи фізичний фокус"), Loc.T("Use against right-clicks and kite toward your team. Ghost increases magic damage taken.", "Тисни проти атак і відходь до команди. Ghost підвищує вразливість до магії."));
                        if (support)
                            Add("pavise", 420, 18, Loc.T("Provide a physical barrier", "Дай фізичний бар'єр"), Loc.T("Shield yourself or an ally from physical focus.", "Прикрий себе або союзника від фізичного фокуса."), "fluffy_hat", "ring_of_protection");
                        if (front || attacks && !hero.Ranged && losing)
                            Add("heavens_halberd", 660, 18, Loc.T("Break the attack chain", "Розірви серію атак"), Loc.T("Disarm the target while they are vulnerable to the effect.", "Розозброй ціль, поки вона вразлива до ефекту."), "helm_of_iron_will");
                    }
                    if (hero.Ranged && Has("dragon_lance") && Has("force_staff") && !dangerousRoot)
                        Add("hurricane_pike", 660, 20, Loc.T("Reset your distance", "Віднови дистанцію"), Loc.T("Finish Pike to create space after the enemy closes in.", "Дозбирай Pike, щоб створити дистанцію після зближення."), "force_staff");
                    if (!movement && !dangerousRoot && hero.Ranged && losing)
                        Add("force_staff", 540, 17, Loc.T("Gain separation", "Виграй дистанцію"), Loc.T("Face toward your team and Force out while movement is available.", "Розвернись до своєї команди й застосуй Force, поки переміщення доступне."), "fluffy_hat");
                    break;
                case Threat.Silence:
                    if (key is "npc_dota_hero_riki" or "npc_dota_hero_night_stalker" or "npc_dota_hero_disruptor")
                    {
                        if (!movement && !dangerousRoot)
                            Add("force_staff", 540, 19, Loc.T("Exit the silence zone", "Вийди із зони сайленсу"), Loc.T("Reposition before follow-up control or re-application while items still work.", "Змістися до контролю або повторного накладення ефекту, поки предмети ще доступні."), "fluffy_hat");
                        if (!support && !magicSave)
                            Add("black_king_bar", 660, 18, Loc.T("Prepare an exit from the zone", "Підготуй вихід із зони"), Loc.T("Press BKB before the zone if blockable. Inside mute, self-items cannot be activated.", "Натисни BKB до зони, якщо ефект блокується. Із муту предмет на собі вже не активувати."), "ogre_axe");
                        break;
                    }
                    if (HasAny("manta", "cyclone", "lotus_orb", "guardian_greaves", "black_king_bar", "disperser")) break;
                    if (attacks && (build.Core.Contains("manta") || hero.Roles.Contains("Carry")))
                        Add("manta", 540, 21, Loc.T("Dispel basic silence", "Зніми звичайний сайленс"), Loc.T("Use the basic dispel after a dispellable silence.", "Застосовуй базове розвіювання після сайленсу, що знімається."), "yasha", "blade_of_alacrity");
                    if (front || support && clock >= 1080)
                        Add("lotus_orb", 720, 18, Loc.T("Add a team dispel", "Додай розвіювання для команди"), Loc.T("Remove basic silence from yourself or an ally while available.", "Зніми звичайний сайленс із себе або союзника, поки доступна активація."), "platemail");
                    if (!attacks || support)
                        Add("cyclone", 480, 20, Loc.T("Dispel basic silence", "Зніми звичайний сайленс"), Loc.T("Self-Eul's provides a basic dispel. Check where you will land afterward.", "Eul’s на себе дає базове розвіювання. Оціни, де приземлишся після циклону."), "wind_lace");
                    break;
                case Threat.Control:
                case Threat.Piercing:
                case Threat.TargetLock:
                case Threat.Leash:
                    if (signal.Threat == Threat.TargetLock && !Has("sphere"))
                        Add("sphere", 840, key is "npc_dota_hero_doom_bringer" or "npc_dota_hero_legion_commander" ? 26 : 16,
                            Loc.T("Block the first targeted spell", "Заблокуй перший точковий каст"),
                            Loc.T("Linken's can block an eligible spell. Enemies can break it with another cast.", "Linken’s може заблокувати відповідну здібність. Ворог може зняти блок іншим кастом."), "ultimate_orb");
                    if ((signal.Threat is Threat.Piercing or Threat.TargetLock || losing && signal.Threat == Threat.Leash)
                        && !Has("aeon_disk"))
                        Add("aeon_disk", 720, losing ? 23 : 15, Loc.T("Survive the initial burst", "Переживи перший фокус"), Loc.T("Disk gives a window against incoming damage when triggered. Plan your escape path in advance.", "Диск дає вікно проти вхідної шкоди після спрацювання. Заздалегідь обери, куди відійти після контролю."), "vitality_booster");
                    if (signal.Threat == Threat.Control && !areaPierce && !support && !magicSave)
                        Add("black_king_bar", 540, 19, Loc.T("Engage with protection", "Заходь під захистом"), Loc.T("Activate before blockable control. Track which spell starts the fight.", "Вмикай до контролю, що блокується. Перевіряй, яка здібність почала бійку."), "ogre_axe");
                    if (signal.Threat == Threat.Control && !areaPierce && !movement && !dangerousRoot)
                        Add("force_staff", 540, 19, Loc.T("Keep an exit from control", "Залиш вихід із контролю"), Loc.T("Use it to escape initiation or save an ally from outside while movement is available.", "Використовуй для виходу з-під ініціації або сейву зовні, поки переміщення доступне."), "fluffy_hat");
                    if (support && signal.Threat is Threat.Piercing or Threat.TargetLock && !Has("aether_lens"))
                        Add("aether_lens", 600, 15, Loc.T("Stay outside catch range", "Залишайся поза зоною захоплення"), Loc.T("Extra cast range helps hold safe positioning for targeted saves or interrupts.", "Дальність допомагає тримати позицію для своїх точкових сейвів або переривань."), "energy_booster");
                    break;
                case Threat.Healing:
                    if (HasAny("spirit_vessel", "skadi")) break;
                    if (front)
                        Add("spirit_vessel", 600, 17, Loc.T("Cut enemy healing", "Обмеж відновлення"), Loc.T("Needs charges and a target without a ready dispel. Check if an ally is building Vessel.", "Потрібні заряди й ціль без готового розвіювання. Звір, чи не збирає Vessel союзник."), "urn_of_shadows");
                    if (support || !attacks)
                        Add("spirit_vessel", 480, 21, Loc.T("Shut down heal and regen", "Збий лікування й реген"), Loc.T("Check charges and target dispels. Coordinate Vessel with your team.", "Перевір заряди й розвіювання цілі. Узгодь Vessel із командою."), "urn_of_shadows");
                    if (attacks && !support)
                        Add("skadi", 960, 20, Loc.T("Reduce healing with attacks", "Обмеж лікування атаками"), Loc.T("Keep the debuff applied with right-clicks while the target is reachable.", "Підтримуй ефекти автоатаками, поки ціль доступна."), "ultimate_orb");
                    break;
                case Threat.Invisible:
                    if (state.Vision is { Dust: > 0 } or { Gem: true } || Has("dust")) break;
                    if (support && state.Vision?.Sentries == 0)
                        Add("ward_sentry", 120, 17, Loc.T("Cover the fight area with detection", "Закрий детектом точку бійки"), Loc.T("Place a Sentry in lane or near a static objective before trading.", "Постав Sentry на лінії або біля статичної цілі, де буде розмін."));
                    if (support || losing || signal.Selected)
                        Add("dust", 180, 19, Loc.T("Carry detection for fights", "Візьми детект для бійки"), Loc.T("Use Dust for mobile invisibility. Use Sentry for static zones.", "Використовуй Dust для звичайної невидимості. Для статичної зони бери Sentry."));
                    break;
                case Threat.Illusions:
                    if (HasAny("maelstrom", "mjollnir", "bfury", "radiance", "crimson_guard")) break;
                    if (attacks)
                    {
                        if (build.Core.Contains("bfury"))
                            Add("bfury", 540, 21, Loc.T("Speed up illusion clear", "Прискор зачистку копій"), Loc.T("Finish your cleave item to clear waves and illusion groups.", "Заверши свій предмет із cleave для хвиль і груп цілей."), "broadsword");
                        Add("maelstrom", 540, 20, Loc.T("Speed up illusion clear", "Прискор зачистку копій"), Loc.T("Chain lightning helps against groups if you can attack steadily.", "Ланцюгові блискавки корисні проти групи, якщо ти стабільно атакуєш."), "gloves");
                    }
                    if (front)
                        Add("crimson_guard", 720, 18, Loc.T("Shield the team from rapid hits", "Прикрий команду від частих ударів"), Loc.T("Damage block helps against many fast attacks. Check whether an ally already has Crimson.", "Блок шкоди корисний проти численних атак. Уточни, чи вже є Crimson у союзника."), "vanguard");
                    break;
                case Threat.Evasion:
                    if (key == "npc_dota_hero_enchantress") break;
                    if (attacks && (!losing || attackSave || movement) && !Has("monkey_king_bar"))
                        Add("monkey_king_bar", 900, 22, Loc.T("Hit through evasion", "Влучай крізь ухилення"), Loc.T("Pick it up when you can attack safely and misses prevent finishing the target.", "Бери, коли можеш безпечно атакувати, а промахи заважають добити ціль."), "quarterstaff", "blitz_knuckles");
                    break;
                case Threat.Mobility:
                    if (!HasAny("sheepstick", "orchid", "bloodthorn", "abyssal_blade", "gungir"))
                    {
                        if (support)
                            Add("rod_of_atos", 660, 15, Loc.T("Lock the target before escape", "Затримай ціль до відходу"), Loc.T("Root early if the escape blink is blocked and the target lacks a quick dispel.", "Дай Root заздалегідь, якщо потрібний ривок ним блокується й у цілі немає швидкого розвіювання."));
                        if (!support && key != "npc_dota_hero_antimage")
                            Add("orchid", 720, 16, Loc.T("Shut down the escape window", "Закрий вікно для ривка"), Loc.T("Silence between blinks while no dispel is ready.", "Дай сайленс між стрибками, поки немає готового розвіювання."));
                        if (!support && attacks && !hero.Ranged)
                            Add("basher", 720, 15, Loc.T("Pin the target in melee", "Утримай ціль у ближньому бою"), Loc.T("Works when you can actually start attacking before they escape.", "Підходить, якщо реально встигаєш почати атакувати ціль до її відходу."));
                        if (!attacks)
                            Add("sheepstick", 1020, 14, Loc.T("Catch with instant Hex", "Злови миттєвим Hex"), Loc.T("Save Hex for when the target is exposed and unprotected.", "Тримай Hex для моменту, коли ціль доступна й не захищена."));
                    }
                    break;
                case Threat.ManaShield:
                    if (attacks && !Has("diffusal_blade"))
                        Add("diffusal_blade", 540, 27, Loc.T("Burn Medusa's mana", "Випалюй ману Medusa"), Loc.T("On fast-attacking heroes, mana burn pressures Mana Shield. Turn away from Stone Gaze.", "На герої з частими атаками випалювання мани тисне на Mana Shield. Відвернися від Stone Gaze."), "blade_of_alacrity");
                    break;
                case Threat.Passive:
                    if (!support && attacks && !Has("silver_edge"))
                        Add("silver_edge", 1020, 24, Loc.T("Create a Break window", "Створи вікно Break"), Loc.T("Coordinate the opening hit with your team so you deal damage while the passive is disabled.", "Узгодь перший удар із командою, щоб встигнути завдати шкоди під час вимкнення пасивки."), "invis_sword");
                    break;
                case Threat.Save:
                    if (attacks && !Has("nullifier") && key is
                        "npc_dota_hero_necrolyte" or "npc_dota_hero_pugna" or "npc_dota_hero_winter_wyvern" or "npc_dota_hero_omniknight")
                        Add("nullifier", 1020, 24, Loc.T("Purge dispellable saves", "Зніми сейв, що розвіюється"), Loc.T("Nullifier counters dispellable defensive buffs. Verify the exact buff before committing.", "Nullifier потрібен проти захисного ефекту, що знімається. Звір конкретний баф перед фокусом."), "demon_edge");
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
                later = new(catalog.Data.Items[best.Key].Name, Loc.T("if the first save isn't enough", "якщо першого сейву замало"), Loc.T($"{best.Remaining:N0} gold left now", $"зараз залишилось {best.Remaining:N0} зол."));
                best = feasible;
            }
        }
        if (later is null && (underPressure || style.FavorAffordable) && state.Gold is int available
            && best.Remaining <= available && DefensiveItems.RespondsToDamage(best.Signal.Threat))
        {
            var upgrade = ranked.FirstOrDefault(option => option.Remaining > available && option.Score >= best.Score - 13
                && option.Signal.Threat == best.Signal.Threat && option.Signal.Hero == best.Signal.Hero);
            if (upgrade is not null)
                later = new(catalog.Data.Items[upgrade.Key].Name, Loc.T("if the first save isn't enough", "якщо першого сейву замало"), Loc.T($"{upgrade.Remaining:N0} gold left now", $"зараз залишилось {upgrade.Remaining:N0} зол."));
        }
        bool urgent = underPressure && (best.Signal.UnderPressure || repeatedDamage || repeatedControl);
        if (cause is null && !urgent && !best.Signal.Selected && clock < 1260 && !support && !build.Core.Contains(best.Key)
            && ranked[0].Score < 29)
            return null;
        var alternate = ranked.FirstOrDefault(o => o.Key != best.Key && o.Goal != best.Goal && o.Score >= best.Score - 10);
        var matchup = catalog.Matchup(best.Signal.Hero);
        string reason = best.Key == "ghost" && Has("black_king_bar")
            ? Loc.T($"{best.Reason} Ghost Form does not work during BKB.", $"{best.Reason} Ghost Form не діє під час BKB.")
            : best.Reason;
        return Plan(best.Key, state, $"{reason} {matchup.Tactic}", best.Parts) with
        {
            Category = Loc.T($"Against {best.Signal.Hero.Name}", $"Проти {best.Signal.Hero.Name}"),
            Summary = best.Goal,
            Purpose = best.Reason,
            Evidence = DefensiveItems.RespondsToDamage(best.Signal.Threat)
                ? PurchaseEvidence(state, best.Signal.Hero.Key) ?? Loc.T($"From enemy abilities · {EnemyMatchups.Label(best.Signal.Threat)}.", $"За здібностями суперника · {EnemyMatchups.Label(best.Signal.Threat)}.")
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
