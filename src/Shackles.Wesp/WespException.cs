using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Shackles.Wesp;

public enum WespOperation
{
    CheckIntegrity,
    CheckSupport,
    ValidatePolicy,
    ClearPreviousClientState,
    RegisterClient,
    ConnectClient,
    ClearRules,
    CheckCapabilities,
    CreateFilter,
    CreateRule,
    CreateEventQueue,
    InstallRules,
    OpenProcess,
    ReadProcessIdentity,
    CreateProcess,
    TagProcess,
    ResumeProcess,
    CloseSession,
    SelectLaunchToken
}

public sealed class WespException : Exception
{
    private const int FacilityWin32 = 7;

    public WespException(
        WespOperation operation,
        string message,
        int? hresultCode = null,
        Exception? innerException = null)
        : base(BuildMessage(operation, message, hresultCode), innerException)
    {
        Operation = operation;
        NativeHResult = hresultCode;
        Detail = message;
        if (hresultCode.HasValue)
        {
            HResult = hresultCode.Value;
        }
    }

    public WespOperation Operation { get; }

    public int? NativeHResult { get; }

    internal string Detail { get; }

    internal static WespException FromHResult(
        WespOperation operation,
        int hresult,
        string detail)
    {
        var nativeMessage = DescribeHResult(hresult);
        var message = string.IsNullOrWhiteSpace(nativeMessage)
            ? detail
            : $"{detail} {nativeMessage}";
        return new WespException(operation, message, hresult);
    }

    internal static string? DescribeHResult(int hresult)
    {
        if (((hresult >> 16) & 0x1FFF) == FacilityWin32)
        {
            return new Win32Exception(hresult & 0xFFFF).Message;
        }

        // -1 ignores any IErrorInfo left on this thread by an unrelated COM call.
        return Marshal.GetExceptionForHR(hresult, (nint)(-1))?.Message;
    }

    private static string BuildMessage(
        WespOperation operation,
        string message,
        int? hresultCode) =>
        hresultCode.HasValue
            ? $"{operation} failed (0x{hresultCode.Value:X8}): {message}"
            : $"{operation} failed: {message}";
}
