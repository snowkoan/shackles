using Shackles.ExperimentalSandboxes.Internal;

namespace Shackles.ExperimentalSandboxes.Tests;

[TestClass]
public sealed class ExperimentalSandboxLaunchTests
{
    [TestMethod]
    public void AutomaticGrantsApplyOnlyToTheirOwnLaunch()
    {
        var root = Directory.CreateTempSubdirectory("Shackles.Sbox.Launch.").FullName;
        var exited = TestProcesses.StartExited();
        try
        {
            var user = CreateDirectory(root, "user");
            var firstTarget = CreateDirectory(root, "first-target");
            var firstWork = CreateDirectory(root, "first-work");
            var secondTarget = CreateDirectory(root, "second-target");
            var secondWork = CreateDirectory(root, "second-work");
            var launched = new List<ExperimentalSandboxOptions>();
            using var sandbox = new ExperimentalSandbox(
                new SandboxIdentity("Shackles.Experimental.Test", "S-1-15-2-1"),
                SandboxPolicyNormalizer.Normalize(new ExperimentalSandboxOptions
                {
                    DisplayName = "Per launch",
                    FileSystemRules = [new(user, ExperimentalSandboxFileAccess.ReadOnly)]
                }),
                deleteProfile: () => null,
                launcher: (_, options, _, _) =>
                {
                    launched.Add(options);
                    return TestProcesses.Track(exited);
                });

            _ = sandbox.Launch(new ExperimentalSandboxLaunchOptions(
                Path.Combine(firstTarget, "first.exe"))
            {
                WorkingDirectory = firstWork
            });
            Directory.Delete(firstWork);
            _ = sandbox.Launch(new ExperimentalSandboxLaunchOptions(
                Path.Combine(secondTarget, "second.exe"))
            {
                WorkingDirectory = secondWork
            });

            Assert.HasCount(2, launched);
            CollectionAssert.AreEquivalent(
                new[] { user, firstTarget, firstWork },
                launched[0].FileSystemRules.Select(rule => rule.Path).ToArray());
            CollectionAssert.AreEquivalent(
                new[] { user, secondTarget, secondWork },
                launched[1].FileSystemRules.Select(rule => rule.Path).ToArray());
            Assert.AreEqual(
                ExperimentalSandboxFileAccess.ReadWrite,
                launched[1].FileSystemRules.Single(rule => rule.Path == secondWork).Access);
            var policy = sandbox.GetSnapshot().Options.FileSystemRules.Single();
            Assert.AreEqual(user, policy.Path);
            Assert.AreEqual(ExperimentalSandboxFileAccess.ReadOnly, policy.Access);
        }
        finally
        {
            TestProcesses.Stop(exited);
            Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public void UserDenyIsNotWeakenedByAutomaticTargetAccess()
    {
        var root = Directory.CreateTempSubdirectory("Shackles.Sbox.Deny.").FullName;
        var exited = TestProcesses.StartExited();
        try
        {
            var target = CreateDirectory(root, "target");
            ExperimentalSandboxOptions? launched = null;
            using var sandbox = new ExperimentalSandbox(
                new SandboxIdentity("Shackles.Experimental.Test", "S-1-15-2-1"),
                SandboxPolicyNormalizer.Normalize(new ExperimentalSandboxOptions
                {
                    DisplayName = "Deny wins",
                    FileSystemRules = [new(target, ExperimentalSandboxFileAccess.Deny)]
                }),
                deleteProfile: () => null,
                launcher: (_, options, _, _) =>
                {
                    launched = options;
                    return TestProcesses.Track(exited);
                });

            _ = sandbox.Launch(new ExperimentalSandboxLaunchOptions(
                Path.Combine(target, "app.exe"))
            {
                WorkingDirectory = target
            });

            var rule = launched!.FileSystemRules.Single();
            Assert.AreEqual(target, rule.Path);
            Assert.AreEqual(ExperimentalSandboxFileAccess.Deny, rule.Access);
        }
        finally
        {
            TestProcesses.Stop(exited);
            Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public void LaunchOfAnAlreadyExitedProcessSucceedsWhileSnapshotsRun()
    {
        var exited = TestProcesses.StartExited();
        var changes = 0;
        try
        {
            using var sandbox = new ExperimentalSandbox(
                new SandboxIdentity("Shackles.Experimental.Test", null),
                new ExperimentalSandboxOptions { DisplayName = "Race", UseAppContainer = false },
                launcher: (_, _, _, _) => TestProcesses.Track(exited));
            sandbox.Changed += (_, _) => Interlocked.Increment(ref changes);
            using var stop = new CancellationTokenSource();
            var snapshots = Task.Run(() =>
            {
                while (!stop.IsCancellationRequested)
                {
                    _ = sandbox.GetSnapshot();
                }
            });

            try
            {
                for (var attempt = 0; attempt < 1000; attempt++)
                {
                    var result = sandbox.Launch(
                        new ExperimentalSandboxLaunchOptions("not-launched.exe"));
                    Assert.AreEqual(exited.Id, result.ProcessId);
                }
            }
            finally
            {
                stop.Cancel();
                snapshots.Wait(TimeSpan.FromSeconds(10));
            }

            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            while (sandbox.GetSnapshot().ProcessIds.Count > 0 && DateTime.UtcNow < deadline)
            {
                Thread.Sleep(10);
            }

            Assert.IsEmpty(sandbox.GetSnapshot().ProcessIds);
            Assert.IsGreaterThanOrEqualTo(1000, Volatile.Read(ref changes));
            Assert.IsFalse(sandbox.IsClosed);
        }
        finally
        {
            TestProcesses.Stop(exited);
        }
    }

    private static string CreateDirectory(string root, string name) =>
        Directory.CreateDirectory(Path.Combine(root, name)).FullName;
}
