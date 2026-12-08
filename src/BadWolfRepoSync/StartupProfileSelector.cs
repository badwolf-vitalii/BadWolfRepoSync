using System.IO;
using BadWolfRepoSync.Core;

namespace BadWolfRepoSync;

internal static class StartupProfileSelector
{
    internal static Guid? FindMatch(AppSettings settings, IReadOnlyList<string>? args) =>
        FindMatch(settings, args, out _);

    internal static Guid? FindMatch(AppSettings settings, IReadOnlyList<string>? args, out string? solution)
    {
        solution = ReadSolutionDirectory(args);
        if (solution == null) return null;

        Guid? best = null;
        int bestLength = -1;
        foreach (var profile in settings.Profiles)
        {
            foreach (string? path in new[] { profile.GitHubPath, profile.AzurePath })
            {
                string? root = NormalizeAbsolutePath(path);
                if (root == null || (!SafeFiles.Same(root, solution) && !SafeFiles.Inside(root, solution)))
                    continue;

                // A solution can live in src or a deeper directory. The
                // nearest configured ancestor wins, not a string-prefix match.
                // For equal roots, prefer the last active profile, then saved
                // order, so duplicate entries do not select unpredictably.
                if (root.Length > bestLength ||
                    (root.Length == bestLength && profile.Id == settings.LastProfileId))
                {
                    best = profile.Id;
                    bestLength = root.Length;
                }
            }
        }

        return best;
    }

    private static string? ReadSolutionDirectory(IReadOnlyList<string>? args)
    {
        // Never select a profile implicitly from the working directory.
        if (args == null || args.Count == 0) return null;
        if (args.Count > 1)
        {
            // Recover an unquoted solution path containing spaces, but only
            // if the reconstructed directory really exists. Reject extra flags.
            if (args.Skip(1).Any(arg => arg.StartsWith("-", StringComparison.Ordinal)))
                return null;
            string? joined = NormalizeAbsolutePath(string.Join(" ", args));
            return joined != null && Directory.Exists(joined) ? joined : null;
        }

        string path = args[0].Trim();
        if (path.Length >= 2 && path[0] == '"' && path[^1] == '"')
            path = path[1..^1];
        else if (path.EndsWith('"'))
        {
            // Windows parses a backslash immediately before a closing quote
            // as a literal quote. This commonly happens with "$(SolutionDir)".
            path = path[..^1] + Path.DirectorySeparatorChar;
        }

        return NormalizeAbsolutePath(path);
    }

    private static string? NormalizeAbsolutePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        path = path.Trim();
        try
        {
            // Path comparison only; do not touch the filesystem or run Git.
            // Ignore malformed, relative and unresolved macro arguments.
            if (path.IndexOfAny(Path.GetInvalidPathChars()) >= 0 ||
                path.Contains('"') || !Path.IsPathFullyQualified(path))
                return null;
            return SafeFiles.Normalize(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            return null;
        }
    }
}
