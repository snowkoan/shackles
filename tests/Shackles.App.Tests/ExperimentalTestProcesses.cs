using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Shackles.ExperimentalSandboxes;
using Shackles.ExperimentalSandboxes.Internal;
using Shackles.ExperimentalSandboxes.Interop;

namespace Shackles.App.Tests;

internal static class ExperimentalTestProcesses
{
    private const uint ProcessTerminate = 0x0001;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint Synchronize = 0x00100000;

    internal static Process StartExited()
    {
        var process = Start("cmd.exe", "/d /c exit 0");
        process.WaitForExit();
        return process;
    }

    internal static Process StartRunning() => Start("PING.EXE", "-n 120 127.0.0.1");

    internal static TrackedSandboxProcess Track(Process process)
    {
        var handle = OpenProcess(
            ProcessTerminate | ProcessQueryLimitedInformation | Synchronize,
            0,
            process.Id);
        return handle != 0
            ? new TrackedSandboxProcess(
                new SafeProcessHandle(handle),
                new ExperimentalSandboxLaunchResult(process.Id, 0, []))
            : throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    internal static void Stop(Process process)
    {
        if (!process.HasExited)
        {
            process.Kill();
            process.WaitForExit();
        }

        process.Dispose();
    }

    private static Process Start(string fileName, string arguments) =>
        Process.Start(new ProcessStartInfo(
            Path.Combine(Environment.SystemDirectory, fileName),
            arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true
        }) ?? throw new InvalidOperationException($"Could not start {fileName}.");

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint OpenProcess(
        uint desiredAccess,
        int inheritHandle,
        int processId);
}
