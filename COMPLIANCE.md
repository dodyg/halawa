# Halawa compatibility with BonBon 0.6.46

**Partially compliant.** Halawa supports Markdown reading, nested site settings, calendar navigation, bookmark management, link previews, syntax coloring, and interface appearance controls. Remaining differences include unreliable detection of some inline links, missing Developer Tools and Inspect, and the scope of user CSS.

This review compares the Halawa working tree with the November 13, 2026 draft of the [BonBon 0.6.46 guide](https://github.com/scripting/BonBon/blob/main/docs/bonbonSkillFromClaude.md). It excludes the “Getting it” section.

## Verification

- On December 13, 2026, the offline TUnit suite passed **56 tests** using a separate build output directory. It covers metadata, caching, bookmarks, appearance preferences, syntax coloring, and other behavior. Run it with `dotnet run --project tests/Halawa.Tests.csproj`.
- An earlier temporary HTTP and WebSocket harness passed **15 of 15 checks** after the inheritance fix, up from 14. This harness is outside the repository.
- Earlier live checks covered the metadata below, calendar navigation, and a failed page request in the desktop app. The table distinguishes those checks from implementation found by source review.

## Nested site settings

[BonBonSite.GetAsync](BonBonSite.cs#L15) now merges metadata from the domain root down to the page folder. A closer setting overrides only the corresponding inherited field. Mirror links use the folder that declared the mirror. To bound network requests, discovery checks the root, the first collection folder, and up to eight nearest folders. Very deep URLs may skip intermediate folders.

To reproduce, open each address in BonBon mode and compare the available site tools. The live check recorded the following page metadata on December 12, 2026.

| Metadata | [Scripting News homepage](https://dave.writersweb.org/scripting/) | [December 11 page](https://dave.writersweb.org/scripting/2026/12/11.md) |
| --- | --- | --- |
| Contents | 3,575 entries | 3,575 entries |
| Search | `https://build.writersweb.org/search` | Same |
| Update socket | `wss://build.writersweb.org/` | Same |

Before the fix, the dated page missed both settings from the [collection configuration](https://dave.writersweb.org/scripting/.well-known/bonbon.json). Mirror mapping was checked with a local fixture.

## Compatibility by feature

“Passed” indicates a successful automated check of the behavior described. “Implemented” indicates support found in source review. “Partial” and “Missing” identify differences from the guide.

### Pages and sites

| Feature | Result | Evidence or limitation |
| --- | --- | --- |
| Markdown and HTML removal | Passed | The reader rendered Markdown and removed embedded HTML tags and script blocks in the fixture. |
| Front matter and macros | Passed | Checks covered all eight documented fields, a custom macro, title linking, and explicit navigation. |
| Relative links and pictures | Passed | Relative addresses resolved and standalone images produced captions. Centering and right floats were reviewed in CSS only. |
| Previous and next pages | Passed | Explicit links and neighbors from the outline worked. |
| Folder URLs | Passed | The reader used `Content-Location` to match a folder response to its outline entry. |
| OPML includes and caching | Passed | Included entries resolve. Concurrent discovery is coalesced, and subsequent requests follow HTTP cache directives. |
| Site search, mirrors, and live updates | Passed | Query construction, mirror mapping, WebSocket watch and update handling, and parent folder inheritance passed. See the discovery limit above. |
| `cname` | Missing | [BonBonSite.cs](BonBonSite.cs) does not read this field. The guide describes it as a publishing preference and specifies no browser action. |

### Browser controls and customization

| Feature | Result | Evidence or limitation |
| --- | --- | --- |
| Tabs | Implemented | [BrowserTabs.cs](BrowserTabs.cs) supports drag reordering. Ctrl-click opens links in a new tab. |
| Find in page | Implemented | [BrowserBonBon.cs](BrowserBonBon.cs) handles Ctrl+F, Enter, Shift+Enter, and Escape. |
| Calendar | Passed | The calendar uses OPML calendarYear, calendarMonth, and calendarDay entries. Switching from December to November and opening the November 30 post worked on Scripting News. |
| Bookmarks | Partial | Ctrl+D, a tree editor, nested folders and menus, separators, reordering, and a bookmarks bar are implemented. A bookmark can be removed from the bar without being deleted; [tests](tests/BookmarkTests.cs) cover persistence and hierarchy. Page and link drops work within the window, but link dragging cannot resolve some inline links. |
| History | Implemented | Newest-first BonBon history, Home, Back, and Forward are available. Home uses `urlHomePage` from the BonBon configuration and supports Ctrl+Shift+H. |
| Link preview | Partial | Hovering shows the destination at the bottom left. Starling reports zero-size bounds for some inline links; in those cases Halawa can resolve a link only when its enclosing block has a single link. |
| Browser and context menus | Partial | Open Data Folder, View Page Source, Open Link in New Tab, and Copy Link Address are available. Developer Tools and Inspect are missing. |
| Stylesheets | Partial | [BonBonProfile.cs](BonBonProfile.cs) defaults to Reader for new profiles and preserves existing CSS and selections. Selecting a style reloads the page. |
| Appearance | Implemented | The Appearance panel controls light, dark, or system mode, palette, interface font and size, spacing, and corners. Preferences persist and can be reset; [tests](tests/AppearanceTests.cs) cover persistence and theme settings. |
| User CSS | Partial | [BonBonTransport.cs](BonBonTransport.cs) appends `urlUserCss` to the page stylesheet. It does not style the entire browser window; the Appearance controls customize the interface separately. |

### Other content and errors

| Feature | Result | Evidence or limitation |
| --- | --- | --- |
| HTML links and typed addresses | Passed | With no Markdown alternate, a click requested an external browser and a typed address displayed escaped source. Halawa prefers a Markdown alternate when available. |
| Source files | Passed | [Tests](tests/BonBonSyntaxTests.cs) cover colored XML/OPML, JSON, JavaScript, and HTML source, handler listings, escaping, and plain-text fallback. The bundled highlighter also supports other common source languages; unknown files and listings exceeding its size or execution limits remain plain text. |
| Standalone pictures | Implemented | Recognized raster images use a centered figure. |
| Downloads | Passed | The binary fixture displayed its name, size, and a Download link. Size depends on the server supplying a content length. Halawa also has a dedicated PDF viewer. |
| Failed navigation | Partial | A live 404 kept the previous page visible and the attempted URL editable. [BonBonTransport.cs](BonBonTransport.cs) includes short text, HTML, or JSON error details when available. Halawa uses an error bar instead of a dialog. |
