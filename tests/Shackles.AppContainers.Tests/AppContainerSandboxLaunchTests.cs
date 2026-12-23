using System.Text.Json;
using Shackles.AppContainers.Internal;

namespace Shackles.AppContainers.Tests;

[TestClass]
public sealed class AppContainerSandboxLaunchTests
{
    private const string ProcessCreationFailure = "Simulated process creation failure.";

    [TestMethod]
    public void InvalidLaunchRequestsAreRejectedBeforeAnyPolicyIsApplied()
    {
        using var fixture = new SandboxFixture();
        var launches = 0;
        using var sandbox = fixture.CreateBfsSandbox((_, _) =>
        {
            launches++;
            throw new AssertFailedException("An invalid request must not reach process creation.");
        });
        var executable = fixture.CreateFile("bin", "tool.exe");

        Assert.ThrowsExactly<FileNotFoundException>(() =>
            sandbox.Launch(new AppContainerLaunchOptions(Path.Combine(fixture.Root, "missing.exe"))));
        foreach (var script in new[] { "script.cmd", "script.BAT" })
        {
            var exception = Assert.ThrowsExactly<ArgumentException>(() =>
                sandbox.Launch(new AppContainerLaunchOptions(fixture.CreateFile("bin", script))));
            StringAssert.Contains(exception.Message, "Batch scripts");
        }

        Assert.ThrowsExactly<DirectoryNotFoundException>(() =>
            sandbox.Launch(new AppContainerLaunchOptions(executable) { WorkingDirectory = Path.Combine(fixture.Root, "missing") }));
        Assert.ThrowsExactly<ArgumentException>(() =>
            sandbox.Launch(new AppContainerLaunchOptions(executable) { Arguments = new string('x', 40_000) }));

        Assert.AreEqual(0, launches);
        Assert.IsEmpty(fixture.Bfs.AddedTargets);
        Assert.AreEqual(0, fixture.Bfs.ClearAttempts);
        Assert.IsFalse(fixture.ReadJournal().BrokeredFileSystemPolicyMayExist);
        Assert.IsNull(sandbox.LastResourcePolicyCleanup);
    }

    [TestMethod]
    public void FailedProcessCreationReleasesThePolicyAppliedForThatLaunch()
    {
        using var fixture = new SandboxFixture();
        using var sandbox = fixture.CreateBfsSandbox((_, _) => throw new InvalidOperationException(ProcessCreationFailure));
        var changes = new List<AppContainerSandboxChangedEventArgs>();
        sandbox.Changed += (_, change) => changes.Add(change);
        var executable = fixture.CreateFile("bin", "tool.exe");

        var exception = Assert.ThrowsExactly<InvalidOperationException>(() =>
            sandbox.Launch(new AppContainerLaunchOptions(executable)));

        Assert.AreEqual(ProcessCreationFailure, exception.Message);
        CollectionAssert.AreEquivalent(new[] { fixture.GrantedDirectory, Path.GetDirectoryName(executable) }, fixture.Bfs.AddedTargets);
        Assert.AreEqual(1, fixture.Bfs.ClearAttempts);
        Assert.IsFalse(fixture.ReadJournal().BrokeredFileSystemPolicyMayExist);
        var cleanup = changes.Single();
        Assert.IsTrue(cleanup.ResourcePolicyCleanupAttempted);
        Assert.IsEmpty(cleanup.CleanupWarnings);
        Assert.AreSame(cleanup, sandbox.LastResourcePolicyCleanup);
        Assert.IsFalse(sandbox.IsClosed);
    }

    [TestMethod]
    public void IncompleteReleaseAfterAFailedLaunchIsReported()
    {
        using var fixture = new SandboxFixture();
        fixture.Bfs.ClearWarning = "Simulated BFS cleanup failure.";
        using var sandbox = fixture.CreateBfsSandbox((_, _) => throw new InvalidOperationException(ProcessCreationFailure));

        Assert.ThrowsExactly<InvalidOperationException>(() =>
            sandbox.Launch(new AppContainerLaunchOptions(fixture.CreateFile("bin", "tool.exe")) { IncludeTargetDirectoryGrant = false }));

        var cleanup = sandbox.LastResourcePolicyCleanup;
        Assert.IsNotNull(cleanup);
        CollectionAssert.Contains(cleanup.CleanupWarnings.ToArray(), "Simulated BFS cleanup failure.");
        Assert.IsTrue(fixture.ReadJournal().BrokeredFileSystemPolicyMayExist);
    }

    [TestMethod]
    public void ClearedBfsRulesAreReappliedWhenTheirJournalUpdateFailed()
    {
        using var fixture = new SandboxFixture();
        FileStream? lockedJournal = null;
        using var sandbox = fixture.CreateBfsSandbox((_, _) =>
        {
            if (fixture.Bfs.ClearAttempts == 0)
            {
                lockedJournal = new FileStream(fixture.Journal.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
            }

            throw new InvalidOperationException(ProcessCreationFailure);
        });
        var launch = new AppContainerLaunchOptions(fixture.CreateFile("bin", "tool.exe")) { IncludeTargetDirectoryGrant = false };

        try
        {
            Assert.ThrowsExactly<InvalidOperationException>(() => sandbox.Launch(launch));
        }
        finally { lockedJournal?.Dispose(); }

        var first = sandbox.LastResourcePolicyCleanup!;
        Assert.IsTrue(first.CleanupWarnings.Any(warning => warning.Contains("could not be journaled", StringComparison.Ordinal)));
        Assert.IsTrue(fixture.ReadJournal().BrokeredFileSystemPolicyMayExist);

        Assert.ThrowsExactly<InvalidOperationException>(() => sandbox.Launch(launch));

        CollectionAssert.AreEqual(new[] { fixture.GrantedDirectory, fixture.GrantedDirectory }, fixture.Bfs.AddedTargets,
            "BFS cleared the rule, so the next launch must add it again.");
        Assert.AreEqual(2, fixture.Bfs.ClearAttempts);
        Assert.IsEmpty(sandbox.LastResourcePolicyCleanup!.CleanupWarnings);
        Assert.IsFalse(fixture.ReadJournal().BrokeredFileSystemPolicyMayExist);
    }

    [TestMethod]
    [TestCategory("WindowsIntegration")]
    public void RevokedAclGrantIsReappliedWhenItsJournalUpdateFailed()
    {
        using var fixture = new SandboxFixture();
        var identity = AclGrantManagerTests.NewUnregisteredIdentity();
        var grant = AclGrantManager.Normalize(new FileSystemGrant(fixture.GrantedDirectory, true, FileSystemGrantAccess.ReadExecute));
        var presentAtLaunch = new List<bool>();
        FileStream? lockedJournal = null;
        var profileDeletes = 0;
        using var sandbox = fixture.CreateSandbox(identity, AppContainerFileSystemPolicyBackend.AccessControlLists, (_, _) =>
        {
            presentAtLaunch.Add(AclGrantManager.HasExplicitAce(grant, identity.SidBytes));
            if (presentAtLaunch.Count == 1)
            {
                lockedJournal = new FileStream(fixture.Journal.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
            }

            throw new InvalidOperationException(ProcessCreationFailure);
        }, _ => { profileDeletes++; return null; });
        var launch = new AppContainerLaunchOptions(fixture.CreateFile("bin", "tool.exe")) { IncludeTargetDirectoryGrant = false };

        try
        {
            try
            {
                Assert.ThrowsExactly<InvalidOperationException>(() => sandbox.Launch(launch));
            }
            finally { lockedJournal?.Dispose(); }

            Assert.IsFalse(AclGrantManager.HasExplicitAce(grant, identity.SidBytes));
            Assert.IsTrue(sandbox.LastResourcePolicyCleanup!.CleanupWarnings.Any(warning =>
                warning.Contains("journal could not be updated", StringComparison.Ordinal)));
            Assert.AreEqual(grant.Key, fixture.ReadJournal().Grants.Single().Key,
                "The stale journal entry is kept until it can be removed.");

            Assert.ThrowsExactly<InvalidOperationException>(() => sandbox.Launch(launch));

            Assert.HasCount(2, presentAtLaunch);
            Assert.IsTrue(presentAtLaunch.All(present => present),
                "The grant was revoked, so the next launch must apply it again.");
            Assert.IsFalse(AclGrantManager.HasExplicitAce(grant, identity.SidBytes));
            Assert.IsEmpty(sandbox.LastResourcePolicyCleanup!.CleanupWarnings);
            Assert.IsEmpty(fixture.ReadJournal().Grants);

            var cleanup = sandbox.Close();
            Assert.IsTrue(cleanup.Completed, string.Join("; ", cleanup.Warnings));
            Assert.AreEqual(1, profileDeletes);
        }
        finally
        {
            _ = AclGrantManager.TryRevoke(grant, identity.SidBytes);
        }
    }

    [TestMethod]
    [TestCategory("WindowsIntegration")]
    public void CloseCompletesWhenAGrantedFolderWasDeleted()
    {
        using var fixture = new SandboxFixture();
        var identity = AclGrantManagerTests.NewUnregisteredIdentity();
        var granted = Directory.CreateDirectory(Path.Combine(fixture.Root, "deleted-later")).FullName;
        var profileDeletes = 0;
        using var sandbox = fixture.CreateSandbox(identity, AppContainerFileSystemPolicyBackend.AccessControlLists,
            (_, _) => throw new AssertFailedException("This test does not launch."), _ => { profileDeletes++; return null; });
        sandbox.AddInitialGrant(AclGrantManager.Normalize(new FileSystemGrant(granted, true, FileSystemGrantAccess.ReadWriteDelete)));

        Directory.Delete(granted);
        var cleanup = sandbox.Close();

        Assert.IsTrue(cleanup.Completed, string.Join("; ", cleanup.Warnings));
        Assert.AreEqual(1, profileDeletes);
        Assert.IsFalse(File.Exists(fixture.Journal.Path));
    }

    [TestMethod]
    public void CreateAndLaunchValidatesTheRequestBeforeCreatingAProfile()
    {
        using var fixture = new SandboxFixture();
        using var manager = new AppContainerManager(fixture.JournalDirectory, fixture.Bfs);
        var options = new AppContainerSandboxOptions { DisplayName = "Never created" };

        Assert.ThrowsExactly<FileNotFoundException>(() =>
            manager.CreateAndLaunch(options, new AppContainerLaunchOptions(Path.Combine(fixture.Root, "missing.exe"))));
        Assert.ThrowsExactly<ArgumentException>(() =>
            manager.CreateAndLaunch(options, new AppContainerLaunchOptions(fixture.CreateFile("bin", "script.cmd"))));

        Assert.IsEmpty(Directory.EnumerateFiles(fixture.JournalDirectory));
        Assert.IsEmpty(manager.Sandboxes);
    }

    [TestMethod]
    public void CreateAndLaunchRejectsDuplicateGrantTargets()
    {
        using var fixture = new SandboxFixture();
        using var manager = new AppContainerManager(fixture.JournalDirectory, fixture.Bfs);
        var options = new AppContainerSandboxOptions
        {
            DisplayName = "Duplicate grants",
            FileSystemGrants =
            [
                new FileSystemGrant(fixture.GrantedDirectory, true, FileSystemGrantAccess.ReadExecute),
                new FileSystemGrant(fixture.GrantedDirectory + Path.DirectorySeparatorChar, true, FileSystemGrantAccess.ReadWriteDelete)
            ]
        };

        var exception = Assert.ThrowsExactly<ArgumentException>(() =>
            manager.CreateAndLaunch(options, new AppContainerLaunchOptions(fixture.CreateFile("bin", "tool.exe"))));

        StringAssert.Contains(exception.Message, fixture.GrantedDirectory);
        Assert.IsEmpty(Directory.EnumerateFiles(fixture.JournalDirectory));
    }

    [TestMethod]
    public void IncompleteCleanupMessageNamesTheFailedOperationOnce()
    {
        var failure = AppContainerException.FromWin32(AppContainerOperation.CreateProcess, 5, "Windows rejected the launch.");
        var cleanup = new AppContainerCleanupResult("Sandbox", false, ["The profile was retained."]);

        var exception = AppContainerManager.CreateIncompleteCleanupException(failure, cleanup);

        Assert.AreEqual(1, CountOccurrences(exception.Message, "CreateProcess failed"), exception.Message);
        StringAssert.StartsWith(exception.Message, "CreateProcess failed (5): Windows rejected the launch.");
        StringAssert.Contains(exception.Message, "The profile was retained.");
        Assert.AreEqual(5, exception.NativeErrorCode);
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        for (var index = text.IndexOf(value, StringComparison.Ordinal);
             index >= 0;
             index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    private sealed class SandboxFixture : IDisposable
    {
        internal SandboxFixture()
        {
            Root = Directory.CreateTempSubdirectory("Shackles-sandbox-launch-").FullName;
            JournalDirectory = Directory.CreateDirectory(Path.Combine(Root, "journal")).FullName;
            GrantedDirectory = Directory.CreateDirectory(Path.Combine(Root, "granted")).FullName;
        }

        internal string Root { get; }

        internal string JournalDirectory { get; }

        internal string GrantedDirectory { get; }

        internal RecordingConfigurator Bfs { get; } = new();

        internal CleanupJournal Journal { get; private set; } = null!;

        internal string CreateFile(string folder, string name)
        {
            var path = Path.Combine(Directory.CreateDirectory(Path.Combine(Root, folder)).FullName, name);
            File.WriteAllText(path, string.Empty);
            return path;
        }

        internal AppContainerSandbox CreateBfsSandbox(
            Func<AppContainerLaunchRequest, IReadOnlyList<string>, TrackedAppContainerProcess> launch) =>
            CreateSandbox(
                new AppContainerIdentity($"Shackles.{Guid.NewGuid():N}", "S-1-15-2-1", []),
                AppContainerFileSystemPolicyBackend.BrokeredFileSystem,
                launch,
                _ => null);

        internal AppContainerSandbox CreateSandbox(
            AppContainerIdentity identity,
            AppContainerFileSystemPolicyBackend backend,
            Func<AppContainerLaunchRequest, IReadOnlyList<string>, TrackedAppContainerProcess> launch,
            Func<string, string?> deleteProfile)
        {
            Journal = CleanupJournal.Create(JournalDirectory, identity, "Launch test", backend);
            return new AppContainerSandbox(identity, [], new AppContainerSandboxOptions
            {
                DisplayName = "Launch test",
                FileSystemPolicyBackend = backend,
                FileSystemGrants = [new FileSystemGrant(GrantedDirectory, true, FileSystemGrantAccess.ReadExecute)]
            }, Journal, Bfs, deleteProfile, launch);
        }

        internal CleanupJournalRecord ReadJournal() =>
            JsonSerializer.Deserialize<CleanupJournalRecord>(File.ReadAllText(Journal.Path))!;

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    private sealed class RecordingConfigurator : IBrokeredFileSystemConfigurator
    {
        public BrokeredFileSystemSupport Support { get; } = new(BrokeredFileSystemAvailability.Available,
            "Fake policy backend", new Version(10, 0), null, null, false, []);

        internal List<string> AddedTargets { get; } = [];

        internal int ClearAttempts { get; private set; }

        internal string? ClearWarning { get; set; }

        public void AddPolicy(string appContainerName, TrackedAclGrant grant) => AddedTargets.Add(grant.Target);

        public string? TryClearPolicy(string appContainerName)
        {
            ClearAttempts++;
            return ClearWarning;
        }
    }
}
