namespace Shackles.Wesp;

public enum WespAvailability
{
    Available,
    PlatformNotSupported,
    ArchitectureNotSupported,
    ClientLibraryMissing,
    RequiredExportMissing,
    ProbeFailed,
    ClientLibraryInvalid,
    ClientLibraryArchitectureNotSupported,
    ClientLibraryLoadFailed,
    ClientLibraryRestartRequired
}

public sealed record WespSupportInfo(
    WespAvailability Availability,
    string Summary,
    string? ClientLibraryPath,
    IReadOnlyList<string> MissingExports)
{
    public bool IsAvailable => Availability == WespAvailability.Available;
    public IReadOnlyList<string> CheckedClientLibraryPaths { get; init; } = [];
}

public sealed record WespPolicy(
    IReadOnlyList<string> BlockedFilePaths,
    IReadOnlyList<string> ReadOnlyFilePaths,
    IReadOnlyList<string> BlockedRegistryKeys,
    IReadOnlyList<string> ReadOnlyRegistryKeys,
    IReadOnlyList<string> BlockedChildExecutables,
    bool BlockUncPaths = false);

/// <param name="FileName">The root executable; it must match the policy's root executable.</param>
/// <param name="Arguments">Raw argument text passed to the root unchanged.</param>
/// <param name="WorkingDirectory">Defaults to the executable's folder.</param>
/// <param name="LaunchElevated">
/// When <see langword="false"/>, an elevated Shackles starts the root with the
/// desktop user's standard token. When <see langword="true"/>, the root inherits
/// Shackles' administrator token.
/// </param>
public sealed record WespLaunchOptions(
    string FileName,
    string Arguments = "",
    string? WorkingDirectory = null,
    bool LaunchElevated = false);

public enum WespLaunchTokenMode
{
    /// <summary>Shackles was not elevated, so the root inherited its token directly.</summary>
    CurrentToken,

    /// <summary>The root inherited the desktop shell's standard (non-elevated) user token.</summary>
    DesktopUserToken,

    /// <summary>The root inherited Shackles' elevated administrator token by explicit request.</summary>
    ElevatedToken
}

public sealed record WespLaunchResult(
    int ProcessId,
    long CreationTimeFileTimeUtc,
    IReadOnlyList<string> Warnings)
{
    public WespLaunchTokenMode TokenMode { get; init; }
}

public enum WespProcessOrigin
{
    Launched,
    Attached
}

public sealed record WespTrackedProcessInfo(
    int ProcessId,
    long CreationTimeFileTimeUtc,
    bool IsRunning,
    WespProcessOrigin Origin)
{
    public string? StateError { get; init; }
    public bool IsStateUnknown => StateError is not null;
}

public enum WespApplyProcessStatus
{
    Applied,
    AlreadyApplied,
    Failed
}

public sealed record WespApplyProcessResult(
    int ProcessId,
    long CreationTimeFileTimeUtc,
    WespApplyProcessStatus Status,
    string? ErrorMessage)
{
    public bool Succeeded => Status != WespApplyProcessStatus.Failed;
}

public enum WespActivityResourceKind
{
    File,
    Registry,
    Process
}

public enum WespActivityKind
{
    Blocked,
    ProcessStarted,
    ProcessAttached
}

public enum WespActivityProcessRole
{
    /// <summary>The process that performed or attempted the operation.</summary>
    Actor,

    /// <summary>
    /// The child process being created. For a blocked launch this is the child
    /// that was denied; <see cref="WespActivity.CreatorProcessName"/> names the
    /// process that attempted to start it when WESP reported one.
    /// </summary>
    NewProcess
}

public sealed record WespActivity(
    DateTimeOffset ObservedAt,
    WespActivityKind ActivityKind,
    WespActivityResourceKind ResourceKind,
    string Operation,
    string ConfiguredPath,
    string TargetPath,
    string ProcessName,
    int? ProcessId,
    ulong EventId)
{
    public WespActivityProcessRole ProcessRole { get; init; }

    /// <summary>
    /// For a child-process launch, the image name of the process whose thread
    /// created the child, or null when WESP did not report it.
    /// </summary>
    public string? CreatorProcessName { get; init; }

    /// <summary>
    /// For a child-process launch, the PID of the process whose thread created
    /// the child, or null when WESP did not report it.
    /// </summary>
    public int? CreatorProcessId { get; init; }
}
