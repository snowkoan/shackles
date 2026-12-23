using System.Runtime.InteropServices;
using Shackles.ExperimentalSandboxes.Interop;
using Shackles.Internal;

namespace Shackles.ExperimentalSandboxes.Internal;

internal delegate TrackedSandboxProcess SandboxProcessLauncher(
    SandboxIdentity identity,
    ExperimentalSandboxOptions sandboxOptions,
    ExperimentalSandboxLaunchOptions launchOptions,
    IReadOnlyList<string> initialWarnings);

internal static class SandboxLauncher
{
    private const uint TokenQuery = 0x0008;
    private const int ErrorNotSupported = 50;

    internal static TrackedSandboxProcess Launch(
        SandboxIdentity identity,
        ExperimentalSandboxOptions sandboxOptions,
        ExperimentalSandboxLaunchOptions launchOptions,
        IReadOnlyList<string> initialWarnings) =>
        Launch(
            identity,
            sandboxOptions,
            launchOptions,
            initialWarnings,
            SandboxSupportProbe.Probe,
            SandboxNativeApi.TryLoad);

    internal static TrackedSandboxProcess Launch(
        SandboxIdentity identity,
        ExperimentalSandboxOptions sandboxOptions,
        ExperimentalSandboxLaunchOptions launchOptions,
        IReadOnlyList<string> initialWarnings,
        Func<ExperimentalSandboxSupport> probe,
        SandboxNativeApiLoader load)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(sandboxOptions);
        ArgumentNullException.ThrowIfNull(launchOptions);
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(load);
        var executablePath = ValidateExecutable(launchOptions.FileName);
        var workingDirectory = ResolveWorkingDirectory(
            launchOptions.WorkingDirectory,
            executablePath,
            sandboxOptions.FileSystemRules);
        var commandLine = WindowsArgumentQuoting.BuildCommandLine(
            executablePath,
            launchOptions.Arguments);

        var support = probe();
        if (!support.IsAvailable)
        {
            throw new ExperimentalSandboxException(
                ExperimentalSandboxOperation.CheckSupport,
                support.Summary,
                support.ProbeErrorCode);
        }

        EnsurePolicyIsAdvertised(sandboxOptions, support);
        var specification = SandboxSpecificationSerializer.Serialize(sandboxOptions);
        if (!load(
                out var loaded,
                out var failure,
                out _,
                out _))
        {
            throw new ExperimentalSandboxException(
                ExperimentalSandboxOperation.CheckSupport,
                failure ?? "Could not load the experimental sandbox API.");
        }

        using var api = loaded!;
        nint environment = 0;
        SafeProcessHandle? process = null;
        SafeThreadHandle? thread = null;
        try
        {
            var creationFlags = ProcessCreationFlags.None;
            if (sandboxOptions.UseMinimalEnvironment)
            {
                environment = CreateCleanEnvironment();
                creationFlags |= ProcessCreationFlags.UnicodeEnvironment;
            }

            if (!api.TryCreateProcess(
                    commandLine,
                    workingDirectory,
                    identity.ProfileName,
                    specification,
                    creationFlags,
                    environment,
                    out var processInformation,
                    out var error))
            {
                if (environment != 0 && error == ErrorNotSupported)
                {
                    throw new ExperimentalSandboxException(
                        ExperimentalSandboxOperation.CreateProcess,
                        "Windows rejected the launch with the minimal environment " +
                        "(ERROR_NOT_SUPPORTED). This build may not accept an explicit " +
                        "environment block for sandboxed processes. The process was not " +
                        "started, and Shackles did not fall back to its own inherited " +
                        "environment. Turn off the minimal environment to launch with the " +
                        "inherited environment.",
                        error);
                }

                throw ExperimentalSandboxException.FromWin32(
                    ExperimentalSandboxOperation.CreateProcess,
                    error,
                    $"Experimental_CreateProcessInSandbox could not start " +
                    $"'{executablePath}'.");
            }

            process = new SafeProcessHandle(processInformation.Process);
            thread = new SafeThreadHandle(processInformation.Thread);
            var result = new ExperimentalSandboxLaunchResult(
                checked((int)processInformation.ProcessId),
                ReadCreationTime(process),
                initialWarnings.ToArray());
            var tracked = new TrackedSandboxProcess(process, result);
            process = null;
            return tracked;
        }
        finally
        {
            thread?.Dispose();
            if (process is { IsInvalid: false, IsClosed: false })
            {
                _ = NativeMethods.TerminateProcess(process, 1);
            }

            process?.Dispose();
            if (environment != 0)
            {
                _ = NativeMethods.DestroyEnvironmentBlock(environment);
            }
        }
    }

    private static void EnsurePolicyIsAdvertised(
        ExperimentalSandboxOptions options,
        ExperimentalSandboxSupport support)
    {
        if (support.FileSystemDenySupportKnown &&
            !support.SupportsFileSystemDeny &&
            options.FileSystemRules.Any(rule =>
                rule.Access == ExperimentalSandboxFileAccess.Deny))
        {
            throw new ExperimentalSandboxException(
                ExperimentalSandboxOperation.ValidatePolicy,
                "Windows does not advertise native filesystem deny rules on this " +
                "build (support bit 0x2). Remove the deny rules before launching.");
        }

        if (options.NetworkMode == ExperimentalSandboxNetworkMode.Proxy &&
            !support.SupportsLegacyProxy)
        {
            throw new ExperimentalSandboxException(
                ExperimentalSandboxOperation.ValidatePolicy,
                "Windows does not advertise proxy network policy on this build " +
                "(support bit 0x4). Block or allow direct network traffic instead.");
        }
    }

    private static nint CreateCleanEnvironment()
    {
        if (NativeMethods.OpenProcessToken(
                NativeMethods.GetCurrentProcess(),
                TokenQuery,
                out var rawToken) == 0)
        {
            throw ExperimentalSandboxException.FromWin32(
                ExperimentalSandboxOperation.CreateProcess,
                Marshal.GetLastPInvokeError(),
                "Windows could not open the current user token for a clean environment.");
        }

        using var token = new SafeTokenHandle(rawToken);
        if (NativeMethods.CreateEnvironmentBlock(
                out var environment,
                token.DangerousGetHandle(),
                inherit: 0) == 0)
        {
            throw ExperimentalSandboxException.FromWin32(
                ExperimentalSandboxOperation.CreateProcess,
                Marshal.GetLastPInvokeError(),
                "Windows could not create a clean user environment block.");
        }

        return environment;
    }

    private static string ValidateExecutable(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) || fileName.Contains('\0'))
        {
            throw new ArgumentException(
                "A valid executable path is required.",
                nameof(fileName));
        }

        var path = Path.GetFullPath(fileName);
        var extension = Path.GetExtension(path);
        if (extension.Equals(".bat", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".cmd", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                "Batch scripts (.bat and .cmd) cannot be launched directly because " +
                "Windows runs them through cmd.exe, which uses different quoting " +
                "rules. Launch cmd.exe with /c and the script instead.",
                nameof(fileName));
        }

        return File.Exists(path)
            ? path
            : throw new FileNotFoundException("The executable was not found.", path);
    }

    private static string ResolveWorkingDirectory(
        string? requested,
        string executablePath,
        IReadOnlyList<ExperimentalSandboxFileRule> rules)
    {
        if (!string.IsNullOrWhiteSpace(requested))
        {
            if (requested.Contains('\0'))
            {
                throw new ArgumentException(
                    "The working directory cannot contain a null character.",
                    nameof(requested));
            }

            var fullPath = Path.GetFullPath(requested);
            return Directory.Exists(fullPath)
                ? fullPath
                : throw new DirectoryNotFoundException(
                    $"The working directory does not exist: {fullPath}");
        }

        var granted = rules.FirstOrDefault(rule =>
            (rule.Access is ExperimentalSandboxFileAccess.ReadWrite
                or ExperimentalSandboxFileAccess.ReadOnly) &&
            Directory.Exists(rule.Path));
        return granted?.Path ??
               Path.GetDirectoryName(executablePath) ??
               Path.GetPathRoot(executablePath) ??
               Environment.GetFolderPath(Environment.SpecialFolder.System);
    }

    private static long ReadCreationTime(SafeProcessHandle process)
    {
        if (NativeMethods.GetProcessTimes(
                process,
                out var creation,
                out _,
                out _,
                out _) == 0)
        {
            throw ExperimentalSandboxException.FromWin32(
                ExperimentalSandboxOperation.TrackProcess,
                Marshal.GetLastPInvokeError(),
                "Could not capture the new process identity.");
        }

        return creation.ToLong();
    }
}
