using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace VpsMonitorPro.UI;

/// <summary>
/// 120fps spring/jelly motion engine for tactile Claude-style buttons, pills, cards, and modal entrances.
/// </summary>
public static class JellyMotion
{
    public const int TargetFrameRate = 120;

    public static readonly DependencyProperty EnableProperty =
        DependencyProperty.RegisterAttached(
            "Enable",
            typeof(bool),
            typeof(JellyMotion),
            new PropertyMetadata(false, OnEnableChanged));

    public static readonly DependencyProperty HoverScaleProperty =
        DependencyProperty.RegisterAttached(
            "HoverScale",
            typeof(double),
            typeof(JellyMotion),
            new PropertyMetadata(1.06));

    public static readonly DependencyProperty PressScaleXProperty =
        DependencyProperty.RegisterAttached(
            "PressScaleX",
            typeof(double),
            typeof(JellyMotion),
            new PropertyMetadata(0.90));

    public static readonly DependencyProperty PressScaleYProperty =
        DependencyProperty.RegisterAttached(
            "PressScaleY",
            typeof(double),
            typeof(JellyMotion),
            new PropertyMetadata(0.84));

    public static readonly DependencyProperty EnableCardHoverProperty =
        DependencyProperty.RegisterAttached(
            "EnableCardHover",
            typeof(bool),
            typeof(JellyMotion),
            new PropertyMetadata(false, OnEnableCardHoverChanged));

    public static bool GetEnable(DependencyObject obj) => (bool)obj.GetValue(EnableProperty);
    public static void SetEnable(DependencyObject obj, bool value) => obj.SetValue(EnableProperty, value);

    public static double GetHoverScale(DependencyObject obj) => (double)obj.GetValue(HoverScaleProperty);
    public static void SetHoverScale(DependencyObject obj, double value) => obj.SetValue(HoverScaleProperty, value);

    public static double GetPressScaleX(DependencyObject obj) => (double)obj.GetValue(PressScaleXProperty);
    public static void SetPressScaleX(DependencyObject obj, double value) => obj.SetValue(PressScaleXProperty, value);

    public static double GetPressScaleY(DependencyObject obj) => (double)obj.GetValue(PressScaleYProperty);
    public static void SetPressScaleY(DependencyObject obj, double value) => obj.SetValue(PressScaleYProperty, value);

    public static bool GetEnableCardHover(DependencyObject obj) => (bool)obj.GetValue(EnableCardHoverProperty);
    public static void SetEnableCardHover(DependencyObject obj, bool value) => obj.SetValue(EnableCardHoverProperty, value);

    private static void OnEnableChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element)
            return;

        element.MouseEnter -= OnMouseEnter;
        element.MouseLeave -= OnMouseLeave;
        element.PreviewMouseLeftButtonDown -= OnPreviewMouseLeftButtonDown;
        element.PreviewMouseLeftButtonUp -= OnPreviewMouseLeftButtonUp;
        element.IsEnabledChanged -= OnIsEnabledChanged;

        if (e.NewValue is true)
        {
            EnsureScaleTransform(element);
            element.MouseEnter += OnMouseEnter;
            element.MouseLeave += OnMouseLeave;
            element.PreviewMouseLeftButtonDown += OnPreviewMouseLeftButtonDown;
            element.PreviewMouseLeftButtonUp += OnPreviewMouseLeftButtonUp;
            element.IsEnabledChanged += OnIsEnabledChanged;
        }
    }

    private static void OnEnableCardHoverChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element)
            return;

        element.MouseEnter -= OnCardMouseEnter;
        element.MouseLeave -= OnCardMouseLeave;
        element.IsEnabledChanged -= OnCardIsEnabledChanged;

        if (e.NewValue is true)
        {
            EnsureTransformGroup(element);
            element.MouseEnter += OnCardMouseEnter;
            element.MouseLeave += OnCardMouseLeave;
            element.IsEnabledChanged += OnCardIsEnabledChanged;
        }
    }

    private static void OnMouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is not UIElement element || !element.IsEnabled)
            return;

        var (hoverX, hoverY) = GetOrganicHoverScale(element);
        var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.78 };
        AnimateScale(element, hoverX, hoverY, 210, ease);
    }

    private static void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not UIElement element || !element.IsEnabled)
            return;

        double sx = GetPressScaleX(element);
        double sy = GetPressScaleY(element);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        AnimateScale(element, sx, sy, 70, ease);
    }

    private static void OnPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not UIElement element || !element.IsEnabled)
            return;

        var (targetX, targetY) = element.IsMouseOver ? GetOrganicHoverScale(element) : (1.0, 1.0);
        var ease = new ElasticEase { Oscillations = 2, Springiness = 4.2, EasingMode = EasingMode.EaseOut };
        AnimateScale(element, targetX, targetY, 440, ease);
    }

    private static void OnMouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is not UIElement element || !element.IsEnabled)
            return;

        if (element is FrameworkElement fe && !fe.IsLoaded)
            return;

        var ease = new ElasticEase { Oscillations = 1, Springiness = 4.8, EasingMode = EasingMode.EaseOut };
        AnimateScale(element, 1.0, 1.0, 360, ease);
    }

    private static void OnIsEnabledChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not UIElement element)
            return;

        if (e.NewValue is false)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            AnimateScale(element, 1.0, 1.0, 200, ease);
        }
    }

    private static void OnCardMouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is not UIElement element || !element.IsEnabled)
            return;

        var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.55 };
        AnimateCardTransform(element, 1.018, -3.0, 230, ease);
    }

    private static void OnCardMouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is not UIElement element || !element.IsEnabled)
            return;

        if (element is FrameworkElement fe && !fe.IsLoaded)
            return;

        var ease = new ElasticEase { Oscillations = 1, Springiness = 5.5, EasingMode = EasingMode.EaseOut };
        AnimateCardTransform(element, 1.0, 0.0, 320, ease);
    }

    private static void OnCardIsEnabledChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not UIElement element)
            return;

        if (e.NewValue is false)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            AnimateCardTransform(element, 1.0, 0.0, 200, ease);
        }
    }

    public static void JellyPopIn(UIElement element, double durationMs = 340)
    {
        if (element == null)
            return;

        double clampedMs = Math.Max(1.0, durationMs);
        element.Visibility = Visibility.Visible;
        element.BeginAnimation(UIElement.OpacityProperty, null);
        element.Opacity = 0;

        var scale = EnsureScaleTransform(element);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        scale.ScaleX = 0.88;
        scale.ScaleY = 0.88;

        var scaleEase = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.52 };
        var fadeEase = new CubicEase { EasingMode = EasingMode.EaseOut };

        var animX = new DoubleAnimation(0.88, 1.0, TimeSpan.FromMilliseconds(clampedMs)) { EasingFunction = scaleEase };
        var animY = new DoubleAnimation(0.88, 1.0, TimeSpan.FromMilliseconds(clampedMs)) { EasingFunction = scaleEase };
        var fade = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(Math.Min(clampedMs, 220))) { EasingFunction = fadeEase };

        Timeline.SetDesiredFrameRate(animX, TargetFrameRate);
        Timeline.SetDesiredFrameRate(animY, TargetFrameRate);
        Timeline.SetDesiredFrameRate(fade, TargetFrameRate);

        scale.BeginAnimation(ScaleTransform.ScaleXProperty, animX);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, animY);
        element.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    public static void JellyPulse(UIElement element)
    {
        if (element == null)
            return;

        var scale = EnsureScaleTransform(element);

        var peakEase = new CubicEase { EasingMode = EasingMode.EaseOut };
        var settleEase = new ElasticEase { Oscillations = 2, Springiness = 4.5, EasingMode = EasingMode.EaseOut };

        var kfX = CreatePulseKeyFrames(scale.ScaleX, peakEase, settleEase);
        var kfY = CreatePulseKeyFrames(scale.ScaleY, peakEase, settleEase);

        Timeline.SetDesiredFrameRate(kfX, TargetFrameRate);
        Timeline.SetDesiredFrameRate(kfY, TargetFrameRate);

        scale.BeginAnimation(ScaleTransform.ScaleXProperty, kfX);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, kfY);
    }

    public static void JellySquishPop(UIElement element)
    {
        if (element == null)
            return;

        var scale = EnsureScaleTransform(element);

        var squishEase = new CubicEase { EasingMode = EasingMode.EaseOut };
        var reboundEase = new ElasticEase { Oscillations = 2, Springiness = 4.2, EasingMode = EasingMode.EaseOut };

        var kfX = CreateSquishPopKeyFrames(scale.ScaleX, 1.06, squishEase, reboundEase);
        var kfY = CreateSquishPopKeyFrames(scale.ScaleY, 0.90, squishEase, reboundEase);

        Timeline.SetDesiredFrameRate(kfX, TargetFrameRate);
        Timeline.SetDesiredFrameRate(kfY, TargetFrameRate);

        scale.BeginAnimation(ScaleTransform.ScaleXProperty, kfX);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, kfY);
    }

    public static void JellyStaggeredPopIn(IEnumerable<UIElement> elements, int stepDelayMs = 45)
    {
        if (elements == null)
            return;

        int clampedStepMs = Math.Max(0, stepDelayMs);
        var springEase = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.55 };
        var fadeEase = new CubicEase { EasingMode = EasingMode.EaseOut };
        var springDuration = TimeSpan.FromMilliseconds(340);
        var fadeDuration = TimeSpan.FromMilliseconds(220);

        int index = 0;
        foreach (var element in elements)
        {
            if (element == null)
                continue;

            var delay = TimeSpan.FromMilliseconds(index * clampedStepMs);
            var (scale, translate) = EnsureTransformGroup(element);

            // Clear any prior clocks and pre-position before BeginTime so cards never flicker.
            element.BeginAnimation(UIElement.OpacityProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            translate.BeginAnimation(TranslateTransform.YProperty, null);

            element.Visibility = Visibility.Visible;
            element.Opacity = 0.0;
            scale.ScaleX = 0.92;
            scale.ScaleY = 0.92;
            translate.Y = 16.0;

            var animScaleX = new DoubleAnimation(0.92, 1.0, springDuration)
            {
                BeginTime = delay,
                EasingFunction = springEase
            };
            var animScaleY = new DoubleAnimation(0.92, 1.0, springDuration)
            {
                BeginTime = delay,
                EasingFunction = springEase
            };
            var animTranslateY = new DoubleAnimation(16.0, 0.0, springDuration)
            {
                BeginTime = delay,
                EasingFunction = springEase
            };
            var animOpacity = new DoubleAnimation(0.0, 1.0, fadeDuration)
            {
                BeginTime = delay,
                EasingFunction = fadeEase
            };

            Timeline.SetDesiredFrameRate(animScaleX, TargetFrameRate);
            Timeline.SetDesiredFrameRate(animScaleY, TargetFrameRate);
            Timeline.SetDesiredFrameRate(animTranslateY, TargetFrameRate);
            Timeline.SetDesiredFrameRate(animOpacity, TargetFrameRate);

            scale.BeginAnimation(ScaleTransform.ScaleXProperty, animScaleX);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, animScaleY);
            translate.BeginAnimation(TranslateTransform.YProperty, animTranslateY);
            element.BeginAnimation(UIElement.OpacityProperty, animOpacity);

            index++;
        }
    }

    private static (double ScaleX, double ScaleY) GetOrganicHoverScale(UIElement element)
    {
        double hoverX = GetHoverScale(element);
        double hoverY = hoverX > 1.005 ? Math.Max(1.0, hoverX * 0.992) : hoverX;
        return (hoverX, hoverY);
    }

    private static DoubleAnimationUsingKeyFrames CreatePulseKeyFrames(
        double startScale,
        IEasingFunction peakEase,
        IEasingFunction settleEase)
    {
        var frames = new DoubleAnimationUsingKeyFrames();
        frames.KeyFrames.Add(new LinearDoubleKeyFrame(startScale, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        frames.KeyFrames.Add(new EasingDoubleKeyFrame(1.09, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(90)), peakEase));
        frames.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(400)), settleEase));
        return frames;
    }

    private static DoubleAnimationUsingKeyFrames CreateSquishPopKeyFrames(
        double startScale,
        double squishTarget,
        IEasingFunction squishEase,
        IEasingFunction reboundEase)
    {
        var frames = new DoubleAnimationUsingKeyFrames();
        frames.KeyFrames.Add(new LinearDoubleKeyFrame(startScale, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        frames.KeyFrames.Add(new EasingDoubleKeyFrame(squishTarget, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(75)), squishEase));
        frames.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(495)), reboundEase));
        return frames;
    }

    private static void AnimateScale(UIElement element, double toX, double toY, double durationMs, IEasingFunction ease)
    {
        var scale = EnsureScaleTransform(element);
        var duration = TimeSpan.FromMilliseconds(durationMs);

        var animX = new DoubleAnimation(toX, duration) { EasingFunction = ease };
        var animY = new DoubleAnimation(toY, duration) { EasingFunction = ease };

        Timeline.SetDesiredFrameRate(animX, TargetFrameRate);
        Timeline.SetDesiredFrameRate(animY, TargetFrameRate);

        scale.BeginAnimation(ScaleTransform.ScaleXProperty, animX);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, animY);
    }

    private static void AnimateCardTransform(UIElement element, double toScale, double toTranslateY, double durationMs, IEasingFunction ease)
    {
        var (scale, translate) = EnsureTransformGroup(element);
        var duration = TimeSpan.FromMilliseconds(durationMs);

        var animX = new DoubleAnimation(toScale, duration) { EasingFunction = ease };
        var animY = new DoubleAnimation(toScale, duration) { EasingFunction = ease };
        var animTranslateY = new DoubleAnimation(toTranslateY, duration) { EasingFunction = ease };

        Timeline.SetDesiredFrameRate(animX, TargetFrameRate);
        Timeline.SetDesiredFrameRate(animY, TargetFrameRate);
        Timeline.SetDesiredFrameRate(animTranslateY, TargetFrameRate);

        scale.BeginAnimation(ScaleTransform.ScaleXProperty, animX);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, animY);
        translate.BeginAnimation(TranslateTransform.YProperty, animTranslateY);
    }

    public static ScaleTransform EnsureScaleTransform(UIElement element)
    {
        element.RenderTransformOrigin = new Point(0.5, 0.5);

        if (element.RenderTransform is ScaleTransform existing)
        {
            if (!existing.IsFrozen)
                return existing;

            var cloned = new ScaleTransform(existing.ScaleX, existing.ScaleY);
            element.RenderTransform = cloned;
            return cloned;
        }

        if (element.RenderTransform is TransformGroup group)
        {
            if (group.IsFrozen)
            {
                group = group.Clone();
                element.RenderTransform = group;
            }

            for (int i = 0; i < group.Children.Count; i++)
            {
                if (group.Children[i] is ScaleTransform childScale)
                {
                    if (!childScale.IsFrozen)
                        return childScale;

                    var mutable = new ScaleTransform(childScale.ScaleX, childScale.ScaleY);
                    group.Children[i] = mutable;
                    return mutable;
                }
            }

            var added = new ScaleTransform(1.0, 1.0);
            group.Children.Add(added);
            return added;
        }

        var scale = new ScaleTransform(1.0, 1.0);
        element.RenderTransform = scale;
        return scale;
    }

    public static (ScaleTransform Scale, TranslateTransform Translate) EnsureTransformGroup(UIElement element, Point? origin = null)
    {
        element.RenderTransformOrigin = origin ?? new Point(0.5, 0.5);

        if (element.RenderTransform is TransformGroup group)
        {
            if (group.IsFrozen)
            {
                group = group.Clone();
                element.RenderTransform = group;
            }

            ScaleTransform? foundScale = null;
            TranslateTransform? foundTranslate = null;

            for (int i = 0; i < group.Children.Count; i++)
            {
                if (foundScale == null && group.Children[i] is ScaleTransform childScale)
                {
                    if (childScale.IsFrozen)
                    {
                        childScale = new ScaleTransform(childScale.ScaleX, childScale.ScaleY);
                        group.Children[i] = childScale;
                    }
                    foundScale = childScale;
                }
                else if (foundTranslate == null && group.Children[i] is TranslateTransform childTranslate)
                {
                    if (childTranslate.IsFrozen)
                    {
                        childTranslate = new TranslateTransform(childTranslate.X, childTranslate.Y);
                        group.Children[i] = childTranslate;
                    }
                    foundTranslate = childTranslate;
                }
            }

            if (foundScale == null)
            {
                foundScale = new ScaleTransform(1.0, 1.0);
                group.Children.Insert(0, foundScale);
            }

            if (foundTranslate == null)
            {
                foundTranslate = new TranslateTransform(0.0, 0.0);
                group.Children.Add(foundTranslate);
            }

            return (foundScale, foundTranslate);
        }

        ScaleTransform scale;
        TranslateTransform translate;

        if (element.RenderTransform is ScaleTransform existingScale)
        {
            scale = existingScale.IsFrozen
                ? new ScaleTransform(existingScale.ScaleX, existingScale.ScaleY)
                : existingScale;
            translate = new TranslateTransform(0.0, 0.0);
        }
        else if (element.RenderTransform is TranslateTransform existingTranslate)
        {
            scale = new ScaleTransform(1.0, 1.0);
            translate = existingTranslate.IsFrozen
                ? new TranslateTransform(existingTranslate.X, existingTranslate.Y)
                : existingTranslate;
        }
        else
        {
            scale = new ScaleTransform(1.0, 1.0);
            translate = new TranslateTransform(0.0, 0.0);
        }

        var newGroup = new TransformGroup();
        newGroup.Children.Add(scale);
        newGroup.Children.Add(translate);
        element.RenderTransform = newGroup;
        return (scale, translate);
    }
}
