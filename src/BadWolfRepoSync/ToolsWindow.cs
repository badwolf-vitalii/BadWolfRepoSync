using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using BadWolfRepoSync.Core;

namespace BadWolfRepoSync;

public sealed class ToolsWindow : Window
{
    private readonly List<(ToolSettings Target, TextBox Executable, TextBox Arguments)> editors = new();
    private readonly AppSettings settings;
    public ToolsWindow(AppSettings settings)
    {
        this.settings = settings;
        Title = "External tools";
        Width = 850; Height = 660; MinWidth = 650; MinHeight = 450;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new DockPanel { Margin = new Thickness(12) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var save = new Button { Content = "Save", IsDefault = true };
        save.Click += (_, _) =>
        {
            foreach (var e in editors)
            {
                e.Target.Executable = e.Executable.Text.Trim();
                e.Target.Arguments = e.Arguments.Text;
            }
            DialogResult = true;
        };
        buttons.Children.Add(save);
        buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true });
        DockPanel.SetDock(buttons, Dock.Bottom); root.Children.Add(buttons);
        var stack = new StackPanel();
        Add(stack, "Editor", settings.Editor, "file");
        Add(stack, "Preview (temporary file copy)", settings.Preview, "file");
        Add(stack, "Diff (destination / source snapshots)", settings.Diff, "diff");
        Add(stack, "Merge (destination / source / baseline / output)", settings.Merge, "merge");
        stack.Children.Add(new TextBlock { Text = "Placeholders: $FILE, $LOCAL, $REMOTE, $BASE, $MERGED. Quote every path placeholder. Use a tool that waits for the merge to finish.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(3,10,3,3) });
        root.Children.Add(new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = root;
    }
    private void Add(StackPanel stack, string name, ToolSettings target, string kind)
    {
        stack.Children.Add(new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, Margin = new Thickness(3,9,3,2) });
        var row = new DockPanel();
        var browse = new Button { Content = "Browse..." };
        DockPanel.SetDock(browse, Dock.Right); row.Children.Add(browse);
        var exe = new TextBox { Text = target.Executable, ToolTip = "Executable path" };
        row.Children.Add(exe); stack.Children.Add(row);
        browse.Click += (_, _) =>
        {
            var dialog = new OpenFileDialog { Filter = "Executables (*.exe)|*.exe|All files (*.*)|*.*" };
            if (dialog.ShowDialog(this) == true) exe.Text = dialog.FileName;
        };
        var args = new TextBox { Text = target.Arguments, ToolTip = "Command arguments" };
        stack.Children.Add(args);
        var presets = new WrapPanel();
        void Preset(string label, string path, string command)
        {
            var b = new Button { Content = label };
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
        stack.Children.Add(presets);
        editors.Add((target, exe, args));
    }
}
