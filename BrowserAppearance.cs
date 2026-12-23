using Goo;
using Goo.Widgets;

namespace Halawa;

internal sealed partial class BrowserWindow
{
    private bool ShortAppearancePanel => bonBonPanel == BonBonPanel.Appearance && Host.Size.Height < 480;

    private IList<Blob> AppearancePanel()
    {
        var current = tabs!.Appearance;
        var theme = Theme.Read()!;
        var dark = current.Mode == ThemeMode.Dark ||
            current.Mode == ThemeMode.System && Host.Preferences.Theme == SystemTheme.Dark;
        var size = current.FontSize;
        // Keep the size controls in the same column while the font changes.
        var wide = Host.Size.Width >= 960;
        var labelWidth = 6 * size;
        var gap = theme.GetMetric("spacing", 4);

        Container Row(string label, IEnumerable<Blob> choices) => new()
        {
            FlexDirection = FlexDirection.Row, AlignItems = AlignItems.Center, Gap = gap,
            Children =
            [
                new Text { Content = label, Class = "browser-help", Width = labelWidth },
                new Container
                {
                    FlexGrow = 1, FlexBasis = 0, MinWidth = 0, Gap = gap,
                    FlexDirection = FlexDirection.Row, FlexWrap = FlexWrap.Wrap,
                    AlignItems = AlignItems.Center, Children = choices.ToList()
                }
            ]
        };

        var colorAndFont = new Container
        {
            Gap = gap, FlexGrow = wide ? 3 : 0, FlexShrink = wide ? 1 : 0, MinWidth = 0,
            Children =
            [
                Row("Mode", new[] { ThemeMode.System, ThemeMode.Light, ThemeMode.Dark }.Select(mode =>
                    Choice(mode.ToString(), current.Mode == mode, () => ApplyAppearance(current with { Mode = mode })))),
                Row("Palette", BrowserTheme.Presets.Select(preset =>
                    Choice(preset.Name, current.Preset == preset, () => ApplyAppearance(current with { Preset = preset }),
                        Color.Hex((dark ? preset.Dark : preset.Light).Accent)))),
                Row("Font", Appearance.Fonts.Select(font =>
                    Choice(font, current.FontFamily == font, () => ApplyAppearance(current with { FontFamily = font }),
                        font: font)))
            ]
        };
        var layout = new Container
        {
            Gap = gap, FlexGrow = wide ? 2 : 0, FlexShrink = wide ? 1 : 0, MinWidth = 0,
            Children =
            [
                Row("Text size",
                [
                    new Container
                    {
                        Class = "browser-stepper",
                        Children =
                        [
                            Button("−", "Decrease text size", () => ChangeSize(-1), size <= Appearance.MinFontSize),
                            new Text { Content = $"{size} px", Width = 72, TextAlign = TextAlign.Center },
                            Button("+", "Increase text size", () => ChangeSize(1), size >= Appearance.MaxFontSize)
                        ]
                    }
                ]),
                Row("Spacing", Enum.GetValues<UiSpacing>().Select(spacing =>
                    Choice(spacing.ToString(), current.Spacing == spacing, () => ApplyAppearance(current with { Spacing = spacing })))),
                Row("Corners", Enum.GetValues<UiCorners>().Select(corners =>
                    Choice(corners.ToString(), current.Corners == corners, () => ApplyAppearance(current with { Corners = corners }))))
            ]
        };
        return
        [
            new Container
            {
                Key = "appearance-options",
                FlexDirection = wide ? FlexDirection.Row : FlexDirection.Column,
                FlexShrink = 1, MinHeight = 0,
                MaxHeight = ShortAppearancePanel ? Host.Size.Height : Host.Size.Height * .45,
                OverflowY = Overflow.Scroll, ScrollbarY = Scrollbar.Always,
                Gap = gap, Padding = 4, Children = [colorAndFont, layout]
            }
        ];

        void ChangeSize(int change) => ApplyAppearance(current with { FontSize = size + change });
    }

    private void ApplyAppearance(Appearance next)
    {
        var previous = tabs!.Appearance;
        if (next == previous)
            return;
        tabs.Appearance = next;
        if (next != previous with { Mode = next.Mode })
            Host.Theme = BrowserTheme.Create(next);
        if (previous.Mode != next.Mode)
            Host.ThemeMode = next.Mode;
        if (!next.Save(Appearance.SettingsPath))
            ShowNotice("Appearance changed for this session only. Could not save settings.");
        Rebuild();
    }

    private static Blob Choice(string label, bool selected, Action action, Color? swatch = null, string? font = null) =>
        new ActionButton
        {
            Content = label, Pressed = selected, OnClick = action,
            Variant = selected ? ButtonVariant.Primary : ButtonVariant.Ghost,
            Leading = swatch is { } color ? new Container
            {
                Width = 12, Height = 12, BorderRadius = 6,
                BackgroundColor = selected ? Theme.Read()!.GetColor("on-accent", Color.White) : color
            } : null,
            Style = new Style { FlexShrink = 0, Padding = Edges.Horizontal(10), FontFamily = font }
        }.Build();
}
