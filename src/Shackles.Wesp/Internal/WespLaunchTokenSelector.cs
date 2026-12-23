using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Shackles.Wesp.Interop;

namespace Shackles.Wesp.Internal;

/// <summary>What Shackles could learn about the interactive desktop shell.</summary>
/// <param name="ProcessId">Zero when no shell window was found.</param>
/// <param name="Token">Null when the shell's token could not be read.</param>
/// <param name="Failure">Why the shell could not be inspected, when known.</param>
internal sealed record WespShellObservation(
    int ProcessId,
    WespTokenIdentity? Token,
    string? Failure = null)
{
    internal static WespShellObservation NotFound { get; } = new(0, null);
}

internal sealed class WespDesktopShell : IDisposable
{
    private WespDesktopShell(SafeProcessHandle? process, WespShellObservation observation)
    {
        Process = process;
        Observation = observation;
    }

    internal SafeProcessHandle? Process { get; }

    internal WespShellObservation Observation { get; }

    internal static WespDesktopShell Open(ProcessAccessRights access)
    {
        var processId = GetShellProcessId();
        if (processId == 0)
        {
            return new WespDesktopShell(null, WespShellObservation.NotFound);
        }

        var process = new SafeProcessHandle(NativeMethods.OpenProcess(
            access | ProcessAccessRights.QueryLimitedInformation,
            inheritHandle: false,
            processId));
        if (process.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();
            process.Dispose();
            return new WespDesktopShell(
                null,
                new WespShellObservation(
                    checked((int)processId),
                    null,
                    $"Windows could not open it. {new Win32Exception(error).Message}"));
        }

        try
        {
            // The PID was read before the handle was opened. Confirm the shell
            // window still belongs to it so a reused PID is never trusted.
            if (GetShellProcessId() != processId)
            {
                process.Dispose();
                return new WespDesktopShell(null, WespShellObservation.NotFound);
            }

            var token = WespProcessTokenReader.Read(process);
            return new WespDesktopShell(process, new WespShellObservation(checked((int)processId), token));
        }
        catch (WespException exception)
        {
            process.Dispose();
            return new WespDesktopShell(
                null,
                new WespShellObservation(checked((int)processId), null, exception.Detail));
        }
    }

    public void Dispose() => Process?.Dispose();

    private static uint GetShellProcessId()
    {
        var window = NativeMethods.GetShellWindow();
        if (window == 0)
        {
            return 0;
        }

        _ = NativeMethods.GetWindowThreadProcessId(window, out var processId);
        return processId;
    }
}

internal static class WespLaunchTokenSelector
{
    internal const string ElevatedOptionName = "Launch elevated";

    internal static WespLaunchTokenMode Choose(
        bool launchElevated,
        WespTokenIdentity current,
        Func<WespShellObservation> observeShell)
    {
        ArgumentNullException.ThrowIfNull(observeShell);
        if (!current.IsElevated)
        {
            return WespLaunchTokenMode.CurrentToken;
        }

        if (launchElevated)
        {
            return WespLaunchTokenMode.ElevatedToken;
        }

        ValidateDesktopShell(current, observeShell());
        return WespLaunchTokenMode.DesktopUserToken;
    }

    internal static void ValidateDesktopShell(WespTokenIdentity current, WespShellObservation shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        const string elevatedOption =
            $"To run the root with Shackles' administrator token instead, select '{ElevatedOptionName}'.";
        if (shell.ProcessId == 0)
        {
            throw new WespException(
                WespOperation.SelectLaunchToken,
                "Shackles is elevated and could not find the desktop shell (Explorer) whose standard user token " +
                "the root application would inherit. Make sure Explorer is running for the signed-in user, then try again. " +
                elevatedOption);
        }

        if (shell.Token is not { } shellToken)
        {
            throw new WespException(
                WespOperation.SelectLaunchToken,
                $"Shackles could not inspect the desktop shell (PID {shell.ProcessId}) to start the root application " +
                $"with a standard user token: {shell.Failure ?? "no details were available."} " +
                "This can happen when Shackles was elevated with a different account than the signed-in user. " +
                elevatedOption);
        }

        if (!string.Equals(shellToken.UserSid, current.UserSid, StringComparison.OrdinalIgnoreCase))
        {
            throw new WespException(
                WespOperation.SelectLaunchToken,
                $"The desktop shell (PID {shell.ProcessId}) runs as {DescribeAccount(shellToken.UserSid)}, but Shackles runs " +
                $"as {DescribeAccount(current.UserSid)}, for example after elevating with another administrator's credentials. " +
                "Shackles will not start the root application as a different user. Run Shackles as administrator from the " +
                $"signed-in user's account. {elevatedOption}");
        }

        if (shellToken.IsElevated)
        {
            throw new WespException(
                WespOperation.SelectLaunchToken,
                $"The desktop shell (PID {shell.ProcessId}) is itself elevated, which happens when User Account Control is " +
                "turned off or you are signed in as the built-in Administrator. No standard user token is available for " +
                $"the root application. {elevatedOption}");
        }
    }

    // HKCU and HKCR rules resolve to the hive of the account running Shackles,
    // which differs from the desktop user's hive after over-the-shoulder elevation.
    internal static string? DescribeCurrentUserHiveMismatch(string currentUserSid, WespShellObservation shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        var ruleScope =
            $"HKCU and HKCR rules apply to the registry hive of {DescribeAccount(currentUserSid)}, the account running Shackles.";
        if (shell.Token is not { } shellToken)
        {
            return $"{ruleScope} Shackles could not confirm that this is the signed-in desktop user" +
                   (shell.Failure is null ? "." : $" ({shell.Failure.TrimEnd('.')}).") +
                   " Running processes owned by another user use their own hive, which those rules do not cover.";
        }

        if (string.Equals(shellToken.UserSid, currentUserSid, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return $"{ruleScope} The desktop belongs to {DescribeAccount(shellToken.UserSid)}, so running processes you select " +
               "from that desktop read and write a different hive that these rules do not cover. Use " +
               $@"HKU\{shellToken.UserSid}\... paths to protect the desktop user's keys.";
    }

    internal static string DescribeTokenMode(WespLaunchTokenMode mode, int shellProcessId) => mode switch
    {
        WespLaunchTokenMode.DesktopUserToken =>
            $"The root application runs with the desktop user's standard (non-elevated) token, inherited from the desktop shell (PID {shellProcessId}).",
        WespLaunchTokenMode.ElevatedToken =>
            "The root application runs elevated with Shackles' administrator token. It can change machine-wide locations such " +
            "as HKLM and Program Files, and it could end Shackles, which removes every WESP rule for this session.",
        _ =>
            "The root application runs with Shackles' own token, which is not elevated."
    };

    internal static string DescribeTokenModeBriefly(WespLaunchTokenMode mode) => mode switch
    {
        WespLaunchTokenMode.DesktopUserToken => "standard user token",
        WespLaunchTokenMode.ElevatedToken => "elevated administrator token",
        _ => "Shackles' non-elevated token"
    };

    private static string DescribeAccount(string sid)
    {
        try
        {
            var account = new SecurityIdentifier(sid).Translate(typeof(NTAccount)).Value;
            return $"{account} ({sid})";
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return sid;
        }
    }
}
