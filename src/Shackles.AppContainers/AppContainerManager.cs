using Shackles.AppContainers.Internal;

namespace Shackles.AppContainers;

public sealed class AppContainerManager : IDisposable
{
    internal const string BrokeredFileSystemCapabilityName =
        "AgenticAppContainer";

    private readonly object _gate = new();
    private readonly List<AppContainerSandbox> _sandboxes = [];
    private readonly string _journalDirectory;
    private readonly IBrokeredFileSystemConfigurator _brokeredFileSystem;
    private bool _disposed;

    public AppContainerManager()
        : this(
            CleanupJournal.DefaultDirectory,
            new BrokeredFileSystemConfigurator())
    {
    }

    internal AppContainerManager(string journalDirectory)
        : this(journalDirectory, new BrokeredFileSystemConfigurator())
    {
    }

    internal AppContainerManager(
        string journalDirectory,
        IBrokeredFileSystemConfigurator brokeredFileSystem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(journalDirectory);
        ArgumentNullException.ThrowIfNull(brokeredFileSystem);
        _journalDirectory = Path.GetFullPath(journalDirectory);
        _brokeredFileSystem = brokeredFileSystem;
        BrokeredFileSystemSupport = brokeredFileSystem.Support;
        RecoveryResult = CleanupJournal.RecoverStale(
            _journalDirectory,
            brokeredFileSystem);
    }

    public AppContainerRecoveryResult RecoveryResult { get; }

    public BrokeredFileSystemSupport BrokeredFileSystemSupport { get; }

    public IReadOnlyList<AppContainerSandbox> Sandboxes
    {
        get
        {
            lock (_gate)
            {
                return _sandboxes.ToArray();
            }
        }
    }

    public AppContainerCreationResult CreateAndLaunch(
        AppContainerSandboxOptions sandboxOptions,
        AppContainerLaunchOptions launchOptions)
    {
        ArgumentNullException.ThrowIfNull(sandboxOptions);
        ArgumentNullException.ThrowIfNull(launchOptions);
        ThrowIfDisposed();

        var normalizedOptions = NormalizeOptions(sandboxOptions);
        if (normalizedOptions.FileSystemPolicyBackend ==
                AppContainerFileSystemPolicyBackend.BrokeredFileSystem &&
            !BrokeredFileSystemSupport.IsAvailable)
        {
            throw new AppContainerException(
                AppContainerOperation.ConfigureBrokeredFileSystem,
                BrokeredFileSystemSupport.Summary);
        }

        _ = AppContainerLauncher.Prepare(launchOptions);
        var capabilitySids = CapabilitySidResolver.Resolve(
            BuildEffectiveCapabilityNames(normalizedOptions));
        var (identity, journal) = CreateJournaledProfile(normalizedOptions);
        AppContainerSandbox? sandbox = null;
        try
        {
            sandbox = new AppContainerSandbox(
                identity,
                capabilitySids,
                normalizedOptions,
                journal,
                _brokeredFileSystem);

            var launch = sandbox.Launch(launchOptions);
            if (!sandbox.IsClosed)
            {
                lock (_gate)
                {
                    ThrowIfDisposed();
                    _sandboxes.Add(sandbox);
                    sandbox.Changed += SandboxChanged;
                }
            }

            return new AppContainerCreationResult(sandbox, launch);
        }
        catch (Exception exception)
        {
            if (sandbox is not null)
            {
                TrackSandbox(sandbox);
                var cleanup = sandbox.Close();
                if (!cleanup.Completed)
                {
                    throw CreateIncompleteCleanupException(exception, cleanup);
                }
            }
            else if (AppContainerIdentity.TryDelete(identity.ProfileName) is null)
            {
                DeleteUnusedJournal(journal);
            }

            throw;
        }
    }

    // Succeeds only when the key exists below a supported root and Shackles can
    // change its ACL; returns the grant with the canonical key path.
    public static RegistryGrant ValidateRegistryGrant(RegistryGrant grant)
    {
        var normalized = AclGrantManager.Normalize(grant);
        return grant with { KeyPath = normalized.Target };
    }

    internal static AppContainerException CreateIncompleteCleanupException(
        Exception exception,
        AppContainerCleanupResult cleanup)
    {
        var appContainerException = exception as AppContainerException;
        return new AppContainerException(
            appContainerException?.Operation ?? AppContainerOperation.CreateProcess,
            (appContainerException?.Detail ?? exception.Message) +
            " Cleanup was also incomplete: " +
            string.Join(" ", cleanup.Warnings),
            appContainerException?.NativeErrorCode,
            exception);
    }

    private (AppContainerIdentity Identity, CleanupJournal Journal) CreateJournaledProfile(
        AppContainerSandboxOptions options)
    {
        for (var attempt = 0; attempt < AppContainerIdentity.MaximumNameAttempts; attempt++)
        {
            // The journal must exist before the profile so that a crash between
            // the two steps leaves recovery a record of the profile to delete.
            var identity = AppContainerIdentity.Derive(AppContainerIdentity.NewProfileName());
            var journal = CleanupJournal.Create(
                _journalDirectory,
                identity,
                options.DisplayName,
                options.FileSystemPolicyBackend);
            bool created;
            try
            {
                created = AppContainerIdentity.TryCreateProfile(identity, options.DisplayName);
            }
            catch
            {
                DeleteUnusedJournal(journal);
                throw;
            }

            if (created)
            {
                return (identity, journal);
            }

            DeleteUnusedJournal(journal);
        }

        throw AppContainerIdentity.UniqueNameUnavailable();
    }

    private static void DeleteUnusedJournal(CleanupJournal journal)
    {
        try
        {
            journal.Delete();
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            // Startup recovery removes a journal whose profile was never created.
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
        }

        _ = CloseAll();
    }

    public IReadOnlyList<AppContainerCleanupResult> CloseAll()
    {
        AppContainerSandbox[] sandboxes;
        lock (_gate)
        {
            sandboxes = _sandboxes.ToArray();
        }

        var results = new List<AppContainerCleanupResult>();
        foreach (var sandbox in sandboxes)
        {
            try
            {
                results.Add(sandbox.Close());
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                results.Add(new AppContainerCleanupResult(sandbox.DisplayName, false, [exception.Message]));
            }
        }

        return results;
    }

    internal void TrackSandbox(AppContainerSandbox sandbox)
    {
        lock (_gate)
        {
            if (!_sandboxes.Contains(sandbox))
            {
                _sandboxes.Add(sandbox);
                sandbox.Changed += SandboxChanged;
            }
        }
    }

    private static AppContainerSandboxOptions NormalizeOptions(
        AppContainerSandboxOptions options)
    {
        var displayName = options.DisplayName?.Trim();
        if (string.IsNullOrWhiteSpace(displayName))
        {
            throw new ArgumentException(
                "A sandbox name is required.",
                nameof(options));
        }

        if (displayName.Length > 128 ||
            displayName.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "The sandbox name must be 128 characters or fewer and cannot " +
                "contain a null character.",
                nameof(options));
        }

        ArgumentNullException.ThrowIfNull(options.CapabilityNames);
        ArgumentNullException.ThrowIfNull(options.FileSystemGrants);
        ArgumentNullException.ThrowIfNull(options.RegistryGrants);
        if (!Enum.IsDefined(options.FileSystemPolicyBackend))
        {
            throw new ArgumentException(
                "The file-system policy backend is not recognized.",
                nameof(options));
        }

        var normalizedCapabilities = options.CapabilityNames
            .Select(item => item?.Trim() ?? string.Empty)
            .Where(item => item.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var normalizedGrants = options.FileSystemGrants
            .Select(AclGrantManager.Normalize)
            .Concat(options.RegistryGrants.Select(AclGrantManager.Normalize))
            .ToArray();
        var duplicate = normalizedGrants
            .GroupBy(item => item.Key, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Skip(1).Any());
        if (duplicate is not null)
        {
            var target = duplicate.First();
            throw new ArgumentException(
                target.Kind == TrackedGrantKind.FileSystem
                    ? $"The path '{target.Target}' has more than one file-system grant. Keep one grant per path."
                    : $"The registry key '{target.Target}' has more than one grant for the {target.RegistryView} view. Keep one grant per key and view.",
                nameof(options));
        }

        return options with
        {
            DisplayName = displayName,
            CapabilityNames = normalizedCapabilities,
            FileSystemGrants = normalizedGrants
                .Where(item => item.Kind == TrackedGrantKind.FileSystem)
                .Select(item => new FileSystemGrant(
                    item.Target,
                    item.IsDirectory,
                    item.FileSystemAccess))
                .ToArray(),
            RegistryGrants = normalizedGrants
                .Where(item => item.Kind == TrackedGrantKind.Registry)
                .Select(item => new RegistryGrant(
                    item.Target,
                    item.RegistryAccess,
                    item.RegistryView))
                .ToArray()
        };
    }

    internal static IReadOnlyList<string> BuildEffectiveCapabilityNames(
        AppContainerSandboxOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.CapabilityNames);

        var capabilities = options.CapabilityNames.ToList();
        if (options.FileSystemPolicyBackend ==
                AppContainerFileSystemPolicyBackend.BrokeredFileSystem &&
            !capabilities.Contains(
                BrokeredFileSystemCapabilityName,
                StringComparer.OrdinalIgnoreCase))
        {
            // bfs.sys checks this capability on the AppContainer token. It is
            // a runtime requirement, not a grant on the brokered target.
            capabilities.Add(BrokeredFileSystemCapabilityName);
        }

        return capabilities;
    }

    private void SandboxChanged(
        object? sender,
        AppContainerSandboxChangedEventArgs eventArgs)
    {
        if (!eventArgs.Closed || sender is not AppContainerSandbox sandbox || !sandbox.CleanupCompleted)
        {
            return;
        }

        lock (_gate)
        {
            sandbox.Changed -= SandboxChanged;
            _sandboxes.Remove(sandbox);
        }
    }

    private void ThrowIfDisposed() =>
        ObjectDisposedException.ThrowIf(_disposed, this);
}
