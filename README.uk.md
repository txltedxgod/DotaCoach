# Dota Coach

[English](README.md) · [Українська](README.uk.md)

Десктопний компаньйон для Dota 2 на Windows (WPF), який приймає локальні HTTP-події Game State Integration (GSI) і відображає прозорий для кліків оверлей із контекстними підказками предметів, нотатками щодо матчапів, таймерами та післяматчевим розбором.

## Основні можливості

- **Локальний GSI-приймач (`Integration.cs`)**: Слухає `http://127.0.0.1:41752/dota` для отримання стану матчу через офіційний протокол Game State Integration без читання пам'яті гри.
- **Контекстні підказки (`Coach.cs`, `SituationalPurchase.cs`)**: Аналізує матчапи, типи загроз, стан викупу та таймінги предметів для рекомендації збірок і захисних дій.
- **Прозорий HUD (`Desktop.cs`, `HudPlacement.cs`, `HudPlacementPicker.cs`)**: Win32-оверлей, що пропускає кліки, з налаштуванням позиції, масштабу та класичною або монохромною палітрою.
- **Розбір матчів (`MatchReview.cs`, `ReviewView.cs`)**: Завантажує записані матчі для перегляду таймлайну, показників здоров'я, мани, золота, добивань і журналу рішень.
- **Локалізація (`Loc.cs`)**: Інтерфейс підтримує англійську (`en`, за замовчуванням) та українську (`uk`) мови зі збереженням у `%LOCALAPPDATA%\DotaCoach\preferences.json`, окремо від розпізнавання мови самої гри (`AutoAccept.cs`).

## Швидкий запуск (Windows)

Потрібен [.NET 10 SDK](https://dotnet.microsoft.com/download) на Windows.

```powershell
dotnet build -c Release
dotnet run -c Release
```

Щоб встановити конфігурацію Game State Integration у папку гри:

```powershell
dotnet run -c Release -- --install-gsi "C:\Program Files (x86)\Steam\steamapps\common\dota 2 beta"
```

## Перевірка та тести

```powershell
dotnet run -c Release -- --self-test self_test.txt
dotnet run -c Release -- --motion-check motion_check.txt
dotnet run -c Release -- --hud-check hud_check.txt
```
