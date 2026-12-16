using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DotaCoach;

static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var catalog = new Catalog();
        if (args is ["--replay", var recording, var comparison])
        {
            MatchReplay.Compare(recording,comparison,catalog);
            return 0;
        }
        if (args is ["--review-check", var reviewReport])
        {
            var loaded = new MatchReview(MatchReplay.DefaultFolder).Load(catalog, null, CancellationToken.None);
            File.WriteAllText(reviewReport, Loc.T(
                $"Readable matches: {loaded.Games.Length}; frames: {loaded.Games.Sum(game => game.Frames.Length)}; events: {loaded.Games.Sum(game => MatchReview.Events(game, catalog).Count())}; skipped: {loaded.Skipped}",
                $"Читаних матчів: {loaded.Games.Length}; кадрів: {loaded.Games.Sum(game => game.Frames.Length)}; епізодів: {loaded.Games.Sum(game => MatchReview.Events(game, catalog).Count())}; пропусків: {loaded.Skipped}"));
            return loaded.Games.Length == 0 ? 1 : 0;
        }
        if (args is ["--history-check", var reportFile])
        {
            var history = PlayHistory.Load(MatchReplay.DefaultFolder, catalog, null, DateTime.UtcNow);
            var lines = new List<string> { $"Matches: {history.Matches}; wins: {history.Wins}; losses: {history.Losses}; unknown: {history.Matches - history.Wins - history.Losses}" };
            foreach (var hero in catalog.Data.Heroes)
                foreach (var role in new[] { Position.Carry, Position.Mid, Position.Offlane, Position.Support })
                    foreach (bool? mode in new bool?[] { true, false, null })
                    if (history.For(hero.Key, role, mode) is { } profile && profile.Turbo == mode)
                    {
                        lines.Add($"{hero.Name} | {role} | Turbo={mode} | {profile.Wins}W/{profile.Losses}L/{profile.Unknown}? | " +
                            string.Join(", ", profile.Items.Select(item => $"{catalog.Data.Items[item.Key].Name} ({item.Wins}W/{item.Losses}L, timing observed {item.TimingMatches})")));
                        foreach (int minute in new[] { 10, 15, 20, 25 })
                            foreach (var item in profile.Items)
                            {
                                var evidence = history.Evidence(SettingsWindow.DemoState(hero) with { Seconds = minute * 60, Turbo = mode }, role, item.Key);
                                if (evidence.Score != 0) lines.Add($"  {minute}:00 | {catalog.Data.Items[item.Key].Name} | score {evidence.Score:+0;-0} | {evidence.Describe()}");
                            }
                    }
            File.WriteAllLines(reportFile, lines);
            return 0;
        }
        if (args is ["--ready-check", var screenshot, var result])
        {
            if (string.Equals(Path.GetFullPath(screenshot), Path.GetFullPath(result), StringComparison.OrdinalIgnoreCase)) return 1;
            using var input = File.OpenRead(screenshot);
            var frame = BitmapDecoder.Create(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
            var formatted = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
            int width = (int)(frame.PixelWidth * ReadyButton.CropWidth), height = (int)(frame.PixelHeight * ReadyButton.CropHeight);
            int left = (int)(frame.PixelWidth * ReadyButton.CropLeft), top = (int)(frame.PixelHeight * ReadyButton.CropTop);
            if (width <= 0 || height <= 0 || width > 4096 || height > 2304) return 1;
            var pixels = new byte[width * height * 4];
            formatted.CopyPixels(new Int32Rect(left, top, width, height), pixels, width * 4, 0);
            var position = ReadyButton.Find(pixels, width, height, frame.PixelWidth, frame.PixelHeight);
            File.WriteAllText(result, position is ReadyPoint p ? $"Ready button: {left + p.X}, {top + p.Y}" : "No ready button");
            return 0;
        }
        if (args is ["--self-test", var report])
        {
            var priorLanguage = Loc.Current;
            try
            {
                foreach (var lang in new[] { "en", "uk" })
                {
                    Loc.Set(lang);
                    SelfTest(catalog).GetAwaiter().GetResult();
                }
                File.WriteAllText(report, $"PASS · {catalog.Data.Heroes.Length} heroes and matchup profiles, coaching, match tools, 7.42 schedules, EN/UK UI, EN/RU auto-accept, autodraft, match review, ready gate, HTTP integration and WAV resources");
                return 0;
            }
            catch (Exception error)
            {
                File.WriteAllText(report, error.ToString());
                return 1;
            }
            finally { Loc.Set(priorLanguage); }
        }
        if (args is ["--motion-check", var motionReport])
        {
            try
            {
                CheckInterfaceMotion();
                File.WriteAllText(motionReport, "PASS · WPF clocks, staggered entrance, interruption and disabled motion");
                return 0;
            }
            catch (Exception error)
            {
                File.WriteAllText(motionReport, error.ToString());
                return 1;
            }
        }
        if (args is ["--hud-check", var reportPath])
        {
            try
            {
                CheckHudWindow(catalog);
                File.WriteAllText(reportPath, "PASS · overlay styles, native hit testing, exact position, scale and slider binding");
                return 0;
            }
            catch (Exception error)
            {
                File.WriteAllText(reportPath, error.ToString());
                return 1;
            }
        }
        if (args is ["--capture", _] or ["--capture", _, "classic" or "monochrome"])
        {
            string directory = args[1];
            Directory.CreateDirectory(directory);
            try
            {
                _ = new Application();
                new SettingsWindow(catalog, new Preferences { Monochrome = args is [_, _, "monochrome"] }, null)
                    .Capture(directory, releaseOnly: args.Length == 3);
                return 0;
            }
            catch (Exception error)
            {
                File.WriteAllText(Path.Combine(directory, "error.txt"), error.ToString());
                return 1;
            }
        }
        if (args is ["--install-gsi", var root])
        {
            var settings = Preferences.Load();
            settings.GamePath = root;
            settings.Save();
            GameSetup.Install(root, settings.Token);
            return 0;
        }
        using var mutex = new Mutex(true, "Local\\DotaCoach-Local", out var first);
        var earlyPrefs = Preferences.Load();
        Loc.Set(earlyPrefs.Language);
        if (!first)
        {
            MessageBox.Show(Loc.T("Dota Coach is already running. Open settings from the taskbar.", "Dota Coach уже запущено. Відкрийте налаштування на панелі завдань."), "Dota Coach");
            return 0;
        }
        var prefs = earlyPrefs;
        Receiver? receiver = new(prefs.Token, catalog: catalog);
        try { receiver.StartAsync().GetAwaiter().GetResult(); }
        catch (IOException error)
        {
            receiver.DisposeAsync().AsTask().GetAwaiter().GetResult();
            receiver = null;
            MessageBox.Show(Loc.T($"Could not open local port {Receiver.Port}. {error.Message}\nDemo mode is available.", $"Не вдалося відкрити локальний порт {Receiver.Port}. {error.Message}\nДоступний деморежим."), "Dota Coach");
        }
        try
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            return app.Run(new SettingsWindow(catalog, prefs, receiver));
        }
        finally { receiver?.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }

    private static async Task SelfTest(Catalog catalog)
    {
        var coach = new Coach(catalog);
        CheckHudGeometry();
        CheckMatchTools(catalog, coach);
        CheckSituationalMatchups(catalog, coach);
        CheckDeathFeedback(catalog, coach);
        CheckOpening(catalog, coach);
        CheckDraftAndStarter(catalog, coach);
        CheckAdaptiveCoaching(catalog, coach);
        CheckCoachingProgression(catalog, coach);
        CheckPlayHistory(catalog);
        MatchResultsTests.Run();
        await MatchResultsTests.RunReceiverAsync();
        OutcomeLearningTests.Run(catalog);
        CheckAutoAccept();
        CheckAutoDraft(catalog);
        ReviewTests.Run(catalog);
        foreach (var hero in catalog.Data.Heroes)
        {
            Assert(catalog.Builds.TryGetValue(hero.Key, out var build), hero.Name + " missing a build");
            Assert(build!.Core.All(catalog.Data.Items.ContainsKey), hero.Name + " missing an item");
            foreach (var role in Enum.GetValues<Position>())
            foreach (var threat in Enum.GetValues<Threat>())
            foreach (var second in new[] { -30, 240, 800, 1900 })
            {
                var sample = SettingsWindow.DemoState(hero) with { Seconds = second };
                var advice = coach.Explain(hero, sample, role, threat);
                Assert(advice.Buy.Title.Length > 0 && advice.Action.Length > 0, hero.Name + " empty recommendation");
                advice = coach.Explain(hero, sample with { Gold = null, InventoryKnown = false }, role, threat);
                Assert(advice.Buy.Detail.Length > 0, hero.Name + " incomplete item advice");
                advice = coach.Explain(hero, sample with { Items = build.Core }, role, threat);
                Assert(advice.Buy.Detail.Length > 0, hero.Name + " incomplete completed build advice");
            }
        }
        var axe = catalog.Find("npc_dota_hero_axe")!;
        var demo = SettingsWindow.DemoState(axe);
        Assert(coach.Explain(axe, demo with { Health = 16 }, Position.Auto, Threat.Auto).Voice == "health", "Low HP");
        Assert(coach.Explain(axe, demo with { Mana = 16 }, Position.Offlane, Threat.Auto).Voice == "mana", "Low mana");
        Assert(coach.Explain(axe, demo with { UltimateCooldown = 50 }, Position.Offlane, Threat.Auto).Voice == "cooldown", "Ult cooldown");
        Assert(coach.Explain(axe, demo with { Alive = false, Health = 0 }, Position.Auto, Threat.Auto).Voice is null, "Dead player");
        var lane = demo with { Items = [], Gold = 550, Seconds = 360, UnderPressure = true, Health = 65 };
        Purchase Pick(Status state, Threat threat, Position role = Position.Offlane) =>
            coach.Explain(axe, state, role, threat).Buy;
        Assert(Pick(lane with { Health = 30 }, Threat.Magic).Title == "Tango", "Missing sustain");
        Assert(Pick(lane, Threat.Magic).Title == "Magic Stick", "Spell harassment");
        Assert(Pick(lane, Threat.Physical).Detail.Contains("Chainmail"), "Buy armor component before damage");
        Assert(Pick(lane with { Items = ["magic_wand"] }, Threat.Magic).Title != "Magic Stick", "Wand covers Stick");
        var caught = lane with { Seconds = 1000, UnderPressure = false, ShoppingControl = true, Gold = 1100 };
        Assert(Pick(caught, Threat.Healing).Detail.Contains("Ogre Axe"), "Control overrides offensive draft counter");
        Assert(Pick(caught, Threat.Healing, Position.Support).Detail.Contains("Fluffy Hat"), "Support control response");
        Assert(Pick(caught with { ShoppingControl = false, ShoppingSilence = true }, Threat.Auto).Title.Contains("Eul"), "Observed silence");
        Assert(Pick(caught with { Seconds = 1700, BuybackCooldown = 0, BuybackCost = 1800, Gold = 1850 }, Threat.Auto).Detail.StartsWith(Loc.T("Save for", "Збирай на")), "Reactive purchase respects reserve");
        var am = catalog.Find("npc_dota_hero_antimage")!;
        var stalled = lane with { Seconds = 740, UnderPressure = false, LastHits = 12, RecentFarmRate = 1 };
        Assert(coach.Explain(am, stalled, Position.Carry, Threat.Illusions).Buy.Title == "Battle Fury", "Protect farming timing without an imperative route message");
        var shop = new MatchTelemetry();
        var stamp = DateTime.UtcNow;
        shop.Observe(lane with { Silenced = true }, stamp);
        Assert(shop.Observe(lane with { Alive = false, Seconds = 380 }, stamp.AddSeconds(1))!.ShoppingSilence, "Remember threat across death");
        Assert(!shop.Observe(lane with { Seconds = 451 }, stamp.AddSeconds(2))!.ShoppingSilence, "Expire shop memory");
        var burst = demo with { Health = 16, Mana = 10, UnderPressure = true, UltimateCooldown = 50 };
        Advice React(Status state) => coach.Explain(axe, state, Position.Offlane, Threat.Auto);
        Assert(React(burst with { Paused = true }).Voice == null, "Pause quiets emergency");
        Assert(React(burst with { Alive = false, RespawnSeconds = 23 }).Action.Contains("23"), "Death countdown");
        Assert(React(burst with { ReadyItems = ["guardian_greaves"] }).ActionItem == "guardian_greaves", "Dual-resource emergency");
        Assert(React(burst with { ReadyItems = ["faerie_fire"] }).ActionItem == "faerie_fire", "Pocket heal");
        Assert(React(burst with { ReadyItems = ["faerie_fire"], Muted = true }).ActionItem is null, "Muted pocket heal");
        Assert(React(burst with { Health = 12, WandCharges = 2, ReadyItems = ["magic_stick"] }).Voice == "stick", "Use remaining charges at critical HP");
        var escape = burst with { Hero = am.Key, ReadySpells = ["antimage_blink"] };
        Advice Escape(Status snapshot) => coach.Explain(am, snapshot, Position.Carry, Threat.Auto);
        Assert(Escape(escape).Action == Loc.T("Blink back", "Блінк назад") && Escape(escape with { Rooted = true }).Action != Loc.T("Blink back", "Блінк назад")
            && Escape(escape with { Silenced = true }).Action != Loc.T("Blink back", "Блінк назад"), "Escape availability");
        Assert(React(burst with { Health = 47 }).Action == Loc.T("Drop focus", "Скинь фокус"), "Pressure before mana and ultimate cooldown");
        Assert(React(demo with { Mana = 12, MaxMana = 0 }).Voice != "mana", "No mana pool");
        Assert(React(demo with { Mana = 12, ReadyItems = ["clarity"] }).ActionItem == "clarity", "Use Clarity during safe recovery");
        Assert(React(demo with { Seconds = 1800, BuybackCooldown = 0, BuybackCost = 1800, Gold = 1100 }).Buy.Why.Contains(1100.ToString("N0")), "Partial buyback saved");
        var siege = new MatchTelemetry();
        var defense = demo with { AncientHp = 3000, TeleportReady = true, UltimateCooldown = 50 };
        siege.Observe(defense, stamp);
        var attacked = siege.Observe(defense with { AncientHp = 2800 }, stamp.AddSeconds(1))!;
        Assert(React(attacked).Action == Loc.T("Defend the Ancient", "Захисти трон") && React(attacked).Why.Contains(Loc.T("Teleport is ready", "Телепорт готовий")), "Defend observed Ancient damage");
        Assert(!React(attacked with { Rooted = true }).Why.Contains(Loc.T("Teleport is ready", "Телепорт готовий")), "Root prevents TP call");
        Assert(React(attacked with { Alive = false, BuybackCooldown = 0, BuybackCost = 500 }).Why.Contains(Loc.T("Buyback is ready", "Викуп доступний")), "Consider buyback under siege");
        Assert(!siege.Observe(defense with { AncientHp = 2800, Seconds = defense.Seconds + 7 }, stamp.AddSeconds(7))!.BaseUnderAttack, "Expire siege");
        Assert(!siege.Observe(defense with { AncientHp = null }, stamp.AddSeconds(8))!.BaseUnderAttack, "Unknown Ancient telemetry");
        using var mapPacket = JsonDocument.Parse("""
            {"hero":{"name":"npc_dota_hero_axe","health_percent":80,"mana_percent":60,"alive":true,"xpos":-1100,"ypos":-1100},
             "map":{"clock_time":850},"player":{"team_name":"radiant"},
             "minimap":{"o1":{"unitname":"npc_dota_hero_lion","team":2,"xpos":120,"ypos":120},
                        "o2":{"unitname":"npc_dota_hero_sniper","team":3,"xpos":380,"ypos":420},
                        "o3":{"unitname":"npc_dota_hero_axe","team":2,"xpos":-1100,"ypos":-1100}}}
            """);
        var rotationState = Gsi.Parse(mapPacket.RootElement)!;
        var seenUnits = rotationState.Units!;
        var rotationHistory = new MatchTelemetry();
        Assert(rotationHistory.Observe(rotationState, stamp)!.Gank is null, "Confirm map signal");
        Assert(rotationHistory.Observe(rotationState, stamp.AddSeconds(1))!.Gank is null, "Brief marker overlap does not trigger a rotation");
        var openGank = rotationHistory.Observe(rotationState, stamp.AddSeconds(2))!;
        Assert(React(openGank).Action == Loc.T("Gank: Sniper · mid", "Ганг: Sniper · мід") && React(openGank).Why.Contains("Lion"), "Visible target and allied support");
        Assert(rotationHistory.Observe(rotationState with { Units = [seenUnits[0]] }, stamp.AddSeconds(3))!.Gank is null, "Drop lost target");
        Assert(TeamMap.Find(rotationState with { Units = [..seenUnits, new("npc_dota_hero_sven", 3, 415, 490)] }) is null, "No local advantage");
        Assert(TeamMap.Find(rotationState with { EnemySightings = [new(new("npc_dota_hero_sven", 3, 500, 500), 847, 3)] }) is null,
            "Recently missing enemy prevents an optimistic gank suggestion");
        Assert(TeamMap.Find(rotationState with { Units = [..seenUnits, new("npc_dota_badguys_tower1_mid", 3, 400, 490, true)] }) is null, "Exclude visible tower dive");
        Assert(TeamMap.Find(rotationState with { Health = 30 }) is null && TeamMap.Find(rotationState with { Mana = 10 }) is null
            && TeamMap.Find(rotationState with { UnderPressure = true }) is null && TeamMap.Find(rotationState with { X = 6000 }) is null, "Rotation readiness");
        Assert(TeamMap.Allies(rotationState).Length == 1 && TeamMap.AllySituation(rotationState, seenUnits[0]).Contains(Loc.T("enemies", "ворогів")), "Local player excluded and visible contact shown");
        Assert(TeamMap.Find(rotationState with { Side = "dire", Hero = "npc_dota_hero_sven", Units = [new("npc_dota_hero_lion",3,120,120),new("npc_dota_hero_axe",2,380,420)] }) is not null, "Dire orientation");
        var rescueHistory = new MatchTelemetry();
        var rescueState = rotationState with { X = -650, Y = -650, ReadyItems = ["glimmer_cape"],
            Units = [new("npc_dota_hero_lion", 2, 0, 0), new("npc_dota_hero_sven", 3, 1100, 0), new("npc_dota_hero_sniper", 3, 1150, 0)] };
        Assert(rescueHistory.Observe(rescueState, stamp)!.RescueAlly is null, "One frame cannot trigger rescue");
        var oneApproached = rescueState with { Units = [rescueState.Units[0], rescueState.Units[1] with { X = 850 }, rescueState.Units[2]] };
        Assert(rescueHistory.Observe(oneApproached, stamp.AddSeconds(1.5))!.RescueAlly is null, "A single moving enemy does not establish a rescue");
        var converged = rescueHistory.Observe(oneApproached with { Units = [oneApproached.Units[0],
            oneApproached.Units[1], oneApproached.Units[2] with { X = 900 }] }, stamp.AddSeconds(2))!;
        Assert(React(converged).ActionItem == "glimmer_cape" && React(converged).Action.Contains("Lion"), "Approach and ready save");
        Assert(React(converged with { ReadyItems = [], ReadySpells = ["axe_berserkers_call"] }).Action.Contains(Loc.T("Check approach", "Перевір підхід")), "Conditional counter-initiation");
        var closeBuy = openGank with { InventoryKnown = true, Items = ["phase_boots"], Gold = 2050 };
        Assert(coach.Explain(axe, closeBuy, Position.Carry, Threat.Auto).Action.Contains("200"), "Price of leaving a nearly complete Blink");
        var follow = new RotationFollowup();
        follow.Observe(openGank, React(openGank), stamp, catalog);
        var moving = openGank with { X = -810, Y = -810 };
        follow.Observe(moving, React(moving), stamp.AddSeconds(2), catalog);
        var lost = moving with { Units = [seenUnits[0]], Gank = null };
        Assert(follow.Observe(lost, React(lost), stamp.AddSeconds(3), catalog).Action != Loc.T("Re-evaluate gank", "Перевір ганг"), "One missing packet cannot cancel a rotation");
        Assert(follow.Observe(lost, React(lost), stamp.AddSeconds(4), catalog) is { Voice: null, Urgent: false } reassessed && reassessed.Action == Loc.T("Re-evaluate gank", "Перевір ганг"),
            "Sustained loss of visibility yields a quiet, conditional cue");
        Assert(follow.Observe(lost, React(lost), stamp.AddSeconds(7), catalog).Action != Loc.T("Re-evaluate gank", "Перевір ганг"), "Only one reassessment episode");
        Assert(new RotationFollowup().Observe(lost,React(lost),stamp,catalog).Action != Loc.T("Re-evaluate gank", "Перевір ганг"), "No unoffered reassessment");
        var keyed = converged with { ReadySlots = [null, "glimmer_cape", null, null, null, null] };
        string[] labels = ["Z","X","C","V","B","N"];
        Assert(ItemBinding.Apply(React(keyed), keyed, labels).Action.StartsWith("[X]"), "Key follows slot");
        Assert(ItemBinding.Apply(React(keyed), keyed with { ReadySlots = [null,null,"glimmer_cape",null,null,null] },labels).Action.StartsWith("[C]"), "Moved slot");
        var scratchLog = Path.Combine(Path.GetTempPath(), $"dotacoach-{Guid.NewGuid():N}.jsonl");
        try
        {
            var j = new DecisionJournal(scratchLog);
            j.Observe("test",openGank,React(openGank),Position.Offlane,Threat.Auto);
            j.Observe("test",openGank with { Seconds = 855 },React(openGank),Position.Offlane,Threat.Auto);
            j.Rate(j.Read().Single(), Loc.T("Late", "Запізно"));
            j.End();
            var reviewed = new DecisionJournal(scratchLog).Read().Single();
            Assert(reviewed.End == 855 && reviewed.Rating == Loc.T("Late", "Запізно") && reviewed.Evidence.Contains(Loc.T("health", "здоров'я")), "Journal survives restart and deduplicates");
        }
        finally { File.Delete(scratchLog); }
        var tactical = new MatchTelemetry();
        var plain = demo with { X = 0, Y = 0, Health = 75, Seconds = 650, Silenced = false, Units = [
            new("npc_dota_hero_lion",3,1600,0), new("npc_dota_hero_sven",3,1500,0)] };
        tactical.Observe(plain,stamp);
        var rush = tactical.Observe(plain with { Health = 49, Units = [
            new("npc_dota_hero_lion",3,1050,0), new("npc_dota_hero_sven",3,1000,0)] },stamp.AddSeconds(1))!;
        Assert(!rush.Incoming && rush.LossPerSecond >= 20, "A single approach frame cannot establish incoming movement");
        var observedApproach = tactical.Observe(rush, stamp.AddSeconds(2))!;
        Assert(observedApproach.Incoming && React(observedApproach with { Health = 80, UnderPressure = false })
            is { Voice: null, Urgent: false } mapCue && mapCue.Action == Loc.T("Check the minimap", "Перевір мінікарту"), "Confirmed movement produces a quiet map observation");
        Assert(React(observedApproach with { Seconds = 16, Health = 80, UnderPressure = false }).Action != Loc.T("Check the minimap", "Перевір мінікарту"),
            "Opening movements are not treated as an incoming fight");
        Assert(React(rush with { ReadyItems = ["magic_stick"], WandCharges = 9 }).Voice == "stick", "Predict early item use");
        Assert(React(plain with { Health = 49, ReadyItems = ["magic_stick"], WandCharges = 9 }).Voice != "stick", "Stable HP avoids panic");
        tactical.Reset();
        for (int n=0;n<2;n++)
        {
            tactical.Observe(plain with { Silenced = true },stamp.AddSeconds(n*10));
            tactical.Observe(plain with { Alive = false },stamp.AddSeconds(n*10+1));
        }
        var revived = tactical.Observe(plain,stamp.AddSeconds(22))!;
        Assert(revived.SilenceDeaths == 2 && React(revived).Buy.Category == Loc.T("Repeated silence", "Повторний сайленс"), "Death-pattern counter");
        Assert(React(plain with { ItemLocations = new() { ["black_king_bar"]="stash" } }).Action.Contains(Loc.T("stash", "тайник")), "Wait for delivery");
        Assert(React(plain with { UltimateCooldown=15 }).Action.Contains(Loc.T("15s", "15 с")), "Next resource window");
        var far = new MapUnit("enemy",3,4500,0);
        var walking = TeamMap.Arrival(plain,far);
        var teleport = TeamMap.Arrival(plain with { TeleportReady=true, Units=[new("tower",2,3600,0,true)] },far);
        Assert(teleport.Seconds < walking.Seconds && teleport.Route.Contains(Loc.T("TP", "ТП")), "TP travel estimate");
        Assert(BindingImport.Parse("\"Inventory1\" { \"Key\" \"z\" } \"Inventory2QuickCast\" { \"Key\" \"x\" \"Modifier\" \"alt\" }") is ["Z","ALT+X","","","",""], "Steam slot and modifier import");
        var checkDir=Directory.CreateTempSubdirectory("coach-review-").FullName;
        try
        {
            var testJournal=new DecisionJournal(Path.Combine(checkDir,"journal.txt"));
            var use = plain with { Health=16, ReadyItems=["magic_wand"], WandCharges=9,
                ItemLocations=new(){["magic_wand"]="inventory"}, Cooldowns=new(){["magic_wand"]=0} };
            testJournal.Observe("practice",use,React(use),Position.Offlane,Threat.Auto);
            var used=use with { Seconds=651, Health=48, ReadyItems=[], WandCharges=null, Cooldowns=new(){["magic_wand"]=12} };
            testJournal.Observe("practice",used,React(used),Position.Offlane,Threat.Auto);
            testJournal.End();
            Assert(DecisionJournal.Highlights(testJournal.Read()).First().Outcome?.Contains(Loc.T("used", "застосовано"))==true,"Verified item outcome and recap");
            var recording=new MatchReplay(checkDir);
            var replayIntel = new MatchIntel(catalog, coach);
            var replayEnemy = catalog.Search("Bloodseeker")!;
            void Record(Status sample, DateTime at)
            {
                const DeathCause cause = DeathCause.Control;
                var situation = replayIntel.Analyze(axe, sample, Position.Offlane, Threat.Auto,
                    [replayEnemy.Id], namedEnemies: [replayEnemy.Id], cause: cause);
                var advice = coach.Explain(axe, sample, situation.Role, situation.Priority, situation.Focus, situation.Matchups, cause);
                recording.Observe("practice", at, sample, situation.Role, situation.Priority, advice.Action,
                    situation.Focus?.Key, advice.Buy.Title, [replayEnemy.Id], [replayEnemy.Id], Threat.Auto, cause);
            }

            Record(use, stamp);
            Record(used, stamp.AddSeconds(1));
            var reportPath=Path.Combine(checkDir,"comparison.txt");
            MatchReplay.Compare(Directory.GetFiles(checkDir,"*.jsonl").Single(),reportPath,catalog);
            Assert(File.ReadAllText(reportPath).Contains(Loc.T("Frames: 2, differing decisions: 0", "Кадрів: 2, відмінних рішень: 0")),"Record and replay two decisions");
        }
        finally { foreach (var path in Directory.GetFiles(checkDir)) File.Delete(path); Directory.Delete(checkDir); }
        var danger = demo with { Health = 19, WandCharges = 12, ReadyItems = ["magic_wand"] };
        Assert(coach.Explain(axe, danger, Position.Offlane, Threat.Auto) is { Voice: "stick", Urgent: true }, "Ready Wand");
        Assert(coach.Explain(axe, danger with { Muted = true }, Position.Offlane, Threat.Auto).Voice == "health", "Muted Wand");
        Assert(coach.Explain(axe, demo with { Health = 37, UnderPressure = true }, Position.Offlane, Threat.Auto).Voice == "health", "Recent damage raises warning threshold");
        Assert(coach.Explain(axe, demo with { Mana = 19, ReadyItems = ["arcane_boots"] }, Position.Offlane, Threat.Auto).Voice == "arcane", "Ready Arcane Boots");
        var silence = demo with { Health = 45, Silenced = true, ReadyItems = ["black_king_bar"] };
        Assert(coach.Explain(axe, silence, Position.Offlane, Threat.Auto) is { Voice: "bkb", Urgent: true }, "Urgent BKB");
        Assert(coach.Explain(axe, silence with { Stunned = true }, Position.Offlane, Threat.Auto).Voice != "bkb", "Stun blocks BKB prompt");
        Assert(coach.Explain(axe, silence with { ReadyItems = [] }, Position.Offlane, Threat.Auto).Voice != "bkb", "BKB cooldown");
        Assert(coach.Explain(axe, danger with { Stunned = true }, Position.Offlane, Threat.Auto).Action == Loc.T("Step back after stun", "Відійди після стану"), "No item command during a stun");
        var late = demo with
        {
            Seconds = 1600, BuybackCooldown = 0, BuybackCost = 1800, Gold = 2450, Items = ["phase_boots"]
        };
        var buyback = coach.Explain(axe, late, Position.Offlane, Threat.Auto);
        Assert(buyback.Action == Loc.T("Save gold for buyback", "Залиш золото на викуп") && buyback.Buy.Title == "Blink Dagger"
            && buyback.Buy.Detail.Contains(1600.ToString("N0")) && buyback.Why.Contains("650"), "Buyback reserve limits spending");
        Assert(coach.Explain(axe, demo with { Items = ["phase_boots", "wind_waker"] },
            Position.Offlane, Threat.Silence).Buy.Title == "Blink Dagger", "Owned Wind Waker already covers Eul's");
        Assert(coach.Explain(axe, demo with { Harassed = true }, Position.Offlane, Threat.Auto).Action == Loc.T("For the next trade", "На найближчий розмін"),
            "Laning advice ends after laning");
        Assert(coach.Explain(axe, demo with { Seconds = 420, Harassed = true }, Position.Offlane, Threat.Auto).Action == Loc.T("Hold the lane", "Збережи лінію"),
            "Repeated harass yields recovery and lane advice");
        Assert(coach.Explain(axe, demo with { RecentControls = 2 }, Position.Offlane, Threat.Auto).Action == Loc.T("Engage from cover next time", "Наступний захід з укриття"),
            "Repeated control yields positioning advice");
        Assert(coach.Explain(axe, demo with { LastHits = 17, RecentFarmRate = 1.0 }, Position.Offlane, Threat.Auto).Action != Loc.T("Change farm route", "Зміни маршрут фарму"),
            "One slow interval cannot produce an imperative farming route");
        Assert(coach.Explain(axe, demo with { LastHits = 17, RecentFarmRate = 1.0 }, Position.Support, Threat.Auto).Action != Loc.T("Change farm route", "Зміни маршрут фарму"),
            "Support is not held to core farm pace");
        Assert(coach.Explain(axe, demo with { RecentFarmRate = 5, LastHits = 55 }, Position.Offlane, Threat.Auto).Action != Loc.T("Change farm route", "Зміни маршрут фарму"),
            "Recovered farm pace clears warning");
        Assert(MatchIntel.Area(demo) == MatchIntel.AreaSafelane && MatchIntel.Area(demo with { Side = "dire" }) == MatchIntel.AreaOfflane
            && MatchIntel.Area(demo with { X = null }) is null, "Lane inference");
        var intel = new MatchIntel(catalog, coach);
        CheckPhysicalMatchups(catalog, coach, intel);
        Assert(intel.Analyze(axe, demo, Position.Auto, Threat.Auto, [12, 89]).Priority == Threat.Illusions, "Infer illusion threat");
        var mid = demo with { Seconds = 420, LastHits = 45, X = 100, Y = 100 };
        Assert(intel.Analyze(axe, mid, Position.Auto, Threat.Auto, [], 1).Role == Position.Offlane &&
            intel.Analyze(axe, mid with { Seconds = 440, X = 4200, Y = -5300 }, Position.Auto, Threat.Auto, [], 1).Role == Position.Offlane,
            "Brief mid visit doesn't flip role");
        var tracker = new RoleTracker();
        Assert(tracker.Observe(1, axe.Key, 100, Position.Offlane, Position.Mid) == Position.Offlane &&
            tracker.Observe(1, axe.Key, 150, Position.Offlane, Position.Mid) == Position.Mid &&
            tracker.Observe(1, axe.Key, 480, Position.Offlane, Position.Offlane) == Position.Mid &&
            tracker.Observe(2, axe.Key, 70, Position.Offlane, null) == Position.Offlane, "Stable role clears with next match");
        var now = new DateTime(2026, 12, 3, 10, 0, 0, DateTimeKind.Utc);
        CheckQuietVoice(coach, axe, demo, now);
        var telemetry = new MatchTelemetry();
        Status? sampled = null;
        for (var index = 0; index < 4; index++)
            sampled = telemetry.Observe(demo with { Health = 70 - index * 10 }, now.AddMilliseconds(350 * index));
        Assert(sampled is { Health: 40, UnderPressure: true, Harassed: true }, "Cumulative damage tracks repeated hits");
        telemetry.Reset();
        for (var index = 0; index <= 4; index++)
            sampled = telemetry.Observe(demo with { Seconds = 540 + index * 10, LastHits = 20 + index,
                Stunned = index is 1 or 3 }, now.AddSeconds(index));
        Assert(sampled is { RecentControls: 2, RecentFarmRate: 6.0 }, "Tracks control edges and last-hit pace");
        Assert(telemetry.Observe(demo, now.AddSeconds(30)) is { RecentControls: 0, UnderPressure: false }, "Clears stale pressure");
        var suggestion = intel.Suggest(new("23456789", [5], [12, 89], [7], true), Position.Offlane);
        Assert(suggestion.Length == 3 && suggestion.All(x => x.Hero.Id is not (5 or 7 or 12 or 89)), "Exclude drafted and banned heroes");
        using var lines = new StreamReader(Catalog.Open("voice-lines.tsv"));
        while (lines.ReadLine() is { } line)
        {
            var key = line.Split('\t', 2)[0];
            using var wave = Catalog.Open("Voice." + key + ".wav");
            using var buffer = new MemoryStream();
            wave.CopyTo(buffer);
            var audio = buffer.ToArray();
            Assert(audio.AsSpan(0, 4).SequenceEqual("RIFF"u8) && audio.AsSpan(8, 4).SequenceEqual("WAVE"u8)
                && audio.Length > 10_000, "Invalid voice " + key);
            Voice.AdjustVolume(audio, 35);
        }
        var port = 41753;
        var token = new string('A', 48);
        await using var receiver = new Receiver(token, port);
        await receiver.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}"), Timeout = TimeSpan.FromSeconds(4) };
        var invalid = await http.PostAsJsonAsync("/dota", new { auth = new { token = "bad" } });
        Assert(invalid.StatusCode == HttpStatusCode.Unauthorized && receiver.Latest.Seen == default, "Unauthorized packet");
        using var packet = new StringContent("""
            {
              "auth": {"token":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"},
              "map":{"clock_time":532,"game_state":"DOTA_GAMERULES_STATE_GAME_IN_PROGRESS"},
              "player":{"gold":940,"activity":"playing","team_name":"radiant"},
              "hero":{"name":"npc_dota_hero_axe","health":245,"max_health":1000,"mana_percent":60,"alive":true,"level":7},
              "items":{"slot0":{"name":"item_black_king_bar","can_cast":true,"cooldown":0},"stash0":{"name":"item_magic_wand","charges":20}},
              "abilities":{"ability3":{"name":"axe_culling_blade","ultimate":true,"level":1,"cooldown":12},"ability0":{"name":"axe_berserkers_call","level":2,"passive":false,"can_cast":true,"cooldown":0}}
            }
            """, System.Text.Encoding.UTF8, "application/json");
        Assert((await http.PostAsync("/dota", packet)).IsSuccessStatusCode, "Valid packet rejected");
        var frame = receiver.Latest.State;
        Assert(frame is { Health: 24, Mana: 60, Gold: 940, Seconds: 532, UltimateCooldown: 12, Items.Length: 2,
            ReadySpells: ["axe_berserkers_call"], ReadyItems: ["black_king_bar"], WandCharges: null },
            "Frame parsing");
        using var draftPacket = new StringContent("""
            {
              "auth":{"token":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"},
              "map":{"matchid":8201234567,"game_state":"DOTA_GAMERULES_STATE_HERO_SELECTION"},
              "player":{"team_name":"dire"},
              "draft":{"team2":{"pick0_id":12,"pick1_id":89,"ban0_id":7},"team3":{"pick0_id":5}}
            }
            """, System.Text.Encoding.UTF8, "application/json");
        Assert((await http.PostAsync("/dota", draftPacket)).IsSuccessStatusCode
            && receiver.Latest.Draft is { Drafting: true, MatchId: "8201234567", Allies.Length: 1, Enemies.Length: 2, Bans.Length: 1 },
            "Draft picks separated by local team");
        var afterDraft = new
        {
            auth = new { token },
            map = new { matchid = "8201234567", game_state = "DOTA_GAMERULES_STATE_GAME_IN_PROGRESS" },
            player = new { team_name = "dire" }
        };
        Assert((await http.PostAsJsonAsync("/dota", afterDraft)).IsSuccessStatusCode
            && receiver.Latest.Draft is { Drafting: false, Enemies.Length: 2 }, "Cache picks through match");
        var firstSession = receiver.Latest.Session;
        var newMatch = new { afterDraft.auth, map = new { matchid = "8201234568", afterDraft.map.game_state }, afterDraft.player };
        Assert((await http.PostAsJsonAsync("/dota", newMatch)).IsSuccessStatusCode
            && receiver.Latest.Draft is { Enemies.Length: 0 } && receiver.Latest.Session > firstSession, "New match clears prior picks");
        using var itemsPacket = JsonDocument.Parse("""
            {"hero":{"name":"npc_dota_hero_axe","alive":true},"map":{"clock_time":600},
            "items":{"slot0":{"name":"item_magic_wand","charges":12,"can_cast":false,"cooldown":10},
            "slot1":{"name":"item_magic_stick","charges":1,"can_cast":true,"cooldown":0},
            "teleport0":{"name":"empty"}}}
            """);
        var observed = Gsi.Parse(itemsPacket.RootElement);
        Assert(observed is { WandCharges: 1, TeleportCharges: 0 }, "Only ready stick charges count and explicit empty TP is zero");
        Assert(coach.Explain(axe, observed!, Position.Offlane, Threat.Auto).Action == Loc.T("Restock TP scroll", "Поповни телепорт"), "Empty TP triggers warning");
        Assert((await http.PostAsJsonAsync("/dota", new
        {
            auth = new { token }, map = new { clock_time = 610, game_state = "DOTA_GAMERULES_STATE_DISCONNECT" },
            hero = new { name = axe.Key, health_percent = 19, alive = true },
        })).IsSuccessStatusCode && receiver.Latest.State is null, "Disconnect ignores retained hero state");
        Assert((await http.PostAsJsonAsync("/dota", new { auth = new { token } })).IsSuccessStatusCode
            && receiver.Latest.State is null, "Menu packet clears hero");
    }

    private static void CheckPhysicalMatchups(Catalog catalog, Coach coach, MatchIntel intel)
    {
        var attacker = catalog.Search("Juggernaut")!;
        var evasion = catalog.Search("Windranger")!;
        var venge = catalog.Search("Vengeful Spirit")!;
        var sniper = catalog.Search("Sniper")!;
        var sven = catalog.Search("Sven")!;
        Assert(catalog.Search("Фантомка")?.Key == "npc_dota_hero_phantom_assassin", "Recognize Russian opponent alias");
        const string ghost = "Ghost Scepter";
        const string pierce = "Monkey King Bar";
        var state = SettingsWindow.DemoState(venge) with
        {
            Side = "dire", Seconds = 1201, Health = 66, X = 50, Y = 50, Gold = 1693,
            Items = ["arcane_boots", "hurricane_pike", "black_king_bar", "ultimate_scepter"], LastHits = 101,
            Units = [new(attacker.Key, 2, 110, 50), new("npc_dota_hero_queenofpain", 2, 300, 70)]
        };
        Advice Against(Hero hero, Status sample, Position role, Hero enemy)
        {
            var situation = intel.Analyze(hero, sample with { Hero = hero.Key }, role, Threat.Auto,
                [enemy.Id], namedEnemies: [enemy.Id]);
            return coach.Explain(hero, sample with { Hero = hero.Key }, situation.Role, situation.Priority, situation.Focus, situation.Matchups);
        }

        var telemetry = new MatchTelemetry();
        var time = DateTime.UtcNow;
        telemetry.Observe(state, time);
        var hit = telemetry.Observe(state with { Seconds = 1202, Health = 31 }, time.AddSeconds(1))!;
        var death = telemetry.Observe(state with { Seconds = 1203, Alive = false, Health = 0, Units = [] }, time.AddSeconds(2))!;
        Assert(hit.SeenEnemies?.Contains(attacker.Key) == true && death.EnemyPressure?.Any(e => e.Key == attacker.Key && e.Encounters == 1) == true,
            "Track visible map enemies without draft and preserve encounter across death");
        var fight = intel.Analyze(venge, death, Position.Mid, Threat.Auto, []);
        Assert(fight.Focus == attacker && fight.Priority == Threat.Physical
            && fight.ThreatEvidence.Contains(Loc.T("health loss", "втрати здоров'я")), "Physical threat from recent encounter without claiming a killer");
        var deathPurchase = coach.Explain(venge, death, fight.Role, fight.Priority, fight.Focus, fight.Matchups).Buy;
        Assert(deathPurchase is { Title: ghost, Purpose: not null }
            && deathPurchase.Evidence == Loc.T("Health 66% → 0% in 2s. Nearby: Juggernaut, Queen of Pain.", "Здоров'я 66% → 0% за 2 с. Поруч: Juggernaut, Queen of Pain."),
            "Mid Venge receives a physical save with measured health loss and nearby opponent");

        var spread = new MatchTelemetry();
        spread.Observe(state with { Health = 82 }, time);
        spread.Observe(state with { Health = 69 }, time.AddSeconds(1));
        var burst = spread.Observe(state with { Health = 34, Seconds = 1203 }, time.AddSeconds(2))!;
        var burstBuy = Against(venge, burst, Position.Mid, attacker).Buy;
        Assert(burstBuy.Evidence == Loc.T("Health 82% → 34% in 2s. Nearby: Juggernaut, Queen of Pain.", "Здоров'я 82% → 34% за 2 с. Поруч: Juggernaut, Queen of Pain."),
            "Purchase shows short-window net HP loss across consecutive packets");
        Assert(Against(venge, burst with { Seconds = 1294 }, Position.Mid, attacker).Buy.Evidence?.Contains(Loc.T("Health", "Здоров'я")) != true,
            "Do not show stale purchase evidence");
        Assert(Against(venge, state, Position.Mid, attacker).Buy.Evidence?.Contains(Loc.T("Health", "Здоров'я")) != true,
            "A manually chosen opponent alone does not establish health loss");
        Assert(Against(venge, state with { Gold = 497 }, Position.Support, attacker).Buy is { Title: ghost, Shortfall: 1003 },
            "Budget gives exact remaining gold for a standalone save");
        Assert(Against(venge, state with { Seconds = 1560, Gold = 2100, BuybackCost = 1300, BuybackCooldown = 0 },
            Position.Support, attacker).Buy is { Title: ghost, Shortfall: 700 }, "Matchup respects buyback reserve");
        Assert(Against(sniper, state with { Items = ["power_treads", "dragon_lance", "force_staff"], Gold = 200 },
            Position.Carry, attacker).Buy is { Title: "Hurricane Pike", Shortfall: 150 },
            "Ranged carry completes Pike using owned parts");
        Assert(Against(sven, state with { Items = ["power_treads", "heavens_halberd"], UnderPressure = true }, Position.Carry, evasion).Buy.Title == pierce,
            "A defended attack carry can solve evasion after survival");
        Assert(Against(sven, state with { Items = ["power_treads"], UnderPressure = true }, Position.Carry, evasion).Buy.Title != pierce,
            "An exposed melee carry buys protection first");
        Assert(Against(venge, state with { Items = [.. state.Items, "ghost"] }, Position.Mid, attacker).Buy.Title != ghost,
            "Avoid rebuying an owned save");
        Assert(Against(venge, state with { Seconds = 410, Items = ["arcane_boots"] }, Position.Mid, attacker).Buy.Title == "Ring of Protection", "Early lane answer uses inexpensive armor");
        Assert(intel.Analyze(venge, state, Position.Mid, Threat.Auto, [attacker.Id, 39, 49], namedEnemies: [attacker.Id]).Focus == attacker
            && intel.Analyze(venge, death, Position.Mid, Threat.Magic, [attacker.Id]).Focus is null, "Manual target and manual threat take effect");
        var expired = telemetry.Observe(state with { Seconds = 1564, Units = [] }, time.AddSeconds(364))!;
        Assert(expired.EnemyPressure is { Length: 0 }, "Encounter memory expires");
        telemetry.Reset();
        var ally = telemetry.Observe(state with { Units = [new(attacker.Key, 3, 110, 50)] }, time.AddSeconds(400))!;
        Assert(ally.SeenEnemies is { Length: 0 } && ally.EnemyPressure is { Length: 0 }, "Reset and filter allies");
    }

    private static void CheckSituationalMatchups(Catalog catalog, Coach coach)
    {
        var intel = new MatchIntel(catalog, coach);
        var venge = catalog.Search("Vengeful Spirit")!;
        var sven = catalog.Search("Sven")!;
        var pa = catalog.Search("Phantom Assassin")!;
        var muerta = catalog.Search("Muerta")!;
        var bloodseeker = catalog.Search("Bloodseeker")!;
        var facelessVoid = catalog.Search("Faceless Void")!;
        var medusa = catalog.Search("Medusa")!;
        var doom = catalog.Search("Doom")!;
        var state = SettingsWindow.DemoState(venge) with
        {
            Seconds = 1200, Gold = 1693, Health = 38, UnderPressure = true,
            Items = ["arcane_boots", "hurricane_pike", "black_king_bar"]
        };

        Advice Against(Hero hero, Status sample, Position role, Hero enemy, params Hero[] others)
        {
            var situation = intel.Analyze(hero, sample, role, Threat.Auto,
                [enemy.Id, .. others.Select(x => x.Id)], namedEnemies: [enemy.Id]);
            Assert(situation.Focus == enemy, $"Explicit focus on {enemy.Name}");
            return coach.Explain(hero, sample, role, situation.Priority, situation.Focus, situation.Matchups);
        }

        Assert(catalog.Matchups.Count == catalog.Data.Heroes.Length, "Exactly one matchup profile per catalog hero");
        foreach (var enemy in catalog.Data.Heroes)
        {
            Assert(catalog.Matchups.TryGetValue(enemy.Key, out var profile)
                && profile.Threats.Length > 0 && profile.Threats.Distinct().Count() == profile.Threats.Length
                && profile.Threats.All(threat => threat != Threat.Auto) && !string.IsNullOrWhiteSpace(profile.Tactic),
                $"Invalid matchup profile for {enemy.Name}");
            var player = enemy == venge ? sven : venge;
            foreach (var role in new[] { Position.Carry, Position.Mid, Position.Offlane, Position.Support })
            {
                var advice = Against(player, state, role, enemy);
                Assert(advice.Buy.Title.Length > 0 && advice.Action.Length > 0, $"Missing {role} advice against {enemy.Name}");
            }
        }

        Assert(Against(venge, state, Position.Mid, pa).Buy.Title == "Ghost Scepter", "Buy Ghost against physical PA focus");
        var ghostReady = state with { Items = [.. state.Items, "ghost"], ReadyItems = ["ghost"] };
        Assert(Against(venge, ghostReady, Position.Mid, pa).ActionItem == "ghost", "Suggest ready Ghost during physical focus");
        var mixed = state with { EnemyPressure = [new(muerta.Key, 1196, 2)] };
        Assert(Against(venge, mixed, Position.Support, pa, muerta).Buy.Title != "Ghost Scepter"
            && Against(venge, ghostReady with { EnemyPressure = mixed.EnemyPressure }, Position.Support, pa, muerta).ActionItem != "ghost",
            "Never suggest Ghost for physical focus while Muerta is a nearby threat");
        Assert(Against(venge, state with { Items = ["arcane_boots"], Gold = 2400 }, Position.Support, muerta).Buy.Title == "Glimmer Cape",
            "Support buys magic barrier against Muerta");
        var vengeWithForce = state with { Items = ["arcane_boots", "force_staff"], ReadyItems = ["force_staff"] };
        Assert(Against(venge, vengeWithForce, Position.Support, bloodseeker).ActionItem != "force_staff",
            "Rupture risk suppresses live Force recommendation");
        var svenState = state with { Hero = sven.Key, Items = ["phase_boots"], Gold = 3000 };
        Assert(Against(sven, svenState, Position.Carry, facelessVoid).Buy.Title != "Black King Bar",
            "BKB is not a Chronosphere counter");
        Assert(Against(sven, svenState, Position.Carry, medusa).Buy.Title == "Diffusal Blade",
            "Attack carry can pressure Mana Shield");
        Assert(Against(sven, svenState with { Items = ["phase_boots", "pers", "ultimate_orb"], Gold = 500 },
            Position.Carry, doom).Buy is { Title: "Linken's Sphere", Shortfall: 100 }, "Linken's plans around owned components");
    }

    private static void CheckDeathFeedback(Catalog catalog, Coach coach)
    {
        var intel = new MatchIntel(catalog, coach);
        var venge = catalog.Search("Vengeful Spirit")!;
        var pa = catalog.Search("Phantom Assassin")!;
        var qop = catalog.Search("Queen of Pain")!;
        var enigma = catalog.Search("Enigma")!;
        var muerta = catalog.Search("Muerta")!;
        var state = SettingsWindow.DemoState(venge) with
        {
            Seconds = 1200, Gold = 3800, Alive = false, Health = 0,
            Items = ["arcane_boots"], EnemyPressure = [new(pa.Key, 1196, 2), new(qop.Key, 1196, 1)]
        };

        Advice Recalculate(DeathCause cause, Status sample, params Hero[] opponents)
        {
            var situation = intel.Analyze(venge, sample, Position.Support, Threat.Healing,
                opponents.Select(hero => hero.Id).ToArray(), cause: cause);
            return coach.Explain(venge, sample, situation.Role, situation.Priority, situation.Focus, situation.Matchups, cause);
        }

        var attackResponse = Recalculate(DeathCause.Attacks, state, pa, qop, enigma).Buy;
        Assert(attackResponse.Title == "Ghost Scepter" && attackResponse.Evidence?.Contains(DeathCause.Attacks.Label()) == true,
            "Attack report prioritizes the physical save");
        Assert(Loc.Normalize("ru") == "en" && Loc.Normalize("uk") == "uk" && Loc.Normalize("en") == "en",
            "Locale normalization maps unsupported locales to en");
        Assert(Recalculate(DeathCause.Spells, state, pa, qop, enigma).Buy.Title == "Glimmer Cape",
            "Spell report prioritizes the magic barrier in the same match");
        Assert(Recalculate(DeathCause.Control, state, pa, qop, enigma).Buy.Title == "Aeon Disk",
            "Control report respects Black Hole");
        Assert(Recalculate(DeathCause.Spells, state with { EnemyPressure = [] }).Buy.Title == "Glimmer Cape",
            "Report works when GSI has no opponents");
        Assert(Recalculate(DeathCause.Attacks, state with { EnemyPressure = [new(muerta.Key, 1196, 2)] }, pa, muerta).Buy.Title != "Ghost Scepter",
            "Report keeps matchup safety against Muerta");
        var living = state with { Alive = true, Health = 44, UnderPressure = true, ReadyItems = ["ghost"], EnemyPressure = [] };
        Assert(Recalculate(DeathCause.Attacks, living).ActionItem != "ghost", "Death report alone cannot trigger an urgent Ghost prompt");
        var feedback = new DeathFeedback(DeathCause.Spells, state.Hero, 1, 1200);
        Assert(feedback.AppliesTo(state with { Seconds = 1319 }, 1) && !feedback.AppliesTo(state with { Seconds = 1320 }, 1)
            && !feedback.AppliesTo(state, 2) && !feedback.AppliesTo(state with { Hero = pa.Key }, 1),
            "Death feedback expires and stays scoped to match and hero");
    }

    private static void CheckOpening(Catalog catalog, Coach coach)
    {
        var axe = catalog.Search("Axe")!;
        var venge = catalog.Search("Vengeful Spirit")!;
        var juggernaut = catalog.Search("Juggernaut")!;
        var zeus = catalog.Search("Zeus")!;
        var pudge = catalog.Search("Pudge")!;
        var state = SettingsWindow.DemoState(axe) with
        {
            Seconds = -30, Gold = 600, Items = [], Level = 1, LastHits = 0, Side = "radiant"
        };
        Advice Plan(Hero hero, Status sample, Position role, int[] enemies, int[] named, OpeningLane lane = OpeningLane.Auto) =>
            coach.Explain(hero, sample, role, Threat.Auto, opening: new(enemies, named, lane));

        var forecast = Plan(axe, state, Position.Offlane, [juggernaut.Id], []);
        Assert(forecast.Action.Contains(Loc.T($"likely {juggernaut.Name}", $"імовірно {juggernaut.Name}")), "Draft suggestion is marked as a prediction");
        var physical = Plan(axe, state, Position.Offlane, [juggernaut.Id], [juggernaut.Id]);
        Assert(physical is { Laning: true } && physical.Action.Contains(Loc.T("Top", "Верх")) && physical.Action.Contains(juggernaut.Name)
            && physical.Buy.Detail.Contains("Ring of Protection") && physical.Buy.Detail.Contains("Quelling Blade")
            && physical.Why.Contains(Loc.T("gap-close", "зближення")), "Radiant Axe opening against a melee gap closer");
        var magic = Plan(axe, state, Position.Mid, [zeus.Id], [zeus.Id]);
        Assert(magic.Action.StartsWith(Loc.T("Mid", "Мід")) && magic.Buy.Detail.Contains("Magic Stick")
            && magic.Why.Contains(Loc.T("to the side", "збоку")), "Mid starter and positioning against spell spam");
        var spent = Plan(axe, state with { Gold = 140, Items = ["tango", "ring_of_protection"] },
            Position.Offlane, [juggernaut.Id], [juggernaut.Id]);
        Assert(!spent.Buy.Detail.Contains("Tango") && !spent.Buy.Detail.Contains("Ring of Protection")
            && spent.Buy.Category == Loc.T("100 of 140g", "100 з 140 зол."), "Respect purchased items and remaining gold");
        var support = Plan(venge, state with { Hero = venge.Key, Side = "dire" }, Position.Support, [], [], OpeningLane.Off);
        Assert(support.Action.StartsWith(Loc.T("Bot", "Низ")) && support.Buy.Detail.Contains("Observer Ward")
            && !support.Buy.Detail.Contains("Quelling Blade"), "Dire support can choose position four");
        var visible = state with
        {
            Seconds = 46, Level = 2, Units = [new(pudge.Key, 3, -3000, 5500), new(juggernaut.Key, 3, 5600, -3800)]
        };
        var updated = Plan(axe, visible, Position.Offlane, [juggernaut.Id], [juggernaut.Id]);
        Assert(updated.Action.Contains(Loc.T("in lane Pudge", "на лінії Pudge")) && !updated.Action.Contains(juggernaut.Name) && updated.Why.Contains("Hook")
            && updated.Buy.Title != Loc.T("Starting items", "Стартовий закуп"), "Visible lane opponents supersede the estimate after opening");
        Assert(Plan(axe, state with { Seconds = 181 }, Position.Offlane, [], []).Laning == false, "Opening advice expires");
        Assert(Plan(axe, state with { Side = null, Gold = null }, Position.Offlane, [], []).Buy.Category.Contains(Loc.T("budget est.", "приклад бюджету")),
            "Mark an estimated budget when the game has no gold data");
    }

    private static void CheckDraftAndStarter(Catalog catalog, Coach coach)
    {
        var intel = new MatchIntel(catalog, coach);
        var axe = catalog.Search("Axe")!;
        var storm = catalog.Search("Storm Spirit")!;
        var pl = catalog.Search("Phantom Lancer")!;
        var sven = catalog.Search("Sven")!;
        var allies = new[] { axe.Id, sven.Id };
        var first = intel.Suggest(new(null, allies, [], [], true), Position.Support);
        Assert(first.Length == 3 && first.All(pick => intel.FitsRole(pick.Hero, Position.Support)),
            "No GSI picks still provides three role-filtered opening options");
        var counters = intel.Suggest(new(null, allies, [pl.Id], [catalog.Search("Jakiro")!.Id], true), Position.Mid);
        Assert(counters.Length == 3 && counters.All(pick => intel.FitsRole(pick.Hero, Position.Mid)
            && !allies.Contains(pick.Hero.Id) && pick.Hero.Id != pl.Id && pick.Hero.Name != "Jakiro"),
            "Respect role, occupied heroes and bans");
        var autoPick = intel.RecommendAutopick(new(null, allies, [pl.Id], [], true), Position.Mid, null);
        Assert(autoPick.Length == 8 && autoPick.All(item => catalog.Search(item.Hero) is Hero hero
            && intel.FitsRole(hero, Position.Mid) && hero.Id != pl.Id && !allies.Contains(hero.Id)),
            "Autopick recommendations respect role and occupied heroes");
        var banTargets = intel.SuggestBans(new(null, allies, [], [], true), Position.Mid, storm.Id);
        Assert(banTargets.Length == 3 && banTargets.All(item => item.Hero.Id != storm.Id && !allies.Contains(item.Hero.Id))
            && banTargets[0].Score >= banTargets[^1].Score && banTargets[0].Fit == Loc.T("high-risk threat", "небезпечна загроза"),
            "Autoban recommendations rank uncovered threats and exclude the selected pick");

        using var select = JsonDocument.Parse("""
            {"map":{"game_state":"DOTA_GAMERULES_STATE_HERO_SELECTION"},"player":{"team_name":"radiant"},
             "hero":{"name":"npc_dota_hero_axe"}}
            """);
        Assert(Gsi.Draft(select.RootElement, catalog) is { SelectingHero: true, Enemies.Length: 0 },
            "A declared hero during selection must not end draft recommendations");
        using var strategy = JsonDocument.Parse("""
            {"map":{"game_state":"DOTA_GAMERULES_STATE_STRATEGY_TIME","clock_time":-30},
             "player":{"team_name":"radiant","gold_reliable":300,"gold_unreliable":250},
             "hero":{"name":"npc_dota_hero_axe"},
             "minimap":{"opponent":{"unitname":"npc_dota_hero_sven","team":3,"xpos":100,"ypos":200}}}
            """);
        Assert(Gsi.Draft(strategy.RootElement, catalog) is { SelectingHero: false, Enemies: [var opponent] } && opponent == sven.Id
            && Gsi.Parse(strategy.RootElement)?.Gold == 550, "Read visible strategy picks and split gold");
        var mid = SettingsWindow.DemoState(storm) with { Seconds = 25, Gold = 600, Items = [], Level = 1, LastHits = 0 };
        var start = coach.Explain(storm, mid, Position.Mid, Threat.Auto, opening: new([], []));
        Assert(start.Buy.Title == Loc.T("Starting items", "Стартовий закуп") && start.Buy.Why.Contains("Bottle") && !start.Buy.Detail.Contains("Quelling Blade"),
            "Ranged mid keeps an early Bottle budget");
        var full = coach.Explain(axe, mid with { Hero = axe.Key, OccupiedSlots = 6 }, Position.Offlane,
            Threat.Auto, opening: new([], []));
        Assert(full.Buy.Category.StartsWith(Loc.T("0 of", "0 з")), "Full inventory gets no extra starter shopping");
    }

    private static void CheckAutoDraft(Catalog catalog)
    {
        var prefs = new Preferences();
        var automation = new AutoDraft(catalog, prefs);
        Assert(!prefs.AutoDraftBan && !prefs.AutoDraftPick && automation.Name(AutoDraft.Pick) == "Shadow Fiend",
            "Draft automation is opt-in and resolves Shadow Fiend");
        foreach (var key in new[] { "sniper", "phantom_lancer", "nevermore" })
        {
            var name = AutomationPresets.Draft[key].Name!;
            int size = name.Radius * 2 + 1, stride = size + 12;
            var shifted = new byte[stride * stride * 4];
            for (int row = 0; row < size; row++)
                Buffer.BlockCopy(name.Pixels, row * size * 4, shifted, ((row + 3) * stride + 9) * 4, size * 4);
            Assert(name.MatchesNearbyText(shifted, stride), $"Shifted name {key}");
            foreach (var other in AutomationPresets.Draft.Where(entry => entry.Key != key))
                Assert(!other.Value.Name!.MatchesNearbyText(shifted, stride), $"Reject {key} as {other.Key}");
        }
        var restored = JsonSerializer.Deserialize<Preferences>("{}")!;
        Assert(restored.DraftPick == AutoDraft.Pick && restored.DraftBans.SequenceEqual(AutoDraft.Bans)
            && !restored.Monochrome, "Existing profiles use the original theme and draft defaults");
        var customized = JsonSerializer.Deserialize<Preferences>(JsonSerializer.Serialize(new Preferences
        {
            DraftPick = "axe", DraftBans = ["riki", "sniper"], Monochrome = true
        }))!;
        Assert(customized.DraftPick == "axe" && customized.DraftBans.SequenceEqual(["riki", "sniper"]) && customized.Monochrome,
            "Theme and ordered draft preferences round-trip");
        Assert(automation.Target(AutoDraft.Pick, true) is { Complete: true, Phase: not null }
            && automation.Target(AutoDraft.Pick, false) is null && automation.Target("riki", false) is { Complete: true },
            "Release assets provide calibrated default heroes for their own action");
        Assert(AutomationPresets.Starter is { Heading.Width: 1920, Heading.Height: 1080, EmptySlots.Length: 6, Items.Count: 12 }
            && AutomationPresets.Starter.Items.ContainsKey("branches"), "Release includes the tested startup shop");
        var customAutomation = new AutoDraft(catalog, customized);
        var savedBan = automation.Target("riki", false)!;
        customized.DraftTargets["axe"] = savedBan with { IsPick = false };
        Assert(customAutomation.Target("axe", true) is null
            && customAutomation.Target("axe", false) is { Complete: true }, "Custom visual targets stay tied to their recorded action");
        var bans = AutoDraft.Bans;
        var bex = automation.Target("bex", false)!;
        Assert(catalog.Search("Bex & Bogg")?.Id == 150 && bex.Complete &&
            automation.Target("bex", true) is null && automation.Name("bex") == "Bex & Bogg",
            "Bex & Bogg resolves to the calibrated ban role");
        var grid = new byte[342 * 510 * 4];
        var tile = bex.Tile!;
        Assert(BexPortrait.Locate(grid, tile) is null, "Missing Bex does not select a fixed cell");
        int side = tile.Radius * 2 + 1;
        for (int row = 0; row < side; row++)
            Array.Copy(tile.Pixels, row * side * 4, grid,
                ((247 - 204 - tile.Radius + row) * 342 + 950 - 768 - tile.Radius) * 4, side * 4);
        Assert(BexPortrait.Locate(grid, tile) == new ReadyPoint(950, 247),
            "Locate Bex by portrait in the intelligence grid");
        Assert(bans.Select(automation.Name).SequenceEqual(["Phantom Lancer", "Sniper", "Riki"])
            && AutoDraft.NextBan(bans, _ => true) == "phantom_lancer"
            && AutoDraft.NextBan(bans, x => x != "phantom_lancer") == "sniper"
            && AutoDraft.NextBan(bans, x => x == "riki") == "riki"
            && AutoDraft.NextBan(bans, _ => false) is null, "Ban falls through in the requested order");
        using var packet = JsonDocument.Parse("""
            {"map":{"matchid":123,"game_state":"DOTA_GAMERULES_STATE_HERO_SELECTION"},
             "player":{"team_name":"radiant"},
             "draft":{"pick":false,"activeteam":2,"team3":{"ban0_id":12}}}
            """);
        var draft = Gsi.Draft(packet.RootElement);
        var now = DateTime.UtcNow;
        Assert(draft is { Picking: false, ActiveTeam: 2, Bans: [12] }
            && AutoDraft.Eligible(draft, now, now) && AutoDraft.TurnAllows(draft, false)
            && !AutoDraft.TurnAllows(draft, true) && !AutoDraft.TurnAllows(draft with { ActiveTeam = 3 }, false)
            && AutoDraft.ActionAllows(draft, false) && !AutoDraft.ActionAllows(draft, true)
            && AutoDraft.ActionAllows(draft with { Picking = true }, true)
            && !AutoDraft.ActionAllows(draft with { Picking = null }, false)
            && !AutoDraft.ActionAllows(draft with { ActiveTeam = null }, false)
            && !AutoDraft.ActionAllows(draft with { ActiveTeam = 3 }, false)
            && !AutoDraft.Eligible(draft with { MatchId = null }, now, now)
            && !AutoDraft.Eligible(draft with { SelectingHero = false }, now, now)
            && !AutoDraft.Eligible(draft, now.AddSeconds(-7), now), "Draft rejects stale packets and another team's turn");
        byte[] reference = Enumerable.Repeat((byte)64, 256).ToArray();
        foreach (bool pickAction in new[] { false, true })
            foreach (int? team in new int?[] { null, 0, 2, 3 })
                foreach (bool? picking in new bool?[] { null, false, true })
                {
                    var partial = draft! with { ActiveTeam = team, Picking = picking };
                    bool conflict = team == 3 || picking.HasValue && picking != pickAction;
                    Assert(AutoDraft.ActionAllows(partial, pickAction, visualPhase: true) == !conflict,
                        "Visual phase permits missing GSI fields but never contradicts an explicit turn");
                    Assert(!AutoDraft.ActionAllows(partial with { ActiveTeam = null, Picking = null }, pickAction),
                        "Missing GSI fields require visual phase confirmation");
                }
        byte[] changed = Enumerable.Repeat((byte)120, 256).ToArray();
        Assert(DraftPatch.Similar(reference, reference) && !DraftPatch.Similar(reference, changed)
            && !DraftPatch.Similar(reference, null), "Visual confirmation rejects changed controls");
        var pickPhase = AutomationPresets.DraftPhases["pick"];
        var banPhase = AutomationPresets.DraftPhases["ban"];
        Assert(DraftPatch.MatchesPhaseText(pickPhase.Pixels, pickPhase.Pixels)
            && DraftPatch.MatchesPhaseText(banPhase.Pixels, banPhase.Pixels)
            && !DraftPatch.MatchesPhaseText(pickPhase.Pixels, banPhase.Pixels)
            && !DraftPatch.MatchesPhaseText(banPhase.Pixels, pickPhase.Pixels),
            "Turbo stage labels distinguish ban and pick without GSI or the main headline");

        var view = new DraftViewport(1, 0, 0, 1920, 1080);
        var sf = automation.Target(AutoDraft.Pick, true)!;
        var pl = automation.Target("phantom_lancer", false)!;
        bool turboPickPhase = false;
        DraftTarget? selected = null;
        var clicks = new List<(int X, int Y)>();
        var gameDraft = new AutoDraft(catalog, new Preferences { AutoDraftPick = true, AutoDraftBan = true },
            () => view,
            (patch, _, _) => patch == selected?.Name || patch == selected?.Action,
            (_, x, y) => { clicks.Add((x, y)); return true; },
            (patch, _) => patch == selected?.Name || patch == (turboPickPhase ? pickPhase : banPhase));
        var turbo = draft! with { Picking = null, ActiveTeam = null, Bans = [] };
        void Poll(int ms, DraftContext? context = null) =>
            gameDraft.Poll(context ?? turbo, 1, now, now.AddMilliseconds(ms), false, () => { });
        Poll(0);
        Assert(clicks.SequenceEqual([(pl.Tile!.X, pl.Tile.Y)]), "Turbo starts with the preferred ban portrait");
        selected = pl;
        Poll(45);
        Assert(clicks.Last() == (pl.Action!.X, pl.Action.Y) && clicks.Count == 2,
            "A matching name and active button confirm the ban on the first frame");
        Poll(140);
        Assert(clicks.Count == 2, "A sent click gets time to reach the game before retry");
        Poll(295);
        Assert(clicks.Count == 3 && clicks.Last() == (pl.Action.X, pl.Action.Y),
            "A still-active ban button gets a bounded retry");
        turboPickPhase = true;
        selected = null;
        Poll(340, turbo with { Bans = [12] });
        Assert(clicks.Count == 4 && clicks.Last() == (sf.Tile!.X, sf.Tile.Y),
            "The first pick frame can start Shadow Fiend immediately after a ban");
        selected = sf;
        Poll(385);
        Assert(clicks.Count == 5 && clicks.Last() == (sf.Action!.X, sf.Action.Y),
            "Shadow Fiend is confirmed on the first matching frame at 45 ms");
        selected = null;
        Poll(430, turbo with { Bans = [11, 12] });
        Assert(clicks.Count == 5, "A banned Shadow Fiend gets no input");
        gameDraft.Poll(turbo with { Bans = [11] }, 2, now, now.AddMilliseconds(475), false, () => { });
        Assert(clicks.Count == 5 && gameDraft.Status.Contains(Loc.T("banned", "забанений"), StringComparison.Ordinal),
            "A new draft reports that Shadow Fiend is unavailable before sending any clicks");
        gameDraft.Poll(turbo, 2, now, now.AddMilliseconds(520), false, () => { });
        Assert(clicks.Count == 5 && gameDraft.Status.Contains(Loc.T("manually", "вручну"), StringComparison.Ordinal),
            "The player keeps control even if a later packet omits the reported ban");

        gameDraft.Poll(turbo, 3, now, now.AddMilliseconds(565), false, () => { });
        Assert(clicks.Count == 6 && clicks.Last() == (sf.Tile!.X, sf.Tile.Y),
            "A new match restores the Shadow Fiend attempt");
        for (int ms = 610; ms <= 3000; ms += 45)
            gameDraft.Poll(turbo, 3, now, now.AddMilliseconds(ms), false, () => { });
        Assert(clicks.Count == 6 && gameDraft.Status.Contains(Loc.T("manually", "вручну"), StringComparison.Ordinal),
            "Without an actionable hero in partial GSI, the portrait is never reselected over manual input");

        gameDraft.Poll(turbo, 4, now, now.AddMilliseconds(3050), false, () => { });
        selected = sf;
        gameDraft.Poll(turbo, 4, now, now.AddMilliseconds(3095), false, () => { });
        gameDraft.Poll(turbo, 4, now, now.AddMilliseconds(3600), false, () => { });
        Assert(clicks.Count == 8 && clicks.Last() == (sf.Action!.X, sf.Action.Y)
            && gameDraft.Status.Contains(Loc.T("manually", "вручну"), StringComparison.Ordinal)
            && !gameDraft.Status.Contains(Loc.T("not confirmed", "не підтвердився"), StringComparison.Ordinal),
            "An unchanged pick button also hands control back without another click");
        bool busy = true;
        selected = null;
        clicks.Clear();
        var delayedDraft = new AutoDraft(catalog, new Preferences { AutoDraftPick = true, AutoDraftBan = true },
            () => view, (patch, _, _) => patch == selected?.Action,
            (_, x, y) =>
            {
                if (busy) return false;
                clicks.Add((x, y));
                return true;
            },
            (patch, _) => patch == selected?.Name || patch == (turboPickPhase ? pickPhase : banPhase));
        void Tick(int ms) => delayedDraft.Poll(turbo, 5, now, now.AddMilliseconds(ms), false, () => { });
        turboPickPhase = false;
        Tick(0);
        busy = false;
        Tick(45);
        Tick(600);
        selected = pl;
        Tick(720);
        Assert(clicks.SequenceEqual([(pl.Tile.X, pl.Tile.Y), (pl.Action.X, pl.Action.Y)]),
            "A slow ban card preserves the priority of Phantom Lancer");
        selected = null;
        turboPickPhase = true;
        busy = true;
        Tick(810);
        busy = false;
        Tick(855);
        selected = sf;
        Tick(900);
        Tick(1160);
        Tick(1420);
        Tick(1700);
        Assert(clicks.Skip(2).SequenceEqual([(sf.Tile!.X, sf.Tile.Y), (sf.Action!.X, sf.Action.Y),
            (sf.Action.X, sf.Action.Y)]), "Rejected input does not consume the pick and only the active button retries once");
        clicks.Clear();
        bool focused = true;
        bool label = true;
        turboPickPhase = false;
        selected = null;
        var sniper = automation.Target("sniper", false)!;
        var resilient = new AutoDraft(catalog, new Preferences { AutoDraftPick = true, AutoDraftBan = true },
            () => focused ? view : null, (patch, _, _) => patch == selected?.Action || patch == sniper.Tile,
            (_, x, y) => { clicks.Add((x, y)); return true; },
            (patch, _) => label && (patch == selected?.Name || patch == (turboPickPhase ? pickPhase : banPhase)));
        void Resume(int ms, DraftContext? context = null, string? localHero = null) =>
            resilient.Poll(context ?? turbo, 6, now, now.AddMilliseconds(ms), false, () => { }, localHero);
        Resume(0);
        selected = pl;
        Resume(50);
        focused = false; Resume(150);
        focused = true; label = false; Resume(275);
        label = true; Resume(330); Resume(600); Resume(1300);
        Assert(clicks.Contains((sniper.Tile!.X, sniper.Tile.Y)) &&
            clicks.Count(point => point == (pl.Action!.X, pl.Action.Y)) == 3,
            "An unchanged ban button exhausts retries and advances to Sniper");
        selected = null;
        turboPickPhase = true;
        Resume(1350);
        selected = sf;
        focused = false; Resume(1400);
        focused = true; label = false; Resume(1450);
        label = true; Resume(1500);
        Assert(clicks.Count(point => point == (sf.Tile!.X, sf.Tile.Y)) == 1 &&
            clicks.Count(point => point == (sf.Action!.X, sf.Action.Y)) == 1,
            "Brief focus and phase interruptions do not discard the selected SF card");
        Resume(1550, turbo with { SelectingHero = false, Strategy = true }, "npc_dota_hero_nevermore");
        Assert(resilient.Status.Contains(Loc.T("confirmed in strategy", "підтверджено в плануванні"), StringComparison.Ordinal),
            "Strategy reports the actual local pick, not merely a sent click");

        Assert(AutoStarterBuy.Missing(["tango", "branches", "branches"], ["branches"])
            .SequenceEqual(["tango", "branches"]), "Starter queue preserves selected quantities and subtracts owned items");
    }

    private static void CheckPlayHistory(Catalog catalog)
    {
        var folder = Directory.CreateTempSubdirectory("coach-history-").FullName;
        var axe = catalog.Search("Axe")!;
        var now = DateTime.UtcNow;
        try
        {
            string Write(string filename, string id, Position role, bool turbo, params (int Clock, int Hits)[] frames)
            {
                string path = Path.Combine(folder, filename + ".jsonl");
                File.WriteAllLines(path, frames.Select(f => JsonSerializer.Serialize(new ReplayFrame(now.AddDays(-1).AddSeconds(f.Clock),
                    SettingsWindow.DemoState(axe) with { Seconds = f.Clock, LastHits = f.Hits, Turbo = turbo,
                        Items = f.Clock >= 540 ? ["phase_boots", "blade_mail"] : ["phase_boots"] },
                    role, Threat.Auto, "Test", MatchId: id))));
                File.AppendAllText(path, "{ incomplete");
                File.SetLastWriteTimeUtc(path, now.AddMinutes(-5));
                return path;
            }
            Write("a", "202", Position.Offlane, false, (240, 16), (360, 24), (480, 32));
            Write("a-part2", "202", Position.Offlane, false, (485, 32), (540, 36), (600, 40), (720, 48));
            Write("b", "203", Position.Offlane, false, (240, 18), (360, 27), (540, 40), (720, 54));
            Write("turbo", "204", Position.Offlane, true, (240, 34), (540, 82), (720, 110));
            var active = Write("current", "205", Position.Offlane, false, (240, 0), (540, 0), (720, 0));
            var pulse = new MatchReplay(folder);
            var practice = SettingsWindow.DemoState(axe) with { Seconds = 200 };
            pulse.Observe("206", now, practice, Position.Offlane, Threat.Auto, "Test", sampleOnly: true);
            pulse.Observe("206", now.AddSeconds(6), practice with { Seconds = 206 }, Position.Offlane, Threat.Auto, "Test", sampleOnly: true);
            pulse.Observe("206", now.AddSeconds(12), practice with { Seconds = 212 }, Position.Offlane, Threat.Auto, "Test", sampleOnly: true);
            Assert(File.ReadLines(pulse.CurrentPath!).Count() == 2, "Quiet recording writes no more than one sample every 12 game seconds");
            var history = PlayHistory.Load(folder, catalog, active, now);
            var profile = history.For(axe.Key, Position.Offlane, false);
            Assert(history.Matches == 3 && profile is { Matches: 2, EarlyFarm.Matches: 2 }
                && Math.Abs(profile.EarlyFarm.PerMinute - 4.25) < .01, "Deduplicate restarts, exclude active game and isolate Turbo");
            Assert(profile!.Items.Any(item => item.Key == "blade_mail" && item.Matches == 2 && item.SeenAt == 540)
                && history.For(axe.Key, Position.Support, false) is null, "Habit requires two matching hero-role games");
            var personalized = new Coach(catalog) { History = history };
            var state = SettingsWindow.DemoState(axe) with
            {
                Seconds = 595, Gold = 2800, Items = ["phase_boots"], LastHits = 27, RecentFarmRate = 1.0, Turbo = false
            };
            var adapted = personalized.Explain(axe, state, Position.Offlane, Threat.Auto);
            Assert(adapted.Action != Loc.T("Change farm route", "Зміни маршрут фарма") && adapted.Buy.Title == "Blink Dagger",
                "Unknown outcomes do not promote a frequent purchase or nag about farm");
            personalized.OverpricedPurchases = new HashSet<(string, string)> { (axe.Key, "Blade Mail") };
            var expensive = personalized.Explain(axe, state with { Gold = 1500 }, Position.Offlane, Threat.Auto);
            Assert(expensive.Buy.Title == "Blink Dagger", "Repeated price feedback holds back an unaffordable habitual purchase");
            personalized.UseHistory = false;
            Assert(personalized.Explain(axe, state, Position.Offlane, Threat.Auto).Buy.Title == "Blink Dagger",
                "History can be disabled independently");
            personalized.PersonalBuilds = new Dictionary<string, string[]> { [axe.Key] = ["blade_mail", "blink"] };
            Assert(personalized.Explain(axe, state, Position.Offlane, Threat.Auto).Buy is { Title: "Blade Mail" } personalBuy
                && personalBuy.Category == Loc.T("Your build", "Твій білд"),
                "Pinned plan survives history being disabled");
        }
        finally
        {
            foreach (var path in Directory.GetFiles(folder)) File.Delete(path);
            Directory.Delete(folder);
        }
    }

    private static void CheckAdaptiveCoaching(Catalog catalog, Coach coach)
    {
        var venge = catalog.Search("Vengeful Spirit")!;
        var sven = catalog.Search("Sven")!;
        var doom = catalog.Search("Doom")!;
        var lion = catalog.Search("Lion")!;
        var state = SettingsWindow.DemoState(venge) with
        {
            Seconds = 720, Health = 96, Gold = 3100, Items = ["arcane_boots", "glimmer_cape"],
            ItemLocations = new() { ["glimmer_cape"] = "backpack" }
        };
        var telemetry = new MatchTelemetry();
        var at = DateTime.UtcNow;
        telemetry.Observe(state, at);
        telemetry.Observe(state with { Seconds = 721, Health = 40, Stunned = true }, at.AddSeconds(1));
        var sameFight = telemetry.Observe(state with { Seconds = 722, Health = 35 }, at.AddSeconds(2))!;
        Assert(sameFight.Fights is [{ HealthLoss: 61, Controlled: true, Severe: true }], "Do not double-count the same exchange");
        telemetry.Observe(state with { Seconds = 741 }, at.AddSeconds(21));
        var secondFight = telemetry.Observe(state with { Seconds = 742, Health = 45, Stunned = true }, at.AddSeconds(22))!;
        Assert(secondFight.Fights is [_, { HealthLoss: 51, Controlled: true }],
            "Remember two distinct exchanges and retain observed disables");
        var save = coach.Explain(venge, secondFight, Position.Support, Threat.Magic).Buy;
        Assert(save.Evidence?.Contains(Loc.T("2 trades", "2 розмiнах")) == true
            && save.SaveCheck?.Contains(Loc.T("outside active slots", "поза активними слотами")) == true,
            "Explain repeat control and remind about a save outside the active slots");
        var cooling = secondFight with { ItemLocations = new() { ["glimmer_cape"] = "inventory" }, Cooldowns = new() { ["glimmer_cape"] = 9 } };
        Assert(coach.Explain(venge, cooling, Position.Support, Threat.Magic).Buy.SaveCheck?.Contains(Loc.T("9s", "9 с")) == true,
            "Use the actual item cooldown when available");
        Assert(telemetry.Observe(state with { Seconds = 925 }, at.AddSeconds(205))!.Fights is { Length: 0 },
            "Fight memory expires with game time");

        var intel = new MatchIntel(catalog, coach);
        var core = state with
        {
            Hero = sven.Key, Seconds = 1200, Items = ["phase_boots"], UnderPressure = true,
            Fights = [new(1170, 60, true, true, []), new(1195, 65, true, false, [])]
        };
        var match = intel.Analyze(sven, core, Position.Carry, Threat.Auto, [doom.Id], namedEnemies: [doom.Id]);
        var plan = coach.Explain(sven, core, match.Role, match.Priority, match.Focus, match.Matchups).Buy;
        Assert(plan is { Title: "Aeon Disk", FollowUp.Name: "Linken's Sphere" }
            && plan.FollowUp.Budget?.Length > 0, "Suggest an affordable response now and the expensive alternative conditionally");

        var lane = state with { Seconds = 480, X = 4400, Y = -5300, MapFeed = true, Units = [] };
        var local = new MapUnit(lion.Key, 3, 4500, -5250);
        var opening = new OpeningContext([lion.Id], [], OpeningLane.Safe);
        Advice Lane(Status sample) => coach.Explain(venge, sample, Position.Support, Threat.Auto, opening: opening);
        var laneFeed = lane with { Units = [new(sven.Key, 2, 4600, -5300)], EnemySightings = [new(local, 474, 3)] };
        Assert(Lane(laneFeed).Why.Contains(Loc.T("now missing", "Зараз його не видно")), "Describe sustained loss of a visible marker");
        Assert(!Lane(laneFeed with { Units = [], EnemySightings = [new(local, 474, 3)] }).Laning
            && !Lane(laneFeed with { EnemySightings = [new(local, 474)] }).Laning
            && !Lane(laneFeed with { MapFeed = false }).Laning, "No missing enemy from a weak, empty or stale map sample");
        Assert(Lane(lane with { Units = [local, new(doom.Key, 3, 4750, -5200)] }).Why.Contains(Loc.T("your T1", "своєї Т1")),
            "Alone into two visible enemies, receive a conservative lane plan");
        Assert(Lane(lane with { Units = [local, new(sven.Key, 2, 4750, -5200)] }).Why.Contains(Loc.T("one visible enemy", "один видимий ворог")),
            "Lane advice adjusts with visible allied support");

        var directory = Directory.CreateTempSubdirectory("coach-adaptive-").FullName;
        try
        {
            var journal = new DecisionJournal(Path.Combine(directory, "feedback.jsonl"));
            var warned = state with { Seconds = 720, Health = 42, UnderPressure = true };
            var baseAdvice = coach.Explain(venge, warned, Position.Support, Threat.Auto);
            foreach (var (rating, id) in new[] { (Loc.T("Late", "Запізно"), "1"), (Loc.T("Late", "Запізно"), "2"), (Loc.T("Costly", "Дорого"), "3"), (Loc.T("Costly", "Дорого"), "4") })
            {
                journal.Observe(id, state, baseAdvice, Position.Support, Threat.Auto);
                journal.End();
                journal.Rate(journal.Read().First(entry => entry.Match == id), rating);
            }
            var style = new DecisionJournal(Path.Combine(directory, "feedback.jsonl")).ReadStyle();
            Assert(style == new CoachingStyle(true, true), "Repeated ratings survive restart and yield bounded personalization");
            var earlier = coach.Explain(venge, warned, Position.Support, Threat.Auto, style: style);
            Assert(earlier is { Urgent: true } && earlier.Action == Loc.T("Back off", "Відійди") && !baseAdvice.Urgent,
                "Late ratings warn earlier only under measured pressure");
        }
        finally
        {
            File.Delete(Path.Combine(directory, "feedback.jsonl"));
            Directory.Delete(directory);
        }
    }

    private static void CheckMatchTools(Catalog catalog, Coach coach)
    {
        var tools = new MatchTools(catalog);
        Assert(tools.Timers(240)[0].Attention && tools.Timers(241)[0].Value.Contains(Loc.T("passed", "минули")), "Water rune schedule ends at four minutes");
        Assert(tools.Upcoming(405, false) == Loc.T("Shrine of Wisdom · in 15s", "Святилище мудрості · через 15 с"), "Nearest objective cue");
        Assert(tools.Timers(899)[6].Value.StartsWith("15:00") && tools.Timers(449, true)[6].Value.StartsWith("7:30"),
            "7.42 Tormentor schedule in standard and Turbo");
        Assert(tools.Timers(1801)[5].Value.StartsWith("32:30"), "7.42 late siege creep cadence");
        var venge = catalog.Search("Vengeful Spirit")!;
        var pa = catalog.Search("PA")!;
        using var packet = JsonDocument.Parse("""
            {"map":{"clock_time":400,"game_mode":23},"player":{"team_name":"dire"},"hero":{"name":"npc_dota_hero_vengefulspirit","alive":true},
            "items":{"slot0":{"name":"item_ward_dispenser","charges":2,"secondary_charges":3},"slot1":{"name":"item_dust","charges":1},
              "slot2":{"name":"item_empty"},"slot6":{"name":"item_ward_observer","charges":4},"stash0":{"name":"item_gem"}}}
            """);
        Assert(Gsi.Parse(packet.RootElement) is { OccupiedSlots: 2, Vision: { Observers: 2, Sentries: 3, Dust: 1, Gem: false }, Turbo: true },
            "Count only active inventory slots and preserve the dispenser's two charge types");
        var sample = SettingsWindow.DemoState(venge) with { Seconds = 600, Gold = 400, LastHits = 30, X = 100, Y = 100,
            BuybackCooldown = 0, BuybackCost = 550, OccupiedSlots = 6, Vision = new(1, 2, 1, false),
            Units = [new(pa.Key, 3, 95, 110)] };
        tools.Observe(1, sample);
        tools.Observe(1, sample with { Seconds = 620, Gold = 600 });
        var late = sample with { Seconds = 630, Gold = 700, LastHits = 36, Items = ["boots", "force_staff"] };
        tools.Observe(1, late);
        var live = tools.Live(late, coach.Explain(venge, late, Position.Support, Threat.Auto));
        Assert(live.Length == 9 && live[0].Value.Contains("+6") && live[1].Value.Contains("+600")
            && live[3].Value.Contains("150") && live[4].Attention, "Economy, buyback, slots and live indicators");
        tools.Observe(1, late with { Seconds = 631, Alive = false });
        tools.Observe(1, late with { Seconds = 664 });
        tools.Observe(1, late with { Seconds = 665, Alive = false });
        Assert(tools.Recap()[1].Value.Contains("Phantom Assassin ×2") && tools.Report().Contains("Force Staff"),
            "Record enemy proximity, large item pickup and export the report");
        tools.Observe(2, sample);
        Assert(tools.Recap()[0].Value == Loc.T("None yet", "Поки немає"), "New match clears recap");
    }

    private static void CheckQuietVoice(Coach coach, Hero hero, Status sample, DateTime now)
    {
        var gate = new CueGate();
        var stick = new VoiceCue("stick", "magic_wand", true);
        var bkb = new VoiceCue("bkb", "black_king_bar", true);
        Assert(!gate.CanPlay(stick, 70, now) && !gate.CanPlay(stick, 0, now.AddSeconds(1))
            && gate.CanPlay(stick, 70, now.AddSeconds(1)), "Require stable cues and respect zero volume");
        gate.MarkPlayed(now.AddSeconds(1));
        Assert(!gate.CanPlay(stick, 70, now.AddSeconds(50)), "Continuous cue plays once");
        gate.Interrupt();
        Assert(!gate.CanPlay(stick, 70, now.AddSeconds(2)) && !gate.CanPlay(stick, 70, now.AddSeconds(20)),
            "A pause or interrupted cue does not reset repeat suppression");
        Assert(!gate.CanPlay(bkb, 70, now.AddSeconds(20)) && gate.CanPlay(bkb, 70, now.AddSeconds(21)),
            "Distinct confirmed cue can play later");
        var optional = new VoiceCue("buy", "blink", false);
        gate.Reset();
        gate.CanPlay(optional, 70, now);
        Assert(gate.CanPlay(optional, 70, now.AddSeconds(2)), "Optional cue waits for stable advice");
        gate.MarkPlayed(now.AddSeconds(2));
        gate.Interrupt();
        gate.CanPlay(optional, 70, now.AddSeconds(60));
        Assert(!gate.CanPlay(optional, 70, now.AddSeconds(63)), "The same optional purchase is announced once per match");
        var danger = sample with { Health = 21, UnderPressure = true, LossPerSecond = 20, ReadyItems = ["magic_wand"], WandCharges = 7 };
        var urgent = coach.Explain(hero, danger, Position.Offlane, Threat.Auto);
        Assert(VoicePolicy.Choose(danger, urgent, TimeSpan.FromSeconds(.5), true, false)?.Line == "stick",
            "A fresh usable save in a real HP drop can speak");
        Assert(VoicePolicy.Choose(danger with { UnderPressure = false }, urgent, TimeSpan.Zero, true, true) is null
            && VoicePolicy.Choose(danger, urgent, TimeSpan.FromSeconds(4), true, true) is null,
            "No urgent speech from safe or stale data");
        var caution = coach.Explain(hero, sample with { Incoming = true }, Position.Offlane, Threat.Auto);
        Assert(VoicePolicy.Choose(sample, caution, TimeSpan.Zero, true, false) is null,
            "Map uncertainty stays out of voice");
    }

    private static void CheckHudGeometry()
    {
        var viewport = new HudViewport(-1280, 100, 1280, 720, 144, true);
        var card = new HudSize(510, 210);
        Assert(viewport.CanShowHud(true) && !viewport.CanShowHud(false)
            && !(viewport with { Minimized = true }).CanShowHud(true)
            && !(viewport with { GameWindow = false }).CanShowHud(true), "HUD is visible only in foreground Dota");

        Assert(HudPlacement.Resolve(viewport, card, 1, .25, .25) == new HudCoordinates(320, 180),
            "Custom point maps precisely to viewport pixels");
        Assert(HudPlacement.Resolve(viewport, card, 0, .25, .25) == HudPlacement.Resolve(viewport, new(510, 190), 0, .25, .25),
            "A custom point stays fixed when advice changes height");
        Assert(HudPlacement.Resolve(viewport, card, 0, 1, 1) == new HudCoordinates(770, 510),
            "Keep the whole card inside the viewport");
        Assert(HudPlacement.Resolve(viewport, card, 1, null, null) == new HudCoordinates(749, 114),
            "Migrate the original top-right position with DPI scaling");
        Assert(!HudPlacement.IsCustom(double.NaN, 0) && !HudPlacement.IsCustom(.5, null), "Invalid positions fall back to a corner");
        Assert(HudPlacement.ClampScale(20) == 60 && HudPlacement.ClampScale(200) == 150
            && JsonSerializer.Deserialize<Preferences>("{}")!.HudScale == 100, "Scale bounds and legacy preference default");
    }

    private static void CheckInterfaceMotion()
    {
        _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var first = new System.Windows.Controls.Border { Height = 20 };
        var second = new System.Windows.Controls.Border { Height = 20 };
        var stack = new System.Windows.Controls.StackPanel { Children = { first, second } };
        var window = new Window
        {
            Width = 160, Height = 100, ShowActivated = false, ShowInTaskbar = false, Content = stack
        };
        bool original = Theme.MotionEnabled;
        window.Show();
        try
        {
            Theme.MotionEnabled = true;
            InterfaceMotion.Enter(first, -18, 0, .35, 430);
            InterfaceMotion.Enter(second, 0, 27, .10, 450, 220);
            RenderFor(TimeSpan.FromMilliseconds(85));
            Assert(first.Opacity is > .35 and < 1 && ((TranslateTransform)first.RenderTransform).X is > -18 and < 0,
                "The first element actually animates");
            Assert(Math.Abs(second.Opacity - .10) < .02 && Math.Abs(((TranslateTransform)second.RenderTransform).Y - 27) < .5,
                "The delayed element holds its initial appearance");
            InterfaceMotion.Stop(first);
            Assert(first.Opacity == 1 && first.RenderTransform.Value.IsIdentity, "Interruption immediately snaps to rest");
            RenderFor(TimeSpan.FromMilliseconds(710));
            Assert(second.Opacity == 1 && second.RenderTransform.Value.IsIdentity, "Entrance settles at its normal layout");
            Theme.MotionEnabled = false;
            InterfaceMotion.Enter(second, 16, 0, .3, 245);
            InterfaceMotion.Highlight(first);
            Assert(second.Opacity == 1 && second.RenderTransform.Value.IsIdentity &&
                first.Opacity == 1 && first.RenderTransform.Value.IsIdentity, "Disabled motion skips entrance and marker");
        }
        finally
        {
            Theme.MotionEnabled = original;
            window.Close();
        }

        static void RenderFor(TimeSpan duration)
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            var timer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background)
            {
                Interval = duration
            };
            timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
            timer.Start();
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }
    }

    private static void CheckHudWindow(Catalog catalog)
    {
        _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var work = OverlayWindowNative.PrimaryWorkArea();
        var backdrop = new Window
        {
            Width = 430, Height = 350, WindowStyle = WindowStyle.None, ShowActivated = false,
            ShowInTaskbar = false, Topmost = true, Background = Brushes.Black
        };
        var overlay = new Overlay(catalog);
        var foreground = OverlayWindowNative.Foreground;
        try
        {
            backdrop.Show();
            nint behind = new System.Windows.Interop.WindowInteropHelper(backdrop).Handle;
            Assert(OverlayWindowNative.Move(behind, work.Left + 70, work.Top + 85), "Position backing test window");
            var target = OverlayWindowNative.ClientViewport(behind)!.Value;
            overlay.ShowAdvice(Loc.T("Card check", "Перевірка картки"), null);
            overlay.Show();
            var hwnd = new System.Windows.Interop.WindowInteropHelper(overlay).Handle;
            Assert(OverlayWindowNative.PassesInput(hwnd), "Native layered, transparent and no-activate styles");
            overlay.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var card = overlay.PixelSize(target, 100);
            const double x = .06, y = .2;
            var expected = HudPlacement.Resolve(target, card, 0, x, y);
            Assert(overlay.PositionAt(target, card, 0, x, y), "Move overlay without activation");
            overlay.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var actual = OverlayWindowNative.ClientViewport(hwnd)!.Value;
            Assert(actual.Left == target.Left + expected.X && actual.Top == target.Top + expected.Y, "Native position matches the picker");
            Assert(OverlayWindowNative.HitAt(actual.Left + 20, actual.Top + 20) == behind, "Mouse at an opaque point reaches the window behind");
            Assert(OverlayWindowNative.HitAt(actual.Left + actual.Width - 12, actual.Top + 18) == behind,
                "Mouse near the edge also reaches the window behind");
            overlay.SetScale(65);
            overlay.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var scaled = overlay.PixelSize(target, 100);
            Assert(Math.Abs(scaled.Width - card.Width * .65) <= 2 && Math.Abs(scaled.Height - card.Height * .65) <= 3,
                "Scale the whole HUD frame and text proportionally");
            Assert(overlay.PositionAt(target, scaled, 0, x, y) && OverlayWindowNative.PassesInput(hwnd)
                && OverlayWindowNative.HitAt(actual.Left + 20, actual.Top + 20) == behind, "Scaled overlay remains transparent to mouse input");
            Assert(OverlayWindowNative.Foreground == foreground, "Overlay has not stolen focus");

            var slider = Theme.RangeSlider(Loc.T("Card size", "Розмір картки"), 60, 150, 100, 5);
            backdrop.Content = Theme.SliderField(Loc.T("Card size", "Розмір картки"), slider);
            backdrop.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var track = (System.Windows.Controls.Primitives.Track)slider.Template.FindName("PART_Track", slider);
            slider.Value = 125;
            Assert(track.Value == 125 && slider.IsMoveToPointEnabled && slider.SmallChange == 5,
                "Styled slider keeps its native track, click-to-position and keyboard step");
        }
        finally
        {
            overlay.Close();
            backdrop.Close();
        }
    }

    private static void CheckAutoAccept()
    {
        var gate = new ReadyGate();
        ReadyPoint pos = new(255, 157);
        var now = DateTime.UtcNow;
        bool Observe(ReadyPoint? point, int elapsed = 0) => gate.Observe(point, now.AddMilliseconds(elapsed));
        Assert(!Observe(pos), "One frame is insufficient");
        gate.Interrupt();
        Assert(!Observe(pos) && Observe(pos), "Require two stable ready detections");
        gate.MarkClicked(now);
        Assert(!Observe(pos, 130) && !Observe(null, 260) && !Observe(pos, 520),
            "Neither a transient miss nor an early frame triggers another click");
        Assert(Observe(pos, 650), "A still-active ready button gets one verified retry");
        gate.MarkClicked(now.AddMilliseconds(650));
        Assert(!Observe(pos, 1300), "No third click on a single ready popup");
        foreach (int _ in Enumerable.Range(0, 4)) Observe(null, 1450);
        Assert(!Observe(pos, 1600) && Observe(pos, 1730), "Ready gate rearms after popup clears");
        gate.MarkClicked(now.AddMilliseconds(1730));
        Assert(Observe(pos, 2400), "Verified second click before focus loss");
        gate.MarkClicked(now.AddMilliseconds(2400));
        gate.Interrupt();
        Assert(!Observe(pos, 35000) && Observe(pos, 35100), "New prompt after foreground interruption");
        CheckFrame(ReadyButton.English, true);
        CheckFrame(ReadyButton.Russian, true);
        CheckFrame(ReadyButton.English, false);

        static void CheckFrame(string[] label, bool drawText)
        {
            const int width = 512, height = 240;
            byte[] pixels = new byte[width * height * 4];
            for (int y = 78; y < 130; y++)
            for (int x = 133; x < 379; x++)
            {
                int i = (y * width + x) * 4;
                pixels[i] = 76; pixels[i + 1] = 125; pixels[i + 2] = 52;
            }
            if (drawText)
                for (int y = 0; y < 24; y++)
                for (int x = 0; x < 96; x++)
                    if (label[y / 2][x / 2] == '1')
                    {
                        int i = ((92 + y) * width + 208 + x) * 4;
                        pixels[i] = pixels[i + 1] = pixels[i + 2] = 250;
                    }
            var found = ReadyButton.Find(pixels, width, height, 1280, 800);
            Assert(drawText ? found is { X: >= 250 and <= 261, Y: >= 98 and <= 110 } : found is null,
                "Ready detector requires the expected readable label inside the green button");
        }
    }

    private static void CheckCoachingProgression(Catalog catalog, Coach coach)
    {
        var sf = catalog.Search("Shadow Fiend")!;
        using var packet = JsonDocument.Parse("""
            {
              "map": {"clock_time": 330},
              "hero": {"name": "npc_dota_hero_nevermore", "alive": true, "level": 6, "ability_points": 1},
              "abilities": {
                "ability0": {"name": "nevermore_shadowraze1", "level": 2},
                "ability4": {"name": "nevermore_requiem", "level": 0, "ultimate": true, "passive": false}
              }
            }
            """);
        var feed = Gsi.Parse(packet.RootElement)!;
        Assert(feed.Ultimate is null && feed.UpgradeUltimate == "nevermore_requiem"
            && feed.AbilityLevels?.GetValueOrDefault("nevermore_requiem", -1) == 0, "GSI reads unlearned ultimate separately");
        Advice Explain(Status state, Position role = Position.Mid) => coach.Explain(sf, state, role, Threat.Auto);
        var state = SettingsWindow.DemoState(sf) with
        {
            Items = ["power_treads"], Health = 100, Seconds = 330, SkillPoints = 1, Level = 6,
            AbilityLevels = feed.AbilityLevels, UpgradeUltimate = feed.UpgradeUltimate
        };
        Assert(Explain(state) is { ShowReason: true } ultAdvice && ultAdvice.Action == Loc.T("Check next Requiem rank", "Перевір наступний ранг Requiem"), "Unspent first ultimate rank");
        Assert(Explain(state with { Level = 5 }).Action == Loc.T("Level Shadowraze", "Прокачай Shadowraze"), "Named skill before ultimate");
        var learned = new Dictionary<string, int>(feed.AbilityLevels!) { ["nevermore_requiem"] = 1 };
        Assert(Explain(state with { Level = 13, AbilityLevels = learned }).Action.Contains("Requiem"),
            "Missed ultimate window remains available on the next level");
        Assert(Explain(state with { Level = 6, AbilityLevels = learned }).Action == Loc.T("Level Shadowraze", "Прокачай Shadowraze"),
            "Already learned ultimate rank is not repeated");
        Assert(Explain(state with { Health = 15 }) is { Urgent: true } urgentExit && urgentExit.Action == Loc.T("Back off", "Відійди"), "Danger overrides skill advice");
        Assert(Explain(state with { Level = 20, AbilityLevels = null }).Action == Loc.T("Check talents", "Перевір таланти"),
            "Late skill point without ability data");
        var quiet = state with { SkillPoints = 0, UltimateCooldown = null };
        Assert(Explain(quiet).Action == Loc.T("Last hit the next wave", "Добий наступну хвилю"), "Lane priority");
        Assert(Explain(quiet with { Seconds = 500 }).Action == Loc.T("Take the nearest safe wave", "Забери найближчу безпечну хвилю"), "Post-lane priority");
        Assert(Explain(quiet with { Seconds = 650, Turbo = true }).Action == Loc.T("Set up the next objective", "Підготуй наступну ціль"), "Turbo midgame priority");
        Assert(Explain(quiet with { Seconds = 1300, UltimateCooldown = 52 }).Action == Loc.T("Wait for ultimate · 52s", "Дочекайся ульта · 52 с"), "Midgame cooldown priority");
        Assert(Explain(quiet with { Seconds = 2200, BuybackCooldown = 100 }).Why.Contains(Loc.T("cooldown", "перезарядці")), "Late-game buyback priority");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

