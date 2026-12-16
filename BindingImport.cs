using Microsoft.Win32;
using System.IO;
using System.Text.RegularExpressions;

namespace DotaCoach;

sealed class BindingImport
{
    private DateTime next;
    private bool initial = true;
    public void Poll(Preferences prefs, Action<int,string> update)
    {
        if (DateTime.UtcNow < next) return;
        next = DateTime.UtcNow.AddSeconds(15);
        using var steam = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
        using var process = steam?.OpenSubKey("ActiveProcess");
        if (steam?.GetValue("SteamPath") is not string root || process?.GetValue("ActiveUser") is not int id || id == 0) return;
        var path = Path.Combine(root,"userdata",((uint)id).ToString(),"570","remote","cfg","dotakeys_personal.lst");
        if (!File.Exists(path)) return;
        string data = File.ReadAllText(path);
        if (!data.Contains("\"KeyBindings\"")) return;
        var found = Parse(data);
        for (int i = 0; i < 6; i++)
        {
            if (!prefs.BindingsMigrated && initial && !string.IsNullOrWhiteSpace(prefs.ItemKeys[i]) && prefs.ItemKeys[i] != found[i])
            { prefs.ManualKeys[i] = true; prefs.Save(); }
            if (prefs.ManualKeys[i]) continue;
            if (found[i] != (prefs.ItemKeys[i] ?? "")) update(i,found[i]);
        }
        initial = false;
        if (!prefs.BindingsMigrated) { prefs.BindingsMigrated = true; prefs.Save(); }
    }

    internal static string[] Parse(string data)
    {
        var found = Enumerable.Repeat("",6).ToArray();
        foreach (Match m in Regex.Matches(data, @"""Inventory([1-6])(?:QuickCast)?""\s*\{([^{}]*)\}",RegexOptions.IgnoreCase))
        {
            var key = Field(m.Groups[2].Value,"Key");
            if (key.Length == 0 || key.Equals("none",StringComparison.OrdinalIgnoreCase)) continue;
            var mod = Field(m.Groups[2].Value,"Modifier");
            found[int.Parse(m.Groups[1].Value)-1] = (mod.Length > 0 ? mod + "+" + key : key).ToUpperInvariant();
        }
        return found;
    }
    private static string Field(string text,string field) =>
        Regex.Match(text, "\"" + field + "\"\\s*\"([^\"]*)\"").Groups[1].Value;
}
