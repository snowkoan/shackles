using System.Security.Principal;

namespace Shackles.Wesp.Internal;

internal sealed record NormalizedWespPolicy(
    IReadOnlyList<string> BlockedFilePaths,
    IReadOnlyList<string> ReadOnlyFilePaths,
    IReadOnlyList<string> BlockedRegistryKeys,
    IReadOnlyList<string> ReadOnlyRegistryKeys,
    IReadOnlyList<string> BlockedChildExecutables,
    bool BlockUncPaths = false);

internal static class WespPolicyNormalizer
{
    internal static NormalizedWespPolicy Normalize(WespPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var blockedFiles = NormalizeDirectories(
            policy.BlockedFilePaths,
            nameof(policy.BlockedFilePaths));
        var readOnlyFiles = NormalizeDirectories(
                policy.ReadOnlyFilePaths,
                nameof(policy.ReadOnlyFilePaths))
            .Where(path => !blockedFiles.Contains(path, StringComparer.OrdinalIgnoreCase))
            .ToArray();
        var blockedRegistry = NormalizeRegistryKeys(
            policy.BlockedRegistryKeys,
            nameof(policy.BlockedRegistryKeys));
        var readOnlyRegistry = NormalizeRegistryKeys(
                policy.ReadOnlyRegistryKeys,
                nameof(policy.ReadOnlyRegistryKeys))
            .Where(path => !blockedRegistry.Contains(path, StringComparer.OrdinalIgnoreCase))
            .ToArray();
        return new NormalizedWespPolicy(
            blockedFiles,
            readOnlyFiles,
            blockedRegistry,
            readOnlyRegistry,
            NormalizeFileNames(policy.BlockedChildExecutables, nameof(policy.BlockedChildExecutables)),
            policy.BlockUncPaths);
    }

    private static IReadOnlyList<string> NormalizeRegistryKeyPaths(string keyPath)
    {
        if (string.IsNullOrWhiteSpace(keyPath) || keyPath.Contains('\0'))
        {
            throw new WespException(
                WespOperation.ValidatePolicy,
                "A valid registry key path is required.");
        }

        var trimmed = keyPath.Trim().TrimEnd('\\');
        if (trimmed.StartsWith("Computer\\", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[9..];
        }

        if (trimmed.StartsWith("\\REGISTRY\\", StringComparison.OrdinalIgnoreCase))
        {
            var nativeTail = trimmed[10..];
            ValidateRegistrySegments(nativeTail, keyPath);
            var nativeRootSeparator = nativeTail.IndexOf('\\');
            var nativeRoot = nativeRootSeparator < 0
                ? nativeTail
                : nativeTail[..nativeRootSeparator];
            if (!string.Equals(nativeRoot, "MACHINE", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(nativeRoot, "USER", StringComparison.OrdinalIgnoreCase))
            {
                throw new WespException(
                    WespOperation.ValidatePolicy,
                    "Canonical registry paths must begin with \\REGISTRY\\MACHINE or \\REGISTRY\\USER.");
            }

            return ExpandUserHivePath(trimmed);
        }

        var separator = trimmed.IndexOf('\\');
        var root = separator < 0 ? trimmed : trimmed[..separator];
        var subKey = separator < 0 ? string.Empty : trimmed[(separator + 1)..];
        ValidateRegistrySegments(subKey, keyPath);
        var normalizedPaths = root.ToUpperInvariant() switch
        {
            "HKLM" or "HKEY_LOCAL_MACHINE" =>
                new[] { CombineRegistryPath("\\REGISTRY\\MACHINE", subKey) },
            "HKU" or "HKEY_USERS" =>
                NormalizeUsersPath(subKey),
            "HKCU" or "HKEY_CURRENT_USER" =>
                NormalizeCurrentUserPath(subKey),
            "HKCR" or "HKEY_CLASSES_ROOT" =>
                new[]
                {
                    CombineRegistryPath($"\\REGISTRY\\USER\\{GetCurrentUserSid()}_Classes", subKey),
                    CombineRegistryPath("\\REGISTRY\\MACHINE\\Software\\Classes", subKey)
                },
            "HKCC" or "HKEY_CURRENT_CONFIG" => throw new WespException(
                WespOperation.ValidatePolicy,
                "HKCC is a symbolic view whose native target can change. Use its canonical \\REGISTRY\\MACHINE path for this WESP preview."),
            _ => throw new WespException(
                WespOperation.ValidatePolicy,
                $"Unsupported registry root '{root}'. Use HKCU, HKLM, HKCR, HKU, or a canonical \\REGISTRY path.")
        };

        return normalizedPaths;
    }

    private static string CombineRegistryPath(string root, string subKey) =>
        subKey.Length == 0 ? root : $"{root}\\{subKey}";

    private static IReadOnlyList<string> NormalizeCurrentUserPath(string subKey) =>
        ExpandUserHivePath(CombineRegistryPath($"\\REGISTRY\\USER\\{GetCurrentUserSid()}", subKey));

    private static IReadOnlyList<string> NormalizeUsersPath(string subKey)
    {
        const string usersRoot = "\\REGISTRY\\USER";
        return subKey.Length == 0
            ? [usersRoot]
            : ExpandUserHivePath(CombineRegistryPath(usersRoot, subKey));
    }

    // HKCU and HKU\<SID> are logical views. Their Software\Classes subtree is
    // mounted beside the SID hive as <SID>_Classes rather than beneath it, so a
    // rule on the hive root or on Software must cover that hive too.
    private static IReadOnlyList<string> ExpandUserHivePath(string path)
    {
        const string userPrefix = "\\REGISTRY\\USER\\";
        if (path.StartsWith(userPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var userPath = path[userPrefix.Length..];
            var separator = userPath.IndexOf('\\');
            var hiveName = separator < 0 ? userPath : userPath[..separator];
            var subKey = separator < 0 ? string.Empty : userPath[(separator + 1)..];
            if (IsUserSidHiveName(hiveName) &&
                (subKey.Length == 0 || string.Equals(subKey, "Software", StringComparison.OrdinalIgnoreCase)))
            {
                return [path, $"{userPrefix}{hiveName}_Classes"];
            }
        }

        return [NormalizeUserClassesPath(path)];
    }

    private static string NormalizeUserClassesPath(string path)
    {
        const string userPrefix = "\\REGISTRY\\USER\\";
        const string classesSubKey = "Software\\Classes";
        if (!path.StartsWith(userPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return path;
        }

        var userPath = path[userPrefix.Length..];
        var separator = userPath.IndexOf('\\');
        if (separator < 0)
        {
            return path;
        }

        var hiveName = userPath[..separator];
        var subKey = userPath[(separator + 1)..];
        var isClassesPath =
            string.Equals(subKey, classesSubKey, StringComparison.OrdinalIgnoreCase) ||
            subKey.StartsWith(classesSubKey + "\\", StringComparison.OrdinalIgnoreCase);
        if (!IsUserSidHiveName(hiveName) ||
            !isClassesPath)
        {
            return path;
        }

        var remaining = subKey.Length == classesSubKey.Length
            ? string.Empty
            : subKey[(classesSubKey.Length + 1)..];
        return CombineRegistryPath(
            $"{userPrefix}{hiveName}_Classes",
            remaining);
    }

    private static bool IsUserSidHiveName(string hiveName)
    {
        if (hiveName.EndsWith("_Classes", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            _ = new SecurityIdentifier(hiveName);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static void ValidateRegistrySegments(string path, string originalPath)
    {
        if (path.Length != 0 &&
            path.Split('\\').Any(segment => segment.Length == 0))
        {
            throw new WespException(
                WespOperation.ValidatePolicy,
                $"The registry key path contains an empty segment: {originalPath}");
        }
    }

    internal static string GetCurrentUserSid()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User?.Value ??
               throw new WespException(
                   WespOperation.ValidatePolicy,
                   "The current Windows user SID could not be resolved for the registry rule.");
    }

    internal static bool ReferencesCurrentUserHive(WespPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        return (policy.BlockedRegistryKeys ?? [])
            .Concat(policy.ReadOnlyRegistryKeys ?? [])
            .Any(IsCurrentUserView);
    }

    private static bool IsCurrentUserView(string? keyPath)
    {
        if (string.IsNullOrWhiteSpace(keyPath))
        {
            return false;
        }

        var trimmed = keyPath.Trim();
        if (trimmed.StartsWith("Computer\\", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[9..];
        }

        var separator = trimmed.IndexOf('\\');
        var root = separator < 0 ? trimmed : trimmed[..separator];
        return root.ToUpperInvariant() is "HKCU" or "HKEY_CURRENT_USER" or "HKCR" or "HKEY_CLASSES_ROOT";
    }

    internal static string NormalizeRootExecutable(string path)
    {
        var normalized = NormalizePath(path, "root executable");
        var fileName = Path.GetFileName(normalized);
        var extension = Path.GetExtension(fileName);
        if (string.Equals(extension, ".bat", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(extension, ".cmd", StringComparison.OrdinalIgnoreCase))
        {
            throw new WespException(
                WespOperation.ValidatePolicy,
                $"Batch scripts cannot be the root executable: {normalized}. Windows runs them through cmd.exe, " +
                "which reinterprets their arguments. Choose cmd.exe as the root executable and pass /c followed by " +
                "the quoted script path as arguments.");
        }

        if (fileName.Contains(':'))
        {
            throw new WespException(
                WespOperation.ValidatePolicy,
                $"The root executable cannot be an alternate data stream: {normalized}");
        }

        if (!File.Exists(normalized))
        {
            throw new WespException(
                WespOperation.ValidatePolicy,
                $"The executable was not found: {normalized}");
        }

        return normalized;
    }

    internal static string NormalizeWorkingDirectory(string? path, string executablePath)
    {
        var selected = string.IsNullOrWhiteSpace(path)
            ? Path.GetDirectoryName(executablePath)
            : NormalizePath(path, "working directory");
        selected ??= Environment.SystemDirectory;
        if (!Directory.Exists(selected))
        {
            throw new WespException(
                WespOperation.ValidatePolicy,
                $"The working directory was not found: {selected}");
        }

        return selected;
    }

    private static string[] NormalizeDirectories(
        IReadOnlyList<string>? paths,
        string parameterName)
    {
        if (paths is null)
        {
            throw new ArgumentNullException(parameterName);
        }

        var normalized = paths
            .Select(path => NormalizePath(path, parameterName))
            .Select(TrimTrailingDirectorySeparators)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        foreach (var path in normalized)
        {
            if (!Directory.Exists(path))
            {
                throw new WespException(
                    WespOperation.ValidatePolicy,
                    $"The protected folder was not found: {path}");
            }
        }

        return normalized;
    }

    private static string[] NormalizeFileNames(
        IReadOnlyList<string>? paths,
        string parameterName)
    {
        if (paths is null)
        {
            throw new ArgumentNullException(parameterName);
        }

        return paths
            .Select(path => NormalizeFileName(path, parameterName))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string NormalizeFileName(string path, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Any(char.IsControl))
        {
            throw new WespException(
                WespOperation.ValidatePolicy,
                $"A valid blocked child application name is required for {parameterName}.");
        }

        string imageName;
        try
        {
            var trimmed = path.Trim();
            var candidate = trimmed.Length >= 2 &&
                            trimmed[0] == '"' &&
                            trimmed[^1] == '"'
                ? trimmed[1..^1]
                : path.TrimStart();
            if (candidate.Length == 0 ||
                candidate.Any(char.IsControl) ||
                candidate.Contains('"'))
            {
                throw new ArgumentException(
                    "The executable name contains an invalid character.",
                    parameterName);
            }

            imageName = Path.GetFileName(candidate);
            if (!string.Equals(candidate, imageName, StringComparison.Ordinal) &&
                !Path.IsPathFullyQualified(candidate))
            {
                throw new ArgumentException(
                    "Enter an executable name or a fully qualified path.",
                    parameterName);
            }
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new WespException(
                WespOperation.ValidatePolicy,
                $"The blocked child application name is invalid: {path}",
                innerException: exception);
        }

        if (string.IsNullOrWhiteSpace(imageName) ||
            imageName is "." or ".." ||
            imageName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            imageName.EndsWith('.') ||
            imageName.EndsWith(' '))
        {
            throw new WespException(
                WespOperation.ValidatePolicy,
                $"A blocked child application must include a valid executable file name: {path}");
        }

        return imageName;
    }

    private static string[] NormalizeRegistryKeys(
        IReadOnlyList<string>? paths,
        string parameterName)
    {
        if (paths is null)
        {
            throw new ArgumentNullException(parameterName);
        }

        return paths
            .SelectMany(NormalizeRegistryKeyPaths)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string NormalizePath(string path, string description)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains('\0'))
        {
            throw new WespException(
                WespOperation.ValidatePolicy,
                $"A valid {description} path is required.");
        }

        try
        {
            var expanded = Environment.ExpandEnvironmentVariables(path.Trim());
            var fullPath = Path.GetFullPath(expanded);
            return IsDevicePath(fullPath)
                ? NormalizeDevicePath(fullPath, description, path)
                : fullPath;
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new WespException(
                WespOperation.ValidatePolicy,
                $"The {description} path is invalid: {path}",
                innerException: exception);
        }
    }

    private static bool IsDevicePath(string path) =>
        path.StartsWith("\\\\?\\", StringComparison.Ordinal) ||
        path.StartsWith("\\??\\", StringComparison.Ordinal) ||
        path.StartsWith("\\\\.\\", StringComparison.Ordinal);

    // WESP compares rule paths with drive-letter or UNC paths. Path.GetFullPath
    // leaves \\?\ paths unnormalized, so the remainder is normalized again.
    private static string NormalizeDevicePath(string fullPath, string description, string originalPath)
    {
        const string useDosPath = "Use a drive-letter path such as C:\\Data or a UNC path such as \\\\server\\share.";
        if (fullPath.StartsWith("\\\\.\\", StringComparison.Ordinal))
        {
            throw UnsupportedPath(
                description,
                originalPath,
                $"Device namespace paths that begin with \\\\.\\ are not supported. {useDosPath}");
        }

        var remainder = fullPath[4..];
        if (remainder.StartsWith("UNC\\", StringComparison.OrdinalIgnoreCase))
        {
            return Path.GetFullPath("\\\\" + remainder[4..]);
        }

        if (remainder.StartsWith("Volume{", StringComparison.OrdinalIgnoreCase))
        {
            throw UnsupportedPath(
                description,
                originalPath,
                "Volume GUID paths are not supported. Use the drive letter or folder where the volume is mounted.");
        }

        if (remainder.StartsWith("GLOBALROOT", StringComparison.OrdinalIgnoreCase))
        {
            throw UnsupportedPath(
                description,
                originalPath,
                $"GLOBALROOT device paths are not supported. {useDosPath}");
        }

        if (remainder.Length >= 2 &&
            char.IsAsciiLetter(remainder[0]) &&
            remainder[1] == ':' &&
            (remainder.Length == 2 || remainder[2] == '\\'))
        {
            return Path.GetFullPath(remainder.Length == 2 ? remainder + "\\" : remainder);
        }

        throw UnsupportedPath(
            description,
            originalPath,
            $"Only drive-letter and UNC paths are supported. {useDosPath}");
    }

    private static WespException UnsupportedPath(string description, string originalPath, string reason) =>
        new(
            WespOperation.ValidatePolicy,
            $"The {description} path is not supported: {originalPath}. {reason}");

    private static string TrimTrailingDirectorySeparators(string path)
    {
        var root = Path.GetPathRoot(path);
        if (string.Equals(path, root, StringComparison.OrdinalIgnoreCase))
        {
            return path;
        }

        return path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }
}
