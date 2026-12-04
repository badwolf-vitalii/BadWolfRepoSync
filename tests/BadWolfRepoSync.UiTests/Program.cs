using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BadWolfRepoSync.Core;

namespace BadWolfRepoSync.UiTests;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        string root = Path.Combine(Path.GetTempPath(), "bwrs-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var app = new App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            var store = new LocalStore(Path.Combine(root, "store"));
            string git = Path.Combine(root, "Git Extensions", "GitExtensions.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(git)!);
            File.WriteAllBytes(git, Array.Empty<byte>()); // Only validate launch metadata; never run the fixture.
            string repository = Path.Combine(root, "repository with spaces");
            Directory.CreateDirectory(repository);
            var profile = new ProjectProfile { Name = "UI test", GitHubPath = repository, AzurePath = repository };
            var settings = new AppSettings { Profiles = new() { profile }, LastProfileId = profile.Id, GitExtensionsPath = git };
            store.SaveSettings(settings);

            var window = new MainWindow(store);
            var table = Find<DataGrid>(window, "Changes");
            var github = Find<Button>(window, "GitHubGitExtensions");
            var azure = Find<Button>(window, "AzureGitExtensions");
            Check(github.Visibility == Visibility.Visible && azure.Visibility == Visibility.Visible, "Both Git Extensions buttons visible with existing executable");

            var size = new Size(1260, 780);
            var layout = (FrameworkElement)window.Content;
            void Layout()
            {
                layout.Measure(size);
                layout.Arrange(new Rect(size));
                layout.UpdateLayout();
            }
            Layout();
            double expanded = table.ActualHeight;
            Check(expanded >= 300, $"Table has sufficient height with settings open ({expanded:F0} DIP)");
            Find<Button>(window, "ProjectSettingsToggle").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Layout();
            Check(Find<Border>(window, "ProjectSettings").Visibility == Visibility.Collapsed &&
                table.ActualHeight > expanded + 90, "Collapsing settings frees table space");

            var themeButton = Find<Button>(window, "ThemeToggle");
            Color light = ((SolidColorBrush)window.Background).Color;
            Color lightButton = ((SolidColorBrush)themeButton.Background).Color;
            Check((string)themeButton.Content == "☾ Dark" && themeButton.MinHeight == 26, "Compact moon button offers dark theme");
            themeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Color dark = ((SolidColorBrush)window.Background).Color;
            Check(light != dark && dark.R < 60 && dark.G < 60 && dark.B < 60, "Live dark palette");
            Check((string)themeButton.Content == "☀ Light" && ((SolidColorBrush)themeButton.Background).Color != lightButton,
                "Sun button offers light theme and follows palette");
            Check(store.LoadSettings().DarkTheme, "Theme button persists dark preference");
            var dialog = new ToolsWindow(settings);
            Check(((SolidColorBrush)dialog.Background).Color == dark, "External tools inherit the dark palette");
            dialog.Close();
            themeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(((SolidColorBrush)window.Background).Color == light, "Restore light palette");
            Check((string)themeButton.Content == "☾ Dark" && !store.LoadSettings().DarkTheme, "Theme button restores moon and saves light preference");

            var row = new ChangeRow { RelativePath = "test.cs", Kind = ChangeKind.Modified, Reason = "Test", CanApply = true };
            int diffs = 0;
            void OpenDiff() => diffs++;
            Check(ChangeGridActions.Handle(row, Key.Space, false, OpenDiff) && row.IsSelected, "Space selects");
            Check(ChangeGridActions.Handle(row, Key.Space, true, OpenDiff) && row.IsSelected, "Held Space does not retoggle");
            Check(ChangeGridActions.Handle(row, Key.Space, false, OpenDiff) && !row.IsSelected, "Space deselects");
            Check(ChangeGridActions.Handle(row, Key.Enter, false, OpenDiff) && diffs == 1, "Enter opens diff");
            Check(ChangeGridActions.Handle(row, Key.Enter, true, OpenDiff) && diffs == 1, "Held Enter does not reopen diff");
            Check(!ChangeGridActions.Handle(row, Key.Down, false, OpenDiff), "Arrow keys remain available to grid");
            var blocked = new ChangeRow { RelativePath = "blocked.cs", Kind = ChangeKind.Blocked, Reason = "Test", CanApply = false };
            Check(ChangeGridActions.Handle(blocked, Key.Space, false, OpenDiff) && !blocked.IsSelected, "Blocked file stays unchecked");

            var info = GitExtensionsLauncher.CreateStartInfo(git, repository);
            Check(info.WorkingDirectory == repository && info.ArgumentList.SequenceEqual(new[] { "browse", repository }),
                "Git Extensions uses correct root and preserves spaces in arguments");
            File.Delete(git);
            Check(!GitExtensionsLauncher.IsAvailable(git), "Missing executable detected");
            window.Close();
            var unavailable = new MainWindow(store);
            Check(Find<Button>(unavailable, "GitHubGitExtensions").Visibility == Visibility.Collapsed &&
                Find<Button>(unavailable, "AzureGitExtensions").Visibility == Visibility.Collapsed, "Missing executable hides both buttons");
            unavailable.Close();

            settings.DarkTheme = true;
            store.SaveSettings(settings);
            var restored = new MainWindow(store);
            Check(((SolidColorBrush)restored.Background).Color == dark, "Saved dark theme restored at startup");
            restored.Close();
            Console.WriteLine("All WPF smoke checks passed.");
        }
        finally
        {
            app.Shutdown();
            Directory.Delete(root, true);
        }
    }

    private static T Find<T>(Window window, string name) where T : FrameworkElement =>
        (T)(window.FindName(name) ?? throw new InvalidOperationException("Missing control: " + name));

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("FAILED: " + name);
        Console.WriteLine("PASS: " + name);
    }
}
