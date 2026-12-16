using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace DotaCoach;

sealed class HudPlacementPicker : StackPanel
{
    private readonly Preferences prefs;
    private readonly Action moved, save;
    private readonly Canvas board;
    private readonly Border marker;
    private readonly TextBlock coordinates = Theme.Label("", 12, Theme.Accent);
    private HudViewport viewport;
    private HudSize card;
    private Point grabOffset;
    private bool dragging;

    public HudPlacementPicker(Preferences prefs, FrameworkElement preview, Action moved, Action save)
    {
        this.prefs = prefs;
        this.moved = moved;
        this.save = save;

        var header = new DockPanel();
        DockPanel.SetDock(coordinates, Dock.Right);
        header.Children.Add(coordinates);
        header.Children.Add(Theme.Label(Loc.T("In-game placement", "Розташування у грі"), 14, Theme.Text, true));
        Theme.Add(this, header);

        board = new Canvas
        {
            ClipToBounds = true, Focusable = true, Cursor = Cursors.Cross,
            Background = new ImageBrush(Theme.Art("field.jpg")) { Stretch = Stretch.Fill }
        };
        System.Windows.Automation.AutomationProperties.SetName(board, Loc.T("Overlay card position on game screen", "Розташування картки на ігровому екрані"));
        board.Children.Add(new Border
        {
            Background = Theme.Brush("#500D0E0D"), IsHitTestVisible = false,
            Width = 1, Height = 1
        });
        marker = new Border
        {
            BorderBrush = Theme.Accent, BorderThickness = new Thickness(4), IsHitTestVisible = false,
            Child = new Viewbox { Stretch = Stretch.Fill, Child = preview }
        };
        board.Children.Add(marker);
        var frame = new Border
        {
            BorderBrush = Theme.Edge, BorderThickness = new Thickness(1), Background = Theme.Surface,
            Child = new Viewbox { Height = 218, Stretch = Stretch.Uniform, Child = board }
        };
        board.GotKeyboardFocus += (_, _) => frame.BorderBrush = Theme.Accent;
        board.LostKeyboardFocus += (_, _) => frame.BorderBrush = Theme.Edge;
        board.MouseLeftButtonDown += StartDrag;
        board.MouseMove += Drag;
        board.MouseLeftButtonUp += (_, e) =>
        {
            if (!dragging) return;
            board.ReleaseMouseCapture();
            e.Handled = true;
        };
        board.LostMouseCapture += (_, _) =>
        {
            if (!dragging) return;
            dragging = false;
            board.Cursor = Cursors.Cross;
            save();
        };
        board.KeyDown += Nudge;
        Theme.Add(this, frame, 8);
        Theme.Add(this, Theme.Label(Loc.T("Click a spot or drag the card. Arrow keys move by 1 px, Shift + arrows by 10 px.", "Клікніть у потрібну точку або перетягніть картку. Стрілки зсувають на 1 пікс., Shift зі стрілками — на 10."), 11, Theme.Muted), 6);

        string[] corners = [
            Loc.T("Top Left", "Верх зліва"),
            Loc.T("Top Right", "Верх справа"),
            Loc.T("Bottom Left", "Низ зліва"),
            Loc.T("Bottom Right", "Низ справа")
        ];
        var shortcuts = new WrapPanel();
        for (int i = 0; i < corners.Length; i++)
        {
            int corner = i;
            var shortcut = Theme.Button(corners[i], () =>
            {
                prefs.Corner = corner;
                prefs.HudX = prefs.HudY = null;
                PositionMarker();
                moved();
                save();
            });
            shortcut.Margin = new Thickness(0, 0, 6, 5);
            shortcuts.Children.Add(shortcut);
        }
        Theme.Add(this, shortcuts, 6);
    }

    public void Update(HudViewport bounds, HudSize size)
    {
        if (viewport == bounds && card == size) return;
        viewport = bounds;
        card = size;
        board.Width = bounds.Width;
        board.Height = bounds.Height;
        var shade = (Border)board.Children[0];
        shade.Width = bounds.Width;
        shade.Height = bounds.Height;
        marker.Width = size.Width;
        marker.Height = size.Height;
        PositionMarker();
    }

    private HudCoordinates Current => HudPlacement.Resolve(viewport, card, prefs.Corner, prefs.HudX, prefs.HudY);

    private void PositionMarker()
    {
        var current = Current;
        Canvas.SetLeft(marker, current.X);
        Canvas.SetTop(marker, current.Y);
        coordinates.Text = $"{(viewport.GameWindow ? "Dota 2" : Loc.T("Screen", "Екран"))} · X {current.X} · Y {current.Y} px";
    }

    private void Move(double x, double y)
    {
        if (viewport.Width <= 0 || viewport.Height <= 0) return;
        var target = HudPlacement.Clamp(viewport, card, x, y);
        prefs.HudX = target.X / (double)viewport.Width;
        prefs.HudY = target.Y / (double)viewport.Height;
        PositionMarker();
        moved();
    }

    private void StartDrag(object sender, MouseButtonEventArgs e)
    {
        var point = e.GetPosition(board);
        var start = Current;
        var footprint = new Rect(start.X, start.Y, card.Width, card.Height);
        grabOffset = footprint.Contains(point) ? new(point.X - start.X, point.Y - start.Y)
            : new(card.Width / 2.0, card.Height / 2.0);
        board.Focus();
        dragging = board.CaptureMouse();
        board.Cursor = dragging ? Cursors.SizeAll : Cursors.Cross;
        Move(point.X - grabOffset.X, point.Y - grabOffset.Y);
        if (!dragging) save();
        e.Handled = true;
    }

    private void Drag(object sender, MouseEventArgs e)
    {
        if (!dragging || e.LeftButton != MouseButtonState.Pressed) return;
        var point = e.GetPosition(board);
        Move(point.X - grabOffset.X, point.Y - grabOffset.Y);
    }

    private void Nudge(object sender, KeyEventArgs e)
    {
        var direction = e.Key switch
        {
            Key.Left => new HudCoordinates(-1, 0),
            Key.Right => new HudCoordinates(1, 0),
            Key.Up => new HudCoordinates(0, -1),
            Key.Down => new HudCoordinates(0, 1),
            _ => default
        };
        if (direction == default) return;
        int step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
        var current = Current;
        Move(current.X + direction.X * step, current.Y + direction.Y * step);
        save();
        e.Handled = true;
    }
}
