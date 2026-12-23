using Shackles.ExperimentalSandboxes.Interop;

namespace Shackles.ExperimentalSandboxes.Internal;

internal interface ISandboxNativeApi : IDisposable
{
    bool QueryExportPresent { get; }

    bool TryQuerySupport(out ulong capabilities, out int error);

    bool TryCreateProcess(
        string? commandLine,
        string? workingDirectory,
        string? identity,
        byte[]? specification,
        ProcessCreationFlags creationFlags,
        nint environment,
        out NativeProcessInformation processInformation,
        out int error);
}

internal delegate bool SandboxNativeApiLoader(
    out ISandboxNativeApi? api,
    out string? failure,
    out bool libraryPresent,
    out bool createExportPresent);
