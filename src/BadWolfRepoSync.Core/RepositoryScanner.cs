using System.Diagnostics;
using System.IO;
using System.IO.Enumeration;
using System.Security.Cryptography;
using System.Text;

namespace BadWolfRepoSync.Core;

public static class SafeFiles
{
    public static string Normalize(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    public static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    public static bool Inside(string parent, string child) => child.StartsWith(Path.EndsInDirectorySeparator(parent) ? parent : parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    public static FileAttributes? Attributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }
    public static void CheckAncestors(string path)
    {
        for (string? p = Path.GetFullPath(path); p != null; p = Path.GetDirectoryName(p))
        {
            var a = Attributes(p);
            if (a.HasValue && a.Value.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Symbolic links and junctions are not supported: " + p);
        }
    }
    public static string Resolve(string src, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || relative.Contains('\\') || relative.Contains(':') ||
            relative.Split('/').Any(s => s.Length == 0 || s == "." || s == ".." ||
                s.EndsWith(' ') || s.EndsWith('.') || s.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new IOException("Unsafe relative path: " + relative);
        string path = Path.GetFullPath(Path.Combine(src, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!Inside(src, path)) throw new IOException("Path escapes src: " + relative);
        CheckAncestors(path);
        for (string? parent = Path.GetDirectoryName(path); parent != null && !Same(parent, src); parent = Path.GetDirectoryName(parent))
        {
            var a = Attributes(parent);
            if (a.HasValue && !a.Value.HasFlag(FileAttributes.Directory))
                throw new IOException("A parent path is a file: " + parent);
        }
        return path;
    }
    public static string? HashIfFile(string path)
    {
        CheckAncestors(path);
        var a = Attributes(path);
        if (!a.HasValue) return null;
        if (a.Value.HasFlag(FileAttributes.Directory)) throw new IOException("A directory occupies the file path: " + path);
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
    public static string Hash(string path) => HashIfFile(path) ?? throw new FileNotFoundException("File not found.", path);
    public static void CopyVerified(string from, string to, string hash, bool replace)
    {
        CheckAncestors(from);
        CheckAncestors(to);
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        string temporary = Path.Combine(Path.GetDirectoryName(to)!, ".bwrs-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.Copy(from, temporary, false);
            if (Hash(temporary) != hash) throw new IOException("File changed during copying: " + from);
            CheckAncestors(to);
            File.Move(temporary, to, replace);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    public static void RequireHash(string path, string? expected)
    {
        if (HashIfFile(path) != expected) throw new IOException("File changed since preview: " + path);
    }
}

public sealed class RepositoryScanner
{
    private static readonly HashSet<string> Excluded = new(StringComparer.OrdinalIgnoreCase)
        { ".git", ".vs", ".idea", "bin", "obj", ".bwrs" };

    public async Task<PairState> ReadPairAsync(string github, string azure, string rules)
    {
        if (string.IsNullOrWhiteSpace(github) || string.IsNullOrWhiteSpace(azure))
            throw new ArgumentException("Select both repository roots.");
        github = SafeFiles.Normalize(github);
        azure = SafeFiles.Normalize(azure);
        if (SafeFiles.Same(github, azure) || SafeFiles.Inside(github, azure) || SafeFiles.Inside(azure, github))
            throw new InvalidOperationException("Repository roots must be different and must not overlap.");
        var states = await Task.WhenAll(ReadAsync(github, rules), ReadAsync(azure, rules));
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            states[0].Root.ToUpperInvariant() + "\0" + states[0].Branch + "\0" +
            states[1].Root.ToUpperInvariant() + "\0" + states[1].Branch)));
        return new PairState(states[0], states[1], key);
    }

    private static async Task<RepoState> ReadAsync(string root, string rules)
    {
        string src = Path.Combine(root, "src");
        SafeFiles.CheckAncestors(src);
        if (!Directory.Exists(src)) throw new DirectoryNotFoundException("Missing src directory: " + src);
        string actualRoot = SafeFiles.Normalize((await Git(root, "rev-parse", "--show-toplevel")).TrimEnd('\r', '\n'));
        if (!SafeFiles.Same(root, actualRoot)) throw new InvalidOperationException("Select the Git repository root, not a subdirectory: " + root);
        string branch = (await Git(root, "rev-parse", "--abbrev-ref", "HEAD")).TrimEnd('\r', '\n');
        if (branch == "HEAD") branch = (await Git(root, "rev-parse", "HEAD")).TrimEnd('\r', '\n');
        if ((await Git(root, "ls-files", "-u", "-z", "--", "src/")).Length != 0)
            throw new InvalidOperationException("Resolve unmerged Git index entries first: " + root);
        string[] paths = (await Git(root, "ls-files", "--cached", "--others", "--exclude-standard", "-z", "--", "src/"))
            .Split('\0', StringSplitOptions.RemoveEmptyEntries);
        string[] patterns = rules.Split(new[] { '\r', '\n', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.Replace('\\', '/')).ToArray();
        return await Task.Run(() =>
        {
            var files = new Dictionary<string, FileState>(StringComparer.OrdinalIgnoreCase);
            foreach (string gitPath in paths)
            {
                if (!gitPath.StartsWith("src/", StringComparison.Ordinal)) throw new IOException("Unexpected Git path: " + gitPath);
                string rel = gitPath[4..];
                var segments = rel.Split('/');
                if (segments.Any(Excluded.Contains) || segments.Any(s => s.StartsWith(".bwrs-", StringComparison.OrdinalIgnoreCase)) ||
                    patterns.Any(p => p.Contains('/') ? FileSystemName.MatchesSimpleExpression(p, rel, true) :
                        segments.Any(s => FileSystemName.MatchesSimpleExpression(p, s, true)))) continue;
                string path = SafeFiles.Resolve(src, rel);
                string? hash = SafeFiles.HashIfFile(path);
                if (hash == null) continue;
                if (files.TryGetValue(rel, out var previous) && previous.RelativePath != rel)
                    throw new IOException("Case-only path collision: " + rel);
                files[rel] = new FileState(rel, hash);
            }
            return new RepoState(root, branch, files);
        });
    }

    private static async Task<string> Git(string root, params string[] args)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = root, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
        info.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start Git.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        string output = await stdout, error = await stderr;
        if (process.ExitCode != 0) throw new InvalidOperationException($"Git failed in {root}: {error.Trim()}");
        return output;
    }
}
