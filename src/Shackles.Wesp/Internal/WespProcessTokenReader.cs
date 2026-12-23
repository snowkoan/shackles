using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Shackles.Wesp.Interop;

namespace Shackles.Wesp.Internal;

internal readonly record struct WespTokenIdentity(string UserSid, bool IsElevated);

internal static class WespProcessTokenReader
{
    private const uint TokenQuery = 0x0008;
    private const int ErrorInsufficientBuffer = 122;

    internal static WespTokenIdentity ReadCurrentProcess()
    {
        if (!NativeMethods.OpenProcessToken(NativeMethods.GetCurrentProcess(), TokenQuery, out var rawToken))
        {
            throw FromWin32(
                Marshal.GetLastPInvokeError(),
                "Windows could not open the Shackles process token.");
        }

        using var token = new SafeTokenHandle(rawToken);
        return Read(token);
    }

    internal static WespTokenIdentity Read(SafeProcessHandle process)
    {
        if (!NativeMethods.OpenProcessToken(process, TokenQuery, out var rawToken))
        {
            throw FromWin32(
                Marshal.GetLastPInvokeError(),
                "Windows could not open the process token.");
        }

        using var token = new SafeTokenHandle(rawToken);
        return Read(token);
    }

    private static WespTokenIdentity Read(SafeTokenHandle token) =>
        new(ReadUserSid(token), ReadElevation(token));

    private static unsafe string ReadUserSid(SafeTokenHandle token)
    {
        var handle = token.DangerousGetHandle();
        _ = NativeMethods.GetTokenInformation(
            handle,
            NativeTokenInformationClass.TokenUser,
            0,
            0,
            out var requiredLength);
        var error = Marshal.GetLastPInvokeError();
        if (error != ErrorInsufficientBuffer || requiredLength == 0)
        {
            throw FromWin32(error, "Windows did not report the size of the token user.");
        }

        var buffer = new byte[requiredLength];
        fixed (byte* bufferPointer = buffer)
        {
            if (!NativeMethods.GetTokenInformation(
                    handle,
                    NativeTokenInformationClass.TokenUser,
                    (nint)bufferPointer,
                    requiredLength,
                    out _))
            {
                throw FromWin32(Marshal.GetLastPInvokeError(), "Windows could not read the token user.");
            }

            var tokenUser = Marshal.PtrToStructure<NativeTokenUser>((nint)bufferPointer);
            if (tokenUser.User.Sid == 0 || !NativeMethods.IsValidSid(tokenUser.User.Sid))
            {
                throw new WespException(
                    WespOperation.SelectLaunchToken,
                    "Windows returned an invalid token user SID.");
            }

            return new SecurityIdentifier(tokenUser.User.Sid).Value;
        }
    }

    private static unsafe bool ReadElevation(SafeTokenHandle token)
    {
        uint elevated = 0;
        if (!NativeMethods.GetTokenInformation(
                token.DangerousGetHandle(),
                NativeTokenInformationClass.TokenElevation,
                (nint)(&elevated),
                sizeof(uint),
                out _))
        {
            throw FromWin32(Marshal.GetLastPInvokeError(), "Windows could not read the token elevation state.");
        }

        return elevated != 0;
    }

    private static WespException FromWin32(int error, string detail) =>
        new(
            WespOperation.SelectLaunchToken,
            $"{detail} {new Win32Exception(error).Message}",
            error <= 0 ? unchecked((int)0x80004005) : unchecked((int)(0x80070000u | (uint)error)));
}
