using System.Runtime.InteropServices;

namespace Shackles.Wesp.Interop;

internal sealed class WespClientLibrary
{
    internal const string OverrideEnvironmentVariable = "SHACKLES_WESP_CLIENT_DLL";

    private readonly object _gate = new();
    private readonly Func<string, nint> _load;
    private nint _handle;
    private string? _loadedPath;

    internal WespClientLibrary(Func<string, nint> load)
    {
        ArgumentNullException.ThrowIfNull(load);
        _load = load;
    }

    // A loaded espclient.dll cannot be swapped for another copy without mixing
    // imports from both, so the first successful load is kept for the process.
    internal static WespClientLibrary Shared { get; } = new(NativeLibrary.Load);

    internal string? LoadedPath
    {
        get
        {
            lock (_gate)
            {
                return _loadedPath;
            }
        }
    }

    internal nint GetOrLoad(Func<string> selectPath)
    {
        ArgumentNullException.ThrowIfNull(selectPath);
        lock (_gate)
        {
            return _handle != 0 ? _handle : LoadCore(selectPath());
        }
    }

    internal nint Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        lock (_gate)
        {
            if (_handle == 0)
            {
                return LoadCore(path);
            }

            var conflict = DescribeConflict(_loadedPath, path);
            if (conflict is not null)
            {
                throw new WespException(WespOperation.CheckSupport, conflict);
            }

            return _handle;
        }
    }

    internal string? DescribeConflict(string candidatePath) => DescribeConflict(LoadedPath, candidatePath);

    internal static string? DescribeConflict(string? loadedPath, string candidatePath)
    {
        if (loadedPath is null || PathsEqual(loadedPath, candidatePath))
        {
            return null;
        }

        return $"Shackles already loaded the WESP client from '{loadedPath}', but '{candidatePath}' is now selected. " +
               "One process cannot safely use two copies of espclient.dll. Restart Shackles to use the newly selected client.";
    }

    internal static IReadOnlyList<string> GetSearchPaths() =>
        GetSearchPaths(
            Environment.GetEnvironmentVariable(OverrideEnvironmentVariable),
            AppContext.BaseDirectory,
            Environment.SystemDirectory);

    internal static IReadOnlyList<string> GetSearchPaths(
        string? configured,
        string appBaseDirectory,
        string systemDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appBaseDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(systemDirectory);

        return !string.IsNullOrWhiteSpace(configured)
            ? [Path.GetFullPath(Environment.ExpandEnvironmentVariables(configured))]
            : [Path.Combine(appBaseDirectory, NativeMethods.WespLibrary),
               Path.Combine(systemDirectory, NativeMethods.WespLibrary)];
    }

    internal static string GetCandidatePath() =>
        GetCandidatePath(
            Environment.GetEnvironmentVariable(OverrideEnvironmentVariable),
            AppContext.BaseDirectory,
            Environment.SystemDirectory,
            File.Exists);

    internal static string GetCandidatePath(
        string? configured,
        string appBaseDirectory,
        string systemDirectory,
        Func<string, bool> fileExists)
    {
        ArgumentNullException.ThrowIfNull(fileExists);
        var paths = GetSearchPaths(configured, appBaseDirectory, systemDirectory);
        return paths.Count == 1 || fileExists(paths[0])
            ? paths[0]
            : paths[1];
    }

    private nint LoadCore(string path)
    {
        var handle = _load(path);
        if (handle == 0)
        {
            throw new DllNotFoundException($"The WESP client could not be loaded from '{path}'.");
        }

        _handle = handle;
        _loadedPath = path;
        return handle;
    }

    private static bool PathsEqual(string first, string second)
    {
        try
        {
            return string.Equals(
                Path.GetFullPath(first),
                Path.GetFullPath(second),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
        }
    }
}
