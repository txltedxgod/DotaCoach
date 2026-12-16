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
record Purchase(string Title, string Detail, string Why, string Category = "", int? Shortfall = null,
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
        ? profile : new(EnemyMatchups.Fallback(enemy), Loc.T("Check your distance and keep a key answer ready for the next engage.", "Перевір дистанцію й тримай ключову відповідь на наступний захід."));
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
                        locations[key] = active ? "inventory" : slot.Name.StartsWith("stash") ? "stash" : "backpack";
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
                    { items.Add(name[5..]); locations.TryAdd(name[5..], "courier"); }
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
            purchase = purchase with { Evidence = Loc.T($"Your call: {feedback.Label()}.", $"Твоя оцінка: {feedback.Label()}.") +
                (purchase.Evidence is null ? "" : $" {purchase.Evidence}") };
        if (cause is null && matchups is not { Length: > 0 } && state.SilenceDeaths >= 2 && state.Seconds >= 480 && !state.Items.Any(k => k is "lotus_orb" or "guardian_greaves" or "cyclone" or "wind_waker" or "manta" or "black_king_bar"))
        {
            var counter = build.Core.Contains("manta") ? "manta" : actualRole == Position.Support ? "lotus_orb" : "black_king_bar";
            purchase = Plan(counter, state with { Gold = state.Gold - reserve },
                Loc.T($"Silence appeared before {state.SilenceDeaths} deaths. Check whether the enemy effect is dispellable.", $"Перед {state.SilenceDeaths} смертями спостерігався сайленс. Перевір, чи знімається ефект у суперника."))
                with { Category = Loc.T("Repeated silence", "Повторний сайленс") };
        }
        if (reserve > 0)
            purchase = purchase with { Why = Loc.T($"Buyback: {reserve:N0} gold reserved. {purchase.Why}", $"Викуп: відкладено {reserve:N0} зол. {purchase.Why}") };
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
            return new(purchase, Loc.T("Game paused", "Гру призупинено"), Loc.T("Check your next purchase and item cooldowns before resuming.", "Можна перевірити покупку й стан предметів перед продовженням."), null);
        if (state.Alive == false && state.BaseUnderAttack)
            return new(purchase, Loc.T("Ancient under attack", "Атакують трон"), state.BuybackCooldown == 0 && state.BuybackCost > 0 && state.Gold >= state.BuybackCost
                ? Loc.T("Buyback is ready. Check if you can defend the Ancient with your team.", "Викуп доступний. Перевір, чи встигнеш захистити трон разом із командою.")
                : Loc.T("Check respawn timer and who else can defend the base.", "Перевір час відродження й хто ще може захистити базу."), null, true);
        if (state.Alive == false && state.RespawnSeconds > 0)
            return new(purchase, Loc.T($"Respawn in {state.RespawnSeconds}s", $"Відродження через {state.RespawnSeconds} с"), Loc.T("Check your next purchase and a safe place to step out.", "Перевір наступну покупку й безпечне місце для виходу."), null);
        if (state.Alive == false)
            return new(purchase, Loc.T("Plan your exit from base", "Сплануй вихід із бази"), Loc.T("Check which wave you can take after respawn and who can cover you.", "Подивись, яку хвилю можна прийняти після відродження й хто може тебе прикрити."), null);
        if (knownLive && (state.Stunned == true || state.Hexed == true)
            && (state.UnderPressure || state.Health is <= 55 || state.RecentControls >= 2))
            return new(purchase, Loc.T("Step back after stun", "Відійди після стану"), Loc.T("Once control returns, step behind an ally or toward your tower. Save your defensive button for the next control.", "Щойно повернеться керування, відійди за союзника або до вежі. Збережи захисну кнопку на наступний контроль."), "health", true);
        if (dangerouslyLow && canUseStick)
            return new(purchase, Loc.T("Use Magic Stick", "Тисни стіки"), Loc.T($"Charges: {state.WandCharges}. Restore health and disengage from the trade.", $"Зарядів: {state.WandCharges}. Віднови здоров'я й виходь із розміну."), "stick", true, stickItem);
        if (knownLive && state.Silenced == true)
        {
            if (CanUse("manta"))
                return new(purchase, Loc.T("Use Manta", "Тисни Манту"), Loc.T("Dispel basic silence if you cannot escape without spells.", "Зніми звичайний сайленс, якщо без здібності не вдасться вийти."), "manta", true, "manta");
            if (CanUse("black_king_bar") && !(CanUse("guardian_greaves") || CanUse("lotus_orb")) && (dangerouslyLow || state.Health is <= 60))
                return new(purchase, Loc.T("Use BKB", "Тисни БКБ"), Loc.T("You are silenced and low on HP. Spell immunity gives room to fight or escape if this effect can be dispelled.", "На тобі сайленс і здоров'я просіло. Захист дасть вікно відбитися або вийти, якщо цей ефект розвіюється."), "bkb", true, "black_king_bar");
            if (new[] { "guardian_greaves", "lotus_orb", "cyclone", "wind_waker" }.FirstOrDefault(CanUse) is string dispel)
                return new(purchase, Loc.T("Dispel silence", "Зніми сайленс"), Loc.T("You have a dispel item ready. Use it if it helps you break focus.", "У тебе готовий предмет для розвіювання. Застосуй його, якщо він допоможе вийти з фокуса."), "dispel", true, dispel);
        }
        if (knownLive && state.UnderPressure && state.Health <= 48 && state.Stunned != true && state.Hexed != true)
        {
            if (!movementRisk && state.Rooted != true && state.Silenced != true && state.ReadySpells is { } spells)
            {
                foreach (var escape in Escapes)
                    if (spells.Contains(escape.Key))
                        return new(purchase, Loc.T(escape.Value.En, escape.Value.Uk), Loc.T("Pick a safe spot behind allies or near your tower.", "Обери безпечну точку за союзниками або біля своєї вежі."), null, true);
            }
            if (CanUse("guardian_greaves") && state.Health <= 35)
                return new(purchase, Loc.T("Use Greaves", "Тисни гріви"), Loc.T("Health is dropping. Greaves are ready and restore HP and mana.", "Здоров'я падає. Greaves готові й відновлять здоров'я та ману."), "greaves", true, "guardian_greaves");
            if (CanUse("mekansm") && state.Health <= 35)
                return new(purchase, Loc.T("Use Mekansm", "Тисни Меку"), Loc.T("Mekansm is ready. Heal yourself and nearby allies.", "Мека готова. Віднови здоров'я собі та союзникам поруч."), "heal", true, "mekansm");
            if (CanUse("faerie_fire") && state.Health <= 20)
                return new(purchase, Loc.T("Use Faerie Fire", "Тисни Faerie Fire"), Loc.T("Instant heal buys time to exit the trade.", "Миттєве лікування дасть час вийти з розміну."), "heal", true, "faerie_fire");
            if (CanUse("glimmer_cape") && (magicAttacks || liveThreat == Threat.Magic))
                return new(purchase, Loc.T("Glimmer yourself", "Глімер на себе"), Loc.T("Put up a magic barrier before the next burst of damage.", "Дай собі магічний бар'єр перед наступною порцією шкоди."), null, true, "glimmer_cape");
            if (liveThreat == Threat.Physical && !magicAttacks && CanUse("ghost"))
                return new(purchase, Loc.T("Ghost yourself", "Ghost на себе"), Loc.T("Use Ghost against right-click focus. Watch out for incoming magic damage.", "Під час фокуса фізичними атаками використай Ghost. Враховуй вхідну магічну шкоду."), null, true, "ghost");
            if (movementRisk)
                return new(purchase, Loc.T("Check movement leash", "Перевір обмеження руху"), Loc.T("Check for Rupture, Pounce, or Dream Coil before dashing. Ask for cover if affected.", "Перевір Rupture, Pounce або Dream Coil перед ривком. Якщо ефект активний, попроси прикрити."), null, true);
            if ((CanUse("force_staff") || CanUse("hurricane_pike")) && state.Rooted != true)
                return new(purchase, Loc.T("Force yourself out", "Форс на себе"), Loc.T("Face a safe direction before using Force Staff.", "Розвернися до безпечної точки перед застосуванням."), null, true, CanUse("force_staff") ? "force_staff" : "hurricane_pike");
        }
        if (dangerouslyLow && state.Silenced != true && MatchIntel.Area(state) == MatchIntel.AreaOwnBase)
            return new(purchase, Loc.T("Restore health", "Віднови здоров'я"), Loc.T("Reach the fountain and wait to regen before stepping out.", "Дійди до фонтана й дочекайся регену перед виходом."), "heal", true);
        if (dangerouslyLow)
            return new(purchase, Loc.T("Back off", "Відійди"), Loc.T("Disengage from the trade and recover HP in a safe zone.", "Вийди з розміну й віднови здоров'я в безпечній зоні."), "health", true);
        if (knownLive && state.BaseUnderAttack)
        {
            bool canReturn = state.TeleportReady && state.Rooted != true && state.Muted != true && state.Stunned != true && state.Hexed != true
                && !state.UnderPressure && MatchIntel.Area(state) != MatchIntel.AreaOwnBase;
            return new(purchase, Loc.T("Defend the Ancient", "Захисти трон"), canReturn
                ? Loc.T("The Ancient is losing health. Teleport is ready — pick a safe spot in base.", "Трон втрачає здоров'я. Телепорт готовий — обери безпечну точку на базі.")
                : Loc.T("The Ancient is losing health. Check base approaches and who can help defend.", "Трон втрачає здоров'я. Перевір підхід до бази й хто може допомогти із захистом."), null, true);
        }
        if (knownLive && inGameTime >= 35 && state.Incoming && !state.UnderPressure)
            return new(purchase, Loc.T("Check the minimap", "Перевір мінікарту"), Loc.T("Two or more visible enemy markers closed in. Check their path and keep an exit to your tower.", "Дві або більше видимих ворожих позначок наблизилися. Перевір, куди вони йдуть, і залиш шлях до вежі."), null);
        if (knownLive && inGameTime > 780 && state.UnderPressure && state.Health is <= 62 && !(hero.Key == "npc_dota_hero_medusa" && state.Mana <= 22))
            return new(purchase, Loc.T("Drop focus", "Скинь фокус"),
                Loc.T("Break distance through trees or toward your team. Re-engage once healed and key enemy control is on cooldown.", "Розірви дистанцію крізь дерева або до своєї команди. Повертайся після відновлення здоров'я й поки у ворога ключовий контроль на перезарядці."),
                "health", true);
        if (knownLive && inGameTime > 0 && state.MaxMana != 0 && hero.Key != "npc_dota_hero_huskar" && state.Mana is <= 22 && (hero.Key == "npc_dota_hero_medusa" || actualRole != Position.Carry || hero.Key == "npc_dota_hero_storm_spirit"))
        {
            if (CanUse("arcane_boots"))
                return new(purchase, Loc.T("Use Arcane Boots", "Тисни аркани"), Loc.T("Arcane Boots are ready. Save the restored mana for an escape or key spell.", "Arcane Boots готові. Залиш відновлену ману на вихід або ключову здібність."), "arcane", true, "arcane_boots");
            if (CanUse("guardian_greaves"))
                return new(purchase, Loc.T("Use Greaves", "Тисни гріви"), Loc.T("Greaves are ready and restore mana. Check which allies nearby can also benefit.", "Greaves готові й відновлять ману. Перевір, кого ще можна зачепити поруч."), "greaves", true, "guardian_greaves");
            if (canUseStick)
                return new(purchase, Loc.T("Use Magic Stick", "Тисни стіки"), Loc.T($"Charges: {state.WandCharges}. They provide mana for your next button.", $"Зарядів: {state.WandCharges}. Вони дадуть ману для наступної кнопки."), "stick", true, stickItem);
            if (CanUse("enchanted_mango"))
                return new(purchase, Loc.T("Eat Mango", "З'їж манго"), Loc.T("Mango is ready and restores mana immediately.", "Манго готове й одразу поповнить ману."), "mana", true, "enchanted_mango");
            if (CanUse("clarity") && !state.UnderPressure && !state.Harassed)
                return new(purchase, Loc.T("Use Clarity", "Випий Clarity"), Loc.T("While you have a safe window, restore mana behind your wave.", "Поки є безпечне вікно, віднови ману за своєю хвилею."), "mana", false, "clarity");
            return new(purchase, Loc.T("Restore mana", "Віднови ману"), Loc.T("Save mana for an escape or key spell. Find a safe window to regen.", "Збережи ресурс на вихід або ключову здібність. Знайди безпечне вікно для регену."), "mana", true);
        }
        if (lane is not null)
            return new(purchase, lane.Heading, lane.Position, null, Laning: true);
        if (state.Seconds is < 0)
            return new(purchase, Loc.T("Prepare for lane", "Підготуйся до лінії"), actualRole == Position.Support
                ? Loc.T("Coordinate the first ward and consumables with your partner. Pick a safe path to the rune.", "Узгодь перший вард і витратники з напарником. Обери безпечний підхід до руни.")
                : Loc.T("Check your lane matchup. Bring regen and signal to your ally where you start.", "Перевір, проти кого стоїш. Візьми реген і покажи союзнику, де починаєш."), null);
        if (!state.UnderPressure && !state.Harassed && state.RecentControls == 0 && inGameTime is >= 300 and <= 322 && actualRole == Position.Support)
            return new(purchase, Loc.T("Check the siege creep", "Перевір осадного кріпа"), Loc.T("If the lane is clear and an ally is nearby, pressure the tower together. Under threat, secure the approach first.", "Якщо лінія вільна й союзник поруч, можна разом ударити по вежі. Під загрозою спочатку убезпеч підхід."), null);
        if (knownLive && state.RecentControls >= 2)
            return new(purchase, Loc.T("Engage from cover next time", "Наступний захід з укриття"),
                Loc.T("You were caught by control multiple times. Show after an ally initiates or once the enemy spends stun. Keep an escape path.", "Тебе кілька разів зловили контролем. Покажись після ініціації союзника або після того, як суперник витратить стан. Тримай шлях відходу."), null);
        if (knownLive && inGameTime is >= 60 and <= 780 && (state.UnderPressure || state.Harassed)
            && state.Health is <= 75)
            return new(purchase, Loc.T("Hold the lane", "Збережи лінію"),
                actualRole == Position.Support
                    ? Loc.T("Step behind trees, recover, and cover your core from a safe angle. Trade together with them.", "Змістися за дерева, відновись і прикрий кора з безпечного кута. Виходь у розмін разом із ним.")
                    : Loc.T("Concede risky ranged creeps, recover, and last hit closer to tower. Ask your support to help pull the wave.", "Віддай небезпечного дальнього кріпа, відновись і добивай ближче до вежі. Попроси сапорта допомогти відтягнути хвилю."), null);
        if (knownLive && state.ItemLocations is { } stored)
            foreach (var key in new[] { "black_king_bar", "manta", "blink", "glimmer_cape", "force_staff" })
                if (stored.TryGetValue(key, out var where) && where != "inventory")
                {
                    string place = where switch
                    {
                        "stash" => Loc.T("stash", "тайник"),
                        "courier" => Loc.T("courier", "кур'єр"),
                        _ => Loc.T("backpack", "рюкзак")
                    };
                    string tip = where == "stash"
                        ? Loc.T("Pick up the item or call delivery before the next fight.", "До наступного заходу забери предмет або замов доставку.")
                        : where == "courier"
                        ? Loc.T("The item is on your courier. Wait for delivery before engaging.", "Предмет у твого кур'єра. Дочекайся доставки перед заходом.")
                        : Loc.T("Move the item to an active slot and wait for it to be ready.", "Переклади предмет в активний слот і дочекайся готовності.");
                    return new(purchase, $"{catalog.Data.Items[key].Name} · {place}", tip, null);
                }
        if (inGameTime >= 35 && state.RescueAlly is string allyKey && catalog.Find(allyKey) is Hero endangered &&
            actualRole is Position.Support or Position.Offlane or Position.Mid)
        {
            var save = new[] { "glimmer_cape", "force_staff", "lotus_orb", "mekansm", "guardian_greaves" }.FirstOrDefault(CanUse);
            if (save is not null)
                return new(purchase, Loc.T($"Cover {endangered.Name}", $"Прикрий {endangered.Name}"), Loc.T($"Several visible enemies are near your ally. {catalog.Data.Items[save].Name} is ready. Check if you can cover from a safe position.", $"Поруч із союзником кілька видимих ворогів. Готовий {catalog.Data.Items[save].Name}. Оціни, чи можеш прикрити з безпечної позиції."), null, ActionItem: save);
            if (state.Silenced != true && state.ReadySpells?.Any(spell => spell is "axe_berserkers_call" or
                "lion_impale" or "earthshaker_fissure" or "sven_storm_bolt" or "shadow_shaman_shackles") == true)
                return new(purchase, Loc.T($"Check approach to {endangered.Name}", $"Перевір підхід до {endangered.Name}"), Loc.T("Several enemies are visible nearby. Your control is ready if a fight breaks out.", "Поруч видно кількох ворогів. Якщо почнеться бійка, у тебе готовий контроль."), null);
        }
        if (state.Gank is { } gank && catalog.Find(gank.Target) is Hero target && catalog.Find(gank.Ally) is Hero ally
            && !(actualRole == Position.Carry && inGameTime < 900 && StalledFarm(state, actualRole))
            && !(state.UltimateCooldown > 28 && actualRole is Position.Offlane or Position.Mid))
        {
            if (actualRole is Position.Carry or Position.Mid && purchase.Shortfall is > 0 and <= 350
                && build.Core.Any(key => catalog.Data.Items[key].Name == purchase.Title))
                return new(purchase, Loc.T($"Need {purchase.Shortfall}g for {purchase.Title}", $"До {purchase.Title} — {purchase.Shortfall} зол."), Loc.T("Finish a safe wave and re-check the objective after buying.", "Добери безпечну хвилю й перевір ціль після покупки."), null);
            return new(purchase, Loc.T($"Gank: {target.Name} · {gank.Area}", $"Ганг: {target.Name} · {gank.Area}"), Loc.T($"{ally.Name} is nearby. Visible markers show {gank.NearbyAllies + 1} vs {gank.NearbyEnemies}. Check the {gank.Route} approach and ally readiness.", $"Поруч {ally.Name}. За видимими позначками з тобою {gank.NearbyAllies + 1} проти {gank.NearbyEnemies}. Перевір підхід {gank.Route} і готовність союзника."), null, OffersGank: true);
        }
        if (knownLive && inGameTime >= 480 && state.UltimateCooldown is > 28
            && actualRole is Position.Support or Position.Offlane
            && hero.Key is not "npc_dota_hero_rubick")
            return new(purchase, Loc.T("Mind your ultimate cooldown", "Звірся з перезарядкою ульта"), Loc.T($"Ready in {state.UltimateCooldown}s. Stay behind an ally or push a safe wave until then.", $"Готовий через {state.UltimateCooldown} сек. До того тримайся за союзником або проштовхни безпечну хвилю."), "cooldown");
        if (reserve > 0 && state.Gold - reserve < 1500)
            return new(purchase, Loc.T("Save gold for buyback", "Залиш золото на викуп"), Loc.T($"Buyback costs {state.BuybackCost:N0}. You can spend {state.Gold - reserve:N0} on items right now.", $"Викуп коштує {state.BuybackCost:N0}. На покупки зараз можна витратити {state.Gold - reserve:N0}."), null);
        if (state.TeleportCharges == 0 && inGameTime >= 540 && !state.Items.Any(x => x is "travel_boots" or "travel_boots_2"))
            return new(purchase, Loc.T("Restock TP scroll", "Поповни телепорт"), Loc.T("Check your scroll stock before moving far from your team or base.", "Перевір запас сувоїв перед тим, як відходити далеко від команди чи бази."), null);
        if (knownLive && inGameTime >= 600 && MatchIntel.Area(state) == MatchIntel.AreaEnemyBase && state.Health is < 65)
            return new(purchase, Loc.T("Check base exit path", "Перевір шлях відходу з бази"), Loc.T("Before pushing further on partial HP, check where the wave is, which allies are nearby, and how to disengage.", "Перш ніж тиснути далі з неповним здоров'ям, перевір, де хвиля, хто з союзників поруч і як вийти."), null);
        if (knownLive && !state.UnderPressure && inGameTime >= 240 && state.UltimateCooldown is >= 5 and <= 25)
            return new(purchase, Loc.T($"Ultimate in {state.UltimateCooldown}s", $"Ульт через {state.UltimateCooldown} с"), Loc.T("Stay near your team and set up the approach for the next trade.", "Залишайся поруч із командою й підготуй підхід до наступного розміну."), null);
        if (ProgressionAdvice(hero, state, purchase) is { } progression)
            return progression with { ShowReason = true };
        if (knownLive && !state.UnderPressure && actualRole != Position.Support && purchase.Shortfall is > 0 and <= 350)
            return new(purchase, Loc.T($"Need {purchase.Shortfall}g for {purchase.Title}", $"До {purchase.Title} — {purchase.Shortfall} зол."), Loc.T("Take a safe wave before the next move.", "Візьми безпечну хвилю перед наступним виходом."), null);
        if (purchase.Summary is not null)
            return new(purchase, purchase.Summary, purchase.Why, null);
        if (focus is not null)
            return new(purchase, Loc.T($"Plan against {focus.Name}", $"План проти {focus.Name}"), catalog.Matchup(focus).Tactic, null);
        if (StageAdvice(state, actualRole, purchase) is { } stage)
            return stage with { ShowReason = true };
        return new(purchase, inGameTime >= 1200 ? Loc.T("Before the next fight", "Перед наступною бійкою") : Loc.T("For the next trade", "На найближчий розмін"), build.Tip, null);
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
            return new(purchase, Loc.T($"Check next {SkillName(ultimate, hero)} rank", $"Перевір наступний ранг {SkillName(ultimate, hero)}"),
                Loc.T("If the rank is available, level your ultimate before the next fight.", "Якщо ранг доступний, візьми ульт перед найближчою бійкою."), null);

        bool Learn(string key) => skills?.TryGetValue(key, out int current) == true
            && current >= 0 && current < Math.Min(4, (level + 1) / 2);
        if (level <= 9)
        {
            var priority = hero.Key switch
            {
                "npc_dota_hero_nevermore" when Learn("nevermore_shadowraze1") =>
                    ("Shadowraze", Loc.T("Wave clear and mid trading. Watch the distance to your target.", "Шкода по хвилі й розмін із мідером. Перевір дистанцію до цілі.")),
                "npc_dota_hero_vengefulspirit" when Learn("vengefulspirit_magic_missile")
                    && skills!["vengefulspirit_magic_missile"] == 0 =>
                    ("Magic Missile", Loc.T("First point gives a stun for trading or saving an ally.", "Перше очко дає стан для розміну або порятунку союзника.")),
                "npc_dota_hero_vengefulspirit" when Learn("vengefulspirit_wave_of_terror") =>
                    ("Wave of Terror", Loc.T("Lower armor before attacking and check the wave path.", "Знизь броню перед атакою й перевір прохід хвилею.")),
                _ => default
            };
            if (priority.Item1 is not null) return new(purchase, Loc.T($"Level {priority.Item1}", $"Прокачай {priority.Item1}"), priority.Item2!, null);
        }
        if (level is 10 or 15 or 20 or 25)
            return new(purchase, Loc.T("Check talents", "Перевір таланти"), Loc.T("Pick an available talent for your immediate goal, such as surviving focus or boosting target damage.", "Обери доступний талант під найближче завдання, наприклад вижити у фокусі або підсилити шкоду по цілі."), null);
        return new(purchase, Loc.T("Spend your skill point", "Розподіли очко здібності"), level < 10
            ? Loc.T("Upgrade a spell for last hitting and trading. If you need an escape from lane, take one point in a defensive spell.", "Підсиль здібність для добивань і розміну. Якщо потрібен вихід із лінії, візьми перше очко в захисну здібність.")
            : Loc.T("Upgrade a spell you will use in the next fight before stepping out.", "Перед виходом підсиль здібність, яку застосуєш у наступній бійці."), null);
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
            && nearby.Length == 0 && MatchIntel.Area(state) == MatchIntel.AreaEnemyBase)
            return new(purchase, Loc.T("Wait for your team before pushing", "Дочекайся команди перед заходом"), Loc.T("No allies visible nearby. Meet your wave and push together with the team.", "Поруч не видно союзників. Зустрінь свою хвилю й заходь разом із командою."), null);
        if (phaseClock >= 540 && support && state.Vision is { Observers: > 0 }
            && nearby.FirstOrDefault() is { } partner)
            return new(purchase, Loc.T("Place vision with an ally", "Постав огляд разом із союзником"),
                Loc.T($"{catalog.Find(partner.Key)?.Name ?? "An ally"} is nearby. Place an Observer Ward on the approach to the objective.", $"Поруч {catalog.Find(partner.Key)?.Name ?? "союзник"}. Постав Observer Ward на підході до цілі."), null);
        if (phaseClock < 480)
            return new(purchase, support ? Loc.T("Cover your core in lane", "Прикрий кора на лінії") : Loc.T("Last hit the next wave", "Добий наступну хвилю"), support
                ? Loc.T("Keep the opponent away from your core, contest the ranged creep, and avoid unforced trades.", "Тримай суперника подалі від кора, контролюй дальнього кріпа й не приймай розмін без причини.")
                : Loc.T("First last hit creeps near your tower. After two waves, check the minimap and don't chase under the enemy tower.", "Спочатку добивай кріпів поруч зі своєю вежею. Після двох хвиль перевір мінікарту й не переслідуй під чужу вежу."), null);
        if (phaseClock < 900)
            return new(purchase, support ? Loc.T("Cover the nearest core", "Прикрий найближчого кора") : Loc.T("Take the nearest safe wave", "Забери найближчу безпечну хвилю"), support
                ? Loc.T("Keep TP ready to answer ganks and check vision before rotating.", "Тримай телепорт для відповіді на ганг і перевір огляд перед переміщенням.")
                : Loc.T("Check visible enemies. After the wave, look for a safe path to a camp or allies.", "Оціни видимих ворогів. Після хвилі перевір, чи є безпечний шлях до табору або союзників."), null);
        if (phaseClock < 2100)
            return state.UltimateCooldown is > 25 and int cooldown
                ? new(purchase, Loc.T($"Wait for ultimate · {cooldown}s", $"Дочекайся ульта · {cooldown} с"), Loc.T("Take a safe wave or help the team with vision until it is ready.", "До готовності забери безпечну хвилю або допоможи команді з оглядом."), null)
                : new(purchase, Loc.T("Set up the next objective", "Підготуй наступну ціль"), Loc.T("Check TP and vision. After winning a fight, pick an objective your team can already reach.", "Перевір телепорт і огляд. Після виграної бійки обери ціль, до якої команда вже може підійти."), null);
        return state.BuybackCooldown is > 0 and int buyback
            ? new(purchase, Loc.T("Stay near your team", "Тримайся поруч із командою"), Loc.T($"Buyback is on cooldown for {MatchTools.Clock(buyback)}. Only show on waves when allies can cover you.", $"Викуп на перезарядці ще {MatchTools.Clock(buyback)}. Показуйся на хвилі, коли союзники можуть прикрити."), null)
            : new(purchase, Loc.T("Check buyback before fighting", "Звір викуп перед бійкою"), Loc.T("Check buyback, key cooldowns, and wave positions. Pick an objective the team can take after the fight.", "Перевір викуп, ключові перезарядки й положення хвиль. Обери ціль, яку команда зможе взяти після бійки."), null);
    }

    private static readonly Dictionary<string, (string En, string Uk)> Escapes = new()
    {
        ["antimage_blink"] = ("Blink back", "Блінк назад"),
        ["queenofpain_blink"] = ("Blink back", "Блінк назад"),
        ["faceless_void_time_walk"] = ("Time Walk back", "Time Walk назад"),
        ["slark_pounce"] = ("Pounce out", "Паунс на вихід"),
        ["mirana_leap"] = ("Leap out", "Стрибок на вихід")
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
        var culture = System.Globalization.CultureInfo.GetCultureInfo(Loc.IsUk ? "uk-UA" : "en-US");
        var duration = drop.Seconds.ToString("0.#", culture);
        var nearby = (state.EnemyPressure ?? []).Where(e => Math.Abs(e.At - (long)observed.At) <= 2 && e.Key != enemyKey)
            .Select(e => catalog.Find(e.Key)?.Name).OfType<string>().Distinct().Take(2);
        return Loc.T(
            $"Health {drop.From}% → {drop.To}% in {duration}s. Nearby: {string.Join(", ", nearby.Prepend(enemy.Name))}.",
            $"Здоров'я {drop.From}% → {drop.To}% за {duration} с. Поруч: {string.Join(", ", nearby.Prepend(enemy.Name))}.");
    }

    private Purchase ChoosePurchase(Hero hero, Status state, Build build, Position selected, Position role, Threat threat, Hero? focus,
        MatchupSignal[]? matchups, bool magicAttacks, bool movementRisk, DeathCause? cause, CoachingStyle style)
    {
        var owned = state.Items.ToHashSet(StringComparer.Ordinal);
        var minutes = (state.Seconds ?? 0) / 60.0;
        var hasBoots = Boots.Any(owned.Contains) || owned.Contains("boots");
        bool automatic = matchups is { Length: > 0 };
        var reaction = ReactivePurchase(hero, state, build, role, automatic || cause is not null ? Threat.Auto : threat, owned, hasBoots);
        if (reaction is not null && ((!automatic && cause is null)
            || reaction.Category == Loc.T("Mana reserve", "Запас мани")
            || reaction.Category == Loc.T("Regen for next trade", "Реген на наступний розмін")
            || reaction.Category == Loc.T("Against lane spells", "Проти заклинань на лінії")
            || reaction.Category == Loc.T("Escape trades", "Вихід із розміну"))) return reaction;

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
                    return Plan(key, state, Loc.T("Most of the item is already built. Remaining cost fits your current gold.", "Більшу частину предмета вже зібрано. Залишок вкладається в доступне золото."))
                        with { Category = Loc.T("Finish item", "Заверши предмет") };
            }
        }
        if (response is not null) return response;
        var (counter, counterReason) = threat switch
        {
            Threat.Magic => role == Position.Support
                ? ("glimmer_cape", Loc.T("Magic damage. Glimmer helps survive focus or save an ally.", "Магічна шкода. Glimmer допомагає пережити фокус або прикрити союзника."))
                : ("black_king_bar", Loc.T("Dangerous spells. BKB gives a window to fight against blockable effects.", "Небезпечні заклинання. BKB дає вікно для бійки проти частини ефектів.")),
            Threat.Silence => role == Position.Carry && hero.Ranged
                ? ("manta", Loc.T("Silence. Activation grants a basic dispel.", "Сайленс. Активація дає базове розвіювання."))
                : ("cyclone", Loc.T("Silence. Eul's can be self-cast for a basic dispel.", "Сайленс. Eul’s можна застосувати на себе для базового розвіювання.")),
            Threat.Physical => role == Position.Support
                ? ("ghost", Loc.T("Right-click focus. Ghost gives a window to back out.", "Фізичний фокус з руки. Ghost дає вікно відійти."))
                : ("heavens_halberd", Loc.T("Right-click focus. Disarm buys several seconds.", "Фізичний фокус з руки. Disarm допомагає виграти кілька секунд.")),
            Threat.Healing => ("spirit_vessel", Loc.T("Healing or regen. Coordinate Vessel with your team so you don't duplicate it.", "Лікування або реген. Узгодь Vessel із командою, щоб не дублювати покупку.")),
            Threat.Invisible => ("dust", Loc.T("Invisibility. Carry Dust when the team plans to fight.", "Невидимість. Тримай Dust, якщо команда збирається приймати бійку.")),
            Threat.Illusions => role == Position.Support
                ? ("shivas_guard", Loc.T("Heavy illusions. If you need an expensive AoE pressure slot, consider Shiva's.", "Багато ілюзій. Якщо потрібен дорогий слот для масового тиску, розглянь Shiva’s."))
                : ("mjollnir", Loc.T("Heavy illusions. Chain lightning helps clear dense groups; verify it fits your build.", "Багато ілюзій. Блискавки допомагають чистити щільну групу; перевір, чи підходить предмет до твоєї збірки.")),
            Threat.Evasion => role == Position.Support
                ? ("sheepstick", Loc.T("Mobile target with evasion. Hex provides team control while cores build accuracy.", "Мобільна ціль з ухиленням. Hex дає контроль команді; влучність атак добирає кор."))
                : ("monkey_king_bar", Loc.T("Evasion makes attacks miss. MKB improves hit reliability.", "Ухилення заважає влучати атаками. MKB підвищує надійність ударів.")),
            Threat.Mobility => role == Position.Support
                ? ("rod_of_atos", Loc.T("Easier to catch mobile targets by applying Root before they escape. Check their dispels.", "Мобільну ціль простіше спіймати, якщо дати Root до її відходу. Перевір, чим вона знімає контроль."))
                : ("orchid", Loc.T("Silence helps against spell-based escapes. Check if they have a dispel.", "Сайленс допомагає проти цілей, які тікають заклинанням. Перевір, чи є в них розвіювання.")),
            Threat.Control => role == Position.Support
                ? ("force_staff", Loc.T("Against heavy control, stay on the edge of the fight to Force an ally out when possible.", "За масового контролю тримайся з краю бійки, щоб зуміти відштовхнути союзника, якщо ефект це дозволяє."))
                : ("black_king_bar", Loc.T("Heavy control. BKB blocks many disables if pressed before the focus starts.", "Багато контролю. BKB допомагає проти частини ефектів, якщо натиснути до початку фокуса.")),
            _ => ("", "")
        };
        bool useGenericCounter = !automatic || cause is DeathCause feedback && !matchups!.Any(s => feedback.Matches(s.Threat));
        if (useGenericCounter && ((counter == "dust" && minutes >= 5) || (minutes >= 8 && (hasBoots || minutes >= 15))) &&
            !(counter == "ghost" && magicAttacks) && !(counter == "force_staff" && movementRisk) &&
            counter.Length > 0 && !(slowFarm && threat is Threat.Mobility or Threat.Evasion or Threat.Illusions or Threat.Healing)
            && !(threat == Threat.Silence && owned.Overlaps(["manta", "cyclone", "wind_waker", "black_king_bar", "lotus_orb", "guardian_greaves"]))
            && !owned.Contains(counter) && !owned.Any(item => Includes(item, counter)))
            return Plan(counter, state, counterReason) with { Category = focus is null ? Loc.T("Threat response", "Відповідь на загрозу") : Loc.T($"Against {focus.Name}", $"Проти {focus.Name}") };

        if (state.Seconds is < 0 && !owned.Contains("tango"))
            return Plan("tango", state, Loc.T("Regen reserve for the first lane trades.", "Запас регену на перші розміни на лінії."));
        if (minutes is >= 1 and < 10 && state.Health is <= 45
            && hero.Key is not "npc_dota_hero_huskar" and not "npc_dota_hero_medusa" && !owned.Overlaps(["tango", "flask"]))
            return Plan("tango", state, Loc.T("Regen helps you stay in lane after a trade.", "Реген допоможе залишитися на лінії після розміну."));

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
            string reason = pinned ? Loc.T("Next available item from your pinned build.", "Наступний доступний предмет із твого закріпленого білду.")
                : usual is not null ? Loc.T($"Core build. In your history with this slot: {usual.Wins}W / {usual.Losses}L; purchase frequency alone does not raise priority.", $"Базова збірка. У твоїй історії з цим слотом: {usual.Wins} пер. / {usual.Losses} пор.; сама частота покупки не підвищує пріоритет.")
                : i == 0 ? Loc.T("First core item in this hero's standard build.", "Перший слот у базовій збірці для цього героя.") : Loc.T($"Hero core · item {i + 1} of {core.Length}.", $"Основа героя · предмет {i + 1} із {core.Length}.");
            return Plan(key, state, reason) with { Category = pinned ? Loc.T("Your build", "Твій білд") : Loc.T("Buy", "Покупка") };
        }
        var alternatives = role switch
        {
            Position.Support => new[] { "force_staff", "glimmer_cape", "lotus_orb", "sheepstick" },
            Position.Offlane => ["pipe", "lotus_orb", "assault", "shivas_guard"],
            _ => ["black_king_bar", hero.Ranged ? "hurricane_pike" : "abyssal_blade", "sheepstick"]
        };
        var next = alternatives.FirstOrDefault(x => !owned.Contains(x) && !owned.Any(item => Includes(item, x)));
        if (next is not null)
            return Plan(next, state, Loc.T("Next slot after core build. Match it against the threat you need to answer.", "Наступний слот після базової збірки. Звір із загрозою, яку потрібно закрити."));
        return new(Loc.T("Core slots completed", "Базові слоти зібрано"), Loc.T("Check buyback and free slots", "Перевір викуп і вільні слоти"), Loc.T("Switch threat in settings if you need a specific answer.", "Перемкни загрозу в налаштуваннях, якщо потрібна конкретна відповідь."), Loc.T("Buy", "Покупка"));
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
            return Response("enchanted_mango", Loc.T("Mana reserve", "Запас мани"), Loc.T("Mana dropped under pressure. Mango gives an instant burst for Mana Shield.", "Мана просіла під тиском. Mango дасть разове поповнення для Mana Shield."));
        if (lane && pressure && !manaShield && hero.Key != "npc_dota_hero_huskar" && state.Health <= 45
            && !Has("tango") && !Has("flask"))
            return Response("tango", Loc.T("Regen for next trade", "Реген на наступний розмін"), Loc.T("Health is low with no regen in inventory. Order Tango and recover behind your wave.", "Здоров'я просіло, регену в речах немає. Замов Tango й відновись за своєю хвилею."));
        if (lane && !(controlled && state.Seconds >= 480) && pressure && (threat is Threat.Magic or Threat.Silence || controlled || silence) && !Has("magic_stick"))
            return Response("magic_stick", Loc.T("Against lane spells", "Проти заклинань на лінії"), Loc.T("When enemies cast frequently nearby, Stick builds charges for the next trade.", "Якщо суперник часто застосовує здібності поруч, Stick накопичить заряди для наступного розміну."));
        if ((silence || threat == Threat.Silence) && (pressure || silence) && state.Seconds >= 480
            && !new[] { "manta", "cyclone", "lotus_orb", "guardian_greaves", "black_king_bar" }.Any(Has))
        {
            var target = build.Core.Contains("manta") ? "manta" : "cyclone";
            return Response(target, Loc.T("Answer to silence", "Відповідь на сайленс"), Loc.T("A personal dispel helps against dispellable silence. Verify the effect before buying.", "Для сайленсу, що знімається, стане в пригоді власне розвіювання. Звір ефект перед покупкою."), "wind_lace", "blade_of_alacrity");
        }
        if (controlled && state.Seconds >= 480)
        {
            var target = role == Position.Support ? "force_staff" : "black_king_bar";
            if (!Has(target))
                return role == Position.Support
                    ? Response(target, Loc.T("Repeated control", "Повторний контроль"), Loc.T("You were caught multiple times. Force helps reposition before initiation or after stun ends.", "Тебе кілька разів зловили. Force допоможе змінити позицію до ініціації або після завершення стану."), "fluffy_hat")
                    : Response(target, Loc.T("Repeated control", "Повторний контроль"), Loc.T("Prepare BKB for the next engage. Activate before control if the enemy spell is blocked by immunity.", "Підготуй BKB до наступного заходу. Активуй до контролю, якщо здібність ворога блокується несприйнятливістю."), "ogre_axe");
        }
        if (!pressure) return null;
        if (threat == Threat.Physical && lane && !Has("chainmail") && !Has("ring_of_protection"))
        {
            if (build.Core.Contains("phase_boots") && (!hasBoots || owned.Contains("boots")))
                return Response("phase_boots", Loc.T("Lane armor", "Броня для лінії"), Loc.T("If right-clicks push you out, start Phase Boots with armor. It's part of the hero's standard build.", "Якщо тебе вибивають звичайними атаками, почни Phase Boots із броні. Це частина штатної збірки героя."), "chainmail", "boots");
            return Response("ring_of_protection", Loc.T("Lane armor", "Броня для лінії"), Loc.T("Against right-clicks, a cheap ring adds armor for the next trade.", "Проти звичайних атак недороге кільце додасть броні до наступного розміну."));
        }
        if (lane && !hasBoots && state.Seconds >= 120)
            return Response("boots", Loc.T("Escape trades", "Вихід із розміну"), Loc.T("After losing HP it's harder to keep spacing. Boots help step behind creeps and approach the wave again.", "Після втрати здоров'я важче тримати дистанцію. Чоботи допоможуть відійти за кріпів і знову підійти до хвилі."));
        if (threat == Threat.Magic && state.Seconds >= 480)
        {
            var target = role == Position.Support ? "glimmer_cape" : "black_king_bar";
            if (!Has(target)) return Response(target, Loc.T("Burst protection", "Захист від прокасту"), role == Position.Support
                ? Loc.T("Against magic burst danger, Glimmer protects you or an ally.", "За загрози магічного прокасту Glimmer дасть захист тобі або союзнику.")
                : Loc.T("If spells are draining your HP, prepare BKB before the next engage.", "Якщо здоров'я тане від заклинань, готуй BKB до наступного заходу."), "ogre_axe", "shawl", "cloak");
        }
        if (state.Seconds >= 720 && (role == Position.Support || threat == Threat.Physical))
        {
            var target = role == Position.Support && threat == Threat.Physical ? "ghost" :
                role == Position.Support ? "force_staff" : build.Core.Contains("hurricane_pike") ? "hurricane_pike" : "";
            if (target.Length > 0 && !Has(target)) return Response(target, Loc.T("Break focus", "Вихід із фокуса"), target == "ghost"
                ? Loc.T("Against right-click focus, Ghost buys time to disengage. Watch out for remaining enemy magic damage.", "Під час фокуса звичайними атаками Ghost дасть час відійти. Враховуй решту магічної шкоди у суперника.")
                : Loc.T("When you are being focused, extra mobility helps break distance.", "Коли тебе фокусять, додаткове переміщення допоможе розірвати дистанцію."), "fluffy_hat", "ogre_axe");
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
        string category = Loc.T("Buy", "Покупка");
        if (!state.InventoryKnown || state.Gold is null)
            return new(item.Name, Loc.T($"{item.Cost:N0} gold · full item price", $"{item.Cost:N0} зол. · ціна цілого предмета"), reason, category, ItemKey: key);

        var owned = state.Items.GroupBy(x => x).ToDictionary(group => group.Key, group => group.Count());
        var missing = Missing(key, owned, true);
        if (missing.Count == 0)
            return new(item.Name, Loc.T("Components owned · check assembly in shop", "Компоненти вже є · перевір збірку в магазині"), reason, category, ItemKey: key);
        var remaining = missing.Sum(x => x.Cost);
        if (state.Gold >= remaining)
            return new(item.Name, Loc.T($"Enough gold · {remaining:N0} left to buy", $"Вистачає золота · залишилось купити на {remaining:N0}"), reason, category, ItemKey: key);
        var priorities = preferred.Select(key => catalog.Data.Items.GetValueOrDefault(key)).OfType<Item>().ToArray();
        var ordered = priorities.Where(missing.Contains).Concat(missing).ToList();
        var part = ordered.FirstOrDefault(x => x.Cost <= state.Gold);
        if (part != null && missing.Count > 1)
            return new(item.Name, Loc.T($"Buy {part.Name} now · {part.Cost:N0}g", $"Зараз візьми {part.Name} · {part.Cost:N0} зол."), reason, category, Shortfall: remaining - state.Gold, ItemKey: key);
        var first = ordered[0];
        return new(item.Name, missing.Count > 1
            ? Loc.T($"Save for {first.Name} · need {first.Cost - state.Gold:N0}", $"Збирай на {first.Name} · бракує {first.Cost - state.Gold:N0}")
            : Loc.T($"Need {remaining - state.Gold:N0} more gold", $"Бракує {remaining - state.Gold:N0} зол."), reason, category, Shortfall: remaining - state.Gold, ItemKey: key);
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
            else parts.Add(new(Loc.T("recipe", "рецепт"), item.Cost - componentCost, [], 0));
        }
        return parts;
    }
}
