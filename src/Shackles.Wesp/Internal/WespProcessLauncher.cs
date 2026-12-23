using System.ComponentModel;
using System.Runtime.InteropServices;
using Shackles.Internal;
using Shackles.Wesp.Interop;

namespace Shackles.Wesp.Internal;

internal static class WespProcessLauncher
{
    private const uint ResumeFailed = uint.MaxValue;
    private const uint WaitObject0 = 0;
    private const uint WaitTimeout = 258;
    private const uint UnstartedProcessExitWaitMilliseconds = 2_000;

    internal static TrackedWespProcess Launch(
        nint client,
        ulong policyId,
        string rootExecutablePath,
        WespLaunchOptions options,
        out WespLaunchResult result)
    {
        ArgumentNullException.ThrowIfNull(options);
        var executablePath = WespPolicyNormalizer.NormalizeRootExecutable(options.FileName);
        if (!string.Equals(executablePath, rootExecutablePath, StringComparison.OrdinalIgnoreCase))
        {
            throw new WespException(
                WespOperation.ValidatePolicy,
                "An active WESP policy can launch only the executable it was created for. Close it before choosing another executable.");
        }

        var commandLineText = BuildCommandLine(executablePath, options.Arguments);
        var workingDirectory = WespPolicyNormalizer.NormalizeWorkingDirectory(
            options.WorkingDirectory,
            executablePath);

        WespDesktopShell? shell = null;
        try
        {
            var tokenMode = WespLaunchTokenSelector.Choose(
                options.LaunchElevated,
                WespProcessTokenReader.ReadCurrentProcess(),
                () => (shell = WespDesktopShell.Open(ProcessAccessRights.CreateProcess)).Observation);
            var parentProcess = tokenMode == WespLaunchTokenMode.DesktopUserToken
                ? shell?.Process ?? throw new InvalidOperationException("The desktop shell handle is not open.")
                : null;
            var created = WespSuspendedProcessFactory.Create(
                executablePath,
                commandLineText,
                workingDirectory,
                parentProcess);
            return TagAndResume(
                client,
                policyId,
                created,
                tokenMode,
                shell?.Observation.ProcessId ?? 0,
                out result);
        }
        finally
        {
            shell?.Dispose();
        }
    }

    internal static string BuildCommandLine(string executablePath, string? arguments)
    {
        if (arguments is null)
        {
            throw new WespException(WespOperation.ValidatePolicy, "Arguments cannot be null.");
        }

        if (arguments.Contains('\0'))
        {
            throw new WespException(
                WespOperation.ValidatePolicy,
                "Arguments cannot contain a null character.");
        }

        try
        {
            return WindowsArgumentQuoting.BuildCommandLine(executablePath, arguments);
        }
        catch (ArgumentException exception)
        {
            throw new WespException(
                WespOperation.ValidatePolicy,
                $"The command line is too long for Windows. It can have at most {WindowsArgumentQuoting.MaximumCommandLineLength:N0} characters, including the quoted executable path.",
                innerException: exception);
        }
    }

    internal static string QuoteArgument(string value) => WindowsArgumentQuoting.QuoteArgument(value);

    // Returns null when the process is gone; otherwise text for the user, because
    // a process that stays suspended must be ended by hand.
    internal static string? TerminateUnstartedProcess(
        IWespTrackedProcessHandle process,
        int processId,
        uint waitMilliseconds = UnstartedProcessExitWaitMilliseconds)
    {
        ArgumentNullException.ThrowIfNull(process);
        const string manualCleanup = "It may remain suspended until you end it in Task Manager.";
        if (!process.IsUsable)
        {
            return $"Shackles could not end the suspended process (PID {processId}) because its handle is no longer usable. {manualCleanup}";
        }

        if (process.RequestTermination() is { } terminationError &&
            process.Wait(0).Result != WaitObject0)
        {
            return $"Shackles also could not end the suspended process (PID {processId}). {new Win32Exception(terminationError).Message} {manualCleanup}";
        }

        var wait = process.Wait(waitMilliseconds);
        return wait.Result switch
        {
            WaitObject0 => null,
            WaitTimeout =>
                $"Windows accepted the request to end the suspended process (PID {processId}), but it had not exited after {waitMilliseconds:N0} ms. {manualCleanup}",
            _ =>
                $"Shackles could not confirm that the suspended process (PID {processId}) exited. {new Win32Exception(wait.ErrorCode).Message} {manualCleanup}"
        };
    }

    internal static WespException WithCleanupFailure(Exception launchFailure, string cleanupFailure)
    {
        ArgumentNullException.ThrowIfNull(launchFailure);
        ArgumentNullException.ThrowIfNull(cleanupFailure);
        return launchFailure is WespException wespFailure
            ? new WespException(
                wespFailure.Operation,
                $"{wespFailure.Detail} {cleanupFailure}",
                wespFailure.NativeHResult,
                launchFailure)
            : new WespException(
                WespOperation.CreateProcess,
                $"{launchFailure.Message} {cleanupFailure}",
                innerException: launchFailure);
    }

    private static TrackedWespProcess TagAndResume(
        nint client,
        ulong policyId,
        WespSuspendedProcess created,
        WespLaunchTokenMode tokenMode,
        int shellProcessId,
        out WespLaunchResult result)
    {
        SafeProcessHandle? process = created.Process;
        using var thread = created.Thread;
        var resumed = false;
        try
        {
            if (!NativeMethods.GetProcessTimes(
                    process,
                    out var creationTime,
                    out _,
                    out _,
                    out _))
            {
                throw FromWin32(
                    WespOperation.CreateProcess,
                    "Windows could not capture the process identity.");
            }

            var creationTimeValue = creationTime.ToLong();
            WespProcessTagger.TagProcess(
                client,
                checked((uint)created.ProcessId),
                policyId,
                "the suspended process");

            if (NativeMethods.ResumeThread(thread) == ResumeFailed)
            {
                throw FromWin32(
                    WespOperation.ResumeProcess,
                    "Windows could not resume the policy-bound process.");
            }

            resumed = true;
            result = new WespLaunchResult(
                created.ProcessId,
                creationTimeValue,
                [
                    WespLaunchTokenSelector.DescribeTokenMode(tokenMode, shellProcessId),
                    "WESP client-session rules remain active only while this policy is open in Shackles.",
                    "This proof of concept covers direct operations from the tagged process tree; inherited handles, path aliases, and brokered work remain outside its claim."
                ])
            {
                TokenMode = tokenMode
            };
            var tracked = new TrackedWespProcess(
                process,
                created.ProcessId,
                creationTimeValue,
                WespProcessOrigin.Launched);
            process = null;
            return tracked;
        }
        catch (Exception exception) when (!resumed && process is not null)
        {
            var cleanupFailure = TerminateUnstartedProcess(
                new WespNativeProcessHandle(process),
                created.ProcessId);
            if (cleanupFailure is null)
            {
                throw;
            }

            throw WithCleanupFailure(exception, cleanupFailure);
        }
        finally
        {
            process?.Dispose();
        }
    }

    private static WespException FromWin32(WespOperation operation, string detail)
    {
        var error = Marshal.GetLastWin32Error();
        return new WespException(
            operation,
            $"{detail} {new Win32Exception(error).Message}",
            unchecked((int)(0x80070000u | (uint)error)));
    }
}
