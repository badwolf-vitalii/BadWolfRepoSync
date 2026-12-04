using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using BadWolfRepoSync.Core;

namespace BadWolfRepoSync;

public static class ExternalTools
{
    public static Process Start(ToolSettings settings, Dictionary<string, string> values)
    {
        if (!File.Exists(settings.Executable)) throw new InvalidOperationException("Configure the external tool executable in External tools.");
        // Replace entire tokens in a single pass so file names containing '$FILE' are not reinterpreted.
        string arguments = Regex.Replace(settings.Arguments, @"\$(LOCAL|REMOTE|BASE|MERGED|FILE)\b", m =>
            values.TryGetValue(m.Groups[1].Value, out var value) ? value : throw new InvalidOperationException("Unsupported placeholder: " + m.Value));
        return Process.Start(new ProcessStartInfo(settings.Executable, arguments) { UseShellExecute = false })
            ?? throw new InvalidOperationException("Could not start external tool.");
    }
}
