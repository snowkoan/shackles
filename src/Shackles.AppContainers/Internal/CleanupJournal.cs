using System.Diagnostics;
using System.Text.Json;

namespace Shackles.AppContainers.Internal;

internal sealed record CleanupJournalRecord
{
    public int FormatVersion { get; init; } = 2;

    public required int OwnerProcessId { get; init; }

    public required long OwnerCreationTimeFileTimeUtc { get; init; }

    public required string DisplayName { get; init; }

    public required string ProfileName { get; init; }

    public required string Sid { get; init; }

    public AppContainerFileSystemPolicyBackend FileSystemPolicyBackend { get; init; }

    public bool BrokeredFileSystemPolicyMayExist { get; init; }

    public List<TrackedAclGrant> Grants { get; init; } = [];
}

internal sealed class CleanupJournal
{
    private const int PersistMoveAttemptCount = 5;
    private const int PersistMoveRetryDelayMilliseconds = 20;

    // A live writer replaces its temporary file within milliseconds; anything
    // older was left by a process that stopped between write and rename.
    private static readonly TimeSpan StaleTemporaryFileAge = TimeSpan.FromMinutes(1);

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true
    };

    private readonly object _gate = new();
    private readonly string _path;
    private CleanupJournalRecord _record;

    private CleanupJournal(string path, CleanupJournalRecord record)
    {
        _path = path;
        _record = record;
    }

    internal string Path => _path;

    internal static string DefaultDirectory => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Shackles",
        "AppContainerCleanup");

    internal static CleanupJournal Create(
        string directory,
        AppContainerIdentity identity,
        string displayName,
        AppContainerFileSystemPolicyBackend fileSystemPolicyBackend =
            AppContainerFileSystemPolicyBackend.AccessControlLists)
    {
        Directory.CreateDirectory(directory);
        using var current = Process.GetCurrentProcess();
        var record = new CleanupJournalRecord
        {
            OwnerProcessId = Environment.ProcessId,
            OwnerCreationTimeFileTimeUtc = current.StartTime.ToUniversalTime().ToFileTimeUtc(),
            DisplayName = displayName,
            ProfileName = identity.ProfileName,
            Sid = identity.Sid,
            FileSystemPolicyBackend = fileSystemPolicyBackend
        };
        var path = System.IO.Path.Combine(directory, $"{identity.ProfileName}.json");
        var journal = new CleanupJournal(path, record);
        journal.Persist();
        return journal;
    }

    internal void Track(TrackedAclGrant grant)
    {
        lock (_gate)
        {
            if (_record.Grants.Any(item => string.Equals(item.Key, grant.Key, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            var updated = _record with
            {
                Grants = [.. _record.Grants, grant]
            };
            PersistRecord(_path, updated);
            _record = updated;
        }
    }

    internal void Untrack(TrackedAclGrant grant)
    {
        lock (_gate)
        {
            var remaining = _record.Grants
                .Where(item => !string.Equals(
                    item.Key,
                    grant.Key,
                    StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (remaining.Count == _record.Grants.Count)
            {
                return;
            }

            var updated = _record with
            {
                Grants = remaining
            };
            PersistRecord(_path, updated);
            _record = updated;
        }
    }

    internal void MarkBrokeredFileSystemPolicyMayExist()
    {
        lock (_gate)
        {
            if (_record.BrokeredFileSystemPolicyMayExist)
            {
                return;
            }

            var updated = _record with
            {
                BrokeredFileSystemPolicyMayExist = true
            };
            PersistRecord(_path, updated);
            _record = updated;
        }
    }

    internal void MarkBrokeredFileSystemPolicyCleared()
    {
        lock (_gate)
        {
            if (!_record.BrokeredFileSystemPolicyMayExist)
            {
                return;
            }

            var updated = _record with
            {
                BrokeredFileSystemPolicyMayExist = false
            };
            PersistRecord(_path, updated);
            _record = updated;
        }
    }

    internal void Delete()
    {
        lock (_gate)
        {
            File.Delete(_path);
        }
    }

    internal static AppContainerRecoveryResult RecoverStale(
        string directory,
        IBrokeredFileSystemConfigurator brokeredFileSystem,
        Func<string, string?>? deleteProfile = null)
    {
        ArgumentNullException.ThrowIfNull(brokeredFileSystem);
        deleteProfile ??= AppContainerIdentity.TryDelete;
        if (!Directory.Exists(directory))
        {
            return new AppContainerRecoveryResult(0, Array.Empty<string>());
        }

        RemoveStaleTemporaryFiles(directory);
        var recovered = 0;
        var warnings = new List<string>();
        foreach (var path in Directory.EnumerateFiles(directory, "Shackles.*.json"))
        {
            CleanupJournalRecord? record;
            try
            {
                record = JsonSerializer.Deserialize<CleanupJournalRecord>(File.ReadAllText(path), SerializerOptions);
            }
            catch (Exception exception)
            {
                warnings.Add($"Could not read cleanup journal '{System.IO.Path.GetFileName(path)}': {exception.Message}");
                continue;
            }

            var sidBytes = Array.Empty<byte>();
            string? validationError = "invalid content";
            if (record is null ||
                !IsSafeRecord(record, path, out sidBytes, out validationError))
            {
                warnings.Add($"Ignored cleanup journal '{System.IO.Path.GetFileName(path)}': {validationError ?? "invalid content"}");
                continue;
            }

            if (IsOwnerStillRunning(record.OwnerProcessId, record.OwnerCreationTimeFileTimeUtc))
            {
                continue;
            }

            var cleanupWarnings = new List<string>();
            var canDeleteProfile = true;
            if (record.FormatVersion >= 2 &&
                record.BrokeredFileSystemPolicyMayExist)
            {
                var warning = brokeredFileSystem.TryClearPolicy(
                    record.ProfileName);
                if (warning is null)
                {
                    try
                    {
                        record = record with
                        {
                            BrokeredFileSystemPolicyMayExist = false
                        };
                        PersistRecord(path, record);
                    }
                    catch (Exception exception)
                    {
                        canDeleteProfile = false;
                        cleanupWarnings.Add(
                            "BFS policy was cleared, but its cleanup state could " +
                            "not be journaled: " + exception.Message);
                    }
                }
                else
                {
                    canDeleteProfile = false;
                    cleanupWarnings.Add(warning);
                }
            }

            var remainingGrants = new List<TrackedAclGrant>();
            foreach (var grant in record.Grants.AsEnumerable().Reverse())
            {
                var warning = AclGrantManager.TryRevoke(grant, sidBytes);
                if (warning is not null)
                {
                    cleanupWarnings.Add(warning);
                    remainingGrants.Insert(0, grant);
                }
            }

            if (remainingGrants.Count != 0)
            {
                canDeleteProfile = false;
                if (remainingGrants.Count != record.Grants.Count)
                {
                    try
                    {
                        record = record with { Grants = remainingGrants };
                        PersistRecord(path, record);
                    }
                    catch (Exception exception) when (
                        exception is IOException or UnauthorizedAccessException)
                    {
                        // The journal still lists the revoked grants; revoking them again is harmless.
                    }
                }
            }

            if (canDeleteProfile)
            {
                var profileWarning = deleteProfile(record.ProfileName);
                if (profileWarning is not null)
                {
                    cleanupWarnings.Add(profileWarning);
                }
            }
            else
            {
                cleanupWarnings.Add(
                    $"The AppContainer profile '{record.ProfileName}' was retained " +
                    "so cleanup can be retried.");
            }

            if (cleanupWarnings.Count == 0)
            {
                try
                {
                    File.Delete(path);
                    recovered++;
                }
                catch (Exception exception)
                {
                    warnings.Add($"Recovered '{record.DisplayName}', but could not remove its journal: {exception.Message}");
                }
            }
            else
            {
                warnings.AddRange(cleanupWarnings.Select(item => $"Recovery for '{record.DisplayName}': {item}"));
            }
        }

        return new AppContainerRecoveryResult(recovered, warnings);
    }

    private void Persist()
    {
        lock (_gate)
        {
            PersistCore();
        }
    }

    private void PersistCore()
    {
        PersistRecord(_path, _record);
    }

    private static void PersistRecord(
        string path,
        CleanupJournalRecord record)
    {
        var temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(
                       temporaryPath,
                       FileMode.CreateNew,
                       FileAccess.Write,
                       FileShare.None))
            {
                JsonSerializer.Serialize(stream, record, SerializerOptions);
                // The rename must not become durable before the content it publishes.
                stream.Flush(flushToDisk: true);
            }

            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    File.Move(temporaryPath, path, overwrite: true);
                    break;
                }
                catch (IOException) when (attempt < PersistMoveAttemptCount)
                {
                    Thread.Sleep(PersistMoveRetryDelayMilliseconds);
                }
                catch (UnauthorizedAccessException) when (
                    attempt < PersistMoveAttemptCount)
                {
                    // Security and indexing software can briefly open a newly
                    // replaced journal without delete sharing. Keep the atomic
                    // same-directory move, but tolerate that bounded race.
                    Thread.Sleep(PersistMoveRetryDelayMilliseconds);
                }
            }
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    private static void RemoveStaleTemporaryFiles(string directory)
    {
        foreach (var temporaryPath in Directory.EnumerateFiles(directory, "Shackles.*.tmp"))
        {
            try
            {
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(temporaryPath) >=
                    StaleTemporaryFileAge)
                {
                    File.Delete(temporaryPath);
                }
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                // A leftover temporary file never replaces a journal, so it can wait for the next run.
            }
        }
    }

    private static bool IsSafeRecord(
        CleanupJournalRecord record,
        string path,
        out byte[] sidBytes,
        out string? error)
    {
        sidBytes = Array.Empty<byte>();
        error = null;
        if (record.FormatVersion is < 1 or > 2 ||
            string.IsNullOrWhiteSpace(record.ProfileName) ||
            string.IsNullOrWhiteSpace(record.Sid) ||
            record.Grants is null)
        {
            error = "required cleanup fields are missing or unsupported";
            return false;
        }

        if (record.Grants.Any(grant =>
                grant is null ||
                !Enum.IsDefined(grant.Kind) ||
                string.IsNullOrWhiteSpace(grant.Target) ||
                grant.Target.Contains('\0', StringComparison.Ordinal)))
        {
            error = "a tracked grant entry is empty or malformed";
            return false;
        }

        if (record.FormatVersion >= 2 &&
            (!Enum.IsDefined(record.FileSystemPolicyBackend) ||
             record.BrokeredFileSystemPolicyMayExist &&
             record.FileSystemPolicyBackend !=
             AppContainerFileSystemPolicyBackend.BrokeredFileSystem))
        {
            error = "the file-system cleanup state is inconsistent";
            return false;
        }

        var suffix = record.ProfileName.StartsWith("Shackles.", StringComparison.Ordinal)
            ? record.ProfileName["Shackles.".Length..]
            : string.Empty;
        if (suffix.Length != 32 || !suffix.All(Uri.IsHexDigit))
        {
            error = "the profile name is outside Shackles' generated namespace";
            return false;
        }

        if (!string.Equals(
                System.IO.Path.GetFileNameWithoutExtension(path),
                record.ProfileName,
                StringComparison.Ordinal))
        {
            error = "the journal filename does not match its profile";
            return false;
        }

        var derived = AppContainerIdentity.TryDeriveSid(record.ProfileName, out var result);
        if (derived is null)
        {
            error = $"Windows could not derive the journal profile SID (HRESULT 0x{result:X8})";
            return false;
        }

        if (!string.Equals(derived.Value, record.Sid, StringComparison.Ordinal))
        {
            error = "the stored SID does not match the generated profile name";
            return false;
        }

        sidBytes = new byte[derived.BinaryLength];
        derived.GetBinaryForm(sidBytes, 0);
        return true;
    }

    private static bool IsOwnerStillRunning(int processId, long expectedCreationTime)
    {
        if (processId <= 0)
        {
            return false;
        }

        try
        {
            using var process = Process.GetProcessById(processId);
            return process.StartTime.ToUniversalTime().ToFileTimeUtc() == expectedCreationTime && !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch
        {
            // If identity cannot be inspected, retaining a journal is safer than tearing down a
            // potentially live sandbox owned by another Shackles process.
            return true;
        }
    }
}
