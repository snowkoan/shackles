using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Shackles.ExperimentalSandboxes.Internal;
using Shackles.ExperimentalSandboxes.Interop;

namespace Shackles.ExperimentalSandboxes.Tests;

internal sealed record FakeCreateCall(
    string? CommandLine,
    string? WorkingDirectory,
    string? Identity,
    byte[]? Specification,
    ProcessCreationFlags CreationFlags,
    nint Environment);

internal sealed class FakeSandboxApi : ISandboxNativeApi
{
    public bool QueryExportPresent { get; init; }

    internal Func<(bool Succeeded, ulong Capabilities, int Error)> QueryResult { get; init; } =
        () => (true, SandboxSupportProbe.CreateCapability, 0);

    internal Func<FakeCreateCall, (bool Succeeded, NativeProcessInformation Information, int Error)>
        CreateResult { get; init; } = _ => (false, default, 5);

    internal List<FakeCreateCall> CreateCalls { get; } = [];

    internal int QueryCalls { get; private set; }

    internal bool Disposed { get; private set; }

    internal bool Load(
        out ISandboxNativeApi? api,
        out string? failure,
        out bool libraryPresent,
        out bool createExportPresent)
    {
        api = this;
        failure = null;
        libraryPresent = true;
        createExportPresent = true;
        return true;
    }

    public bool TryQuerySupport(out ulong capabilities, out int error)
    {
        QueryCalls++;
        (var succeeded, capabilities, error) = QueryResult();
        return succeeded;
    }

    public bool TryCreateProcess(
        string? commandLine,
        string? workingDirectory,
        string? identity,
        byte[]? specification,
        ProcessCreationFlags creationFlags,
        nint environment,
        out NativeProcessInformation processInformation,
        out int error)
    {
        var call = new FakeCreateCall(
            commandLine,
            workingDirectory,
            identity,
            specification,
            creationFlags,
            environment);
        CreateCalls.Add(call);
        (var succeeded, processInformation, error) = CreateResult(call);
        return succeeded;
    }

    public void Dispose() => Disposed = true;
}

internal static class TestProcesses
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

    internal static nint OpenHandle(Process process)
    {
        var handle = OpenProcess(
            ProcessTerminate | ProcessQueryLimitedInformation | Synchronize,
            0,
            process.Id);
        return handle != 0
            ? handle
            : throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    internal static TrackedSandboxProcess Track(Process process) =>
        new(
            new SafeProcessHandle(OpenHandle(process)),
            new ExperimentalSandboxLaunchResult(process.Id, 0, []));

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
