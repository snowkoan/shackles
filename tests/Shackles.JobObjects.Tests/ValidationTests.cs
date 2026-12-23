namespace Shackles.JobObjects.Tests;

using System.Diagnostics;
using Shackles.JobObjects.Internal;
using Shackles.JobObjects.Interop;

[TestClass]
public sealed class ValidationTests
{
    [TestMethod]
    public void InvalidJobNamesAreRejectedBeforeNativeCall()
    {
        Assert.Throws<ArgumentNullException>(() => JobObject.Open(null!));
        Assert.Throws<ArgumentException>(() => JobObject.Create(string.Empty));
        Assert.Throws<ArgumentException>(() => JobObject.Create("   "));
        Assert.Throws<ArgumentException>(() => JobObject.Create("folder\\job"));
        Assert.Throws<ArgumentException>(() => JobObject.Create("Global\\"));
        Assert.Throws<ArgumentException>(() => JobObject.Create("Local\\folder\\job"));
        Assert.Throws<ArgumentException>(() => JobObject.Create(new string('a', 261)));
    }

    [TestMethod]
    [DataRow("Global\\")]
    [DataRow("Local\\")]
    [DataRow("Local\\\\X")]
    [DataRow("Global\\\\X")]
    public void NamespacePrefixesAreSlicedByTheirOwnLength(string name)
    {
        Assert.ThrowsExactly<ArgumentException>(() => JobValidation.ValidateName(name, "name"));
    }

    [TestMethod]
    [DataRow("Global\\X")]
    [DataRow("Local\\X")]
    public void SingleCharacterNamesAfterANamespacePrefixAreValid(string name)
    {
        JobValidation.ValidateName(name, "name");
    }

    [TestMethod]
    [TestCategory("WindowsIntegration")]
    public void CpuModesRequireTheirPayloads()
    {
        using var job = JobObject.Create();

        Assert.Throws<ArgumentOutOfRangeException>(() => job.SetCpuRateControl(new JobCpuRateControl
        {
            Mode = JobCpuRateMode.Rate
        }));
        Assert.Throws<ArgumentOutOfRangeException>(() => job.SetCpuRateControl(new JobCpuRateControl
        {
            Mode = JobCpuRateMode.HardCap
        }));
        Assert.Throws<ArgumentOutOfRangeException>(() => job.SetCpuRateControl(new JobCpuRateControl
        {
            Mode = JobCpuRateMode.WeightBased
        }));
        Assert.Throws<ArgumentOutOfRangeException>(() => job.SetCpuRateControl(new JobCpuRateControl
        {
            Mode = JobCpuRateMode.MinimumMaximum
        }));
    }

    [TestMethod]
    [TestCategory("WindowsIntegration")]
    public void StaleProcessIdentityIsRefusedWithoutAssigning()
    {
        using var job = JobObject.Create();
        var current = job.CaptureProcessIdentity(Environment.ProcessId);
        var stale = current with { CreationTimeFileTimeUtc = current.CreationTimeFileTimeUtc + 1 };

        var result = job.AssignProcess(stale);

        Assert.IsFalse(result.Succeeded);
        Assert.IsNotNull(result.Error);
        Assert.AreEqual(JobOperation.AssignProcess, result.Error.Operation);
    }

    [TestMethod]
    public void EmbeddedNullProcessArgumentIsRejected()
    {
        Assert.Throws<ArgumentException>(() => WindowsCommandLine.Build(
            "program.exe",
            new ProcessLaunchOptions("program.exe") { Arguments = ["before\0after"] }));
        Assert.Throws<ArgumentException>(() => WindowsCommandLine.Build(
            "program.exe",
            new ProcessLaunchOptions("program.exe") { ArgumentText = "before\0after" }));
        Assert.Throws<ArgumentNullException>(() => WindowsCommandLine.Build(
            "program.exe",
            new ProcessLaunchOptions("program.exe") { Arguments = null! }));
    }

    [TestMethod]
    public void ArgumentTextIsAppendedUnchanged()
    {
        const string text = "/flag  \"quoted value\" trailing\\\\ C:\\path\\";

        var commandLine = WindowsCommandLine.Build(
            "C:\\Tools\\program.exe",
            new ProcessLaunchOptions("program.exe") { ArgumentText = text });

        Assert.AreEqual("\"C:\\Tools\\program.exe\" " + text, commandLine);
    }

    [TestMethod]
    public void ArgumentListIsQuotedPerArgument()
    {
        var commandLine = WindowsCommandLine.Build(
            "C:\\Tools\\program.exe",
            new ProcessLaunchOptions("program.exe") { Arguments = ["a b", "c\"d"] });

        Assert.AreEqual("\"C:\\Tools\\program.exe\" \"a b\" \"c\\\"d\"", commandLine);
    }

    [TestMethod]
    public void ArgumentTextAndArgumentListCannotBeCombined()
    {
        Assert.ThrowsExactly<ArgumentException>(() => WindowsCommandLine.Build(
            "program.exe",
            new ProcessLaunchOptions("program.exe") { Arguments = ["a"], ArgumentText = "b" }));
    }

    [TestMethod]
    public void OverlongArgumentTextIsRejected()
    {
        Assert.ThrowsExactly<ArgumentException>(() => WindowsCommandLine.Build(
            "program.exe",
            new ProcessLaunchOptions("program.exe") { ArgumentText = new string('a', 32_767) }));
    }

    [TestMethod]
    [DataRow("C:\\scripts\\run.bat", true)]
    [DataRow("C:\\scripts\\RUN.CMD", true)]
    [DataRow("C:\\scripts\\run.exe", false)]
    [DataRow("C:\\scripts\\run.bat.exe", false)]
    [DataRow("C:\\scripts\\run", false)]
    public void BatchScriptsAreDetectedByExtension(string path, bool expected)
    {
        Assert.AreEqual(expected, WindowsCommandLine.IsBatchScript(path));
    }

    [TestMethod]
    [TestCategory("WindowsIntegration")]
    public void LaunchProcessRejectsBatchScriptsBeforeCreatingAProcess()
    {
        var script = Path.Combine(Path.GetTempPath(), $"shackles-{Guid.NewGuid():N}.cmd");
        File.WriteAllText(script, "@exit /b 0");
        try
        {
            using var job = JobObject.Create();

            var exception = Assert.ThrowsExactly<ArgumentException>(() => job.LaunchProcess(new ProcessLaunchOptions(script)));

            StringAssert.Contains(exception.Message, "cmd.exe");
            Assert.AreEqual(0, job.GetProcessIds().Count);
        }
        finally
        {
            File.Delete(script);
        }
    }

    [TestMethod]
    public void EndOfJobActionOrderingNeverExposesAnUnrequestedTermination()
    {
        // PostNotification first: a new hard limit is then never armed with the old Terminate action.
        Assert.IsTrue(JobObject.AppliesEndOfJobActionBeforeExtendedLimits(JobEndOfJobAction.PostNotification));

        // Terminate last: a relaxed limit is installed before the action can kill on the old limit.
        Assert.IsFalse(JobObject.AppliesEndOfJobActionBeforeExtendedLimits(JobEndOfJobAction.TerminateProcesses));
    }

    [TestMethod]
    [TestCategory("WindowsIntegration")]
    public void AssignProcessesValidatesTheWholeBatchBeforeAssigning()
    {
        using var job = JobObject.Create();
        using var child = Process.Start(new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "ping.exe"),
            Arguments = "-n 30 127.0.0.1",
            UseShellExecute = false,
            CreateNoWindow = true
        }) ?? throw new InvalidOperationException("Could not start test child process.");
        try
        {
            var valid = job.CaptureProcessIdentity(child.Id);

            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => job.AssignProcesses([valid, new ProcessIdentity(child.Id, 0)]));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => job.AssignProcesses([child.Id, -1]));

            Assert.AreEqual(0, job.GetProcessIds().Count);
        }
        finally
        {
            child.Kill(entireProcessTree: true);
            child.WaitForExit(5_000);
        }
    }

    [TestMethod]
    [TestCategory("WindowsIntegration")]
    public void PerProcessorCpuCapsAreSurfacedButCannotBeRequested()
    {
        var native = new NativeCpuRateControlInformation
        {
            ControlFlags = NativeCpuRateFlags.Enable | NativeCpuRateFlags.PerProcessorCaps
        };
        var projected = JobObject.FromNative(native);
        Assert.IsTrue(projected.UsesUnsupportedPerProcessorCaps);

        using var job = JobObject.Create();
        Assert.Throws<UnsupportedJobFeatureException>(() => job.SetCpuRateControl(new JobCpuRateControl
        {
            UsesUnsupportedPerProcessorCaps = true
        }));
    }
}
