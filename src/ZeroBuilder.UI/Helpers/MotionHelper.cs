using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ZeroBuilder.UI.Helpers;

/// <summary>
/// GPU-composited, reduced-motion-aware UI transitions (Opacity + RenderTransform only).
/// Zero continuous idle animations; exits cleanly when ClientAreaAnimation is disabled.
/// </summary>
public static class MotionHelper
{
    private static readonly QuarticEase EaseOut = CreateFrozenEase();

    private static QuarticEase CreateFrozenEase()
    {
        var ease = new QuarticEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }

    public static void AnimateEntrance(UIElement target, double offsetY = 8, int durationMs = 175)
    {
        if (!SystemParameters.ClientAreaAnimation)
        {
            target.Opacity = 1;
            return;
        }

        var transform = EnsureTranslateTransform(target);
        var duration = TimeSpan.FromMilliseconds(durationMs);

        var opacityAnim = new DoubleAnimation(0, 1, duration) { EasingFunction = EaseOut };
        var translateAnim = new DoubleAnimation(offsetY, 0, duration) { EasingFunction = EaseOut };
        Timeline.SetDesiredFrameRate(opacityAnim, 60);
        Timeline.SetDesiredFrameRate(translateAnim, 60);
        opacityAnim.Completed += (_, _) =>
        {
            target.BeginAnimation(UIElement.OpacityProperty, null);
            target.Opacity = 1;
        };

        target.BeginAnimation(UIElement.OpacityProperty, opacityAnim, HandoffBehavior.SnapshotAndReplace);
        transform.BeginAnimation(TranslateTransform.YProperty, translateAnim, HandoffBehavior.SnapshotAndReplace);
    }

    public static void AnimateSubtleSettle(UIElement target)
    {
        if (!SystemParameters.ClientAreaAnimation)
        {
            target.Opacity = 1;
            return;
        }

        var transform = EnsureTranslateTransform(target);
        var duration = TimeSpan.FromMilliseconds(130);

        var opacityAnim = new DoubleAnimation(0.76, 1, duration) { EasingFunction = EaseOut };
        var translateAnim = new DoubleAnimation(4, 0, duration) { EasingFunction = EaseOut };
        Timeline.SetDesiredFrameRate(opacityAnim, 60);
        Timeline.SetDesiredFrameRate(translateAnim, 60);

        target.BeginAnimation(UIElement.OpacityProperty, opacityAnim, HandoffBehavior.SnapshotAndReplace);
        transform.BeginAnimation(TranslateTransform.YProperty, translateAnim, HandoffBehavior.SnapshotAndReplace);
    }

    private static TranslateTransform EnsureTranslateTransform(UIElement target)
    {
        if (target.RenderTransform is TranslateTransform existing && !existing.IsFrozen)
        {
            return existing;
        }

        var created = new TranslateTransform();
        target.RenderTransform = created;
        return created;
    }
}
