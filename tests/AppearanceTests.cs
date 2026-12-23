using Goo;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Halawa.Tests;

public class AppearanceTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory();
    public void Dispose() => folder.Delete(recursive: true);

    [Test]
    public async Task EveryModeAndPaletteRoundTrips()
    {
        var path = Path.Combine(folder.FullName, "Halawa", "appearance.txt");
        foreach (var preset in BrowserTheme.Presets)
        foreach (var mode in Enum.GetValues<ThemeMode>())
        {
            var appearance = new Appearance(mode, preset);
            await Assert.That(appearance.Save(path)).IsTrue();
            await Assert.That(Appearance.Load(path)).IsEqualTo(appearance);
        }
    }

    [Test]
    public async Task LegacySettingsKeepTheSelectedModeAndPalette()
    {
        var path = Path.Combine(folder.FullName, "appearance.txt");
        File.WriteAllText(path, "Dark\nIris\n");
        var appearance = Appearance.Load(path);
        await Assert.That(appearance).IsEqualTo(new Appearance(ThemeMode.Dark,
            BrowserTheme.Presets.Single(p => p.Name == "Iris")));
    }

    [Test]
    public async Task PreferencesRoundTripWithEveryFontAndLayout()
    {
        var path = Path.Combine(folder.FullName, "appearance.txt");
        foreach (var font in Appearance.Fonts)
        foreach (var spacing in Enum.GetValues<UiSpacing>())
        foreach (var corners in Enum.GetValues<UiCorners>())
        {
            var selected = Appearance.Default with { FontFamily = font, FontSize = 17, Spacing = spacing, Corners = corners };
            await Assert.That(selected.Save(path)).IsTrue();
            await Assert.That(Appearance.Load(path)).IsEqualTo(selected);
        }
    }

    [Test]
    public async Task InvalidStyleFieldsFallBackIndependently()
    {
        var path = Path.Combine(folder.FullName, "appearance.txt");
        File.WriteAllText(path, "Light\nSlate\nunknown\n21\nRoomy\n99");
        await Assert.That(Appearance.Load(path)).IsEqualTo(Appearance.Default with
        {
            Mode = ThemeMode.Light, Spacing = UiSpacing.Roomy
        });
    }

    [Test]
    public async Task BothThemeVariantsApplyTypographyAndControlMetrics()
    {
        var light = BrowserTheme.Create(Appearance.Default with
        {
            FontFamily = "Georgia", FontSize = 20, Spacing = UiSpacing.Roomy, Corners = UiCorners.Round
        });
        var compact = BrowserTheme.Create(Appearance.Default with
        {
            FontSize = 20, Spacing = UiSpacing.Compact, Corners = UiCorners.Square
        });
        foreach (var variant in new[] { light, light.Dark! })
        {
            await Assert.That(variant.FontFamily).IsEqualTo("Georgia");
            await Assert.That(variant.GetMetric("font-size", 0)).IsEqualTo(20d);
            var height = variant.GetMetric("control-height", 0);
            await Assert.That(height).IsGreaterThan(compact.GetMetric("control-height", 0));
            await Assert.That(variant.GetMetric("control-radius", 0)).IsEqualTo(height / 2);
        }
        await Assert.That(compact.GetMetric("control-radius", -1)).IsEqualTo(0d);
    }

    [Test]
    public async Task MissingOrInvalidPreferencesRestoreSystemSlate()
    {
        var path = Path.Combine(folder.FullName, "appearance.txt");
        var fallback = new Appearance(ThemeMode.System, BrowserTheme.Presets[0]);
        await Assert.That(Appearance.Load(path)).IsEqualTo(fallback);
        foreach (var invalid in new[] { "", "Dark", "Dark\nMissing", "999\nIris", "Light\nIris\nextra" })
        {
            File.WriteAllText(path, invalid);
            await Assert.That(Appearance.Load(path)).IsEqualTo(fallback);
        }
    }

    [Test]
    public async Task PresetsSupplyLightAndDarkSurfaceAndAccentColors()
    {
        foreach (var preset in BrowserTheme.Presets)
        {
            var light = BrowserTheme.Create(new Appearance(ThemeMode.System, preset));
            var dark = light.Dark!;
            await Assert.That(light.BackgroundColor).IsEqualTo(Color.Hex(preset.Light.Surface));
            await Assert.That(dark.BackgroundColor).IsEqualTo(Color.Hex(preset.Dark.Surface));
            await Assert.That(light.GetColor("accent", default)).IsEqualTo(Color.Hex(preset.Light.Accent));
            await Assert.That(dark.GetColor("accent", default)).IsEqualTo(Color.Hex(preset.Dark.Accent));
        }
    }
}
