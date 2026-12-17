# Dota Coach

[English](README.md) · [Українська](README.uk.md)

[![CI](https://github.com/txltedxgod/DotaCoach/actions/workflows/ci.yml/badge.svg)](https://github.com/txltedxgod/DotaCoach/actions/workflows/ci.yml)
![.NET](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)
![WPF](https://img.shields.io/badge/UI-WPF-0078D4)
![License: MIT](https://img.shields.io/badge/License-MIT-3DA639.svg)

A desktop companion for **Dota 2** on Windows (WPF) that listens to Valve's local Game State Integration (GSI) HTTP payloads and renders a click-through overlay with contextual item suggestions, matchup alerts, objective timers, and post-match timeline review.

## Highlights

- **Zero memory reading** — consumes official local GSI JSON payloads on `http://127.0.0.1:41752/dota` without touching game memory.
- **Situational coaching** — evaluates hero matchups, damage/control threats, buyback gold reserve, and item timings across 128 hero profiles (`Data/catalog.json`, `Data/builds.txt`, `Data/matchups.txt`).
- **Click-through overlay** — transparent Win32 HUD card (`Desktop.cs`, `HudPlacement.cs`) with drag/keyboard placement, scaling, and classic or monochrome palette.
- **Post-match review** — records local `.jsonl` match frames and renders an interactive HP/mana/gold/CS/level timeline (`ReviewView.cs`).
- **Bilingual UI** — English (`en`, default) and Ukrainian (`uk`) via `Loc.cs`, persisted in `%LOCALAPPDATA%\DotaCoach\preferences.json`, separate from game client auto-accept OCR (`AutoAccept.cs`).

---

## Architecture

```mermaid
flowchart LR
    DOTA[Dota 2 Client] -->|HTTP POST GSI JSON| GSI[Integration.cs :41752]
    GSI --> COACH[Coach.cs & SituationalPurchase.cs]
    COACH --> HUD[Desktop.cs Click-Through HUD]
    COACH --> VOICE[VoicePolicy.cs WAV Alerts]
    GSI --> REPLAY[MatchReplay.cs .jsonl]
    REPLAY --> REVIEW[ReviewView.cs Timeline]
```

## Project layout

```text
Coach.cs / SituationalPurchase.cs  # Matchup, threat, buyback, and item advice engine
Desktop.cs / HudPlacement*.cs      # Settings window and Win32 click-through overlay
Integration.cs / AutoAccept.cs     # Local GSI HTTP listener and ready-button gate
ReviewView.cs / MatchReview.cs     # Post-match replay parser, metrics graph, and CSV export
Loc.cs                             # EN/UK localization helper
Data/                              # Hero catalog, builds, matchups, art icons, WAV voice cues
```

## Quick start (Windows)

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download) on Windows.

```powershell
dotnet build DotaCoach.csproj -c Release
dotnet run --project DotaCoach.csproj -c Release
```

Install the Dota 2 Game State Integration config file:

```powershell
dotnet run --project DotaCoach.csproj -c Release -- --install-gsi "C:\Program Files (x86)\Steam\steamapps\common\dota 2 beta"
```

## Verification & self-tests

```powershell
dotnet build DotaCoach.csproj -c Release
.\bin\Release\net10.0-windows\DotaCoach.exe --self-test selftest.txt
.\bin\Release\net10.0-windows\DotaCoach.exe --motion-check motion.txt
```

## License

[MIT](Data/OpenDota-LICENSE.txt)
