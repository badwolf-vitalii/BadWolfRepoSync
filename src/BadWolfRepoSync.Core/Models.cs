using System.IO;
using System.Text.Json;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace BadWolfRepoSync.Core;

public enum SyncDirection { GitHubToAzure, AzureToGitHub }
public enum ChangeKind { Added, Modified, Deleted, Conflict, Review, Preserved, Blocked }

public sealed class ProjectProfile
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string GitHubPath { get; set; } = "";
    public string AzurePath { get; set; } = "";
    public string IgnoreRules { get; set; } = "";
}

public sealed class ToolSettings
{
    public string Executable { get; set; } = "";
    public string Arguments { get; set; } = "";
}

public sealed class AppSettings
{
    public List<ProjectProfile> Profiles { get; set; } = new();
    public Guid? LastProfileId { get; set; }
    public bool DarkTheme { get; set; }
    public string GitExtensionsPath { get; set; } = "";
    public ToolSettings Editor { get; set; } = new() { Arguments = "\"$FILE\"" };
    public ToolSettings Preview { get; set; } = new() { Arguments = "\"$FILE\"" };
    public ToolSettings Diff { get; set; } = new() { Arguments = "\"$LOCAL\" \"$REMOTE\"" };
    public ToolSettings Merge { get; set; } = new() { Arguments = "\"$LOCAL\" \"$REMOTE\" \"$BASE\" \"$MERGED\"" };
}

public sealed record FileState(string RelativePath, string Hash);
public sealed record RepoState(string Root, string Branch, Dictionary<string, FileState> Files)
{
    public string Src => Path.Combine(Root, "src");
}
public sealed record PairState(RepoState GitHub, RepoState Azure, string Key);

public sealed class ChangeRow : INotifyPropertyChanged
{
    public required string RelativePath { get; init; }
    public required ChangeKind Kind { get; init; }
    public required string Reason { get; init; }
    public string? SourceHash { get; init; }
    public string? DestinationHash { get; init; }
    public string? BaseHash { get; init; }
    private bool canApply;
    private bool forceSyncEnabled;
    public bool CanApply { get => canApply || forceSyncEnabled; init => canApply = value; }
    public bool CanForceSync => Kind == ChangeKind.Preserved && !canApply && SourceHash != null;
    public bool IsForceSyncEnabled => forceSyncEnabled;
    public bool Recommended { get; init; }
    public string DisplayReason => forceSyncEnabled ? "Force sync enabled. " + Reason : Reason;
    public string Details => $"{DisplayReason}\nSource (Git-visible): {(SourceHash == null ? "Absent" : "Present")}\n" +
        $"Destination (Git-visible): {(DestinationHash == null ? "Absent" : "Present")}";
    private bool selected;
    private string? mergedFile;
    private string? mergedHash;
    public bool IsSelected
    {
        get => selected;
        set { selected = value && CanApply; Notify(); }
    }
    public string? MergedFile => mergedFile;
    public string? MergedHash => mergedHash;
    public string Action => mergedFile != null ? "Merge result" :
        !CanApply ? "None" : SourceHash == null ? "Delete" : DestinationHash == null ? "Add" : "Replace";
    public void SetForceSync(bool enabled)
    {
        if (enabled && !CanForceSync)
            throw new InvalidOperationException("Force sync requires a preserved file with a source version.");
        if (forceSyncEnabled == enabled) return;
        forceSyncEnabled = enabled;
        selected = enabled;
        Notify(nameof(IsForceSyncEnabled));
        Notify(nameof(CanApply));
        Notify(nameof(Action));
        Notify(nameof(DisplayReason));
        Notify(nameof(Details));
        Notify(nameof(IsSelected));
    }

    public void SetMergeResult(string path, string hash)
    {
        if (!canApply || SourceHash == null || DestinationHash == null || BaseHash == null)
            throw new InvalidOperationException("A three-way merge requires two files and a common base.");
        mergedFile = path;
        mergedHash = hash;
        Notify(nameof(Action));
        IsSelected = true;
    }
    public void ClearMergeResult()
    {
        mergedFile = null;
        mergedHash = null;
        Notify(nameof(Action));
    }
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Notify([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed record ScanPlan(PairState Pair, SyncDirection Direction, string IgnoreRules,
    List<ChangeRow> Rows, int EqualCount)
{
    public RepoState Source => Direction == SyncDirection.GitHubToAzure ? Pair.GitHub : Pair.Azure;
    public RepoState Destination => Direction == SyncDirection.GitHubToAzure ? Pair.Azure : Pair.GitHub;
}

public sealed class TransactionItem
{
    public string RelativePath { get; set; } = "";
    public string? BeforeHash { get; set; }
    public string? AfterHash { get; set; }
    public string? PreviousBaseHash { get; set; }
    public bool ForcedFromSource { get; set; }
}

public sealed class SyncTransaction
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public string PairKey { get; set; } = "";
    public string GitHubRoot { get; set; } = "";
    public string AzureRoot { get; set; } = "";
    public string DestinationRoot { get; set; } = "";
    public SyncDirection Direction { get; set; }
    public string Status { get; set; } = "Prepared";
    public List<TransactionItem> Items { get; set; } = new();
    public string Summary => $"{CreatedAt:yyyy-MM-dd HH:mm:ss} | {Direction} | {Items.Count} file(s) | {Status}" +
        (Items.Any(item => item.ForcedFromSource) ? $" | {Items.Count(item => item.ForcedFromSource)} forced" : "");
}

public sealed class LocalStore
{
    public string Root { get; }
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    public LocalStore(string? root = null)
    {
        Root = root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BadWolfRepoSync");
        Directory.CreateDirectory(Root);
    }
    public AppSettings LoadSettings() => Read<AppSettings>(Path.Combine(Root, "settings.json")) ?? new();
    public void SaveSettings(AppSettings settings) => Write(Path.Combine(Root, "settings.json"), settings);
    public Dictionary<string, string> LoadBaseline(string key) =>
        new(Read<Dictionary<string, string>>(Path.Combine(Root, "baselines", key + ".json")) ?? new(), StringComparer.OrdinalIgnoreCase);
    public void SaveBaseline(string key, Dictionary<string, string> baseline) =>
        Write(Path.Combine(Root, "baselines", key + ".json"), baseline);
    public string BasePath(string hash)
    {
        if (hash.Length != 64 || !hash.All(Uri.IsHexDigit)) throw new InvalidDataException("Invalid baseline hash.");
        return Path.Combine(Root, "objects", hash);
    }
    public string TransactionPath(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) throw new InvalidDataException("Invalid transaction ID.");
        return Path.Combine(Root, "history", id);
    }
    public void SaveTransaction(SyncTransaction transaction) =>
        Write(Path.Combine(TransactionPath(transaction.Id), "manifest.json"), transaction);
    public IReadOnlyList<SyncTransaction> History()
    {
        var path = Path.Combine(Root, "history");
        if (!Directory.Exists(path)) return Array.Empty<SyncTransaction>();
        return Directory.EnumerateDirectories(path)
            .Select(d => Read<SyncTransaction>(Path.Combine(d, "manifest.json")))
            .OfType<SyncTransaction>().OrderByDescending(t => t.CreatedAt).ToArray();
    }
    public SyncTransaction LoadTransaction(string id) =>
        Read<SyncTransaction>(Path.Combine(TransactionPath(id), "manifest.json")) ?? throw new InvalidOperationException("Transaction not found.");
    private static T? Read<T>(string path) where T : class =>
        File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options) : null;
    private static void Write<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(value, Options));
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
