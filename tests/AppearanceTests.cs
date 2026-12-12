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
    public async Task PresetsSupplyBothFrameAndWidgetVariants()
    {
        foreach (var preset in BrowserTheme.Presets)
        {
            var light = preset.Create();
            var dark = light.Dark!;
            await Assert.That(light.FrameTheme).IsEqualTo(SystemTheme.Light);
            await Assert.That(dark.FrameTheme).IsEqualTo(SystemTheme.Dark);
            await Assert.That(light.GetColor("accent", default)).IsEqualTo(Color.Hex(preset.Light.Accent));
            await Assert.That(dark.GetColor("accent", default)).IsEqualTo(Color.Hex(preset.Dark.Accent));
        }
    }
}
