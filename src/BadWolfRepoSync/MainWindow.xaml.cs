using System.IO;
using System.Diagnostics;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Microsoft.Win32;
using BadWolfRepoSync.Core;

namespace BadWolfRepoSync;

public partial class MainWindow : Window
{
    private readonly LocalStore store;
    private readonly SyncEngine engine;
    private readonly AppSettings settings;
    private readonly Action<ProcessStartInfo> startGitExtensions;
    private ScanPlan? plan;
    private bool busy;
    private bool loading;
    private bool updatingSelection;
    private UIElement? focusBeforeOperation;
    private Guid profileId = Guid.NewGuid();

    public MainWindow() : this(new LocalStore()) { }

    internal MainWindow(string[] startupArgs) : this(new LocalStore(), startupArgs: startupArgs) { }

    internal MainWindow(LocalStore store, Action<ProcessStartInfo>? startGitExtensions = null,
        IReadOnlyList<string>? startupArgs = null)
    {
        this.store = store;
        this.startGitExtensions = startGitExtensions ?? GitExtensionsLauncher.Open;
        settings = store.LoadSettings();
        ThemeManager.Apply(settings.DarkTheme);
        InitializeComponent();
        InitializeShortcuts();
        var version = typeof(MainWindow).Assembly.GetName().Version;
        VersionLabel.Text = version == null ? "v?" : $"v{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";
        Title = $"BadWolfRepoSync {VersionLabel.Text}";
        engine = new SyncEngine(store);
        UpdateThemeButton();
        var matchedProfile = StartupProfileSelector.FindMatch(settings, startupArgs, out var solutionDirectory);
        RefreshProfiles(matchedProfile ?? settings.LastProfileId);
        if (matchedProfile.HasValue) RememberActiveProfile(matchedProfile.Value);
        RefreshRepositoryButtons();
        if (startupArgs != null)
            ShowStartupProfileResult(startupArgs, solutionDirectory, matchedProfile);
    }
    private void ShowStartupProfileResult(IReadOnlyList<string> args, string? solutionDirectory, Guid? matchedProfile)
    {
        string selected = Profiles.SelectedItem is ProjectProfile profile ? profile.Name : "(none)";
        string result = matchedProfile.HasValue
            ? "Startup profile matched: " + selected
            : args.Count == 0 ? "Startup: no solution directory argument received."
            : solutionDirectory == null ? "Startup: invalid solution directory argument."
            : "Startup: no matching profile; keeping " + selected + ".";
        string arguments = args.Count == 0 ? "(none)"
            : string.Join(" | ", args.Select((arg, index) => $"[{index + 1}] <{arg}>"));

        // The existing status tooltip exposes the complete text even when the
        // main window is too narrow. No persistent diagnostic log is needed.
        Status.Text = $"{result} | Arguments ({args.Count}): {arguments} | " +
            $"Resolved: {solutionDirectory ?? "(none)"} | Working directory: {Environment.CurrentDirectory}";
    }

    private void RefreshProfiles(Guid? id)
    {
        loading = true;
        Profiles.ItemsSource = null;
        Profiles.ItemsSource = settings.Profiles;
        Profiles.SelectedItem = settings.Profiles.FirstOrDefault(p => p.Id == id);
        loading = false;
        if (Profiles.SelectedItem is ProjectProfile p) LoadProfile(p);
        else LoadProfile(new());
    }
    private void LoadProfile(ProjectProfile p)
    {
        profileId = p.Id;
        ProfileName.Text = p.Name;
        GitHubPath.Text = p.GitHubPath;
        AzurePath.Text = p.AzurePath;
        IgnoreRules.Text = p.IgnoreRules;
        UpdateProjectSettingsLabel();
        RefreshRepositoryButtons();
        ClearPlan();
    }
    private ProjectProfile Current() => new()
    {
        Id = profileId, Name = ProfileName.Text.Trim(), GitHubPath = GitHubPath.Text.Trim(),
        AzurePath = AzurePath.Text.Trim(), IgnoreRules = IgnoreRules.Text
    };
    private void ClearPlan()
    {
        if (plan != null)
            foreach (var row in plan.Rows)
                row.PropertyChanged -= RowChanged;
        plan = null;
        Changes.ItemsSource = null;
        ScanSummary.Text = "Choose a project and scan its src directories.";
        ApplyButton.Content = "Apply selected changes";
        UpdateSelectionSummary();
    }
    private void ProfileChanged(object sender, SelectionChangedEventArgs e)
    {
        if (loading || Profiles.SelectedItem is not ProjectProfile p) return;
        Run(() =>
        {
            LoadProfile(p);
            RememberActiveProfile(p.Id);
        });
    }

    private void RememberActiveProfile(Guid? id)
    {
        if (settings.LastProfileId == id) return;
        settings.LastProfileId = id;
        store.SaveSettings(settings);
    }

    private void NewProfile(object sender, RoutedEventArgs e) => Run(() =>
    {
        Profiles.SelectedItem = null;
        LoadProfile(new());
        RememberActiveProfile(null);
    });
    private void SaveProfile(object sender, RoutedEventArgs e) => Run(() =>
    {
        var p = Current();
        if (string.IsNullOrWhiteSpace(p.Name)) throw new InvalidOperationException("Enter a profile name.");
        settings.Profiles.RemoveAll(x => x.Id == p.Id);
        settings.Profiles.Add(p);
        settings.LastProfileId = p.Id;
        store.SaveSettings(settings);
        RefreshProfiles(p.Id);
    });
    private void DeleteProfile(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (MessageBox.Show(this, "Delete this profile? Repository files are not affected.", Title, MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        settings.Profiles.RemoveAll(p => p.Id == profileId);
        settings.LastProfileId = null;
        store.SaveSettings(settings);
        RefreshProfiles(null);
    });
    private void UpdateThemeButton() =>
        ThemeToggle.Content = settings.DarkTheme ? "☀ Light" : "☾ Dark";

    private void ToggleTheme(object sender, RoutedEventArgs e) => Run(() =>
    {
        bool next = !settings.DarkTheme;
        ThemeManager.Apply(next);
        settings.DarkTheme = next;
        UpdateThemeButton();
        store.SaveSettings(settings);
    });

    private void UpdateProjectSettingsLabel()
    {
        CurrentProfileLabel.Text = string.IsNullOrWhiteSpace(ProfileName.Text)
            ? "Unsaved project" : ProfileName.Text.Trim();
    }

    private void ToggleProjectSettings(object sender, RoutedEventArgs e)
    {
        bool hide = ProjectSettings.Visibility == Visibility.Visible;
        ProjectSettings.Visibility = hide ? Visibility.Collapsed : Visibility.Visible;
        ProjectSettingsToggle.Content = hide ? "Show project settings" : "Hide project settings";
        UpdateProjectSettingsLabel();
    }

    private void WindowActivated(object? sender, EventArgs e)
    {
        RefreshRepositoryButtons();
        RestoreKeyboardFocus();
    }

    private void WindowContentRendered(object? sender, EventArgs e) => RestoreKeyboardFocus();

    internal void ActivateExistingInstance()
    {
        SingleInstance.BringToForeground(this);
        RestoreKeyboardFocus();
    }

    private bool IsUsableFocusTarget(UIElement? element) =>
        element is { IsEnabled: true, IsVisible: true, Focusable: true } &&
        MainContent.IsAncestorOf(element);

    private void RestoreKeyboardFocus()
    {
        // Never activate this window or steal focus from another application.
        // If an operation finishes while inactive, Activated will restore it.
        if (busy || !IsLoaded || !IsActive || !IsVisible || !IsEnabled ||
            WindowState == WindowState.Minimized) return;

        var previous = focusBeforeOperation;
        focusBeforeOperation = null;
        if (IsUsableFocusTarget(previous) && previous!.Focus()) return;
        if (previous == null && IsUsableFocusTarget(Keyboard.FocusedElement as UIElement)) return;

        // A new scan may remove the previously focused row or disable its
        // action button. Use the always-available Filter instead.
        Filter.Focus();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        // Keep the existing operation lock even though the window itself
        // remains enabled, including when Alt+F4 or the title-bar X is used.
        if (busy) e.Cancel = true;
    }

    private void RefreshRepositoryButtons()
    {
        if (GitHubPullButton == null || GitHubPullAndSyncButton == null || GitHubGitExtensions == null || AzureGitExtensions == null) return;
        bool available = GitExtensionsLauncher.IsAvailable(settings.GitExtensionsPath);
        bool githubExists = Directory.Exists(GitHubPath.Text.Trim());
        bool azureExists = Directory.Exists(AzurePath.Text.Trim());
        GitHubGitExtensions.Visibility = AzureGitExtensions.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        GitHubGitExtensions.IsEnabled = GitHubOpenButton.IsEnabled = githubExists;
        AzureGitExtensions.IsEnabled = AzureOpenButton.IsEnabled = azureExists;
        GitHubPullButton.IsEnabled = githubExists;
        GitHubPullAndSyncButton.IsEnabled = CanPullAndSync(GitHubPath.Text, AzurePath.Text);
    }

    private static bool CanPullAndSync(string githubPath, string azurePath)
    {
        if (!Directory.Exists(githubPath.Trim()) || !Directory.Exists(azurePath.Trim())) return false;
        string github = SafeFiles.Normalize(githubPath.Trim());
        string azure = SafeFiles.Normalize(azurePath.Trim());
        return !SafeFiles.Same(github, azure) && !SafeFiles.Inside(github, azure) && !SafeFiles.Inside(azure, github);
    }

    private void RepositoryInputChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded || loading || Changes == null) return;
        RefreshRepositoryButtons();
        if (plan != null)
        {
            ClearPlan();
            Status.Text = "Repository settings changed. Scan again.";
        }
    }

    private async void PullGitHub(object sender, RoutedEventArgs e) =>
        await RunAsync(() => PullGitHubAsync(scanAfterPull: false));

    private async void PullAndSyncGitHub(object sender, RoutedEventArgs e) =>
        await RunAsync(() => PullGitHubAsync(scanAfterPull: true));

    internal async Task PullGitHubAsync(bool scanAfterPull)
    {
        if (scanAfterPull && !CanPullAndSync(GitHubPath.Text, AzurePath.Text))
            throw new InvalidOperationException("Select two different, non-overlapping repository roots before using Pull & Sync.");

        // Pull can modify any tracked file. Invalidate the old preview before
        // starting; even a failed pull must never leave an applicable stale plan.
        ClearPlan();
        ScanSummary.Text = "Pull in progress...";
        Status.Text = "Pulling the active GitHub branch...";
        GitPullResult result;
        try
        {
            result = await GitPullService.PullAsync(GitHubPath.Text);
        }
        catch
        {
            ScanSummary.Text = "Pull failed. Scan again before synchronizing.";
            throw;
        }

        string message = result.Updated
            ? $"Pull completed: {result.Branch} ← {result.Upstream} ({result.PreviousHead[..7]} → {result.CurrentHead[..7]})."
            : $"Pull completed: {result.Branch} ← {result.Upstream}. No new commits integrated.";

        if (!scanAfterPull)
        {
            Status.Text = message + " Scan again.";
            ScanSummary.Text = "Pull completed. Scan again.";
            return;
        }

        // Scan even if no commits were integrated: Azure or the working
        // trees may still differ. Use exactly the normal GitHub-to-Azure scan,
        // with its safe selection rules, and leave Apply to the user.
        try
        {
            ScanSummary.Text = "Pull completed. Scanning GitHub → Azure...";
            await Scan(SyncDirection.GitHubToAzure);
            Status.Text = message + " " + Status.Text +
                (plan?.Rows.Count > 0 ? ". Review and apply selected changes." : "");
        }
        catch (Exception ex)
        {
            ClearPlan();
            ScanSummary.Text = "Pull completed, but synchronization scan failed. Scan again.";
            throw new InvalidOperationException("Pull completed, but synchronization scan failed.\n" + ex.Message, ex);
        }
    }

    private void OpenGitHubInGitExtensions(object sender, RoutedEventArgs e) =>
        OpenRepositoryInGitExtensions(GitHubPath.Text);

    private void OpenAzureInGitExtensions(object sender, RoutedEventArgs e) =>
        OpenRepositoryInGitExtensions(AzurePath.Text);

    private void OpenRepositoryInGitExtensions(string repository)
    {
        // The executable and repository may have become available since the
        // last activation. Do not rely on the cached button state.
        RefreshRepositoryButtons();
        if (!GitExtensionsLauncher.IsAvailable(settings.GitExtensionsPath))
        {
            Status.Text = "Configure a valid GitExtensions.exe path in External tools.";
            return;
        }

        if (!Directory.Exists(repository.Trim()))
        {
            Status.Text = "Select an existing repository root first.";
            return;
        }

        try
        {
            var info = GitExtensionsLauncher.CreateStartInfo(settings.GitExtensionsPath, repository);
            startGitExtensions(info);
            Status.Text = "Requested Git Extensions: " + info.WorkingDirectory;
        }
        catch (Exception ex)
        {
            Status.Text = ex.Message;
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Browse(System.Windows.Controls.TextBox target)
    {
        var dialog = new OpenFolderDialog { Title = "Select repository root" };
        if (Directory.Exists(target.Text)) dialog.InitialDirectory = target.Text;
        if (dialog.ShowDialog(this) == true) { target.Text = dialog.FolderName; ClearPlan(); }
    }
    private void BrowseGitHub(object sender, RoutedEventArgs e) => Browse(GitHubPath);
    private void BrowseAzure(object sender, RoutedEventArgs e) => Browse(AzurePath);
    private void OpenGitHub(object sender, RoutedEventArgs e) => Run(() => OpenFolder(GitHubPath.Text));
    private void OpenAzure(object sender, RoutedEventArgs e) => Run(() => OpenFolder(AzurePath.Text));
    private static void OpenFolder(string path)
    {
        if (!Directory.Exists(path)) throw new DirectoryNotFoundException(path);
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }
    private void Run(Action action)
    {
        try { action(); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error); }
    }
    internal async Task RunAsync(Func<Task> action)
    {
        if (busy) return;
        focusBeforeOperation = Keyboard.FocusedElement as UIElement;
        if (!IsUsableFocusTarget(focusBeforeOperation)) focusBeforeOperation = null;
        busy = true;
        try
        {
            // Disabling the Window itself disables its native HWND and may
            // leave it without keyboard focus after an asynchronous action.
            // Keep the window active while locking all interactive content.
            MainContent.IsEnabled = false;
            await action();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error); Status.Text = ex.Message; }
        finally
        {
            MainContent.IsEnabled = true;
            busy = false;
            RefreshRepositoryButtons();
            RestoreKeyboardFocus();
        }
    }
    internal async Task Scan(SyncDirection direction)
    {
        ClearPlan();
        Status.Text = "Scanning...";
        plan = await engine.ScanAsync(Current(), direction);
        foreach (var row in plan.Rows) row.PropertyChanged += RowChanged;
        Changes.ItemsSource = plan.Rows;
        FilterChanged(this, null!);
        string directionLabel = direction == SyncDirection.AzureToGitHub ? "Azure → GitHub" : "GitHub → Azure";
        ScanSummary.Text = $"{directionLabel}  ·  GitHub: {plan.Pair.GitHub.Branch}  ·  Azure: {plan.Pair.Azure.Branch}  ·  {plan.EqualCount} identical  ·  {plan.Rows.Count} differences";
        Status.Text = plan.Rows.Count == 0 ? "No differences found. The source files are up to date." :
            string.Join("  ·  ", plan.Rows.GroupBy(r => r.Kind).Select(g => $"{g.Key}: {g.Count()}"));
        ApplyButton.Content = direction == SyncDirection.AzureToGitHub ? "Refresh GitHub src" : "Apply selected changes";
        UpdateSelectionSummary();
    }
    private async void ScanToAzure(object sender, RoutedEventArgs e) => await RunAsync(() => Scan(SyncDirection.GitHubToAzure));
    private async void ScanToGitHub(object sender, RoutedEventArgs e) => await RunAsync(() => Scan(SyncDirection.AzureToGitHub));
    private void FilterChanged(object sender, TextChangedEventArgs e)
    {
        if (Changes?.ItemsSource == null || Filter == null) return;
        string query = Filter.Text.Trim();
        CollectionViewSource.GetDefaultView(Changes.ItemsSource).Filter = o => o is ChangeRow r &&
            (r.RelativePath.Contains(query, StringComparison.OrdinalIgnoreCase) || r.Kind.ToString().Contains(query, StringComparison.OrdinalIgnoreCase) || r.Reason.Contains(query, StringComparison.OrdinalIgnoreCase));
        UpdateSelectionSummary();
    }
    private void RowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!updatingSelection && (e.PropertyName == nameof(ChangeRow.IsSelected) || e.PropertyName == nameof(ChangeRow.Action)))
            UpdateSelectionSummary();
    }

    // DataGrid.Items enumerates the filtered collection view, including rows
    // currently outside the viewport. Never use the unfiltered ItemsSource
    // or the realized row containers to determine which files can be applied.
    private ChangeRow[] VisibleRows() =>
        plan == null ? Array.Empty<ChangeRow>() : Changes.Items.OfType<ChangeRow>().ToArray();

    private void UpdateSelectionSummary()
    {
        var visible = VisibleRows();
        int count = visible.Count(r => r.IsSelected && r.CanApply);
        int applicable = visible.Count(r => r.CanApply);
        int hiddenSelected = (plan?.Rows.Count(r => r.IsSelected && r.CanApply) ?? 0) - count;
        int forcedSelected = visible.Count(r => r.IsSelected && r.IsForceSyncEnabled);
        SelectionSummary.Text = $"{count} / {applicable} selected" +
            (forcedSelected > 0 ? $" · {forcedSelected} forced" : "") +
            (hiddenSelected > 0 ? $" · {hiddenSelected} hidden selected" : "");
        bool mirror = plan?.Direction == SyncDirection.AzureToGitHub;
        bool allVisible = plan != null && visible.Length == plan.Rows.Count;
        bool canApply = plan != null && count > 0;
        if (mirror)
            canApply &= allVisible && plan!.Rows.All(r => r.CanApply && r.IsSelected && r.MergedFile == null);
        ApplyButton.IsEnabled = canApply;
        SetShortcutToolTip(ApplyButton, mirror && !allVisible
            ? "Clear the filter or show every difference before a full refresh."
            : mirror && !canApply
                ? "A full refresh requires all differences to be applicable and selected."
                : "Apply only the selected files visible in the table after confirmation.");
        UpdateRowActionAvailability();
    }

    private void ChangesSelectionChanged(object sender, SelectionChangedEventArgs e) =>
        UpdateRowActionAvailability();

    private void UpdateRowActionAvailability()
    {
        // Selection events may be raised while InitializeComponent is still
        // creating the file action buttons.
        if (ClearMergeButton == null || Changes == null) return;
        var row = plan != null && Changes.SelectedItem is ChangeRow selected &&
            Changes.Items.Contains(selected) ? selected : null;
        PreviewSourceButton.IsEnabled = EditSourceButton.IsEnabled = row?.SourceHash != null;
        PreviewDestinationButton.IsEnabled = EditDestinationButton.IsEnabled = row?.DestinationHash != null;
        MergeButton.IsEnabled = plan?.Direction == SyncDirection.GitHubToAzure &&
            row is { CanApply: true, IsForceSyncEnabled: false, SourceHash: not null, DestinationHash: not null, BaseHash: not null };
        ClearMergeButton.IsEnabled = row?.MergedFile != null;
    }

    private void SetSelection(Func<ChangeRow, bool> predicate, bool includeHidden = false)
    {
        if (plan == null) return;
        updatingSelection = true;
        try
        {
            foreach (var row in includeHidden ? plan.Rows.ToArray() : VisibleRows())
                row.IsSelected = predicate(row);
        }
        finally { updatingSelection = false; UpdateSelectionSummary(); }
    }

    internal void ToggleForceSync(ChangeRow row)
    {
        if (busy || plan?.Direction != SyncDirection.GitHubToAzure ||
            !VisibleRows().Contains(row) || !row.CanForceSync) return;
        row.SetForceSync(!row.IsForceSyncEnabled);
        UpdateSelectionSummary();
    }

    private void ChangesLoadingRow(object sender, DataGridRowEventArgs e)
    {
        if (e.Row.ContextMenu != null) return;

        // Bind to the container's current item so a recycled/virtualized
        // DataGridRow can never operate on its previous file.
        var menu = new ContextMenu();
        menu.SetBinding(FrameworkElement.DataContextProperty, new Binding(nameof(DataGridRow.Item)) { Source = e.Row });
        var item = new MenuItem
        {
            Header = "Force sync from source",
            IsCheckable = true,
            ToolTip = "Explicitly allow this preserved file to be restored or replaced from the source. Uncheck to protect it again."
        };
        item.SetBinding(MenuItem.IsCheckedProperty, new Binding(nameof(ChangeRow.IsForceSyncEnabled)) { Mode = BindingMode.OneWay });
        item.SetBinding(MenuItem.IsEnabledProperty, new Binding(nameof(ChangeRow.CanForceSync)) { FallbackValue = false });
        item.Click += ToggleForceSyncFromMenu;
        menu.Items.Add(item);
        e.Row.ContextMenu = menu;
    }

    private void ToggleForceSyncFromMenu(object sender, RoutedEventArgs e)
    {
        // Use the clicked row, not the previously selected table item.
        if (sender is MenuItem { DataContext: ChangeRow row })
            ToggleForceSync(row);
    }

    private void SelectRecommended(object sender, RoutedEventArgs e) => SetSelection(r => r.Recommended);
    private void SelectAll(object sender, RoutedEventArgs e) => SetSelection(r => r.CanApply);
    private void ClearSelection(object sender, RoutedEventArgs e) => SetSelection(_ => false, includeHidden: true);

    private void ToggleApplicableSelection()
    {
        var applicable = VisibleRows().Where(row => row.CanApply).ToArray();
        if (applicable.Length == 0) return;

        if (applicable.Any(row => !row.IsSelected))
            SelectAll(SelectAllButton, new RoutedEventArgs());
        else
            ClearSelection(DeselectAllButton, new RoutedEventArgs());
    }

    private async void Apply(object sender, RoutedEventArgs e) =>
        await RunAsync(() => ApplySelectedAsync(ConfirmApply));

    private bool ConfirmApply(string message)
    {
        if (!VisibleRows().Any(row => row.IsSelected && row.IsForceSyncEnabled))
            return MessageBox.Show(this, message, Title, MessageBoxButton.YesNo, MessageBoxImage.Warning,
                MessageBoxResult.No) == MessageBoxResult.Yes;

        // A scrollable confirmation keeps every forced path visible/reviewable,
        // even when a large selection would overflow a native message box.
        var dialog = new Window
        {
            Owner = this, Title = "Confirm forced synchronization",
            Width = 760, Height = 480, MinWidth = 480, MinHeight = 300,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Style = (Style)FindResource("AppWindowStyle")
        };
        var panel = new DockPanel { Margin = new Thickness(18) };
        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        var apply = new Button { Content = "Apply selected changes", Style = (Style)FindResource("PrimaryButtonStyle") };
        var cancel = new Button { Content = "Cancel", IsCancel = true, IsDefault = true, Margin = new Thickness(8, 0, 0, 0) };
        apply.Click += (_, _) => dialog.DialogResult = true;
        footer.Children.Add(apply);
        footer.Children.Add(cancel);
        DockPanel.SetDock(footer, Dock.Bottom);
        panel.Children.Add(footer);
        panel.Children.Add(new TextBox
        {
            Text = message, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        });
        dialog.Content = panel;
        dialog.Loaded += (_, _) => cancel.Focus();
        return dialog.ShowDialog() == true;
    }

    internal async Task ApplySelectedAsync(Func<string, bool> confirm)
    {
        var p = plan ?? throw new InvalidOperationException("Scan first.");
        var selected = VisibleRows().Where(r => r.IsSelected && r.CanApply).ToArray();
        if (selected.Length == 0) throw new InvalidOperationException("Select visible changes first.");
        bool mirror = p.Direction == SyncDirection.AzureToGitHub;
        if (mirror && (selected.Length != p.Rows.Count || p.Rows.Any(r => !r.CanApply || !r.IsSelected || r.MergedFile != null)))
            throw new InvalidOperationException("Full refresh requires every difference to be visible, applicable and selected, with no merge results. Clear the filter and review all files.");
        string message = $"{p.Direction}\nDestination: {p.Destination.Src}\n\n{selected.Length} visible selected files, including {selected.Count(r => r.SourceHash == null)} deletions.\nA backup will be created before changes.";
        var forced = selected.Where(r => r.IsForceSyncEnabled).ToArray();
        if (forced.Length > 0)
        {
            message += "\n\nFORCE SYNC FROM SOURCE — WARNING\n" +
                "This explicitly overrides preservation of local destination modifications or deletions. " +
                "Existing destination contents will be replaced by the source version.\n" +
                $"Source: {p.Source.Src}\n\nForced files ({forced.Length}):\n" +
                string.Join("\n", forced.Select(r => $"{(r.DestinationHash == null ? "Restore (Add)" : "Replace")}: {r.RelativePath}"));
        }
        message += "\n\nContinue?";
        if (!confirm(message)) return;
        var transaction = await engine.ApplyAsync(Current(), p, selected);
        await Scan(p.Direction);
        Status.Text = "Applied: " + transaction.Summary;
    }

    private (ScanPlan, ChangeRow) Selected() =>
        (plan ?? throw new InvalidOperationException("Scan first."), Changes.SelectedItem as ChangeRow ?? throw new InvalidOperationException("Select a file."));
    private void Preview(bool source, bool edit)
    {
        var (p, r) = Selected();
        string path = SafeFiles.Resolve((source ? p.Source : p.Destination).Src, r.RelativePath);
        var hash = source ? r.SourceHash : r.DestinationHash;
        if (hash == null) throw new InvalidOperationException("This file is absent on the selected side.");
        SafeFiles.RequireHash(path, hash);
        if (!edit)
        {
            string snapshot = Path.Combine(store.Root, "preview", Guid.NewGuid().ToString("N"), Path.GetFileName(path));
            SafeFiles.CopyVerified(path, snapshot, hash, false);
            path = snapshot;
        }
        ExternalTools.Start(edit ? settings.Editor : settings.Preview, new() { ["FILE"] = path });
    }
    private void PreviewSource(object sender, RoutedEventArgs e) => Run(() => Preview(true, false));
    private void PreviewDestination(object sender, RoutedEventArgs e) => Run(() => Preview(false, false));
    private void EditSource(object sender, RoutedEventArgs e) => Run(() => Preview(true, true));
    private void EditDestination(object sender, RoutedEventArgs e) => Run(() => Preview(false, true));
    private void OpenDiff()
    {
        var (p, r) = Selected();
        string workspace = Path.Combine(store.Root, "preview", Guid.NewGuid().ToString("N"));
        string local = Snapshot(p.Destination, r.RelativePath, r.DestinationHash, workspace, "destination");
        string remote = Snapshot(p.Source, r.RelativePath, r.SourceHash, workspace, "source");
        ExternalTools.Start(settings.Diff, new() { ["LOCAL"] = local, ["REMOTE"] = remote });
    }
    private void Diff(object sender, RoutedEventArgs e) => Run(OpenDiff);
    private ChangeRow? RowFromInput(object? origin)
    {
        if (origin is not DependencyObject source) return null;
        if (ItemsControl.ContainerFromElement(Changes, source) is DataGridRow { Item: ChangeRow row })
            return row;
        return ReferenceEquals(source, Changes) ? Changes.SelectedItem as ChangeRow : null;
    }

    private void ChangesPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.KeyboardDevice.Modifiers != ModifierKeys.None) return;
        var row = RowFromInput(e.OriginalSource);
        if (row == null) return;
        e.Handled = ChangeGridActions.Handle(row, e.Key, e.IsRepeat, () =>
        {
            Changes.SelectedItem = row;
            Run(OpenDiff);
        });
    }

    private void GridDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || RowFromInput(e.OriginalSource) is not ChangeRow row) return;
        Changes.SelectedItem = row;
        e.Handled = true;
        Run(OpenDiff);
    }
    private static string Snapshot(RepoState repo, string relative, string? hash, string workspace, string side)
    {
        string target = SafeFiles.Resolve(Path.Combine(workspace, side), relative);
        if (hash != null) SafeFiles.CopyVerified(SafeFiles.Resolve(repo.Src, relative), target, hash, false);
        else { Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.WriteAllBytes(target, Array.Empty<byte>()); }
        return target;
    }
    private async void Merge(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        var (p, r) = Selected();
        if (p.Direction != SyncDirection.GitHubToAzure || !r.CanApply || r.IsForceSyncEnabled || r.SourceHash == null || r.DestinationHash == null || r.BaseHash == null)
            throw new InvalidOperationException("Three-way merge needs a common baseline and both existing files in GitHub → Azure mode.");
        string workspace = Path.Combine(store.Root, "merge", Guid.NewGuid().ToString("N"));
        string local = Snapshot(p.Destination, r.RelativePath, r.DestinationHash, workspace, "destination");
        string remote = Snapshot(p.Source, r.RelativePath, r.SourceHash, workspace, "source");
        string ancestor = SafeFiles.Resolve(Path.Combine(workspace, "base"), r.RelativePath);
        SafeFiles.CopyVerified(store.BasePath(r.BaseHash), ancestor, r.BaseHash, false);
        string merged = SafeFiles.Resolve(Path.Combine(workspace, "merged"), r.RelativePath);
        SafeFiles.CopyVerified(local, merged, r.DestinationHash, false);
        using var process = ExternalTools.Start(settings.Merge, new() { ["LOCAL"] = local, ["REMOTE"] = remote, ["BASE"] = ancestor, ["MERGED"] = merged });
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new InvalidOperationException("Merge tool exited with code " + process.ExitCode);
        if (MessageBox.Show(this, "Save and close the merge tool first. Use the resulting file for the next Apply?", Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
            r.SetMergeResult(merged, SafeFiles.Hash(merged));
    });
    private void ClearMerge(object sender, RoutedEventArgs e) => Run(() => Selected().Item2.ClearMergeResult());
    private void ConfigureTools(object sender, RoutedEventArgs e) => Run(() =>
    {
        var window = new ToolsWindow(settings) { Owner = this };
        if (window.ShowDialog() == true)
        {
            RefreshRepositoryButtons();
            store.SaveSettings(settings);
        }
    });
    private void ShowHistory(object sender, RoutedEventArgs e) => Run(() =>
    {
        var window = new Window
        {
            Owner = this, Title = "Synchronization history", Width = 900, Height = 490,
            MinWidth = 540, MinHeight = 340, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Style = (Style)FindResource("AppWindowStyle")
        };
        var panel = new DockPanel { Margin = new Thickness(18) };
        var heading = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        heading.Children.Add(new TextBlock { Text = "Synchronization history", FontSize = 22, FontWeight = FontWeights.SemiBold });
        heading.Children.Add(new TextBlock { Text = "Review previous transfers and locate their local backups.",
            Style = (Style)FindResource("HintStyle"), Margin = new Thickness(0, 4, 0, 0) });
        DockPanel.SetDock(heading, Dock.Top); panel.Children.Add(heading);
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0) };
        var open = new Button { Content = "Open backup directory", Style = (Style)FindResource("PrimaryButtonStyle"), IsEnabled = false };
        var close = new Button { Content = "Close", IsCancel = true, Margin = new Thickness(0) };
        footer.Children.Add(open); footer.Children.Add(close);
        DockPanel.SetDock(footer, Dock.Bottom); panel.Children.Add(footer);
        var history = store.History();
        var list = new ListBox { ItemsSource = history, DisplayMemberPath = "Summary", BorderThickness = new Thickness(0) };
        var card = new Border { Style = (Style)FindResource("CardStyle"), Padding = new Thickness(8) };
        if (history.Count == 0)
            card.Child = new TextBlock { Text = "No synchronization history yet.", Style = (Style)FindResource("HintStyle"),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        else card.Child = list;
        panel.Children.Add(card);
        list.SelectionChanged += (_, _) => open.IsEnabled = list.SelectedItem is SyncTransaction;
        open.Click += (_, _) => Run(() => { if (list.SelectedItem is SyncTransaction t) OpenFolder(store.TransactionPath(t.Id)); });
        window.Content = panel; window.ShowDialog();
    });
    private async void Undo(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (MessageBox.Show(this, "Restore the last synchronization for these repository roots and branches? Later file edits will block undo.", Title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        var t = await engine.UndoLastAsync(Current());
        ClearPlan();
        Status.Text = t.Summary;
    });
}
