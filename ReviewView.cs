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
    private static readonly string[] Metrics = ["Здоровье", "Мана", "Золото", "Добивания", "Уровень"];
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
        ToolTip = "Имя героя, ID матча или текст заметки"
    };
    private readonly TextBox note = new()
    {
        MaxLength = 2000, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 62,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 135, Padding = new Thickness(9, 6, 9, 6),
        Background = Theme.Background, Foreground = Theme.Text, BorderBrush = Theme.Edge, CaretBrush = Theme.Text
    };
    private readonly ComboBox mode = Theme.Combo(new[] { "Любой режим", "Turbo", "Обычный", "Неизвестный" }, 0);
    private readonly ComboBox outcome = Theme.Combo(new[] { "Любой исход", "Победы", "Поражения", "Неизвестный" }, 0);
    private readonly ComboBox role = Theme.Combo(new[] { "Любая роль", "Керри", "Мид", "Оффлейн", "Саппорт", "Неизвестная" }, 0);
    private readonly ComboBox sort = Theme.Combo(new[] { "Сначала новые", "Сначала старые", "По последней минуте", "По добиваниям" }, 0);
    private readonly ComboBox matches = Theme.Combo(Array.Empty<ReviewGame>());
    private readonly ComboBox baseline = Theme.Combo(Array.Empty<ReviewGame>());
    private readonly ComboBox metric = Theme.Combo(Metrics, 0);
    private readonly ComboBox eventType = Theme.Combo(new[] { "Все события", "Смерти", "Потеря HP", "Уровень", "Инвентарь", "Советы",
        "Замеченные враги", "Серии добиваний", "Золото" }, 0);
    private readonly ListBox events = new() { MinHeight = 50, MaxHeight = 185, Background = Theme.Background,
        Foreground = Theme.Text, BorderBrush = Theme.Edge };
    private readonly Slider timeline = Theme.RangeSlider("Время матча", 0, 0, 0, 1);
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
        var refresh = Theme.Button("Обновить записи", () => _ = Reload());
        favoritesOnly = Theme.Button("Только избранное", () =>
        {
            onlyFavorites = !onlyFavorites;
            favoritesOnly!.Content = onlyFavorites ? "Показать все" : "Только избранное";
            Filter();
        });
        Theme.Add(filters, Row(Field("Герой, ID или заметка", search), refresh, favoritesOnly));
        Theme.Add(filters, Row(Field("Режим", mode), Field("Исход", outcome), Field("Роль", role), Field("Сортировка", sort)), 8);
        Theme.Add(filters, Field("Сохранённый матч", matches), 8);
        Theme.Add(filters, notice, 7);
        Theme.Add(this, Theme.Panel(filters, new Thickness(16)));

        var header = new StackPanel();
        Theme.Add(header, matchTitle);
        Theme.Add(header, details, 4);
        favorite = Theme.Button("В избранное", () => ChangeNote(item => item with { Favorite = !item.Favorite }));
        Theme.Add(header, Row(favorite, Theme.Button("Копировать ID", () => Try(() =>
        {
            if (current?.Id is { } id) Clipboard.SetText(id);
            else notice.Text = "В записи нет ID матча.";
        })), Theme.Button("Папка записи", OpenFile), Theme.Button("Выгрузить CSV", () => Export(true)),
            Theme.Button("Выгрузить разбор", () => Export(false))), 7);
        Theme.Add(matchContent, Theme.Panel(header, new Thickness(16)), 12);

        var charts = new StackPanel();
        Theme.Add(charts, Row(Field("График", metric), clockLabel));
        Theme.Add(charts, graph);
        Theme.Add(charts, timeline);
        bookmark = Theme.Button("Запомнить момент", () => ChangeNote(item => item with { Bookmark = Clock }));
        goBookmark = Theme.Button("К отметке", () => { if (CurrentNote.Bookmark is int at) Jump(at); });
        Theme.Add(charts, Row(Theme.Button("−30 с", () => Jump(Clock - 30)), Theme.Button("+30 с", () => Jump(Clock + 30)),
            Theme.Button("5:00", () => Jump(300)), Theme.Button("10:00", () => Jump(600)), Theme.Button("15:00", () => Jump(900)),
            bookmark, goBookmark), 6);
        Theme.Add(charts, snapshot, 9);
        Theme.Add(charts, purchased, 4);
        Theme.Add(matchContent, Theme.Panel(charts, new Thickness(16)), 10);

        var eventPanel = new StackPanel();
        Theme.Add(eventPanel, Row(Field("Хронология", eventType),
            Theme.Button("← Эпизод", () => StepEvent(false)), Theme.Button("Эпизод →", () => StepEvent(true))));
        Theme.Add(eventPanel, events, 6);
        Theme.Add(matchContent, Theme.Panel(eventPanel, new Thickness(16)), 10);

        var comparePanel = new StackPanel();
        Theme.Add(comparePanel, Field("Сравнить на этой минуте", baseline));
        Theme.Add(comparePanel, comparison, 5);
        Theme.Add(matchContent, Theme.Panel(comparePanel, new Thickness(16)), 10);

        var notesPanel = new StackPanel();
        Theme.Add(notesPanel, Field("Личная заметка", note));
        Theme.Add(notesPanel, Row(Theme.Button("Сохранить заметку", () => ChangeNote(item => item with { Text = note.Text.Trim() })),
            Theme.Button("Удалить отметку", () => ChangeNote(item => item with { Bookmark = null }))), 6);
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
        System.Windows.Automation.AutomationProperties.SetName(timeline, "Время матча");
        System.Windows.Automation.AutomationProperties.SetName(events, "Список эпизодов");
        matchContent.Visibility = Visibility.Collapsed;
        notice.Text = "Загружаю записи при открытии раздела.";
    }

    public void Open() { if (!loaded) _ = Reload(); }
    public void Stop() => lifetime.Cancel();

    private async Task Reload()
    {
        if (loading || lifetime.IsCancellationRequested) return;
        loading = true;
        notice.Text = "Читаю записи матчей…";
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
            if (result.Skipped > 0) notice.Text += $" · пропущено фрагментов данных: {result.Skipped}";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { notice.Text = "Не удалось открыть историю · " + ex.Message; }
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
        notice.Text = rows.Length > 0 ? $"Матчи · {rows.Length} из {games.Length}"
            : games.Length == 0 ? "Сыграй матч с запущенным Dota Coach, чтобы появилась запись." : "По этим фильтрам матчей нет.";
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
        details.Text = $"{game.ResultLabel}  ·  {(game.Turbo == true ? "Turbo" : game.Turbo == false ? "Обычный" : "Режим неизвестен")}" +
            $"  ·  {game.Side ?? "Сторона неизвестна"}  ·  {game.Frames.Length} кадров  ·  {game.Paths.Length} файлов" +
            (game.Id is null ? "" : $"  ·  ID {game.Id}") +
            (game.Result is null ? "" : $"  ·  Источник исхода {game.Result.Source}");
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
        favorite.Content = item.Favorite ? "Убрать из избранного" : "В избранное";
        goBookmark.IsEnabled = item.Bookmark.HasValue;
        goBookmark.Content = item.Bookmark is int mark ? $"К отметке {MatchReview.Time(mark)}" : "К отметке";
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
            notice.Text += " · сохранено";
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
        if (found is null) { notice.Text = next ? "Дальше эпизодов нет." : "Раньше эпизодов нет."; return; }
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
        snapshot.Text = $"Кадр {MatchReview.Time(lastSeen!.Value)}  ·  HP {Value(state.Health)}%  ·  Мана {Value(state.Mana)}%" +
            $"  ·  Золото {Value(state.Gold)}  ·  Добивания {Value(state.LastHits)}  ·  Уровень {Value(state.Level)}" +
            (farm.HasValue ? $"\nТемп фарма в окне до 5 минут · {farm:F1}/мин" : "") +
            (string.IsNullOrWhiteSpace(frame.Action) ? "" : $"\n{frame.Action}");
        purchased.Text = !state.InventoryKnown ? "Инвентарь на этом кадре неизвестен."
            : state.Items is not { Length: > 0 } ? "Инвентарь пуст."
            : string.Join("  ·  ", state.Items.GroupBy(item => item)
                .Select(group => MatchReview.ItemName(catalog, group.Key) + (group.Count() > 1 ? $" ×{group.Count()}" : "")));
        graph.SetClock(Clock);
        ShowComparison();
    }

    private void ShowComparison()
    {
        if (current is null || baseline.SelectedItem is not ReviewGame other)
        { comparison.Text = "Выбери другой записанный матч в том же режиме."; return; }
        if (current.AtOrBefore(Clock)?.State is not { Seconds: int firstTime } first || other.End < Clock ||
            other.AtOrBefore(Clock)?.State is not { Seconds: int secondTime } second ||
            Clock - firstTime > 30 || Clock - secondTime > 30)
        { comparison.Text = "На этой минуте для одного из матчей нет близкого кадра."; return; }
        string Delta(int? left, int? right) => left - right is int difference ? difference.ToString("+0;-0;0") : "—";
        comparison.Text = $"Текущий матч относительно {other.HeroName} · кадры {MatchReview.Time(firstTime)} и {MatchReview.Time(secondTime)}" +
            $"\nДобивания {Delta(first.LastHits, second.LastHits)}  ·  Золото {Delta(first.Gold, second.Gold)}  ·  Уровень {Delta(first.Level, second.Level)}";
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
        var dialog = new SaveFileDialog { Filter = csv ? "Таблица CSV|*.csv" : "Текстовый отчёт|*.txt",
            FileName = $"DotaCoach-{game.Id ?? game.At.ToString("yyyyMMdd-HHmmss")}" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        string output = csv ? MatchReview.Csv(game) : $"{game}\n{details.Text}\n\n" +
            string.Join(Environment.NewLine, moments.Select(moment => moment.ToString())) +
            (CurrentNote.Text.Length > 0 ? $"\n\nЗаметка\n{CurrentNote.Text}" : "");
        File.WriteAllText(dialog.FileName, output, new UTF8Encoding(true));
        notice.Text = "Файл сохранён.";
    });

    private void Try(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or
            System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException)
        { notice.Text = "Не удалось выполнить действие · " + ex.Message; }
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

