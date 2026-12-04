using System.Diagnostics;
using System.IO;

namespace BadWolfRepoSync;

internal static class GitExtensionsLauncher
{
    internal static bool IsAvailable(string? path) =>
        !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) &&
        string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(path);

    internal static string? FindInstalled()
    {
        foreach (var root in new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs")
        })
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            foreach (var folder in new[] { "GitExtensions", "Git Extensions" })
            {
                string candidate = Path.Combine(root, folder, "GitExtensions.exe");
                if (IsAvailable(candidate)) return candidate;
            }
        }
        return null;
    }

    internal static ProcessStartInfo CreateStartInfo(string executable, string repository)
    {
        if (!IsAvailable(executable))
            throw new InvalidOperationException("Configure a valid GitExtensions.exe path in External tools.");
        if (string.IsNullOrWhiteSpace(repository))
            throw new InvalidOperationException("Select the repository root first.");
        string root = Path.GetFullPath(repository.Trim());
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException(root);
        var info = new ProcessStartInfo(executable) { WorkingDirectory = root, UseShellExecute = false };
        info.ArgumentList.Add("browse");
        info.ArgumentList.Add(root);
        return info;
    }

    internal static void Open(string executable, string repository)
    {
        using var process = Process.Start(CreateStartInfo(executable, repository))
            ?? throw new InvalidOperationException("Could not start Git Extensions.");
    }
}
