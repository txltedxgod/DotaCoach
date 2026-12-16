# Dota Coach

[English](README.md) · [Українська](README.uk.md)

A Windows WPF companion for Dota 2 that listens to local Game State Integration (GSI) HTTP payloads and renders a click-through overlay with contextual item suggestions, hero matchup notes, timers, and post-match replay review.

## What it does

- **Local GSI receiver (`Integration.cs`)**: Listens on `http://127.0.0.1:41752/dota` for Dota 2 Game State Integration updates without reading game memory.
- **Contextual coaching (`Coach.cs`, `SituationalPurchase.cs`)**: Evaluates hero matchups, threat types, buyback state, and item timings to suggest purchases and defensive actions.
- **Click-through HUD (`Desktop.cs`, `HudPlacement.cs`, `HudPlacementPicker.cs`)**: Transparent Win32 click-through overlay card with interactive screen placement, scaling, and classic or monochrome palette.
- **Match review (`MatchReview.cs`, `ReviewView.cs`)**: Loads recorded match logs to inspect timelines, HP/mana/gold/CS metrics, and decision outcomes.
- **Localization (`Loc.cs`)**: Supports English (`en`, default) and Ukrainian (`uk`) interface languages persisted in `%LOCALAPPDATA%\DotaCoach\preferences.json`, separate from external Dota 2 game language detection (`AutoAccept.cs`).

## Quick start (Windows)

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download) on Windows.

```powershell
dotnet build -c Release
dotnet run -c Release
```

To install the Dota 2 Game State Integration config file directly:

```powershell
dotnet run -c Release -- --install-gsi "C:\Program Files (x86)\Steam\steamapps\common\dota 2 beta"
```

## Verification & self-tests

```powershell
dotnet run -c Release -- --self-test self_test.txt
dotnet run -c Release -- --motion-check motion_check.txt
dotnet run -c Release -- --hud-check hud_check.txt
```
