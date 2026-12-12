# Halawa

Halawa is a Windows desktop browser written in C# 15. It embeds [Starling Engine](https://starlingbrowser.com/docs/engine/#dotnet) for web content, uses [Goo](https://github.com/obselate/goo) for the window and viewport, and builds its navigation controls with [Goo Widgets](https://github.com/obselate/goo-widgets).

## Build and run

Use Windows 11 on x64 or Arm64 and install the .NET 11 SDK. Run these commands from the repository root.

```powershell
dotnet build
dotnet run
dotnet run -- https://example.com/
```

To create a framework-dependent release, use `win-arm64` for Arm64 or `win-x64` for x64. Run `Halawa.exe` from the publish directory on a machine with the corresponding .NET 11 runtime.

```powershell
dotnet publish -c Release -r win-arm64 --self-contained false
```

NuGet restores Starling's prerelease font dependency from the Six Labors feed listed in `NuGet.config`.

## Browse

Enter an HTTP or HTTPS address in the toolbar. Addresses without a scheme use HTTPS. The window supports a single page session with back and forward history, reload and stop, scrolling, keyboard input, and plain-text copy, cut, and paste.

| Shortcut | Action |
| --- | --- |
| `Ctrl+L` | Select the address |
| `Alt+Left` / `Alt+Right` | Go back or forward |
| `F5` / `Ctrl+R` | Reload the page, or stop an active load |
| `Esc` | Stop an active load |

Starling is experimental and runs in the Halawa process. Use Halawa with trusted sites and local development fixtures. See [Starling's page-session documentation](https://github.com/voltern-org/starling/blob/main/docs/page-session.md) for its web compatibility and security limits.
