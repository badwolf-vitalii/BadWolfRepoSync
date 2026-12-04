using System.Diagnostics;
using System.IO;
using System.Text;

namespace BadWolfRepoSync.Core;

public sealed record GitPullResult(string Branch, string Upstream, string PreviousHead, string CurrentHead)
{
    public bool Updated => !string.Equals(PreviousHead, CurrentHead, StringComparison.Ordinal);
}

public static class GitPullService
{
    // This is an explicit Git operation on the entire GitHub working tree,
    // independent of RepoSync's src-only file synchronization.
    public static async Task<GitPullResult> PullAsync(string repository)
    {
        if (string.IsNullOrWhiteSpace(repository))
            throw new InvalidOperationException("Select the GitHub repository root first.");

        string root = SafeFiles.Normalize(repository.Trim());
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException(root);
        SafeFiles.CheckAncestors(root);
        string actualRoot = SafeFiles.Normalize(await GitAsync(root, "rev-parse", "--show-toplevel"));
        if (!SafeFiles.Same(root, actualRoot))
            throw new InvalidOperationException("Select the Git repository root, not a subdirectory.");

        string branch;
        try { branch = await GitAsync(root, "symbolic-ref", "--quiet", "--short", "HEAD"); }
        catch (InvalidOperationException ex)
        {
            throw new InvalidOperationException("Pull requires an active local branch. Detached HEAD is not supported.", ex);
        }

        string upstream;
        try { upstream = await GitAsync(root, "rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{upstream}"); }
        catch (InvalidOperationException ex)
        {
            throw new InvalidOperationException($"Branch '{branch}' has no usable upstream. Configure tracking in Git Extensions first.", ex);
        }

        foreach (string marker in new[] { "MERGE_HEAD", "CHERRY_PICK_HEAD", "REVERT_HEAD", "rebase-merge", "rebase-apply", "sequencer", "BISECT_START" })
        {
            string markerPath = await GitAsync(root, "rev-parse", "--git-path", marker);
            string fullPath = Path.GetFullPath(markerPath, root);
            if (File.Exists(fullPath) || Directory.Exists(fullPath))
                throw new InvalidOperationException("Another Git operation is in progress. Complete or cancel it before pulling.");
        }

        string changes = await GitAsync(root, "status", "--porcelain=v1", "--untracked-files=normal", "--ignore-submodules=none");
        if (changes.Length != 0)
            throw new InvalidOperationException("The GitHub repository has uncommitted changes or untracked files. Commit, stash or remove them manually before pulling.");

        string before = await GitAsync(root, "rev-parse", "HEAD");
        if (branch != await GitAsync(root, "symbolic-ref", "--quiet", "--short", "HEAD") ||
            upstream != await GitAsync(root, "rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{upstream}"))
            throw new InvalidOperationException("The active branch or upstream changed. Try Pull again.");

        // Use the active branch's configured upstream, not an assumed remote or branch.
        // Never create a merge commit, rebase or stash changes automatically.
        await GitAsync(root, "pull", "--ff-only", "--no-rebase", "--no-autostash", "--no-recurse-submodules");

        string after = await GitAsync(root, "rev-parse", "HEAD");
        return new GitPullResult(branch, upstream, before, after);
    }

    private static async Task<string> GitAsync(string root, params string[] arguments)
    {
        var info = new ProcessStartInfo("git")
        {
            WorkingDirectory = root,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        // Credential managers can still show their normal UI. Never wait for
        // a terminal credential prompt in a hidden console.
        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
        foreach (string argument in arguments) info.ArgumentList.Add(argument);

        using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start Git.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        string output = await stdout, error = await stderr;
        if (process.ExitCode != 0)
        {
            string detail = string.IsNullOrWhiteSpace(error) ? output.Trim() : error.Trim();
            // The output may contain remote information: keep it in the local UI,
            // not in synchronization history or application logs.
            throw new InvalidOperationException($"Git {arguments[0]} failed (exit code {process.ExitCode}).\n{detail}");
        }
        return output.TrimEnd('\r', '\n');
    }
}
