namespace DotaCoach;

static class Loc
{
    public static string Current { get; private set; } = "en";

    public static bool IsUk => string.Equals(Current, "uk", StringComparison.OrdinalIgnoreCase);

    public static string Normalize(string? language) =>
        string.Equals(language, "uk", StringComparison.OrdinalIgnoreCase) ? "uk" : "en";

    public static void Set(string? language) => Current = Normalize(language);

    public static string T(string en, string uk) => IsUk ? uk : en;
}
