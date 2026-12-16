using System.Windows.Media.Animation;
using System.Windows.Controls.Primitives;
using System.Buffers.Binary;
using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace DotaCoach;

sealed class SoftButton : Button
{
    private Border? highlight;
    private ScaleTransform? scale;
    public bool IsMapTarget { get; init; }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        highlight = GetTemplateChild("Highlight") as Border;
        if (GetTemplateChild("Face") is Grid face)
        {
            scale = new ScaleTransform();
            face.RenderTransform = scale;
            face.RenderTransformOrigin = new Point(.5, .5);
        }
        UpdateFeedback(false);
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == IsPressedProperty || e.Property == IsMouseOverProperty ||
            e.Property == IsKeyboardFocusedProperty || e.Property == IsEnabledProperty)
            UpdateFeedback(IsLoaded && Theme.MotionEnabled);
    }

    private void UpdateFeedback(bool animate)
    {
        if (highlight is null || scale is null) return;
        double tint = !IsEnabled ? 0 : IsPressed ? .19 : IsMouseOver || IsKeyboardFocused ? .09 : 0;
        double size = IsEnabled && IsPressed && !IsMapTarget ? .96 : 1;
        int duration = IsPressed ? 65 : 145;
        Set(highlight, OpacityProperty, tint);
        Set(scale, ScaleTransform.ScaleXProperty, size);
        Set(scale, ScaleTransform.ScaleYProperty, size);

        void Set(IAnimatable target, DependencyProperty property, double value)
        {
            var obj = (DependencyObject)target;
            double current = (double)obj.GetValue(property);
            target.BeginAnimation(property, null);
            obj.SetValue(property, value);
            if (animate && Math.Abs(current - value) > .0001)
                target.BeginAnimation(property, new DoubleAnimation(current, value, TimeSpan.FromMilliseconds(duration))
                {
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
                    FillBehavior = FillBehavior.Stop
                });
        }
    }
}

static partial class Theme
{
    private static class Palette
    {
        internal static readonly Dictionary<string, (SolidColorBrush Brush, ColorSlot Slot)> Brushes = new(StringComparer.Ordinal);
        internal static bool Monochrome;
    }

    private sealed class ColorSlot(Color color) : System.ComponentModel.INotifyPropertyChanged
    {
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
        public Color Value { get; private set; } = color;

        public void Update(Color next)
        {
            if (Value == next) return;
            Value = next;
            PropertyChanged?.Invoke(this, new(nameof(Value)));
        }
    }
    public static readonly Brush Background = Brush("#10151C");
    public static readonly Brush Surface = Brush("#1D2633");
    public static readonly Brush Edge = Brush("#344153");
    public static readonly Brush Text = Brush("#EEF1F7");
    public static readonly Brush Muted = Brush("#A9B6C7");
    public static readonly Brush Accent = Brush("#F6AA79");
    public static readonly Brush Active = Brush("#92D8C1");


    public static bool MotionEnabled { get; set; } = true;

    public static void ApplyPalette(bool monochrome)
    {
        Palette.Monochrome = monochrome;
        foreach (var (hex, entry) in Palette.Brushes)
            entry.Slot.Update(PaletteColor(hex, monochrome));
    }

    private static Color PaletteColor(string hex, bool monochrome)
    {
        var original = (Color)ColorConverter.ConvertFromString(hex);
        if (!monochrome) return original;
        byte gray = hex switch
        {
            "#10151C" => 19,
            "#161D27" => 27,
            "#1D2633" => 34,
            "#344153" => 79,
            "#EEF1F7" => 244,
            "#A9B6C7" => 190,
            "#F6AA79" or "#F8C7A7" => 236,
            "#92D8C1" => 202,
            _ => (byte)Math.Round(original.R * .2126 + original.G * .7152 + original.B * .0722)
        };
        return Color.FromArgb(original.A, gray, gray, gray);
    }

    private static ControlTemplate ReadTemplate(string markup)
    {
        // Dynamic resources keep controls that already exist in sync with the live palette.
        var colors = System.Text.RegularExpressions.Regex.Matches(markup, "\"(#[A-F0-9]{6})\"")
            .Select(match => match.Groups[1].Value).Distinct().ToArray();
        foreach (var hex in colors)
            markup = markup.Replace($"\"{hex}\"", $"\"{{DynamicResource CoachColor{hex[1..]}}}\"");
        var template = (ControlTemplate)XamlReader.Parse(markup);
        foreach (var hex in colors)
            template.Resources[$"CoachColor{hex[1..]}"] = Brush(hex);
        return template;
    }

    public static BitmapSource? Art(string file)
    {
        using var stream = typeof(Theme).Assembly.GetManifestResourceStream("DotaCoach.Data.Art." + file);
        if (stream is null) return null;
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    public static Brush Brush(string value)
    {
        if (!Palette.Brushes.TryGetValue(value, out var entry))
        {
            var slot = new ColorSlot(PaletteColor(value, Palette.Monochrome));
            var brush = new SolidColorBrush(slot.Value);
            System.Windows.Data.BindingOperations.SetBinding(brush, SolidColorBrush.ColorProperty,
                new System.Windows.Data.Binding(nameof(ColorSlot.Value)) { Source = slot });
            entry = (brush, slot);
            Palette.Brushes.Add(value, entry);
        }
        return entry.Brush;
    }

    public static TextBlock Label(string value, double size = 14, Brush? brush = null, bool bold = false) => new()
    {
        Text = value, FontSize = size, Foreground = brush ?? Text, TextWrapping = TextWrapping.Wrap,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, LineHeight = size * 1.32
    };

    private static readonly ControlTemplate ButtonFace = ReadTemplate("""
        <ControlTemplate TargetType="Button" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <Grid Background="Transparent">
            <Grid x:Name="Face">
              <Border CornerRadius="7" Background="{TemplateBinding Background}"
                BorderThickness="{TemplateBinding BorderThickness}" BorderBrush="{TemplateBinding BorderBrush}"/>
              <Border x:Name="Highlight" CornerRadius="7" Background="White" Opacity="0" IsHitTestVisible="False"/>
              <ContentPresenter x:Name="ButtonContent" Margin="{TemplateBinding Padding}" HorizontalAlignment="Center" VerticalAlignment="Center"/>
              <Border x:Name="FocusRing" CornerRadius="7" BorderThickness="2" BorderBrush="#F8C7A7"
                Visibility="Collapsed" IsHitTestVisible="False"/>
            </Grid>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property="IsKeyboardFocused" Value="True">
              <Setter TargetName="FocusRing" Property="Visibility" Value="Visible"/>
            </Trigger>
            <Trigger Property="IsEnabled" Value="False">
              <Setter TargetName="Face" Property="Opacity" Value=".42"/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);

    public static Style DisclosureStyle()
    {
        var style = new Style(typeof(Expander));
        style.Setters.Add(new Setter(Control.TemplateProperty, ReadTemplate("""
            <ControlTemplate TargetType="Expander" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
              xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <StackPanel>
                <ToggleButton IsChecked="{Binding IsExpanded, RelativeSource={RelativeSource TemplatedParent}, Mode=TwoWay}"
                  Content="{TemplateBinding Header}" Foreground="{TemplateBinding Foreground}" Cursor="Hand">
                  <ToggleButton.Template>
                    <ControlTemplate TargetType="ToggleButton">
                      <Border x:Name="Frame" Padding="8,7" BorderThickness="1" BorderBrush="Transparent" Background="Transparent" CornerRadius="6">
                        <DockPanel>
                          <Path x:Name="Arrow" Data="M 0,0 L 4,4 L 0,8" Stroke="{TemplateBinding Foreground}" StrokeThickness="1.5"
                            VerticalAlignment="Center" Margin="3,0,13,0" RenderTransformOrigin=".5,.5"/>
                          <ContentPresenter VerticalAlignment="Center"/>
                        </DockPanel>
                      </Border>
                      <ControlTemplate.Triggers>
                        <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Frame" Property="Background" Value="#2E3040"/></Trigger>
                        <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Frame" Property="BorderBrush" Value="#F6AA79"/></Trigger>
                        <Trigger Property="IsChecked" Value="True">
                          <Setter TargetName="Arrow" Property="RenderTransform"><Setter.Value><RotateTransform Angle="90"/></Setter.Value></Setter>
                        </Trigger>
                      </ControlTemplate.Triggers>
                    </ControlTemplate>
                  </ToggleButton.Template>
                </ToggleButton>
                <ContentPresenter x:Name="Body" Visibility="Collapsed"/>
              </StackPanel>
              <ControlTemplate.Triggers>
                <Trigger Property="IsExpanded" Value="True"><Setter TargetName="Body" Property="Visibility" Value="Visible"/></Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate>
            """)));
        return style;
    }

    public static Button Button(string text, Action onClick, bool primary = false)
    {
        var button = new SoftButton
        {
            Content = text, IsMapTarget = text.Length == 0,
            Foreground = primary ? Background : Text, Background = primary ? Accent : Surface,
            BorderBrush = primary ? Accent : Edge, BorderThickness = new Thickness(1),
            Padding = text.Length == 0 ? new Thickness(0) : new Thickness(12, 7, 12, 7),
            FontSize = 13, MinHeight = 36, Cursor = Cursors.Hand,
            FontWeight = FontWeights.SemiBold, Template = ButtonFace
        };
        button.Click += (_, _) => onClick();
        return button;
    }

    public static readonly ControlTemplate CheckFace = ReadTemplate("""
        <ControlTemplate TargetType="CheckBox" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
          xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <Border x:Name="Plate" Background="#22282C" BorderBrush="#344153" BorderThickness="1"
            CornerRadius="7" Padding="10,7" SnapsToDevicePixels="True">
            <Grid>
              <Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
              <Grid Width="30" Height="18" VerticalAlignment="Center" Margin="0,0,9,0">
                <Border x:Name="Track" Background="#3A444A" BorderBrush="#627078" BorderThickness="1" CornerRadius="9"/>
                <Ellipse x:Name="Knob" Fill="#D0DBDB" Width="10" Height="10" HorizontalAlignment="Left" Margin="4,0,4,0"/>
              </Grid>
              <ContentPresenter Grid.Column="1" VerticalAlignment="Center" RecognizesAccessKey="True"/>
            </Grid>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property="IsChecked" Value="True">
              <Setter TargetName="Track" Property="Background" Value="#8FBDAD"/>
              <Setter TargetName="Track" Property="BorderBrush" Value="#8FBDAD"/>
              <Setter TargetName="Knob" Property="Fill" Value="#1B2827"/>
              <Setter TargetName="Knob" Property="HorizontalAlignment" Value="Right"/>
            </Trigger>
            <Trigger Property="IsMouseOver" Value="True">
              <Setter TargetName="Plate" Property="Background" Value="#303A3D"/>
            </Trigger>
            <Trigger Property="IsKeyboardFocused" Value="True">
              <Setter TargetName="Plate" Property="BorderBrush" Value="#F6AA79"/>
            </Trigger>
            <Trigger Property="IsEnabled" Value="False">
              <Setter TargetName="Plate" Property="Opacity" Value=".44"/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);

    public static Style TextFieldStyle()
    {
        var style = new Style(typeof(TextBox));
        style.Setters.Add(new Setter(Control.TemplateProperty, ReadTemplate("""
            <ControlTemplate TargetType="TextBox" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Border x:Name="Frame" CornerRadius="7" Background="{TemplateBinding Background}"
                BorderThickness="{TemplateBinding BorderThickness}" BorderBrush="{TemplateBinding BorderBrush}">
                <ScrollViewer x:Name="PART_ContentHost" Focusable="False"
                    VerticalAlignment="{TemplateBinding VerticalContentAlignment}"/>
              </Border>
              <ControlTemplate.Triggers>
                <Trigger Property="IsKeyboardFocusWithin" Value="True">
                  <Setter TargetName="Frame" Property="BorderBrush" Value="#F8C7A7"/>
                </Trigger>
                <Trigger Property="IsEnabled" Value="False">
                  <Setter TargetName="Frame" Property="Opacity" Value=".46"/>
                </Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate>
            """)));
        return style;
    }

    public static Style ScrollBarStyle()
    {
        var style = new Style(typeof(ScrollBar));
        var vertical = new Trigger { Property = ScrollBar.OrientationProperty, Value = Orientation.Vertical };
        vertical.Setters.Add(new Setter(FrameworkElement.WidthProperty, 11d));
        vertical.Setters.Add(new Setter(Control.TemplateProperty, ReadTemplate("""
            <ControlTemplate TargetType="ScrollBar" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Grid Background="#10151C">
                <Track x:Name="PART_Track" IsDirectionReversed="True" Orientation="Vertical">
                  <Track.DecreaseRepeatButton>
                    <RepeatButton Command="{x:Static ScrollBar.PageUpCommand}" Focusable="False">
                      <RepeatButton.Template><ControlTemplate TargetType="RepeatButton"><Border Background="Transparent"/></ControlTemplate></RepeatButton.Template>
                    </RepeatButton>
                  </Track.DecreaseRepeatButton>
                  <Track.Thumb>
                    <Thumb MinHeight="24" Margin="3,0,2,0">
                      <Thumb.Template>
                        <ControlTemplate TargetType="Thumb">
                          <Border Background="Transparent"><Border x:Name="Grip" Background="#627078" Margin="2,1" CornerRadius="3"/></Border>
                          <ControlTemplate.Triggers>
                            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Grip" Property="Background" Value="#92D8C1"/></Trigger>
                          </ControlTemplate.Triggers>
                        </ControlTemplate>
                      </Thumb.Template>
                    </Thumb>
                  </Track.Thumb>
                  <Track.IncreaseRepeatButton>
                    <RepeatButton Command="{x:Static ScrollBar.PageDownCommand}" Focusable="False">
                      <RepeatButton.Template><ControlTemplate TargetType="RepeatButton"><Border Background="Transparent"/></ControlTemplate></RepeatButton.Template>
                    </RepeatButton>
                  </Track.IncreaseRepeatButton>
                </Track>
              </Grid>
            </ControlTemplate>
            """)));
        style.Triggers.Add(vertical);
        return style;
    }

    public static TextBlock Feedback(Brush? color = null)
    {
        var label = Label("", 12, color ?? Muted);
        var style = new Style(typeof(TextBlock));
        var empty = new Trigger { Property = TextBlock.TextProperty, Value = "" };
        empty.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Collapsed));
        style.Triggers.Add(empty);
        label.Style = style;
        return label;
    }

    public static Border Panel(UIElement content, Thickness padding) => new()
    {
        Padding = padding, Background = Surface, BorderBrush = Edge, BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(13), Child = content
    };

    public static ComboBox Combo(object items, int index = -1)
    {
        var box = new ComboBox
        {
            ItemsSource = (System.Collections.IEnumerable)items, SelectedIndex = index,
            MinHeight = 34, FontSize = 13, Foreground = Text, Background = Background,
            BorderBrush = Edge, MaxDropDownHeight = 250, IsTextSearchEnabled = true
        };
        box.Template = ReadTemplate("""
            <ControlTemplate TargetType="ComboBox" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Grid>
                <ToggleButton IsChecked="{Binding IsDropDownOpen, RelativeSource={RelativeSource TemplatedParent}, Mode=TwoWay}"
                    Focusable="False" ClickMode="Press">
                  <ToggleButton.Template>
                    <ControlTemplate TargetType="ToggleButton">
                      <Border x:Name="Frame" Background="#171817" BorderBrush="#4B4C44" BorderThickness="1" CornerRadius="9">
                        <Path Data="M 0 0 L 4 4 L 8 0" Stroke="#D1C4A5" StrokeThickness="1.3"
                            HorizontalAlignment="Right" VerticalAlignment="Center" Margin="0,0,11,0"/>
                      </Border>
                      <ControlTemplate.Triggers>
                        <Trigger Property="IsMouseOver" Value="True">
                          <Setter TargetName="Frame" Property="BorderBrush" Value="#D1C4A5"/>
                        </Trigger>
                      </ControlTemplate.Triggers>
                    </ControlTemplate>
                  </ToggleButton.Template>
                </ToggleButton>
                <ContentPresenter Margin="13,0,28,0" VerticalAlignment="Center" IsHitTestVisible="False"
                    Content="{TemplateBinding SelectionBoxItem}" ContentTemplate="{TemplateBinding SelectionBoxItemTemplate}"/>
                <Border x:Name="ComboFocus" BorderBrush="#F8C7A7" BorderThickness="1" CornerRadius="9"
                    Visibility="Collapsed" IsHitTestVisible="False"/>
                <Popup x:Name="PART_Popup" Placement="Bottom" AllowsTransparency="True" Focusable="False"
                    IsOpen="{TemplateBinding IsDropDownOpen}" PopupAnimation="Fade">
                  <Border Background="#272822" BorderBrush="#4B4C44" BorderThickness="1" CornerRadius="9"
                      MinWidth="{TemplateBinding ActualWidth}" MaxHeight="{TemplateBinding MaxDropDownHeight}" Padding="3">
                    <ScrollViewer CanContentScroll="True" VerticalScrollBarVisibility="Auto">
                      <ItemsPresenter/>
                    </ScrollViewer>
                  </Border>
                </Popup>
              </Grid>
              <ControlTemplate.Triggers>
                <Trigger Property="IsKeyboardFocusWithin" Value="True">
                  <Setter TargetName="ComboFocus" Property="Visibility" Value="Visible"/>
                </Trigger>
                <Trigger Property="IsEnabled" Value="False">
                  <Setter Property="Opacity" Value=".46"/>
                </Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate>
            """);
        var option = new Style(typeof(ComboBoxItem));
        option.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(9, 6, 9, 6)));
        option.Setters.Add(new Setter(Control.ForegroundProperty, Text));
        option.Setters.Add(new Setter(Control.TemplateProperty, ReadTemplate("""
            <ControlTemplate TargetType="ComboBoxItem" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Border x:Name="Option" Background="Transparent" CornerRadius="5" Padding="{TemplateBinding Padding}">
                <ContentPresenter VerticalAlignment="Center"/>
              </Border>
              <ControlTemplate.Triggers>
                <Trigger Property="IsSelected" Value="True">
                  <Setter TargetName="Option" Property="Background" Value="#2E3040"/>
                </Trigger>
                <Trigger Property="IsHighlighted" Value="True">
                  <Setter TargetName="Option" Property="Background" Value="#F6AA79"/>
                  <Setter Property="Foreground" Value="#10151C"/>
                </Trigger>
                <Trigger Property="IsEnabled" Value="False">
                  <Setter TargetName="Option" Property="Opacity" Value=".46"/>
                </Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate>
            """)));
        box.ItemContainerStyle = option;
        box.PreviewKeyDown += (_, e) =>
        {
            if (!box.IsDropDownOpen || e.Key != Key.Enter || Keyboard.FocusedElement is not DependencyObject focus
                || ItemsControl.ContainerFromElement(box, focus) is not ComboBoxItem item) return;
            box.SelectedIndex = box.ItemContainerGenerator.IndexFromContainer(item);
            box.IsDropDownOpen = false;
            box.Focus();
            e.Handled = true;
        };
        return box;
    }

    public static void Add(Panel parent, FrameworkElement child, double gap = 0)
    {
        child.Margin = new Thickness(0, gap, 0, 0);
        parent.Children.Add(child);
    }

    public static StackPanel Row(params FrameworkElement[] controls)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var control in controls)
        {
            control.Margin = new Thickness(panel.Children.Count == 0 ? 0 : 7, 0, 0, 0);
            panel.Children.Add(control);
        }
        return panel;
    }
}

sealed class Overlay : Window
{
    private readonly TextBlock status = Theme.Label("", 13, Theme.Active, true);
    private readonly TextBlock context = Theme.Label("", 12, Theme.Muted);
    private readonly TextBlock category = Theme.Label(Loc.T("Buy", "Покупка"), 11, Theme.Muted, true);
    private readonly TextBlock title = Theme.Label("", 18, Theme.Text, true);
    private readonly TextBlock price = Theme.Label("", 13);
    private readonly TextBlock purchaseEvidence = Theme.Label("", 12, Theme.Muted);
    private readonly TextBlock note = Theme.Label("", 12, Theme.Muted);
    private readonly TextBlock nextPurchase = Theme.Label("", 12, Theme.Accent);
    private readonly TextBlock saveCheck = Theme.Label("", 12, Theme.Muted);
    private readonly TextBlock action = Theme.Label("", 14, Theme.Text, true);
    private readonly TextBlock detail = Theme.Label("", 13, Theme.Muted);
    private readonly TextBlock urgentAction = Theme.Label("", 24, Theme.Text, true);
    private readonly TextBlock urgentDetail = Theme.Label("", 13, Theme.Text);
    private readonly TextBlock urgentBuy = Theme.Label("", 12, Theme.Accent);
    private readonly TextBlock objective = Theme.Label("", 12, Theme.Accent);
    private readonly TextBlock alternative = Theme.Label("", 12, Theme.Muted);
    public int CardStyle { get; set; }
    private readonly Border urgentIcon = ItemPortrait();
    private string? urgentIconKey;
    private readonly Border itemBox;
    private readonly Border iconFrame = ItemPortrait();
    private static Border ItemPortrait() => new()
    {
        Width = 38, Height = 38, CornerRadius = new CornerRadius(12),
        VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0,0,10,0)
    };
    private readonly Dictionary<string,string> itemKeys;
    private string? iconKey;
    private (HudSize Size, uint Dpi)? lastPixelSize;
    private readonly ScaleTransform scale = new(1, 1);
    private int scalePercent = 100;
    private readonly Border urgentBox;

    public Overlay(Catalog catalog)
    {
        itemKeys = catalog.Data.Items.GroupBy(pair => pair.Value.Name)
            .ToDictionary(group => group.Key, group => group.First().Key);
        Title = Loc.T("Dota Coach · card", "Dota Coach · картка");
        Width = HudPlacement.DefaultWidth;
        SizeToContent = SizeToContent.Height;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowActivated = false;
        ShowInTaskbar = false;
        UseLayoutRounding = true;
        var panel = new StackPanel();
        Theme.Add(panel, status);
        Theme.Add(panel, context, 2);

        var item = new StackPanel();
        var product = new DockPanel();
        DockPanel.SetDock(iconFrame, Dock.Left);
        product.Children.Add(iconFrame);
        var caption = new StackPanel();
        Theme.Add(caption, category);
        Theme.Add(caption, title, 2);
        product.Children.Add(caption);
        Theme.Add(item, product);
        Theme.Add(item, price, 3);
        Theme.Add(item, purchaseEvidence, 5);
        Theme.Add(item, note, 3);
        Theme.Add(item, saveCheck, 5);
        Theme.Add(item, nextPurchase, 6);
        Theme.Add(item, alternative, 4);
        itemBox = new Border { Child = item, BorderBrush = Theme.Edge, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0,8,0,0) };
        Theme.Add(panel, action, 10);
        Theme.Add(panel, detail, 3);
        Theme.Add(panel, itemBox, 9);
        Theme.Add(panel, objective, 7);
        
        var urgent = new StackPanel();
        Theme.Add(urgent, Theme.Label(Loc.T("Now", "Зараз"), 11, Theme.Brush("#FFC29F"), true));
        var command = new DockPanel();
        DockPanel.SetDock(urgentIcon, Dock.Left);
        command.Children.Add(urgentIcon);
        urgentAction.VerticalAlignment = VerticalAlignment.Center;
        command.Children.Add(urgentAction);
        Theme.Add(urgent, command, 3);
        Theme.Add(urgent, urgentDetail, 5);

        urgentBox = new Border { Child = urgent, Padding = new Thickness(9,3,0,4) };
        urgentBox.Background = Brushes.Transparent;
        urgentBox.BorderBrush = Theme.Brush("#69505E");
        urgentBox.Visibility = Visibility.Collapsed;
        urgentBox.BorderThickness = new Thickness(3, 0, 0, 0);
        urgentBox.BorderBrush = Theme.Brush("#F3AA87");
        Theme.Add(panel, urgentBox, 10);
        Theme.Add(panel, urgentBuy, 9);
        Content = new Border
        {
            Background = Theme.Background, BorderBrush = Theme.Edge, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4), Padding = new Thickness(12), Child = panel,
            Width = HudPlacement.DefaultWidth, LayoutTransform = scale
        };
    }

    public void ShowAdvice(string text, Advice? advice, string subheading = "Game State Integration", bool urgentCard = true,
        string objectiveNotice = "")
    {
        Set(status, text);
        bool minimal = CardStyle == 1;
        bool detailed = CardStyle == 2;
        Set(context, minimal ? "" : subheading);
        bool urgent = urgentCard && advice?.Urgent == true;
        Set(objective, urgent || minimal ? "" : objectiveNotice);
        itemBox.Visibility = urgent ? Visibility.Collapsed : Visibility.Visible;
        urgentBox.Visibility = urgent ? Visibility.Visible : Visibility.Collapsed;
        Set(urgentAction, urgent ? advice!.Action : "");
        Set(urgentDetail, urgent && detailed ? advice!.Why : "");
        urgentBox.ToolTip = urgent ? advice!.Why : null;
        var urgentKey = urgent ? advice!.ActionItem : null;
        if (urgentIconKey != urgentKey)
        {
            urgentIconKey = urgentKey;
            var picture = urgentKey is null ? null : Theme.Art(urgentKey + ".png");
            urgentIcon.Background = picture is null ? null : new ImageBrush(picture) { Stretch = Stretch.UniformToFill };
        }
        urgentIcon.Visibility = !minimal && urgentIcon.Background is not null ? Visibility.Visible : Visibility.Collapsed;
        Set(urgentBuy, urgent && advice!.Buy.Category != Loc.T("Buy", "Покупка")
            ? minimal ? Loc.T($"Next · {advice.Buy.Title}", $"Далі · {advice.Buy.Title}") : Loc.T($"After trade · {advice.Buy.Title}\n{advice.Buy.Detail}", $"Після розміну · {advice.Buy.Title}\n{advice.Buy.Detail}") : "");
        var key = advice is null ? null : itemKeys.GetValueOrDefault(advice.Buy.Title);
        if (key != iconKey)
        {
            iconKey = key;
            var bitmap = key is null ? null : Theme.Art(key + ".png");
            iconFrame.Background = bitmap is null ? null : new ImageBrush(bitmap) { Stretch = Stretch.UniformToFill };
        }
        iconFrame.Visibility = minimal || iconFrame.Background is null ? Visibility.Collapsed : Visibility.Visible;
        Set(category, minimal ? "" : advice?.Buy.FollowUp is not null ? Loc.T($"Now · {advice.Buy.Category}", $"Зараз · {advice.Buy.Category}") : advice?.Buy.Category ?? Loc.T("Buy", "Покупка"));
        Set(title, advice?.Buy.Title ?? Loc.T("Waiting for match data", "Очікую дані матчу"));
        Set(price, advice?.Buy.Detail ?? Loc.T("Tips will appear once a hero is picked.", "Підказки з'являться після вибору героя."));
        var buy = advice?.Buy;
        Set(purchaseEvidence, minimal ? "" : buy?.Evidence ?? "");
        Set(note, buy is null || minimal || detailed && advice!.Why == buy.Why
            ? "" : detailed ? buy.Why : buy.Purpose ?? buy.Why);
        Set(saveCheck, minimal ? "" : buy?.SaveCheck ?? "");
        Set(nextPurchase, minimal ? buy?.FollowUp is { } step ? Loc.T($"Next · {step.Name}", $"Далі · {step.Name}") : "" : buy?.FollowUp?.Describe() ?? "");
        string? alternate = buy?.Alternative;
        Set(alternative, detailed && alternate is not null ? Loc.T($"Alternative · {alternate}", $"Інший варіант · {alternate}") : "");
        var purchaseDetails = buy is null ? null : string.Join("\n", new[]
        {
            buy.Evidence, buy.Why, buy.SaveCheck, buy.FollowUp?.Describe(), alternate is null ? null : Loc.T($"Alternative · {alternate}", $"Інший варіант · {alternate}")
        }.Where(line => !string.IsNullOrWhiteSpace(line)));
        itemBox.ToolTip = purchaseDetails;
        urgentBuy.ToolTip = urgent ? purchaseDetails : null;
        bool generic = advice?.Action == Loc.T("For the next trade", "На найближчий розмін")
            || advice?.Action == Loc.T("Before the next fight", "Перед наступною бійкою");
        string quickAction = generic && !detailed ? advice!.Why.Split(". ", 2)[0].TrimEnd('.') : advice?.Action ?? "";
        Set(action, urgent ? "" : quickAction);
        Set(detail, urgent || (!detailed && advice?.Laning != true && advice?.ShowReason != true && !(!minimal && (advice?.Action.StartsWith(Loc.T("Gank:", "Ганг:")) == true || advice?.Action == Loc.T("Re-evaluate gank", "Перевір ганг") || advice?.Action == Loc.T("Check the minimap", "Перевір мінікарту"))))
            ? "" : advice?.Why ?? "");
        action.ToolTip = advice?.Why;
    }

    public void ShowDraft(bool demo, CounterPick[] picks, string enemyNames)
    {
        Set(objective, "");
        urgentBox.Visibility = Visibility.Collapsed;
        itemBox.Visibility = Visibility.Visible;
        Set(urgentBuy, "");
        Set(status, demo ? Loc.T("Demo · Draft", "Демо · Драфт") : Loc.T("Draft", "Драфт"));
        bool known = !string.IsNullOrEmpty(enemyNames);
        Set(context, CardStyle == 1 ? "" : enemyNames);
        iconFrame.Visibility = Visibility.Collapsed;
        Set(category, known ? Loc.T("Best lineup answer", "Найкраща відповідь за складом") : Loc.T("Reliable opening picks", "Надійні варіанти на відкриття"));
        Set(title, picks.FirstOrDefault()?.Hero.Name ?? (known ? Loc.T("No counterpick for selected role", "Немає контрпіку для обраної ролі") : Loc.T("Waiting for enemy picks", "Очікую піки суперника")));
        Set(price, picks.FirstOrDefault()?.Reason ?? (known
            ? Loc.T("Enemy picks received. Select 'Auto' to check options for all roles.", "Піки суперника отримано. Обери «Автоматично», щоб перевірити варіанти для всіх ролей.")
            : Loc.T("The card will update once available picks appear.", "Картка оновиться, щойно з'являться доступні піки.")));
        Set(note, "");
        Set(purchaseEvidence, "");
        Set(nextPurchase, "");
        Set(saveCheck, "");
        Set(alternative, CardStyle == 1 || picks.Length == 0 ? ""
            : string.Join(Environment.NewLine, picks.Select((pick, index) =>
                $"{index + 1}. {pick.Hero.Name} · {pick.Fit}{Environment.NewLine}{pick.Reason}")));
        itemBox.ToolTip = null;
        Set(action, "");
        Set(detail, "");
    }

    private static void Set(TextBlock block, string text)
    {
        if (block.Text != text) block.Text = text;
        block.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        IsHitTestVisible = false;
        Focusable = false;
        var window = new WindowInteropHelper(this).Handle;
        OverlayWindowNative.EnablePassThrough(window);
        HwndSource.FromHwnd(window)?.AddHook(RejectMouseActivation);
    }

    private static nint RejectMouseActivation(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x0084) { handled = true; return -1; }
        if (message == 0x0021) { handled = true; return 3; }
        return 0;
    }

    public void SetScale(int percent)
    {
        percent = HudPlacement.ClampScale(percent);
        if (percent == scalePercent) return;
        if (lastPixelSize is { } stored)
        {
            double ratio = percent / (double)scalePercent;
            lastPixelSize = (new((int)Math.Round(stored.Size.Width * ratio), (int)Math.Round(stored.Size.Height * ratio)), stored.Dpi);
        }
        scalePercent = percent;
        double factor = percent / 100.0;
        scale.ScaleX = scale.ScaleY = factor;
        Width = HudPlacement.DefaultWidth * factor;
    }

    public HudSize PixelSize(HudViewport viewport, double previewHeight, bool usePreview = false)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (IsVisible && OverlayWindowNative.WindowSize(hwnd) is HudSize actual)
        {
            lastPixelSize = (actual, viewport.Dpi);
            return actual;
        }
        if (!usePreview && lastPixelSize is { } stored && stored.Dpi == viewport.Dpi) return stored.Size;
        double dpiScale = viewport.Dpi / 96.0;
        return new((int)Math.Ceiling(Width * dpiScale),
            (int)Math.Ceiling(Math.Max(80, previewHeight) * scalePercent / 100.0 * dpiScale));
    }

    public bool PositionAt(HudViewport viewport, HudSize size, int corner, double? x, double? y)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == 0) return false;
        var point = HudPlacement.Resolve(viewport, size, corner, x, y);
        return OverlayWindowNative.Move(hwnd, viewport.Left + point.X, viewport.Top + point.Y);
    }
}

sealed class Voice : IDisposable
{
    private SoundPlayer? player;
    private Stream? audio;
    internal readonly CueGate gate = new();

    public string? Play(string key, int volume)
    {
        Stop();
        if (volume == 0) return null;
        try
        {
            using var source = Catalog.Open("Voice." + key + ".wav");
            using var buffer = new MemoryStream();
            source.CopyTo(buffer);
            var wave = buffer.ToArray();
            AdjustVolume(wave, volume);
            audio = new MemoryStream(wave, writable: false);
            player = new SoundPlayer(audio);
            player.Load();
            player.Play();
            return null;
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or TimeoutException)
        {
            Stop();
            return Loc.T($"Could not play voice cue: {error.Message}", $"Не вдалося відтворити голос: {error.Message}");
        }
    }

    public void MaybePlay(VoiceCue? cue, int volume)
    {
        var now = DateTime.UtcNow;
        if (!gate.CanPlay(cue, volume, now)) return;
        if (Play(cue!.Line, volume) is null) gate.MarkPlayed(now);
    }

    public void SuspendLive()
    {
        gate.Interrupt();
        Stop();
    }

    public void ResetLive()
    {
        gate.Reset();
        Stop();
    }

    internal static void AdjustVolume(byte[] wave, int volume)
    {
        for (int header = 12; header <= wave.Length - 8;)
        {
            int size = BinaryPrimitives.ReadInt32LittleEndian(wave.AsSpan(header + 4, 4));
            int start = header + 8;
            if (size < 0 || size > wave.Length - start) break;
            if (wave.AsSpan(header, 4).SequenceEqual("data"u8))
            {
                for (int i = start; i + 1 < start + size; i += 2)
                {
                    Span<byte> sample = wave.AsSpan(i, 2);
                    int original = BinaryPrimitives.ReadInt16LittleEndian(sample);
                    BinaryPrimitives.WriteInt16LittleEndian(sample, (short)(original * volume / 100));
                }
                return;
            }
            header = start + size + (size & 1);
        }
        throw new InvalidDataException(Loc.T("No audio data in recording.", "У записі немає аудіоданих."));
    }

    public void Stop()
    {
        player?.Stop();
        player?.Dispose();
        audio?.Dispose();
        player = null;
        audio = null;
    }

    public void Dispose() => Stop();
}

sealed class CoachScrollViewer : ScrollViewer
{
    private readonly System.Diagnostics.Stopwatch clock = new();
    private double start, goal;

    public CoachScrollViewer()
    {
        Unloaded += (_, _) => CancelMotion();
        PreviewMouseDown += (_, _) => CancelMotion();
        PreviewKeyDown += (_, _) => CancelMotion();
    }

    public void CancelMotion()
    {
        CompositionTarget.Rendering -= NextFrame;
        clock.Reset();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (e.Handled) return;
        int lines = SystemParameters.WheelScrollLines;
        if (!Theme.MotionEnabled || lines <= 0 || ScrollableHeight <= 0)
        {
            CancelMotion();
            base.OnMouseWheel(e);
            return;
        }
        start = VerticalOffset;
        double origin = clock.IsRunning && (goal - start) * e.Delta < 0 ? goal : start;
        goal = Math.Clamp(origin - e.Delta / 120d * lines * 20, 0, ScrollableHeight);
        if (!clock.IsRunning) CompositionTarget.Rendering += NextFrame;
        clock.Restart();
        e.Handled = true;
    }

    private void NextFrame(object? sender, EventArgs e)
    {
        double t = Math.Min(1, clock.Elapsed.TotalMilliseconds / 145);
        ScrollToVerticalOffset(goal + (start - goal) * Math.Pow(1 - t, 3));
        if (t >= 1) CancelMotion();
    }
}

sealed class SettingsWindow : Window
{
    private readonly Catalog catalog;
    private readonly Coach coach;
    private readonly MatchIntel intel;
    private readonly Preferences prefs;
    private readonly Receiver? receiver;
    private readonly Overlay overlay;
    private readonly GameViewportLocator viewport = new();
    private readonly HudPlacementPicker placementPicker;
    private readonly FrameworkElement previewFace;
    private readonly StackPanel soundControls;
    private readonly Overlay previewCard;
    private bool showingDemoPreview;
    private readonly Voice voice = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly DispatcherTimer automationTimer = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(45) };
    private readonly DispatcherTimer sliderSave = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly TextBlock connection = Theme.Label("", 13, Theme.Active, true);
    private readonly TextBlock setupMessage = Theme.Label("", 12, Theme.Muted);
    private readonly TextBlock panelStatus = Theme.Label("", 12, Theme.Muted);
    private readonly TextBlock contextStatus = Theme.Label("", 12, Theme.Active);
    private readonly Button toggle;
    private readonly ComboBox demoHero;
    private readonly TextBox enemyInput, allyInput, banInput;
    private readonly ComboBox openingHero;
    private ComboBox? draftRole;
    private readonly TextBlock openingStatus = Theme.Label("", 12, Theme.Muted);
    private readonly ComboBox openingLane;
    private bool demoOpening;
    private readonly StackPanel deathCard = new();
    private readonly TextBlock deathStatus = Theme.Label("", 12, Theme.Muted);
    private readonly Dictionary<DeathCause, Button> deathButtons = [];
    private readonly Button deathAuto;
    private DeathFeedback? liveDeathFeedback, demoDeathFeedback;
    private (Status State, long? Session)? deathTarget;
    private bool demo;
    private bool draftDemo;
    private bool urgentDemo;
    private readonly RotationFollowup followup = new();
    private readonly MatchReplay replay = new();
    private readonly BindingImport bindings = new();
    private readonly TextBox[] keyInputs = new TextBox[6];
    private bool importing;
    private readonly DecisionJournal journal = new();
    private CoachingStyle coachingStyle;
    private readonly MatchTools tools;
    private readonly AutoAccept autoAccept = new();
    private readonly AutoDraft autoDraft;
    private readonly TextBlock autoDraftStatus = Theme.Feedback(Theme.Active);
    private readonly AutoStarterBuy autoStarterBuy;
    private readonly TextBlock starterStatus = Theme.Label("", 12, Theme.Active);
    private readonly TextBlock autoAcceptStatus = Theme.Feedback(Theme.Active);
    private readonly StackPanel toolsRows = new();
    private readonly StackPanel trainerSection = new();
    private readonly TextBlock historyStatus = Theme.Label("", 13, Theme.Muted);
    private readonly ComboBox historyMatches = Theme.Combo(Array.Empty<string>(), 0);
    private Button? markWin, markLoss;
    private readonly TextBlock buildStatus = Theme.Label("", 12, Theme.Accent);
    private readonly ComboBox buildHero;
    private readonly TextBox buildItems;
    private DateTime historyRead;
    private bool historyLoading;
    private string? historyError;
    private readonly TextBlock toolsNotice = Theme.Label("", 12, Theme.Muted);
    private readonly Button copyReport;
    private int selectedSection;
    private Position toolsRole;
    private Status? toolsPreview;
    private DateTime toolsPacket, toolsRefresh;
    private readonly string runId = Guid.NewGuid().ToString("N");
    private bool journalFailed;
    private long observedSession;
    private bool liveAudio;
    private bool panelOn;
    private bool syncingPlacement;
    private Action<int>? showSection;
    private bool hotkey;
    private IntPtr hwnd;

    public SettingsWindow(Catalog catalog, Preferences prefs, Receiver? receiver)
    {
        this.catalog = catalog;
        this.prefs = prefs;
        this.receiver = receiver;
        Loc.Set(prefs.Language);
        Theme.MotionEnabled = prefs.SmoothInterface ?? SystemParameters.ClientAreaAnimation;
        Theme.ApplyPalette(prefs.Monochrome);
        coach = new(catalog) { UseHistory = prefs.UsePlayHistory, PersonalBuilds = prefs.PersonalBuilds };
        autoDraft = new(catalog, prefs);
        autoStarterBuy = new(catalog, prefs);
        intel = new(catalog, coach);
        tools = new(catalog);
        copyReport = Theme.Button(Loc.T("Copy review", "Копіювати розбір"), CopyMatchReport);
        overlay = new(catalog);
        overlay.SetScale(prefs.HudScale);
        sliderSave.Tick += (_, _) => { sliderSave.Stop(); Save(); };
        overlay.SizeChanged += (_, _) => SyncPlacement();
        Title = "Dota Coach";
        Width = Math.Min(1060, SystemParameters.WorkArea.Width - 24);
        MaxHeight = Math.Max(480, SystemParameters.WorkArea.Height - 40);
        Height = Math.Min(865, MaxHeight);
        MinWidth = Math.Min(760, SystemParameters.WorkArea.Width - 24);
        MinHeight = Math.Min(515, MaxHeight);
        ResizeMode = ResizeMode.CanResizeWithGrip;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Theme.Background;
        Foreground = Theme.Text;
        FontFamily = new FontFamily("Segoe UI");
        UseLayoutRounding = true;
        Resources[typeof(TextBox)] = Theme.TextFieldStyle();
        Resources[typeof(Expander)] = Theme.DisclosureStyle();

        var shell = new Grid { Background = Theme.Background, MinHeight = 430 };
        shell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(188) });
        shell.ColumnDefinitions.Add(new ColumnDefinition());
        var rail = new DockPanel { Margin = new Thickness(14, 18, 14, 14) };
        var side = new Border { Background = Theme.Brush("#161D27"), BorderBrush = Theme.Edge,
            BorderThickness = new Thickness(0,0,1,0), Child = rail };
        shell.Children.Add(side);
        var mark = new Border
        {
            Width = 27, Height = 27, CornerRadius = new CornerRadius(8), Background = Theme.Accent,
            Child = new TextBlock { Text = "\uE7C1", FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 14, Foreground = Theme.Background, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center }
        };
        var brandName = Theme.Label("Dota Coach", 17, Theme.Text, true);
        brandName.VerticalAlignment = VerticalAlignment.Center;
        var brand = Theme.Row(mark, brandName);
        brand.Margin = new Thickness(4, 2, 0, 7);
        DockPanel.SetDock(brand, Dock.Top);
        rail.Children.Add(brand);
        connection.VerticalAlignment = VerticalAlignment.Bottom;
        connection.FontSize = 12;
        connection.Margin = new Thickness(9, 8, 0, 0);
        DockPanel.SetDock(connection, Dock.Bottom);
        rail.Children.Add(connection);
        var appearance = new StackPanel();
        Theme.Add(appearance, Theme.Label(Loc.T("Appearance & Language", "Оформлення та мова"), 16, Theme.Text, true));
        var palette = Check(Loc.T("Monochrome", "Монохром"), prefs.Monochrome, active =>
        {
            prefs.Monochrome = active;
            Theme.ApplyPalette(active);
        });
        palette.ToolTip = Loc.T("Disable to return to the classic theme.", "Вимкніть, щоб повернутися до класичної теми.");
        Theme.Add(appearance, palette, 5);
        var langNotice = Theme.Label("", 11, Theme.Muted);
        var langSelect = Theme.Combo(new[] { "English", "Українська" });
        langSelect.MinWidth = 128;
        langSelect.SelectedIndex = Loc.IsUk ? 1 : 0;
        langSelect.SelectionChanged += (_, _) =>
        {
            var next = langSelect.SelectedIndex == 1 ? "uk" : "en";
            if (string.Equals(prefs.Language, next, StringComparison.OrdinalIgnoreCase)) return;
            prefs.Language = next;
            Loc.Set(next);
            Save();
            langNotice.Text = Loc.T("Language saved. Reopen Dota Coach to apply everywhere.", "Мову збережено. Перезапустіть Dota Coach для повного застосування.");
        };
        Theme.Add(appearance, Theme.Row(Theme.Label(Loc.T("Interface language", "Мова інтерфейсу"), 12, Theme.Text), langSelect), 8);
        Theme.Add(appearance, langNotice, 4);
        var navigation = new StackPanel();
        var menu = new ScrollViewer { Content = navigation, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        menu.Resources[typeof(ScrollBar)] = Theme.ScrollBarStyle();
        rail.Children.Add(menu);
        var content = new DockPanel();
        Grid.SetColumn(content, 1);
        shell.Children.Add(content);
        var head = new DockPanel { Margin = new Thickness(24, 17, 24, 16) };
        toggle = Theme.Button(Loc.T("Show card", "Показати картку"), () => SetPanel(!panelOn));
        toggle.ToolTip = "Ctrl+Shift+F9";
        toggle.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(toggle, Dock.Right);
        head.Children.Add(toggle);
        var heading = Theme.Label("", 23, Theme.Text, true);
        heading.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(heading);
        var toolbar = new Border
        {
            Child = head, Background = Theme.Background, BorderBrush = Theme.Edge,
            BorderThickness = new Thickness(0, 0, 0, 1)
        };
        DockPanel.SetDock(toolbar, Dock.Top);
        content.Children.Add(toolbar);
        var page = new StackPanel { Margin = new Thickness(24, 18, 24, 20) };
        var scroll = new CoachScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        scroll.Resources[typeof(ScrollBar)] = Theme.ScrollBarStyle();
        content.Children.Add(scroll);
        StackPanel[] sections = [new(), new(), new(), new(), trainerSection, new(), new(), new()];
        string[] names = [
            Loc.T("Overlay", "Оверлей"),
            Loc.T("Audio", "Звук"),
            Loc.T("Draft", "Драфт"),
            Loc.T("Journal", "Журнал"),
            Loc.T("Coach", "Тренер"),
            Loc.T("In-Game", "У грі"),
            Loc.T("Settings", "Налаштування"),
            Loc.T("Review", "Розбір")
        ];
        string[] icons = ["\uE7F4", "\uE767", "\uE8D4", "\uE81C", "\uE9D9", "\uE7FC", "\uE713", "\uE9D2"];
        var tabs = new (Button Button, Border Marker)[sections.Length];
        var offsets = new double[sections.Length];
        int[] order = [2, 5, 4, 7, 3, 0, 1, 6];
        bool initialized = false;
        var review = new ReviewView(catalog, () => ActiveRecording());
        Theme.Add(sections[7], review);
        Closed += (_, _) => review.Stop();
        Action? loadHistory = null;
        void StopEntrance()
        {
            foreach (var element in new FrameworkElement[] { brand, navigation, connection, toolbar, sections[selectedSection] })
                InterfaceMotion.Stop(element);
        }
        void PlayEntrance()
        {
            if (!Theme.MotionEnabled) return;
            InterfaceMotion.Enter(brand, -18, 0, .4, 310);
            InterfaceMotion.Enter(navigation, -18, 0, .22, 370, 75);
            InterfaceMotion.Enter(toolbar, 0, -13, .30, 350, 55);
            InterfaceMotion.Enter(sections[selectedSection], 0, 27, .10, 450, 120);
            InterfaceMotion.Enter(connection, 0, 7, .30, 245, 220);
        }
        Button? previewMotion = null;
        void SyncMotion()
        {
            Theme.MotionEnabled = prefs.SmoothInterface ?? SystemParameters.ClientAreaAnimation;
            if (previewMotion is not null) previewMotion.IsEnabled = Theme.MotionEnabled;
            if (Theme.MotionEnabled) return;
            scroll.CancelMotion();
            StopEntrance();
            foreach (var (_, marker) in tabs)
                if (marker is not null) InterfaceMotion.Stop(marker);
        }
        var motion = Choice([Loc.T("Follow Windows", "Як у Windows"), Loc.T("Enabled", "Увімкнено"), Loc.T("Disabled", "Вимкнено")],
            prefs.SmoothInterface is null ? 0 : prefs.SmoothInterface == true ? 1 : 2, choice =>
            {
                prefs.SmoothInterface = choice == 0 ? null : choice == 1;
                SyncMotion();
                Save();
            });
        Theme.Add(appearance, Labeled(Loc.T("Animations", "Анімації"), motion, 210), 8);
        previewMotion = Theme.Button(Loc.T("Preview launch animation", "Переглянути анімацію запуску"), PlayEntrance);
        previewMotion.IsEnabled = Theme.MotionEnabled;
        Theme.Add(appearance, previewMotion, 8);
        System.ComponentModel.PropertyChangedEventHandler systemMotion = (_, e) =>
        {
            if (e.PropertyName == nameof(SystemParameters.ClientAreaAnimation))
                Dispatcher.InvokeAsync(SyncMotion);
        };
        Loaded += (_, _) => SystemParameters.StaticPropertyChanged += systemMotion;
        Closed += (_, _) => SystemParameters.StaticPropertyChanged -= systemMotion;
        void SelectSection(int selected)
        {
            bool changed = selectedSection != selected;
            if (initialized && !changed) return;
            scroll.CancelMotion();
            if (initialized) offsets[selectedSection] = scroll.VerticalOffset;
            int previous = selectedSection;
            selectedSection = selected;
            initialized = true;
            if (selected == 3 && IsLoaded) loadHistory?.Invoke();
            if (selected == 7 && IsLoaded) review.Open();
            heading.Text = names[selected];
            for (int i = 0; i < tabs.Length; i++)
            {
                bool active = i == selected;
                var (button, marker) = tabs[i];
                button.Background = active ? Theme.Brush("#2E3040") : Brushes.Transparent;
                button.Foreground = active ? Theme.Accent : Theme.Muted;
                System.Windows.Automation.AutomationProperties.SetItemStatus(button, active ? Loc.T("Current section", "Поточний розділ") : "");
                marker.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
                sections[i].Visibility = active ? Visibility.Visible : Visibility.Collapsed;
                InterfaceMotion.Stop(sections[i]);
                InterfaceMotion.Stop(marker);
                if (active && changed && IsLoaded)
                {
                    int direction = Array.IndexOf(order, selected) > Array.IndexOf(order, previous) ? 1 : -1;
                    InterfaceMotion.Enter(sections[i], 14 * direction, 0, .35, 245);
                    InterfaceMotion.Highlight(marker);
                }
            }
            if (selected == 4 && IsLoaded) { toolsRefresh = default; Refresh(); }
            scroll.ScrollToVerticalOffset(offsets[selected]);
        }
        showSection = SelectSection;
        PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Alt || e.SystemKey < Key.D1 || e.SystemKey > Key.D8) return;
            SelectSection(order[e.SystemKey - Key.D1]);
            tabs[selectedSection].Button.Focus();
            e.Handled = true;
        };
        foreach (int index in order)
        {
            string name = names[index];
            if (index is 2 or 0)
            {
                var group = Theme.Label(index == 2 ? Loc.T("Match", "Матч") : Loc.T("App", "Застосунок"), 12, Theme.Muted, true);
                group.Margin = new Thickness(10, 19, 0, 3);
                navigation.Children.Add(group);
            }
            var button = Theme.Button(name, () => SelectSection(index));
            var symbol = new TextBlock { Text = icons[index], FontFamily = new FontFamily("Segoe MDL2 Assets"), Width = 17, VerticalAlignment = VerticalAlignment.Center };
            var row = Theme.Row(symbol, new TextBlock { Text = name });
            row.MinWidth = 128;
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.MinHeight = 38;
            button.ToolTip = $"{name} · Alt+{Array.IndexOf(order, index) + 1}";
            button.Content = row;
            System.Windows.Automation.AutomationProperties.SetName(button, name);
            button.BorderThickness = new Thickness(0);
            var marker = new Border
            {
                Background = Theme.Accent, Width = 3, Height = 17, CornerRadius = new CornerRadius(1.5),
                Margin = new Thickness(4, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false
            };
            var tab = new Grid();
            tab.Children.Add(button);
            tab.Children.Add(marker);
            tabs[index] = (button, marker);
            Theme.Add(navigation, tab, 3);
            Theme.Add(page, sections[index]);
        }
        Theme.Add(sections[6], Theme.Panel(appearance, new Thickness(16)), 6);
        SelectSection(2);
        var settings = new StackPanel();
        previewCard = new Overlay(catalog);
        previewFace = (FrameworkElement)previewCard.Content;
        previewCard.Content = null;
        previewFace.Width = 340;
        void PreviewStyle(int style)
        {
            overlay.CardStyle = previewCard.CardStyle = style;
            ShowNeutralPreview();
        }
        PreviewStyle(prefs.CardStyle);
        placementPicker = new HudPlacementPicker(prefs, previewFace, SyncPlacement, Save);
        Theme.Add(settings, placementPicker);
        var hudScale = Theme.RangeSlider(Loc.T("Card size", "Розмір картки"), HudPlacement.MinimumScale, HudPlacement.MaximumScale, prefs.HudScale, 5);
        hudScale.ValueChanged += (_, _) =>
        {
            prefs.HudScale = (int)hudScale.Value;
            overlay.SetScale(prefs.HudScale);
            SyncPlacement();
            ScheduleSliderSave();
        };
        Theme.Add(settings, Theme.SliderField(Loc.T("Card size", "Розмір картки"), hudScale), 12);
        var role = Choice([Loc.T("Auto", "Автоматично"), Loc.T("Carry", "Кері"), Loc.T("Mid", "Мід"), Loc.T("Offlane", "Офлейн"), Loc.T("Support", "Сапорт")], prefs.Role, i =>
        {
            prefs.Role = i;
            Save();
            Refresh();
        });
        var threat = Choice([Loc.T("Auto by match", "Авто за матчем"), Loc.T("Magic damage", "Магічна шкода"), Loc.T("Silence", "Сайленс"), Loc.T("Physical focus", "Фізичний фокус"), Loc.T("Healing & regen", "Лікування й реген"), Loc.T("Invisibility", "Невидимість"),
            Loc.T("Illusions", "Ілюзії"), Loc.T("Evasion", "Ухилення"), Loc.T("Mobility", "Мобільність"), Loc.T("Heavy control", "Багато контролю")], prefs.Threat, i =>
        {
            prefs.Threat = i;
            Save();
            Refresh();
        });
        var cardStyle = Choice([Loc.T("In-game HUD", "Ігровий HUD"), Loc.T("Minimal", "Мінімальний"), Loc.T("Detailed", "Детальний")], prefs.CardStyle, index =>
        {
            prefs.CardStyle = index;
            PreviewStyle(index);
            Save();
            Refresh();
        });
        Theme.Add(settings, Wrap(Labeled(Loc.T("Tip style", "Стиль підказок"), cardStyle, 160), Labeled(Loc.T("Role", "Роль"), role, 160),
            Labeled(Loc.T("Threat", "Загроза"), threat, 190)), 12);

        Theme.Add(settings, Theme.Label(Loc.T("Item hotkeys · slots 1–6", "Клавіші предметів · слоти 1–6"), 12, Theme.Muted), 10);
        var keyRow = new StackPanel { Orientation = Orientation.Horizontal };
        for (int i = 0; i < 6; i++)
        {
            int slot = i;
            var input = new TextBox { Width = 57, MaxLength = 14, Text = prefs.ItemKeys[i] ?? "",
                Margin = new Thickness(0,0,6,0), Padding = new Thickness(5,3,5,3),
                Background = Theme.Surface, Foreground = Theme.Text, BorderBrush = Theme.Edge,
                ToolTip = Loc.T($"Slot {i + 1}. Enter the key or combo from your Dota settings.", $"Слот {i + 1}. Введи клавішу або поєднання з налаштувань Dota.") };
            keyInputs[slot] = input;
            input.TextChanged += (_, _) => {
                prefs.ItemKeys[slot] = input.Text.Trim();
                if (!importing) prefs.ManualKeys[slot] = input.Text.Trim().Length != 0;
                Save();
            };
            keyRow.Children.Add(input);
        }
        Theme.Add(settings, keyRow, 4);
        var history = Theme.Combo(Array.Empty<DecisionEntry>());
        var description = Theme.Label("", 13);
        var recap = Theme.Label("", 13, Theme.Accent);
        var profile = Theme.Label("", 12, Theme.Muted);
        JournalIO(ReadJournalPreferences);
        profile.Text = coachingStyle.Describe();
        void Describe()
        {
            if (history.SelectedItem is not DecisionEntry e) { description.Text = Loc.T("Match decisions will appear here.", "Тут з'являться рішення з матчу."); return; }
            description.Text = string.Join(Environment.NewLine, new[]
            {
                e.Action, e.Why, $"{e.Purchase} · {e.Cost}",
                e.PurchaseReason == e.Why ? null : e.PurchaseReason, e.FollowUp, e.SaveCheck, e.Evidence,
                Loc.T($"{e.Hero} · rating {e.Rating ?? "—"} · {e.Outcome ?? "Outcome not confirmed"}", $"{e.Hero} · оцінка {e.Rating ?? "—"} · {e.Outcome ?? "Результат не підтверджено"}")
            }.Where(line => !string.IsNullOrWhiteSpace(line)));
        }
        loadHistory = () => JournalIO(() =>
        {
            var id = (history.SelectedItem as DecisionEntry)?.Id;
            var rows = journal.Read();
            var highlights = DecisionJournal.Highlights(rows);
            recap.Text = string.Join(Environment.NewLine,highlights.Select(r =>
                $"{r.Clock/60:00}:{Math.Abs(r.Clock.GetValueOrDefault()%60):00} · {r.Action} · {r.Outcome ?? Loc.T("outcome not confirmed", "результат не підтверджено")}"));
            history.ItemsSource = rows;
            history.SelectedItem = rows.Find(e => e.Id == id) ?? rows.FirstOrDefault();
            Describe();
        });
        history.SelectionChanged += (_, _) => Describe();
        Theme.Add(sections[3], recap, 10);
        Theme.Add(sections[3], history, 14);
        Theme.Add(sections[3], description, 10);
        var ratings = new WrapPanel();
        foreach (var rating in new[] { Loc.T("Helped", "Допомогло"), Loc.T("Costly", "Дорого"), Loc.T("Timely", "Вчасно"), Loc.T("Late", "Запізно"), Loc.T("Unnecessary", "Зайве") })
        {
            var button = Theme.Button(rating, () =>
            {
                if (history.SelectedItem is DecisionEntry entry)
                    JournalIO(() =>
                    {
                        journal.Rate(entry, rating);
                        ReadJournalPreferences();
                        profile.Text = coachingStyle.Describe();
                        loadHistory();
                    });
            });
            button.Margin = new Thickness(0,0,5,4);
            ratings.Children.Add(button);
        }
        Theme.Add(sections[3], ratings, 10);
        Theme.Add(sections[3], profile, 6);
        Theme.Add(sections[3], Theme.Button(Loc.T("Refresh list", "Оновити список"), () => loadHistory()), 8);
        var replayResult = Theme.Label("", 12, Theme.Muted);
        var compareButton = Theme.Button(Loc.T("Check latest recording", "Перевірити останній запис"), () => { });
        compareButton.Click += async (_, _) =>
        {
            compareButton.IsEnabled = false;
            try
            {
                var recording = replay.LatestPath();
                if (recording is null) { replayResult.Text = Loc.T("No match recordings yet.", "Поки немає записів матчу."); return; }
                var report = Path.ChangeExtension(recording,".comparison.txt");
                await Task.Run(() => MatchReplay.Compare(recording,report,catalog));
                replayResult.Text = File.ReadLines(report).LastOrDefault() ?? Loc.T("Empty recording.", "Порожній запис.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            { replayResult.Text = Loc.T("Failed to read recording: ", "Не вдалося прочитати запис: ") + ex.Message; }
            finally { compareButton.IsEnabled = true; }
        };
        Theme.Add(sections[3], compareButton, 6);
        Theme.Add(sections[3], replayResult, 4);
        Theme.Add(sections[0], settings, 6);

        var alerts = soundControls = new StackPanel();
        Theme.Add(alerts, Theme.Label(Loc.T("Alerts & Audio", "Сповіщення та звук"), 17, Theme.Text, true));
        var voiceButton = Theme.Button(prefs.Voice ? Loc.T("Voice enabled", "Голос увімкнено") : Loc.T("Voice muted", "Голос вимкнено"), () => { });
        voiceButton.Click += (_, _) =>
        {
            prefs.Voice = !prefs.Voice;
            if (!prefs.Voice) voice.Stop();
            voiceButton.Content = prefs.Voice ? Loc.T("Voice enabled", "Голос увімкнено") : Loc.T("Voice muted", "Голос вимкнено");
            Save();
        };
        var volume = Theme.RangeSlider(Loc.T("Volume", "Гучність"), 0, 100, prefs.Volume, 1);
        volume.ValueChanged += (_, _) =>
        {
            prefs.Volume = (int)volume.Value;
            ScheduleSliderSave();
        };
        Theme.Add(alerts, Wrap(voiceButton, Theme.Button(Loc.T("Test", "Перевірити"), () =>
        {
            panelStatus.Text = prefs.Volume == 0 ? Loc.T("Volume is set to 0%.", "Гучність встановлено на 0%.")
                : voice.Play("test", prefs.Volume) ?? Loc.T("Voice test started.", "Перевірку голосу запущено.");
        })), 9);
        Theme.Add(alerts, Theme.SliderField(Loc.T("Volume", "Гучність"), volume), 9);
        Theme.Add(alerts, Wrap(
            Check(Loc.T("Critical voice saves", "Критичні сейви голосом"), prefs.UrgentVoice, value => prefs.UrgentVoice = value, stopAudio: true),
            Check(Loc.T("Purchases & cooldowns", "Покупки й перезарядки"), prefs.OtherVoice, value => prefs.OtherVoice = value, stopAudio: true),
            Check(Loc.T("Highlight urgent", "Виділяти термінове"), prefs.UrgentPanel, value => prefs.UrgentPanel = value)), 10);
        Theme.Add(sections[1], alerts, 6);

        var matchCard = new StackPanel();
        Theme.Add(matchCard, Theme.Label(Loc.T("Lineup analysis", "Розбір складу"), 17, Theme.Text, true));
        Theme.Add(matchCard, contextStatus, 4);
        enemyInput = new TextBox
        {
            Background = Theme.Background, Foreground = Theme.Text, BorderBrush = Theme.Edge,
            Padding = new Thickness(9, 6, 9, 6), FontSize = 13, MinHeight = 32,
            VerticalContentAlignment = VerticalAlignment.Center, CaretBrush = Theme.Text,
            ToolTip = Loc.T("Enter a hero name, abbreviation, or comma-separated list.", "Можна вказати ім'я героя, скорочення або кілька імен через кому."),
            MaxLength = 180
        };
        enemyInput.TextChanged += (_, _) => Refresh();
        Theme.Add(matchCard, Theme.Label(Loc.T("Who is threatening the match? Enter an enemy hero or a comma-separated list.", "Хто заважає в матчі? Вкажи суперника за ім'ям або перелічи через кому."), 12, Theme.Muted), 9);
        Theme.Add(matchCard, enemyInput, 4);
        TextBox DraftInput(string hint, bool refreshOnEdit = true)
        {
            var field = new TextBox
            {
                Background = Theme.Background, Foreground = Theme.Text, BorderBrush = Theme.Edge,
                Padding = new Thickness(9, 6, 9, 6), FontSize = 13, Height = 34, MaxLength = 180, ToolTip = hint,
                VerticalContentAlignment = VerticalAlignment.Center, CaretBrush = Theme.Text
            };
            if (refreshOnEdit) field.TextChanged += (_, _) => Refresh();
            return field;
        }
        allyInput = DraftInput(Loc.T("Allied heroes separated by commas", "Герої союзників через кому"));
        banInput = DraftInput(Loc.T("Banned heroes separated by commas", "Забанені герої через кому"));
        openingHero = Theme.Combo((object[])[Loc.T("From match", "З гри"), .. catalog.Data.Heroes.OrderBy(hero => hero.Name)], 0);
        openingHero.SelectionChanged += (_, _) => Refresh();
        var manualDraft = new StackPanel();
        Theme.Add(manualDraft, Theme.Label(Loc.T("Allies", "Союзники"), 12, Theme.Muted), 6);
        Theme.Add(manualDraft, allyInput, 3);
        Theme.Add(manualDraft, Theme.Label(Loc.T("Bans", "Бани"), 12, Theme.Muted), 6);
        Theme.Add(manualDraft, banInput, 3);
        Theme.Add(manualDraft, Theme.Label(Loc.T("My hero for starting items", "Мій герой для стартового закупів"), 12, Theme.Muted), 6);
        Theme.Add(manualDraft, openingHero, 3);
        Theme.Add(matchCard, new Expander { Header = Loc.T("Manual draft", "Ручний драфт"), Foreground = Theme.Text, Content = manualDraft }, 8);
        var autoDraftCard = new StackPanel();
        var draftProfile = Theme.Label("", 13, Theme.Accent, true);
        var draftIntro = new DockPanel();
        var draftTitles = new StackPanel();
        Theme.Add(draftTitles, Theme.Label(Loc.T("Picks & bans", "Піки й бани"), 24, Theme.Text, true));
        Theme.Add(draftTitles, draftProfile, 5);
        var draftGlyph = Theme.Label("\uE8D4", 31, Theme.Accent);
        draftGlyph.FontFamily = new FontFamily("Segoe MDL2 Assets");
        draftGlyph.Margin = new Thickness(12, 2, 0, 0);
        DockPanel.SetDock(draftGlyph, Dock.Right);
        draftIntro.Children.Add(draftGlyph);
        draftIntro.Children.Add(draftTitles);
        Theme.Add(autoDraftCard, draftIntro);
        draftRole = Choice([Loc.T("Auto", "Автоматично"), Loc.T("Carry", "Кері"), Loc.T("Mid", "Мід"), Loc.T("Offlane", "Офлейн"), Loc.T("Support", "Сапорт")], prefs.Role, index =>
        {
            prefs.Role = index;
            Save();
        });
        var recommendations = new StackPanel();
        Theme.Add(recommendations, Labeled(Loc.T("Role for recommendations", "Роль для рекомендацій"), draftRole, 210), 9);
        var heroes = catalog.Data.Heroes.OrderBy(hero => hero.Name).ToArray();
        var pickHero = Theme.Combo(heroes, Math.Max(0, Array.FindIndex(heroes, hero => AutoDraft.Key(hero) == prefs.DraftPick)));
        System.Windows.Automation.AutomationProperties.SetName(pickHero, Loc.T("Hero to auto-pick", "Герой для автопіку"));
        var banQueue = DraftInput(Loc.T("List up to five heroes separated by commas. The top priority ban goes first.", "Вкажи до п'яти героїв через кому. Першим іде найважливіший бан."), refreshOnEdit: false);
        System.Windows.Automation.AutomationProperties.SetName(banQueue, Loc.T("Auto-ban queue", "Черга автобану"));
        banQueue.Text = string.Join(", ", prefs.DraftBans.Select(autoDraft.Name));
        string[] targets = [];
        var target = Theme.Combo(Array.Empty<string>());
        target.MinWidth = 180;
        System.Windows.Automation.AutomationProperties.SetName(target, Loc.T("Hero to calibrate", "Герой для калібрування"));
        var draftResult = Theme.Feedback();
        void UpdateDraftTargets()
        {
            targets = [prefs.DraftPick, .. prefs.DraftBans];
            draftProfile.Text = autoDraft.Name(prefs.DraftPick) + (prefs.DraftBans.Length == 0 ? "" :
                Loc.T("  ·  Bans ", "  ·  Бани ") + string.Join(" → ", prefs.DraftBans.Select(autoDraft.Name)));
            target.ItemsSource = targets.Select((key, index) =>
                $"{autoDraft.Name(key)} · {(index == 0 ? Loc.T("pick", "пік") : Loc.T("ban", "бан"))}{(autoDraft.Target(key, index == 0) is null ? Loc.T(" · calibrate", " · налаштувати") : "")}").ToArray();
            target.SelectedIndex = 0;
        }
        UpdateDraftTargets();
        var draftAdvice = new StackPanel();
        var suggestions = new Expander { Header = Loc.T("Role & lineup recommendations", "Рекомендації за роллю та складом"), Foreground = Theme.Text, Content = recommendations };
        void ShowHeroChoices(string heading, IEnumerable<CounterPick> picks, bool isPick)
        {
            Theme.Add(draftAdvice, Theme.Label(heading, 13, Theme.Text, true), 6);
            int index = 0;
            foreach (var recommendation in picks)
            {
                int position = ++index;
                var content = new StackPanel();
                Theme.Add(content, Theme.Label($"{position}. {recommendation.Hero.Name}", 14, Theme.Text, true));
                Theme.Add(content, Theme.Label(recommendation.Fit, 11, Theme.Accent), 1);
                Theme.Add(content, Theme.Label(recommendation.Reason, 11, Theme.Muted), 1);
                var action = Theme.Button(isPick ? Loc.T("Keep pick", "Залишити вибір") : Loc.T("Add", "Додати"), () =>
                {
                    if (!isPick)
                    {
                        string key = AutoDraft.Key(recommendation.Hero);
                        var selected = banQueue.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                            .Select(catalog.Search).OfType<Hero>().ToList();
                        if (selected.Any(hero => AutoDraft.Key(hero) == key))
                        {
                            draftResult.Text = Loc.T($"{recommendation.Hero.Name} is already in the ban queue.", $"{recommendation.Hero.Name} вже є в черзі банів.");
                            return;
                        }
                        if (selected.Count >= 5)
                        {
                            draftResult.Text = Loc.T("There are already five bans in the queue. Remove one to add this hero.", "У черзі вже п'ять банів. Видали один, щоб додати цього героя.");
                            return;
                        }
                        selected.Add(recommendation.Hero);
                        banQueue.Text = string.Join(", ", selected.Select(hero => hero.Name));
                    }
                    if (!isPick) draftResult.Text = Loc.T($"{recommendation.Hero.Name} added to the end of the ban queue.", $"{recommendation.Hero.Name} доданий у кінець черги банів.");
                });
                action.HorizontalAlignment = HorizontalAlignment.Left;
                var row = new Grid { Margin = new Thickness(0, 0, 0, 5) };
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(content);
                Grid.SetColumn(action, 1);
                row.Children.Add(action);
                Theme.Add(draftAdvice, row, 5);
            }
        }
        var saveDraft = Theme.Button(Loc.T("Save draft", "Зберегти драфт"), () =>
        {
            var selectedBans = banQueue.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(catalog.Search).ToArray();
            if (pickHero.SelectedItem is not Hero hero || selectedBans.Length > 5 || selectedBans.Any(ban => ban is null))
            {
                draftResult.Text = Loc.T("Select a hero to pick and list up to five heroes to ban. Dota names and common abbreviations work.", "Обери героя для піку та вкажи до п'яти героїв для бану. Підійдуть імена з Dota й відомі скорочення.");
                return;
            }
            var keys = selectedBans.OfType<Hero>().Select(AutoDraft.Key).ToArray();
            var pick = AutoDraft.Key(hero);
            if (keys.Contains(pick) || keys.Distinct().Count() != keys.Length)
            {
                draftResult.Text = Loc.T("Remove duplicates and the pick hero from the ban queue.", "Прибери повтори та героя для піку з черги банів.");
                return;
            }
            autoDraft.Cancel();
            prefs.DraftPick = pick;
            prefs.DraftBans = keys;
            banQueue.Text = string.Join(", ", keys.Select(autoDraft.Name));
            UpdateDraftTargets();
            Save();
            draftResult.Text = keys.Length == 0 ? Loc.T("Pick saved. Ban queue is empty.", "Пік збережено. Черга банів порожня.") : Loc.T("Pick and ban order saved.", "Пік і порядок банів збережено.");
            UpdateDraftAdvice();
        });
        var switches = new Grid();
        switches.ColumnDefinitions.Add(new ColumnDefinition());
        switches.ColumnDefinitions.Add(new ColumnDefinition());
        switches.Children.Add(Check(Loc.T("Auto-pick", "Автопік"), prefs.AutoDraftPick, value => prefs.AutoDraftPick = value));
        var banSwitch = Check(Loc.T("Auto-ban", "Автобан"), prefs.AutoDraftBan, value => prefs.AutoDraftBan = value);
        banSwitch.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(banSwitch, 1);
        switches.Children.Add(banSwitch);
        Theme.Add(autoDraftCard, switches, 14);
        var draftFields = new Grid();
        draftFields.ColumnDefinitions.Add(new ColumnDefinition());
        draftFields.ColumnDefinitions.Add(new ColumnDefinition());
        var pickField = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        Theme.Add(pickField, Theme.Label(Loc.T("Hero", "Герой"), 12, Theme.Muted));
        Theme.Add(pickField, pickHero, 4);
        draftFields.Children.Add(pickField);
        var banField = new StackPanel();
        Theme.Add(banField, Theme.Label(Loc.T("Bans in order, comma-separated", "Бани по порядку, через кому"), 12, Theme.Muted));
        Theme.Add(banField, banQueue, 4);
        Grid.SetColumn(banField, 1);
        draftFields.Children.Add(banField);
        Theme.Add(autoDraftCard, draftFields, 12);
        saveDraft.Background = Theme.Accent;
        saveDraft.Foreground = Theme.Background;
        saveDraft.BorderBrush = Theme.Accent;
        var saveRow = new DockPanel();
        DockPanel.SetDock(saveDraft, Dock.Left);
        saveRow.Children.Add(saveDraft);
        draftResult.Margin = new Thickness(12, 0, 0, 0);
        draftResult.VerticalAlignment = VerticalAlignment.Center;
        saveRow.Children.Add(draftResult);
        Theme.Add(autoDraftCard, saveRow, 14);
        void UpdateDraftAdvice(bool updatePick = false)
        {
            if (!suggestions.IsExpanded && !updatePick) return;
            draftAdvice.Children.Clear();
            int[] ids(TextBox input) => input.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(catalog.Search).OfType<Hero>().Select(hero => hero.Id).Distinct().ToArray();
            var context = new DraftContext(null, ids(allyInput), ids(enemyInput),
                banQueue.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(catalog.Search).OfType<Hero>().Select(hero => hero.Id).Append(
                        pickHero.SelectedItem is Hero chosen ? chosen.Id : -1).Where(id => id > 0).Distinct().ToArray(), true);
            var role = (Position)(draftRole?.SelectedIndex ?? 0);
            var pickOptions = intel.RecommendAutopick(context, role,
                coach.History.Latest is { Matches: >= 5 } history ? history : null);
            var banOptions = intel.SuggestBans(context, role,
                pickHero.SelectedItem is Hero selectedPick ? selectedPick.Id : null);
            if (suggestions.IsExpanded)
            {
                ShowHeroChoices(Loc.T("Best pick targets", "Найкращі цілі для піку"), pickOptions.Select(option => new CounterPick(
                    catalog.Find("npc_dota_hero_" + option.Hero)!, option.Reason, option.Score, option.Evidence)), true);
                ShowHeroChoices(Loc.T("Priority ban targets", "Пріоритетні цілі для бану"), banOptions, false);
            }
            if (updatePick && pickOptions.Length > 0)
                pickHero.SelectedItem = heroes.FirstOrDefault(hero => AutoDraft.Key(hero) == pickOptions[0].Hero);
        }
        var typing = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(160) };
        typing.Tick += (_, _) => { typing.Stop(); UpdateDraftAdvice(); };
        suggestions.Expanded += (_, _) => UpdateDraftAdvice();
        suggestions.Collapsed += (_, _) => typing.Stop();
        Closed += (_, _) => typing.Stop();
        banQueue.TextChanged += (_, _) =>
        {
            draftResult.Text = "";
            typing.Stop();
            if (suggestions.IsExpanded) typing.Start();
        };
        allyInput.TextChanged += (_, _) => UpdateDraftAdvice(updatePick: true);
        enemyInput.TextChanged += (_, _) => UpdateDraftAdvice(updatePick: true);
        draftRole.SelectionChanged += (_, _) => UpdateDraftAdvice(updatePick: true);
        Theme.Add(recommendations, draftAdvice, 9);
        pickHero.SelectionChanged += (_, _) => { draftResult.Text = ""; UpdateDraftAdvice(); };
        var calibrate = Theme.Button(Loc.T("Calibrate", "Калібрувати"), () =>
        {
            autoStarterBuy.Cancel();
            if (target.SelectedIndex is >= 0 and int i && i < targets.Length) autoDraft.Arm(targets[i]);
            autoDraftStatus.Text = autoDraft.Status;
        });
        var cancelDraft = Theme.Button(Loc.T("Cancel", "Скасувати"), () => { autoDraft.Cancel(); autoDraftStatus.Text = autoDraft.Status; });
        var calibration = new StackPanel();
        Theme.Add(calibration, Wrap(target, calibrate, cancelDraft), 8);
        Theme.Add(calibration, Theme.Label(Loc.T("In Dota, record the portrait, hero name, active button text, and phase title. Press Ctrl+Alt+F9 on each point and move the cursor away. For auto-ban, calibrate every hero in the queue.", "У Dota запиши портрет, ім'я, текст активної кнопки та заголовок фази. Натискай Ctrl+Alt+F9 на кожній точці й прибирай курсор. Для автобану підготуй усіх героїв у черзі."), 12, Theme.Muted), 6);
        var advancedDraft = new StackPanel();
        Theme.Add(advancedDraft, suggestions);
        Theme.Add(advancedDraft, new Expander
        {
            Header = Loc.T("Draft calibration", "Калібрування драфту"),
            Foreground = Theme.Text,
            Content = calibration
        }, 8);
        var recent = Theme.Label("", 12, Theme.Muted);
        recent.FontFamily = new FontFamily("Consolas");
        var diagnostics = new StackPanel();
        var diagnosticsExpander = new Expander { Header = Loc.T("Draft diagnostics", "Що сталося в драфті"), Foreground = Theme.Text, Content = diagnostics };
        void UpdateDiagnostics() => recent.Text = string.IsNullOrEmpty(autoDraft.Recent)
            ? Loc.T("Recognition steps and click results will appear here once draft starts.", "Після початку драфту тут з'являться етапи розпізнавання та результати кліків.") : autoDraft.Recent;
        var copyDiagnostics = Theme.Button(Loc.T("Copy log", "Копіювати журнал"), () => JournalIO(() =>
        {
            UpdateDiagnostics();
            Clipboard.SetText(recent.Text);
        }));
        Theme.Add(diagnostics, copyDiagnostics, 5);
        Theme.Add(diagnostics, new ScrollViewer { MaxHeight = 220, Content = recent,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, 6);
        diagnosticsExpander.Expanded += (_, _) => UpdateDiagnostics();
        automationTimer.Tick += (_, _) =>
        {
            if (diagnosticsExpander.IsExpanded && selectedSection == 2 && recent.Text != autoDraft.Recent && autoDraft.Recent.Length != 0)
                UpdateDiagnostics();
        };
        autoDraftStatus.Padding = new Thickness(12, 9, 12, 9);
        Theme.Add(autoDraftCard, new Border { Background = Theme.Background, CornerRadius = new CornerRadius(8),
            BorderBrush = Theme.Edge, BorderThickness = new Thickness(1), Child = autoDraftStatus }, 11);
        Theme.Add(advancedDraft, diagnosticsExpander, 8);

        Theme.Add(sections[2], Theme.Panel(autoDraftCard, new Thickness(18)), 5);

        var queueCard = new StackPanel();
        Theme.Add(queueCard, Theme.Label(Loc.T("Match queue", "Пошук матчу"), 16, Theme.Text, true));
        Theme.Add(queueCard, Check(Loc.T("Auto-accept match invite", "Автоприйняття знайденого матчу"), prefs.AutoAccept, value => prefs.AutoAccept = value), 9);
        Theme.Add(queueCard, autoAcceptStatus, 5);
        Theme.Add(queueCard, Theme.Label(Loc.T("Keep Dota 2 in the foreground or enable bring-to-front on match found.", "Залиш Dota 2 на передньому плані або ввімкни показ вікна під час пошуку матчу."), 12, Theme.Muted), 4);
        Theme.Add(sections[2], Theme.Panel(queueCard, new Thickness(16)), 12);
        Theme.Add(sections[2], advancedDraft, 12);

        var openingCard = new StackPanel();
        Theme.Add(openingCard, Theme.Label(Loc.T("Opening & lane", "Старт і лінія"), 17, Theme.Text, true));
        openingLane = Choice([Loc.T("By role", "За роллю"), Loc.T("Safelane", "Легка"), Loc.T("Mid", "Мід"), Loc.T("Offlane", "Складна")], 0, _ => Refresh());
        openingLane.Width = 165;
        Theme.Add(openingCard, Theme.Row(Theme.Label(Loc.T("My lane", "Моя лінія"), 12, Theme.Muted), openingLane), 8);
        Theme.Add(openingCard, openingStatus, 6);
        var starterSettings = new StackPanel();
        Theme.Add(starterSettings, Check(Loc.T("Buy starting items automatically", "Купувати стартовий набір автоматично"), prefs.AutoStartingBuy,
            autoStarterBuy.SetEnabled));
        var starterItems = DraftInput(Loc.T("Leave empty for Coach recommendations or enter comma-separated items.", "Залиш порожнім для рекомендацій Coach або введи предмети через кому."));
        starterItems.Text = string.Join(", ", (prefs.StarterLoadout ?? []).Select(key => catalog.Data.Items.GetValueOrDefault(key)?.Name ?? key));
        System.Windows.Automation.AutomationProperties.SetName(starterItems, Loc.T("Custom starting loadout", "Власний стартовий набір"));
        var starterResult = Theme.Feedback();
        string[]? ReadStarter()
        {
            var keys = starterItems.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(name => catalog.Data.Items.FirstOrDefault(pair => name.Equals(pair.Key, StringComparison.OrdinalIgnoreCase)
                    || name.Equals(pair.Value.Name, StringComparison.OrdinalIgnoreCase)).Key).ToArray();
            if (keys.Length <= 6 && keys.All(key => key is not null)) return keys;
            starterResult.Text = Loc.T("Enter up to six items. Check English item names.", "Вкажи до шести предметів. Перевір англійські назви.");
            return null;
        }
        var saveStarter = Theme.Button(Loc.T("Save pack", "Зберегти набір"), () =>
        {
            if (ReadStarter() is not { } keys) return;
            prefs.StarterLoadout = keys;
            Save();
            starterResult.Text = keys.Length == 0 ? Loc.T("Using Coach recommended pack.", "Обрано набір із підказки Coach.")
                : keys.All(autoStarterBuy.Layout.Items.ContainsKey)
                    ? Loc.T($"Custom pack saved · {keys.Sum(key => catalog.Data.Items[key].Cost)} gold.", $"Власний набір збережено · {keys.Sum(key => catalog.Data.Items[key].Cost)} золота.")
                    : Loc.T("Pack saved. Record missing icons in shop calibration.", "Набір збережено. Запиши відсутні значки в калібруванні магазину.");
        });
        Theme.Add(starterSettings, Theme.Label(Loc.T("Custom pack separated by commas. Leave empty to use Coach recommendations.", "Власний набір через кому. Порожнє поле залишає набір із підказки."), 12, Theme.Muted), 7);
        Theme.Add(starterSettings, starterItems, 5);
        Theme.Add(starterSettings, saveStarter, 6);
        Theme.Add(starterSettings, starterResult, 4);
        var shopCalibration = new StackPanel();
        Theme.Add(shopCalibration, Theme.Label(Loc.T("In strategy time, leave inventory empty. Record the shop header, six slots, and item icons. Press Ctrl+Alt+F9 on each point and move the cursor away.", "У плануванні залиш інвентар порожнім. Запиши заголовок магазину, шість слотів і значки. Для кожної точки натисни Ctrl+Alt+F9 і прибери курсор."), 12, Theme.Muted), 5);
        var calibrateShop = Theme.Button(Loc.T("Record shop", "Записати магазин"), () =>
        {
            if (ReadStarter() is not { } keys) return;
            autoDraft.Cancel();
            autoStarterBuy.Arm(keys.Length > 0 ? keys : AutomationPresets.Starter.Items.Keys.ToArray());
            starterStatus.Text = autoStarterBuy.Status;
        });
        var cancelShop = Theme.Button(Loc.T("Cancel", "Скасувати"), () => { autoStarterBuy.Cancel(); starterStatus.Text = autoStarterBuy.Status; });
        var resetShop = Theme.Button(Loc.T("Reset preset", "Повернути пресет"), () =>
        {
            autoStarterBuy.Cancel();
            prefs.StarterShop = null;
            Save();
            starterResult.Text = Loc.T("Enabled 1920×1080 shop preset (RU client).", "Увімкнено пресет магазину 1920×1080 (RU-інтерфейс).");
        });
        Theme.Add(shopCalibration, Wrap(calibrateShop, cancelShop, resetShop), 8);
        Theme.Add(starterSettings, new Expander { Header = Loc.T("Shop calibration", "Калібрування магазину"), Foreground = Theme.Text, Content = shopCalibration }, 8);
        Theme.Add(starterSettings, starterStatus, 6);
        Theme.Add(openingCard, Theme.Panel(starterSettings, new Thickness(12)), 9);
        Theme.Add(sections[5], openingCard, 6);
        Theme.Add(sections[5], matchCard, 18);

        Theme.Add(deathCard, Theme.Label(Loc.T("Why did you die?", "Чому ти загинув?"), 17, Theme.Text, true));
        deathAuto = Theme.Button(Loc.T("Auto", "Авто"), () => ChangeDeathCause(null));
        deathAuto.ToolTip = Loc.T("Return to automatic threat detection", "Повернутися до автоматичної оцінки загроз");
        foreach (var cause in Enum.GetValues<DeathCause>())
            deathButtons.Add(cause, Theme.Button(cause.Label(), () => ChangeDeathCause(cause)));
        Theme.Add(deathCard, Wrap([.. deathButtons.Values, deathAuto]), 8);
        Theme.Add(deathCard, deathStatus, 6);
        Theme.Add(sections[5], deathCard, 18);

        var preview = new StackPanel();
        demoHero = Theme.Combo(catalog.Data.Heroes.OrderBy(x => x.Name).ToArray());
        demoHero.Width = 165;
        demoHero.VerticalAlignment = VerticalAlignment.Center;
        demoHero.SelectedItem = catalog.Find("npc_dota_hero_axe");
        demoHero.SelectionChanged += (_, _) => Refresh();
        var demoButton = Theme.Button(Loc.T("Match demo", "Демо матчу"), () => { });
        var startButton = Theme.Button(Loc.T("Opening demo", "Демо старту"), () => { });
        var draftButton = Theme.Button(Loc.T("Draft demo", "Демо драфту"), () => { });
        var urgentButton = Theme.Button(Loc.T("Urgent", "Термінове"), () => { });
        void SetDemo(bool match, bool draft, bool urgent = false, bool opening = false)
        {
            demo = match;
            demoOpening = opening;
            draftDemo = draft;
            urgentDemo = urgent;
            demoButton.Content = match && !opening ? Loc.T("Stop demo", "Завершити демо") : Loc.T("Match demo", "Демо матчу");
            startButton.Content = opening ? Loc.T("Stop opening demo", "Завершити демо старту") : Loc.T("Opening demo", "Демо старту");
            draftButton.Content = draft ? Loc.T("Stop demo", "Завершити демо") : Loc.T("Draft demo", "Демо драфту");
            urgentButton.Content = urgent ? Loc.T("Stop", "Завершити") : Loc.T("Urgent", "Термінове");
            if (match || draft || urgent) SetPanel(true);
            Refresh();
        }
        demoButton.Click += (_, _) =>
        {
            SetDemo(!demo || demoOpening, false);
        };
        startButton.Click += (_, _) => SetDemo(!demoOpening, false, opening: !demoOpening);
        draftButton.Click += (_, _) => SetDemo(false, !draftDemo);
        urgentButton.Click += (_, _) =>
        {
            SetDemo(false, false, !urgentDemo);
            if (urgentDemo && prefs.Voice && prefs.UrgentVoice)
                panelStatus.Text = voice.Play("stick", prefs.Volume) ?? Loc.T("Urgent tip demo.", "Демо термінової підказки.");
        };
        Theme.Add(preview, Theme.Label(Loc.T("Test overlay tip", "Перевірити підказку"), 14, Theme.Text, true));
        Theme.Add(preview, Wrap(demoHero, demoButton, draftButton, urgentButton), 8);
        Theme.Add(preview, startButton, 6);
        
        Theme.Add(sections[0], preview, 20);

        var gameCard = new StackPanel();
        Theme.Add(gameCard, Theme.Label(Loc.T("Dota 2 connection", "Підключення Dota 2"), 16, Theme.Text, true));
        Theme.Add(gameCard, Theme.Label(Loc.T("Steam launch option  ·  -gamestateintegration", "Параметр запуску в Steam  ·  -gamestateintegration"), 12, Theme.Muted), 5);
        Theme.Add(gameCard, setupMessage, 4);
        Theme.Add(gameCard, Wrap(Theme.Button(Loc.T("Configure Dota 2", "Налаштувати Dota 2"), ConfigureGame), Theme.Button(Loc.T("Copy launch option", "Копіювати параметр"), CopyOption)), 8);
        Theme.Add(sections[6], Theme.Panel(gameCard, new Thickness(16)), 14);


        var timersDemoButton = Theme.Button(Loc.T("Timers demo", "Демо таймерів"), () => { });
        timersDemoButton.Click += (_, _) =>
        {
            toolsPreview = toolsPreview is null ? TrainerDemo() : null;
            timersDemoButton.Content = toolsPreview is null ? Loc.T("Timers demo", "Демо таймерів") : Loc.T("Exit demo", "Вийти з демо");
            toolsRefresh = default;
            Refresh();
        };
        var controls = Wrap(
            Check(Loc.T("Upcoming objective on card", "Найближча ціль на картці"), prefs.ObjectiveHud, value => prefs.ObjectiveHud = value),
            Check(Loc.T("Turbo timings", "Таймінги Turbo"), prefs.TurboTimers, value => { prefs.TurboTimers = value; toolsRefresh = default; }),
            timersDemoButton);
        var playerCard = new StackPanel();
        Theme.Add(playerCard, Theme.Label(Loc.T("Your profile", "Твій профіль"), 17, Theme.Text, true));
        var learn = Check(Loc.T("Learn from past matches", "Враховувати минулі матчі"), prefs.UsePlayHistory, value =>
        {
            prefs.UsePlayHistory = coach.UseHistory = value;
            toolsRefresh = default;
            if (value) _ = ReloadPlayHistory();
        });
        var reload = Theme.Button(Loc.T("Refresh history", "Оновити історію"), () => { _ = ReloadPlayHistory(); });
        Theme.Add(playerCard, Wrap(learn, reload), 8);
        Theme.Add(playerCard, historyStatus, 6);
        var resultsPanel = new StackPanel();
        historyMatches.MinWidth = 240;
        historyMatches.MaxWidth = 560;
        historyMatches.SelectionChanged += (_, _) => UpdateResultButtons();
        markWin = Theme.Button(Loc.T("Victory", "Перемога"), () => SaveMatchOutcome(true));
        markLoss = Theme.Button(Loc.T("Defeat", "Поразка"), () => SaveMatchOutcome(false));
        Theme.Add(resultsPanel, historyMatches, 6);
        Theme.Add(resultsPanel, Theme.Row(markWin, markLoss), 5);
        UpdateResultButtons();
        Theme.Add(resultsPanel, Theme.Label(Loc.T("If the match end was not recorded, mark the outcome manually. Confirmed results are protected from overwriting.", "Якщо кінець гри не записався, познач результат вручну. Підтверджені результати захищено від перезапису."), 12, Theme.Muted), 4);
        var buildPanel = new StackPanel();
        buildHero = Theme.Combo(catalog.Data.Heroes.OrderBy(hero => hero.Name).ToArray(), 0);
        buildHero.MinWidth = 160;
        buildItems = new TextBox
        {
            Background = Theme.Background, Foreground = Theme.Text, BorderBrush = Theme.Edge,
            Padding = new Thickness(8, 6, 8, 6), FontSize = 13, MinHeight = 32, MaxLength = 180,
            ToolTip = Loc.T("Item names in purchase order, separated by commas. Empty restores the default build.", "Назви предметів по порядку, через кому. Порожнє поле повертає звичайну збірку.")
        };
        buildHero.SelectionChanged += (_, _) => ReadBuildEditor();
        ReadBuildEditor();
        Theme.Add(buildPanel, Wrap(buildHero, Theme.Button(Loc.T("Save build", "Зберегти білд"), SaveBuildEditor)), 7);
        Theme.Add(buildPanel, buildItems, 5);
        Theme.Add(buildPanel, buildStatus, 5);
        Theme.Add(sections[4], controls, 6);
        Theme.Add(sections[4], toolsNotice, 6);
        Theme.Add(sections[4], toolsRows, 10);
        Theme.Add(sections[4], copyReport, 10);
        Theme.Add(playerCard, new Expander { Header = Loc.T("Match results", "Результати матчів"), Foreground = Theme.Text, Content = resultsPanel }, 10);
        Theme.Add(playerCard, new Expander { Header = Loc.T("My hero build", "Мій білд на героя"), Foreground = Theme.Text, Content = buildPanel }, 6);
        Theme.Add(sections[4], Theme.Panel(playerCard, new Thickness(16)), 16);

        Theme.Add(page, panelStatus, 13);
        var rootHost = new Grid();
        rootHost.Children.Add(shell);
        if (!prefs.Welcomed && Application.Current?.MainWindow is null)
        {
            var splashLayer = new Grid
            {
                Background = Theme.Background,
                Cursor = Cursors.Hand,
                Focusable = true
            };
            var wordPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var word = Loc.T("Welcome", "Вітаю");
            for (int i = 0; i < word.Length; i++)
            {
                var ch = new TextBlock
                {
                    Text = word[i].ToString(),
                    FontSize = 36,
                    FontWeight = FontWeights.Bold,
                    Foreground = Theme.Text,
                    Opacity = Theme.MotionEnabled ? 0 : 1
                };
                if (Theme.MotionEnabled)
                {
                    var anim = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(320))
                    {
                        BeginTime = TimeSpan.FromMilliseconds(i * 90),
                        EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
                    };
                    ch.BeginAnimation(OpacityProperty, anim);
                }
                wordPanel.Children.Add(ch);
            }
            splashLayer.Children.Add(wordPanel);
            rootHost.Children.Add(splashLayer);
            var splashTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Theme.MotionEnabled ? 2500 : 400) };
            void DismissSplash()
            {
                splashTimer.Stop();
                if (!prefs.Welcomed) { prefs.Welcomed = true; Save(); }
                rootHost.Children.Remove(splashLayer);
            }
            splashTimer.Tick += (_, _) => DismissSplash();
            splashLayer.MouseLeftButtonDown += (_, _) => DismissSplash();
            splashLayer.TouchDown += (_, _) => DismissSplash();
            PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && rootHost.Children.Contains(splashLayer)) { DismissSplash(); e.Handled = true; } };
            Loaded += (_, _) => splashTimer.Start();
        }
        Content = rootHost;
        Activated += (_, _) => SyncPlacement();
        setupMessage.Text = prefs.GamePath is null
            ? Loc.T("Click 'Configure Dota 2' to install the config.", "Натисни «Налаштувати Dota 2», щоб встановити конфіг.")
            : Loc.T("For the in-game card, select 'Borderless Window' display mode.", "Для картки поверх гри обери режим «Вікно без рамки».");
        panelStatus.Text = Loc.T("Ctrl+Shift+F9  ·  show or hide card", "Ctrl+Shift+F9  ·  показати або приховати картку");
        timer.Tick += (_, _) => Refresh();
        automationTimer.Tick += (_, _) => PollAutomation();
        Loaded += (_, _) =>
        {
            hwnd = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(hwnd)?.AddHook(OnMessage);
            hotkey = RegisterHotKey(hwnd, 1, 0x4006, 0x78);
            if (!hotkey) panelStatus.Text = Loc.T("Ctrl+Shift+F9 is already in use. You can toggle the card with the button.", "Ctrl+Shift+F9 вже зайнято. Картку можна відкрити кнопкою.");
            if (prefs.Overlay) SetPanel(true);
            timer.Start();
            automationTimer.Start();
            Refresh();
            if (prefs.UsePlayHistory) _ = ReloadPlayHistory();
            PlayEntrance();
        };
        Closed += (_, _) =>
        {
            JournalIO(journal.End);
            timer.Stop();
            automationTimer.Stop();
            if (sliderSave.IsEnabled) { sliderSave.Stop(); Save(); }
            overlay.Close();
            if (hotkey) UnregisterHotKey(hwnd, 1);
            voice.Dispose();
        };
        Refresh();
    }

    private string? ActiveRecording()
    {
        if (receiver?.Latest is { State: not null } packet && DateTime.UtcNow - packet.Seen < TimeSpan.FromSeconds(13))
            return replay.CurrentPath;
        return null;
    }

    private static WrapPanel Wrap(params FrameworkElement[] controls)
    {
        var panel = new WrapPanel();
        foreach (var control in controls)
        {
            control.Margin = new Thickness(0, 0, 7, 4);
            panel.Children.Add(control);
        }
        return panel;
    }

    private static StackPanel Labeled(string label, FrameworkElement control, double width)
    {
        var field = new StackPanel { Width = width };
        Theme.Add(field, Theme.Label(label, 12, Theme.Muted));
        Theme.Add(field, control, 4);
        return field;
    }

    private static ComboBox Choice(string[] options, int index, Action<int> changed)
    {
        var box = Theme.Combo(options, index);
        box.SelectionChanged += (_, _) => { if (box.SelectedIndex >= 0) changed(box.SelectedIndex); };
        return box;
    }

    private CheckBox Check(string label, bool initial, Action<bool> changed, bool stopAudio = false)
    {
        var option = new CheckBox
        {
            Content = Theme.Label(label, 12), IsChecked = initial, Foreground = Theme.Text,
            Template = Theme.CheckFace, MinHeight = 34, Cursor = Cursors.Hand,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        System.Windows.Automation.AutomationProperties.SetName(option, label);
        void Apply()
        {
            changed(option.IsChecked == true);
            if (stopAudio && option.IsChecked != true) voice.Stop();
            Save();
            Refresh();
        }
        option.Checked += (_, _) => Apply();
        option.Unchecked += (_, _) => Apply();
        return option;
    }

    private void ScheduleSliderSave()
    {
        sliderSave.Stop();
        sliderSave.Start();
    }

    private void Save()
    {
        try { prefs.Save(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { setupMessage.Text = Loc.T("Settings were not saved. ", "Налаштування не збережено. ") + error.Message; }
    }

    private void CopyOption()
    {
        try
        {
            Clipboard.SetText("-gamestateintegration");
            setupMessage.Text = Loc.T("Copied. Add the option in Steam → Dota 2 → Properties.", "Скопійовано. Додай параметр у Steam → Dota 2 → Властивості.");
        }
        catch (ExternalException) { setupMessage.Text = Loc.T("Clipboard is busy. The option is shown above.", "Буфер обміну зайнятий. Параметр вказано вище."); }
    }

    private void CopyMatchReport()
    {
        try
        {
            Clipboard.SetText(tools.Report());
            panelStatus.Text = Loc.T("Review copied.", "Розбір скопійовано.");
        }
        catch (ExternalException) { panelStatus.Text = Loc.T("Clipboard is busy.", "Буфер обміну зайнятий."); }
    }

    private void ReadJournalPreferences()
    {
        coachingStyle = journal.ReadStyle();
        coach.OverpricedPurchases = journal.ReadOverpricedPurchases();
    }

    private async Task ReloadPlayHistory()
    {
        if (historyLoading || !coach.UseHistory) return;
        historyLoading = true;
        historyRead = DateTime.UtcNow;
        historyError = null;
        var packet = receiver?.Latest;
        bool active = packet?.State is not null && DateTime.UtcNow - packet.Value.Seen <= TimeSpan.FromSeconds(13);
        var activePath = active ? replay.CurrentPath : null;
        var matchId = active ? packet?.Draft?.MatchId : null;
        try
        {
            coach.History = await Task.Run(() => PlayHistory.Load(MatchReplay.DefaultFolder, catalog, activePath, DateTime.UtcNow, matchId));
            var selected = (historyMatches.SelectedItem as ComboBoxItem)?.Tag as RecordedGame;
            historyMatches.ItemsSource = coach.History.RecentGames.Where(game => MatchResults.ValidId(game.MatchId)
                && MatchResults.ValidSide(game.Side)).Select(game => new ComboBoxItem
                {
                    Content = $"{game.At.ToLocalTime():dd.MM HH:mm} · {catalog.Find(game.Hero)?.Name} · " +
                        (game.Won is true ? Loc.T("victory", "перемога") : game.Won is false ? Loc.T("defeat", "поразка") : Loc.T("outcome unknown", "результат невідомий")), Tag = game
                }).ToArray();
            historyMatches.SelectedIndex = 0;
            if (selected is not null)
                foreach (ComboBoxItem item in historyMatches.Items)
                    if ((item.Tag as RecordedGame)?.MatchId == selected.MatchId) historyMatches.SelectedItem = item;
            UpdateResultButtons();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            historyError = Loc.T($"Could not read history. {error.Message}", $"Не вдалося прочитати історію. {error.Message}");
        }
        finally
        {
            historyLoading = false;
            toolsRefresh = default;
            if (IsLoaded) Refresh();
        }
    }

    private void UpdateResultButtons()
    {
        bool editable = (historyMatches.SelectedItem as ComboBoxItem)?.Tag is RecordedGame { Won: null };
        if (markWin is not null) markWin.IsEnabled = editable;
        if (markLoss is not null) markLoss.IsEnabled = editable;
    }

    private void SaveMatchOutcome(bool won)
    {
        if ((historyMatches.SelectedItem as ComboBoxItem)?.Tag is not RecordedGame { MatchId: not null, Side: not null, Won: null } game) return;
        try
        {
            MatchResults.SaveManual(MatchReplay.DefaultFolder, game.MatchId, game.Side, won);
            _ = ReloadPlayHistory();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { historyError = Loc.T($"Result not saved: {error.Message}", $"Результат не збережено: {error.Message}"); toolsRefresh = default; }
    }

    private void ReadBuildEditor()
    {
        if (buildHero.SelectedItem is not Hero hero) return;
        buildItems.Text = prefs.PersonalBuilds.TryGetValue(hero.Key, out var keys) && keys is not null
            ? string.Join(", ", keys.Where(catalog.Data.Items.ContainsKey).Select(key => catalog.Data.Items[key].Name)) : "";
        buildStatus.Text = Loc.T("Enter items in purchase order, separated by commas.", "Введи предмети в порядку покупки через кому.");
    }

    private void SaveBuildEditor()
    {
        if (buildHero.SelectedItem is not Hero hero) return;
        var keys = new List<string>();
        foreach (var name in buildItems.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var match = catalog.Data.Items.FirstOrDefault(pair => pair.Value.Cost > 0
                && (pair.Key.Equals(name, StringComparison.OrdinalIgnoreCase) || pair.Value.Name.Equals(name, StringComparison.OrdinalIgnoreCase)));
            if (match.Key is null) { buildStatus.Text = Loc.T($"Item '{name}' was not found in the catalog.", $"Предмет «{name}» не знайдено в каталозі."); return; }
            if (!keys.Contains(match.Key)) keys.Add(match.Key);
        }
        if (keys.Count == 0) prefs.PersonalBuilds.Remove(hero.Key);
        else prefs.PersonalBuilds[hero.Key] = keys.ToArray();
        Save();
        ReadBuildEditor();
        buildStatus.Text = keys.Count == 0 ? Loc.T($"Default build restored for {hero.Name}.", $"Для {hero.Name} відновлено звичайний підбір.")
            : Loc.T($"Build saved for {hero.Name}. Urgent defensive buys still take priority.", $"Білди для {hero.Name} збережено. Термінові захисні покупки враховуються раніше черги.");
    }

    private void ShowPlayProfile(Status? state)
    {
        if (!coach.UseHistory) { historyStatus.Text = Loc.T("History-based recommendations are disabled.", "Підбір за записами вимкнено."); return; }
        if (historyLoading) { historyStatus.Text = Loc.T("Reading local recordings.", "Читаю локальні записи."); return; }
        if (historyError is not null) { historyStatus.Text = historyError; return; }
        if (receiver?.ResultError is { } resultError) { historyStatus.Text = resultError; return; }
        var latest = coach.History.Latest;
        var profile = state is null ? latest : coach.Profile(state, toolsRole);
        if (profile is null)
        {
            historyStatus.Text = coach.History.Matches == 0 ? Loc.T("Waiting for recorded matches.", "Очікую записи зіграних матчів.")
                : Loc.T($"{coach.History.Matches} matches in history. No recordings for this hero and role yet.", $"В історії {coach.History.Matches} матчів. Для поточного героя й ролі поки немає записів.");
            return;
        }
        var hero = catalog.Find(profile.Hero);
        string mode = profile.Turbo == true ? "Turbo" : profile.Turbo == false ? Loc.T("normal", "звичайні") : Loc.T("mode unspecified", "режим не вказано");
        var lines = new List<string> { Loc.T($"Total: {coach.History.Matches} matches · {coach.History.Wins}W / {coach.History.Losses}L", $"Усього: {coach.History.Matches} матчів · {coach.History.Wins} пер. / {coach.History.Losses} пор."),
            Loc.T($"{hero?.Name ?? profile.Hero} · {PositionText(new(profile.Role, "", null, Threat.Auto, ""))} · {profile.Matches} matches · {mode}", $"{hero?.Name ?? profile.Hero} · {PositionText(new(profile.Role, "", null, Threat.Auto, ""))} · {profile.Matches} матч. · {mode}"),
            Loc.T($"On this hero & role: {profile.Wins}W / {profile.Losses}L · outcome unknown: {profile.Unknown}", $"На цьому герої й ролі: {profile.Wins} пер. / {profile.Losses} пор. · результат невідомий: {profile.Unknown}") };
        if (profile.Items.Length > 0)
            lines.Add(Loc.T("In recordings (W / L) · ", "У записах (пер. / пор.) · ") + string.Join(" · ", profile.Items.Take(4)
                .Select(item => $"{catalog.Data.Items[item.Key].Name} ({item.Wins}/{item.Losses})")));
        else lines.Add(Loc.T("Not enough recordings for a recurring build yet.", "Для повторюваного білду поки замало записів."));
        lines.Add(Loc.T("Purchase frequency alone does not influence advice. Outcomes with and without an item at a similar minute are compared; at least 2 matches per group are required.", "Частота покупки сама по собі не впливає на пораду. Порівнюю результати з предметом і без нього на близькій хвилині; потрібно щонайменше 2 гри в кожній групі."));
        if (state?.Seconds is int clock && state.RecentFarmRate is double current && profile.FarmAt(clock) is { } baseline)
            lines.Add(Loc.T($"Last hits/min · now {current:0.0} · your median {baseline.PerMinute:0.0} over {baseline.Matches} matches", $"Добивання за хвилину · зараз {current:0.0} · твоя медіана {baseline.PerMinute:0.0} за {baseline.Matches} матч."));
        else if (profile.EarlyFarm is { } early)
            lines.Add(Loc.T($"Last hits/min by 12:00 · median {early.PerMinute:0.0} over {early.Matches} matches", $"Добивання за хвилину до 12:00 · медіана {early.PerMinute:0.0} за {early.Matches} матч."));
        historyStatus.Text = string.Join(Environment.NewLine, lines);
    }

    private void RefreshTools(Status? state, Advice? advice)
    {
        if (selectedSection != 4 || DateTime.UtcNow - toolsRefresh < TimeSpan.FromMilliseconds(750)) return;
        toolsRefresh = DateTime.UtcNow;
        ShowPlayProfile(state);
        int cursor = 0;
        copyReport.IsEnabled = tools.HasReport;
        if (toolsPreview is { } demoState)
        {
            state = demoState;
            var hero = catalog.Find(demoState.Hero)!;
            advice = coach.Explain(hero, demoState, Position.Mid, Threat.Auto);
        }
        bool turbo = state?.Turbo ?? prefs.TurboTimers;
        string mode = turbo ? "Turbo" : Loc.T("Normal match", "Звичайний матч");
        toolsNotice.Text = state?.Seconds is int clock
            ? $"{(toolsPreview is null ? Loc.T("Game time", "Ігровий час") : Loc.T("Demo", "Демо"))} {MatchTools.Clock(clock)} · {mode} · 7.42"
            : Loc.T("Timers will start once Dota sends the match clock.", "Таймери почнуть відлік, коли Dota надішле час матчу.");
        if (state?.Seconds is int seconds)
        {
            AddRows(Loc.T("Map objectives", "Цілі на карті"), tools.Timers(seconds, turbo));
            AddRows(Loc.T("Live stats", "Під час гри"), tools.Live(state, advice));
        }
        if (toolsPreview is null) AddRows(Loc.T("Match recap", "Розбір матчу"), tools.Recap());

        if (cursor < toolsRows.Children.Count)
            toolsRows.Children.RemoveRange(cursor, toolsRows.Children.Count - cursor);

        void AddRows(string heading, ToolLine[] rows)
        {
            if (cursor < toolsRows.Children.Count && toolsRows.Children[cursor] is TextBlock title)
                title.Text = heading;
            else
            {
                var label = Theme.Label(heading, 15, Theme.Text, true);
                label.Margin = new Thickness(0, 10, 0, 0);
                toolsRows.Children.Insert(cursor, label);
            }
            cursor++;
            foreach (var line in rows)
            {
                if (cursor < toolsRows.Children.Count && toolsRows.Children[cursor] is Grid existing)
                {
                    var key = (TextBlock)existing.Children[0];
                    var cell = (TextBlock)existing.Children[1];
                    if (key.Text != line.Label) key.Text = line.Label;
                    if (cell.Text != line.Value) cell.Text = line.Value;
                    cell.Foreground = line.Attention ? Theme.Accent : Theme.Text;
                    cursor++;
                    continue;
                }
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(195) });
                grid.ColumnDefinitions.Add(new ColumnDefinition());
                var value = Theme.Label(line.Value, 12, line.Attention ? Theme.Accent : Theme.Text);
                Grid.SetColumn(value, 1);
                grid.Children.Add(Theme.Label(line.Label, 12, Theme.Muted));
                grid.Children.Add(value);
                grid.Margin = new Thickness(0, 5, 0, 0);
                toolsRows.Children.Insert(cursor++, grid);
            }
        }
    }

    private void ConfigureGame()
    {
        try
        {
            var root = GameSetup.Locate();
            if (root is null)
            {
                var picker = new Microsoft.Win32.OpenFolderDialog { Title = Loc.T("Select the dota 2 beta folder", "Вкажи папку dota 2 beta") };
                if (picker.ShowDialog(this) != true) return;
                root = picker.FolderName;
            }
            prefs.Save();
            GameSetup.Install(root, prefs.Token);
            prefs.GamePath = root;
            Save();
            setupMessage.Text = Loc.T("Config installed. Add the launch option above, then restart Dota 2.", "Конфіг встановлено. Додай параметр вище, потім перезапусти Dota 2.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            setupMessage.Text = error.Message;
        }
    }

    private void ShowNeutralPreview()
    {
        var example = catalog.Find("npc_dota_hero_axe")!;
        var snapshot = DemoState(example) with { Items = ["phase_boots", "magic_wand"] };
        previewCard.ShowAdvice("Axe", coach.Explain(example, snapshot, Position.Offlane, Threat.Auto), Loc.T("Offlane", "Офлейн"));
        previewFace.Measure(new Size(340, double.PositiveInfinity));
        showingDemoPreview = false;
    }

    private void ShowDemoPreview(Action<Overlay> render)
    {
        render(overlay);
        render(previewCard);
        previewFace.Measure(new Size(340, double.PositiveInfinity));
        showingDemoPreview = true;
        SyncPlacement();
    }

    private void SyncPlacement()
    {
        if (placementPicker is null || syncingPlacement) return;
        syncingPlacement = true;
        try
        {
            var bounds = viewport.Current();
            var size = overlay.PixelSize(bounds, previewFace.DesiredSize.Height, usePreview: showingDemoPreview);
            bool show = panelOn && bounds.GameWindow && !bounds.Minimized && bounds.CanShowHud(AutoAccept.IsDotaForeground());
            if (show)
            {
                if (!overlay.IsVisible)
                {
                    nint handle = new WindowInteropHelper(overlay).EnsureHandle();
                    OverlayWindowNative.EnablePassThrough(handle);
                    overlay.PositionAt(bounds, size, prefs.Corner, prefs.HudX, prefs.HudY);
                    overlay.Show();
                    OverlayWindowNative.EnablePassThrough(handle);
                    size = overlay.PixelSize(bounds, previewFace.DesiredSize.Height);
                }
                if (!overlay.PositionAt(bounds, size, prefs.Corner, prefs.HudX, prefs.HudY))
                    panelStatus.Text = Loc.T("Could not move card.", "Не вдалося перемістити картку.");
            }
            else if (overlay.IsVisible)
                overlay.Hide();

            placementPicker.Update(bounds, size);
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            overlay.Hide();
            panelStatus.Text = error.Message;
            panelOn = false;
            prefs.Overlay = false;
            toggle.Content = Loc.T("Show card", "Показати картку");
        }
        finally { syncingPlacement = false; }
    }

    private void SetPanel(bool enabled)
    {
        panelOn = enabled;
        SyncPlacement();
        prefs.Overlay = panelOn;
        toggle.Content = panelOn ? Loc.T("Hide card", "Сховати картку") : Loc.T("Show card", "Показати картку");
        Save();
        Refresh();
    }

    private void ChangeDeathCause(DeathCause? cause)
    {
        if (deathTarget is not { } target) return;
        DeathFeedback? note = cause is DeathCause choice && target.State.Seconds is int clock
            ? new(choice, target.State.Hero, target.Session, clock)
            : null;
        if (target.Session.HasValue) liveDeathFeedback = note;
        else demoDeathFeedback = note;
        Refresh();
    }

    private DeathCause? UpdateDeathFeedback(Status? state, long? session)
    {
        deathTarget = state is { Seconds: >= 0 } ? (state, session) : null;
        var note = session.HasValue ? liveDeathFeedback : demoDeathFeedback;
        DeathCause? cause = deathTarget is { } target && note?.AppliesTo(target.State, session) == true
            ? note.Cause : null;
        if (deathTarget.HasValue && cause is null)
        {
            if (session.HasValue) liveDeathFeedback = null;
            else demoDeathFeedback = null;
        }
        foreach (var (choice, button) in deathButtons)
        {
            button.IsEnabled = deathTarget.HasValue;
            button.BorderBrush = choice == cause ? Theme.Accent : Theme.Edge;
        }
        if (deathAuto is not null)
        {
            deathAuto.IsEnabled = deathTarget.HasValue && cause is not null;
            deathAuto.BorderBrush = cause is null ? Theme.Accent : Theme.Edge;
        }
        return cause;
    }

    private void ShowDeathFeedback(DeathCause? cause, Purchase? purchase = null)
    {
        if (cause is not null && purchase is null) return;
        var text = !deathTarget.HasValue ? Loc.T("Available during a match or match demo.", "Доступно під час матчу або в демо матчу.")
            : cause is null || purchase is null ? Loc.T("Pick a cause to recalculate the purchase. In a match, this override lasts two game minutes.", "Обери причину, щоб перерахувати закуп. У матчі уточнення діє дві ігрові хвилини.")
            : Loc.T($"Your call: {cause.Value.Label()}. Suggesting {purchase.Title}.\n{purchase.Purpose ?? purchase.Why}", $"Твоя оцінка: {cause.Value.Label()}. Раджу {purchase.Title}.\n{purchase.Purpose ?? purchase.Why}");
        if (deathStatus.Text != text) deathStatus.Text = text;
    }

    private void ShowOpening(Advice? advice)
    {
        string text = advice?.Laning != true ? Loc.T("The opening plan appears once a hero is picked. Lane state updates from the minimap.", "Стартовий план з'являється після вибору героя. Ситуація на лінії уточнюється за мінікартою.")
            : advice.Buy.Title == Loc.T("Starting items", "Стартовий закуп")
                ? $"{advice.Action}\n{advice.Why}\n{advice.Buy.Detail} · {advice.Buy.Category}\n{advice.Buy.Purpose}"
                : $"{advice.Action}\n{advice.Why}";
        if (openingStatus.Text != text) openingStatus.Text = text;
    }

    private void PollAutomation()
    {
        var packet = receiver?.Latest ?? default;
        var now = DateTime.UtcNow;
        autoAccept.Poll(IsLoaded && prefs.AutoAccept,
            now - packet.Seen < TimeSpan.FromSeconds(13) && (packet.State is not null || packet.Draft?.Drafting == true));
        if (autoAcceptStatus.Text != autoAccept.Status) autoAcceptStatus.Text = autoAccept.Status;
        autoDraft.Poll(packet.Draft, packet.Session, packet.Seen, now,
            !IsLoaded || demo || draftDemo || urgentDemo || autoStarterBuy.Calibrating, Save, packet.State?.Hero);
        if (autoDraftStatus.Text != autoDraft.Status) autoDraftStatus.Text = autoDraft.Status;
    }

    private void Refresh()
    {
        SyncPlacement();
        if (receiver is not null && keyInputs[5] is not null)
        {
            try
            {
                importing = true;
                bindings.Poll(prefs, (i,key) => keyInputs[i].Text = key);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { panelStatus.Text = Loc.T("Keybinds are not available yet.", "Розкладка поки недоступна."); }
            finally { importing = false; }
        }
        var packet = receiver?.Latest ?? default;
        if (IsLoaded && coach.UseHistory && !historyLoading && DateTime.UtcNow - historyRead >= TimeSpan.FromMinutes(2)
            && (packet.State is null || DateTime.UtcNow - packet.Seen >= TimeSpan.FromSeconds(13)))
            _ = ReloadPlayHistory();
        var received = DateTime.UtcNow - packet.Seen < TimeSpan.FromSeconds(13);
        var now = DateTime.UtcNow;
        if (IsLoaded && autoStarterBuy.Calibrating)
            autoStarterBuy.Capture(now, packet.Session, packet.Draft?.Strategy == true && now - packet.Seen < TimeSpan.FromSeconds(2), Save);
        if (starterStatus.Text != autoStarterBuy.Status) starterStatus.Text = autoStarterBuy.Status;
        if (received && packet.Seen > toolsPacket && packet.State is { } live)
        {
            tools.Observe(packet.Session, live);
            toolsPacket = packet.Seen;
        }
        if (packet.Session != observedSession)
        {
            var established = observedSession != 0;
            observedSession = packet.Session;
            liveDeathFeedback = null;
            followup.Reset();
            JournalIO(journal.End);
            if (established)
            {
                enemyInput?.Clear();
                allyInput?.Clear();
                banInput?.Clear();
                if (openingHero is not null) openingHero.SelectedIndex = 0;
                if (openingLane is not null) openingLane.SelectedIndex = 0;
                voice.ResetLive();
            }
        }
        connection.Text = !received ? Loc.T("Waiting for Dota 2", "Очікую Dota 2")
            : packet.Draft?.Drafting == true ? Loc.T("Dota 2 connected · draft", "Dota 2 підключена · драфт")
            : packet.State is null ? Loc.T("Dota 2 connected · waiting for hero", "Dota 2 підключена · очікую героя") : Loc.T("Dota 2 connected · match", "Dota 2 підключена · матч");
        int[] EnteredHeroes(TextBox? input) => input?.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(catalog.Search).OfType<Hero>().Select(hero => hero.Id).Distinct().ToArray() ?? [];
        var draft = received ? packet.Draft : null;
        var alliesInDraft = (draft?.Allies ?? []).Concat(EnteredHeroes(allyInput)).Distinct().Take(5).ToArray();
        var bans = (draft?.Bans ?? []).Concat(EnteredHeroes(banInput)).Distinct().ToArray();
        var manual = EnteredHeroes(enemyInput).Except(alliesInDraft).Take(5).ToArray();
        var enemies = (draft?.Enemies ?? []).Concat(manual).Except(alliesInDraft).Take(5).ToArray();
        var role = (Position)prefs.Role;
        var overrideThreat = (Threat)prefs.Threat;
        var opening = new OpeningContext(enemies, manual, (OpeningLane)(openingLane?.SelectedIndex ?? 0));
        var demoState = demo && demoHero?.SelectedItem is Hero chosenHero ? DemoState(chosenHero) : null;
        if (demoState is not null && demoOpening)
            demoState = demoState with { Seconds = -30, Gold = 600, Items = [], LastHits = 0, Level = 1 };
        var cause = demoState is not null ? UpdateDeathFeedback(demoState, null)
            : UpdateDeathFeedback(received && !draftDemo && !urgentDemo && draft?.Drafting != true ? packet.State : null, packet.Session);
        ShowDeathFeedback(cause);
        string EnemyNames(int[] ids) => string.Join(", ", ids.Select(catalog.Find).OfType<Hero>().Select(x => x.Name));
        contextStatus.Text = enemies.Length > 0
            ? $"{(draft?.Enemies.Length > 0 ? Loc.T("From match", "З гри") : Loc.T("Manual", "Вручну"))} · {EnemyNames(enemies)}"
            : enemyInput?.Text.Length > 0 ? Loc.T("Hero names not recognized. Check English spelling or abbreviations.", "Імена не розпізнано. Перевір англійське написання або скорочення.")
            : Loc.T("You can enter picks manually if the game hasn't sent them yet.", "Піки можна ввести вручну, якщо гра ще їх не передала.");
        if (urgentDemo || draftDemo || demo) EndLiveAudio();
        else if (showingDemoPreview) ShowNeutralPreview();
        if (urgentDemo || draftDemo || demo || !panelOn || !received || packet.State is null) followup.Reset();
        if (urgentDemo || draftDemo || demo || !received || packet.State is null) JournalIO(journal.End);
        if (urgentDemo && catalog.Find("npc_dota_hero_axe") is Hero training)
        {
            RefreshTools(null, null);
            ShowOpening(null);
            var fake = DemoState(training) with
            {
                RecentControls = 2, UnderPressure = true, Health = 19, WandCharges = 12, Items = ["phase_boots", "magic_wand"], ReadyItems = ["magic_wand"]
            };
            var urgentAdvice = coach.Explain(training, fake, Position.Offlane, Threat.Auto);
            ShowDemoPreview(card => card.ShowAdvice(Loc.T("Demo · Axe", "Демо · Axe"), urgentAdvice, Loc.T("Urgent action", "Термінова дія"), prefs.UrgentPanel));
            return;
        }
        if (draftDemo)
        {
            RefreshTools(null, null);
            ShowOpening(null);
            var sample = new DraftContext(null, [18, 5], [12, 59, 44], [], true);
            contextStatus.Text = Loc.T("Demo lineup · ", "Демо складу · ") + EnemyNames(sample.Enemies);
            var picks = intel.Suggest(sample, role);
            ShowDemoPreview(card => card.ShowDraft(true, picks, EnemyNames(sample.Enemies)));
            return;
        }
        if (demoState is not null && catalog.Find(demoState.Hero) is Hero preview)
        {
            var situation = intel.Analyze(preview, demoState, role, overrideThreat, enemies, namedEnemies: manual, cause: cause);
            var previewAdvice = coach.Explain(preview, demoState, situation.Role, situation.Priority, situation.Focus,
                situation.Matchups, cause, opening, coachingStyle);
            ShowOpening(previewAdvice);
            ShowDeathFeedback(cause, previewAdvice.Buy);
            ShowDemoPreview(card => card.ShowAdvice(Loc.T("Demo · ", "Демо · ") + preview.Name, previewAdvice,
                PositionText(situation, includeArea: !previewAdvice.Laning), prefs.UrgentPanel));
            RefreshTools(demoState, null);
            return;
        }
        bool preparing = draft?.Drafting == true;
        var liveState = received ? packet.State : null;
        var manualStarter = openingHero?.SelectedItem as Hero;
        if (draft?.SelectingHero != true && (liveState is null || catalog.Find(liveState.Hero) is null)
            && manualStarter is not null)
        {
            var planned = DemoState(manualStarter) with
            {
                Seconds = -30, Gold = null, Items = [], InventoryKnown = false, Side = draft?.Side,
                X = null, Y = null, Level = 1, LastHits = 0
            };
            var plan = coach.Explain(manualStarter, planned, role, Threat.Auto, opening: opening);
            overlay.ShowAdvice(manualStarter.Name + Loc.T(" · manual opening", " · ручний старт"), plan);
            ShowOpening(plan);
            EndLiveAudio();
            return;
        }
        bool pickedHero = liveState is { } snapshot && catalog.Find(snapshot.Hero) is not null;
        if (draft?.SelectingHero == true || preparing && !pickedHero || !pickedHero && (manual.Length > 0 || alliesInDraft.Length > 0))
        {
            RefreshTools(null, null);
            ShowOpening(null);
            EndLiveAudio();
            var picks = (draft ?? new DraftContext(null, [], [], [], true)) with
                { Allies = alliesInDraft, Enemies = enemies, Bans = bans };
            var recommendations = intel.Suggest(picks, role);
            if (recommendations.Length > 0)
                contextStatus.Text += Environment.NewLine + string.Join(Environment.NewLine,
                    recommendations.Select(pick => $"{pick.Hero.Name} · {pick.Reason}"));
            overlay.ShowDraft(false, recommendations, EnemyNames(enemies));
            return;
        }
        if (!received || packet.State is not Status state || catalog.Find(state.Hero) is not Hero hero)
        {
            RefreshTools(null, null);
            ShowOpening(null);
            overlay.ShowAdvice("Dota Coach", null);
            EndLiveAudio();
            return;
        }
        if (DateTime.UtcNow - packet.Seen > TimeSpan.FromSeconds(3))
            state = state with { Units = null, EnemySightings = null, Gank = null, RescueAlly = null,
                Incoming = false, BaseUnderAttack = false, UnderPressure = false, LossPerSecond = 0, ReadyItems = null,
                SkillPoints = null };
        // The user's existing Turbo switch supplies the mode only when GSI omitted it.
        if (state.Turbo is null && prefs.TurboTimers) state = state with { Turbo = true };
        if (preparing)
            state = state with { Seconds = Math.Min(-1, state.Seconds ?? -1), Alive = true, Paused = false, Side = state.Side ?? draft?.Side };
        var situationLive = intel.Analyze(hero, state, role, overrideThreat, enemies, packet.Session, manual, cause);
        var advice = coach.Explain(hero, state, situationLive.Role, situationLive.Priority, situationLive.Focus,
            situationLive.Matchups, cause, opening, coachingStyle);
        autoStarterBuy.Poll(state, advice.Buy.StarterItems, draft, packet.Session, packet.Seen, now);
        ShowOpening(advice);
        ShowDeathFeedback(cause, advice.Buy);
        if (panelOn) advice = followup.Observe(state, advice, packet.Seen, catalog);
        string matchKey = packet.Draft?.MatchId ?? $"{runId}-{observedSession}";
        bool recordDecisions = panelOn || prefs.Voice && advice.Voice is not null;
        if (recordDecisions || prefs.UsePlayHistory) JournalIO(() =>
            replay.Observe(matchKey, packet.Seen, state, situationLive.Role, situationLive.Priority, advice.Action,
                situationLive.Focus?.Key, advice.Buy.Title, enemies, manual, overrideThreat, cause, opening.Lane, coachingStyle,
                sampleOnly: !recordDecisions));
        advice = ItemBinding.Apply(advice, state, prefs.ItemKeys);
        if (panelOn || (prefs.Voice && advice.Voice is not null && (advice.Urgent ? prefs.UrgentVoice : prefs.OtherVoice))) JournalIO(() => journal.Observe(packet.Draft?.MatchId ?? $"{runId}-{observedSession}", state, advice,
            situationLive.Role, situationLive.Priority));
        else JournalIO(journal.End);
        var elapsed = state.Seconds is int seconds
            ? " · " + (seconds < 0 ? "−" : "") + TimeSpan.FromSeconds(Math.Abs((long)seconds)).ToString(@"mm\:ss") : "";
        contextStatus.Text += Environment.NewLine + $"{PositionText(situationLive)} · {situationLive.RoleEvidence}"
            + Environment.NewLine + situationLive.ThreatEvidence;
        if (situationLive.Focus is Hero opponent)
            contextStatus.Text += Environment.NewLine + catalog.Matchup(opponent).Tactic;
        if (state.SeenEnemies is { Length: > 0 } seen)
            contextStatus.Text += Environment.NewLine + Loc.T("Seen in match · ", "Бачили в матчі · ") + string.Join(", ", seen.Select(catalog.Find).OfType<Hero>().Select(x => x.Name));
        contextStatus.Text += Environment.NewLine + Loc.T(
            $"Game data · health {(state.Health.HasValue ? "✓" : "—")} · items {(state.InventoryKnown ? "✓" : "—")} · minimap {(state.MapFeed && state.Units != null ? "✓" : "—")}",
            $"Дані гри · здоров'я {(state.Health.HasValue ? "✓" : "—")} · предмети {(state.InventoryKnown ? "✓" : "—")} · мінікарта {(state.MapFeed && state.Units != null ? "✓" : "—")}");
        var allies = TeamMap.Allies(state);
        contextStatus.Text += Environment.NewLine + (allies.Length == 0 ? Loc.T("Map: waiting for ally positions.", "Карта: очікую позиції союзників.") :
            Loc.T("Allies: ", "Союзники: ") + string.Join(" · ", allies.Select(a => $"{catalog.Find(a.Key)?.Name ?? a.Key} — {TeamMap.Area(state, a)}, {TeamMap.AllySituation(state, a)}")));
        toolsRole = situationLive.Role;
        RefreshTools(state, advice);
        string objectiveNotice = prefs.ObjectiveHud && DateTime.UtcNow - packet.Seen <= TimeSpan.FromSeconds(3)
            && state.Seconds is >= 0 and int secondsLeft && state.Alive == true && !state.Paused
            ? tools.Upcoming(secondsLeft, state.Turbo ?? prefs.TurboTimers) : "";
        overlay.ShowAdvice(hero.Name + elapsed, advice,
            PositionText(situationLive, includeArea: !advice.Laning), prefs.UrgentPanel, objectiveNotice);
        var age = DateTime.UtcNow - packet.Seen;
        if (prefs.Voice && !preparing && age <= TimeSpan.FromSeconds(2.5)
            && state.Alive == true && !state.Paused && AutoAccept.IsDotaForeground())
        {
            liveAudio = true;
            voice.MaybePlay(VoicePolicy.Choose(state, advice, age, prefs.UrgentVoice, prefs.OtherVoice), prefs.Volume);
        }
        else EndLiveAudio();
    }

    private void JournalIO(Action operation)
    {
        if (journalFailed) return;
        try { operation(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            journalFailed = true;
            panelStatus.Text = Loc.T("Journal unavailable: ", "Журнал недоступний: ") + ex.Message;
        }
    }

    private void EndLiveAudio()
    {
        if (!liveAudio) return;
        liveAudio = false;
        voice.SuspendLive();
    }

    public static Status DemoState(Hero hero) =>
        new(hero.Key, 13 * 60 + 24, 1320, 66, 67, true,
            ["boots", "magic_wand"],
            true, null, null, 10, "radiant", 4200, -5350, 78);

    private Status TrainerDemo() => DemoState(catalog.Find("npc_dota_hero_vengefulspirit")!) with
    {
        Seconds = 405, LastHits = 32, Vision = new(1, 2, 0, false), OccupiedSlots = 4,
        TeleportCharges = 1, TeleportReady = true, Items = ["boots", "force_staff"],
        ReadyItems = ["force_staff"], Units = [new("npc_dota_hero_axe", 2, 4600, -5050)]
    };

    private static string PositionText(Situation situation, bool includeArea = true)
    {
        var role = situation.Role switch
        {
            Position.Carry => Loc.T("Carry", "Кері"), Position.Mid => Loc.T("Mid", "Мід"), Position.Offlane => Loc.T("Offlane", "Офлейн"),
            Position.Support => Loc.T("Support", "Сапорт"), _ => Loc.T("Inferring role", "Роль уточнюється")
        };
        return !includeArea || situation.Area is null ? role : $"{role} · {situation.Area}";
    }

    public void Capture(string directory, bool releaseOnly = false)
    {
        demo = true;
        connection.Text = Loc.T("Waiting for Dota 2", "Очікую Dota 2");
        Refresh();
        var root = (FrameworkElement)Content;
        showSection?.Invoke(0);
        if (releaseOnly)
        {
            root.Height = 757;
            SaveImage(root, 775, Path.Combine(directory, "DotaCoach-settings.png"), 757);
            showSection?.Invoke(2);
            SaveImage(root, 775, Path.Combine(directory, "DotaCoach-match.png"), 757);
            foreach (int index in new[] { 1, 3, 4, 5, 6, 7 })
            {
                showSection?.Invoke(index);
                SaveImage(root, 900, Path.Combine(directory, $"Coach-{index}.png"), 757);
            }
            showSection?.Invoke(2);
            root.Height = 475;
            SaveImage(root, 775, Path.Combine(directory, "DotaCoach-compact.png"), 475);
            return;
        }
        SaveImage(root, 767, Path.Combine(directory, "DotaCoach-settings.png"));
        SaveImage(soundControls, 555, Path.Combine(directory, "DotaCoach-sound.png"));
        SaveImage((FrameworkElement)overlay.Content, 340, Path.Combine(directory, "DotaCoach-overlay.png"));
        demoHero.SelectedItem = catalog.Find("npc_dota_hero_vengefulspirit");
        enemyInput.Text = "Queen of Pain";
        deathButtons[DeathCause.Spells].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        SaveImage(deathCard, 481, Path.Combine(directory, "DotaCoach-death-feedback.png"));
        ChangeDeathCause(null);
        enemyInput.Text = "Juggernaut, Jakiro";
        demoOpening = true;
        openingLane.SelectedIndex = (int)OpeningLane.Off;
        Refresh();
        SaveImage((FrameworkElement)overlay.Content, 340, Path.Combine(directory, "DotaCoach-opening.png"));
        demoOpening = false;
        openingLane.SelectedIndex = 0;
        enemyInput.Clear();
        demo = false;
        draftDemo = true;
        Refresh();
        SaveImage((FrameworkElement)overlay.Content, 340, Path.Combine(directory, "DotaCoach-draft.png"));
        draftDemo = false;
        urgentDemo = true;
        Refresh();
        SaveImage((FrameworkElement)overlay.Content, 340, Path.Combine(directory, "DotaCoach-urgent.png"));
        var actor = catalog.Find("npc_dota_hero_axe")!;
        var gank = DemoState(actor) with { X = -1100, Y = -1100, Units = [
            new("npc_dota_hero_lion", 2, 60, 120), new("npc_dota_hero_sniper", 3, 380, 420)] };
        gank = gank with { Gank = TeamMap.Find(gank) };
        overlay.ShowAdvice(Loc.T("Demo · Axe", "Демо · Axe"), coach.Explain(actor, gank, Position.Offlane, Threat.Auto), Loc.T("Offlane", "Офлейн"));
        SaveImage((FrameworkElement)overlay.Content, 340, Path.Combine(directory, "DotaCoach-gank.png"));
        var venge = catalog.Find("npc_dota_hero_vengefulspirit")!;
        var juggernaut = catalog.Find("npc_dota_hero_juggernaut")!;
        var matchup = DemoState(venge) with
        {
            Seconds = 1204, Gold = 1693, Items = ["arcane_boots", "hurricane_pike", "black_king_bar", "ultimate_scepter"],
            EnemyPressure = [new(juggernaut.Key, 1196, 1, 180, new HealthDrop(82, 34, 2))]
        };
        var fight = intel.Analyze(venge, matchup, Position.Mid, Threat.Auto, [juggernaut.Id]);
        var physicalDefense = coach.Explain(venge, matchup, fight.Role, fight.Priority, fight.Focus, fight.Matchups);
        var matchupOverlay = new Overlay(catalog);
        matchupOverlay.ShowAdvice(Loc.T("Demo · Vengeful Spirit · 20:04", "Демо · Vengeful Spirit · 20:04"), physicalDefense, Loc.T("Mid", "Мід"));
        SaveImage((FrameworkElement)matchupOverlay.Content, 340, Path.Combine(directory, "DotaCoach-physical-focus.png"));

        var sven = catalog.Find("npc_dota_hero_sven")!;
        var doom = catalog.Find("npc_dota_hero_doom_bringer")!;
        var repeated = DemoState(sven) with
        {
            Seconds = 1200, Gold = 3100, Items = ["phase_boots"],
            Fights = [new(1170, 60, true, true, []), new(1195, 65, true, false, [])]
        };
        var targeted = intel.Analyze(sven, repeated, Position.Carry, Threat.Auto, [doom.Id], namedEnemies: [doom.Id]);
        var next = coach.Explain(sven, repeated, targeted.Role, targeted.Priority, targeted.Focus, targeted.Matchups);
        var planOverlay = new Overlay(catalog);
        planOverlay.ShowAdvice(Loc.T("Demo · Sven · 20:00", "Демо · Sven · 20:00"), next, Loc.T("Carry", "Кері"));
        SaveImage((FrameworkElement)planOverlay.Content, 340, Path.Combine(directory, "DotaCoach-purchase-plan.png"));
        selectedSection = 4;
        var toolsDemo = TrainerDemo();
        tools.Observe(0, toolsDemo with { Seconds = 369, Gold = 1100, LastHits = 26, Items = ["boots"] });
        tools.Observe(0, toolsDemo with { Seconds = 399, Gold = 1210, LastHits = 30, Items = ["boots"] });
        tools.Observe(0, toolsDemo);
        tools.Observe(0, toolsDemo with { Seconds = 406, Alive = false });
        tools.Observe(0, toolsDemo with { Seconds = 443, Gold = 1400, LastHits = 35 });
        tools.Observe(0, toolsDemo with { Seconds = 471, Gold = 1570, LastHits = 39 });
        toolsDemo = toolsDemo with { Seconds = 471, Gold = 1570, LastHits = 39 };
        RefreshTools(toolsDemo, physicalDefense);
        var trainerPanel = new StackPanel();
        Theme.Add(trainerPanel, Theme.Label(Loc.T("Coach · match demo", "Тренер · демо матчу"), 22, Theme.Text, true));
        trainerSection.Children.Remove(toolsRows);
        Theme.Add(trainerPanel, toolsRows);
        var trainerImage = new Border { Background = Theme.Background, Padding = new Thickness(16), Child = trainerPanel };
        SaveImage(trainerImage, 550, Path.Combine(directory, "DotaCoach-trainer.png"));
        selectedSection = 0;
        foreach (var (style, name) in new[] { (1, "minimal"), (2, "detailed") })
        {
            overlay.CardStyle = style;
            Refresh();
            SaveImage((FrameworkElement)overlay.Content, 340, Path.Combine(directory, $"DotaCoach-{name}.png"));
        }
    }

    private static void SaveImage(FrameworkElement control, double width, string path, double maxHeight = double.PositiveInfinity)
    {
        control.Measure(new Size(width, maxHeight));
        var height = Math.Ceiling(control.DesiredSize.Height);
        control.Arrange(new Rect(0, 0, width, height));
        control.UpdateLayout();
        var renderHeight = Math.Max(height, Math.Ceiling(control.RenderSize.Height));
        var bitmap = new RenderTargetBitmap((int)(width * 2), (int)(renderHeight * 2), 192, 192, PixelFormats.Pbgra32);
        bitmap.Render(control);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        png.Save(file);
    }

    private IntPtr OnMessage(IntPtr handle, int message, IntPtr key, IntPtr lParam, ref bool handled)
    {
        if (message == 0x0312 && key.ToInt32() == 1)
        {
            SetPanel(!panelOn);
            handled = true;
        }
        return IntPtr.Zero;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
}
