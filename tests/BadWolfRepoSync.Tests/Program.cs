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
    await TestForceSyncAsync(root);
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

static async Task TestForceSyncAsync(string root)
{
    string github = Path.Combine(root, "force-github");
    string azure = Path.Combine(root, "force-azure");
    byte[] originalImage = { 0x89, 0x50, 0x4e, 0x47, 0, 0xff, 1, 2 };
    byte[] localImage = { 0x89, 0x50, 0x4e, 0x47, 0xff, 0, 3, 4 };
    foreach (string repo in new[] { github, azure })
    {
        Directory.CreateDirectory(Path.Combine(repo, "src"));
        Git(repo, "init", "-b", "main");
        Git(repo, "config", "user.email", "test@example.invalid");
        Git(repo, "config", "user.name", "Test");
        Git(repo, "config", "core.autocrlf", "false");
        Write(repo, "src/restore.cs", "original text");
        Write(repo, "src/replace.cs", "source text");
        File.WriteAllBytes(Path.Combine(repo, "src", "restore.png"), originalImage);
        File.WriteAllBytes(Path.Combine(repo, "src", "replace.png"), originalImage);
        Write(repo, ".gitignore", repo == azure ? "blocked.txt\n" : "");
        Git(repo, "add", ".");
        Git(repo, "commit", "-m", "initial");
    }
    var store = new LocalStore(Path.Combine(root, "force-store"));
    var profile = new ProjectProfile { GitHubPath = github, AzurePath = azure };
    var engine = new SyncEngine(store);
    var initial = await engine.ScanAsync(profile, SyncDirection.GitHubToAzure);
    Check(initial.Rows.Count == 0 && initial.EqualCount == 4, "Force sync fixture establishes common baselines");
    var originalBaseline = store.LoadBaseline(initial.Pair.Key);

    string restoreText = Path.Combine(azure, "src", "restore.cs");
    string restoreImage = Path.Combine(azure, "src", "restore.png");
    string replaceText = Path.Combine(azure, "src", "replace.cs");
    string replaceImage = Path.Combine(azure, "src", "replace.png");
    File.Delete(restoreText);
    File.Delete(restoreImage);
    File.WriteAllText(replaceText, "local edits");
    File.WriteAllBytes(replaceImage, localImage);
    Write(azure, "src/local-only.cs", "preserve");
    Write(github, "src/blocked.txt", "source");
    Write(azure, "src/blocked.txt", "ignored destination");

    Task<ScanPlan> Scan() => engine.ScanAsync(profile, SyncDirection.GitHubToAzure);
    var plan = await Scan();
    ChangeRow Get(string path) => plan.Rows.Single(r => r.RelativePath == path);
    var eligible = plan.Rows.Where(r => r.CanForceSync).ToArray();
    Check(eligible.Length == 4 && eligible.All(r => r.Kind == ChangeKind.Preserved &&
        !r.CanApply && !r.Recommended && !r.IsSelected && r.Action == "None"),
        "Protected text and binary rows remain non-applicable by default");
    Check(Get("restore.cs").Reason.Contains("Deleted only") &&
        Get("restore.cs").Details.Contains("Destination (Git-visible): Absent") &&
        Get("replace.cs").Reason.Contains("Modified only") &&
        Get("local-only.cs").Reason.Contains("no common baseline"),
        "Preserved reasons distinguish destination deletion, modification and destination-only files");

    foreach (var row in plan.Rows) row.IsSelected = true;
    Check(plan.Rows.All(r => !r.IsSelected), "Bulk selection cannot enable force sync");
    await Throws(() => engine.ApplyAsync(profile, plan, new[] { Get("restore.cs") }),
        "Apply refuses a protected file without explicit authorization");
    foreach (var row in new[] { Get("local-only.cs"), Get("blocked.txt") })
    {
        Check(!row.CanForceSync && !row.CanApply, "No force override for " + row.RelativePath);
        await Throws(() => { row.SetForceSync(true); return Task.CompletedTask; },
            "Explicit override is refused for " + row.RelativePath);
    }
    Check(!File.Exists(restoreText) && File.ReadAllText(replaceText) == "local edits",
        "No implicit restoration or overwrite");

    foreach (var row in eligible) row.SetForceSync(true);
    Check(eligible.All(r => r.IsForceSyncEnabled && r.CanApply && r.IsSelected && !r.Recommended) &&
        Get("restore.cs").Action == "Add" && Get("restore.png").Action == "Add" &&
        Get("replace.cs").Action == "Replace" && Get("replace.png").Action == "Replace",
        "Explicit authorization selects restoration and replacement actions");
    Get("restore.cs").SetForceSync(false);
    Check(!Get("restore.cs").CanApply && !Get("restore.cs").IsSelected && Get("restore.cs").Action == "None",
        "Revoking force sync restores protection");
    Get("restore.cs").SetForceSync(true);
    await Throws(() => { Get("replace.cs").SetMergeResult("fake", Get("replace.cs").SourceHash!); return Task.CompletedTask; },
        "Force sync cannot substitute an arbitrary merge result");

    Write(azure, "src/replace.cs", "changed after preview");
    await Throws(() => engine.ApplyAsync(profile, plan, eligible), "Forced apply refuses stale destination");
    Check(!File.Exists(restoreText) && Read(azure, "src/replace.cs") == "changed after preview",
        "Stale force selection makes no writes");
    Write(azure, "src/replace.cs", "local edits");
    Write(github, "src/replace.cs", "new source edit");
    await Throws(() => engine.ApplyAsync(profile, plan, eligible), "Forced apply refuses stale source");
    Write(github, "src/replace.cs", "source text");

    var transaction = await engine.ApplyAsync(profile, plan, eligible);
    Check(transaction.Status == "Applied" && transaction.Items.Count == 4 &&
        transaction.Items.All(item => item.ForcedFromSource), "Force sync uses ordinary recorded transaction");
    Check(File.ReadAllText(restoreText) == "original text" &&
        File.ReadAllText(replaceText) == "source text" &&
        File.ReadAllBytes(restoreImage).SequenceEqual(originalImage) &&
        File.ReadAllBytes(replaceImage).SequenceEqual(originalImage),
        "Force sync restores and replaces text and binary files");
    string backup = store.TransactionPath(transaction.Id);
    Check(File.ReadAllText(Path.Combine(backup, "before", "replace.cs")) == "local edits" &&
        File.ReadAllBytes(Path.Combine(backup, "before", "replace.png")).SequenceEqual(localImage) &&
        !File.Exists(Path.Combine(backup, "before", "restore.cs")) &&
        store.LoadTransaction(transaction.Id).Items.All(item => item.ForcedFromSource),
        "Backup and manifest record original contents and forced actions");
    var updatedBaseline = store.LoadBaseline(plan.Pair.Key);
    Check(eligible.All(r => updatedBaseline.GetValueOrDefault(r.RelativePath) == r.SourceHash),
        "Force sync updates common baseline to the source version");
    var after = await Scan();
    Check(after.EqualCount == 4 && after.Rows.Count == 2 &&
        after.Rows.All(r => !r.IsForceSyncEnabled) &&
        Read(azure, "src/local-only.cs") == "preserve" && Read(azure, "src/blocked.txt") == "ignored destination",
        "Rescan shows forced files identical and leaves destination-only and blocked files intact");

    await engine.UndoLastAsync(profile);
    Check(!File.Exists(restoreText) && !File.Exists(restoreImage) &&
        File.ReadAllText(replaceText) == "local edits" && File.ReadAllBytes(replaceImage).SequenceEqual(localImage) &&
        originalBaseline.OrderBy(x => x.Key).SequenceEqual(store.LoadBaseline(plan.Pair.Key).OrderBy(x => x.Key)),
        "Undo restores destination deletions, edits and previous baseline");

    plan = await Scan();
    eligible = plan.Rows.Where(r => r.CanForceSync).ToArray();
    Check(eligible.All(r => !r.IsForceSyncEnabled && !r.IsSelected),
        "Rescan discards all force authorizations");
    foreach (var row in eligible) row.SetForceSync(true);

    if (OperatingSystem.IsWindows())
    {
        // Allow reads for hashing/backups but deny replacement of the second
        // destination. The first forced restoration must roll back.
        using (var lockedFile = new FileStream(replaceText, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await Throws(() => engine.ApplyAsync(profile, plan,
                new[] { Get("restore.cs"), Get("replace.cs") }), "Locked destination forces transactional rollback");
        }
        Check(!File.Exists(restoreText) && File.ReadAllText(replaceText) == "local edits" &&
            store.History().First().Status == "RolledBack" &&
            originalBaseline.OrderBy(x => x.Key).SequenceEqual(store.LoadBaseline(plan.Pair.Key).OrderBy(x => x.Key)),
            "Failed force transaction rolls back earlier writes and baseline");
    }

    var interrupted = await engine.ApplyAsync(profile, plan, eligible);
    // Model an interrupted transaction with one destination already restored.
    interrupted.Status = "Prepared";
    store.SaveTransaction(interrupted);
    File.Delete(restoreText);
    var recovered = await engine.UndoLastAsync(profile);
    Check(recovered.Id == interrupted.Id && recovered.Status == "Undone" &&
        !File.Exists(restoreText) && !File.Exists(restoreImage) &&
        File.ReadAllText(replaceText) == "local edits" && File.ReadAllBytes(replaceImage).SequenceEqual(localImage),
        "Recover last handles partially restored forced transactions");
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
