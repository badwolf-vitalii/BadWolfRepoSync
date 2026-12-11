using System.IO;
using System.Diagnostics;
using System.Windows.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BadWolfRepoSync.Core;

namespace BadWolfRepoSync.UiTests;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // A separate process exercises the actual mutex and native Windows
        // message handoff, rather than a second window on the same thread.
        if (args.Length >= 2 && args[0] == "--single-instance-probe")
        {
            using var instance = new SingleInstance(args[1]);
            Environment.ExitCode = instance.StartOrActivate() ? 2 : 0;
            return;
        }

        if (args.Length >= 1 && args[0] == "--startup-argument-probe")
        {
            var profile = new ProjectProfile
            {
                GitHubPath = Environment.GetEnvironmentVariable("BWRS_STARTUP_TEST_ROOT") ?? ""
            };
            var settings = new AppSettings { Profiles = new() { profile } };
            Environment.ExitCode = StartupProfileSelector.FindMatch(settings, args.Skip(1).ToArray()) == profile.Id
                ? 0 : 1;
            return;
        }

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
            string azureRepository = Path.Combine(root, "azure repository");
            Directory.CreateDirectory(azureRepository);
            var profile = new ProjectProfile { Name = "UI test", GitHubPath = repository, AzurePath = azureRepository };
            var settings = new AppSettings { Profiles = new() { profile }, LastProfileId = profile.Id, GitExtensionsPath = git };
            store.SaveSettings(settings);

            var window = new MainWindow(store);
            Check(window.Icon is BitmapSource { PixelWidth: > 0, PixelHeight: > 0 }, "Main window uses packaged application icon");
            Check(Find<Image>(window, "HeaderIcon").Source is BitmapSource { PixelWidth: 128, PixelHeight: 128 },
                "Header uses high-resolution application icon");
            var iconResource = System.Windows.Application.GetResourceStream(
                new Uri("/BadWolfRepoSync;component/Assets/BadWolfRepoSync.ico", UriKind.Relative))
                ?? throw new InvalidOperationException("Application icon resource missing");
            using (var stream = iconResource.Stream)
            {
                var decoder = new IconBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                var actualSizes = decoder.Frames.Select(frame => frame.PixelWidth).OrderBy(size => size);
                Check(actualSizes.SequenceEqual(new[] { 16, 20, 24, 32, 40, 48, 64, 128, 256 }) &&
                    decoder.Frames.All(frame => frame.PixelWidth == frame.PixelHeight), "ICO has all nine Windows icon sizes");
            }
            var table = Find<DataGrid>(window, "Changes");
            var github = Find<Button>(window, "GitHubGitExtensions");
            var azure = Find<Button>(window, "AzureGitExtensions");
            Check(github.Visibility == Visibility.Visible && azure.Visibility == Visibility.Visible, "Both Git Extensions buttons visible with existing executable");
            var pull = Find<Button>(window, "GitHubPullButton");
            Check(pull.IsEnabled && pull.Content is System.Windows.Shapes.Path && pull.Width == 34,
                "GitHub Pull is an enabled compact icon button");
            var pullAndSync = Find<Button>(window, "GitHubPullAndSyncButton");
            Check(pullAndSync.IsEnabled && pullAndSync.Content is System.Windows.Shapes.Path && pullAndSync.Width == 34,
                "Pull & Sync is an enabled compact icon button");
            Check(window.FindName("AzurePullButton") == null && window.FindName("AzurePullAndSyncButton") == null,
                "No Azure pull or Pull & Sync button");
            foreach (string name in new[] { "GitHubBrowseButton", "GitHubOpenButton", "GitHubGitExtensions",
                "AzureBrowseButton", "AzureOpenButton", "AzureGitExtensions", "GitHubPullButton", "GitHubPullAndSyncButton" })
            {
                var button = Find<Button>(window, name);
                Check(button.Content is System.Windows.Shapes.Path { Data: not null } &&
                    button.Width == 34 && button.ToolTip is string tip && !string.IsNullOrWhiteSpace(tip) &&
                    !string.IsNullOrWhiteSpace(System.Windows.Automation.AutomationProperties.GetName(button)),
                    name + " is a compact accessible icon button");
            }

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
            Check(dialog.Icon is BitmapSource { PixelWidth: > 0, PixelHeight: > 0 }, "External tools use packaged application icon");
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
            Check(Find<Button>(unavailable, "GitHubPullButton").IsEnabled &&
                Find<Button>(unavailable, "GitHubPullAndSyncButton").IsEnabled, "Pull actions do not require Git Extensions");
            unavailable.Close();

            var emptyStore = new LocalStore(Path.Combine(root, "empty-store"));
            var empty = new MainWindow(emptyStore);
            Check(!Find<Button>(empty, "GitHubPullButton").IsEnabled &&
                !Find<Button>(empty, "GitHubPullAndSyncButton").IsEnabled, "Pull actions are disabled without repository paths");
            empty.Close();

            settings.DarkTheme = true;
            store.SaveSettings(settings);
            var restored = new MainWindow(store);
            Check(((SolidColorBrush)restored.Background).Color == dark, "Saved dark theme restored at startup");
            restored.Close();
            TestPullAndSync(root);
            TestLastActiveProfile(root);
            TestStartupProfileSelection(root);
            TestFilteredSelection(root);
            TestDestinationChangeSelection(root);
            TestKeyboardShortcuts(root);
            TestSingleInstanceActivation(root);
            Console.WriteLine("All WPF smoke checks passed.");
        }
        finally
        {
            app.Shutdown();
            // Git for Windows marks some fixture files as read-only.
            foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                var attributes = File.GetAttributes(file);
                if ((attributes & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
            }
            Directory.Delete(root, true);
        }
    }


    private static void TestPullAndSync(string root)
    {
        string remote = Path.Combine(root, "pull sync remote");
        string github = Path.Combine(root, "pull sync github");
        string azure = Path.Combine(root, "pull sync azure");
        Directory.CreateDirectory(Path.Combine(remote, "src"));
        Git(remote, "init", "-b", "main");
        Git(remote, "config", "user.email", "test@example.invalid");
        Git(remote, "config", "user.name", "Test");
        Git(remote, "config", "core.autocrlf", "false");
        File.WriteAllText(Path.Combine(remote, "src", "shared.cs"), "original");
        Git(remote, "add", ".");
        Git(remote, "commit", "-m", "initial");
        Git(root, "clone", remote, github);
        Git(root, "clone", remote, azure);

        var store = new LocalStore(Path.Combine(root, "pull-sync-store"));
        var profile = new ProjectProfile { Name = "Pull & Sync fixture", GitHubPath = github, AzurePath = azure };
        string gitExtensions = Path.Combine(root, "Late GitExtensions.exe");
        store.SaveSettings(new AppSettings { Profiles = new() { profile }, LastProfileId = profile.Id, GitExtensionsPath = gitExtensions });
        var launches = new List<ProcessStartInfo>();
        var window = new MainWindow(store, launches.Add);
        var table = Find<DataGrid>(window, "Changes");
        var apply = Find<Button>(window, "ApplyButton");
        var summary = Find<TextBlock>(window, "ScanSummary");
        ChangeRow[] Rows() => (table.ItemsSource as IEnumerable<ChangeRow>)?.ToArray()
            ?? throw new InvalidOperationException("Expected a fresh scan.");
        void Pull(bool scan) => Complete(() => window.PullGitHubAsync(scan));

        try
        {
            Pull(true);
            Check(Rows().Length == 0 && !apply.IsEnabled, "Pull & Sync scans an already up-to-date branch");

            File.WriteAllText(Path.Combine(remote, "src", "shared.cs"), "updated");
            File.WriteAllText(Path.Combine(remote, "src", "new.cs"), "new");
            Git(remote, "add", ".");
            Git(remote, "commit", "-m", "remote update");
            TestFocusAfterPullAndSync(window, gitExtensions, github, azure, launches);
            var rows = Rows();
            Check(rows.Length == 2 && rows.Single(row => row.RelativePath == "shared.cs") is { Kind: ChangeKind.Modified, IsSelected: true } &&
                rows.Single(row => row.RelativePath == "new.cs") is { Kind: ChangeKind.Added, IsSelected: false } &&
                apply.IsEnabled, "Pull & Sync preserves the normal safe selection rules");
            Check(summary.Text.Contains("GitHub → Azure") &&
                File.ReadAllText(Path.Combine(github, "src", "shared.cs")) == "updated" &&
                File.ReadAllText(Path.Combine(azure, "src", "shared.cs")) == "original" &&
                !File.Exists(Path.Combine(azure, "src", "new.cs")),
                "Pull & Sync updates GitHub and scans without modifying Azure");

            Pull(false);
            Check(table.ItemsSource == null && !apply.IsEnabled, "Plain Pull clears the preview without scanning");
            Pull(true);
            Check(Rows().Length == 2, "Pull & Sync scans existing differences even with no new commits");

            File.WriteAllText(Path.Combine(github, "src", "shared.cs"), "dirty");
            ExpectFailure(() => Pull(true));
            Check(table.ItemsSource == null && !apply.IsEnabled && summary.Text.StartsWith("Pull failed"),
                "Failed pull clears the preview and skips the scan");
            Git(github, "restore", "src/shared.cs");

            Directory.Delete(Path.Combine(azure, "src"), true);
            File.WriteAllText(Path.Combine(remote, "src", "shared.cs"), "second update");
            Git(remote, "add", ".");
            Git(remote, "commit", "-m", "second remote update");
            ExpectFailure(() => Pull(true));
            Check(File.ReadAllText(Path.Combine(github, "src", "shared.cs")) == "second update" &&
                table.ItemsSource == null && !apply.IsEnabled && summary.Text.Contains("Pull completed, but synchronization scan failed"),
                "Scan failure is reported separately after successful pull");

            var azurePath = Find<TextBox>(window, "AzurePath");
            azurePath.Text = github;
            ExpectFailure(() => Pull(true));
            Check(summary.Text.Contains("Pull completed, but synchronization scan failed"),
                "Overlapping roots are rejected before starting another pull");
        }
        finally { window.Close(); }
    }

    private static void TestFocusAfterPullAndSync(MainWindow window, string gitExtensions,
        string github, string azure, List<ProcessStartInfo> launches)
    {
        var content = Find<Grid>(window, "MainContent");
        var filter = Find<TextBox>(window, "Filter");
        var profileName = Find<TextBox>(window, "ProfileName");
        var apply = Find<Button>(window, "ApplyButton");
        window.Show();
        try
        {
            window.Activate();
            Complete(async () =>
            {
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                bool active = window.IsActive;
                if (active)
                {
                    Check(window.IsKeyboardFocusWithin, "Startup has keyboard focus for shortcuts");
                    Check(profileName.Focus() && profileName.IsKeyboardFocused, "Fixture establishes focus before F6");
                }
                else Console.WriteLine("SKIP: Interactive desktop is unavailable; physical keyboard-focus assertions require an active window.");

                bool locked = false;
                bool windowKeptEnabled = false;
                var completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                void LockChanged(object sender, DependencyPropertyChangedEventArgs e)
                {
                    if (!content.IsEnabled)
                    {
                        locked = true;
                        windowKeptEnabled = window.IsEnabled;
                    }
                    else if (locked) completed.TrySetResult(true);
                }
                content.IsEnabledChanged += LockChanged;
                try
                {
                    Check(window.HandleShortcut(Key.F6, ModifierKeys.None), "F6 invokes Pull & Sync");
                    Check(locked, "F6 enters the shared operation lock");
                    await completed.Task.WaitAsync(TimeSpan.FromSeconds(45));
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                }
                finally { content.IsEnabledChanged -= LockChanged; }

                Check(windowKeptEnabled,
                    "Pull & Sync locks content without disabling the native window");
                Check(content.IsEnabled && window.IsEnabled && apply.IsEnabled,
                    "Pull & Sync unlocks controls and enables Apply");
                if (active && window.IsActive)
                    Check(profileName.IsKeyboardFocused && window.IsKeyboardFocusWithin,
                        "F6 restores previous keyboard focus without Tab or window activation");

                // Unlike the mapping tests, route the actual WPF preview
                // event from the focused control after the real Pull & Sync.
                // Substitute only the process start; real path validation and
                // argument construction still run.
                void PressKey(Key key, bool expectedHandled = true, UIElement? targetOverride = null)
                {
                    var source = PresentationSource.FromVisual(window)
                        ?? throw new InvalidOperationException("Window has no presentation source");
                    var target = targetOverride ?? (window.IsKeyboardFocusWithin && Keyboard.FocusedElement is UIElement focused
                        ? focused : filter);
                    var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key)
                    {
                        RoutedEvent = Keyboard.PreviewKeyDownEvent
                    };
                    target.RaiseEvent(args);
                    Check(args.Handled == expectedHandled, key + (expectedHandled
                        ? " routed to the window shortcut handler" : " left available for text input"));
                }

                Check(Find<Button>(window, "GitHubGitExtensions").Visibility == Visibility.Collapsed,
                    "Unavailable Git Extensions button starts collapsed");
                File.WriteAllBytes(gitExtensions, Array.Empty<byte>());
                PressKey(Key.F7);
                Check(launches.Count == 1 &&
                    launches[0].FileName == gitExtensions &&
                    launches[0].WorkingDirectory == github &&
                    launches[0].ArgumentList.SequenceEqual(new[] { "browse", github }),
                    "F7 launches Git Extensions immediately after F6 even with stale button availability");
                Check(Find<Button>(window, "GitHubGitExtensions").Visibility == Visibility.Visible,
                    "F7 refreshes repository action availability");

                PressKey(Key.F8);
                Check(launches.Count == 2 && launches[1].WorkingDirectory == azure &&
                    launches[1].ArgumentList.SequenceEqual(new[] { "browse", azure }),
                    "F8 uses the same direct launch route for Azure");

                window.HandleShortcut(Key.F1, ModifierKeys.Control);
                Check(Find<Border>(window, "ProjectSettings").Visibility == Visibility.Collapsed,
                    "Project settings collapsed for shortcut regression");
                PressKey(Key.F7);
                Check(launches.Count == 3 && launches[2].WorkingDirectory == github,
                    "F7 works with project settings hidden");
                PressKey(Key.F1);
                var profiles = Find<ComboBox>(window, "Profiles");
                Check(Find<Border>(window, "ProjectSettings").Visibility == Visibility.Visible,
                    "F1 reveals hidden project settings");
                if (active && window.IsActive)
                    Check(profiles.IsKeyboardFocusWithin, "F1 focuses the profile combo box");

                var rows = Find<DataGrid>(window, "Changes").Items.OfType<ChangeRow>().ToArray();
                Check(rows.Length == 2 && rows.Count(row => row.IsSelected) == 1,
                    "Asterisk test starts with one selected and one unselected change");
                foreach (string fieldName in new[] { "ProfileName", "GitHubPath", "AzurePath", "IgnoreRules", "Filter" })
                {
                    var field = Find<TextBox>(window, fieldName);
                    if (active && window.IsActive)
                        Check(field.Focus() && field.IsKeyboardFocused, fieldName + " can receive keyboard input");

                    PressKey(Key.Multiply, expectedHandled: false, targetOverride: field);
                    Check(!window.TryResolveInputShortcut(Key.Z, ModifierKeys.Control, field, out _),
                        fieldName + " keeps Ctrl+Z for native text undo");
                    Check(rows.Count(row => row.IsSelected) == 1,
                        fieldName + " preserves file selection while typing an asterisk");
                }

                PressKey(Key.F3);
                if (active && window.IsActive)
                    Check(filter.IsKeyboardFocused, "F3 returns keyboard focus to Filter");
                Check(window.TryResolveInputShortcut(Key.Enter, ModifierKeys.Control, filter, out var applyGesture) &&
                    applyGesture == (Key.Enter, ModifierKeys.Control),
                    "Ctrl+Enter remains an application shortcut while editing Filter");

                var table = Find<DataGrid>(window, "Changes");
                if (active && window.IsActive)
                    Check(table.Focus() && table.IsKeyboardFocusWithin, "Changes table can receive keyboard input");
                Check(window.TryResolveInputShortcut(Key.Z, ModifierKeys.Control, table, out var undoGesture) &&
                    undoGesture == (Key.Z, ModifierKeys.Control),
                    "Ctrl+Z outside a text editor retains synchronization undo");
                PressKey(Key.Multiply, targetOverride: table);
                Check(rows.All(row => row.IsSelected), "Numeric keypad asterisk selects all applicable changes outside text fields");
                PressKey(Key.Multiply, targetOverride: table);
                Check(rows.All(row => !row.IsSelected), "Second numeric keypad asterisk deselects every change");
                Find<Button>(window, "SelectSafeButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                // Cover the shared lock for scans, Apply, Undo and other
                // asynchronous commands. A focused control can become invalid.
                if (active && window.IsActive) profileName.Focus();
                bool sharedLock = false;
                bool shortcutSuppressed = false;
                await window.RunAsync(async () =>
                {
                    await Dispatcher.Yield(DispatcherPriority.Background);
                    sharedLock = window.IsEnabled && !content.IsEnabled && !filter.IsEnabled;
                    shortcutSuppressed = window.HandleShortcut(Key.N, ModifierKeys.Control) &&
                        window.HandleShortcut(Key.F7, ModifierKeys.None) &&
                        window.HandleShortcut(Key.Multiply, ModifierKeys.None) &&
                        rows.Count(row => row.IsSelected) == 1 &&
                        launches.Count == 3 && profileName.Text == "Pull & Sync fixture";
                    profileName.IsEnabled = false;
                });
                Check(sharedLock, "Shared async lock keeps the window enabled and disables controls");
                Check(shortcutSuppressed, "Busy window consumes shortcuts without starting another action");
                Check(content.IsEnabled && window.IsEnabled, "Shared async lock releases all controls");
                if (active && window.IsActive)
                    Check(filter.IsKeyboardFocused, "Invalid previous focus falls back to Filter");
                profileName.IsEnabled = true;

                window.HandleShortcut(Key.F7, ModifierKeys.None, isRepeat: true);
                Check(launches.Count == 3, "Holding F7 does not launch another Git Extensions process");
                File.Delete(gitExtensions);
                PressKey(Key.F7);
                Check(launches.Count == 3 &&
                    Find<TextBlock>(window, "Status").Text.Contains("Configure a valid GitExtensions.exe"),
                    "Unavailable Git Extensions shortcut gives a diagnostic instead of silently doing nothing");
            });
        }
        finally { window.Hide(); }
    }

    private static void TestLastActiveProfile(string root)
    {
        var store = new LocalStore(Path.Combine(root, "profile-restore-store"));
        var first = new ProjectProfile { Name = "First profile", GitHubPath = Path.Combine(root, "first") };
        var second = new ProjectProfile { Name = "Second profile", GitHubPath = Path.Combine(root, "second") };
        store.SaveSettings(new AppSettings { Profiles = new() { first, second }, LastProfileId = first.Id });
        var window = new MainWindow(store);
        var profiles = Find<ComboBox>(window, "Profiles");
        Check((profiles.SelectedItem as ProjectProfile)?.Id == first.Id, "Initial saved profile restored");
        profiles.SelectedItem = profiles.Items.OfType<ProjectProfile>().Single(p => p.Id == second.Id);
        Check(store.LoadSettings().LastProfileId == second.Id, "Selecting a profile persists it without Save profile");
        window.Close();

        var reopened = new MainWindow(store);
        try
        {
            var restored = Find<ComboBox>(reopened, "Profiles");
            Check((restored.SelectedItem as ProjectProfile)?.Id == second.Id &&
                Find<TextBox>(reopened, "GitHubPath").Text == second.GitHubPath &&
                Find<TextBox>(reopened, "ProfileName").Text == second.Name, "Next launch restores last active profile and its settings");
            restored.SelectedItem = restored.Items.OfType<ProjectProfile>().Single(p => p.Id == first.Id);
            Check(store.LoadSettings().LastProfileId == first.Id, "Switching back updates the remembered profile");
        }
        finally { reopened.Close(); }
    }

    private static void TestFilteredSelection(string root)
    {
        string github = Path.Combine(root, "filtered github");
        string azure = Path.Combine(root, "filtered azure");
        foreach (string repo in new[] { github, azure })
        {
            Directory.CreateDirectory(Path.Combine(repo, "src"));
            Git(repo, "init", "-b", "main");
            Git(repo, "config", "user.email", "test@example.invalid");
            Git(repo, "config", "user.name", "Test");
            Git(repo, "config", "core.autocrlf", "false");
            File.WriteAllText(Path.Combine(repo, "src", "visible-modified.cs"), "original");
            File.WriteAllText(Path.Combine(repo, "src", "hidden-modified.cs"), "original");
            Git(repo, "add", ".");
            Git(repo, "commit", "-m", "initial");
        }

        var store = new LocalStore(Path.Combine(root, "filtered-store"));
        var profile = new ProjectProfile { Name = "Filtered selection fixture", GitHubPath = github, AzurePath = azure };
        store.SaveSettings(new AppSettings { Profiles = new() { profile }, LastProfileId = profile.Id });
        var window = new MainWindow(store);
        var table = Find<DataGrid>(window, "Changes");
        var filter = Find<TextBox>(window, "Filter");
        var apply = Find<Button>(window, "ApplyButton");
        var summary = Find<TextBlock>(window, "SelectionSummary");
        void Click(string name) => Find<Button>(window, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        ChangeRow[] AllRows() => ((IEnumerable<ChangeRow>)table.ItemsSource).ToArray();
        ChangeRow[] VisibleRows() => table.Items.OfType<ChangeRow>().ToArray();
        void Scan(SyncDirection direction) => Complete(() => window.Scan(direction));

        try
        {
            Scan(SyncDirection.GitHubToAzure);
            File.WriteAllText(Path.Combine(github, "src", "visible-modified.cs"), "updated visible");
            File.WriteAllText(Path.Combine(github, "src", "hidden-modified.cs"), "updated hidden");
            File.WriteAllText(Path.Combine(github, "src", "visible-new.cs"), "new");
            File.WriteAllText(Path.Combine(azure, "src", "visible-preserved.cs"), "preserve");
            Scan(SyncDirection.GitHubToAzure);
            Check(AllRows().Length == 4, "Filtered fixture includes applicable and preserved files");
            var mergeRow = AllRows().Single(r => r.RelativePath == "visible-modified.cs");
            table.SelectedItem = mergeRow;
            Check(Find<Button>(window, "MergeButton").IsEnabled && Find<Button>(window, "EditSourceButton").IsEnabled &&
                Find<Button>(window, "EditDestinationButton").IsEnabled, "File shortcuts available for an appropriate selected row");
            mergeRow.SetMergeResult(Path.Combine(root, "fixture-merge.cs"), mergeRow.SourceHash!);
            Check(Find<Button>(window, "ClearMergeButton").IsEnabled, "Clear merge action enabled for a merge result");
            Check(window.HandleShortcut(Key.Delete, ModifierKeys.Control) && mergeRow.MergedFile == null &&
                !Find<Button>(window, "ClearMergeButton").IsEnabled, "Ctrl+Del clears the actual selected merge result");
            table.SelectedItem = null;
            Check(!Find<Button>(window, "EditSourceButton").IsEnabled && !Find<Button>(window, "MergeButton").IsEnabled,
                "Row actions disabled when no file is selected");
            Click("DeselectAllButton");
            filter.Text = "visible";
            Check(VisibleRows().Length == 3, "Filter changes the actual DataGrid view");
            Click("SelectSafeButton");
            Check(AllRows().Where(r => r.IsSelected).Select(r => r.RelativePath).SequenceEqual(new[] { "visible-modified.cs" }),
                "Select safe only affects visible recommended files");
            Check(window.HandleShortcut(Key.Multiply, ModifierKeys.None), "Asterisk invokes the selection toggle");
            Check(AllRows().Count(r => r.IsSelected) == 2 &&
                !AllRows().Single(r => r.RelativePath == "hidden-modified.cs").IsSelected &&
                !AllRows().Single(r => r.RelativePath == "visible-preserved.cs").IsSelected,
                "Asterisk selects all applicable visible rows and excludes hidden and non-applicable rows");
            Check(window.HandleShortcut(Key.Multiply, ModifierKeys.None, isRepeat: true) &&
                AllRows().Count(r => r.IsSelected) == 2, "Holding asterisk does not toggle twice");
            filter.Text = "";
            Click("SelectAllButton");
            filter.Text = "visible";
            Check(summary.Text == "2 / 2 selected · 1 hidden selected" && apply.IsEnabled,
                "Selection summary counts only visible applicable selections and reports hidden selections");
            filter.Text = "no matching file";
            Check(VisibleRows().Length == 0 && !apply.IsEnabled, "Apply is disabled when all selected files are hidden");
            Check(window.HandleShortcut(Key.Multiply, ModifierKeys.None) && AllRows().Count(r => r.IsSelected) == 3,
                "Asterisk with no visible applicable changes preserves hidden selections");
            Check(apply.ToolTip.ToString()!.Contains("(Ctrl+Enter)") && window.HandleShortcut(Key.Enter, ModifierKeys.Control),
                "Ctrl+Enter remains documented and does not invoke a disabled filtered Apply");
            ExpectFailure(() => Complete(() => window.ApplySelectedAsync(_ => throw new Exception("Unexpected confirmation"))));
            filter.Text = "visible";
            Check(window.HandleShortcut(Key.Multiply, ModifierKeys.None) &&
                AllRows().All(r => !r.IsSelected) && !apply.IsEnabled,
                "Asterisk when all visible applicable rows are selected deselects hidden as well as visible files");

            filter.Text = "";
            Click("SelectAllButton");
            filter.Text = "visible";
            string? confirmation = null;
            Complete(() => window.ApplySelectedAsync(message => { confirmation = message; return false; }));
            Check(confirmation?.Contains("2 visible selected files") == true &&
                File.ReadAllText(Path.Combine(azure, "src", "visible-modified.cs")) == "original",
                "Confirmation reports only visible selection and cancellation writes nothing");
            Complete(() => window.ApplySelectedAsync(_ => true));
            Check(File.ReadAllText(Path.Combine(azure, "src", "visible-modified.cs")) == "updated visible" &&
                File.ReadAllText(Path.Combine(azure, "src", "visible-new.cs")) == "new" &&
                File.ReadAllText(Path.Combine(azure, "src", "hidden-modified.cs")) == "original" &&
                File.ReadAllText(Path.Combine(azure, "src", "visible-preserved.cs")) == "preserve",
                "Apply writes only checked visible files and preserves hidden and non-applicable files");
            var transaction = store.History().Single();
            Check(transaction.Items.Select(i => i.RelativePath).OrderBy(p => p).SequenceEqual(new[] { "visible-modified.cs", "visible-new.cs" }),
                "Transaction and backup contain only visible selected files");

            filter.Text = "";
            Scan(SyncDirection.AzureToGitHub);
            Check(AllRows().Length == 2 && apply.IsEnabled, "Full refresh available with all differences visible and selected");
            filter.Text = "hidden-modified";
            Check(!apply.IsEnabled && apply.ToolTip.ToString()!.Contains("filter"), "Full refresh disabled when the filter hides differences");
            ExpectFailure(() => Complete(() => window.ApplySelectedAsync(_ => throw new Exception("Unexpected confirmation"))));
            Check(File.ReadAllText(Path.Combine(github, "src", "hidden-modified.cs")) == "updated hidden" &&
                !File.Exists(Path.Combine(github, "src", "visible-preserved.cs")), "Filtered mirror rejection makes no changes");
            filter.Text = "";
            Check(apply.IsEnabled, "Clearing the filter restores full refresh availability");
        }
        finally { window.Close(); }
    }

    private static void TestDestinationChangeSelection(string root)
    {
        string github = Path.Combine(root, "review ui github");
        string azure = Path.Combine(root, "review ui azure");
        foreach (string repo in new[] { github, azure })
        {
            Directory.CreateDirectory(Path.Combine(repo, "src"));
            Git(repo, "init", "-b", "main");
            Git(repo, "config", "user.email", "test@example.invalid");
            Git(repo, "config", "user.name", "Test");
            Git(repo, "config", "core.autocrlf", "false");
            File.WriteAllText(Path.Combine(repo, "src", "restore.cs"), "source");
            File.WriteAllText(Path.Combine(repo, "src", "replace.cs"), "source");
            File.WriteAllText(Path.Combine(repo, "src", "delete.cs"), "delete");
            Git(repo, "add", ".");
            Git(repo, "commit", "-m", "initial");
        }
        var store = new LocalStore(Path.Combine(root, "review-ui-store"));
        var profile = new ProjectProfile { Name = "Destination review UI fixture", GitHubPath = github, AzurePath = azure };
        store.SaveSettings(new AppSettings { Profiles = new() { profile }, LastProfileId = profile.Id });
        var window = new MainWindow(store);
        var table = Find<DataGrid>(window, "Changes");
        var filter = Find<TextBox>(window, "Filter");
        var apply = Find<Button>(window, "ApplyButton");
        void Scan() => Complete(() => window.Scan(SyncDirection.GitHubToAzure));
        ChangeRow Get(string path) => ((IEnumerable<ChangeRow>)table.ItemsSource).Single(r => r.RelativePath == path);
        void Click(string name) => Find<Button>(window, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        try
        {
            window.Show();
            Scan();
            File.Delete(Path.Combine(azure, "src", "restore.cs"));
            File.WriteAllText(Path.Combine(azure, "src", "replace.cs"), "local edit");
            File.Delete(Path.Combine(github, "src", "delete.cs"));
            File.WriteAllText(Path.Combine(azure, "src", "local-only.cs"), "keep");
            Scan();
            var restore = Get("restore.cs");
            var replace = Get("replace.cs");
            var localOnly = Get("local-only.cs");
            var delete = Get("delete.cs");
            Click("SelectSafeButton");
            Check(!apply.IsEnabled && !restore.IsSelected && !replace.IsSelected && !delete.IsSelected,
                "Select safe leaves destination-only changes and source deletions unchecked");
            Check(restore.CanApply && restore.Action == "Add" && replace.CanApply && replace.Action == "Replace" &&
                delete.CanApply && delete.Action == "Delete" && !localOnly.CanApply,
                "Ordinary preview distinguishes Add, Replace, Delete and protected rows");

            // Check the actual bound checkbox, not a special override command.
            CheckBox? FindCheckBox(DependencyObject parent)
            {
                if (parent is CheckBox checkbox) return checkbox;
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
                    if (FindCheckBox(VisualTreeHelper.GetChild(parent, i)) is CheckBox child) return child;
                return null;
            }
            table.ScrollIntoView(restore);
            window.UpdateLayout();
            var container = table.ItemContainerGenerator.ContainerFromItem(restore) as DataGridRow
                ?? throw new InvalidOperationException("Row container unavailable");
            var check = FindCheckBox(container) ?? throw new InvalidOperationException("Apply checkbox unavailable");
            Check(check.IsEnabled && check.IsChecked == false, "Restoration checkbox is immediately available");
            check.IsChecked = true;
            Check(restore.IsSelected && apply.IsEnabled, "Ordinary checkbox selects a preserved row");
            Click("DeselectAllButton");
            Check(!restore.IsSelected && restore.CanApply && !apply.IsEnabled, "Deselect all clears selection, not availability");
            Click("SelectAllButton");
            Check(restore.IsSelected && replace.IsSelected && delete.IsSelected && !localOnly.IsSelected &&
                Find<TextBlock>(window, "SelectionSummary").Text == "3 / 3 selected",
                "Select all applicable includes restored, replaced and deleted files");
            Check(window.HandleShortcut(Key.Multiply, ModifierKeys.None) &&
                !restore.IsSelected && !replace.IsSelected && !delete.IsSelected,
                "Asterisk deselects ordinary applicable files");
            Check(window.HandleShortcut(Key.Multiply, ModifierKeys.None) &&
                restore.IsSelected && replace.IsSelected && delete.IsSelected && !localOnly.IsSelected,
                "Asterisk selects applicable preserved and deleted files");
            table.SelectedItem = restore;
            Check(!Find<Button>(window, "MergeButton").IsEnabled, "Missing destination cannot be merged");
            table.SelectedItem = replace;
            Check(Find<Button>(window, "MergeButton").IsEnabled, "Preserved destination modification supports three-way merge");
            table.SelectedItem = delete;
            Check(!Find<Button>(window, "MergeButton").IsEnabled, "Source deletion cannot be merged");

            filter.Text = "restore";
            string? confirmation = null;
            Complete(() => window.ApplySelectedAsync(message => { confirmation = message; return false; }));
            Check(confirmation != null && confirmation.Contains("GitHubToAzure") &&
                confirmation.Contains("DESTINATION-ONLY CHANGES") && confirmation.Contains("Add: restore.cs") &&
                !confirmation.Contains("replace.cs") && !confirmation.Contains("delete.cs") &&
                confirmation.Contains("1 visible selected files, including 0 deletions") &&
                !File.Exists(Path.Combine(azure, "src", "restore.cs")) &&
                File.ReadAllText(Path.Combine(azure, "src", "replace.cs")) == "local edit",
                "Confirmation warns and lists only selected visible destination changes; cancellation writes nothing");
            Complete(() => window.ApplySelectedAsync(_ => true));
            Check(File.ReadAllText(Path.Combine(azure, "src", "restore.cs")) == "source" &&
                File.ReadAllText(Path.Combine(azure, "src", "replace.cs")) == "local edit" &&
                File.Exists(Path.Combine(azure, "src", "delete.cs")) &&
                store.History().Single().Items.Single().RelativePath == "restore.cs",
                "Filtered Apply restores only the selected visible file using normal history");
            filter.Text = "";
            Check(Get("replace.cs").CanApply && !Get("replace.cs").IsSelected &&
                Get("delete.cs").CanApply && !Get("delete.cs").IsSelected,
                "Apply rescan preserves availability without automatically selecting remaining changes");
            filter.Text = "delete.cs";
            Click("SelectAllButton");
            Complete(() => window.ApplySelectedAsync(message =>
            {
                Check(message.Contains("1 visible selected files, including 1 deletions"),
                    "Ordinary deletion confirmation counts the selected Delete action");
                return true;
            }));
            Check(!File.Exists(Path.Combine(azure, "src", "delete.cs")) &&
                File.ReadAllText(Path.Combine(azure, "src", "replace.cs")) == "local edit" &&
                File.ReadAllText(Path.Combine(azure, "src", "local-only.cs")) == "keep",
                "Filtered Delete removes only the source-deleted file");
        }
        finally { window.Close(); }
    }

    private static void TestKeyboardShortcuts(string root)
    {
        const ModifierKeys none = ModifierKeys.None;
        const ModifierKeys ctrl = ModifierKeys.Control;
        const ModifierKeys shift = ModifierKeys.Shift;
        var store = new LocalStore(Path.Combine(root, "shortcuts-store"));
        var profile = new ProjectProfile
        {
            Name = "Shortcut profile",
            GitHubPath = Path.Combine(root, "missing-github"),
            AzurePath = Path.Combine(root, "missing-azure")
        };
        store.SaveSettings(new AppSettings { Profiles = new() { profile }, LastProfileId = profile.Id });
        var window = new MainWindow(store);
        try
        {
            var expected = new (Key Key, ModifierKeys Mods, string Target, string Label)[]
            {
                (Key.F1, none, "Profiles", "F1"),
                (Key.Multiply, none, "SelectAllButton", "*"),
                (Key.F3, none, "Filter", "F3"),
                (Key.F5, none, "GitHubPullButton", "F5"),
                (Key.F6, none, "GitHubPullAndSyncButton", "F6"),
                (Key.Enter, ctrl, "ApplyButton", "Ctrl+Enter"),
                (Key.F7, none, "GitHubGitExtensions", "F7"),
                (Key.F8, none, "AzureGitExtensions", "F8"),
                (Key.F7, ctrl, "GitHubOpenButton", "Ctrl+F7"),
                (Key.F8, ctrl, "AzureOpenButton", "Ctrl+F8"),
                (Key.F9, none, "ScanToAzureButton", "F9"),
                (Key.F9, ctrl, "ScanToGitHubButton", "Ctrl+F9"),
                (Key.Z, ctrl, "UndoButton", "Ctrl+Z"),
                (Key.Escape, none, "ExternalToolsButton", "Esc"),
                (Key.F1, ctrl, "ProjectSettingsToggle", "Ctrl+F1"),
                (Key.F10, none, "HistoryButton", "F10"),
                (Key.F2, none, "IgnoreRules", "F2"),
                (Key.F5, shift, "EditSourceButton", "Shift+F5"),
                (Key.F6, shift, "EditDestinationButton", "Shift+F6"),
                (Key.F3, ctrl, "MergeButton", "Ctrl+F3"),
                (Key.Delete, ctrl, "ClearMergeButton", "Ctrl+Del"),
                (Key.S, ctrl | shift, "PreviewSourceButton", "Ctrl+Shift+S"),
                (Key.D, ctrl | shift, "PreviewDestinationButton", "Ctrl+Shift+D"),
                (Key.S, ctrl, "SaveProfileButton", "Ctrl+S"),
                (Key.N, ctrl, "NewProfileButton", "Ctrl+N"),
                (Key.Delete, ctrl | shift, "DeleteProfileButton", "Ctrl+Shift+Del")
            };
            foreach (var binding in expected)
            {
                var target = Find<FrameworkElement>(window, binding.Target);
                Check(ReferenceEquals(window.ShortcutTarget(binding.Key, binding.Mods), target) &&
                    target.ToolTip is string tip && tip.EndsWith("(" + binding.Label + ")", StringComparison.Ordinal) &&
                    System.Windows.Automation.AutomationProperties.GetAcceleratorKey(target) == binding.Label &&
                    ToolTipService.GetShowOnDisabled(target), binding.Label + " maps to " + binding.Target + " and is documented");
            }
            Check(Find<Button>(window, "DeselectAllButton").ToolTip is string deselectTip &&
                deselectTip.EndsWith("(*)", StringComparison.Ordinal), "Deselect all tooltip includes asterisk");
            Check(MainWindow.IsAsteriskGesture(Key.Multiply, none, -1) &&
                MainWindow.IsAsteriskGesture(Key.D8, shift, 0x0138) &&
                MainWindow.IsAsteriskGesture(Key.OemPlus, shift, 0x01bb) &&
                !MainWindow.IsAsteriskGesture(Key.D8, none, 0x0138) &&
                !MainWindow.IsAsteriskGesture(Key.D8, shift, 0x01bb) &&
                !MainWindow.IsAsteriskGesture(Key.Multiply, ctrl, -1) &&
                !MainWindow.IsAsteriskGesture(Key.D8, shift, -1),
                "Asterisk recognizes numeric keypad and layout-specific main-keyboard gestures with exact modifiers");
            // Test the same resolver for dynamically created text editors;
            // it must not depend on a hardcoded list of TextBox names.
            var arbitraryText = new TextBox();
            Check(!window.TryResolveInputShortcut(Key.Z, ctrl, arbitraryText, out _) &&
                !window.TryResolveInputShortcut(Key.Multiply, none, arbitraryText, out _) &&
                !window.TryResolveInputShortcut(Key.Z, ctrl, new RichTextBox(), out _) &&
                window.TryResolveInputShortcut(Key.Z, ctrl, new Button(), out _) &&
                window.TryResolveInputShortcut(Key.Multiply, none, new Button(), out _),
                "Text-editing exceptions work for any text editor, even with no undo history");
            Check(ReferenceEquals(window.ShortcutTarget(MainWindow.ShortcutKey(Key.System, Key.F10), none),
                Find<Button>(window, "HistoryButton")) &&
                window.ShortcutTarget(MainWindow.ShortcutKey(Key.System, Key.F10), ModifierKeys.Alt) == null &&
                MainWindow.ShortcutKey(Key.F5, Key.None) == Key.F5,
                "F10 system-key input resolves to History without accepting Alt+F10");
            Check(!window.HandleShortcut(Key.Enter, none) && !window.HandleShortcut(Key.Space, none) &&
                !window.HandleShortcut(Key.F5, ctrl | shift) && !window.HandleShortcut(Key.F3, shift) &&
                !window.HandleShortcut(Key.F5, ModifierKeys.Alt),
                "Exact modifier matching preserves ordinary DataGrid and text input keys");

            var projectSettings = Find<Border>(window, "ProjectSettings");
            Check(window.HandleShortcut(Key.F1, ctrl) && projectSettings.Visibility == Visibility.Collapsed,
                "Ctrl+F1 invokes the project-settings toggle");
            Check(window.HandleShortcut(Key.F1, ctrl, isRepeat: true) && projectSettings.Visibility == Visibility.Collapsed,
                "Held shortcut does not toggle the panel twice");
            Check(window.HandleShortcut(Key.F1, none) && projectSettings.Visibility == Visibility.Visible,
                "F1 reveals hidden profile combo box");
            window.HandleShortcut(Key.F1, ctrl);
            Check(window.HandleShortcut(Key.F2, none) && projectSettings.Visibility == Visibility.Visible,
                "F2 reveals hidden Ignore patterns field");
            Check(window.HandleShortcut(Key.F3, none), "F3 invokes the Filter focus command");

            var profiles = Find<ComboBox>(window, "Profiles");
            var name = Find<TextBox>(window, "ProfileName");
            window.IsEnabled = false;
            Check(window.HandleShortcut(Key.N, ctrl) && (profiles.SelectedItem as ProjectProfile)?.Id == profile.Id,
                "Disabled window suppresses shortcut commands");
            window.IsEnabled = true;
            Check(window.HandleShortcut(Key.F5, none) && window.HandleShortcut(Key.F6, none) &&
                window.HandleShortcut(Key.Enter, ctrl) && window.HandleShortcut(Key.F7, none) &&
                window.HandleShortcut(Key.F8, none) && window.HandleShortcut(Key.F7, ctrl) &&
                window.HandleShortcut(Key.F8, ctrl) && window.HandleShortcut(Key.F5, shift) &&
                window.HandleShortcut(Key.F6, shift) && window.HandleShortcut(Key.F3, ctrl) &&
                window.HandleShortcut(Key.Delete, ctrl) && window.HandleShortcut(Key.S, ctrl | shift) &&
                window.HandleShortcut(Key.D, ctrl | shift),
                "Unavailable repository, Apply and file commands are consumed without starting external processes");
            Check(Find<TextBlock>(window, "Status").Text.Contains("Configure a valid GitExtensions.exe"),
                "Unavailable Git Extensions commands explain the configuration problem");

            Check(window.HandleShortcut(Key.N, ctrl) && profiles.SelectedItem == null && name.Text == "",
                "Ctrl+N invokes the actual New profile action");
            name.Text = "New shortcut profile";
            Check(window.HandleShortcut(Key.S, ctrl) &&
                store.LoadSettings().Profiles.Any(p => p.Name == "New shortcut profile"),
                "Ctrl+S invokes the actual Save profile action");
            Check(window.HandleShortcut(Key.N, ctrl, isRepeat: true) && name.Text == "New shortcut profile",
                "Held Ctrl+N does not discard the active profile");
        }
        finally { window.Close(); }
    }

    private static void TestStartupProfileSelection(string root)
    {
        var store = new LocalStore(Path.Combine(root, "startup-profile-store"));
        string github = Path.Combine(root, "GitHub", "Sample Project");
        string azure = Path.Combine(root, "Azure", "Sample Project");
        var first = new ProjectProfile
        {
            Name = "First",
            GitHubPath = Path.Combine(root, "first"),
            AzurePath = Path.Combine(root, "first-azure")
        };
        var match = new ProjectProfile { Name = "Matched", GitHubPath = github, AzurePath = azure };
        var nested = new ProjectProfile { Name = "Nested", GitHubPath = Path.Combine(github, "nested") };
        var duplicate = new ProjectProfile { Name = "Duplicate", AzurePath = github };
        var invalid = new ProjectProfile { Name = "Invalid", GitHubPath = "relative", AzurePath = "C:\\invalid\0" };
        var settings = new AppSettings
        {
            Profiles = new() { first, match, nested, duplicate, invalid },
            LastProfileId = first.Id
        };
        store.SaveSettings(settings);

        Guid? Match(params string[] args) => StartupProfileSelector.FindMatch(settings, args);
        Check(Match(github) == match.Id && Match(azure) == match.Id,
            "Solution directory matches either configured repository root");
        Check(Match(Path.Combine(github, "src") + "\\.") == match.Id &&
            Match(Path.Combine(azure, "src", "Solution folder") + "\\") == match.Id,
            "Solution directory inside src or a deeper folder matches its repository");
        string solution = Path.Combine(azure, "src", "Solution folder");
        Directory.CreateDirectory(solution);
        Check(Match(solution + "\"") == match.Id &&
            Match("\"" + solution + "\"") == match.Id &&
            Match(solution.Split(' ')) == match.Id,
            "Startup matching recovers escaped closing quotes and unquoted paths containing spaces");

        // Exercise actual Windows process argument parsing, not just string
        // arrays passed directly to the selector.
        void CheckCommandLine(string argument, string message)
        {
            string executable = Environment.ProcessPath
                ?? throw new InvalidOperationException("Test executable path unavailable.");
            string prefix = string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase)
                ? "\"" + typeof(Program).Assembly.Location + "\" " : "";
            var info = new ProcessStartInfo(executable)
            {
                UseShellExecute = false, CreateNoWindow = true,
                Arguments = prefix + "--startup-argument-probe " + argument
            };
            info.Environment["BWRS_STARTUP_TEST_ROOT"] = azure;
            using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start argument probe.");
            try { Check(process.WaitForExit(15000) && process.ExitCode == 0, message); }
            finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        }
        CheckCommandLine("\"" + solution + "\\\"", "Actual command line with quoted trailing backslash matches the profile");
        CheckCommandLine("\"" + solution + "\\.\"", "Actual command line with the recommended dot suffix matches the profile");
        CheckCommandLine(solution, "Actual unquoted solution directory with spaces matches the profile");

        Check(Match(github.ToUpperInvariant().Replace('\\', '/') + "/") == match.Id,
            "Startup matching ignores case and normalizes directory separators");
        Check(Match(Path.Combine(github, "nested", "src")) == nested.Id,
            "Nearest matching repository root wins");
        settings.LastProfileId = duplicate.Id;
        Check(Match(github) == duplicate.Id && Match(Path.Combine(github, "nested", "src")) == nested.Id,
            "Equal matches prefer the last active profile without overriding a more specific root");
        settings.LastProfileId = first.Id;
        Check(Match() == null && Match("") == null && Match(".") == null &&
            Match("$(SolutionDir)") == null && Match("C:relative") == null &&
            Match("C:\\invalid\0") == null && Match(github, "--unknown") == null &&
            Match(github + "-other") == null && Match(Path.GetDirectoryName(github)!) == null,
            "Missing, malformed, relative, extra and unrelated arguments do not select another profile");

        void CheckStartup(string[]? args, ProjectProfile expected, string message)
        {
            var window = new MainWindow(store, startupArgs: args);
            try
            {
                Check((Find<ComboBox>(window, "Profiles").SelectedItem as ProjectProfile)?.Id == expected.Id &&
                    Find<TextBox>(window, "GitHubPath").Text == expected.GitHubPath &&
                    Find<TextBox>(window, "AzurePath").Text == expected.AzurePath &&
                    Find<DataGrid>(window, "Changes").ItemsSource == null &&
                    !Find<Button>(window, "ApplyButton").IsEnabled, message);
                Check(store.LoadSettings().LastProfileId == expected.Id,
                    "Startup profile is remembered without starting synchronization");
                if (args != null)
                {
                    string status = Find<TextBlock>(window, "Status").Text;
                    Check(status.Contains($"Arguments ({args.Length}):") &&
                        status.Contains("Working directory:") && status.Contains("Resolved:") &&
                        args.All(arg => status.Contains(arg)),
                        "Startup status exposes actual arguments, resolved path and working directory");
                }
            }
            finally { window.Close(); }
        }

        CheckStartup(new[] { Path.Combine(azure, "src") + "\\." }, match,
            "Fresh launch with an Azure solution selects the matching saved profile");
        CheckStartup(new[] { solution + "\"" }, match,
            "Fresh launch recovers a trailing quote from Windows argument parsing");
        CheckStartup(solution.Split(' '), match,
            "Fresh launch recovers an unquoted path containing spaces");
        CheckStartup(Array.Empty<string>(), match,
            "Missing startup arguments keep the last profile and show diagnostics");
        CheckStartup(null, match, "Launch without arguments restores the remembered profile");
        CheckStartup(new[] { github + "-other" }, match,
            "Unmatched solution preserves the remembered profile");
        CheckStartup(new[] { first.GitHubPath }, first,
            "Fresh launch with a GitHub solution selects its saved profile");
    }

    private static void TestSingleInstanceActivation(string root)
    {
        string instanceName = "BadWolfRepoSync.UiTests." + Guid.NewGuid().ToString("N");
        Process StartProbe()
        {
            string executable = Environment.ProcessPath
                ?? throw new InvalidOperationException("Test executable path unavailable.");
            var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
            if (string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase))
                info.ArgumentList.Add(typeof(Program).Assembly.Location);
            info.ArgumentList.Add("--single-instance-probe");
            info.ArgumentList.Add(instanceName);
            info.ArgumentList.Add(Path.Combine(root, "another solution", "src"));
            return Process.Start(info) ?? throw new InvalidOperationException("Could not start instance probe.");
        }

        var store = new LocalStore(Path.Combine(root, "single-instance-store"));
        var profile = new ProjectProfile { Name = "Existing instance", GitHubPath = Path.Combine(root, "original solution") };
        var another = new ProjectProfile { Name = "Another solution", GitHubPath = Path.Combine(root, "another solution") };
        store.SaveSettings(new AppSettings { Profiles = new() { profile, another }, LastProfileId = profile.Id });

        using (var primary = new SingleInstance(instanceName))
        {
            Check(primary.StartOrActivate(), "First process owns the session-local instance mutex");
            var window = new MainWindow(store);
            TaskCompletionSource<bool>? activated = null;
            int activations = 0;
            async Task RequestActivation(bool registerDuringStartup = false)
            {
                activated = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                using var process = StartProbe();
                try
                {
                    if (registerDuringStartup)
                    {
                        // A second launch may arrive before the first window
                        // exists. The primary should still receive its request.
                        await Task.Delay(200);
                        primary.RegisterWindow(window, () =>
                        {
                            activations++;
                            window.ActivateExistingInstance();
                            activated?.TrySetResult(true);
                        });
                        window.Show();
                    }

                    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
                    Check(process.ExitCode == 0, "Second process signals the primary and exits without opening a new window");
                    await activated.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                }
                finally
                {
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                }
            }

            try
            {
                Complete(async () =>
                {
                    await RequestActivation(registerDuringStartup: true);
                    Check(activations == 1 && window.IsVisible, "Activation request is delivered even during primary startup");

                    var name = Find<TextBox>(window, "ProfileName");
                    name.Text = "Unsaved profile edit";
                    window.WindowState = WindowState.Minimized;
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    Check(window.WindowState == WindowState.Minimized, "Primary window is minimized before relaunch");
                    await RequestActivation();
                    Check(activations == 2 && window.WindowState != WindowState.Minimized && window.IsVisible,
                        "Relaunch restores the existing minimized window");
                    Check(name.Text == "Unsaved profile edit", "Relaunch preserves the existing window and its unsaved text");
                    if (window.IsActive)
                        Check(window.IsKeyboardFocusWithin, "Foreground primary has keyboard focus");
                    else
                        Console.WriteLine("INFO: Windows did not grant foreground activation in this test session.");

                    await RequestActivation();
                    Check(activations == 3 && window.IsVisible,
                        "Repeated launches activate the same primary process");
                    Check((Find<ComboBox>(window, "Profiles").SelectedItem as ProjectProfile)?.Id == profile.Id &&
                        store.LoadSettings().LastProfileId == profile.Id &&
                        name.Text == "Unsaved profile edit",
                        "Second launch with another matching solution argument preserves the active profile and unsaved edits");
                });
            }
            finally { window.Close(); }
        }

        using var probe = StartProbe();
        try
        {
            Check(probe.WaitForExit(15000) && probe.ExitCode == 2,
                "A new process can acquire the mutex after the primary closes");
        }
        finally
        {
            if (!probe.HasExited) probe.Kill(entireProcessTree: true);
        }
    }

    private static void Complete(Func<Task> action)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var task = dispatcher.InvokeAsync(action).Task.Unwrap();
        var frame = new DispatcherFrame();
        _ = task.ContinueWith(_ => dispatcher.BeginInvoke(new Action(() => frame.Continue = false)),
            TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
        task.GetAwaiter().GetResult();
    }

    private static void ExpectFailure(Action action)
    {
        try { action(); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException("Expected the operation to fail.");
    }

    private static void Git(string root, params string[] args)
    {
        var info = new ProcessStartInfo("git")
        {
            WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (string arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start Git.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException(stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult());
    }

    private static T Find<T>(Window window, string name) where T : FrameworkElement =>
        (T)(window.FindName(name) ?? throw new InvalidOperationException("Missing control: " + name));

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("FAILED: " + name);
        Console.WriteLine("PASS: " + name);
    }
}
