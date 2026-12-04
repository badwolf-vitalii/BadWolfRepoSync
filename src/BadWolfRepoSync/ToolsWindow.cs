using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using BadWolfRepoSync.Core;

namespace BadWolfRepoSync;

public sealed class ToolsWindow : Window
{
    private readonly List<(ToolSettings Target, TextBox Executable, TextBox Arguments)> editors = new();
    private readonly TextBox gitExtensionsPath = new();
    public ToolsWindow(AppSettings settings)
    {
        Style = GetStyle("AppWindowStyle");
        Title = "External tools";
        Width = 920; Height = 780; MinWidth = 680; MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var root = new DockPanel();
        var headerContent = new StackPanel();
        headerContent.Children.Add(new TextBlock
        {
            Text = "External tools", FontSize = 23, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White
        });
        headerContent.Children.Add(new TextBlock
        {
            Text = "Choose the applications used to inspect, compare and merge files.",
            FontSize = 12, Foreground = GetBrush("HeaderMutedBrush"), Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap
        });
        var header = new Border
        {
            Background = GetBrush("HeaderBrush"), Padding = new Thickness(22, 17, 22, 17), Child = headerContent
        };
        DockPanel.SetDock(header, Dock.Top); root.Children.Add(header);

        var footerPanel = new DockPanel();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var save = new Button { Content = "Save settings", IsDefault = true, Style = GetStyle("PrimaryButtonStyle"), MinWidth = 108 };
        save.Click += (_, _) =>
        {
            foreach (var e in editors)
            {
                e.Target.Executable = e.Executable.Text.Trim();
                e.Target.Arguments = e.Arguments.Text;
            }
            settings.GitExtensionsPath = gitExtensionsPath.Text.Trim();
            DialogResult = true;
        };
        buttons.Children.Add(save);
        buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(0) });
        DockPanel.SetDock(buttons, Dock.Right); footerPanel.Children.Add(buttons);
        footerPanel.Children.Add(new TextBlock
        {
            Text = "Settings are shared by all project profiles.",
            Style = GetStyle("HintStyle"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0)
        });
        var footer = new Border
        {
            Background = GetBrush("SurfaceBrush"), BorderBrush = GetBrush("LineBrush"),
            BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(20, 12, 20, 12), Child = footerPanel
        };
        DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);

        var stack = new StackPanel { Margin = new Thickness(20, 16, 20, 8) };
        AddGitExtensions(stack, settings.GitExtensionsPath);
        Add(stack, "Editor", "Open and edit the actual repository file.", settings.Editor, "file");
        Add(stack, "Preview", "Inspect a temporary copy without modifying the repository.", settings.Preview, "file");
        Add(stack, "Diff", "Compare destination and source snapshots.", settings.Diff, "diff");
        Add(stack, "Merge", "Combine destination, source and baseline into an output file.", settings.Merge, "merge");
        var help = new TextBlock
        {
            Text = "Placeholders: $FILE, $LOCAL, $REMOTE, $BASE, $MERGED. Quote every path placeholder. The merge tool must wait until the merge is finished.",
            Style = GetStyle("HintStyle")
        };
        stack.Children.Add(new Border
        {
            Background = GetBrush("SubtleBrush"), CornerRadius = new CornerRadius(7),
            Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 8), Child = help
        });
        root.Children.Add(new ScrollViewer
        {
            Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        });
        Content = root;
    }

    private Style GetStyle(string key) => (Style)FindResource(key);
    private Brush GetBrush(string key) => (Brush)FindResource(key);

    private TextBlock Label(string text) => new() { Text = text, Style = GetStyle("FieldLabelStyle") };

    private void AddGitExtensions(StackPanel stack, string executable)
    {
        var cardContent = new StackPanel();
        stack.Children.Add(new Border
        {
            Style = GetStyle("CardStyle"), Margin = new Thickness(0, 0, 0, 10), Child = cardContent
        });
        cardContent.Children.Add(new TextBlock { Text = "Git Extensions", Style = GetStyle("SectionTitleStyle") });
        cardContent.Children.Add(new TextBlock
        {
            Text = "Open either local repository in Git Extensions. Repository buttons appear only when the executable exists.",
            Style = GetStyle("HintStyle"), Margin = new Thickness(0, 3, 0, 12)
        });
        cardContent.Children.Add(Label("GitExtensions.exe path"));
        var row = new DockPanel();
        var browse = new Button { Content = "Browse...", Margin = new Thickness(8, 0, 0, 0) };
        var detect = new Button { Content = "Detect", Margin = new Thickness(8, 0, 0, 0) };
        DockPanel.SetDock(browse, Dock.Right); row.Children.Add(browse);
        DockPanel.SetDock(detect, Dock.Right); row.Children.Add(detect);
        gitExtensionsPath.Text = executable;
        gitExtensionsPath.Name = "GitExtensionsPath";
        System.Windows.Automation.AutomationProperties.SetName(gitExtensionsPath, "Git Extensions executable path");
        row.Children.Add(gitExtensionsPath);
        cardContent.Children.Add(row);
        browse.Click += (_, _) =>
        {
            var dialog = new OpenFileDialog
            {
                Filter = "Git Extensions (GitExtensions.exe)|GitExtensions.exe|Executables (*.exe)|*.exe",
                CheckFileExists = true
            };
            if (dialog.ShowDialog(this) == true) gitExtensionsPath.Text = dialog.FileName;
        };
        detect.Click += (_, _) =>
        {
            string? found = GitExtensionsLauncher.FindInstalled();
            if (found != null) gitExtensionsPath.Text = found;
            else MessageBox.Show(this, "Git Extensions was not found in the standard installation folders. Browse to GitExtensions.exe.", Title,
                MessageBoxButton.OK, MessageBoxImage.Information);
        };
    }

    private void Add(StackPanel stack, string name, string description, ToolSettings target, string kind)
    {
        var cardContent = new StackPanel();
        stack.Children.Add(new Border
        {
            Style = GetStyle("CardStyle"), Margin = new Thickness(0, 0, 0, 10), Child = cardContent
        });
        cardContent.Children.Add(new TextBlock { Text = name, Style = GetStyle("SectionTitleStyle") });
        cardContent.Children.Add(new TextBlock
        {
            Text = description, Style = GetStyle("HintStyle"), Margin = new Thickness(0, 3, 0, 12)
        });
        cardContent.Children.Add(Label("Executable path"));
        var row = new DockPanel();
        var browse = new Button { Content = "Browse...", Margin = new Thickness(8, 0, 0, 0) };
        DockPanel.SetDock(browse, Dock.Right); row.Children.Add(browse);
        var exe = new TextBox { Text = target.Executable, ToolTip = "Executable path" };
        System.Windows.Automation.AutomationProperties.SetName(exe, name + " executable path");
        row.Children.Add(exe); cardContent.Children.Add(row);
        browse.Click += (_, _) =>
        {
            var dialog = new OpenFileDialog { Filter = "Executables (*.exe)|*.exe|All files (*.*)|*.*" };
            if (dialog.ShowDialog(this) == true) exe.Text = dialog.FileName;
        };
        var argumentsLabel = Label("Command arguments");
        argumentsLabel.Margin = new Thickness(0, 10, 0, 5);
        cardContent.Children.Add(argumentsLabel);
        var args = new TextBox { Text = target.Arguments, ToolTip = "Command arguments" };
        System.Windows.Automation.AutomationProperties.SetName(args, name + " command arguments");
        cardContent.Children.Add(args);
        var presets = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        presets.Children.Add(new TextBlock
        {
            Text = "Presets", Style = GetStyle("FieldLabelStyle"), VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 4)
        });
        void Preset(string label, string path, string command)
        {
            var b = new Button { Content = label, Margin = new Thickness(0, 0, 6, 4), Padding = new Thickness(10, 5, 10, 5) };
            b.Click += (_, _) => { exe.Text = path; args.Text = command; };
            presets.Children.Add(b);
        }
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (kind == "file")
        {
            Preset("VS Code", Path.Combine(pf, "Microsoft VS Code", "Code.exe"), "--new-window --wait \"$FILE\"");
            Preset("Notepad", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "notepad.exe"), "\"$FILE\"");
        }
        else
        {
            string command = kind == "merge" ? "\"$LOCAL\" \"$REMOTE\" \"$BASE\" \"$MERGED\"" : "\"$LOCAL\" \"$REMOTE\"";
            Preset("Beyond Compare 4", Path.Combine(pf, "Beyond Compare 4", "bcomp.exe"), command);
            Preset("Beyond Compare 5", Path.Combine(pf, "Beyond Compare 5", "bcomp.exe"), command);
            if (kind == "diff")
            {
                Preset("WinMerge", Path.Combine(pf, "WinMerge", "WinMergeU.exe"), "\"$LOCAL\" \"$REMOTE\"");
                Preset("VS Code", Path.Combine(pf, "Microsoft VS Code", "Code.exe"), "--wait --diff \"$LOCAL\" \"$REMOTE\"");
            }
        }
        cardContent.Children.Add(presets);
        editors.Add((target, exe, args));
    }
}
