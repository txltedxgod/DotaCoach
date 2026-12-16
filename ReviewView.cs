using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace DotaCoach;

sealed class ReviewView : StackPanel
{
    private static readonly string[] Metrics =
        [Loc.T("Health", "Здоров'я"), Loc.T("Mana", "Мана"), Loc.T("Gold", "Золото"), Loc.T("Last Hits", "Добивання"), Loc.T("Level", "Рівень")];
    private readonly Catalog catalog;
    private readonly MatchReview store;
    private readonly Func<string?> activePath;
    private readonly CancellationTokenSource lifetime = new();
    private readonly TextBlock notice = Theme.Label("", 12, Theme.Muted);
    private readonly TextBlock matchTitle = Theme.Label("", 22, Theme.Text, true);
    private readonly TextBlock details = Theme.Label("", 12, Theme.Muted);
    private readonly TextBlock snapshot = Theme.Label("", 14);
    private readonly TextBlock clockLabel = Theme.Label("", 13, Theme.Accent, true);
    private readonly TextBlock purchased = Theme.Label("", 13, Theme.Muted);
    private readonly TextBlock comparison = Theme.Label("", 13, Theme.Muted);
    private readonly TextBox search = new()
    {
        MinWidth = 210, MinHeight = 32, Padding = new Thickness(9, 4, 9, 4),
        VerticalContentAlignment = VerticalAlignment.Center, Background = Theme.Background,
        Foreground = Theme.Text, BorderBrush = Theme.Edge, CaretBrush = Theme.Text,
        ToolTip = Loc.T("Hero name, match ID, or note text", "Ім'я героя, ID матчу або текст нотатки")
    };
    private readonly TextBox note = new()
    {
        MaxLength = 2000, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 62,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 135, Padding = new Thickness(9, 6, 9, 6),
        Background = Theme.Background, Foreground = Theme.Text, BorderBrush = Theme.Edge, CaretBrush = Theme.Text
    };
    private readonly ComboBox mode = Combo(new[] { Loc.T("Any mode", "Будь-який режим"), "Turbo", Loc.T("Normal", "Звичайний"), Loc.T("Unknown", "Невідомий") }, 145);
    private readonly ComboBox outcome = Combo(new[] { Loc.T("Any outcome", "Будь-який результат"), Loc.T("Wins", "Перемоги"), Loc.T("Losses", "Поразки"), Loc.T("Unknown", "Невідомий") }, 155);
    private readonly ComboBox role = Combo(new[] { Loc.T("Any role", "Будь-яка роль"), Loc.T("Carry", "Кері"), Loc.T("Mid", "Мід"), Loc.T("Offlane", "Офлейн"), Loc.T("Support", "Сапорт"), Loc.T("Unknown", "Невідома") }, 135);
    private readonly ComboBox sort = Combo(new[] { Loc.T("Newest first", "Спочатку нові"), Loc.T("Oldest first", "Спочатку старі"), Loc.T("By last minute", "За останньою хвилиною"), Loc.T("By last hits", "За добиваннями") }, 175);
    private readonly ComboBox matches = Theme.Combo(Array.Empty<ReviewGame>());
    private readonly ComboBox baseline = Theme.Combo(Array.Empty<ReviewGame>());
    private readonly ComboBox metric = Combo(Metrics, 135);
    private readonly ComboBox eventType = Combo(new[] { Loc.T("All events", "Усі події"), Loc.T("Deaths", "Смерті"), Loc.T("HP loss", "Втрата HP"), Loc.T("Level", "Рівень"), Loc.T("Inventory", "Інвентар"), Loc.T("Advice", "Поради"),
        Loc.T("Spotted enemies", "Помічені вороги"), Loc.T("Farm streaks", "Серії добивань"), Loc.T("Gold", "Золото") }, 165);
    private readonly ListBox events = new() { MinHeight = 50, MaxHeight = 185, Background = Theme.Background,
        Foreground = Theme.Text, BorderBrush = Theme.Edge };
    private readonly Slider timeline = Theme.RangeSlider(Loc.T("Match time", "Час матчу"), 0, 0, 0, 1);
    private readonly ReviewGraph graph = new() { Height = 115, Margin = new Thickness(0, 7, 0, 6), Cursor = Cursors.Hand };
    private readonly StackPanel matchContent = new();
    private readonly Button favorite, favoritesOnly, bookmark, goBookmark;
    private ReviewGame[] games = [];
    private ReviewMoment[] moments = [];
    private ReviewGame? current;
    private Dictionary<string, ReviewNote> notes = new(StringComparer.Ordinal);
    private bool initializing, loaded, loading, onlyFavorites;

    public ReviewView(Catalog catalog, Func<string?> activePath)
    {
        this.catalog = catalog;
        this.activePath = activePath;
        store = new(MatchReplay.DefaultFolder);
        var filters = new StackPanel();
        var refresh = Theme.Button(Loc.T("Refresh list", "Оновити записи"), () => _ = Reload());
        favoritesOnly = Theme.Button(Loc.T("Favorites only", "Лише обране"), () =>
        {
            onlyFavorites = !onlyFavorites;
            favoritesOnly!.Content = onlyFavorites ? Loc.T("Show all", "Показати всі") : Loc.T("Favorites only", "Лише обране");
            Filter();
        });
        Theme.Add(filters, Row(Field(Loc.T("Hero, ID, or note", "Герой, ID або нотатка"), search), refresh, favoritesOnly));
        Theme.Add(filters, Row(Field(Loc.T("Mode", "Режим"), mode), Field(Loc.T("Outcome", "Результат"), outcome), Field(Loc.T("Role", "Роль"), role), Field(Loc.T("Sort", "Сортування"), sort)), 8);
        Theme.Add(filters, Field(Loc.T("Saved match", "Збережений матч"), matches), 8);
        Theme.Add(filters, notice, 7);
        Theme.Add(this, Theme.Panel(filters, new Thickness(16)));

        var header = new StackPanel();
        Theme.Add(header, matchTitle);
        Theme.Add(header, details, 4);
        favorite = Theme.Button(Loc.T("Add to favorites", "В обране"), () => ChangeNote(item => item with { Favorite = !item.Favorite }));
        Theme.Add(header, Row(favorite, Theme.Button(Loc.T("Copy ID", "Копіювати ID"), () => Try(() =>
        {
            if (current?.Id is { } id) Clipboard.SetText(id);
            else notice.Text = Loc.T("This recording has no match ID.", "У записі немає ID матчу.");
        })), Theme.Button(Loc.T("Open folder", "Папка запису"), OpenFile), Theme.Button(Loc.T("Export CSV", "Експорт CSV"), () => Export(true)),
            Theme.Button(Loc.T("Export review", "Експорт розбору"), () => Export(false))), 7);
        Theme.Add(matchContent, Theme.Panel(header, new Thickness(16)), 12);

        var charts = new StackPanel();
        Theme.Add(charts, Row(Field(Loc.T("Chart", "Графік"), metric), clockLabel));
        Theme.Add(charts, graph);
        Theme.Add(charts, timeline);
        bookmark = Theme.Button(Loc.T("Bookmark moment", "Запам'ятати момент"), () => ChangeNote(item => item with { Bookmark = Clock }));
        goBookmark = Theme.Button(Loc.T("Go to bookmark", "До позначки"), () => { if (CurrentNote.Bookmark is int at) Jump(at); });
        Theme.Add(charts, Row(Theme.Button(Loc.T("−30s", "−30 с"), () => Jump(Clock - 30)), Theme.Button(Loc.T("+30s", "+30 с"), () => Jump(Clock + 30)),
            Theme.Button("5:00", () => Jump(300)), Theme.Button("10:00", () => Jump(600)), Theme.Button("15:00", () => Jump(900)),
            bookmark, goBookmark), 6);
        Theme.Add(charts, snapshot, 9);
        Theme.Add(charts, purchased, 4);
        Theme.Add(matchContent, Theme.Panel(charts, new Thickness(16)), 10);

        var eventPanel = new StackPanel();
        Theme.Add(eventPanel, Row(Field(Loc.T("Timeline", "Хронологія"), eventType),
            Theme.Button(Loc.T("← Event", "← Епізод"), () => StepEvent(false)), Theme.Button(Loc.T("Event →", "Епізод →"), () => StepEvent(true))));
        Theme.Add(eventPanel, events, 6);
        Theme.Add(matchContent, Theme.Panel(eventPanel, new Thickness(16)), 10);

        var comparePanel = new StackPanel();
        Theme.Add(comparePanel, Field(Loc.T("Compare at this minute", "Порівняти на цій хвилині"), baseline));
        Theme.Add(comparePanel, comparison, 5);
        Theme.Add(matchContent, Theme.Panel(comparePanel, new Thickness(16)), 10);

        var notesPanel = new StackPanel();
        Theme.Add(notesPanel, Field(Loc.T("Personal note", "Особиста нотатка"), note));
        Theme.Add(notesPanel, Row(Theme.Button(Loc.T("Save note", "Зберегти нотатку"), () => ChangeNote(item => item with { Text = note.Text.Trim() })),
            Theme.Button(Loc.T("Clear bookmark", "Видалити позначку"), () => ChangeNote(item => item with { Bookmark = null }))), 6);
        Theme.Add(matchContent, Theme.Panel(notesPanel, new Thickness(16)), 10);
        Theme.Add(this, matchContent);

        search.TextChanged += (_, _) => Filter();
        foreach (var filter in new[] { mode, outcome, role, sort }) filter.SelectionChanged += (_, _) => Filter();
        matches.SelectionChanged += (_, _) => { if (!initializing) Select(matches.SelectedItem as ReviewGame); };
        eventType.SelectionChanged += (_, _) => UpdateEvents();
        events.SelectionChanged += (_, _) => { if (events.SelectedItem is ReviewMoment moment) Jump(moment.Clock); };
        timeline.LargeChange = 30;
        timeline.ValueChanged += (_, _) => { if (!initializing) ShowFrame(); };
        baseline.SelectionChanged += (_, _) => { if (!initializing) ShowComparison(); };
        metric.SelectionChanged += (_, _) => UpdateGraph();
        graph.Seek += Jump;
        System.Windows.Automation.AutomationProperties.SetName(timeline, Loc.T("Match time", "Час матчу"));
        System.Windows.Automation.AutomationProperties.SetName(events, Loc.T("Event list", "Список епізодів"));
        matchContent.Visibility = Visibility.Collapsed;
        notice.Text = Loc.T("Recordings will load when you open this section.", "Записи завантажаться під час відкриття розділу.");
    }

    public void Open() { if (!loaded) _ = Reload(); }
    public void Stop() => lifetime.Cancel();

    private async Task Reload()
    {
        if (loading || lifetime.IsCancellationRequested) return;
        loading = true;
        notice.Text = Loc.T("Reading match recordings…", "Читаю записи матчів…");
        try
        {
            string? active = activePath();
            var token = lifetime.Token;
            var result = await Task.Run(() => store.Load(catalog, active, token), token);
            if (token.IsCancellationRequested) return;
            Try(() => notes = store.ReadNotes());
            games = result.Games;
            loaded = true;
            Filter();
            if (result.Skipped > 0) notice.Text += Loc.T($" · skipped data fragments: {result.Skipped}", $" · пропущено фрагментів даних: {result.Skipped}");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { notice.Text = Loc.T("Failed to load history · ", "Не вдалося відкрити історію · ") + ex.Message; }
        finally { loading = false; }
    }

    private ReviewNote CurrentNote => current is null ? new() : notes.GetValueOrDefault(current.Key) ?? new();
    private int Clock => (int)timeline.Value;

    private void Filter()
    {
        if (!loaded) return;
        var query = search.Text.Trim();
        var filtered = games.Where(game =>
        {
            var annotation = notes.GetValueOrDefault(game.Key);
            return (!onlyFavorites || annotation?.Favorite == true)
                && (query.Length == 0 || game.HeroName.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || game.Id?.Contains(query, StringComparison.Ordinal) == true
                    || annotation?.Text.Contains(query, StringComparison.OrdinalIgnoreCase) == true)
                && (mode.SelectedIndex switch { 1 => game.Turbo == true, 2 => game.Turbo == false,
                    3 => game.Turbo is null, _ => true })
                && (outcome.SelectedIndex switch { 1 => game.Result?.Won == true, 2 => game.Result?.Won == false,
                    3 => game.Result is null, _ => true })
                && (role.SelectedIndex switch { 0 or -1 => true, 5 => game.Role == Position.Auto, _ => (int)game.Role == role.SelectedIndex });
        });
        var rows = (sort.SelectedIndex switch
        {
            1 => filtered.OrderBy(game => game.At),
            2 => filtered.OrderByDescending(game => game.End),
            3 => filtered.OrderByDescending(game => game.Frames.Last().State.LastHits),
            _ => filtered.OrderByDescending(game => game.At)
        }).ToArray();
        initializing = true;
        try
        {
            matches.ItemsSource = rows;
            matches.SelectedItem = rows.FirstOrDefault(game => game.Key == current?.Key) ?? rows.FirstOrDefault();
        }
        finally { initializing = false; }
        Select(matches.SelectedItem as ReviewGame);
        notice.Text = rows.Length > 0 ? Loc.T($"Matches · {rows.Length} of {games.Length}", $"Матчі · {rows.Length} із {games.Length}")
            : games.Length == 0 ? Loc.T("Play a match with Dota Coach running to create a recording.", "Зіграй матч із запущеним Dota Coach, щоб з'явився запис.") : Loc.T("No matches match these filters.", "За цими фільтрами матчів немає.");
    }

    private void Select(ReviewGame? game)
    {
        if (ReferenceEquals(current, game)) { UpdateNotes(false); return; }
        int start = current?.Key == game?.Key ? Clock : game?.Start ?? 0;
        var previousBaseline = (baseline.SelectedItem as ReviewGame)?.Key;
        current = game;
        matchContent.Visibility = game is null ? Visibility.Collapsed : Visibility.Visible;
        if (game is null) return;
        matchTitle.Text = game.HeroName;
        details.Text = $"{game.ResultLabel}  ·  {(game.Turbo == true ? "Turbo" : game.Turbo == false ? Loc.T("Normal", "Звичайний") : Loc.T("Unknown mode", "Режим невідомий"))}" +
            $"  ·  {game.Side ?? Loc.T("Unknown side", "Сторона невідома")}  ·  {Loc.T($"{game.Frames.Length} frames", $"{game.Frames.Length} кадрів")}  ·  {Loc.T($"{game.Paths.Length} files", $"{game.Paths.Length} файлів")}" +
            (game.Id is null ? "" : $"  ·  ID {game.Id}") +
            (game.Result is null ? "" : Loc.T($"  ·  Outcome source {game.Result.Source}", $"  ·  Джерело результату {game.Result.Source}"));
        initializing = true;
        try
        {
            timeline.Minimum = game.Start;
            timeline.Maximum = game.End;
            timeline.Value = Math.Clamp(start, game.Start, game.End);
            var alternatives = games.Where(other => other.Key != game.Key && other.Turbo == game.Turbo)
                .OrderByDescending(other => other.Hero == game.Hero).ThenByDescending(other => other.At).ToArray();
            baseline.ItemsSource = alternatives;
            baseline.SelectedItem = alternatives.FirstOrDefault(other => other.Key == previousBaseline);
        }
        finally { initializing = false; }
        moments = MatchReview.Events(game, catalog).ToArray();
        UpdateEvents();
        UpdateNotes(true);
        UpdateGraph();
        ShowFrame();
    }

    private void UpdateNotes(bool loadText)
    {
        var item = CurrentNote;
        if (loadText) note.Text = item.Text;
        favorite.Content = item.Favorite ? Loc.T("Remove favorite", "Прибрати з обраного") : Loc.T("Add to favorites", "В обране");
        goBookmark.IsEnabled = item.Bookmark.HasValue;
        goBookmark.Content = item.Bookmark is int mark ? Loc.T($"Go to {MatchReview.Time(mark)}", $"До позначки {MatchReview.Time(mark)}") : Loc.T("Go to bookmark", "До позначки");
    }

    private void ChangeNote(Func<ReviewNote, ReviewNote> change)
    {
        if (current is not { } game) return;
        Try(() =>
        {
            var updated = change(CurrentNote);
            var copy = new Dictionary<string, ReviewNote>(notes, StringComparer.Ordinal) { [game.Key] = updated };
            store.SaveNotes(copy);
            notes = copy;
            Filter();
            notice.Text += Loc.T(" · saved", " · збережено");
        });
    }

    private void UpdateEvents()
    {
        events.ItemsSource = VisibleEvents().ToArray();
    }

    private IEnumerable<ReviewMoment> VisibleEvents() => moments.Where(moment =>
        eventType.SelectedIndex <= 0 || (int)moment.Kind == eventType.SelectedIndex - 1);

    private void StepEvent(bool next)
    {
        var rows = VisibleEvents();
        var found = next ? rows.FirstOrDefault(row => row.Clock > Clock) : rows.LastOrDefault(row => row.Clock < Clock);
        if (found is null) { notice.Text = next ? Loc.T("No later events.", "Далі епізодів немає.") : Loc.T("No earlier events.", "Раніше епізодів немає."); return; }
        events.SelectedItem = found;
        events.ScrollIntoView(found);
        Jump(found.Clock);
    }

    private void Jump(int at)
    {
        if (current is { } game) timeline.Value = Math.Clamp(at, game.Start, game.End);
    }

    private void UpdateGraph()
    {
        int selected = metric.SelectedIndex;
        graph.Update(current, selected, Clock);
    }

    private void ShowFrame()
    {
        if (current is not { } game || game.AtOrBefore(Clock) is not { } frame) return;
        var state = frame.State;
        string Value(int? number) => number?.ToString() ?? "—";
        clockLabel.Text = $"{MatchReview.Time(Clock)} / {MatchReview.Time(game.End)}";
        var farm = MatchReview.FarmRate(game, Clock);
        int? lastSeen = state.Seconds;
        snapshot.Text = Loc.T(
                $"Frame {MatchReview.Time(lastSeen!.Value)}  ·  HP {Value(state.Health)}%  ·  Mana {Value(state.Mana)}%  ·  Gold {Value(state.Gold)}  ·  Last hits {Value(state.LastHits)}  ·  Level {Value(state.Level)}",
                $"Кадр {MatchReview.Time(lastSeen!.Value)}  ·  HP {Value(state.Health)}%  ·  Мана {Value(state.Mana)}%  ·  Золото {Value(state.Gold)}  ·  Добивання {Value(state.LastHits)}  ·  Рівень {Value(state.Level)}") +
            (farm.HasValue ? Loc.T($"\nFarm pace in up to 5-min window · {farm:F1}/min", $"\nТемп фарму у вікні до 5 хвилин · {farm:F1}/хв") : "") +
            (string.IsNullOrWhiteSpace(frame.Action) ? "" : $"\n{frame.Action}");
        purchased.Text = !state.InventoryKnown ? Loc.T("Inventory is unknown on this frame.", "Інвентар на цьому кадрі невідомий.")
            : state.Items is not { Length: > 0 } ? Loc.T("Inventory is empty.", "Інвентар порожній.")
            : string.Join("  ·  ", state.Items.GroupBy(item => item)
                .Select(group => MatchReview.ItemName(catalog, group.Key) + (group.Count() > 1 ? $" ×{group.Count()}" : "")));
        graph.SetClock(Clock);
        ShowComparison();
    }

    private void ShowComparison()
    {
        if (current is null || baseline.SelectedItem is not ReviewGame other)
        { comparison.Text = Loc.T("Select another recorded match in the same mode.", "Обери інший записаний матч у тому самому режимі."); return; }
        if (current.AtOrBefore(Clock)?.State is not { Seconds: int firstTime } first || other.End < Clock ||
            other.AtOrBefore(Clock)?.State is not { Seconds: int secondTime } second ||
            Clock - firstTime > 30 || Clock - secondTime > 30)
        { comparison.Text = Loc.T("One of the matches has no close frame at this minute.", "На цій хвилині для одного з матчів немає близького кадра."); return; }
        string Delta(int? left, int? right) => left - right is int difference ? difference.ToString("+0;-0;0") : "—";
        comparison.Text = Loc.T(
            $"Current match vs {other.HeroName} · frames {MatchReview.Time(firstTime)} and {MatchReview.Time(secondTime)}\nLast hits {Delta(first.LastHits, second.LastHits)}  ·  Gold {Delta(first.Gold, second.Gold)}  ·  Level {Delta(first.Level, second.Level)}",
            $"Поточний матч відносно {other.HeroName} · кадри {MatchReview.Time(firstTime)} і {MatchReview.Time(secondTime)}\nДобивання {Delta(first.LastHits, second.LastHits)}  ·  Золото {Delta(first.Gold, second.Gold)}  ·  Рівень {Delta(first.Level, second.Level)}");
    }

    private void OpenFile() => Try(() =>
    {
        if (current?.Paths.FirstOrDefault() is { } path)
        {
            var explorer = new ProcessStartInfo("explorer.exe");
            explorer.ArgumentList.Add("/select," + path);
            Process.Start(explorer);
        }
    });

    private void Export(bool csv) => Try(() =>
    {
        if (current is not { } game) return;
        var dialog = new SaveFileDialog { Filter = csv ? Loc.T("CSV table|*.csv", "Таблиця CSV|*.csv") : Loc.T("Text report|*.txt", "Текстовий звіт|*.txt"),
            FileName = $"DotaCoach-{game.Id ?? game.At.ToString("yyyyMMdd-HHmmss")}" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        string output = csv ? MatchReview.Csv(game) : $"{game}\n{details.Text}\n\n" +
            string.Join(Environment.NewLine, moments.Select(moment => moment.ToString())) +
            (CurrentNote.Text.Length > 0 ? Loc.T($"\n\nNote\n{CurrentNote.Text}", $"\n\nНотатка\n{CurrentNote.Text}") : "");
        File.WriteAllText(dialog.FileName, output, new UTF8Encoding(true));
        notice.Text = Loc.T("File saved.", "Файл збережено.");
    });

    private void Try(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or
            System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException)
        { notice.Text = Loc.T("Action failed · ", "Не вдалося виконати дію · ") + ex.Message; }
    }

    private static ComboBox Combo(object items, double minWidth)
    {
        var box = Theme.Combo(items, 0);
        box.MinWidth = minWidth;
        return box;
    }

    private static WrapPanel Row(params FrameworkElement[] controls)
    {
        var row = new WrapPanel();
        foreach (var control in controls)
        {
            control.Margin = new Thickness(0, 0, 6, 4);
            control.VerticalAlignment = VerticalAlignment.Bottom;
            row.Children.Add(control);
        }
        return row;
    }

    private static StackPanel Field(string title, FrameworkElement control)
    {
        System.Windows.Automation.AutomationProperties.SetName(control, title);
        var stack = new StackPanel();
        Theme.Add(stack, Theme.Label(title, 12, Theme.Muted, true));
        Theme.Add(stack, control, 4);
        return stack;
    }
}

sealed class ReviewGraph : FrameworkElement
{
    private ReviewGame? game;
    private (int Clock, int? Value)[] samples = [];
    private int position, maximum;
    private bool percent;
    public event Action<int>? Seek;

    public void Update(ReviewGame? selected, int metric, int clock)
    {
        game = selected;
        percent = metric is 0 or 1;
        samples = selected?.Frames.Select(frame =>
        {
            var s = frame.State;
            return (s.Seconds!.Value, metric switch { 1 => s.Mana, 2 => s.Gold, 3 => s.LastHits, 4 => s.Level, _ => s.Health });
        }).ToArray() ?? [];
        maximum = percent ? 100 : Math.Max(1, samples.Select(sample => sample.Value).Max() ?? 1);
        SetClock(clock);
    }

    public void SetClock(int clock)
    {
        position = clock;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var bounds = new Rect(RenderSize);
        dc.DrawRoundedRectangle(Theme.Background, new Pen(Theme.Edge, 1), bounds, 9, 9);
        if (game is null || ActualWidth < 70 || ActualHeight < 28) return;
        double plotWidth = ActualWidth - 57;
        double plotHeight = ActualHeight - 22;
        Point Plot(int clock, int value) => new(45 + plotWidth * (clock - game.Start) / Math.Max(1, game.End - game.Start),
            11 + plotHeight * (1 - Math.Clamp(value, 0, maximum) / (double)maximum));
        var gridPen = new Pen(Theme.Edge, 1);
        var line = new Pen(Theme.Accent, 2);
        foreach (int value in new[] { 0, maximum / 2, maximum }.Distinct())
        {
            var start = Plot(game.Start, value);
            dc.DrawLine(gridPen, start, new Point(start.X + plotWidth, start.Y));
            var label = new FormattedText(value + (percent ? "%" : ""), System.Globalization.CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, new Typeface("Segoe UI"), 10, Theme.Muted, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(label, new Point(6, start.Y - 6));
        }
        Point? previous = null;
        int previousClock = 0;
        foreach (var sample in samples)
        {
            if (sample.Value is not int value) { previous = null; continue; }
            var point = Plot(sample.Clock, value);
            if (previous is Point last && sample.Clock - previousClock <= 45) dc.DrawLine(line, last, point);
            else dc.DrawEllipse(Theme.Accent, null, point, 1.6, 1.6);
            previous = point;
            previousClock = sample.Clock;
        }
        dc.DrawLine(new Pen(Theme.Active, 1), Plot(position, 0), Plot(position, maximum));
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (game is null || ActualWidth <= 57) return;
        double portion = Math.Clamp((e.GetPosition(this).X - 45) / (ActualWidth - 57), 0, 1);
        Seek?.Invoke(game.Start + (int)Math.Round(portion * (game.End - game.Start)));
        e.Handled = true;
    }
}

