namespace DotaCoach;

record PurchaseStep(string Name, string Condition, string? Budget = null)
{
    public string Describe() => $"Следом · {Name} — {Condition}" + (Budget is null ? "" : $" · {Budget}");
}

record struct CoachingStyle(bool EarlierWarnings, bool FavorAffordable)
{
    public string Describe() => (EarlierWarnings, FavorAffordable) switch
    {
        (true, true) => "По оценкам: раньше предупреждаю об опасности и сильнее учитываю цену.",
        (true, false) => "По оценкам: раньше предупреждаю об опасности.",
        (false, true) => "По оценкам: сильнее учитываю цену покупки.",
        _ => "Оценки подстраивают время предупреждений и приоритет доступных покупок."
    };
}

sealed partial class Coach
{
    private static FightEpisode[] RecentFights(Status state) => (state.Fights ?? [])
        .Where(fight => state.Seconds - fight.At is >= 0 and <= FightMemory.WindowSeconds).ToArray();

    private string[] CoreItems(Hero hero, Build build, Position role)
    {
        if (PersonalBuilds.TryGetValue(hero.Key, out var custom) && custom is { Length: > 0 })
            return custom.Where(catalog.Data.Items.ContainsKey).Concat(build.Core).Distinct().ToArray();
        var baseline = DefaultRole(hero);
        if (role == Position.Support && baseline != Position.Support)
            return ["arcane_boots", "force_staff", "glimmer_cape", "aether_lens"];
        if (role == Position.Mid && baseline is not (Position.Mid or Position.Carry))
            return [.. build.Core, "black_king_bar"];
        if (role == Position.Offlane && baseline != Position.Offlane)
            return [.. build.Core, "pipe"];
        return build.Core;
    }

    private Purchase? PersonalPurchase(Hero hero, Status state, Position role, string[] core, HashSet<string> owned, bool hasBoots)
    {
        if (!state.InventoryKnown || !hasBoots || state.Seconds is not (>= 300 and <= 2000) || state.Alive != true
            || state.UnderPressure || state.ShoppingPressure || state.ShoppingControl || state.Incoming
            || PersonalBuilds.TryGetValue(hero.Key, out var pinned) && pinned is { Length: > 0 }) return null;
        var profile = Profile(state, role);
        if (profile is not { Matches: >= 2 }) return null;

        bool CanBuild(string key) => !owned.Contains(key) && !owned.Any(item => Includes(item, key))
            && (!Boots.Contains(key) || key == "guardian_greaves" || owned.Contains("boots"));
        // Frequency alone is not evidence of success. Compare known outcomes at a similar game time.
        var choices = profile.Items.Where(item => item.SeenAt - state.Seconds is >= -300 and <= 300
            && item.Key is not ("ghost" or "aeon_disk" or "sphere" or "black_king_bar" or "heavens_halberd" or "pipe" or "crimson_guard")
            && CanBuild(item.Key)
            && (!OverpricedPurchases.Contains((hero.Key, catalog.Data.Items[item.Key].Name))
                || Remaining(item.Key, state) <= state.Gold)
            && (Remaining(item.Key, state) <= (state.Gold ?? 0) + 850
                || Remaining(item.Key, state) <= catalog.Data.Items[item.Key].Cost / 2))
            .Select(item => (Item: item, Evidence: History.Evidence(state, role, item.Key)))
            .Where(x => x.Evidence.Wins >= 2 && x.Evidence.Score > 0)
            .OrderByDescending(x => x.Evidence.Score).ThenBy(x => Remaining(x.Item.Key, state)).ToArray();
        if (choices.Length == 0) return null;
        var (habit, evidence) = choices[0];
        var standard = core.FirstOrDefault(CanBuild);
        if (habit.Key == standard || standard is not null && History.Evidence(state, role, standard).Score >= evidence.Score
            || standard is not null && Remaining(standard, state) <= catalog.Data.Items[standard].Cost / 4
            && Remaining(standard, state) <= state.Gold) return null;

        string why = evidence.Describe();
        return Plan(habit.Key, state, why) with
        {
            Category = "По результатам твоих игр",
            Purpose = why,
            Evidence = why,
            Alternative = standard is null ? null : $"{catalog.Data.Items[standard].Name} · базовый вариант"
        };
    }

    private Purchase AddPurchasePlan(Purchase buy, Hero hero, Status state, Build build, Position role, Threat threat,
        bool magicAttackRisk, bool movementRisk)
    {
        if (!state.InventoryKnown || state.Seconds is not >= 180) return buy;
        var fights = RecentFights(state);
        int control = fights.Count(fight => fight.Controlled);
        int severe = fights.Count(fight => fight.Severe);
        string? fought = control >= 2 ? $"Контроль замечен в {control} разменах за 3 мин."
            : severe >= 2 ? $"За 3 мин. зафиксировано тяжёлых разменов: {severe}." : null;
        string? evidence = fought is null ? buy.Evidence
            : buy.Evidence is null ? fought : $"{buy.Evidence} {fought}";
        if (UseHistory && buy.ItemKey is string historicalItem && buy.Category != "По результатам твоих игр")
        {
            var history = History.Evidence(state, role, historicalItem);
            if (history.WithCount + history.WithoutCount > 0)
                evidence = string.IsNullOrEmpty(evidence) ? history.Describe() : $"{evidence} {history.Describe()}";
        }
        var follow = buy.FollowUp;
        if (follow is null && buy.ItemKey is string now)
        {
            var owned = state.Items.ToHashSet(StringComparer.Ordinal);
            var core = CoreItems(hero, build, role);
            var next = core.FirstOrDefault(key => key != now && !Includes(now, key)
                && !owned.Contains(key) && !owned.Any(item => Includes(item, key))
                && !(Boots.Contains(key) && key != "guardian_greaves" && (Boots.Contains(now) || Boots.Any(owned.Contains)))
                && !(state.Seconds >= 1680 && key == core[0] && core.Skip(1).Any(owned.Contains)));
            if (next is not null)
            {
                int remaining = Remaining(next, state);
                follow = new(catalog.Data.Items[next].Name, buy.Category.StartsWith("Против ", StringComparison.Ordinal)
                    ? "вернись к сборке, если сейва хватает" : "после текущей покупки",
                    remaining == 0 ? "компоненты уже есть" : $"по текущим вещам {remaining:N0} зол.");
            }
        }

        return buy with { Evidence = evidence, FollowUp = follow,
            SaveCheck = CheckSave(state, threat, fights.LastOrDefault(), magicAttackRisk, movementRisk) };
    }

    private string? CheckSave(Status state, Threat threat, FightEpisode? encounter, bool magicAttackRisk, bool movementRisk)
    {
        if (encounter is null && !state.UnderPressure && !state.ShoppingPressure) return null;
        string[] candidates = threat switch
        {
            Threat.Physical when !magicAttackRisk => ["ghost", "pavise", "solar_crest"],
            Threat.Physical => ["pavise", "solar_crest"],
            Threat.Magic or Threat.MagicAttacks => ["glimmer_cape", "black_king_bar", "pipe"],
            Threat.Silence => ["manta", "lotus_orb", "cyclone", "guardian_greaves"],
            Threat.Piercing or Threat.Leash => ["aeon_disk"],
            Threat.TargetLock => ["sphere", "aeon_disk"],
            Threat.Control when !movementRisk => ["black_king_bar", "aeon_disk", "force_staff", "hurricane_pike"],
            _ => []
        };
        var current = DefensiveItems.Read(state);
        var save = candidates.Select(key => current.FirstOrDefault(item => item.Item == key)).OfType<SaveSnapshot>().FirstOrDefault();
        if (save is null) return null;

        string name = catalog.Data.Items[save.Item].Name;
        var before = encounter?.Saves?.FirstOrDefault(item => item.Item == save.Item);
        if (save.Location != "инвентарь")
            return $"{name} вне активных слотов. Подготовь к следующему размену.";
        if (save.Cooldown is > 0 and int seconds)
            return $"{name} на перезарядке ещё {seconds} с.";
        if (before is { Location: not "инвентарь" })
            return $"Перед замеченной потерей HP {name} был вне активных слотов.";
        if (save.Ready)
            return $"{name} готов. Сохрани на ключевой момент размена.";
        if (before?.Cooldown is > 0)
            return $"В начале последнего размена {name} был на перезарядке.";
        return null;
    }
}
