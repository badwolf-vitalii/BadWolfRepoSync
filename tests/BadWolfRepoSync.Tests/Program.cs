using System.IO;
using System.Diagnostics;
using BadWolfRepoSync.Core;

string root = Path.Combine(Path.GetTempPath(), "bwrs-tests-" + Guid.NewGuid().ToString("N"));
try
{
    var github = Path.Combine(root, "github");
    var azure = Path.Combine(root, "azure");
    foreach (var repo in new[] { github, azure })
    {
        Directory.CreateDirectory(Path.Combine(repo, "src"));
        Git(repo, "init", "-b", "main");
        Git(repo, "config", "user.email", "test@example.invalid");
        Git(repo, "config", "user.name", "Test");
        Git(repo, "config", "core.autocrlf", "false");
        Write(repo, "src/shared.cs", "original");
        Write(repo, "src/deleted.cs", "delete me");
        Write(repo, "src/conflict.cs", "base");
        Write(repo, "README.md", repo);
        Write(repo, ".gitignore", "bin/\nobj/\nsecret.txt\n");
        Git(repo, "add", ".");
        Git(repo, "commit", "-m", "initial");
    }
    var profile = new ProjectProfile { GitHubPath = github, AzurePath = azure };
    var engine = new SyncEngine(new LocalStore(Path.Combine(root, "store")));
    var initial = await engine.ScanAsync(profile, SyncDirection.GitHubToAzure);
    Check(initial.Rows.Count == 0 && initial.EqualCount == 3, "Initial common baseline");
    Write(github, "src/shared.cs", "updated");
    Write(github, "src/new.cs", "new");
    Write(github, "src/bin/generated.dll", "ignored");
    Write(github, "src/secret.txt", "ignored");
    Write(azure, "src/azure-only.cs", "preserve");
    Write(github, "src/conflict.cs", "github");
    Write(azure, "src/conflict.cs", "azure");
    File.Delete(Path.Combine(github, "src/deleted.cs"));
    var plan = await engine.ScanAsync(profile, SyncDirection.GitHubToAzure);
    ChangeRow Row(string path) => plan.Rows.Single(r => r.RelativePath == path);
    Check(plan.Rows.Count == 5, "Only relevant src differences");
    Check(Row("shared.cs").IsSelected, "Safe change selected");
    Check(!Row("new.cs").IsSelected && Row("new.cs").CanApply, "New file requires approval");
    Check(!Row("deleted.cs").IsSelected && Row("deleted.cs").Kind == ChangeKind.Deleted, "Deletion requires approval");
    Check(Row("conflict.cs").Kind == ChangeKind.Conflict && !Row("conflict.cs").IsSelected, "Conflict");
    Check(!Row("azure-only.cs").CanApply, "Preserve Azure-only file");
    var selected = new[] { Row("shared.cs"), Row("new.cs"), Row("deleted.cs") };
    Write(azure, "src/shared.cs", "changed after scan");
    await Throws(() => engine.ApplyAsync(profile, plan, selected), "Stale preview refused");
    Check(Read(azure, "src/shared.cs") == "changed after scan", "Stale destination preserved");
    Write(azure, "src/shared.cs", "original");
    var tx = await engine.ApplyAsync(profile, plan, selected);
    Check(tx.Status == "Applied", "Applied");
    Check(Read(azure, "src/shared.cs") == "updated" && Read(azure, "src/new.cs") == "new", "Copy");
    Check(!File.Exists(Path.Combine(azure, "src/deleted.cs")), "Delete");
    Check(Read(azure, "README.md") == azure && Read(azure, "src/conflict.cs") == "azure", "Unselected files preserved");
    Write(azure, "src/shared.cs", "later edit");
    await Throws(() => engine.UndoLastAsync(profile), "Undo refuses later edits");
    Write(azure, "src/shared.cs", "updated");
    await engine.UndoLastAsync(profile);
    Check(Read(azure, "src/shared.cs") == "original" && Read(azure, "src/deleted.cs") == "delete me" && !File.Exists(Path.Combine(azure, "src/new.cs")), "Undo");
    var mirror = await engine.ScanAsync(profile, SyncDirection.AzureToGitHub);
    Check(mirror.Rows.All(r => r.IsSelected), "Mirror selects differences");
    Check(mirror.Rows.Count > 1, "Mirror fixture has multiple differences");
    await Throws(() => engine.ApplyAsync(profile, mirror, mirror.Rows.Take(1).ToArray()), "Engine refuses partial mirror");
    Check(Read(github, "src/shared.cs") == "updated" && Read(github, "src/new.cs") == "new", "Rejected partial mirror preserves GitHub");
    await engine.ApplyAsync(profile, mirror, mirror.Rows);
    var final = await engine.ScanAsync(profile, SyncDirection.AzureToGitHub);
    Check(final.Rows.Count == 0, "Mirror matches");
    Check(Read(github, "README.md") == github && Read(github, "src/bin/generated.dll") == "ignored", "Outside scope preserved");
    await Throws(() => engine.ScanAsync(new ProjectProfile { GitHubPath = github, AzurePath = github }, SyncDirection.GitHubToAzure), "Same root refused");
    await TestPullAsync(root);
    Console.WriteLine("All integration checks passed.");
}
finally
{
    if (Directory.Exists(root))
    {
        // Git for Windows marks loose objects read-only. Clear that flag in the
        // disposable fixture only, otherwise cleanup masks passing assertions.
        foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var attributes = File.GetAttributes(file);
            if ((attributes & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
        }
        Directory.Delete(root, true);
    }
}

static void Check(bool condition, string name)
{
    if (!condition) throw new Exception("FAILED: " + name);
    Console.WriteLine("PASS: " + name);
}
static async Task Throws(Func<Task> action, string name)
{
    try { await action(); }
    catch (Exception e) when (e is IOException or InvalidOperationException) { Check(true, name); return; }
    throw new Exception("FAILED: " + name);
}
static string Read(string root, string path) => File.ReadAllText(Path.Combine(root, path));
static void Write(string root, string path, string content)
{
    string target = Path.Combine(root, path);
    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
    File.WriteAllText(target, content);
}
static string Git(string root, params string[] args)
{
    var info = new ProcessStartInfo("git") { WorkingDirectory = root, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var a in args) info.ArgumentList.Add(a);
    using var p = Process.Start(info)!;
    string output = p.StandardOutput.ReadToEnd();
    string error = p.StandardError.ReadToEnd();
    p.WaitForExit();
    if (p.ExitCode != 0) throw new Exception(output + error);
    return output.TrimEnd('\r', '\n');
}

static async Task TestPullAsync(string root)
{
    // All operations use temporary repositories and a local bare remote.
    string remote = Path.Combine(root, "pull remote.git");
    string seed = Path.Combine(root, "pull seed");
    string local = Path.Combine(root, "pull working copy");
    Directory.CreateDirectory(remote);
    Directory.CreateDirectory(seed);
    Git(remote, "init", "--bare", "-b", "main");
    Git(seed, "init", "-b", "main");
    Git(seed, "config", "user.email", "test@example.invalid");
    Git(seed, "config", "user.name", "Test");
    Git(seed, "config", "core.autocrlf", "false");
    Write(seed, "src/shared.cs", "original");
    Write(seed, "README.md", "old documentation");
    Git(seed, "add", ".");
    Git(seed, "commit", "-m", "initial");
    Git(seed, "remote", "add", "origin", remote);
    Git(seed, "push", "-u", "origin", "main");
    Git(seed, "switch", "-c", "feature/sample");
    Git(seed, "push", "-u", "origin", "feature/sample");
    Git(root, "clone", "--branch", "feature/sample", remote, local);
    Git(local, "config", "user.email", "test@example.invalid");
    Git(local, "config", "user.name", "Test");
    Git(local, "config", "core.autocrlf", "false");
    Git(local, "branch", "-m", "local-feature");
    Git(local, "config", "pull.rebase", "true");
    Git(local, "config", "merge.autostash", "true");

    string original = Git(local, "rev-parse", "HEAD");
    Write(seed, "src/shared.cs", "remote update");
    Write(seed, "README.md", "new documentation");
    Git(seed, "add", ".");
    Git(seed, "commit", "-m", "remote change");
    Git(seed, "push");
    string remoteHead = Git(seed, "rev-parse", "HEAD");
    var result = await GitPullService.PullAsync(local);
    Check(result.Updated && result.Branch == "local-feature" && result.Upstream == "origin/feature/sample" &&
        result.PreviousHead == original && result.CurrentHead == remoteHead, "Pull fast-forwards active branch using its configured upstream");
    Check(Git(local, "branch", "--show-current") == "local-feature" &&
        Git(local, "rev-parse", "HEAD") == remoteHead &&
        Read(local, "src/shared.cs") == "remote update" && Read(local, "README.md") == "new documentation",
        "Pull updates entire repository without switching branches");
    Check(!(await GitPullService.PullAsync(local)).Updated, "Already up-to-date pull");

    Write(seed, "src/shared.cs", "another remote update");
    Git(seed, "add", ".");
    Git(seed, "commit", "-m", "second remote change");
    Git(seed, "push");
    Write(local, "src/shared.cs", "local uncommitted change");
    await Throws(() => GitPullService.PullAsync(local), "Pull refuses tracked local changes");
    Check(Read(local, "src/shared.cs") == "local uncommitted change" &&
        Git(local, "rev-parse", "HEAD") == remoteHead && Git(local, "stash", "list") == "",
        "Dirty pull preserves working tree, commit and stash list");
    Git(local, "restore", "src/shared.cs");
    Write(local, "local-only.txt", "untracked");
    await Throws(() => GitPullService.PullAsync(local), "Pull refuses untracked files");
    Check(Read(local, "local-only.txt") == "untracked", "Untracked file preserved");
    File.Delete(Path.Combine(local, "local-only.txt"));
    Check((await GitPullService.PullAsync(local)).Updated, "Pull succeeds after local changes are resolved");

    Write(local, "src/local.cs", "local commit");
    Git(local, "add", ".");
    Git(local, "commit", "-m", "local commit");
    string localHead = Git(local, "rev-parse", "HEAD");
    Write(seed, "src/remote.cs", "remote commit");
    Git(seed, "add", ".");
    Git(seed, "commit", "-m", "diverging remote commit");
    Git(seed, "push");
    await Throws(() => GitPullService.PullAsync(local), "Pull refuses divergent history despite pull.rebase=true");
    Check(Git(local, "rev-parse", "HEAD") == localHead && Read(local, "src/local.cs") == "local commit" &&
        !File.Exists(Path.Combine(local, "src/remote.cs")) && Git(local, "status", "--porcelain") == "",
        "Divergent pull preserves local commit and clean working tree");

    Git(local, "switch", "-c", "no-upstream");
    await Throws(() => GitPullService.PullAsync(local), "Pull refuses branch without upstream");
    Git(local, "checkout", "--detach");
    await Throws(() => GitPullService.PullAsync(local), "Pull refuses detached HEAD");
    await Throws(() => GitPullService.PullAsync(Path.Combine(local, "src")), "Pull refuses a repository subdirectory");
    await Throws(() => GitPullService.PullAsync(""), "Pull refuses an empty repository path");
}
