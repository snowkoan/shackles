using System.Security.Principal;
using Shackles.AppContainers.Interop;

namespace Shackles.AppContainers.Internal;

internal sealed class AppContainerIdentity
{
    private const int ErrorAlreadyExistsHresult = unchecked((int)0x800700B7);
    private const int ErrorFileNotFoundHresult = unchecked((int)0x80070002);
    private const int ErrorNotFoundHresult = unchecked((int)0x80070490);
    internal const int MaximumNameAttempts = 4;

    internal AppContainerIdentity(string profileName, string sid, byte[] sidBytes)
    {
        ProfileName = profileName;
        Sid = sid;
        SidBytes = sidBytes;
    }

    internal string ProfileName { get; }

    internal string Sid { get; }

    internal byte[] SidBytes { get; }

    internal static AppContainerIdentity Create(string displayName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        for (var attempt = 0; attempt < MaximumNameAttempts; attempt++)
        {
            var identity = Derive(NewProfileName());
            if (TryCreateProfile(identity, displayName))
            {
                return identity;
            }
        }

        throw UniqueNameUnavailable();
    }

    internal static string NewProfileName() => $"Shackles.{Guid.NewGuid():N}";

    internal static AppContainerIdentity Derive(string profileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileName);
        var sid = TryDeriveSid(profileName, out var result) ??
            throw new AppContainerException(
                AppContainerOperation.CreateProfile,
                $"DeriveAppContainerSidFromAppContainerName returned HRESULT 0x{result:X8}.",
                result);
        var sidBytes = new byte[sid.BinaryLength];
        sid.GetBinaryForm(sidBytes, 0);
        return new AppContainerIdentity(profileName, sid.Value, sidBytes);
    }

    internal static SecurityIdentifier? TryDeriveSid(string profileName, out int result)
    {
        result = NativeMethods.DeriveAppContainerSidFromAppContainerName(
            profileName,
            out var rawSid);
        if (result < 0 || rawSid == 0)
        {
            return null;
        }

        try
        {
            return new SecurityIdentifier(rawSid);
        }
        finally
        {
            _ = NativeMethods.FreeSid(rawSid);
        }
    }

    // Returns false when another profile already uses the generated name.
    internal static bool TryCreateProfile(
        AppContainerIdentity identity,
        string displayName)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        var result = NativeMethods.CreateAppContainerProfile(
            identity.ProfileName,
            displayName,
            $"Temporary AppContainer sandbox managed by Shackles for {displayName}.",
            0,
            0,
            out var rawSid);
        if (result == ErrorAlreadyExistsHresult)
        {
            return false;
        }

        if (result < 0)
        {
            throw new AppContainerException(
                AppContainerOperation.CreateProfile,
                $"CreateAppContainerProfile returned HRESULT 0x{result:X8}.",
                result);
        }

        if (rawSid == 0)
        {
            _ = NativeMethods.DeleteAppContainerProfile(identity.ProfileName);
            throw new AppContainerException(
                AppContainerOperation.CreateProfile,
                "Windows returned a null AppContainer SID.");
        }

        string createdSid;
        try
        {
            createdSid = new SecurityIdentifier(rawSid).Value;
        }
        finally
        {
            _ = NativeMethods.FreeSid(rawSid);
        }

        if (!string.Equals(createdSid, identity.Sid, StringComparison.Ordinal))
        {
            _ = NativeMethods.DeleteAppContainerProfile(identity.ProfileName);
            throw new AppContainerException(
                AppContainerOperation.CreateProfile,
                $"Windows created profile SID {createdSid}, but the journaled SID is {identity.Sid}.");
        }

        return true;
    }

    internal static AppContainerException UniqueNameUnavailable() => new(
        AppContainerOperation.CreateProfile,
        "Could not allocate a unique AppContainer profile name.");

    internal static string? TryDelete(string profileName)
    {
        var result = NativeMethods.DeleteAppContainerProfile(profileName);
        return result >= 0 || result is ErrorFileNotFoundHresult or ErrorNotFoundHresult
            ? null
            : $"DeleteAppContainerProfile({profileName}) returned HRESULT 0x{result:X8}.";
    }
}
