using System.Runtime.InteropServices;
using Shackles.ExperimentalSandboxes.Interop;

namespace Shackles.ExperimentalSandboxes.Internal;

internal sealed class SandboxNativeApi : ISandboxNativeApi
{
    private readonly CreateProcessInSandboxDelegate _create;
    private readonly QuerySandboxSupportDelegate? _query;
    private nint _module;

    private SandboxNativeApi(
        nint module,
        CreateProcessInSandboxDelegate create,
        QuerySandboxSupportDelegate? query)
    {
        _module = module;
        _create = create;
        _query = query;
    }

    public bool QueryExportPresent => _query is not null;

    internal static bool TryLoad(
        out ISandboxNativeApi? api,
        out string? failure,
        out bool libraryPresent,
        out bool createExportPresent)
    {
        api = null;
        failure = null;
        libraryPresent = false;
        createExportPresent = false;
        if (!OperatingSystem.IsWindows())
        {
            failure = "The experimental process sandbox is available only on Windows.";
            return false;
        }

        var path = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            "processmodel.dll");
        if (!File.Exists(path))
        {
            failure = $"Windows did not provide {path}.";
            return false;
        }

        libraryPresent = true;
        nint module;
        try
        {
            module = NativeLibrary.Load(path);
        }
        catch (Exception exception)
        {
            failure = $"Could not load processmodel.dll from System32: {exception.Message}";
            return false;
        }

        try
        {
            if (!NativeLibrary.TryGetExport(
                    module,
                    "Experimental_CreateProcessInSandbox",
                    out var createAddress))
            {
                failure =
                    "processmodel.dll does not export Experimental_CreateProcessInSandbox.";
                return false;
            }

            createExportPresent = true;
            var create = Marshal.GetDelegateForFunctionPointer<
                CreateProcessInSandboxDelegate>(createAddress);
            QuerySandboxSupportDelegate? query = null;
            if (NativeLibrary.TryGetExport(
                    module,
                    "Experimental_QuerySandboxSupport",
                    out var queryAddress))
            {
                query = Marshal.GetDelegateForFunctionPointer<
                    QuerySandboxSupportDelegate>(queryAddress);
            }

            api = new SandboxNativeApi(module, create, query);
            module = 0;
            return true;
        }
        finally
        {
            if (module != 0)
            {
                NativeLibrary.Free(module);
            }
        }
    }

    public unsafe bool TryQuerySupport(out ulong capabilities, out int error)
    {
        if (_query is null)
        {
            throw new InvalidOperationException(
                "processmodel.dll does not export Experimental_QuerySandboxSupport.");
        }

        ulong value = 0;
        Marshal.SetLastPInvokeError(0);
        var result = _query(&value);
        error = Marshal.GetLastPInvokeError();
        capabilities = value;
        return result != 0;
    }

    public unsafe bool TryCreateProcess(
        string? commandLine,
        string? workingDirectory,
        string? identity,
        byte[]? specification,
        ProcessCreationFlags creationFlags,
        nint environment,
        out NativeProcessInformation processInformation,
        out int error)
    {
        // CreateProcess may write into the command-line buffer, so it cannot be a pinned string.
        var commandLineBuffer = commandLine is null
            ? null
            : string.Concat(commandLine, "\0").ToCharArray();
        var startupInfo = new NativeStartupInfo
        {
            Size = checked((uint)sizeof(NativeStartupInfo))
        };
        var information = new NativeProcessInformation();
        fixed (char* commandLinePointer = commandLineBuffer)
        fixed (char* workingDirectoryPointer = workingDirectory)
        fixed (char* identityPointer = identity)
        fixed (byte* specificationPointer = specification)
        {
            Marshal.SetLastPInvokeError(0);
            var result = _create(
                0,
                commandLinePointer,
                0,
                0,
                0,
                creationFlags,
                environment,
                (nint)workingDirectoryPointer,
                &startupInfo,
                (nint)identityPointer,
                specificationPointer,
                specification is null ? 0 : checked((uint)specification.Length),
                &information);
            error = Marshal.GetLastPInvokeError();
            processInformation = result != 0 ? information : default;
            return result != 0;
        }
    }

    public void Dispose()
    {
        var module = _module;
        _module = 0;
        if (module != 0)
        {
            NativeLibrary.Free(module);
        }
    }
}
