using System.ComponentModel;
using System.Runtime.InteropServices;
using Shackles.Wesp.Internal;
using Shackles.Wesp.Interop;

namespace Shackles.Wesp.Tests;

[TestClass]
public sealed class WespLaunchTokenTests
{
    private const string UserSid = "S-1-5-21-1000000000-2000000000-3000000000-1001";
    private const string OtherAdministratorSid = "S-1-5-21-1000000000-2000000000-3000000000-1002";
    private static readonly WespTokenIdentity ElevatedUser = new(UserSid, IsElevated: true);

    [TestMethod]
    public void NonElevatedShacklesKeepsItsOwnTokenWithoutInspectingTheShell()
    {
        var mode = WespLaunchTokenSelector.Choose(
            launchElevated: false,
            new WespTokenIdentity(UserSid, IsElevated: false),
            () => throw new AssertFailedException("The shell must not be inspected."));

        Assert.AreEqual(WespLaunchTokenMode.CurrentToken, mode);
    }

    [TestMethod]
    public void ExplicitElevatedLaunchUsesShacklesTokenWithoutInspectingTheShell()
    {
        var mode = WespLaunchTokenSelector.Choose(
            launchElevated: true,
            ElevatedUser,
            () => throw new AssertFailedException("The shell must not be inspected."));

        Assert.AreEqual(WespLaunchTokenMode.ElevatedToken, mode);
    }

    [TestMethod]
    public void ElevatedShacklesUsesTheSameUsersStandardShellToken()
    {
        var mode = WespLaunchTokenSelector.Choose(
            launchElevated: false,
            ElevatedUser,
            () => new WespShellObservation(4321, new WespTokenIdentity(UserSid.ToLowerInvariant(), IsElevated: false)));

        Assert.AreEqual(WespLaunchTokenMode.DesktopUserToken, mode);
    }

    [TestMethod]
    public void MissingShellFailsAndPointsToTheElevatedOption()
    {
        var exception = Assert.ThrowsExactly<WespException>(() => WespLaunchTokenSelector.Choose(
            launchElevated: false,
            ElevatedUser,
            () => WespShellObservation.NotFound));

        Assert.AreEqual(WespOperation.SelectLaunchToken, exception.Operation);
        StringAssert.Contains(exception.Message, "Explorer");
        StringAssert.Contains(exception.Message, WespLaunchTokenSelector.ElevatedOptionName);
    }

    [TestMethod]
    public void ShellOwnedByAnotherUserFailsInsteadOfLaunchingAsThatUser()
    {
        var exception = Assert.ThrowsExactly<WespException>(() => WespLaunchTokenSelector.Choose(
            launchElevated: false,
            ElevatedUser,
            () => new WespShellObservation(4321, new WespTokenIdentity(OtherAdministratorSid, IsElevated: false))));

        Assert.AreEqual(WespOperation.SelectLaunchToken, exception.Operation);
        StringAssert.Contains(exception.Message, OtherAdministratorSid);
        StringAssert.Contains(exception.Message, UserSid);
        StringAssert.Contains(exception.Message, WespLaunchTokenSelector.ElevatedOptionName);
    }

    [TestMethod]
    public void ElevatedShellFailsBecauseNoStandardTokenExists()
    {
        var exception = Assert.ThrowsExactly<WespException>(() => WespLaunchTokenSelector.Choose(
            launchElevated: false,
            ElevatedUser,
            () => new WespShellObservation(4321, new WespTokenIdentity(UserSid, IsElevated: true))));

        StringAssert.Contains(exception.Message, "User Account Control");
        StringAssert.Contains(exception.Message, WespLaunchTokenSelector.ElevatedOptionName);
    }

    [TestMethod]
    public void UnreadableShellTokenFailsWithTheReason()
    {
        var exception = Assert.ThrowsExactly<WespException>(() => WespLaunchTokenSelector.Choose(
            launchElevated: false,
            ElevatedUser,
            () => new WespShellObservation(4321, Token: null, "Access is denied.")));

        StringAssert.Contains(exception.Message, "PID 4321");
        StringAssert.Contains(exception.Message, "Access is denied.");
        StringAssert.Contains(exception.Message, WespLaunchTokenSelector.ElevatedOptionName);
    }

    [TestMethod]
    public void HiveWarningIsOmittedWhenTheDesktopBelongsToShacklesUser()
    {
        Assert.IsNull(WespLaunchTokenSelector.DescribeCurrentUserHiveMismatch(
            UserSid,
            new WespShellObservation(4321, new WespTokenIdentity(UserSid, IsElevated: false))));
    }

    [TestMethod]
    public void HiveWarningNamesBothAccountsWhenElevatedAsAnotherUser()
    {
        var warning = WespLaunchTokenSelector.DescribeCurrentUserHiveMismatch(
            OtherAdministratorSid,
            new WespShellObservation(4321, new WespTokenIdentity(UserSid, IsElevated: false)));

        Assert.IsNotNull(warning);
        StringAssert.Contains(warning, OtherAdministratorSid);
        StringAssert.Contains(warning, $@"HKU\{UserSid}");
    }

    [TestMethod]
    public void HiveWarningExplainsWhenTheDesktopUserIsUnknown()
    {
        var warning = WespLaunchTokenSelector.DescribeCurrentUserHiveMismatch(
            UserSid,
            WespShellObservation.NotFound);

        Assert.IsNotNull(warning);
        StringAssert.Contains(warning, "could not confirm");
    }

    [TestMethod]
    public void TokenModeDescriptionsExplainTheElevatedRisk()
    {
        StringAssert.Contains(
            WespLaunchTokenSelector.DescribeTokenMode(WespLaunchTokenMode.DesktopUserToken, 4321),
            "PID 4321");
        var elevated = WespLaunchTokenSelector.DescribeTokenMode(WespLaunchTokenMode.ElevatedToken, 0);
        StringAssert.Contains(elevated, "administrator");
        StringAssert.Contains(elevated, "end Shackles");
    }

    [TestMethod]
    public void CommandLineUsesSharedQuotingAndRejectsInvalidArguments()
    {
        Assert.AreEqual(
            @"""C:\Tools\app.exe"" --flag ""quoted value""",
            WespProcessLauncher.BuildCommandLine(@"C:\Tools\app.exe", @"--flag ""quoted value"""));
        Assert.AreEqual(
            @"""C:\Tools\app.exe""",
            WespProcessLauncher.BuildCommandLine(@"C:\Tools\app.exe", "   "));

        var nul = Assert.ThrowsExactly<WespException>(() =>
            WespProcessLauncher.BuildCommandLine(@"C:\Tools\app.exe", "a\0b"));
        Assert.AreEqual(WespOperation.ValidatePolicy, nul.Operation);

        var tooLong = Assert.ThrowsExactly<WespException>(() =>
            WespProcessLauncher.BuildCommandLine(@"C:\Tools\app.exe", new string('a', 32_766)));
        Assert.AreEqual(WespOperation.ValidatePolicy, tooLong.Operation);
        StringAssert.Contains(tooLong.Message, "too long");
    }

    [TestMethod]
    public void ConfirmedTerminationOfUnstartedProcessNeedsNoReport()
    {
        var process = new FakeProcessHandle { WaitResult = new(0) };

        Assert.IsNull(WespProcessLauncher.TerminateUnstartedProcess(process, 42, waitMilliseconds: 0));
        Assert.AreEqual(1, process.TerminationRequests);
    }

    [TestMethod]
    public void FailedTerminationOfUnstartedProcessIsReported()
    {
        var process = new FakeProcessHandle { TerminationError = 5 };

        var failure = WespProcessLauncher.TerminateUnstartedProcess(process, 42, waitMilliseconds: 0);

        Assert.IsNotNull(failure);
        StringAssert.Contains(failure, "PID 42");
        StringAssert.Contains(failure, new Win32Exception(5).Message);
        StringAssert.Contains(failure, "Task Manager");
    }

    [TestMethod]
    public void FailedTerminationIsIgnoredWhenTheProcessAlreadyExited()
    {
        var process = new FakeProcessHandle { TerminationError = 5, WaitResult = new(0) };

        Assert.IsNull(WespProcessLauncher.TerminateUnstartedProcess(process, 42, waitMilliseconds: 0));
    }

    [TestMethod]
    public void UnconfirmedExitOfUnstartedProcessIsReported()
    {
        var timedOut = new FakeProcessHandle();
        var waitFailed = new FakeProcessHandle { WaitResult = new(uint.MaxValue, 6) };

        StringAssert.Contains(
            WespProcessLauncher.TerminateUnstartedProcess(timedOut, 42, waitMilliseconds: 0)!,
            "had not exited");
        StringAssert.Contains(
            WespProcessLauncher.TerminateUnstartedProcess(waitFailed, 42, waitMilliseconds: 0)!,
            new Win32Exception(6).Message);
    }

    [TestMethod]
    public void CleanupFailureIsAddedToTheOriginalLaunchError()
    {
        var original = new WespException(
            WespOperation.TagProcess,
            "WESP could not tag the suspended process.",
            unchecked((int)0x80070005));

        var combined = WespProcessLauncher.WithCleanupFailure(
            original,
            "Shackles also could not end the suspended process (PID 42).");

        Assert.AreEqual(WespOperation.TagProcess, combined.Operation);
        Assert.AreEqual(original.NativeHResult, combined.NativeHResult);
        Assert.AreSame(original, combined.InnerException);
        StringAssert.StartsWith(combined.Message, "TagProcess failed (0x80070005): WESP could not tag");
        StringAssert.Contains(combined.Message, "PID 42");
        Assert.AreEqual(1, CountOccurrences(combined.Message, "TagProcess failed"));
    }

    [TestMethod]
    public void Win32HResultsAreDescribedWithoutThreadErrorInfo()
    {
        var exception = WespException.FromHResult(
            WespOperation.CreateRule,
            unchecked((int)0x80070005),
            "WESP could not create the rule.");

        StringAssert.Contains(exception.Message, new Win32Exception(5).Message);
        StringAssert.StartsWith(exception.Detail, "WESP could not create the rule.");
        Assert.AreEqual(
            Marshal.GetExceptionForHR(unchecked((int)0x8000FFFF), (nint)(-1))?.Message,
            WespException.DescribeHResult(unchecked((int)0x8000FFFF)));
    }

    // When the test host is elevated this proves the root loses the administrator
    // token; otherwise it still exercises reparenting under the desktop shell.
    [TestMethod]
    [TestCategory("WindowsIntegration")]
    public void DesktopShellParentGivesTheChildTheShellsStandardToken()
    {
        var current = WespProcessTokenReader.ReadCurrentProcess();
        using var shell = WespDesktopShell.Open(ProcessAccessRights.CreateProcess);
        if (shell.Process is null ||
            shell.Observation.Token is not { } shellToken ||
            shellToken.IsElevated ||
            !string.Equals(shellToken.UserSid, current.UserSid, StringComparison.OrdinalIgnoreCase))
        {
            Assert.Inconclusive("No standard desktop shell owned by the test user is available.");
        }

        var executable = Path.Combine(Environment.SystemDirectory, "rundll32.exe");
        var created = WespSuspendedProcessFactory.Create(
            executable,
            WespProcessLauncher.BuildCommandLine(executable, string.Empty),
            Environment.SystemDirectory,
            shell.Process);
        using var process = created.Process;
        using var thread = created.Thread;
        try
        {
            var childToken = WespProcessTokenReader.Read(process);

            Assert.IsFalse(childToken.IsElevated);
            Assert.AreEqual(current.UserSid, childToken.UserSid, ignoreCase: true);
            Assert.AreEqual(shell.Observation.ProcessId, GetParentProcessId(process));
        }
        finally
        {
            Assert.IsNull(WespProcessLauncher.TerminateUnstartedProcess(
                new WespNativeProcessHandle(process),
                created.ProcessId));
        }
    }

    private static int GetParentProcessId(SafeProcessHandle process)
    {
        var information = default(ProcessBasicInformation);
        var status = NtQueryInformationProcess(
            process,
            processInformationClass: 0,
            ref information,
            Marshal.SizeOf<ProcessBasicInformation>(),
            out _);
        Assert.AreEqual(0, status, $"NtQueryInformationProcess failed with 0x{status:X8}.");
        return checked((int)information.InheritedFromUniqueProcessId);
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(
        SafeProcessHandle process,
        int processInformationClass,
        ref ProcessBasicInformation processInformation,
        int processInformationLength,
        out int returnLength);

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessBasicInformation
    {
        internal nint ExitStatus;
        internal nint PebBaseAddress;
        internal nint AffinityMask;
        internal nint BasePriority;
        internal nint UniqueProcessId;
        internal nint InheritedFromUniqueProcessId;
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

    private sealed class FakeProcessHandle : IWespTrackedProcessHandle
    {
        public bool IsUsable => true;
        internal WespProcessWaitResult WaitResult { get; set; } = new(258);
        internal int? TerminationError { get; init; }
        internal int TerminationRequests { get; private set; }
        public WespProcessWaitResult Wait(uint milliseconds) => WaitResult;

        public int? RequestTermination()
        {
            TerminationRequests++;
            return TerminationError;
        }

        public void Dispose()
        {
        }
    }
}
