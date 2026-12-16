using System.IO;
using System.Reflection;
using System.Text.Json;

namespace DotaCoach;

record Hero(int Id, string Key, string Name, string[] Roles, bool Ranged, string[] Aliases, int? PrimaryAttribute = null)
{
    public override string ToString() => Name;
}

record Item(string Name, int Cost, string[] Components, int Id, string[][]? Recipes = null);
record CatalogData(Hero[] Heroes, Dictionary<string, Item> Items);
record Build(string[] Core, string Tip);
record Status(string Hero, int? Seconds, int? Gold, int? Health, int? Mana, bool? Alive,
    string[] Items, bool InventoryKnown, string? Ultimate, int? UltimateCooldown, int? Level,
    string? Side = null, int? X = null, int? Y = null, int? LastHits = null, int? SkillPoints = null,
    int? BuybackCost = null, int? BuybackCooldown = null, int? WandCharges = null, int? TeleportCharges = null,
    bool? Silenced = null, bool? Stunned = null,
    string[]? ReadyItems = null, bool? Muted = null, bool UnderPressure = false,
    bool? Hexed = null, bool? Rooted = null, bool Harassed = false, int RecentControls = 0,
    double? RecentFarmRate = null, bool ShoppingPressure = false, bool ShoppingControl = false, bool ShoppingSilence = false, string[]? ReadySpells = null, int? MaxMana = null, bool Paused = false, int? RespawnSeconds = null, int? AncientHp = null, bool BaseUnderAttack = false, bool TeleportReady = false, MapUnit[]? Units = null, Rotation? Gank = null, string?[]? ReadySlots = null, string? RescueAlly = null, int? ChargedSlot = null, double LossPerSecond = 0, bool Incoming = false, int SilenceDeaths = 0,
    Dictionary<string,string>? ItemLocations = null, Dictionary<string,int>? Cooldowns = null, bool MapFeed = false,
    double WalkSpeed = 310, double Vx = 0, double Vy = 0, string[]? SeenEnemies = null,
    EnemyPressure[]? EnemyPressure = null, int? OccupiedSlots = null, VisionStock? Vision = null, bool? Turbo = null,
    Dictionary<string, int>? AbilityLevels = null, string? UpgradeUltimate = null,
    FightEpisode[]? Fights = null, EnemySight[]? EnemySightings = null);
record Purchase(string Title, string Detail, string Why, string Category = "Покупка", int? Shortfall = null,
    string? Summary = null, string? Alternative = null, string? Evidence = null, string? Purpose = null,
    string? ItemKey = null, PurchaseStep? FollowUp = null, string? SaveCheck = null, string[]? StarterItems = null);
record Advice(Purchase Buy, string Action, string Why, string? Voice, bool Urgent = false, string? ActionItem = null,
    bool OffersGank = false, bool Laning = false, bool ShowReason = false);
record DraftContext(string? MatchId, int[] Allies, int[] Enemies, int[] Bans, bool Drafting, bool SelectingHero = false, string? Side = null,
    bool? Picking = null, int? ActiveTeam = null, bool Strategy = false);

enum Position { Auto, Carry, Mid, Offlane, Support }
enum Threat { Auto, Magic, Silence, Physical, Healing, Invisible, Illusions, Evasion, Mobility, Control,
    Piercing, TargetLock, Leash, MagicAttacks, ManaShield, Passive, Save }

sealed class Catalog
{
    public CatalogData Data { get; }
    public Dictionary<string, Build> Builds { get; } = new();
    public IReadOnlyDictionary<string, EnemyMatchup> Matchups { get; } = EnemyMatchups.Load();
    public static Stream Open(string name) =>
        Assembly.GetExecutingAssembly().GetManifestResourceStream("DotaCoach.Data." + name)
        ?? throw new InvalidDataException("Missing resource " + name);

    public Catalog()
    {
        using var data = Open("catalog.json");
        Data = JsonSerializer.Deserialize<CatalogData>(data, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new InvalidDataException("Empty catalog");
        using var rows = new StreamReader(Open("builds.txt"));
        while (rows.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var fields = line.Split('|', 3);
            Builds.Add("npc_dota_hero_" + fields[0], new(fields[1].Split(' '), fields[2]));
        }
    }

    public Hero? Find(string key) => Data.Heroes.FirstOrDefault(hero => hero.Key == key);

    public Hero? Find(int id) => Data.Heroes.FirstOrDefault(hero => hero.Id == id);

    public Hero? Search(string text) => Data.Heroes.FirstOrDefault(hero =>
        string.Equals(hero.Name, text, StringComparison.OrdinalIgnoreCase) ||
        hero.Aliases.Contains(text, StringComparer.OrdinalIgnoreCase) ||
        string.Equals(hero.Key["npc_dota_hero_".Length..], text.Replace(' ', '_'), StringComparison.OrdinalIgnoreCase));

    public EnemyMatchup Matchup(Hero enemy) => Matchups.TryGetValue(enemy.Key, out var profile)
        ? profile : new(EnemyMatchups.Fallback(enemy), "Проверь дистанцию и держи ключевой ответ на следующий заход.");
}

static class Gsi
{
    public static JsonElement Field(this JsonElement node, string key) =>
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty(key, out var value) ? value : default;
    public static string? Str(this JsonElement node, string key) =>
        node.Field(key) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;
    public static int? Num(this JsonElement node, string key) =>
        node.Field(key) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt32(out int number)
            ? number : null;
    public static bool? Bool(this JsonElement node, string key) => node.Field(key).ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null
    };

    public static Status? Parse(JsonElement data)
    {
        var hero = data.Field("hero");
        var map = data.Field("map");
        var player = data.Field("player");
        var heroName = hero.Str("name");
        if (heroName is null || !heroName.StartsWith("npc_dota_hero_", StringComparison.Ordinal)
            || IsEnded(map)
            || player.Str("activity") is "menu" or "spectating"
            || player.Str("team_name") is "spectator" or "spectators")
            return null;

        var inventory = data.Field("items");
        var items = new List<string>();
        var ready = new List<string>();
        var locations = new Dictionary<string,string>();
        var cooldowns = new Dictionary<string,int>();
        var slots = new string?[6];
        int? wand = null;
        int? chargedSlot = null;
        int? tp = null;
        bool tpReady = false;
        int activeSlotCount = 0, observerWards = 0, sentries = 0, dust = 0;
        bool gem = false;
        if (inventory.ValueKind == JsonValueKind.Object)
        {
            foreach (var slot in inventory.EnumerateObject())
            {
                var name = slot.Value.Str("name");
                if (slot.Name is "teleport0" or "teleport")
                {
                    if (name == "item_tpscroll")
                    {
                        tp = slot.Value.Num("charges");
                        tpReady = tp > 0 && slot.Value.Bool("can_cast") == true && slot.Value.Num("cooldown") == 0;
                    }
                    else if (name is "" or "empty" or "item_empty") tp = 0;
                }
                if (!slot.Name.StartsWith("slot") && !slot.Name.StartsWith("stash")) continue;
                if (name?.StartsWith("item_", StringComparison.Ordinal) == true && name != "item_empty")
                {
                    items.Add(name[5..]);
                    string key = name[5..];
                    bool active = slot.Name.Length == 5 && slot.Name[4] is >= '0' and <= '5';
                    if (active)
                    {
                        activeSlotCount++;
                        int charges = Math.Max(0, slot.Value.Num("charges") ?? 1);
                        if (key is "ward_observer" or "ward_dispenser") observerWards += charges;
                        if (key == "ward_sentry") sentries += charges;
                        if (key == "ward_dispenser") sentries += Math.Max(0, slot.Value.Num("secondary_charges") ?? 0);
                        if (key == "dust") dust += charges;
                        if (key == "gem") gem = true;
                    }
                    if (active || !locations.ContainsKey(key))
                        locations[key] = active ? "инвентарь" : slot.Name.StartsWith("stash") ? "тайник" : "рюкзак";
                    if (active && slot.Value.Num("cooldown") is int cd) cooldowns[key] = cd;
                    if (slot.Name.Length == 5 && slot.Name[4] is >= '0' and <= '5')
                    {
                        if (slot.Value.Bool("can_cast") == true && slot.Value.Num("cooldown") == 0)
                        {
                            ready.Add(name[5..]);
                            slots[slot.Name[4] - '0'] = name[5..];
                            if (name is "item_magic_wand" or "item_magic_stick" && slot.Value.Num("charges") is int charges && charges > (wand ?? -1))
                            {
                                wand = charges;
                                chargedSlot = slot.Name[4] - '0';
                            }
                        }
                    }
                }
            }
        }
        var owner = player.Num("player_slot");
        var couriers = data.Field("couriers");
        if (owner.HasValue && couriers.ValueKind == JsonValueKind.Object)
        {
            foreach (var courier in couriers.EnumerateObject())
            {
                if (courier.Value.Num("owner") != owner) continue;
                var carried = courier.Value.Field("items");
                if (carried.ValueKind != JsonValueKind.Object) continue;
                foreach (var part in carried.EnumerateObject())
                    if (part.Value.Str("name") is string name && name.StartsWith("item_") && name != "item_empty")
                    { items.Add(name[5..]); locations.TryAdd(name[5..], "курьер"); }
            }
        }
        string? ultimateName = null;
        int? cooldown = null;
        var spells = new List<string>();
        var abilityLevels = new Dictionary<string, int>(StringComparer.Ordinal);
        string? upgradeUltimate = null;
        var abilities = data.Field("abilities");
        if (abilities.ValueKind == JsonValueKind.Object)
        {
            foreach (var entry in abilities.EnumerateObject())
            {
                var ability = entry.Value;
                if (ability.Str("name") is string knownAbility && ability.Num("level") is int abilityLevel)
                {
                    abilityLevels[knownAbility] = Math.Max(0, abilityLevel);
                    if (ability.Bool("ultimate") == true) upgradeUltimate ??= knownAbility;
                }
                if (ability.Bool("can_cast") == true && ability.Bool("passive") == false && ability.Num("level") > 0
                    && ability.Num("cooldown") == 0 && ability.Num("charges") != 0 && ability.Str("name") is string spell)
                    spells.Add(spell);
                if (ultimateName is not null || ability.Bool("ultimate") != true || ability.Bool("passive") == true || (ability.Num("level") ?? 0) <= 0)
                    continue;
                cooldown = ability.Num("cooldown");
                ultimateName = ability.Str("name");
            }
        }
        var side = Side(player);
        var fort = side switch
        {
            "radiant" => data.Field("buildings").Field("radiant").Field("dota_goodguys_fort"),
            "dire" => data.Field("buildings").Field("dire").Field("dota_badguys_fort"),
            _ => default
        };
        int? gold = player.Num("gold");
        if (gold is null && player.Num("gold_reliable") is >= 0 and int reliable
            && player.Num("gold_unreliable") is >= 0 and int unreliable)
            gold = (int)Math.Min(int.MaxValue, (long)reliable + unreliable);
        return new(heroName, map.Num("clock_time"), gold, Percent(hero, "health"), Percent(hero, "mana"),
            hero.Bool("alive"), items.ToArray(), inventory.ValueKind == JsonValueKind.Object,
            ultimateName, cooldown, hero.Num("level"), Side(player), hero.Num("xpos"), hero.Num("ypos"),
            player.Num("last_hits") ?? player.Num("lasthits"), hero.Num("ability_points"),
            hero.Num("buyback_cost") ?? player.Num("buyback_cost"),
            hero.Num("buyback_cooldown") ?? player.Num("buyback_cooldown"), wand, tp,
            hero.Bool("silenced"), hero.Bool("stunned"), ready.ToArray(), hero.Bool("muted"),
            Hexed: hero.Bool("hexed"), Rooted: hero.Bool("rooted"), ReadySpells: spells.ToArray(), MaxMana: hero.Num("max_mana"),
            Paused: map.Bool("paused") == true, RespawnSeconds: hero.Num("respawn_seconds"), AncientHp: fort.Num("health"), TeleportReady: tpReady, Units: TeamMap.Read(data.Field("minimap")), ReadySlots: slots, ChargedSlot: chargedSlot, ItemLocations: locations, Cooldowns: cooldowns,
            MapFeed: data.Field("minimap").ValueKind == JsonValueKind.Object,
            OccupiedSlots: inventory.ValueKind == JsonValueKind.Object ? activeSlotCount : null,
            Vision: inventory.ValueKind == JsonValueKind.Object ? new(observerWards, sentries, dust, gem) : null,
            Turbo: map.Num("game_mode") is int mode ? mode == 23 : null,
            AbilityLevels: abilityLevels, UpgradeUltimate: upgradeUltimate);
    }

    public static DraftContext? Draft(JsonElement data, Catalog? catalog = null)
    {
        var map = data.Field("map");
        var phase = map.Str("game_state");
        if (phase is null || IsEnded(map))
            return null;
        var player = data.Field("player");
        if (player.Str("activity") == "spectating" || player.Str("team_name") is "spectator" or "spectators")
            return null;
        bool drafting = phase is "DOTA_GAMERULES_STATE_HERO_SELECTION" or "DOTA_GAMERULES_STATE_STRATEGY_TIME"
            or "DOTA_GAMERULES_STATE_TEAM_SHOWCASE";
        var draft = data.Field("draft");
        var side = Side(player);
        var radiant = draft.Field("team2");
        var dire = draft.Field("team3");
        if (side is null && radiant.Bool("home_team") != dire.Bool("home_team"))
        {
            if (radiant.Bool("home_team") == true) side = "radiant";
            else if (dire.Bool("home_team") == true) side = "dire";
        }
        bool matchHasSide = side is "radiant" or "dire";
        var id = map.Field("matchid");
        var matchId = map.Str("matchid") ?? (id.ValueKind == JsonValueKind.Number ? id.GetRawText() : null);
        int ownTeam = side == "radiant" ? 2 : 3;
        var allies = matchHasSide ? Picks(ownTeam == 2 ? radiant : dire, "pick") : [];
        var enemies = matchHasSide ? Picks(ownTeam == 2 ? dire : radiant, "pick") : [];
        bool selecting = phase == "DOTA_GAMERULES_STATE_HERO_SELECTION";
        if (catalog is not null && matchHasSide && !selecting && (drafting || map.Num("clock_time") is < 30))
        {
            var units = TeamMap.Read(data.Field("minimap"));
            IEnumerable<int> Markers(int team) => units.Where(unit => unit.Team == team && !unit.Tower)
                .Select(unit => catalog.Find(unit.Key)).OfType<Hero>().Select(hero => hero.Id);
            allies = allies.Concat(Markers(ownTeam)).Distinct().Take(5).ToArray();
            enemies = enemies.Concat(Markers(5 - ownTeam)).Distinct().Take(5).ToArray();
        }
        return new(matchId is "0" ? null : matchId, allies, enemies,
            [.. Picks(radiant, "ban"), .. Picks(dire, "ban")], drafting, selecting, side,
            draft.Bool("pick"), draft.Num("activeteam"), phase == "DOTA_GAMERULES_STATE_STRATEGY_TIME");
    }

    public static bool IsEnded(JsonElement map) =>
        map.Str("game_state") is "DOTA_GAMERULES_STATE_POST_GAME" or "DOTA_GAMERULES_STATE_DISCONNECT";

    private static int[] Picks(JsonElement team, string kind) => Enumerable.Range(0, 7)
        .Select(index => team.Num($"{kind}{index}_id") ?? 0)
        .Where(id => id is > 0 and < 500)
        .Distinct().ToArray();

    private static string? Side(JsonElement player) =>
        player.Str("team_name")?.ToLowerInvariant() switch
        {
            "radiant" or "goodguys" or "team2" => "radiant",
            "dire" or "badguys" or "team3" => "dire",
            _ => player.Num("team") switch { 2 => "radiant", 3 => "dire", _ => null }
        };

    private static int? Percent(JsonElement hero, string key)
    {
        if (hero.Num(key + "_percent") is int percent) return Math.Clamp(percent, 0, 100);
        if (hero.Num(key) is int amount && hero.Num("max_" + key) is > 0 and int max)
            return (int)Math.Clamp(amount * 100.0 / max, 0, 100);
        return null;
    }
}

sealed partial class Coach(Catalog catalog)
{
    public PlayHistory History { get; set; } = PlayHistory.Empty;
    public bool UseHistory { get; set; } = true;
    public IReadOnlyDictionary<string, string[]> PersonalBuilds { get; set; } = new Dictionary<string, string[]>();
    public IReadOnlySet<(string Hero, string Item)> OverpricedPurchases { get; set; } = new HashSet<(string, string)>();

    public PlayProfile? Profile(Status state, Position role) =>
        UseHistory ? History.For(state.Hero, role, state.Turbo) : null;

    private static readonly string[] Boots =
        ["arcane_boots", "tranquil_boots", "phase_boots", "power_treads", "travel_boots", "travel_boots_2", "guardian_greaves", "boots_of_bearing"];

    public Position DefaultRole(Hero hero)
    {
        var first = hero.Roles.FirstOrDefault();
        return first switch
        {
            "Support" => Position.Support,
            "Initiator" or "Durable" => Position.Offlane,
            "Nuker" or "Escape" when !hero.Roles.Contains("Support") => Position.Mid,
            "Disabler" when hero.Roles.Contains("Support") => Position.Support,
            "Pusher" when !hero.Roles.Contains("Carry") => Position.Offlane,
            _ => Position.Carry
        };
    }

    public Advice Explain(Hero hero, Status state, Position role, Threat threat, Hero? focus = null, MatchupSignal[]? matchups = null, DeathCause? cause = null, OpeningContext? opening = null, CoachingStyle style = default)
    {
        var build = catalog.Builds[hero.Key];
        var actualRole = role == Position.Auto ? DefaultRole(hero) : role;
        var inGameTime = state.Seconds ?? 0;
        var reserve = inGameTime >= 1500 && state.BuybackCooldown == 0 && state.BuybackCost is > 0 and int cost
            && state.Gold.HasValue ? Math.Min(cost, Math.Max(0, state.Gold.Value)) : 0;
        var buyingState = state with { Gold = state.Gold - reserve };
        var liveThreat = cause is null ? threat : matchups?.FirstOrDefault()?.Threat ?? Threat.Auto;
        bool magicAttacks = liveThreat == Threat.MagicAttacks || threat == Threat.MagicAttacks || matchups?.Any(s =>
            s.Threat == Threat.MagicAttacks && (s.Selected || s.UnderPressure)) == true;
        bool movementRisk = matchups?.Any(s => s.Threat == Threat.Leash && (s.Selected || s.UnderPressure || s.Hero == focus)
            && s.Hero.Key is "npc_dota_hero_slark" or "npc_dota_hero_bloodseeker" or "npc_dota_hero_puck") == true;
        var lane = opening is not null && state.Seconds is <= 480 ? Opening(hero, state, actualRole, opening) : null;
        var purchaseThreat = threat == Threat.Auto && cause is null && matchups is not { Length: > 0 }
            && RecentFights(state).Count(fight => fight.Controlled) >= 2 ? Threat.Control : threat;
        var purchase = lane?.Buy ?? ChoosePurchase(hero, buyingState, build, role, actualRole, purchaseThreat,
            focus, matchups, magicAttacks, movementRisk, cause, style);
        if (lane?.Buy is null)
            purchase = AddPurchasePlan(purchase, hero, buyingState, build, actualRole, purchaseThreat, magicAttacks, movementRisk);
        if (cause is DeathCause feedback)
            purchase = purchase with { Evidence = $"Твоя оценка: {feedback.Label()}." +
                (purchase.Evidence is null ? "" : $" {purchase.Evidence}") };
        if (cause is null && matchups is not { Length: > 0 } && state.SilenceDeaths >= 2 && state.Seconds >= 480 && !state.Items.Any(k => k is "lotus_orb" or "guardian_greaves" or "cyclone" or "wind_waker" or "manta" or "black_king_bar"))
        {
            var counter = build.Core.Contains("manta") ? "manta" : actualRole == Position.Support ? "lotus_orb" : "black_king_bar";
            purchase = Plan(counter, state with { Gold = state.Gold - reserve }, $"Перед {state.SilenceDeaths} смертями наблюдался сайленс. Проверь, снимается ли эффект у соперника.")
                with { Category = "Повторный сайленс" };
        }
        if (reserve > 0)
            purchase = purchase with { Why = $"Выкуп: отложено {reserve:N0} зол. {purchase.Why}" };
        var knownLive = state.Alive == true;
        bool CanUse(string item) => state.Stunned != true && state.Hexed != true && state.Muted != true
            && state.ReadyItems?.Contains(item) == true;
        bool canUseStick = (state.WandCharges is >= 6 || (state.Health <= 14 && state.UnderPressure && state.WandCharges > 0)) && (CanUse("magic_wand") || CanUse("magic_stick"));
        string stickItem = state.ChargedSlot is >= 0 and < 6 && state.ReadySlots is { Length: 6 } slots ? slots[state.ChargedSlot.Value]! : CanUse("magic_wand") ? "magic_wand" : "magic_stick";
        int pressureThreshold = style.EarlierWarnings ? 44 : 39;
        bool dangerouslyLow = knownLive && inGameTime > 0
            && (state.Health is <= 27 || (state.Health <= pressureThreshold && state.UnderPressure) || (state.Health <= 54 && state.LossPerSecond >= 16))
            && (hero.Key != "npc_dota_hero_huskar" || state.UnderPressure && state.Health <= 20)
            && (hero.Key != "npc_dota_hero_medusa" || state.Mana <= 12 && state.UnderPressure);
        if (state.Paused)
            return new(purchase, "Игра на паузе", "Можно проверить покупку и состояние предметов перед продолжением.", null);
        if (state.Alive == false && state.BaseUnderAttack)
            return new(purchase, "Атакуют трон", state.BuybackCooldown == 0 && state.BuybackCost > 0 && state.Gold >= state.BuybackCost
                ? "Выкуп доступен. Проверь, успеешь ли защитить трон вместе с командой."
                : "Проверь время возрождения и кто ещё может защитить базу.", null, true);
        if (state.Alive == false && state.RespawnSeconds > 0)
            return new(purchase, $"Возрождение через {state.RespawnSeconds} с", "Проверь следующую покупку и безопасное место для выхода.", null);
        if (state.Alive == false)
            return new(purchase, "Спланируй выход с базы", "Посмотри, какую волну можно принять после возрождения и кто может тебя прикрыть.", null);
        if (knownLive && (state.Stunned == true || state.Hexed == true)
            && (state.UnderPressure || state.Health is <= 55 || state.RecentControls >= 2))
            return new(purchase, "Отойди после стана", "Как вернётся управление, шагни за союзника или к башне. Сохрани защитную кнопку на следующий контроль.", "health", true);
        if (dangerouslyLow && canUseStick)
            return new(purchase, "Жми стики", $"Зарядов: {state.WandCharges}. Восстанови здоровье и выходи из размена.", "stick", true, stickItem);
        if (knownLive && state.Silenced == true)
        {
            if (CanUse("manta"))
                return new(purchase, "Жми Манту", "Сними обычный сайленс, если без способности не получится выйти.", "manta", true, "manta");
            if (CanUse("black_king_bar") && !(CanUse("guardian_greaves") || CanUse("lotus_orb")) && (dangerouslyLow || state.Health is <= 60))
                return new(purchase, "Жми БКБ", "На тебе сайленс и здоровье просело. Защита даст окно отбиться или выйти, если этот эффект развеивается.", "bkb", true, "black_king_bar");
            if (new[] { "guardian_greaves", "lotus_orb", "cyclone", "wind_waker" }.FirstOrDefault(CanUse) is string dispel)
                return new(purchase, "Сними сайленс", "У тебя готов предмет на развеивание. Используй его, если он поможет выйти из фокуса.", "dispel", true, dispel);
        }
        if (knownLive && state.UnderPressure && state.Health <= 48 && state.Stunned != true && state.Hexed != true)
        {
            if (!movementRisk && state.Rooted != true && state.Silenced != true && state.ReadySpells is { } spells)
            {
                foreach (var escape in Escapes)
                    if (spells.Contains(escape.Key))
                        return new(purchase, escape.Value, "Выбери безопасную точку за союзниками или у своей башни.", null, true);
            }
            if (CanUse("guardian_greaves") && state.Health <= 35)
                return new(purchase, "Жми гривсы", "Здоровье падает. Гривсы готовы и восстановят здоровье и ману.", "greaves", true, "guardian_greaves");
            if (CanUse("mekansm") && state.Health <= 35)
                return new(purchase, "Жми Меку", "Мека готова. Восстанови здоровье себе и союзникам рядом.", "heal", true, "mekansm");
            if (CanUse("faerie_fire") && state.Health <= 20)
                return new(purchase, "Жми Faerie Fire", "Мгновенное лечение даст время выйти из размена.", "heal", true, "faerie_fire");
            if (CanUse("glimmer_cape") && (magicAttacks || liveThreat == Threat.Magic))
                return new(purchase, "Глиммер на себя", "Дай себе магический барьер перед следующей порцией урона.", null, true, "glimmer_cape");
            if (liveThreat == Threat.Physical && !magicAttacks && CanUse("ghost"))
                return new(purchase, "Ghost на себя", "При фокусе физическими атаками используй Ghost. Учитывай входящий магический урон.", null, true, "ghost");
            if (movementRisk)
                return new(purchase, "Проверь ограничение движения", "Проверь Rupture, Pounce или Dream Coil перед рывком. Если эффект активен, попроси прикрыть.", null, true);
            if ((CanUse("force_staff") || CanUse("hurricane_pike")) && state.Rooted != true)
                return new(purchase, "Форс на себя", "Развернись к безопасной точке перед применением.", null, true, CanUse("force_staff") ? "force_staff" : "hurricane_pike");
        }
        if (dangerouslyLow && state.Silenced != true && MatchIntel.Area(state) == "своя база")
            return new(purchase, "Восстанови здоровье", "Дойди до фонтана и дождись регена перед выходом.", "heal", true);
        if (dangerouslyLow)
            return new(purchase, "Отойди", "Выйди из размена и восстанови здоровье в безопасной зоне.", "health", true);
        if (knownLive && state.BaseUnderAttack)
        {
            bool canReturn = state.TeleportReady && state.Rooted != true && state.Muted != true && state.Stunned != true && state.Hexed != true
                && !state.UnderPressure && MatchIntel.Area(state) != "своя база";
            return new(purchase, "Защити трон", canReturn
                ? "Трон теряет здоровье. Телепорт готов — выбери безопасную точку на базе."
                : "Трон теряет здоровье. Проверь подход к базе и кто может помочь с защитой.", null, true);
        }
        if (knownLive && inGameTime >= 35 && state.Incoming && !state.UnderPressure)
            return new(purchase, "Проверь миникарту", "Две или больше видимых вражеских отметок приблизились. Проверь, куда они идут, и оставь путь к башне.", null);
        if (knownLive && inGameTime > 780 && state.UnderPressure && state.Health is <= 62 && !(hero.Key == "npc_dota_hero_medusa" && state.Mana <= 22))
            return new(purchase, "Сбрось фокус",
                "Разорви дистанцию через деревья или к своей команде. Возвращайся после восстановленного здоровья и пока у врага ключевой контроль на перезарядке.",
                "health", true);
        if (knownLive && inGameTime > 0 && state.MaxMana != 0 && hero.Key != "npc_dota_hero_huskar" && state.Mana is <= 22 && (hero.Key == "npc_dota_hero_medusa" || actualRole != Position.Carry || hero.Key == "npc_dota_hero_storm_spirit"))
        {
            if (CanUse("arcane_boots"))
                return new(purchase, "Жми арканы", "Arcane Boots готовы. Оставь восстановленную ману на выход или ключевую способность.", "arcane", true, "arcane_boots");
            if (CanUse("guardian_greaves"))
                return new(purchase, "Жми гривсы", "Greaves готовы и восстановят ману. Проверь, кого ещё можно зацепить рядом.", "greaves", true, "guardian_greaves");
            if (canUseStick)
                return new(purchase, "Жми стики", $"Зарядов: {state.WandCharges}. Они дадут ману для следующей кнопки.", "stick", true, stickItem);
            if (CanUse("enchanted_mango"))
                return new(purchase, "Съешь манго", "Манго готово и сразу пополнит ману.", "mana", true, "enchanted_mango");
            if (CanUse("clarity") && !state.UnderPressure && !state.Harassed)
                return new(purchase, "Выпей Clarity", "Пока есть безопасное окно, восстанови ману за своей волной.", "mana", false, "clarity");
            return new(purchase, "Восстанови ману", "Сохрани ресурс на выход или ключевую способность. Найди безопасное окно для регена.", "mana", true);
        }
        if (lane is not null)
            return new(purchase, lane.Heading, lane.Position, null, Laning: true);
        if (state.Seconds is < 0)
            return new(purchase, "Подготовься к линии", actualRole == Position.Support
                ? "Согласуй первый вард и расходники с напарником. Выбери безопасный подход к руне."
                : "Проверь, против кого стоишь. Возьми реген и обозначь союзнику, где начинаешь.", null);
        if (!state.UnderPressure && !state.Harassed && state.RecentControls == 0 && inGameTime is >= 300 and <= 322 && actualRole == Position.Support)
            return new(purchase, "Проверь осадного крипа", "Если линия свободна и союзник рядом, можно вместе ударить по башне. Под угрозой сначала обезопась подход.", null);
        if (knownLive && state.RecentControls >= 2)
            return new(purchase, "Следующий заход из укрытия",
                "Тебя несколько раз поймали контролем. Покажись после инициации союзника или после того, как соперник потратит стан. Держи путь отхода.", null);
        if (knownLive && inGameTime is >= 60 and <= 780 && (state.UnderPressure || state.Harassed)
            && state.Health is <= 75)
            return new(purchase, "Сохрани линию",
                actualRole == Position.Support
                    ? "Сместись за деревья, восстановись и прикрой кора с безопасного угла. Выходи в размен вместе с ним."
                    : "Отдай опасного дальнего крипа, восстановись и добивай ближе к башне. Попроси саппорта помочь перетянуть волну.", null);
        if (knownLive && state.ItemLocations is { } stored)
            foreach (var key in new[] { "black_king_bar", "manta", "blink", "glimmer_cape", "force_staff" })
                if (stored.TryGetValue(key, out var where) && where != "инвентарь")
                    return new(purchase, $"{catalog.Data.Items[key].Name} · {where}", where == "тайник"
                        ? "До следующего захода забери предмет или закажи доставку." : where == "курьер" ? "Предмет у твоего курьера. Дождись доставки перед заходом." : "Переложи предмет в активный слот и дождись готовности.", null);
        if (inGameTime >= 35 && state.RescueAlly is string allyKey && catalog.Find(allyKey) is Hero endangered &&
            actualRole is Position.Support or Position.Offlane or Position.Mid)
        {
            var save = new[] { "glimmer_cape", "force_staff", "lotus_orb", "mekansm", "guardian_greaves" }.FirstOrDefault(CanUse);
            if (save is not null)
                return new(purchase, $"Прикрой {endangered.Name}", $"Рядом с союзником несколько видимых врагов. Готов {catalog.Data.Items[save].Name}. Оцени, можешь ли прикрыть с безопасной позиции.", null, ActionItem: save);
            if (state.Silenced != true && state.ReadySpells?.Any(spell => spell is "axe_berserkers_call" or
                "lion_impale" or "earthshaker_fissure" or "sven_storm_bolt" or "shadow_shaman_shackles") == true)
                return new(purchase, $"Проверь подход к {endangered.Name}", "Рядом видны несколько врагов. Если начнётся драка, у тебя готов контроль.", null);
        }
        if (state.Gank is { } gank && catalog.Find(gank.Target) is Hero target && catalog.Find(gank.Ally) is Hero ally
            && !(actualRole == Position.Carry && inGameTime < 900 && StalledFarm(state, actualRole))
            && !(state.UltimateCooldown > 28 && actualRole is Position.Offlane or Position.Mid))
        {
            if (actualRole is Position.Carry or Position.Mid && purchase.Shortfall is > 0 and <= 350
                && build.Core.Any(key => catalog.Data.Items[key].Name == purchase.Title))
                return new(purchase, $"До {purchase.Title} — {purchase.Shortfall} зол.", "Добери безопасную волну и перепроверь цель после покупки.", null);
            return new(purchase, $"Ганг: {target.Name} · {gank.Area}", $"Рядом {ally.Name}. По видимым отметкам с тобой {gank.NearbyAllies + 1} против {gank.NearbyEnemies}. Проверь подход {gank.Route} и готовность союзника.", null, OffersGank: true);
        }
        if (knownLive && inGameTime >= 480 && state.UltimateCooldown is > 28
            && actualRole is Position.Support or Position.Offlane
            && hero.Key is not "npc_dota_hero_rubick")
            return new(purchase, "Сверься с кулдауном ульта", $"Готов через {state.UltimateCooldown} сек. До этого держись за союзником или протолкни безопасную волну.", "cooldown");
        if (reserve > 0 && state.Gold - reserve < 1500)
            return new(purchase, "Оставь золото на выкуп", $"Выкуп стоит {state.BuybackCost:N0}. На покупки сейчас можно потратить {state.Gold - reserve:N0}.", null);
        if (state.TeleportCharges == 0 && inGameTime >= 540 && !state.Items.Any(x => x is "travel_boots" or "travel_boots_2"))
            return new(purchase, "Пополнить телепорт", "Проверь запас свитков перед тем, как уйти далеко от команды или базы.", null);
        if (knownLive && inGameTime >= 600 && MatchIntel.Area(state) == "вражеская база" && state.Health is < 65)
            return new(purchase, "Проверь путь отхода с базы", "Прежде чем давить дальше с неполным здоровьем, проверь, где волна, кто из союзников рядом и как выйти.", null);
        if (knownLive && !state.UnderPressure && inGameTime >= 240 && state.UltimateCooldown is >= 5 and <= 25)
            return new(purchase, $"Ульт через {state.UltimateCooldown} с", "Останься рядом с командой и подготовь подход к следующему размену.", null);
        if (ProgressionAdvice(hero, state, purchase) is { } progression)
            return progression with { ShowReason = true };
        if (knownLive && !state.UnderPressure && actualRole != Position.Support && purchase.Shortfall is > 0 and <= 350)
            return new(purchase, $"До {purchase.Title} — {purchase.Shortfall} зол.", "Возьми безопасную волну перед следующим выходом.", null);
        if (purchase.Summary is not null)
            return new(purchase, purchase.Summary, purchase.Why, null);
        if (focus is not null)
            return new(purchase, $"План против {focus.Name}", catalog.Matchup(focus).Tactic, null);
        if (StageAdvice(state, actualRole, purchase) is { } stage)
            return stage with { ShowReason = true };
        return new(purchase, inGameTime >= 1200 ? "Перед следующей дракой" : "На ближайший размен", build.Tip, null);
    }

    private Advice? ProgressionAdvice(Hero hero, Status state, Purchase purchase)
    {
        if (state.SkillPoints is not > 0 || state.Level is not (>= 1 and <= 25 and int level)
            || state.Seconds is not >= 0 || state.Alive != true || state.UnderPressure || state.Incoming
            || state.Stunned == true || state.Hexed == true) return null;
        var skills = state.AbilityLevels;
        var ultimate = state.UpgradeUltimate ?? state.Ultimate;
        int ultimateRank = level >= 18 ? 3 : level >= 12 ? 2 : level >= 6 ? 1 : 0;
        // Invoker and Meepo use different unlock levels for their ultimate.
        if (hero.Key is not ("npc_dota_hero_invoker" or "npc_dota_hero_meepo")
            && ultimate is not null && skills?.TryGetValue(ultimate, out int rank) == true && rank < ultimateRank)
            return new(purchase, $"Проверь следующий ранг {SkillName(ultimate, hero)}",
                "Если ранг доступен, возьми ульт перед ближайшей дракой.", null);

        bool Learn(string key) => skills?.TryGetValue(key, out int current) == true
            && current >= 0 && current < Math.Min(4, (level + 1) / 2);
        if (level <= 9)
        {
            var priority = hero.Key switch
            {
                "npc_dota_hero_nevermore" when Learn("nevermore_shadowraze1") =>
                    ("Shadowraze", "Урон по волне и размен с мидером. Проверь дистанцию до цели."),
                "npc_dota_hero_vengefulspirit" when Learn("vengefulspirit_magic_missile")
                    && skills!["vengefulspirit_magic_missile"] == 0 =>
                    ("Magic Missile", "Первое очко даёт стан для размена или спасения союзника."),
                "npc_dota_hero_vengefulspirit" when Learn("vengefulspirit_wave_of_terror") =>
                    ("Wave of Terror", "Снизь броню перед атакой и проверь проход волной."),
                _ => default
            };
            if (priority.Item1 is not null) return new(purchase, $"Прокачай {priority.Item1}", priority.Item2!, null);
        }
        if (level is 10 or 15 or 20 or 25)
            return new(purchase, "Проверь таланты", "Выбери доступный талант под ближайшую задачу, например выжить в фокусе или усилить урон по цели.", null);
        return new(purchase, "Распредели очко способности", level < 10
            ? "Усиль способность для добиваний и размена. Если тебе нужен выход с линии, возьми первое очко в защитную способность."
            : "Перед выходом усили способность, которую применишь в следующей драке.", null);
    }

    private static string SkillName(string key, Hero hero)
    {
        string prefix = hero.Key["npc_dota_hero_".Length..] + "_";
        if (key.StartsWith(prefix, StringComparison.Ordinal)) key = key[prefix.Length..];
        return System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(key.Replace('_', ' '));
    }

    private Advice? StageAdvice(Status state, Position role, Purchase purchase)
    {
        if (state.Seconds is not (>= 0 and int clock) || state.Alive != true || state.Paused
            || state.UnderPressure || state.Harassed) return null;
        int phaseClock = state.Turbo == true ? clock * 3 / 2 : clock;
        bool support = role == Position.Support;
        var nearby = state.X is int x && state.Y is int y
            ? TeamMap.Allies(state).Where(ally => ally.Range(x, y) <= 1400).ToArray() : [];
        if (phaseClock >= 900 && state.MapFeed && state.Units is not null && state.X is not null && state.Y is not null
            && nearby.Length == 0 && MatchIntel.Area(state) is "вражеская база")
            return new(purchase, "Дождись команды перед заходом", "Рядом не видно союзников. Встреть свою волну и заходи вместе с командой.", null);
        if (phaseClock >= 540 && support && state.Vision is { Observers: > 0 }
            && nearby.FirstOrDefault() is { } partner)
            return new(purchase, "Поставь обзор вместе с союзником",
                $"Рядом {catalog.Find(partner.Key)?.Name ?? "союзник"}. Поставь Observer Ward на подходе к цели.", null);
        if (phaseClock < 480)
            return new(purchase, support ? "Прикрой кора на линии" : "Добей следующую волну", support
                ? "Держи соперника подальше от кора, контролируй дальнего крипа и не принимай размен без причины."
                : "Сначала добивай крипов рядом со своей башней. После двух волн проверь миникарту и не преследуй под чужую башню.", null);
        if (phaseClock < 900)
            return new(purchase, support ? "Прикрой ближайшего кора" : "Забери ближайшую безопасную волну", support
                ? "Держи телепорт для ответа на ганг и проверь обзор перед перемещением."
                : "Оцени видимых врагов. После волны проверь, есть ли безопасный путь к лагерю или союзникам.", null);
        if (phaseClock < 2100)
            return state.UltimateCooldown is > 25 and int cooldown
                ? new(purchase, $"Дождись ульта · {cooldown} с", "До готовности забери безопасную волну или помоги команде с обзором.", null)
                : new(purchase, "Подготовь следующую цель", "Проверь телепорт и обзор. После выигранной драки выбери цель, к которой команда уже может подойти.", null);
        return state.BuybackCooldown is > 0 and int buyback
            ? new(purchase, "Держись рядом с командой", $"Выкуп на перезарядке ещё {MatchTools.Clock(buyback)}. Показывайся на волне, когда союзники могут прикрыть.", null)
            : new(purchase, "Сверь выкуп перед дракой", "Проверь выкуп, ключевые кулдауны и положение волн. Выбери цель, которую команда сможет взять после драки.", null);
    }

    private static readonly Dictionary<string,string> Escapes = new()
    {
        ["antimage_blink"] = "Блинк назад", ["queenofpain_blink"] = "Блинк назад",
        ["faceless_void_time_walk"] = "Time Walk назад", 
        ["slark_pounce"] = "Паунс на выход", ["mirana_leap"] = "Прыжок на выход"
    };

    private bool StalledFarm(Status state, Position role)
    {
        if (role == Position.Support || state.Seconds is not int clock || state.Alive != true
            || state.UnderPressure
            || state.RecentFarmRate is not double recent || !double.IsFinite(recent))
            return false;
        var baseline = Profile(state, role)?.FarmAt(clock);
        if (baseline is not null) return baseline.PerMinute - recent >= 0.9 && recent < baseline.PerMinute * 0.7;
        return role is Position.Carry or Position.Mid && clock is >= 360 and <= 900
            && state.LastHits is >= 0 and int hits && recent < 1.6 && hits * 60.0 / clock < 1.7;
    }

    private string? PurchaseEvidence(Status state, string enemyKey)
    {
        var observed = state.EnemyPressure?.FirstOrDefault(e => e.Key == enemyKey && state.Seconds - e.At is >= 0 and <= 90);
        if (observed?.Drop is not { Points: >= 15 } drop || catalog.Find(enemyKey) is not Hero enemy) return null;
        var duration = drop.Seconds.ToString("0.#", System.Globalization.CultureInfo.GetCultureInfo("ru-RU"));
        var nearby = (state.EnemyPressure ?? []).Where(e => Math.Abs(e.At - (long)observed.At) <= 2 && e.Key != enemyKey)
            .Select(e => catalog.Find(e.Key)?.Name).OfType<string>().Distinct().Take(2);
        return $"Здоровье {drop.From}% → {drop.To}% за {duration} с. Рядом: {string.Join(", ", nearby.Prepend(enemy.Name))}.";
    }

    private Purchase ChoosePurchase(Hero hero, Status state, Build build, Position selected, Position role, Threat threat, Hero? focus,
        MatchupSignal[]? matchups, bool magicAttacks, bool movementRisk, DeathCause? cause, CoachingStyle style)
    {
        var owned = state.Items.ToHashSet(StringComparer.Ordinal);
        var minutes = (state.Seconds ?? 0) / 60.0;
        var hasBoots = Boots.Any(owned.Contains) || owned.Contains("boots");
        bool automatic = matchups is { Length: > 0 };
        var reaction = ReactivePurchase(hero, state, build, role, automatic || cause is not null ? Threat.Auto : threat, owned, hasBoots);
        if (reaction is not null && ((!automatic && cause is null) || reaction.Category is "Запас маны" or "Реген на следующий размен"
            or "Против заклинаний на линии" or "Выход из размена")) return reaction;

        var response = automatic
            ? SituationalPurchase(hero, state, build, role, owned, hasBoots, matchups!, magicAttacks, movementRisk, cause, style)
            : null;
        if (response is not null && (state.Alive == false || state.UnderPressure || state.ShoppingPressure
            || cause is not null || matchups!.Any(s => s.Selected))) return response;

        bool slowFarm = minutes >= 6 && StalledFarm(state, role);
        var core = CoreItems(hero, build, selected);
        if (cause is null && state.InventoryKnown && state.Gold.HasValue && !state.UnderPressure && !state.ShoppingControl &&
            state.RecentControls == 0 && !state.Harassed && !state.ShoppingPressure && !state.ShoppingSilence &&
            state.Silenced != true && threat is Threat.Auto or Threat.Mobility or Threat.Healing or Threat.Illusions or Threat.Evasion &&
            (selected == Position.Auto || role == DefaultRole(hero)))
        {
            foreach (var key in core.Take(3))
            {
                var item = catalog.Data.Items[key];
                if (item.Cost < 1800 || owned.Contains(key) || owned.Any(parent => Includes(parent, key))) continue;
                var parts = state.Items.GroupBy(x => x).ToDictionary(group => group.Key, group => group.Count());
                var remaining = Missing(key, parts, true).Sum(part => part.Cost);
                if (remaining <= item.Cost / 4 && remaining <= state.Gold)
                    return Plan(key, state, "Большая часть предмета уже собрана. Остаток укладывается в доступное золото.")
                        with { Category = "Заверши предмет" };
            }
        }
        if (response is not null) return response;
        var (counter, counterReason) = threat switch
        {
            Threat.Magic => role == Position.Support
                ? ("glimmer_cape", "Магический урон. Glimmer помогает пережить фокус или прикрыть союзника.")
                : ("black_king_bar", "Опасные заклинания. BKB даёт окно для драки против части эффектов."),
            Threat.Silence => role == Position.Carry && hero.Ranged
                ? ("manta", "Сайленс. Активация даёт базовое развеивание.")
                : ("cyclone", "Сайленс. Eul’s можно применить на себя для базового развеивания."),
            Threat.Physical => role == Position.Support
                ? ("ghost", "Физический фокус с руки. Ghost даёт окно отойти.")
                : ("heavens_halberd", "Физический фокус с руки. Disarm помогает выиграть несколько секунд."),
            Threat.Healing => ("spirit_vessel", "Лечение или реген. Согласуй Vessel с командой, чтобы не дублировать покупку."),
            Threat.Invisible => ("dust", "Невидимость. Держи Dust, если команда собирается брать драку."),
            Threat.Illusions => role == Position.Support
                ? ("shivas_guard", "Много иллюзий. Если нужен дорогой слот на массовое давление, рассмотри Shiva’s.")
                : ("mjollnir", "Много иллюзий. Молнии помогают чистить плотную группу; проверь, подходит ли предмет твоей сборке."),
            Threat.Evasion => role == Position.Support
                ? ("sheepstick", "Мобильная цель с уклонением. Hex даёт контроль команде; точность атак добирает кор.")
                : ("monkey_king_bar", "Уклонение мешает попадать атаками. MKB повышает надёжность ударов."),
            Threat.Mobility => role == Position.Support
                ? ("rod_of_atos", "Мобильную цель проще поймать, если дать Root до её ухода. Проверь, чем она снимает контроль.")
                : ("orchid", "Сайленс помогает против целей, которые уходят заклинанием. Проверь, есть ли у них развеивание."),
            Threat.Control => role == Position.Support
                ? ("force_staff", "При массовом контроле держись с краю драки, чтобы суметь сдвинуть союзника, если эффект это позволяет.")
                : ("black_king_bar", "Много контроля. BKB помогает против части эффектов, если нажать до начала фокуса."),
            _ => ("", "")
        };
        bool useGenericCounter = !automatic || cause is DeathCause feedback && !matchups!.Any(s => feedback.Matches(s.Threat));
        if (useGenericCounter && ((counter == "dust" && minutes >= 5) || (minutes >= 8 && (hasBoots || minutes >= 15))) &&
            !(counter == "ghost" && magicAttacks) && !(counter == "force_staff" && movementRisk) &&
            counter.Length > 0 && !(slowFarm && threat is Threat.Mobility or Threat.Evasion or Threat.Illusions or Threat.Healing)
            && !(threat == Threat.Silence && owned.Overlaps(["manta", "cyclone", "wind_waker", "black_king_bar", "lotus_orb", "guardian_greaves"]))
            && !owned.Contains(counter) && !owned.Any(item => Includes(item, counter)))
            return Plan(counter, state, counterReason) with { Category = focus is null ? "Ответ на угрозу" : $"Против {focus.Name}" };

        if (state.Seconds is < 0 && !owned.Contains("tango"))
            return Plan("tango", state, "Запас регена на первые размены на линии.");
        if (minutes is >= 1 and < 10 && state.Health is <= 45
            && hero.Key is not "npc_dota_hero_huskar" and not "npc_dota_hero_medusa" && !owned.Overlaps(["tango", "flask"]))
            return Plan("tango", state, "Реген поможет остаться на линии после размена.");

        if (PersonalPurchase(hero, state, role, core, owned, hasBoots) is { } personal)
            return personal;

        for (int i = 0; i < core.Length; i++)
        {
            var key = core[i];
            if (owned.Contains(key) || owned.Any(item => Includes(item, key))
                || (key == "boots" && hasBoots) || (Boots.Contains(key) && Boots.Any(owned.Contains) && key != "guardian_greaves"))
                continue;
            if (minutes >= 28 && i == 0 && core.Skip(1).Any(owned.Contains))
                continue;
            bool pinned = PersonalBuilds.TryGetValue(hero.Key, out var custom) && custom.Contains(key);
            var usual = Profile(state, role)?.Items.FirstOrDefault(item => item.Key == key);
            string reason = pinned ? "Следующий доступный предмет из твоего закреплённого билда."
                : usual is not null ? $"Базовая сборка. В твоей истории с этим слотом: {usual.Wins} побед / {usual.Losses} пораж.; сама частота покупки не повышает приоритет."
                : i == 0 ? "Первый слот в базовой сборке для этого героя." : $"Основа героя · предмет {i + 1} из {core.Length}.";
            return Plan(key, state, reason) with { Category = pinned ? "Твой билд" : "Покупка" };
        }
        var alternatives = role switch
        {
            Position.Support => new[] { "force_staff", "glimmer_cape", "lotus_orb", "sheepstick" },
            Position.Offlane => ["pipe", "lotus_orb", "assault", "shivas_guard"],
            _ => ["black_king_bar", hero.Ranged ? "hurricane_pike" : "abyssal_blade", "sheepstick"]
        };
        var next = alternatives.FirstOrDefault(x => !owned.Contains(x) && !owned.Any(item => Includes(item, x)));
        if (next is not null)
            return Plan(next, state, "Следующий слот после базовой сборки. Сверь с угрозой, которую нужно закрыть.");
        return new("Базовые слоты собраны", "Проверь выкуп и свободное место", "Переключи угрозу в настройках, если нужен конкретный ответ.");
    }

    private Purchase? ReactivePurchase(Hero hero, Status state, Build build, Position role, Threat threat,
        HashSet<string> owned, bool hasBoots)
    {
        if (!state.InventoryKnown || state.Seconds is not > 0) return null;
        bool Has(string key) => owned.Contains(key) || owned.Any(item => Includes(item, key));
        Purchase Response(string key, string situation, string why, params string[] prefer) =>
            Plan(key, state, why, prefer) with { Category = situation };

        bool lane = state.Seconds < 720;
        bool pressure = state.UnderPressure || state.Harassed || state.ShoppingPressure;
        bool controlled = state.RecentControls >= 2 || state.ShoppingControl;
        bool silence = state.Silenced == true || state.ShoppingSilence;
        bool manaShield = hero.Key == "npc_dota_hero_medusa";
        if (lane && pressure && manaShield && state.Mana <= 35 && !Has("enchanted_mango") && !Has("magic_stick"))
            return Response("enchanted_mango", "Запас маны", "Мана просела под давлением. Mango даст разовое пополнение для Mana Shield.");
        if (lane && pressure && !manaShield && hero.Key != "npc_dota_hero_huskar" && state.Health <= 45
            && !Has("tango") && !Has("flask"))
            return Response("tango", "Реген на следующий размен", "Здоровье просело, регена в вещах нет. Закажи Tango и восстановись за своей волной.");
        if (lane && !(controlled && state.Seconds >= 480) && pressure && (threat is Threat.Magic or Threat.Silence || controlled || silence) && !Has("magic_stick"))
            return Response("magic_stick", "Против заклинаний на линии", "Если противник часто применяет способности рядом, Stick накопит заряды для следующего размена.");
        if ((silence || threat == Threat.Silence) && (pressure || silence) && state.Seconds >= 480
            && !new[] { "manta", "cyclone", "lotus_orb", "guardian_greaves", "black_king_bar" }.Any(Has))
        {
            var target = build.Core.Contains("manta") ? "manta" : "cyclone";
            return Response(target, "Ответ на сайленс", "Для снимаемого сайленса пригодится собственное развеивание. Сверь эффект перед покупкой.", "wind_lace", "blade_of_alacrity");
        }
        if (controlled && state.Seconds >= 480)
        {
            var target = role == Position.Support ? "force_staff" : "black_king_bar";
            if (!Has(target))
                return role == Position.Support
                    ? Response(target, "Повторный контроль", "Тебя несколько раз поймали. Force поможет сменить позицию до инициации или после окончания стана.", "fluffy_hat")
                    : Response(target, "Повторный контроль", "Подготовь BKB к следующему заходу. Активируй до контроля, если способность врага блокируется невосприимчивостью.", "ogre_axe");
        }
        if (!pressure) return null;
        if (threat == Threat.Physical && lane && !Has("chainmail") && !Has("ring_of_protection"))
        {
            if (build.Core.Contains("phase_boots") && (!hasBoots || owned.Contains("boots")))
                return Response("phase_boots", "Броня для линии", "Если тебя выбивают обычными атаками, начни Phase Boots с брони. Это часть штатной сборки героя.", "chainmail", "boots");
            return Response("ring_of_protection", "Броня для линии", "Против обычных атак недорогое кольцо добавит брони к следующему размену.");
        }
        if (lane && !hasBoots && state.Seconds >= 120)
            return Response("boots", "Выход из размена", "После потери здоровья трудно держать дистанцию. Ботинки помогут отойти за крипов и снова подойти к волне.");
        if (threat == Threat.Magic && state.Seconds >= 480)
        {
            var target = role == Position.Support ? "glimmer_cape" : "black_king_bar";
            if (!Has(target)) return Response(target, "Защита от прокаста", role == Position.Support
                ? "При угрозе магического прокаста Glimmer даст защиту тебе или союзнику."
                : "Если здоровье уходит от заклинаний, готовь BKB до следующего захода.", "ogre_axe", "shawl", "cloak");
        }
        if (state.Seconds >= 720 && (role == Position.Support || threat == Threat.Physical))
        {
            var target = role == Position.Support && threat == Threat.Physical ? "ghost" :
                role == Position.Support ? "force_staff" : build.Core.Contains("hurricane_pike") ? "hurricane_pike" : "";
            if (target.Length > 0 && !Has(target)) return Response(target, "Выход из фокуса", target == "ghost"
                ? "При фокусе обычными атаками Ghost даст время отойти. Учитывай оставшийся у соперника магический урон."
                : "Когда тебя фокусят, дополнительное перемещение поможет разорвать дистанцию.", "fluffy_hat", "ogre_axe");
        }
        return null;
    }

    private bool Includes(string parent, string desired, int depth = 0) =>
        depth < 12 && catalog.Data.Items.TryGetValue(parent, out var item) &&
        (item.Recipes ?? [item.Components]).Any(recipe =>
            recipe.Any(component => component == desired || Includes(component, desired, depth + 1)));

    private Purchase Plan(string key, Status state, string reason, params string[] preferred)
    {
        var item = catalog.Data.Items[key];
        if (!state.InventoryKnown || state.Gold is null)
            return new(item.Name, $"{item.Cost:N0} зол. · цена целого предмета", reason, ItemKey: key);

        var owned = state.Items.GroupBy(x => x).ToDictionary(group => group.Key, group => group.Count());
        var missing = Missing(key, owned, true);
        if (missing.Count == 0)
            return new(item.Name, "Компоненты уже есть · проверь сборку в магазине", reason, ItemKey: key);
        var remaining = missing.Sum(x => x.Cost);
        if (state.Gold >= remaining)
            return new(item.Name, $"Хватает золота · осталось купить на {remaining:N0}", reason, ItemKey: key);
        var priorities = preferred.Select(key => catalog.Data.Items.GetValueOrDefault(key)).OfType<Item>().ToArray();
        var ordered = priorities.Where(missing.Contains).Concat(missing).ToList();
        var part = ordered.FirstOrDefault(x => x.Cost <= state.Gold);
        if (part != null && missing.Count > 1)
            return new(item.Name, $"Сейчас возьми {part.Name} · {part.Cost:N0} зол.", reason, Shortfall: remaining - state.Gold, ItemKey: key);
        var first = ordered[0];
        return new(item.Name, missing.Count > 1
            ? $"Копи на {first.Name} · не хватает {first.Cost - state.Gold:N0}"
            : $"Не хватает {remaining - state.Gold:N0} зол.", reason, Shortfall: remaining - state.Gold, ItemKey: key);
    }

    private List<Item> Missing(string key, Dictionary<string, int> owned, bool root = false, int depth = 0)
    {
        if (!catalog.Data.Items.TryGetValue(key, out var item)) return [];
        if (!root && owned.GetValueOrDefault(key) > 0)
        {
            owned[key]--;
            return [];
        }
        if (depth >= 12 || item.Components.Length == 0)
            return [item];
        if (item.Recipes is not { Length: > 1 })
            return MissingRecipe(key, item, item.Components, owned, depth);
        var best = item.Recipes.Select(parts =>
        {
            var available = new Dictionary<string, int>(owned);
            return (Missing: MissingRecipe(key, item, parts, available, depth), Available: available);
        }).MinBy(candidate => candidate.Missing.Sum(x => x.Cost));
        foreach (var (component, count) in best.Available) owned[component] = count;
        return best.Missing;
    }

    private List<Item> MissingRecipe(string key, Item item, string[] components,
        Dictionary<string, int> owned, int depth)
    {
        if (components.Any(component => !catalog.Data.Items.ContainsKey(component))) return [item];
        var recipeKey = "recipe_" + key;
        var parts = components.SelectMany(component => Missing(component, owned, depth: depth + 1)).ToList();
        var componentCost = components.Sum(component => catalog.Data.Items[component].Cost);
        if (item.Cost > componentCost && !components.Contains(recipeKey))
        {
            if (owned.GetValueOrDefault(recipeKey) > 0) owned[recipeKey]--;
            else parts.Add(new("рецепт", item.Cost - componentCost, [], 0));
        }
        return parts;
    }
}
