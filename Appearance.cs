using Goo;

namespace Halawa;

internal sealed record Appearance(ThemeMode Mode, BrowserTheme Preset)
{
    public static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Halawa", "appearance.txt");

    public static Appearance Load(string path)
    {
        try
        {
            if (File.ReadAllLines(path) is [var mode, var name] &&
                Enum.TryParse<ThemeMode>(mode, out var parsed) && parsed.ToString() == mode && Enum.IsDefined(parsed) &&
                BrowserTheme.Presets.FirstOrDefault(theme => theme.Name == name) is { } preset)
                return new(parsed, preset);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return new(ThemeMode.System, BrowserTheme.Presets[0]);
    }

    public bool Save(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllLines(path, [Mode.ToString(), Preset.Name]);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
