using System.Globalization;
using Goo;

namespace Halawa;

internal enum UiSpacing { Compact, Standard, Roomy }
internal enum UiCorners { Square, Soft, Round }

internal sealed record Appearance(ThemeMode Mode, BrowserTheme Preset, string FontFamily = "Segoe UI",
    int FontSize = 14, UiSpacing Spacing = UiSpacing.Standard, UiCorners Corners = UiCorners.Soft)
{
    public const int MinFontSize = 12;
    public const int MaxFontSize = 20;
    public static IReadOnlyList<string> Fonts { get; } = ["Segoe UI", "Calibri", "Verdana", "Georgia", "Consolas"];
    public static Appearance Default { get; } = new(ThemeMode.System, BrowserTheme.Presets[0]);

    public static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Halawa", "appearance.txt");

    public static Appearance Load(string path)
    {
        try
        {
            var lines = File.ReadAllLines(path);
            if (lines.Length is not (2 or 6) || !TryName(lines[0], out ThemeMode mode) ||
                BrowserTheme.Presets.FirstOrDefault(theme => theme.Name == lines[1]) is not { } preset)
                return Default;

            // Earlier versions stored just the mode and palette.
            if (lines.Length == 2)
                return new(mode, preset);

            return new(mode, preset,
                Fonts.Contains(lines[2]) ? lines[2] : Default.FontFamily,
                int.TryParse(lines[3], CultureInfo.InvariantCulture, out var size) && size is >= MinFontSize and <= MaxFontSize
                    ? size : Default.FontSize,
                TryName(lines[4], out UiSpacing spacing) ? spacing : Default.Spacing,
                TryName(lines[5], out UiCorners corners) ? corners : Default.Corners);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Default; }
    }

    private static bool TryName<T>(string name, out T value) where T : struct, Enum =>
        Enum.TryParse(name, out value) && Enum.IsDefined(value) && value.ToString() == name;

    public bool Save(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllLines(path, [Mode.ToString(), Preset.Name, FontFamily,
                FontSize.ToString(CultureInfo.InvariantCulture), Spacing.ToString(), Corners.ToString()]);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
