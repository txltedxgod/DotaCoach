using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace DotaCoach;

static class InterfaceMotion
{
    public static void Enter(FrameworkElement element, double x, double y, double opacity,
        int duration, int delay = 0)
    {
        Stop(element);
        if (!Theme.MotionEnabled) return;

        var translation = new TranslateTransform();
        element.RenderTransform = translation;
        if (x != 0) translation.BeginAnimation(TranslateTransform.XProperty, Reveal(x, 0, duration, delay));
        if (y != 0) translation.BeginAnimation(TranslateTransform.YProperty, Reveal(y, 0, duration, delay));
        element.BeginAnimation(UIElement.OpacityProperty, Reveal(opacity, 1, duration, delay));
    }

    public static void Highlight(FrameworkElement marker)
    {
        Stop(marker);
        if (!Theme.MotionEnabled) return;

        var scale = new ScaleTransform(1, 1, 0, marker.Height / 2);
        marker.RenderTransform = scale;
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, Reveal(.28, 1, 210, 0));
        marker.BeginAnimation(UIElement.OpacityProperty, Reveal(.32, 1, 210, 0));
    }

    public static void Stop(FrameworkElement element)
    {
        element.BeginAnimation(UIElement.OpacityProperty, null);
        element.RenderTransform = Transform.Identity;
    }

    private static DoubleAnimationUsingKeyFrames Reveal(double from, double to, int duration, int delay)
    {
        var animation = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        animation.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        if (delay > 0)
            animation.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delay))));
        animation.KeyFrames.Add(new EasingDoubleKeyFrame(to, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delay + duration)),
            new CubicEase { EasingMode = EasingMode.EaseOut }));
        return animation;
    }
}
