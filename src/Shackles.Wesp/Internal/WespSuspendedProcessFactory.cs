using System.ComponentModel;
using System.Runtime.InteropServices;
using Shackles.Wesp.Interop;

namespace Shackles.Wesp.Internal;

internal readonly record struct WespSuspendedProcess(
    SafeProcessHandle Process,
    SafeThreadHandle Thread,
    int ProcessId);

internal static class WespSuspendedProcessFactory
{
    private const nint ProcThreadAttributeParentProcess = 0x00020000;

    // A non-null parentProcess reparents the new process, which then inherits the
    // parent's token instead of the caller's. That handle needs PROCESS_CREATE_PROCESS.
    internal static unsafe WespSuspendedProcess Create(
        string executablePath,
        string commandLineText,
        string workingDirectory,
        SafeProcessHandle? parentProcess)
    {
        ArgumentNullException.ThrowIfNull(executablePath);
        ArgumentNullException.ThrowIfNull(commandLineText);
        ArgumentNullException.ThrowIfNull(workingDirectory);
        var commandLine = string.Concat(commandLineText, '\0').ToCharArray();
        NativeProcessInformation processInformation;
        fixed (char* commandLineBuffer = commandLine)
        {
            processInformation = parentProcess is null
                ? CreateWithCurrentParent(executablePath, commandLineBuffer, workingDirectory)
                : CreateWithParent(executablePath, commandLineBuffer, workingDirectory, parentProcess);
        }

        return new WespSuspendedProcess(
            new SafeProcessHandle(processInformation.Process),
            new SafeThreadHandle(processInformation.Thread),
            checked((int)processInformation.ProcessId));
    }

    private static unsafe NativeProcessInformation CreateWithCurrentParent(
        string executablePath,
        char* commandLine,
        string workingDirectory)
    {
        var startupInfo = new NativeStartupInfo
        {
            Size = checked((uint)Marshal.SizeOf<NativeStartupInfo>())
        };
        if (!NativeMethods.CreateProcess(
                executablePath,
                commandLine,
                0,
                0,
                inheritHandles: false,
                ProcessCreationFlags.Suspended,
                0,
                workingDirectory,
                ref startupInfo,
                out var processInformation))
        {
            throw FromWin32("Windows could not create the process in a suspended state.");
        }

        return processInformation;
    }

    private static unsafe NativeProcessInformation CreateWithParent(
        string executablePath,
        char* commandLine,
        string workingDirectory,
        SafeProcessHandle parentProcess)
    {
        nint attributeListSize = 0;
        _ = NativeMethods.InitializeProcThreadAttributeList(0, 1, 0, ref attributeListSize);
        if (attributeListSize == 0)
        {
            throw FromWin32("Windows did not report the size of the process attribute list.");
        }

        var attributeList = Marshal.AllocHGlobal(attributeListSize);
        var initialized = false;
        var parentReferenceAdded = false;
        try
        {
            if (!NativeMethods.InitializeProcThreadAttributeList(attributeList, 1, 0, ref attributeListSize))
            {
                throw FromWin32("Windows could not prepare the process attribute list.");
            }

            initialized = true;
            parentProcess.DangerousAddRef(ref parentReferenceAdded);

            // UpdateProcThreadAttribute stores this pointer, not the handle value;
            // the local must stay alive until the list is deleted below.
            var parentHandle = parentProcess.DangerousGetHandle();
            if (!NativeMethods.UpdateProcThreadAttribute(
                    attributeList,
                    0,
                    ProcThreadAttributeParentProcess,
                    (nint)(&parentHandle),
                    sizeof(nint),
                    0,
                    0))
            {
                throw FromWin32("Windows could not set the desktop shell as the parent process.");
            }

            var startupInfo = new NativeStartupInfoEx
            {
                StartupInfo = new NativeStartupInfo
                {
                    Size = checked((uint)Marshal.SizeOf<NativeStartupInfoEx>())
                },
                AttributeList = attributeList
            };
            if (!NativeMethods.CreateProcess(
                    executablePath,
                    commandLine,
                    0,
                    0,
                    inheritHandles: false,
                    ProcessCreationFlags.Suspended | ProcessCreationFlags.ExtendedStartupInfoPresent,
                    0,
                    workingDirectory,
                    ref startupInfo,
                    out var processInformation))
            {
                throw FromWin32(
                    "Windows could not create the process in a suspended state under the desktop shell.");
            }

            return processInformation;
        }
        finally
        {
            if (initialized)
            {
                NativeMethods.DeleteProcThreadAttributeList(attributeList);
            }

            Marshal.FreeHGlobal(attributeList);
            if (parentReferenceAdded)
            {
                parentProcess.DangerousRelease();
            }
        }
    }

    private static WespException FromWin32(string detail)
    {
        var error = Marshal.GetLastPInvokeError();
        return new WespException(
            WespOperation.CreateProcess,
            $"{detail} {new Win32Exception(error).Message}",
            unchecked((int)(0x80070000u | (uint)error)));
    }
}
