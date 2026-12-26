using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ZeroBuilder.Control
{
    /// <summary>
    /// GPU-composited, reduced-motion-aware UI transitions (Opacity + RenderTransform only).
    /// Zero ease-in, zero scale(0), zero layout thrashing; respects ClientAreaAnimation.
    /// </summary>
    public static class MotionHelper
    {
        private static readonly QuarticEase EaseOutStrong = CreateQuarticEaseOut();
        private static readonly CubicEase EaseOutSmooth = CreateCubicEaseOut();

        private static QuarticEase CreateQuarticEaseOut()
        {
            var e = new QuarticEase { EasingMode = EasingMode.EaseOut };
            e.Freeze();
            return e;
        }

        private static CubicEase CreateCubicEaseOut()
        {
            var e = new CubicEase { EasingMode = EasingMode.EaseOut };
            e.Freeze();
            return e;
        }

        public static void AnimateViewEnter(UIElement target, int direction = 1)
        {
            if (target == null) return;

            if (!SystemParameters.ClientAreaAnimation)
            {
                var fadeOnly = new DoubleAnimation(0.65, 1.0, TimeSpan.FromMilliseconds(120))
                {
                    EasingFunction = EaseOutSmooth
                };
                Timeline.SetDesiredFrameRate(fadeOnly, 60);
                fadeOnly.Completed += (_, _) =>
                {
                    target.BeginAnimation(UIElement.OpacityProperty, null);
                    target.Opacity = 1.0;
                };
                target.BeginAnimation(UIElement.OpacityProperty, fadeOnly, HandoffBehavior.SnapshotAndReplace);
                return;
            }

            var tt = EnsureTranslate(target);
            var duration = TimeSpan.FromMilliseconds(175);
            double offsetY = direction >= 0 ? 8.0 : -8.0;

            var opacityAnim = new DoubleAnimation(0.0, 1.0, duration) { EasingFunction = EaseOutStrong };
            var yAnim = new DoubleAnimation(offsetY, 0.0, duration) { EasingFunction = EaseOutStrong };
            Timeline.SetDesiredFrameRate(opacityAnim, 60);
            Timeline.SetDesiredFrameRate(yAnim, 60);
            opacityAnim.Completed += (_, _) =>
            {
                target.BeginAnimation(UIElement.OpacityProperty, null);
                target.Opacity = 1.0;
            };

            target.BeginAnimation(UIElement.OpacityProperty, opacityAnim, HandoffBehavior.SnapshotAndReplace);
            tt.BeginAnimation(TranslateTransform.YProperty, yAnim, HandoffBehavior.SnapshotAndReplace);
        }

        public static void AnimateIndicatorSlide(TranslateTransform transform, double targetY)
        {
            if (transform == null) return;

            if (!SystemParameters.ClientAreaAnimation)
            {
                transform.BeginAnimation(TranslateTransform.YProperty, null);
                transform.Y = targetY;
                return;
            }

            var anim = new DoubleAnimation(targetY, TimeSpan.FromMilliseconds(175))
            {
                EasingFunction = EaseOutStrong
            };
            Timeline.SetDesiredFrameRate(anim, 60);
            transform.BeginAnimation(TranslateTransform.YProperty, anim, HandoffBehavior.SnapshotAndReplace);
        }

        public static void AnimateScaleProgress(ScaleTransform transform, double fraction)
        {
            if (transform == null) return;
            double clamped = Math.Max(0.0, Math.Min(1.0, fraction));

            if (!SystemParameters.ClientAreaAnimation)
            {
                transform.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                transform.ScaleX = clamped;
                return;
            }

            var anim = new DoubleAnimation(clamped, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = EaseOutSmooth
            };
            Timeline.SetDesiredFrameRate(anim, 60);
            transform.BeginAnimation(ScaleTransform.ScaleXProperty, anim, HandoffBehavior.SnapshotAndReplace);
        }

        public static void AnimateBannerIn(UIElement banner)
        {
            if (banner == null) return;
            banner.Visibility = Visibility.Visible;

            if (!SystemParameters.ClientAreaAnimation)
            {
                banner.Opacity = 1.0;
                return;
            }

            var tt = EnsureTranslate(banner);
            var opacityAnim = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(160)) { EasingFunction = EaseOutStrong };
            var yAnim = new DoubleAnimation(-6.0, 0.0, TimeSpan.FromMilliseconds(160)) { EasingFunction = EaseOutStrong };
            Timeline.SetDesiredFrameRate(opacityAnim, 60);
            Timeline.SetDesiredFrameRate(yAnim, 60);
            banner.BeginAnimation(UIElement.OpacityProperty, opacityAnim, HandoffBehavior.SnapshotAndReplace);
            tt.BeginAnimation(TranslateTransform.YProperty, yAnim, HandoffBehavior.SnapshotAndReplace);
        }

        public static void AnimateToastIn(UIElement toast)
        {
            if (toast == null) return;
            toast.Visibility = Visibility.Visible;

            if (!SystemParameters.ClientAreaAnimation)
            {
                toast.BeginAnimation(UIElement.OpacityProperty, null);
                toast.Opacity = 1.0;
                return;
            }

            var tt = EnsureTranslate(toast);
            var opacityAnim = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(200)) { EasingFunction = EaseOutStrong };
            var yAnim = new DoubleAnimation(14.0, 0.0, TimeSpan.FromMilliseconds(200)) { EasingFunction = EaseOutStrong };
            Timeline.SetDesiredFrameRate(opacityAnim, 60);
            Timeline.SetDesiredFrameRate(yAnim, 60);
            toast.BeginAnimation(UIElement.OpacityProperty, opacityAnim, HandoffBehavior.SnapshotAndReplace);
            tt.BeginAnimation(TranslateTransform.YProperty, yAnim, HandoffBehavior.SnapshotAndReplace);
        }

        public static void AnimateToastOut(UIElement toast, Action onHidden)
        {
            if (toast == null) return;

            if (!SystemParameters.ClientAreaAnimation)
            {
                toast.Visibility = Visibility.Collapsed;
                onHidden?.Invoke();
                return;
            }

            var tt = EnsureTranslate(toast);
            var opacityAnim = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(160)) { EasingFunction = EaseOutSmooth };
            var yAnim = new DoubleAnimation(14.0, TimeSpan.FromMilliseconds(160)) { EasingFunction = EaseOutSmooth };
            Timeline.SetDesiredFrameRate(opacityAnim, 60);
            Timeline.SetDesiredFrameRate(yAnim, 60);
            opacityAnim.Completed += (_, _) =>
            {
                toast.Visibility = Visibility.Collapsed;
                onHidden?.Invoke();
            };

            toast.BeginAnimation(UIElement.OpacityProperty, opacityAnim, HandoffBehavior.SnapshotAndReplace);
            tt.BeginAnimation(TranslateTransform.YProperty, yAnim, HandoffBehavior.SnapshotAndReplace);
        }

        private static TranslateTransform EnsureTranslate(UIElement target)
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
}
