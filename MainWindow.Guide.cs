using System.Windows;

namespace EnigmaControl;

public partial class MainWindow
{
    private int _guideStep;

    private static readonly (string Title, string Body)[] GuideSteps =
    [
        ("Displays", "GuideStep1"),
        ("SnapNav", "GuideStep2"),
        ("RecorderTitle", "GuideStepRecorder"),
        ("ClipNav", "GuideStep3"),
        ("ScenariosNav", "GuideStepScenarios"),
        ("Shortcuts", "GuideStep4")
    ];

    private void DismissWelcome_Click(object sender, RoutedEventArgs e) => DismissWelcome();

    private void DismissWelcome()
    {
        if (_preferences.WelcomeDismissed) return;
        _preferences.WelcomeDismissed = true;
        WelcomePanel.Visibility = Visibility.Collapsed;
        TrySavePreferences();
    }

    private void StartGuide_Click(object sender, RoutedEventArgs e) => StartGuide();

    private void StartGuide()
    {
        DismissWelcome();
        _guideStep = 0;
        Navigate(AboutPage, NavAbout);
        GuidePanel.Visibility = Visibility.Visible;
        RefreshGuide();
        AnimatePage(GuideStepContent);
        GuideNext.Focus();
    }

    private void GuidePrevious_Click(object sender, RoutedEventArgs e)
    {
        _guideStep = Math.Max(0, _guideStep - 1);
        RefreshGuide();
        AnimatePage(GuideStepContent);
    }

    private void GuideNext_Click(object sender, RoutedEventArgs e)
    {
        if (_guideStep == GuideSteps.Length - 1)
        {
            GuidePanel.Visibility = Visibility.Collapsed;
            StartGuideButton.Focus();
            return;
        }
        _guideStep++;
        RefreshGuide();
        AnimatePage(GuideStepContent);
    }

    private void GuideOpen_Click(object sender, RoutedEventArgs e)
    {
        switch (_guideStep)
        {
            case 0: Navigate(OverviewPage, NavOverview); break;
            case 1: Navigate(SnapPage, NavSnap); break;
            case 2: OpenRecorder(); break;
            case 3: Navigate(ClipPage, NavClip); break;
            case 4: OpenScenarios(); break;
            case 5: Navigate(HotkeysPage, NavHotkeys); break;
        }
    }

    private void RefreshGuide()
    {
        var step = GuideSteps[_guideStep];
        GuideStepTitle.Text = T(step.Title);
        GuideStepBody.Text = T(step.Body);
        GuideStepNumber.Text = $"{_guideStep + 1} / {GuideSteps.Length}";
        GuidePrevious.IsEnabled = _guideStep > 0;
        GuideNext.Content = T(_guideStep == GuideSteps.Length - 1 ? "GuideFinish" : "GuideNext");
    }
}
