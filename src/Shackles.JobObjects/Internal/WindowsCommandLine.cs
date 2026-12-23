using Shackles.Internal;

namespace Shackles.JobObjects.Internal;

internal static class WindowsCommandLine
{
    internal const string BatchScriptRejectedMessage =
        "Batch scripts (.bat and .cmd) cannot be launched. CreateProcess runs them through cmd.exe, whose " +
        "quoting rules differ from normal argument parsing, so argument text could be reinterpreted as commands.";

    internal static string Build(string executablePath, ProcessLaunchOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.Arguments);
        if (options.ArgumentText is null)
        {
            return WindowsArgumentQuoting.BuildCommandLine(executablePath, options.Arguments);
        }

        if (options.Arguments.Count > 0)
        {
            throw new ArgumentException("Specify either Arguments or ArgumentText, not both.", nameof(options));
        }

        return WindowsArgumentQuoting.BuildCommandLine(executablePath, options.ArgumentText);
    }

    internal static bool IsBatchScript(string executablePath)
    {
        var extension = Path.GetExtension(executablePath);
        return extension.Equals(".bat", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".cmd", StringComparison.OrdinalIgnoreCase);
    }
}
