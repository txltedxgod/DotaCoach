using System.IO;

namespace DotaCoach;

record EnemyMatchup(Threat[] Threats, string Tactic);
record MatchupSignal(Hero Hero, Threat Threat, int Weight, bool UnderPressure, bool Selected);

static class EnemyMatchups
{
    public static Dictionary<string, EnemyMatchup> Load()
    {
        var known = new Dictionary<string, EnemyMatchup>(StringComparer.Ordinal);
        using var rows = new StreamReader(Catalog.Open("matchups.txt"));
        while (rows.ReadLine() is { } row)
        {
            if (string.IsNullOrWhiteSpace(row)) continue;
            var fields = row.Split('|', 3);
            var threats = fields[1].Split(' ').Select(Enum.Parse<Threat>).ToArray();
            known.Add("npc_dota_hero_" + fields[0], new(threats, fields[2]));
        }
        return known;
    }

    public static string Label(Threat threat) => threat switch
    {
        Threat.Physical => Loc.T("physical attacks", "фізичні атаки"),
        Threat.Magic => Loc.T("magic burst", "магічний прокаст"),
        Threat.Silence => Loc.T("silence", "сайленс"),
        Threat.Healing => Loc.T("heavy sustain", "сильне відновлення"),
        Threat.Invisible => Loc.T("invisibility", "невидимість"),
        Threat.Illusions => Loc.T("illusions and summons", "ілюзії та призови"),
        Threat.Evasion => Loc.T("basic attack evasion", "захист від звичайних атак"),
        Threat.Mobility => Loc.T("mobility", "мобільність"),
        Threat.Control => Loc.T("crowd control", "контроль"),
        Threat.Piercing => Loc.T("BKB-piercing control", "контроль крізь BKB"),
        Threat.TargetLock => Loc.T("dangerous targeted spell", "небезпечна точкова здібність"),
        Threat.Leash => Loc.T("movement leash", "обмеження пересування"),
        Threat.MagicAttacks => Loc.T("magic attacks", "магічні атаки"),
        Threat.ManaShield => "Mana Shield",
        Threat.Passive => Loc.T("strong passive", "сильна пасивка"),
        Threat.Save => Loc.T("save and target protection", "сейв і захист цілі"),
        _ => Loc.T("threat", "загроза")
    };

    public static Threat[] Fallback(Hero enemy)
    {
        var roles = enemy.Roles;
        return roles.Select(role => role switch
        {
            "Disabler" or "Initiator" => Threat.Control,
            "Carry" => Threat.Physical,
            "Escape" => Threat.Mobility,
            "Pusher" => Threat.Illusions,
            "Support" => Threat.Save,
            _ => Threat.Magic
        }).Distinct().DefaultIfEmpty(Threat.Control).Take(3).ToArray();
    }
}
