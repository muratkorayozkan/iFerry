using System.Globalization;
using System.IO;
using System.Text.Json;

internal static class L
{
    static readonly string Preference = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "iFerry", "language.txt");
    static readonly Dictionary<string, string> English = Load();
    public static bool IsEnglish { get; } = ReadLanguage();
    public static string Code => IsEnglish ? "en" : "tr";

    static Dictionary<string, string> Load()
    {
        using var resource = typeof(L).Assembly.GetManifestResourceStream("iFerry.translations.json")!;
        return JsonSerializer.Deserialize<Dictionary<string, string>>(resource)!;
    }

    static bool ReadLanguage()
    {
        try { return File.Exists(Preference) && File.ReadAllText(Preference).Trim() == "en"; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    public static void Save(string value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Preference)!);
        File.WriteAllText(Preference, value);
    }

    public static string T(string value) => IsEnglish && English.TryGetValue(value, out var translated) ? translated : value;
    public static string T(string format, params object[] args) => string.Format(CultureInfo.CurrentCulture, T(format), args);

    public static string Html(string page)
    {
        if (!IsEnglish) return page;
        page = page.Replace("lang=\"tr\"", "lang=\"en\"");
        foreach (var entry in English.OrderByDescending(pair => pair.Key.Length))
            page = page.Replace(entry.Key, entry.Value);
        return page;
    }

    public static string Xaml(int id) => T(English.Keys.ElementAt(id));
}
