using System.IO;
using BadWolfRepoSync.Core;

namespace BadWolfRepoSync;

internal static class StartupProfileSelector
{
    internal static Guid? FindMatch(AppSettings settings, IReadOnlyList<string>? args)
    {
        // The optional positional argument is the absolute solution directory.
        // Never use the current directory implicitly or interpret extra flags.
        if (args == null || args.Count != 1) return null;
        string? solution = NormalizeAbsolutePath(args[0]);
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
