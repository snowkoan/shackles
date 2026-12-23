using Shackles.ExperimentalSandboxes.Internal;

namespace Shackles.ExperimentalSandboxes;

public sealed class ExperimentalSandbox : IDisposable
{
    private readonly object _operationGate = new();
    private readonly object _stateGate = new();
    private readonly SandboxIdentity _identity;
    private readonly ExperimentalSandboxOptions _policy;
    private readonly Func<string?> _deleteProfile;
    private readonly SandboxProcessLauncher _launcher;
    private readonly List<TrackedSandboxProcess> _processes = [];
    private bool _profileMayExist;
    private bool _closed;
    private bool _closing;
    private ExperimentalSandboxCleanupResult? _cleanupResult;

    internal ExperimentalSandbox(
        SandboxIdentity identity,
        ExperimentalSandboxOptions options,
        Func<string?>? deleteProfile = null,
        bool profileMayExist = false,
        SandboxProcessLauncher? launcher = null)
    {
        _identity = identity;
        _policy = options;
        _deleteProfile = deleteProfile ?? identity.TryDeleteProfile;
        _profileMayExist = profileMayExist;
        _launcher = launcher ?? SandboxLauncher.Launch;
    }

    public event EventHandler<ExperimentalSandboxChangedEventArgs>? Changed;

    public string DisplayName => _policy.DisplayName;

    public string Identity => _identity.ProfileName;

    public string? AppContainerSid => _identity.Sid;

    public bool IsClosed
    {
        get
        {
            lock (_stateGate)
            {
                return _closed;
            }
        }
    }

    public ExperimentalSandboxCleanupResult? CleanupResult
    {
        get
        {
            lock (_stateGate)
            {
                return _cleanupResult;
            }
        }
    }

    public bool CleanupCompleted => CleanupResult?.Completed == true;

    public ExperimentalSandboxLaunchResult Launch(
        ExperimentalSandboxLaunchOptions launchOptions)
    {
        ArgumentNullException.ThrowIfNull(launchOptions);
        lock (_operationGate)
        {
            lock (_stateGate)
            {
                ObjectDisposedException.ThrowIf(_closed || _closing, this);
            }

            var options = SandboxPolicyNormalizer.AddAutomaticRules(
                _policy,
                AutomaticLaunchRules(_policy, launchOptions));
            var warnings = new List<string>
            {
                "Each launch receives its own OS-managed Job Object. Shackles " +
                "tracks the directly launched process; the experimental API does " +
                "not return its internal job handle."
            };
            if (options.UseAppContainer)
            {
                _profileMayExist = true;
            }

            var process = _launcher(
                _identity,
                options,
                launchOptions,
                warnings);
            try
            {
                // Monitoring starts under the same lock so GetSnapshot cannot dispose an
                // already-exited process before its wait is registered.
                lock (_stateGate)
                {
                    _processes.Add(process);
                    try
                    {
                        process.StartMonitoring(ProcessExited);
                    }
                    catch
                    {
                        _processes.Remove(process);
                        throw;
                    }
                }
            }
            catch
            {
                _ = process.TryTerminate();
                process.Dispose();
                throw;
            }

            OnChanged(closed: false);
            return process.Result;
        }
    }

    public ExperimentalSandboxSnapshot GetSnapshot()
    {
        var exited = new List<TrackedSandboxProcess>();
        int[] processIds;
        ExperimentalSandboxOptions options;
        bool closed;
        lock (_stateGate)
        {
            closed = _closed;
            options = _policy;
            if (!_closing)
            {
                for (var index = _processes.Count - 1; index >= 0; index--)
                {
                    var process = _processes[index];
                    bool hasExited;
                    try
                    {
                        hasExited = process.HasExited;
                    }
                    catch (Exception exception) when (exception is not OutOfMemoryException)
                    {
                        continue;
                    }
                    if (!hasExited)
                    {
                        continue;
                    }

                    _processes.RemoveAt(index);
                    exited.Add(process);
                }

            }

            processIds = _processes.Select(process => process.ProcessId).ToArray();
        }

        foreach (var process in exited)
        {
            process.Dispose();
        }

        return new ExperimentalSandboxSnapshot(
            DisplayName,
            Identity,
            AppContainerSid,
            options,
            processIds,
            DateTimeOffset.UtcNow,
            closed);
    }

    public ExperimentalSandboxCleanupResult Close()
    {
        lock (_operationGate)
        {
            TrackedSandboxProcess[] processes;
            lock (_stateGate)
            {
                if (_cleanupResult is { Completed: true })
                {
                    return _cleanupResult;
                }

                _closing = true;
                _closed = true;
                processes = _processes.ToArray();
            }

            var warnings = new List<string>();
            foreach (var process in processes)
            {
                try
                {
                    var warning = process.TryTerminate();
                    if (warning is not null)
                    {
                        warnings.Add(warning);
                    }
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    warnings.Add($"Could not terminate directly launched PID {process.ProcessId}: {exception.Message}");
                }
            }

            var deadline = Environment.TickCount64 + 3000;
            foreach (var process in processes)
            {
                try
                {
                    var remaining = TimeSpan.FromMilliseconds(Math.Max(0, deadline - Environment.TickCount64));
                    if (!process.WaitForExit(remaining))
                    {
                        warnings.Add(
                            $"Directly launched PID {process.ProcessId} did not " +
                            "exit before cleanup stopped. Retry cleanup after it exits.");
                        continue;
                    }

                    lock (_stateGate)
                    {
                        _processes.Remove(process);
                    }
                    process.Dispose();
                }
                catch (Exception exception)
                {
                    warnings.Add(
                        $"Could not confirm that directly launched PID " +
                        $"{process.ProcessId} exited: {exception.Message}");
                }
            }

            bool hasRemainingProcesses;
            lock (_stateGate)
            {
                hasRemainingProcesses = _processes.Count != 0;
            }
            if (_profileMayExist && !hasRemainingProcesses)
            {
                try
                {
                    var warning = _deleteProfile();
                    if (warning is not null)
                    {
                        warnings.Add(warning + " A descendant may still be using the profile.");
                    }
                    else
                    {
                        _profileMayExist = false;
                    }
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    warnings.Add($"The Windows profile could not be deleted: {exception.Message}");
                }
            }

            var result = new ExperimentalSandboxCleanupResult(
                DisplayName,
                warnings.Count == 0,
                warnings);
            lock (_stateGate)
            {
                _closing = false;
                _cleanupResult = result;
            }

            OnChanged(closed: true);
            return result;
        }
    }

    public void Dispose() => _ = Close();

    private static List<ExperimentalSandboxFileRule> AutomaticLaunchRules(
        ExperimentalSandboxOptions policy,
        ExperimentalSandboxLaunchOptions launchOptions)
    {
        var rules = new List<ExperimentalSandboxFileRule>();
        if (!policy.UseAppContainer)
        {
            return rules;
        }

        if (launchOptions.IncludeTargetDirectoryReadAccess)
        {
            if (string.IsNullOrWhiteSpace(launchOptions.FileName))
            {
                throw new ArgumentException(
                    "A valid executable path is required.",
                    nameof(launchOptions));
            }

            var executable = Path.GetFullPath(launchOptions.FileName);
            var directory = Path.GetDirectoryName(executable) ??
                throw new ArgumentException(
                    "The executable does not have a parent directory.",
                    nameof(launchOptions));
            rules.Add(new ExperimentalSandboxFileRule(
                directory,
                ExperimentalSandboxFileAccess.ReadOnly));
        }

        if (launchOptions.IncludeWorkingDirectoryWriteAccess &&
            !string.IsNullOrWhiteSpace(launchOptions.WorkingDirectory))
        {
            rules.Add(new ExperimentalSandboxFileRule(
                launchOptions.WorkingDirectory,
                ExperimentalSandboxFileAccess.ReadWrite));
        }

        return rules;
    }

    private void ProcessExited(TrackedSandboxProcess process)
    {
        var removed = false;
        lock (_stateGate)
        {
            if (!_closing)
            {
                removed = _processes.Remove(process);
            }
        }

        if (removed)
        {
            process.Dispose();
            OnChanged(closed: false);
        }
    }

    private void OnChanged(bool closed)
    {
        try
        {
            Changed?.Invoke(
                this,
                new ExperimentalSandboxChangedEventArgs(closed));
        }
        catch
        {
            // A UI observer cannot compromise process/profile cleanup.
        }
    }
}
