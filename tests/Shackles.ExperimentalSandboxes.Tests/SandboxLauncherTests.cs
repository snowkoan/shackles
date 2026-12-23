using Shackles.ExperimentalSandboxes.Internal;
using Shackles.ExperimentalSandboxes.Interop;
using Shackles.Internal;

namespace Shackles.ExperimentalSandboxes.Tests;

[TestClass]
public sealed class SandboxLauncherTests
{
    private static readonly string Command =
        Path.Combine(Environment.SystemDirectory, "cmd.exe");

    [TestMethod]
    public void RejectedMinimalEnvironmentFailsClosedWithoutInheritedFallback()
    {
        var api = new FakeSandboxApi { CreateResult = _ => (false, default, 50) };

        var exception = Assert.ThrowsExactly<ExperimentalSandboxException>(() => Launch(
            new ExperimentalSandboxOptions
            {
                DisplayName = "Minimal",
                UseAppContainer = false,
                UseMinimalEnvironment = true
            },
            Support(0x7),
            api));

        Assert.AreEqual(ExperimentalSandboxOperation.CreateProcess, exception.Operation);
        Assert.AreEqual(50, exception.NativeErrorCode);
        StringAssert.Contains(exception.Message, "Turn off the minimal environment");
        var call = api.CreateCalls.Single();
        Assert.AreNotEqual((nint)0, call.Environment);
        Assert.AreEqual(ProcessCreationFlags.UnicodeEnvironment, call.CreationFlags);
    }

    [TestMethod]
    public void UnsupportedErrorWithoutMinimalEnvironmentIsReportedAsCreateFailure()
    {
        var api = new FakeSandboxApi { CreateResult = _ => (false, default, 50) };

        var exception = Assert.ThrowsExactly<ExperimentalSandboxException>(() => Launch(
            new ExperimentalSandboxOptions { DisplayName = "Inherited", UseAppContainer = false },
            Support(0x7),
            api));

        Assert.AreEqual(50, exception.NativeErrorCode);
        Assert.IsFalse(exception.Message.Contains("minimal environment", StringComparison.Ordinal));
        var call = api.CreateCalls.Single();
        Assert.AreEqual((nint)0, call.Environment);
        Assert.AreEqual(ProcessCreationFlags.None, call.CreationFlags);
    }

    [TestMethod]
    public void DenyRulesAreRejectedWhenWindowsDoesNotAdvertiseThem()
    {
        var api = new FakeSandboxApi();

        var exception = Assert.ThrowsExactly<ExperimentalSandboxException>(() => Launch(
            DenyPolicy(),
            Support(0x5),
            api));

        Assert.AreEqual(ExperimentalSandboxOperation.ValidatePolicy, exception.Operation);
        StringAssert.Contains(exception.Message, "deny");
        Assert.IsEmpty(api.CreateCalls);
    }

    [TestMethod]
    [DataRow(0x3UL)]
    [DataRow(null)]
    public void DenyRulesReachWindowsWhenAdvertisedOrNotQueryable(ulong? capabilities)
    {
        var api = new FakeSandboxApi();

        var exception = Assert.ThrowsExactly<ExperimentalSandboxException>(() => Launch(
            DenyPolicy(),
            Support(capabilities),
            api));

        Assert.AreEqual(ExperimentalSandboxOperation.CreateProcess, exception.Operation);
        Assert.HasCount(1, api.CreateCalls);
    }

    [TestMethod]
    public void ProxyModeIsRejectedWhenWindowsDoesNotAdvertiseIt()
    {
        var api = new FakeSandboxApi();

        var exception = Assert.ThrowsExactly<ExperimentalSandboxException>(() => Launch(
            ProxyPolicy(),
            Support(0x3),
            api));

        Assert.AreEqual(ExperimentalSandboxOperation.ValidatePolicy, exception.Operation);
        StringAssert.Contains(exception.Message, "proxy");
        Assert.IsEmpty(api.CreateCalls);
    }

    [TestMethod]
    [DataRow(0x5UL)]
    [DataRow(null)]
    public void ProxyModeReachesWindowsWhenAdvertisedOrNotQueryable(ulong? capabilities)
    {
        var api = new FakeSandboxApi();

        Assert.ThrowsExactly<ExperimentalSandboxException>(() => Launch(
            ProxyPolicy(),
            Support(capabilities),
            api));

        Assert.HasCount(1, api.CreateCalls);
    }

    [TestMethod]
    [DataRow(".bat")]
    [DataRow(".cmd")]
    [DataRow(".CMD")]
    public void BatchScriptsAreRejectedBeforeProbing(string extension)
    {
        var directory = Directory.CreateTempSubdirectory("Shackles.Sbox.Script.").FullName;
        try
        {
            var script = Path.Combine(directory, "script" + extension);
            File.WriteAllText(script, "@exit /b 0");
            var probes = 0;

            var exception = Assert.ThrowsExactly<ArgumentException>(() => SandboxLauncher.Launch(
                Identity(),
                new ExperimentalSandboxOptions { DisplayName = "Script", UseAppContainer = false },
                new ExperimentalSandboxLaunchOptions(script) { WorkingDirectory = directory },
                [],
                () => { probes++; return Support(0x7); },
                new FakeSandboxApi().Load));

            StringAssert.Contains(exception.Message, "cmd.exe");
            Assert.AreEqual(0, probes);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void CommandLineUsesTheSharedQuotingRules()
    {
        var api = new FakeSandboxApi();

        Assert.ThrowsExactly<ExperimentalSandboxException>(() => Launch(
            new ExperimentalSandboxOptions { DisplayName = "Quoting", UseAppContainer = false },
            Support(0x7),
            api,
            "/d /c \"echo a b\""));

        Assert.AreEqual(
            WindowsArgumentQuoting.BuildCommandLine(Command, "/d /c \"echo a b\""),
            api.CreateCalls.Single().CommandLine);
        Assert.AreEqual($"\"{Command}\" /d /c \"echo a b\"", api.CreateCalls.Single().CommandLine);
    }

    [TestMethod]
    public void OverlongCommandLineIsRejectedBeforeProbing()
    {
        var probes = 0;

        Assert.ThrowsExactly<ArgumentException>(() => SandboxLauncher.Launch(
            Identity(),
            new ExperimentalSandboxOptions { DisplayName = "Long", UseAppContainer = false },
            new ExperimentalSandboxLaunchOptions(Command)
            {
                Arguments = new string('a', WindowsArgumentQuoting.MaximumCommandLineLength),
                WorkingDirectory = Environment.SystemDirectory
            },
            [],
            () => { probes++; return Support(0x7); },
            new FakeSandboxApi().Load));

        Assert.AreEqual(0, probes);
    }

    [TestMethod]
    public void SuccessfulCreateReturnsATrackedRunningProcess()
    {
        var running = TestProcesses.StartRunning();
        try
        {
            var api = new FakeSandboxApi
            {
                CreateResult = _ => (true, new NativeProcessInformation
                {
                    Process = TestProcesses.OpenHandle(running),
                    ProcessId = (uint)running.Id
                }, 0)
            };

            using var tracked = Launch(
                new ExperimentalSandboxOptions { DisplayName = "Success", UseAppContainer = false },
                Support(0x7),
                api);

            Assert.AreEqual(running.Id, tracked.ProcessId);
            Assert.AreNotEqual(0, tracked.Result.CreationTimeFileTimeUtc);
            Assert.IsFalse(tracked.HasExited);
            Assert.IsTrue(api.Disposed);
        }
        finally
        {
            TestProcesses.Stop(running);
        }
    }

    private static TrackedSandboxProcess Launch(
        ExperimentalSandboxOptions options,
        ExperimentalSandboxSupport support,
        FakeSandboxApi api,
        string arguments = "/d /c exit 0") =>
        SandboxLauncher.Launch(
            Identity(),
            options,
            new ExperimentalSandboxLaunchOptions(Command)
            {
                Arguments = arguments,
                WorkingDirectory = Environment.SystemDirectory
            },
            [],
            () => support,
            api.Load);

    private static ExperimentalSandboxOptions DenyPolicy() => new()
    {
        DisplayName = "Deny",
        FileSystemRules =
        [
            new(Path.Combine(Path.GetTempPath(), "Shackles.Denied"), ExperimentalSandboxFileAccess.Deny)
        ]
    };

    private static ExperimentalSandboxOptions ProxyPolicy() => new()
    {
        DisplayName = "Proxy",
        NetworkMode = ExperimentalSandboxNetworkMode.Proxy,
        ProxyUrl = "http://127.0.0.1:8080"
    };

    private static SandboxIdentity Identity() => new("Shackles.Experimental.Test", null);

    internal static ExperimentalSandboxSupport Support(ulong? capabilities) => new(
        ExperimentalSandboxAvailability.Available,
        "Fake support",
        new Version(10, 0),
        null,
        true,
        capabilities.HasValue,
        capabilities,
        null,
        []);
}
