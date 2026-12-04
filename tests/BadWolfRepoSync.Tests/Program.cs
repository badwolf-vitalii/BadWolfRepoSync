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
    await engine.ApplyAsync(profile, mirror, mirror.Rows);
    var final = await engine.ScanAsync(profile, SyncDirection.AzureToGitHub);
    Check(final.Rows.Count == 0, "Mirror matches");
    Check(Read(github, "README.md") == github && Read(github, "src/bin/generated.dll") == "ignored", "Outside scope preserved");
    await Throws(() => engine.ScanAsync(new ProjectProfile { GitHubPath = github, AzurePath = github }, SyncDirection.GitHubToAzure), "Same root refused");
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
static void Git(string root, params string[] args)
{
    var info = new ProcessStartInfo("git") { WorkingDirectory = root, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var a in args) info.ArgumentList.Add(a);
    using var p = Process.Start(info)!;
    string output = p.StandardOutput.ReadToEnd();
    string error = p.StandardError.ReadToEnd();
    p.WaitForExit();
    if (p.ExitCode != 0) throw new Exception(output + error);
}
