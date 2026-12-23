using System.Text;

namespace Shackles.Internal;

internal static class WindowsArgumentQuoting
{
    // CreateProcess accepts at most 32,767 characters including the terminating null.
    internal const int MaximumCommandLineLength = 32_766;

    internal static string QuoteArgument(string value)
    {
        var result = new StringBuilder(value.Length + 2);
        AppendQuotedArgument(result, value);
        return result.ToString();
    }

    // The argument text is passed through unchanged so every workspace gives the
    // target the same command line the user typed.
    internal static string BuildCommandLine(string executablePath, string? arguments)
    {
        ArgumentNullException.ThrowIfNull(executablePath);
        ThrowIfContainsNull(executablePath, nameof(executablePath));
        if (arguments is not null)
        {
            ThrowIfContainsNull(arguments, nameof(arguments));
        }

        var result = new StringBuilder();
        AppendQuotedArgument(result, executablePath);
        if (!string.IsNullOrWhiteSpace(arguments))
        {
            result.Append(' ').Append(arguments);
        }

        return EnsureWithinLimit(result, nameof(arguments));
    }

    internal static string BuildCommandLine(string executablePath, IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(executablePath);
        ArgumentNullException.ThrowIfNull(arguments);
        ThrowIfContainsNull(executablePath, nameof(executablePath));

        var result = new StringBuilder();
        AppendQuotedArgument(result, executablePath);
        foreach (var argument in arguments)
        {
            ArgumentNullException.ThrowIfNull(argument, nameof(arguments));
            ThrowIfContainsNull(argument, nameof(arguments));
            result.Append(' ');
            AppendQuotedArgument(result, argument);
        }

        return EnsureWithinLimit(result, nameof(arguments));
    }

    // Inverse of CommandLineToArgvW/MSVC argument parsing for direct process launches.
    internal static void AppendQuotedArgument(StringBuilder output, string value)
    {
        output.Append('"');
        var backslashes = 0;
        foreach (var character in value)
        {
            if (character == '\\')
            {
                backslashes++;
                continue;
            }

            if (character == '"')
            {
                output.Append('\\', checked((backslashes * 2) + 1));
                output.Append('"');
                backslashes = 0;
                continue;
            }

            output.Append('\\', backslashes);
            output.Append(character);
            backslashes = 0;
        }

        output.Append('\\', checked(backslashes * 2));
        output.Append('"');
    }

    private static void ThrowIfContainsNull(string value, string parameterName)
    {
        if (value.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArgumentException("A process command line cannot contain a null character.", parameterName);
        }
    }

    private static string EnsureWithinLimit(StringBuilder commandLine, string parameterName)
    {
        if (commandLine.Length > MaximumCommandLineLength)
        {
            throw new ArgumentException(
                $"The Windows command line must be at most {MaximumCommandLineLength:N0} characters.",
                parameterName);
        }

        return commandLine.ToString();
    }
}
