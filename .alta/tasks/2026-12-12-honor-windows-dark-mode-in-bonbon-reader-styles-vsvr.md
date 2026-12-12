---
title: "Honor Windows dark mode in BonBon reader styles"
kind: gap
status: later
created: 2026-12-12
summary: "The Styles panel follows dark mode but the built-in Newsprint stylesheet still paints a fixed light reading surface."
---

## Why
The user's screenshot shows dark chrome above a light Newsprint page. A clean-profile smoke check confirmed Newsprint contains a fixed `#f6f2e9` background and no dark variant. The newer BonBon stylesheet reference specifies reader colors that follow system dark mode.

## What to do
Supply light and dark variants for the bundled reader styles, pass the window color preference to the generated page, and give bundled styles their display capitalization. Preserve existing user-edited CSS files. Verify a theme switch and a reader-style change.

## Where
`BonBonProfile.cs`, `BonBonTransport.cs`, `BrowserPage.cs`, `BrowserBonBon.cs`.
