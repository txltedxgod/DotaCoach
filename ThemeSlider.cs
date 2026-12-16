using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace DotaCoach;

static partial class Theme
{
    private static readonly ControlTemplate SliderFace = ReadTemplate("""
        <ControlTemplate TargetType="Slider" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <Grid Background="Transparent">
            <Border Height="5" Margin="9,0" Background="#46463D" CornerRadius="2.5" VerticalAlignment="Center"/>
            <Track x:Name="PART_Track" Orientation="Horizontal"
                Minimum="{TemplateBinding Minimum}" Maximum="{TemplateBinding Maximum}"
                Value="{Binding Value, RelativeSource={RelativeSource TemplatedParent}, Mode=TwoWay}">
              <Track.DecreaseRepeatButton>
                <RepeatButton Command="{x:Static Slider.DecreaseLarge}" Focusable="False">
                  <RepeatButton.Template>
                    <ControlTemplate TargetType="RepeatButton">
                      <Grid Background="Transparent">
                        <Border Height="5" Background="#DDBB82" CornerRadius="2.5" VerticalAlignment="Center"/>
                      </Grid>
                    </ControlTemplate>
                  </RepeatButton.Template>
                </RepeatButton>
              </Track.DecreaseRepeatButton>
              <Track.IncreaseRepeatButton>
                <RepeatButton Command="{x:Static Slider.IncreaseLarge}" Focusable="False">
                  <RepeatButton.Template>
                    <ControlTemplate TargetType="RepeatButton">
                      <Border Background="Transparent"/>
                    </ControlTemplate>
                  </RepeatButton.Template>
                </RepeatButton>
              </Track.IncreaseRepeatButton>
              <Track.Thumb>
                <Thumb Width="20" Cursor="Hand">
                  <Thumb.Template>
                    <ControlTemplate TargetType="Thumb">
                      <Grid Background="Transparent">
                        <Ellipse x:Name="Knob" Width="18" Height="18" Fill="#E3C38D" Stroke="#24241F" StrokeThickness="2"/>
                        <Ellipse Width="6" Height="6" Fill="#745B34" IsHitTestVisible="False"/>
                      </Grid>
                      <ControlTemplate.Triggers>
                        <Trigger Property="IsMouseOver" Value="True">
                          <Setter TargetName="Knob" Property="Fill" Value="#F4D6A4"/>
                        </Trigger>
                        <Trigger Property="IsDragging" Value="True">
                          <Setter TargetName="Knob" Property="Fill" Value="#FAE1B7"/>
                        </Trigger>
                      </ControlTemplate.Triggers>
                    </ControlTemplate>
                  </Thumb.Template>
                </Thumb>
              </Track.Thumb>
            </Track>
            <Border x:Name="FocusRing" BorderBrush="#EBD8AE" BorderThickness="1" CornerRadius="7"
                Visibility="Collapsed" IsHitTestVisible="False"/>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property="IsKeyboardFocusWithin" Value="True">
              <Setter TargetName="FocusRing" Property="Visibility" Value="Visible"/>
            </Trigger>
            <Trigger Property="IsEnabled" Value="False">
              <Setter Property="Opacity" Value=".46"/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);

    public static Slider RangeSlider(string label, double minimum, double maximum, double value, double step)
    {
        var slider = new Slider
        {
            Minimum = minimum, Maximum = maximum, Value = value, TickFrequency = step,
            SmallChange = step, LargeChange = step == 1 ? 10 : step * 2,
            IsSnapToTickEnabled = true, IsMoveToPointEnabled = true, Height = 30,
            Template = SliderFace, ToolTip = label, Cursor = Cursors.Hand
        };
        System.Windows.Automation.AutomationProperties.SetName(slider, label);
        return slider;
    }

    public static Border SliderField(string label, Slider slider)
    {
        var stack = new StackPanel();
        var header = new DockPanel();
        var readout = Label("", 13, Accent, true);
        readout.SetBinding(TextBlock.TextProperty, new Binding(nameof(Slider.Value)) { Source = slider, StringFormat = "{0:0}%" });
        var badge = new Border
        {
            Child = readout, Background = Brush("#393225"), CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 2, 8, 2), MinWidth = 48
        };
        readout.HorizontalAlignment = HorizontalAlignment.Center;
        DockPanel.SetDock(badge, Dock.Right);
        header.Children.Add(badge);
        var title = Label(label, 13, Text, true);
        title.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(title);
        Add(stack, header);
        Add(stack, slider, 3);
        return Panel(stack, new Thickness(12, 8, 12, 4));
    }
}
