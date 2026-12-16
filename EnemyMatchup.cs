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
        Threat.Physical => "физические атаки",
        Threat.Magic => "магический прокаст",
        Threat.Silence => "сайленс",
        Threat.Healing => "сильное восстановление",
        Threat.Invisible => "невидимость",
        Threat.Illusions => "иллюзии и призывы",
        Threat.Evasion => "защита от обычных атак",
        Threat.Mobility => "мобильность",
        Threat.Control => "контроль",
        Threat.Piercing => "контроль сквозь BKB",
        Threat.TargetLock => "опасная точечная способность",
        Threat.Leash => "ограничение перемещения",
        Threat.MagicAttacks => "магические атаки",
        Threat.ManaShield => "Mana Shield",
        Threat.Passive => "сильная пассивка",
        Threat.Save => "сейв и защита цели",
        _ => "угроза"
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
