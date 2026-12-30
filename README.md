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

Run the offline TUnit regression suite with `dotnet run --project tests/Halawa.Tests.csproj`. The suite also drives the browser window without a display through Goo's `HeadlessWindowHost`; because live Goo windows share one thread, its tests run one at a time.

## Appearance

Open **⋯ → Appearance** to choose **System** (follow Windows), **Light**, or **Dark**. Each mode works with Slate (default), Lagoon, Orchard, Saffron, and Iris. Choose a font (Segoe UI, Calibri, Verdana, Georgia, or Consolas) and adjust the interface text from 12 to 20 px with **−** and **+**. Each font name previews its typeface. Spacing and corners adjust the size and shape of controls. **Reset defaults** restores System mode, Slate, Segoe UI at 14 px, Standard spacing, and Soft corners.

Changes apply immediately across tabs and persist in `%LOCALAPPDATA%\Halawa\appearance.txt`. Web pages and BonBon reading styles keep their own colors.

## Browse

Enter an HTTP or HTTPS address in the toolbar. Addresses without a scheme use HTTPS. Tabs have separate page sessions with back and forward history, reload and stop, scrolling, keyboard input, and plain-text copy, cut, and paste.

Halawa keeps a bounded disk cache across tabs and restarts. It honors HTTP freshness and validators, estimates freshness from Last-Modified when needed, and revalidates on reload. Credential and cookie variants are isolated. Eligible single-range responses and files up to 256 MiB can be cached; larger files and unsupported range requests are fetched normally. Cache data is stored in `%LOCALAPPDATA%\Halawa\HttpCache`.

| Shortcut | Action |
| --- | --- |
| `Ctrl+L` | Select the address |
| `Alt+Left` / `Alt+Right` | Go back or forward |
| `Ctrl+Shift+H` | Open the configured home page |
| `F5` / `Ctrl+R` | Reload the page, or stop an active load |
| `Esc` | Stop an active load |
| `Ctrl+T` / `Ctrl+W` | Open or close a tab |
| `Ctrl+Tab` / `Ctrl+Shift+Tab` | Switch tabs |
| `Ctrl+Shift+Page Up` / `Ctrl+Shift+Page Down` | Move the active tab left or right |
| `Ctrl+F` | Find text in the current page |

## BonBon

Use **Calendar** to browse published dates on sites with dated OPML entries. **Reader** is the default stylesheet for new profiles. Existing profiles keep their selected stylesheet. See [COMPLIANCE.md](COMPLIANCE.md) for verified behavior and remaining gaps.

Halawa opens `.md` and `.markdown` addresses in BonBon mode. It also switches to BonBon when an ordinary navigation returns a Markdown document, even for a folder URL. Try `https://dave.writersweb.org/scripting/`.

BonBon negotiates Markdown over HTTP and HTTPS, expands front matter macros, and supports relative links, captions, OPML contents, site search, mirrors, and live updates on sites that publish the corresponding metadata. Markdown authors cannot run scripts or set the page’s stylesheet. A linked HTML page with a Markdown alternate opens in the reader. Other HTML links open in the Windows default browser. Typed HTML addresses in BonBon mode show escaped source when there is no Markdown alternate. The reader also displays raster images, PDF pages, and text files, and offers other files as downloads. Set `urlHomePage` in the BonBon `config.json` to choose the Home destination; it defaults to `https://dave.writersweb.org/`.

Use **Styles** in the BonBon toolbar. The **Bookmarks** menu offers **Add Bookmark** and **Edit Bookmarks**; `Ctrl+D` saves the current page. In the editor, select a folder to add items inside it, drag rows to reorder them, and edit a selected item's title or address. Select a bookmark on the bar and choose **Remove from bar** to keep it in the Bookmarks menu. Use **Add Current Page to Bookmarks Bar** to show the bar below the address field. Once visible, drag the page icon or a page link onto the bar to add it. Ctrl-click opens a BonBon link in a new tab. The browser menu contains **History**, **View Page Source**, and BonBon setup commands. Use **Open Data Folder** for the selected stylesheet, custom CSS, bookmark settings, and file handlers. Its default path is `%LOCALAPPDATA%\Halawa\BonBon`.

**Enable BonBon Links** registers Halawa for the Windows account. **New Post** and **Edit This Page** open an external editor, and a one-time `bon://` return link opens the resulting post in Halawa. Set `urlForNewPost` in `config.json` to use another editor. See the [BonBon web reference](https://github.com/scripting/BonBon/blob/main/docs/readme.md) for the wire formats.

Starling is experimental and runs in the Halawa process. Use Halawa with trusted sites and local development fixtures. See [Starling's page-session documentation](https://github.com/voltern-org/starling/blob/main/docs/page-session.md) for its web compatibility and security limits.
