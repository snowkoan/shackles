using System.Text.Json;
using Shackles.AppContainers.Internal;

namespace Shackles.AppContainers.Tests;

[TestClass]
public sealed class CleanupRecoveryTests
{
    [TestMethod]
    public void RecoveryRejectsNullAndIncompleteGrantEntries()
    {
        var directory = Directory.CreateTempSubdirectory("Shackles-recovery-grants-").FullName;
        try
        {
            string[] malformedGrants =
            [
                "null",
                """{ "Kind": 0, "Target": null }""",
                """{ "Kind": 7, "Target": "C:\\Data" }"""
            ];
            foreach (var grant in malformedGrants)
            {
                var profileName = $"Shackles.{Guid.NewGuid():N}";
                File.WriteAllText(Path.Combine(directory, $"{profileName}.json"), $$"""
                    {
                      "FormatVersion": 2,
                      "OwnerProcessId": 0,
                      "OwnerCreationTimeFileTimeUtc": 0,
                      "DisplayName": "Malformed grant",
                      "ProfileName": "{{profileName}}",
                      "Sid": "S-1-15-2-1",
                      "Grants": [ {{grant}} ]
                    }
                    """);
            }

            var profileDeletes = 0;
            var result = CleanupJournal.RecoverStale(directory, new NoPolicyConfigurator(), _ => { profileDeletes++; return null; });

            Assert.AreEqual(0, result.RecoveredSessionCount);
            Assert.HasCount(3, result.Warnings);
            Assert.IsTrue(result.Warnings.All(warning => warning.Contains("tracked grant entry is empty or malformed", StringComparison.Ordinal)),
                string.Join(Environment.NewLine, result.Warnings));
            Assert.AreEqual(0, profileDeletes);
            Assert.HasCount(3, Directory.EnumerateFiles(directory, "*.json"));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [TestMethod]
    public void RecoveryRemovesAbandonedTemporaryJournalFiles()
    {
        var directory = Directory.CreateTempSubdirectory("Shackles-recovery-tmp-").FullName;
        try
        {
            var abandoned = Path.Combine(directory, $"Shackles.{Guid.NewGuid():N}.json.{Guid.NewGuid():N}.tmp");
            var inProgress = Path.Combine(directory, $"Shackles.{Guid.NewGuid():N}.json.{Guid.NewGuid():N}.tmp");
            var unrelated = Path.Combine(directory, "unrelated.tmp");
            foreach (var path in new[] { abandoned, inProgress, unrelated })
            {
                File.WriteAllText(path, "{");
            }

            File.SetLastWriteTimeUtc(abandoned, DateTime.UtcNow.AddHours(-1));
            File.SetLastWriteTimeUtc(unrelated, DateTime.UtcNow.AddHours(-1));

            var result = CleanupJournal.RecoverStale(directory, new NoPolicyConfigurator(), _ => null);

            Assert.IsEmpty(result.Warnings);
            Assert.IsFalse(File.Exists(abandoned));
            Assert.IsTrue(File.Exists(inProgress), "A temporary file that another instance may still be writing must remain.");
            Assert.IsTrue(File.Exists(unrelated));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [TestMethod]
    [TestCategory("WindowsIntegration")]
    public void RecoveryTreatsDeletedGrantTargetsAsCleanAndDeletesTheProfile()
    {
        var root = Directory.CreateTempSubdirectory("Shackles-recovery-deleted-").FullName;
        try
        {
            var journalDirectory = Directory.CreateDirectory(Path.Combine(root, "journal")).FullName;
            var identity = AclGrantManagerTests.NewUnregisteredIdentity();
            var journal = CleanupJournal.Create(journalDirectory, identity, "Deleted targets");
            journal.Track(TrackedAclGrant.From(new FileSystemGrant(
                Path.Combine(root, "deleted-tree", "folder"), true, FileSystemGrantAccess.ReadWriteDelete)));
            journal.Track(TrackedAclGrant.From(new FileSystemGrant(
                Path.Combine(root, "deleted.txt"), false, FileSystemGrantAccess.ReadExecute)));
            journal.Track(TrackedAclGrant.From(new RegistryGrant(
                $"HKCU\\Software\\Shackles.Tests.Missing.{Guid.NewGuid():N}\\Child", RegistryGrantAccess.Read, RegistryGrantView.Automatic)));
            MakeStale(journal.Path);
            var deletedProfiles = new List<string>();

            var result = CleanupJournal.RecoverStale(
                journalDirectory, new NoPolicyConfigurator(), name => { deletedProfiles.Add(name); return null; });

            Assert.AreEqual(1, result.RecoveredSessionCount, string.Join(Environment.NewLine, result.Warnings));
            Assert.IsEmpty(result.Warnings);
            Assert.HasCount(1, deletedProfiles);
            Assert.AreEqual(identity.ProfileName, deletedProfiles[0]);
            Assert.IsEmpty(Directory.EnumerateFiles(journalDirectory));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    [TestCategory("WindowsIntegration")]
    public void RecoveryRetainsTheProfileAndOnlyTheGrantsItCouldNotRevoke()
    {
        var root = Directory.CreateTempSubdirectory("Shackles-recovery-partial-").FullName;
        try
        {
            var journalDirectory = Directory.CreateDirectory(Path.Combine(root, "journal")).FullName;
            var identity = AclGrantManagerTests.NewUnregisteredIdentity();
            var journal = CleanupJournal.Create(journalDirectory, identity, "Partial recovery");
            var unavailable = TrackedAclGrant.From(new RegistryGrant(
                $"HKEY_USERS\\S-1-5-21-0-0-0-{Random.Shared.Next(100_000, 999_999)}\\Software\\Contoso",
                RegistryGrantAccess.Read,
                RegistryGrantView.Automatic));
            journal.Track(TrackedAclGrant.From(new FileSystemGrant(
                Path.Combine(root, "deleted"), true, FileSystemGrantAccess.ReadExecute)));
            journal.Track(unavailable);
            MakeStale(journal.Path);
            var profileDeletes = 0;

            var result = CleanupJournal.RecoverStale(
                journalDirectory, new NoPolicyConfigurator(), _ => { profileDeletes++; return null; });

            Assert.AreEqual(0, result.RecoveredSessionCount);
            Assert.AreEqual(0, profileDeletes, "A profile whose ACL entry could not be revoked must be kept.");
            Assert.IsTrue(result.Warnings.Any(warning => warning.Contains(unavailable.Target, StringComparison.Ordinal)));
            Assert.IsTrue(result.Warnings.Any(warning => warning.Contains("retained", StringComparison.Ordinal)));
            var persisted = JsonSerializer.Deserialize<CleanupJournalRecord>(File.ReadAllText(journal.Path))!;
            Assert.AreEqual(unavailable.Key, persisted.Grants.Single().Key);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    [TestCategory("WindowsIntegration")]
    public void RecoveryDeletesAJournalWhoseProfileWasNeverCreated()
    {
        var directory = Directory.CreateTempSubdirectory("Shackles-recovery-uncreated-").FullName;
        try
        {
            var journal = CleanupJournal.Create(directory, AclGrantManagerTests.NewUnregisteredIdentity(), "Never created");
            MakeStale(journal.Path);

            using var manager = new AppContainerManager(directory, new NoPolicyConfigurator());

            Assert.AreEqual(1, manager.RecoveryResult.RecoveredSessionCount, string.Join(Environment.NewLine, manager.RecoveryResult.Warnings));
            Assert.IsEmpty(manager.RecoveryResult.Warnings);
            Assert.IsEmpty(Directory.EnumerateFiles(directory));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static void MakeStale(string path)
    {
        var record = JsonSerializer.Deserialize<CleanupJournalRecord>(File.ReadAllText(path))!;
        File.WriteAllText(path, JsonSerializer.Serialize(record with { OwnerProcessId = 0, OwnerCreationTimeFileTimeUtc = 0 }));
    }

    private sealed class NoPolicyConfigurator : IBrokeredFileSystemConfigurator
    {
        public BrokeredFileSystemSupport Support { get; } = new(BrokeredFileSystemAvailability.Available,
            "Fake policy backend", new Version(10, 0), null, null, false, []);
        public void AddPolicy(string appContainerName, TrackedAclGrant grant) =>
            throw new AssertFailedException("Recovery must not add Brokered File System policy.");
        public string? TryClearPolicy(string appContainerName) =>
            throw new AssertFailedException("These journals have no Brokered File System policy to clear.");
    }
}
