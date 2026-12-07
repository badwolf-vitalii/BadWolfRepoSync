using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace BadWolfRepoSync;

public partial class MainWindow
{
    private sealed record Shortcut(FrameworkElement Target, Action Invoke, bool RequiresAvailableTarget);

    private readonly Dictionary<(Key Key, ModifierKeys Modifiers), Shortcut> shortcuts = new();

    private void InitializeShortcuts()
    {
        const ModifierKeys none = ModifierKeys.None;
        const ModifierKeys ctrl = ModifierKeys.Control;
        const ModifierKeys shift = ModifierKeys.Shift;

        Register(Key.F1, none, Profiles, () => FocusProjectField(Profiles));
        Register(Key.Multiply, none, SelectAllButton, ToggleApplicableSelection);
        AutomationProperties.SetAcceleratorKey(DeselectAllButton, "*");
        ToolTipService.SetShowOnDisabled(DeselectAllButton, true);
        SetShortcutToolTip(DeselectAllButton, "Deselect every file, including those hidden by the filter. The asterisk toggles selection.");
        SetShortcutToolTip(SelectAllButton, "Select visible applicable files. The asterisk deselects all if all visible applicable files are selected.");
        Register(Key.F3, none, Filter, () => Filter.Focus());
        Register(Key.F5, none, GitHubPullButton);
        Register(Key.F6, none, GitHubPullAndSyncButton);
        Register(Key.Enter, ctrl, ApplyButton);
        Register(Key.F7, none, GitHubGitExtensions, () => OpenRepositoryInGitExtensions(GitHubPath.Text),
            requiresAvailableTarget: false);
        Register(Key.F8, none, AzureGitExtensions, () => OpenRepositoryInGitExtensions(AzurePath.Text),
            requiresAvailableTarget: false);
        Register(Key.F7, ctrl, GitHubOpenButton);
        Register(Key.F8, ctrl, AzureOpenButton);
        Register(Key.F9, none, ScanToAzureButton);
        Register(Key.F9, ctrl, ScanToGitHubButton);
        Register(Key.Z, ctrl, UndoButton);
        Register(Key.Escape, none, ExternalToolsButton);
        Register(Key.F1, ctrl, ProjectSettingsToggle);
        Register(Key.F10, none, HistoryButton);
        Register(Key.F2, none, IgnoreRules, () => FocusProjectField(IgnoreRules));
        Register(Key.F5, shift, EditSourceButton);
        Register(Key.F6, shift, EditDestinationButton);
        Register(Key.F3, ctrl, MergeButton);
        Register(Key.Delete, ctrl, ClearMergeButton);
        Register(Key.S, ctrl | shift, PreviewSourceButton);
        Register(Key.D, ctrl | shift, PreviewDestinationButton);
        Register(Key.S, ctrl, SaveProfileButton);
        Register(Key.N, ctrl, NewProfileButton);
        Register(Key.Delete, ctrl | shift, DeleteProfileButton);

        // Handle even preview events already marked handled by a WPF class
        // handler. Keep input scoped to this window, not the whole process.
        AddHandler(Keyboard.PreviewKeyDownEvent, new KeyEventHandler(WindowPreviewKeyDown), handledEventsToo: true);
    }

    private void Register(Key key, ModifierKeys modifiers, Button button) =>
        Register(key, modifiers, button, () => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button)));

    private void Register(Key key, ModifierKeys modifiers, FrameworkElement target, Action invoke,
        bool requiresAvailableTarget = true)
    {
        shortcuts.Add((key, modifiers), new Shortcut(target, invoke, requiresAvailableTarget));
        string accelerator = (modifiers.HasFlag(ModifierKeys.Control) ? "Ctrl+" : "") +
            (modifiers.HasFlag(ModifierKeys.Shift) ? "Shift+" : "") +
            (key == Key.Enter ? "Enter" : key == Key.Escape ? "Esc" : key == Key.Delete ? "Del" :
                key == Key.Multiply ? "*" : key.ToString());
        AutomationProperties.SetAcceleratorKey(target, accelerator);
        ToolTipService.SetShowOnDisabled(target, true);
        string description = target.ToolTip as string ??
            (target is Button button ? button.Content as string : null) ??
            AutomationProperties.GetName(target);
        SetShortcutToolTip(target, description);
    }

    // Use the registered accelerator even when a tooltip is updated dynamically.
    private static void SetShortcutToolTip(FrameworkElement target, string description)
    {
        string accelerator = AutomationProperties.GetAcceleratorKey(target);
        target.ToolTip = string.IsNullOrEmpty(accelerator)
            ? description : description + " (" + accelerator + ")";
    }

    private void FocusProjectField(FrameworkElement field)
    {
        if (ProjectSettings.Visibility != Visibility.Visible)
            ToggleProjectSettings(ProjectSettingsToggle, new RoutedEventArgs());
        ProjectSettings.UpdateLayout();
        field.Focus();
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern short VkKeyScanW(char character);

    // Use the active Windows keyboard layout instead of assuming Shift+8
    // (US) or an OEM key (Italian). NumPad Multiply is layout-independent.
    internal static bool IsAsteriskGesture(Key key, ModifierKeys modifiers, short mapping)
    {
        if (key == Key.Multiply && modifiers == ModifierKeys.None) return true;
        if (mapping == -1) return false;

        int shiftState = (mapping >> 8) & 0xff;
        if ((shiftState & ~7) != 0) return false;
        ModifierKeys expected = ModifierKeys.None;
        if ((shiftState & 1) != 0) expected |= ModifierKeys.Shift;
        if ((shiftState & 2) != 0) expected |= ModifierKeys.Control;
        if ((shiftState & 4) != 0) expected |= ModifierKeys.Alt;
        return modifiers == expected && KeyInterop.VirtualKeyFromKey(key) == (mapping & 0xff);
    }

    // Keep literal asterisks available while editing profile settings,
    // particularly wildcard ignore patterns. The Filter can still use the
    // selection shortcut immediately after a scan.
    private bool IsEditingProjectText() =>
        ProfileName.IsKeyboardFocusWithin || GitHubPath.IsKeyboardFocusWithin ||
        AzurePath.IsKeyboardFocusWithin || IgnoreRules.IsKeyboardFocusWithin;

    internal FrameworkElement? ShortcutTarget(Key key, ModifierKeys modifiers) =>
        shortcuts.TryGetValue((key, modifiers), out var shortcut) ? shortcut.Target : null;

    // The preview handler runs before text fields, buttons and the DataGrid
    // process the key. Exact modifiers prevent overlapping shortcuts.
    internal static Key ShortcutKey(Key key, Key systemKey) =>
        key == Key.System ? systemKey : key;

    private void WindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Windows delivers F10 as a system key even without Alt.
        Key key = ShortcutKey(e.Key, e.SystemKey);
        ModifierKeys modifiers = e.KeyboardDevice.Modifiers;
        if (IsAsteriskGesture(key, modifiers, VkKeyScanW('*')))
        {
            if (IsEditingProjectText()) return;
            key = Key.Multiply;
            modifiers = ModifierKeys.None;
        }
        if (ShortcutTarget(key, modifiers) == null) return;
        e.Handled = true;
        HandleShortcut(key, modifiers, e.IsRepeat);
    }

    internal bool HandleShortcut(Key key, ModifierKeys modifiers, bool isRepeat = false)
    {
        if (!shortcuts.TryGetValue((key, modifiers), out var shortcut)) return false;

        // Consume known gestures without repeating or starting another
        // operation while busy. Most commands share the button's availability.
        // Git Extensions commands validate their paths at execution time;
        // a stale disabled/collapsed button must not silently block F7/F8.
        if (!isRepeat && !busy && IsEnabled &&
            (!shortcut.RequiresAvailableTarget ||
                (shortcut.Target.IsEnabled && shortcut.Target.Visibility == Visibility.Visible)))
            shortcut.Invoke();

        return true;
    }
}
