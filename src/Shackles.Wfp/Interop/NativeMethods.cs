using System.Runtime.InteropServices;

namespace Shackles.Wfp.Interop;

internal static partial class NativeMethods
{
    private const string Fwpuclnt = "fwpuclnt.dll";
    private const string Advapi32 = "advapi32.dll";
    private const string Kernel32 = "kernel32.dll";
    private const string Iphlpapi = "iphlpapi.dll";

    [LibraryImport(Fwpuclnt, EntryPoint = "FwpmEngineOpen0", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial uint FwpmEngineOpen(
        string? serverName,
        uint authenticationService,
        nint authenticationIdentity,
        in NativeSession session,
        out nint engineHandle);

    [LibraryImport(Fwpuclnt, EntryPoint = "FwpmEngineClose0")]
    internal static partial uint FwpmEngineClose(nint engineHandle);

    [LibraryImport(Fwpuclnt, EntryPoint = "FwpmTransactionBegin0")]
    internal static partial uint FwpmTransactionBegin(nint engineHandle, uint flags);

    [LibraryImport(Fwpuclnt, EntryPoint = "FwpmTransactionCommit0")]
    internal static partial uint FwpmTransactionCommit(nint engineHandle);

    [LibraryImport(Fwpuclnt, EntryPoint = "FwpmTransactionAbort0")]
    internal static partial uint FwpmTransactionAbort(nint engineHandle);

    [LibraryImport(Fwpuclnt, EntryPoint = "FwpmProviderAdd0")]
    internal static partial uint FwpmProviderAdd(
        nint engineHandle,
        in NativeProvider provider,
        nint securityDescriptor);

    [LibraryImport(Fwpuclnt, EntryPoint = "FwpmProviderDeleteByKey0")]
    internal static partial uint FwpmProviderDeleteByKey(
        nint engineHandle,
        in Guid providerKey);

    [LibraryImport(Fwpuclnt, EntryPoint = "FwpmSubLayerAdd0")]
    internal static partial uint FwpmSubLayerAdd(
        nint engineHandle,
        in NativeSubLayer subLayer,
        nint securityDescriptor);

    [LibraryImport(Fwpuclnt, EntryPoint = "FwpmSubLayerDeleteByKey0")]
    internal static partial uint FwpmSubLayerDeleteByKey(
        nint engineHandle,
        in Guid subLayerKey);

    [LibraryImport(Fwpuclnt, EntryPoint = "FwpmFilterAdd0")]
    internal static partial uint FwpmFilterAdd(
        nint engineHandle,
        in NativeFilter filter,
        nint securityDescriptor,
        out ulong filterId);

    [LibraryImport(Fwpuclnt, EntryPoint = "FwpmFilterDeleteByKey0")]
    internal static partial uint FwpmFilterDeleteByKey(
        nint engineHandle,
        in Guid filterKey);

    [LibraryImport(Fwpuclnt, EntryPoint = "FwpmGetAppIdFromFileName0", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial uint FwpmGetAppIdFromFileName(
        string fileName,
        out nint appId);

    [LibraryImport(Fwpuclnt, EntryPoint = "FwpmFreeMemory0")]
    internal static partial void FwpmFreeMemory(ref nint memory);

    [LibraryImport(Iphlpapi)]
    internal static partial uint ConvertInterfaceGuidToLuid(
        in Guid interfaceGuid,
        out ulong interfaceLuid);

    [LibraryImport(Advapi32, EntryPoint = "ConvertStringSecurityDescriptorToSecurityDescriptorW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool ConvertStringSecurityDescriptorToSecurityDescriptor(
        string stringSecurityDescriptor,
        uint stringSecurityDescriptorRevision,
        out nint securityDescriptor,
        out uint securityDescriptorSize);

    [LibraryImport(Kernel32)]
    internal static partial nint LocalFree(nint memory);

    [LibraryImport(Kernel32)]
    internal static partial nint GetCurrentProcess();

    [LibraryImport(Kernel32, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool CloseHandle(nint handle);

    [LibraryImport(Advapi32, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool OpenProcessToken(
        nint processHandle,
        uint desiredAccess,
        out nint tokenHandle);

    [LibraryImport(Advapi32, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetTokenInformation(
        nint tokenHandle,
        uint tokenInformationClass,
        out NativeTokenElevation tokenInformation,
        uint tokenInformationLength,
        out uint returnLength);
}
