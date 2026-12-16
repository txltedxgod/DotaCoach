using System.IO;
using System.Text.Json;

namespace DotaCoach;

static class OutcomeLearningTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("Outcome learning test: " + message);
    }

    private sealed class Fixture(Catalog catalog) : IDisposable
    {
        public readonly string Folder = Directory.CreateTempSubdirectory("coach-learning-").FullName;
        public readonly DateTime Now = DateTime.UtcNow;
        public string Write(int id, string hero, Position role, bool? won, string? item,
            bool? turbo = false, int? verifiedMode = null, int start = 240, string? enemy = null,
            string? suffix = null, bool pregameReset = false)
        {
            string path = Path.Combine(Folder, $"{id}{suffix}.jsonl");
            var baseline = SettingsWindow.DemoState(catalog.Find(hero)!);
            int[] clocks = start == 240 ? [240, 480, 530, 540, 585, 720] : [start, start + 180, start + 240];
            if (pregameReset) clocks = [0, -59, -12, 0, .. clocks];
            File.WriteAllLines(path, clocks.Select(clock => JsonSerializer.Serialize(new ReplayFrame(
                Now.AddDays(-id).AddSeconds(clock), baseline with
                {
                    Seconds = clock, Side = "radiant", LastHits = clock / 15, Turbo = turbo,
                    InventoryKnown = true,
                    Items = item is not null && clock >= 540 ? ["phase_boots", item] : ["phase_boots"],
                    SeenEnemies = enemy is null ? [] : [enemy]
                }, role, Threat.Auto, "Fixture", MatchId: id.ToString()))));
            File.SetLastWriteTimeUtc(path, Now.AddMinutes(-5));
            if (won is bool result) MatchResults.SaveVerified(Folder, id.ToString(), "radiant", result, verifiedMode);
            return path;
        }

        public PlayHistory Read(Catalog catalog, string? activePath = null, string? activeId = null) =>
            PlayHistory.Load(Folder, catalog, activePath, Now, activeId);
        public void Dispose() => Directory.Delete(Folder, true);
    }

    public static void Run(Catalog catalog)
    {
        var axe = catalog.Search("Axe")!;
        var sven = catalog.Search("Sven")!;
        var lion = catalog.Search("Lion")!;
        var state = SettingsWindow.DemoState(axe) with
        {
            Seconds = 595, Gold = 2800, Items = ["phase_boots"], LastHits = 27,
            RecentFarmRate = 4, Turbo = false, Side = "radiant", Health = 100, Alive = true,
            UnderPressure = false, ShoppingPressure = false, ShoppingControl = false,
            Harassed = false, Incoming = false, ShoppingSilence = false, RecentControls = 0
        };

        using (var fixture = new Fixture(catalog))
        {
            var first = fixture.Write(201, axe.Key, Position.Offlane, true, "blade_mail", enemy: lion.Key, pregameReset: true);
            fixture.Write(202, axe.Key, Position.Offlane, true, "blade_mail", enemy: lion.Key);
            fixture.Write(203, axe.Key, Position.Offlane, false, null, enemy: lion.Key);
            fixture.Write(204, axe.Key, Position.Offlane, false, null, enemy: lion.Key);
            var history = fixture.Read(catalog);
            var evidence = history.Evidence(state, Position.Offlane, "blade_mail");
            Check(evidence is { Wins: 2, Losses: 0, WithoutWins: 0, WithoutLosses: 2 } && evidence.Score > 0,
                "Known wins with an item are compared to known losses without it after a pregame clock reset");
            Check(history.Evidence(state with { Seconds = 535 }, Position.Offlane, "blade_mail")
                is { WithCount: 0, WithoutCount: 4, Score: 0 },
                "An item that appears five seconds later cannot influence this minute");
            Check(history.Evidence(state with { Seconds = 640 }, Position.Offlane, "blade_mail")
                is { WithCount: 0, WithoutCount: 0, Score: 0 },
                "Neither stale nor future inventory enters the comparison");
            var coach = new Coach(catalog) { History = history };
            var advice = coach.Explain(axe, state, Position.Offlane, Threat.Auto);
            Check(advice.Buy.ItemKey == "blade_mail" && advice.Buy.Category == Loc.T("From your matches", "За результатами твоїх ігор"),
                "Positive outcome evidence promotes Blade Mail over the default Blink");
            Check(advice.Buy.Evidence?.Contains(Loc.T("2W / 0L", "2 пер. / 0 пор.")) == true
                && advice.Action != Loc.T("Change farm route", "Зміни маршрут фарму"), "Advice explains its actual evidence without farm nagging");
            var matched = history.Evidence(state, Position.Offlane, "blade_mail", [lion.Key]);
            Check(matched.OpponentMatched && matched.WithCount == 2 && matched.WithoutCount == 2,
                "Opponent matching requires usable comparison groups on both sides");

            // Copies and restart fragments must never become extra independent successes.
            string duplicate = Path.Combine(fixture.Folder, "201-duplicate.jsonl");
            File.Copy(first, duplicate);
            File.SetLastWriteTimeUtc(duplicate, fixture.Now.AddMinutes(-5));
            fixture.Write(201, axe.Key, Position.Offlane, true, "blade_mail", start: 780, suffix: "-restart");
            history = fixture.Read(catalog);
            Check(history.Matches == 4 && history.Evidence(state, Position.Offlane, "blade_mail").Wins == 2,
                "Restart fragments and duplicated files count once per match");
            var activeExcluded = fixture.Read(catalog, first, "201");
            Check(activeExcluded.Matches == 3 && activeExcluded.Evidence(state, Position.Offlane, "blade_mail").Wins == 1,
                "Active match id excludes every fragment, including copies of its closed recordings");

            fixture.Write(205, sven.Key, Position.Offlane, true, "blade_mail");
            fixture.Write(206, sven.Key, Position.Offlane, true, "blade_mail");
            fixture.Write(207, axe.Key, Position.Support, true, "blade_mail");
            fixture.Write(208, axe.Key, Position.Support, true, "blade_mail");
            fixture.Write(209, axe.Key, Position.Offlane, true, "blade_mail", turbo: true);
            fixture.Write(210, axe.Key, Position.Offlane, true, "blade_mail", turbo: true);
            fixture.Write(211, axe.Key, Position.Offlane, true, "blade_mail", start: 1800);
            fixture.Write(212, axe.Key, Position.Offlane, true, "blade_mail", start: 1800);
            history = fixture.Read(catalog);
            evidence = history.Evidence(state, Position.Offlane, "blade_mail");
            Check(evidence is { Wins: 2, Losses: 0, WithoutWins: 0, WithoutLosses: 2 },
                "Different hero, role, confirmed mode and remote phase do not contaminate the comparison");
            Check(history.Evidence(state with { Seconds = 4000 }, Position.Offlane, "blade_mail").Score == 0,
                "No comparable minute means no outcome ranking signal");
        }

        using (var reversed = new Fixture(catalog))
        {
            reversed.Write(301, axe.Key, Position.Offlane, false, "blade_mail");
            reversed.Write(302, axe.Key, Position.Offlane, false, "blade_mail");
            reversed.Write(303, axe.Key, Position.Offlane, true, null);
            reversed.Write(304, axe.Key, Position.Offlane, true, null);
            var history = reversed.Read(catalog);
            var coach = new Coach(catalog) { History = history };
            Check(history.Evidence(state, Position.Offlane, "blade_mail").Score < 0,
                "Reversing only outcomes reverses the association");
            Check(coach.Explain(axe, state, Position.Offlane, Threat.Auto).Buy.ItemKey == "blink",
                "Repeated losing purchases are no longer promoted as a successful habit");
        }

        using (var unknown = new Fixture(catalog))
        {
            unknown.Write(401, axe.Key, Position.Offlane, null, "blade_mail");
            unknown.Write(402, axe.Key, Position.Offlane, null, "blade_mail");
            var history = unknown.Read(catalog);
            Check(history.For(axe.Key, Position.Offlane, false) is { Unknown: 2, Wins: 0, Losses: 0 },
                "Missing final packets remain unknown instead of becoming losses");
            Check(new Coach(catalog) { History = history }.Explain(axe, state, Position.Offlane, Threat.Auto).Buy.ItemKey == "blink",
                "Frequency without outcomes cannot promote a purchase");
        }

        using (var universal = new Fixture(catalog))
        {
            for (int id = 501; id <= 504; id++) universal.Write(id, axe.Key, Position.Offlane, id <= 502, "blade_mail");
            var history = universal.Read(catalog);
            Check(history.Evidence(state, Position.Offlane, "blade_mail") is { WithoutCount: 0, Score: 0 },
                "An item in every game has no comparison group and cannot claim a benefit");
            Check(new Coach(catalog) { History = history }.Explain(axe, state, Position.Offlane, Threat.Auto).Buy.ItemKey == "blink",
                "Universal frequency is insufficient to displace the default purchase");
        }

        Check(new ItemEvidence(2, 0, 7, 0, false).Score == 0
            && new ItemEvidence(0, 2, 0, 7, false).Score == 0
            && new ItemEvidence(2, 2, 4, 4, false).Score == 0,
            "Uneven sample sizes do not create a signal when win rates are equal");

        using (var late = new Fixture(catalog))
        {
            late.Write(601, axe.Key, Position.Offlane, true, "blade_mail", start: 600);
            late.Write(602, axe.Key, Position.Offlane, true, "blade_mail", start: 600);
            var item = late.Read(catalog).For(axe.Key, Position.Offlane, false)!.Items.Single(x => x.Key == "blade_mail");
            Check(item.Matches == 2 && item.TimingMatches == 0,
                "An item already present at recording start does not invent an acquisition time");
        }

        using (var recoveredMode = new Fixture(catalog))
        {
            recoveredMode.Write(701, axe.Key, Position.Offlane, true, "blade_mail", turbo: null, verifiedMode: 23);
            recoveredMode.Write(702, axe.Key, Position.Offlane, true, "blade_mail", turbo: null, verifiedMode: 23);
            recoveredMode.Write(703, axe.Key, Position.Offlane, false, null, turbo: null, verifiedMode: 23);
            recoveredMode.Write(704, axe.Key, Position.Offlane, false, null, turbo: null, verifiedMode: 23);
            var history = recoveredMode.Read(catalog);
            Check(history.For(axe.Key, Position.Offlane, false) is null
                && history.For(axe.Key, Position.Offlane, true) is { Matches: 4 },
                "Verified Turbo metadata repairs old recordings without mixing them into normal mode");
            Check(history.Evidence(state with { Turbo = true }, Position.Offlane, "blade_mail").Score > 0
                && history.Evidence(state, Position.Offlane, "blade_mail").Score == 0,
                "Recovered mode affects actual recommendation evidence");
        }

        using (var defense = new Fixture(catalog))
        {
            defense.Write(801, axe.Key, Position.Offlane, false, "black_king_bar");
            defense.Write(802, axe.Key, Position.Offlane, false, "black_king_bar");
            defense.Write(803, axe.Key, Position.Offlane, true, null);
            defense.Write(804, axe.Key, Position.Offlane, true, null);
            var history = defense.Read(catalog);
            Check(history.Evidence(state, Position.Offlane, "black_king_bar").Score < 0,
                "Fixture really contains a negative BKB association");
            var coach = new Coach(catalog) { History = history };
            var advice = coach.Explain(axe, state, Position.Offlane, Threat.Magic);
            Check(advice.Buy.ItemKey == "black_king_bar",
                "Losing games with BKB do not remove a defensive answer to current magic danger");
            Check(advice.Buy.Evidence?.Contains(Loc.T("0W / 2L", "0 пер. / 2 пор.")) == true,
                "Counter advice can show unfavorable history without treating association as causation");
        }
    }
}
