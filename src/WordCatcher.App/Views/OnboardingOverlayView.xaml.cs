using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using WordCatcher.App.Themes;
using UserControl = System.Windows.Controls.UserControl;

namespace WordCatcher.App.Views;

public partial class OnboardingOverlayView : UserControl
{
    public OnboardingOverlayView()
    {
        InitializeComponent();
        WpfUiResourceScope.PreferApplicationResources(this);
    }

    public void PlayEntranceAnimation()
    {
        CancelAnimations();
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        var scrimFade = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease };
        ScrimBackdrop.BeginAnimation(OpacityProperty, scrimFade);

        var cardFade = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease };
        CardHostGrid.BeginAnimation(OpacityProperty, cardFade);

        var scaleX = new DoubleAnimation(0.95, 1.0, TimeSpan.FromMilliseconds(210)) { EasingFunction = ease };
        var scaleY = new DoubleAnimation(0.95, 1.0, TimeSpan.FromMilliseconds(210)) { EasingFunction = ease };
        CardScaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, scaleX);
        CardScaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, scaleY);
    }

    public void PlayExitAnimation(Action onCompleted)
    {
        var completed = false;
        void CompleteOnce()
        {
            if (completed) return;
            completed = true;
            onCompleted();
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };

        var scrimFade = new DoubleAnimation(ScrimBackdrop.Opacity, 0.0, TimeSpan.FromMilliseconds(125)) { EasingFunction = ease };
        scrimFade.Completed += (_, _) => CompleteOnce();
        ScrimBackdrop.BeginAnimation(OpacityProperty, scrimFade);

        var cardFade = new DoubleAnimation(CardHostGrid.Opacity, 0.0, TimeSpan.FromMilliseconds(110)) { EasingFunction = ease };
        CardHostGrid.BeginAnimation(OpacityProperty, cardFade);

        var scaleX = new DoubleAnimation(1.0, 0.96, TimeSpan.FromMilliseconds(125)) { EasingFunction = ease };
        var scaleY = new DoubleAnimation(1.0, 0.96, TimeSpan.FromMilliseconds(125)) { EasingFunction = ease };
        CardScaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, scaleX);
        CardScaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, scaleY);

        // Safety fallback in case a headless host suspends composition ticks.
        var fallbackTimer = new System.Windows.Threading.DispatcherTimer(
            TimeSpan.FromMilliseconds(160),
            System.Windows.Threading.DispatcherPriority.Normal,
            (s, _) =>
            {
                ((System.Windows.Threading.DispatcherTimer)s!).Stop();
                CompleteOnce();
            },
            Dispatcher);
        fallbackTimer.Start();
    }

    public void CancelAnimations()
    {
        ScrimBackdrop.BeginAnimation(OpacityProperty, null);
        CardHostGrid.BeginAnimation(OpacityProperty, null);
        CardScaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        CardScaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        ScrimBackdrop.Opacity = 1.0;
        CardHostGrid.Opacity = 1.0;
        CardScaleTransform.ScaleX = 1.0;
        CardScaleTransform.ScaleY = 1.0;
    }

    public void ResetScroll()
    {
        OnboardingContentScroll?.ScrollToTop();
    }

    private void StepPanel_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible || e.NewValue is not true || sender is not UIElement element)
            return;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        element.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
        if (element.RenderTransform is TranslateTransform transform)
        {
            transform.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(6.0, 0.0, TimeSpan.FromMilliseconds(170)) { EasingFunction = ease });
        }
    }

    private void TriggerRow_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible || e.NewValue is not true || sender is not UIElement element)
            return;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        element.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease });
        if (element.RenderTransform is TranslateTransform transform)
        {
            transform.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(-4.0, 0.0, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease });
        }
    }

    private void ScrimBackdrop_MouseDown(object sender, MouseButtonEventArgs e)
    {
        // Intentionally absorb clicks on the dark backdrop so users do not
        // accidentally dismiss the onboarding overlay while downloading the dictionary.
        e.Handled = true;
    }

    private void CardHostGrid_MouseDown(object sender, MouseButtonEventArgs e)
    {
        // Prevent clicks inside the card from bubbling to ScrimBackdrop.
        e.Handled = true;
    }
}
