using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Image = System.Windows.Controls.Image;

namespace EnigmaControl;

public partial class MainWindow
{
    private const int IntroHoldMilliseconds = 2700;
    private const int IntroExitMilliseconds = 320;
    private bool _startupIntroShown;
    private CancellationTokenSource? _introRun;
    private IInputElement? _introPreviousFocus;

    private bool MotionEnabled => _preferences.AnimateInterface && SystemParameters.ClientAreaAnimation;

    private void TryPlayStartupIntro()
    {
        if (_startupIntroShown) return;
        _startupIntroShown = true;
        if (_preferences.ShowIntro) PlayIntro();
    }

    private void PreviewIntro_Click(object sender, RoutedEventArgs e) => PlayIntro();
    private void SkipIntro_Click(object sender, RoutedEventArgs e) => CancelIntro();
    private void IntroOverlay_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        CancelIntro();
        e.Handled = true;
    }

    private async void PlayIntro()
    {
        if (_introRun is not null || !SystemParameters.ClientAreaAnimation) return;
        var run = new CancellationTokenSource();
        _introRun = run;
        _introPreviousFocus = Keyboard.FocusedElement;
        IntroPreviewButton.IsEnabled = false;
        IntroOverlay.Visibility = Visibility.Visible;
        PageShell.IsEnabled = false;
        IntroSkip.Focus();
        IntroContent.BeginAnimation(OpacityProperty, Fade(0, 1, 610));
        IntroLogoScale.BeginAnimation(ScaleTransform.ScaleXProperty, Fade(.86, 1, 880));
        IntroLogoScale.BeginAnimation(ScaleTransform.ScaleYProperty, Fade(.86, 1, 880));
        PlayIntroModule(IntroTopLeft, IntroTopLeftOffset, -17, -12, 130);
        PlayIntroModule(IntroTopRight, IntroTopRightOffset, 17, -12, 245);
        PlayIntroModule(IntroBottomLeft, IntroBottomLeftOffset, -17, 12, 360);
        PlayIntroModule(IntroAccent, IntroAccentOffset, 24, 24, 520);
        var outline = Fade(1, 1.24, 780);
        var outlineFade = Fade(.48, 0, 780);
        outline.BeginTime = outlineFade.BeginTime = TimeSpan.FromMilliseconds(850);
        IntroOutlineScale.BeginAnimation(ScaleTransform.ScaleXProperty, outline);
        IntroOutlineScale.BeginAnimation(ScaleTransform.ScaleYProperty, outline);
        IntroOutline.BeginAnimation(OpacityProperty, outlineFade);
        var title = Fade(0, 1, 580);
        var titleRise = Fade(9, 0, 580);
        title.BeginTime = titleRise.BeginTime = TimeSpan.FromMilliseconds(760);
        IntroWordmark.BeginAnimation(OpacityProperty, title);
        IntroTitleOffset.BeginAnimation(TranslateTransform.YProperty, titleRise);
        IntroProgressScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(IntroHoldMilliseconds - 40)));

        try
        {
            await Task.Delay(IntroHoldMilliseconds, run.Token);
            IntroOverlay.BeginAnimation(OpacityProperty, Fade(1, 0, IntroExitMilliseconds));
            await Task.Delay(IntroExitMilliseconds, run.Token);
        }
        catch (OperationCanceledException) { }
        finally
        {
            _introRun = null;
            run.Dispose();
            ResetIntro();
        }
    }

    private void CancelIntro()
    {
        if (_introRun is { IsCancellationRequested: false } run) run.Cancel();
    }

    private void ResetIntro()
    {
        IntroOverlay.Visibility = Visibility.Collapsed;
        PageShell.IsEnabled = true;
        IntroPreviewButton.IsEnabled = SystemParameters.ClientAreaAnimation;
        IntroOverlay.BeginAnimation(OpacityProperty, null);
        IntroContent.BeginAnimation(OpacityProperty, null);
        IntroLogoScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        IntroLogoScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        IntroOutlineScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        IntroOutlineScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        IntroOutline.BeginAnimation(OpacityProperty, null);
        foreach (var module in new[] { IntroTopLeft, IntroTopRight, IntroBottomLeft, IntroAccent })
        {
            module.BeginAnimation(OpacityProperty, null);
            if (module.RenderTransform is TranslateTransform offset)
            {
                offset.BeginAnimation(TranslateTransform.XProperty, null);
                offset.BeginAnimation(TranslateTransform.YProperty, null);
            }
        }
        IntroWordmark.BeginAnimation(OpacityProperty, null);
        IntroTitleOffset.BeginAnimation(TranslateTransform.YProperty, null);
        IntroProgressScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        if (IsVisible && !_allowClose && _introPreviousFocus is UIElement { IsVisible: true, IsEnabled: true } previous)
            Keyboard.Focus(previous);
        _introPreviousFocus = null;
    }

    private static void PlayIntroModule(Image module, TranslateTransform offset, double x, double y, int delay)
    {
        var reveal = Fade(0, 1, 320);
        var settle = new BackEase { Amplitude = .28, EasingMode = EasingMode.EaseOut };
        var slideX = new DoubleAnimation(x, 0, TimeSpan.FromMilliseconds(480)) { EasingFunction = settle };
        var slideY = new DoubleAnimation(y, 0, TimeSpan.FromMilliseconds(480)) { EasingFunction = settle };
        reveal.BeginTime = slideX.BeginTime = slideY.BeginTime = TimeSpan.FromMilliseconds(delay);
        module.BeginAnimation(OpacityProperty, reveal);
        offset.BeginAnimation(TranslateTransform.XProperty, slideX);
        offset.BeginAnimation(TranslateTransform.YProperty, slideY);
    }

    private void MotionSetting_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _preferences.ShowIntro = IntroSetting.IsChecked == true;
        _preferences.AnimateInterface = MotionSetting.IsChecked == true;
        MonitorEditor.AnimateSelection = MotionEnabled;
        InterfaceMotion.SetEnabled(this, MotionEnabled);
        TrySavePreferences();
    }

    private void AnimatePage(FrameworkElement page)
    {
        if (!MotionEnabled) return;
        var movement = new TranslateTransform();
        page.RenderTransform = movement;
        var slide = Fade(11, 0, 255);
        slide.FillBehavior = FillBehavior.Stop;
        movement.BeginAnimation(TranslateTransform.YProperty, slide);
        var reveal = Fade(.64, 1, 245);
        reveal.FillBehavior = FillBehavior.Stop;
        page.BeginAnimation(OpacityProperty, reveal);
    }

    private void Details_Expanded(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Expander { Content: FrameworkElement detail }) AnimatePage(detail);
    }

    private static DoubleAnimation Fade(double from, double to, int milliseconds) => new(from, to, TimeSpan.FromMilliseconds(milliseconds))
    {
        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
    };
}
