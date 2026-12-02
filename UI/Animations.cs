using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace VpsMonitorPro.UI;

public static class Animations
{
    private const int TargetFrameRate = JellyMotion.TargetFrameRate;

    public static void FadeIn(UIElement element, double durationMs = 250, double from = 0, double to = 1)
    {
        element.Opacity = from;
        element.Visibility = Visibility.Visible;
        var anim = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(durationMs))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        };
        Timeline.SetDesiredFrameRate(anim, TargetFrameRate);
        element.BeginAnimation(UIElement.OpacityProperty, anim);
    }

    public static void FadeOut(UIElement element, double durationMs = 200, Action? onCompleted = null)
    {
        var anim = new DoubleAnimation(element.Opacity, 0, TimeSpan.FromMilliseconds(durationMs))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
        };
        Timeline.SetDesiredFrameRate(anim, TargetFrameRate);
        anim.Completed += (_, _) =>
        {
            element.Visibility = Visibility.Collapsed;
            onCompleted?.Invoke();
        };
        element.BeginAnimation(UIElement.OpacityProperty, anim);
    }

    public static void SlideInFromTop(UIElement element, double offsetDistance = 15, double durationMs = 260)
    {
        element.Opacity = 0;
        element.Visibility = Visibility.Visible;

        var transform = new TranslateTransform(0, -offsetDistance);
        element.RenderTransform = transform;

        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(durationMs))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        var slide = new DoubleAnimation(-offsetDistance, 0, TimeSpan.FromMilliseconds(durationMs))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };

        Timeline.SetDesiredFrameRate(fade, TargetFrameRate);
        Timeline.SetDesiredFrameRate(slide, TargetFrameRate);

        element.BeginAnimation(UIElement.OpacityProperty, fade);
        transform.BeginAnimation(TranslateTransform.YProperty, slide);
    }

    public static void PageTransition(FrameworkElement newPage, double durationMs = 340)
        => JellyPageTransition(newPage, null, durationMs);

    public static void JellyPageTransition(
        FrameworkElement newPage,
        IEnumerable<UIElement>? staggerCards = null,
        double durationMs = 340)
    {
        if (newPage == null)
            return;

        double clampedMs = Math.Max(1.0, durationMs);
        var (scale, translate) = JellyMotion.EnsureTransformGroup(newPage, new Point(0.5, 0.35));

        newPage.BeginAnimation(UIElement.OpacityProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        translate.BeginAnimation(TranslateTransform.YProperty, null);

        newPage.Opacity = 0;
        newPage.Visibility = Visibility.Visible;
        scale.ScaleX = 0.94;
        scale.ScaleY = 0.94;
        translate.Y = 22.0;

        var springEase = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.45 };
        var fadeEase = new CubicEase { EasingMode = EasingMode.EaseOut };
        var springDuration = TimeSpan.FromMilliseconds(clampedMs);
        var fadeDuration = TimeSpan.FromMilliseconds(Math.Min(clampedMs, 220.0));

        var animScaleX = new DoubleAnimation(0.94, 1.0, springDuration) { EasingFunction = springEase };
        var animScaleY = new DoubleAnimation(0.94, 1.0, springDuration) { EasingFunction = springEase };
        var animSlideY = new DoubleAnimation(22.0, 0.0, springDuration) { EasingFunction = springEase };
        var animFade = new DoubleAnimation(0.0, 1.0, fadeDuration) { EasingFunction = fadeEase };

        Timeline.SetDesiredFrameRate(animScaleX, TargetFrameRate);
        Timeline.SetDesiredFrameRate(animScaleY, TargetFrameRate);
        Timeline.SetDesiredFrameRate(animSlideY, TargetFrameRate);
        Timeline.SetDesiredFrameRate(animFade, TargetFrameRate);

        scale.BeginAnimation(ScaleTransform.ScaleXProperty, animScaleX);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, animScaleY);
        translate.BeginAnimation(TranslateTransform.YProperty, animSlideY);
        newPage.BeginAnimation(UIElement.OpacityProperty, animFade);

        if (staggerCards != null)
        {
            JellyMotion.JellyStaggeredPopIn(staggerCards, 45);
        }
    }

    public static void AnimateSlideY(TranslateTransform transform, double toY, double durationMs = 340)
    {
        if (transform == null || transform.IsFrozen)
            return;

        double clampedMs = Math.Max(1.0, durationMs);
        var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.55 };
        var anim = new DoubleAnimation(toY, TimeSpan.FromMilliseconds(clampedMs))
        {
            EasingFunction = ease
        };
        Timeline.SetDesiredFrameRate(anim, TargetFrameRate);
        transform.BeginAnimation(TranslateTransform.YProperty, anim);
    }

    public static void AnimateProgress(ProgressBar bar, double toValue, double durationMs = 420)
    {
        if (bar == null)
            return;

        double min = bar.Minimum;
        double max = bar.Maximum;
        double clampedTarget = max >= min ? Math.Clamp(toValue, min, max) : toValue;
        double clampedMs = Math.Max(1.0, durationMs);

        var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.25 };
        var anim = new DoubleAnimation(clampedTarget, TimeSpan.FromMilliseconds(clampedMs))
        {
            EasingFunction = ease
        };
        Timeline.SetDesiredFrameRate(anim, TargetFrameRate);
        bar.BeginAnimation(RangeBase.ValueProperty, anim);
    }

    public static void JellyPopIn(UIElement element, double durationMs = 340)
        => JellyMotion.JellyPopIn(element, durationMs);

    public static void StartContinuousRotation(UIElement element, double durationMs = 1000)
    {
        var rotate = new RotateTransform(0);
        element.RenderTransformOrigin = new Point(0.5, 0.5);
        element.RenderTransform = rotate;

        var anim = new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(durationMs))
        {
            RepeatBehavior = RepeatBehavior.Forever
        };
        Timeline.SetDesiredFrameRate(anim, TargetFrameRate);
        rotate.BeginAnimation(RotateTransform.AngleProperty, anim);
    }

    public static void StopContinuousRotation(UIElement element)
    {
        if (element.RenderTransform is RotateTransform rotate && !rotate.IsFrozen)
        {
            rotate.BeginAnimation(RotateTransform.AngleProperty, null);
            rotate.Angle = 0;
        }
        else if (element.RenderTransform is TransformGroup group && !group.IsFrozen)
        {
            foreach (var child in group.Children)
            {
                if (child is RotateTransform childRotate && !childRotate.IsFrozen)
                {
                    childRotate.BeginAnimation(RotateTransform.AngleProperty, null);
                    childRotate.Angle = 0;
                }
            }
        }
    }

    public static void StartBreathingPulse(UIElement element, double minOpacity = 0.45, double maxScale = 1.28, double cycleMs = 950)
    {
        var scale = JellyMotion.EnsureScaleTransform(element);
        var duration = TimeSpan.FromMilliseconds(Math.Max(120, cycleMs));
        var ease = new SineEase { EasingMode = EasingMode.EaseInOut };

        var opacityAnim = new DoubleAnimation(1.0, minOpacity, duration)
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = ease
        };
        var scaleXAnim = new DoubleAnimation(1.0, maxScale, duration)
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = ease
        };
        var scaleYAnim = new DoubleAnimation(1.0, maxScale, duration)
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = ease
        };

        Timeline.SetDesiredFrameRate(opacityAnim, TargetFrameRate);
        Timeline.SetDesiredFrameRate(scaleXAnim, TargetFrameRate);
        Timeline.SetDesiredFrameRate(scaleYAnim, TargetFrameRate);

        element.BeginAnimation(UIElement.OpacityProperty, opacityAnim);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleXAnim);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleYAnim);
    }

    public static void StopBreathingPulse(UIElement element)
    {
        element.BeginAnimation(UIElement.OpacityProperty, null);
        element.Opacity = 1.0;

        if (element.RenderTransform is ScaleTransform scale && !scale.IsFrozen)
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            scale.ScaleX = 1.0;
            scale.ScaleY = 1.0;
        }
        else if (element.RenderTransform is TransformGroup group && !group.IsFrozen)
        {
            foreach (var child in group.Children)
            {
                if (child is ScaleTransform childScale && !childScale.IsFrozen)
                {
                    childScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                    childScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                    childScale.ScaleX = 1.0;
                    childScale.ScaleY = 1.0;
                }
            }
        }
    }

    public static void AnimateWidth(FrameworkElement element, double from, double to, double durationMs = 240, Action? onCompleted = null)
    {
        element.BeginAnimation(FrameworkElement.WidthProperty, null);
        element.Width = from;
        var anim = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(durationMs))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Timeline.SetDesiredFrameRate(anim, TargetFrameRate);
        if (onCompleted != null)
        {
            anim.Completed += (_, _) => onCompleted();
        }
        element.BeginAnimation(FrameworkElement.WidthProperty, anim);
    }
}
