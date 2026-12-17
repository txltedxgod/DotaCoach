# Dota Coach

[English](README.md) · [Українська](README.uk.md)

[![CI](https://github.com/txltedxgod/DotaCoach/actions/workflows/ci.yml/badge.svg)](https://github.com/txltedxgod/DotaCoach/actions/workflows/ci.yml)
![.NET](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)
![WPF](https://img.shields.io/badge/UI-WPF-0078D4)
![License: MIT](https://img.shields.io/badge/License-MIT-3DA639.svg)

Десктопний компаньйон для **Dota 2** на Windows (WPF), який отримує локальні HTTP-події Game State Integration (GSI) від клієнта гри та показує прозорий для кліків оверлей із ситуативними підказками предметів, таймерами об’єктів і розбором матчів.

## Ключові особливості

- **Без читання пам’яті гри** — працює виключно через офіційний локальний протокол GSI на `http://127.0.0.1:41752/dota`.
- **Ситуативні підказки** — аналізує матчапи, типи загроз, резерв на викуп і таймінги предметів для 128 героїв (`Data/catalog.json`, `Data/builds.txt`, `Data/matchups.txt`).
- **Прозорий оверлей** — Win32 HUD-картка (`Desktop.cs`, `HudPlacement.cs`), що пропускає кліки, із налаштуванням позиції, масштабу та класичною або монохромною палітрою.
- **Післяматчевий розбір** — записує локальні кадри `.jsonl` і будує інтерактивний графік HP, мани, золота, добивань і рівня (`ReviewView.cs`).
- **Двомовний інтерфейс** — англійська (`en`, за замовчуванням) та українська (`uk`) через `Loc.cs` зі збереженням у `%LOCALAPPDATA%\DotaCoach\preferences.json`, незалежно від розпізнавання мови клієнта гри (`AutoAccept.cs`).

---

## Архітектура

```mermaid
flowchart LR
    DOTA[Клієнт Dota 2] -->|HTTP POST GSI JSON| GSI[Integration.cs :41752]
    GSI --> COACH[Coach.cs & SituationalPurchase.cs]
    COACH --> HUD[Desktop.cs Прозорий HUD]
    COACH --> VOICE[VoicePolicy.cs WAV-підказки]
    GSI --> REPLAY[MatchReplay.cs .jsonl]
    REPLAY --> REVIEW[ReviewView.cs Таймлайн]
```

## Структура проєкту

```text
Coach.cs / SituationalPurchase.cs  # Рушій порад щодо предметів, загроз і викупу
Desktop.cs / HudPlacement*.cs      # Вікно налаштувань і прозорий Win32-оверлей
Integration.cs / AutoAccept.cs     # Локальний GSI HTTP-слухач і автоприйняття матчу
ReviewView.cs / MatchReview.cs     # Парсер реплеїв, графік метрик і експорт CSV
Loc.cs                             # Допоміжний модуль локалізації EN/UK
Data/                              # Каталог героїв, збірки, матчапи, іконки, WAV-голос
```

## Швидкий старт (Windows)

Потрібен [.NET 10 SDK](https://dotnet.microsoft.com/download) на Windows.

```powershell
dotnet build DotaCoach.csproj -c Release
dotnet run --project DotaCoach.csproj -c Release
```

Встановити конфігурацію Game State Integration у папку гри:

```powershell
dotnet run --project DotaCoach.csproj -c Release -- --install-gsi "C:\Program Files (x86)\Steam\steamapps\common\dota 2 beta"
```

## Перевірка та тести

```powershell
dotnet build DotaCoach.csproj -c Release
.\bin\Release\net10.0-windows\DotaCoach.exe --self-test selftest.txt
.\bin\Release\net10.0-windows\DotaCoach.exe --motion-check motion.txt
```

## Ліцензія

[MIT](Data/OpenDota-LICENSE.txt)
