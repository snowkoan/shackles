using System.IO;

namespace Shackles.App.Infrastructure;

internal static class PathInput
{
    // Explorer's "Copy as path" wraps paths in double quotes.
    internal static string Clean(string? text)
    {
        var trimmed = (text ?? string.Empty).Trim();
        if (trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"')
        {
            trimmed = trimmed[1..^1].Trim();
        }

        return trimmed;
    }

    internal static string NormalizeFullPath(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(Clean(path)));
}
