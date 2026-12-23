using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;
using Shackles.AppContainers.Interop;
using Shackles.AppContainers.Internal;

namespace Shackles.AppContainers.Tests;

[TestClass]
public sealed class AclGrantManagerTests
{
    [TestMethod]
    public void FileGrantTargetsIgnoreTrailingSeparatorsButKeepRoots()
    {
        Assert.AreEqual(
            @"C:\Data",
            TrackedAclGrant.From(new FileSystemGrant(@"C:\Data\", true, FileSystemGrantAccess.ReadExecute)).Target);
        Assert.AreEqual(
            @"C:\",
            TrackedAclGrant.From(new FileSystemGrant(@"C:\", true, FileSystemGrantAccess.ReadExecute)).Target);
        Assert.AreEqual(
            TrackedAclGrant.From(new FileSystemGrant(@"C:\Data", true, FileSystemGrantAccess.ReadExecute)).Key,
            TrackedAclGrant.From(new FileSystemGrant(@"C:\Data\\", true, FileSystemGrantAccess.ReadExecute)).Key);
    }

    [TestMethod]
    public void RegistryPathsAcceptRegistryEditorAndAbbreviatedForms()
    {
        Assert.AreEqual(
            @"HKEY_CURRENT_USER\Software\Contoso",
            RegistryPath.Normalize(@"Computer\HKEY_CURRENT_USER\Software\Contoso\"));
        Assert.AreEqual(
            @"HKEY_CURRENT_USER\Software\Contoso",
            RegistryPath.Normalize(@"Ordinateur\hkcu\Software\Contoso"));
        Assert.AreEqual(
            @"HKEY_LOCAL_MACHINE\SOFTWARE",
            RegistryPath.Normalize(@"  HKLM\SOFTWARE  "));
        Assert.ThrowsExactly<ArgumentException>(() => RegistryPath.Normalize(@"Computer\Software\Contoso"));
    }

    [TestMethod]
    public void RegistryGrantRefusesAWholeRoot()
    {
        var exception = Assert.ThrowsExactly<ArgumentException>(() => AclGrantManager.Normalize(
            new RegistryGrant(@"Computer\HKCU\", RegistryGrantAccess.Read, RegistryGrantView.Automatic)));

        StringAssert.Contains(exception.Message, "HKEY_CURRENT_USER");
    }

    [TestMethod]
    public void RevokeReportsAMalformedGrantInsteadOfThrowing()
    {
        StringAssert.Contains(AclGrantManager.TryRevoke(null!, [1]), "Could not revoke");
    }

    [TestMethod]
    [TestCategory("WindowsIntegration")]
    public void ValidateRegistryGrantReturnsTheCanonicalPathOrReportsAMissingKey()
    {
        var subKey = $"Software\\Shackles.Tests\\{Guid.NewGuid():N}";
        using (Registry.CurrentUser.CreateSubKey(subKey))
        {
        }

        try
        {
            var validated = AppContainerManager.ValidateRegistryGrant(new RegistryGrant(
                $"Computer\\HKCU\\{subKey}\\",
                RegistryGrantAccess.ReadWrite,
                RegistryGrantView.Automatic));
            Assert.AreEqual($"HKEY_CURRENT_USER\\{subKey}", validated.KeyPath);
            Assert.AreEqual(RegistryGrantAccess.ReadWrite, validated.Access);

            var missing = Assert.ThrowsExactly<AppContainerException>(() =>
                AppContainerManager.ValidateRegistryGrant(new RegistryGrant(
                    $"HKCU\\{subKey}\\Missing",
                    RegistryGrantAccess.Read,
                    RegistryGrantView.Automatic)));
            Assert.AreEqual(2, missing.NativeErrorCode);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(subKey, throwOnMissingSubKey: false);
        }
    }

    [TestMethod]
    [TestCategory("WindowsIntegration")]
    public void RegistryGrantReachesExistingSubkeysAndRevokeRemovesTheInheritedCopies()
    {
        var subKey = $"Software\\Shackles.Tests\\{Guid.NewGuid():N}";
        var childKey = subKey + "\\Child\\Grandchild";
        using (Registry.CurrentUser.CreateSubKey(childKey))
        {
        }

        var identity = NewUnregisteredIdentity();
        var sid = new SecurityIdentifier(identity.Sid);
        try
        {
            var grant = AclGrantManager.Normalize(new RegistryGrant(
                $"HKCU\\{subKey}",
                RegistryGrantAccess.ReadWrite,
                RegistryGrantView.Automatic));

            AclGrantManager.Apply(grant, identity.SidBytes);

            Assert.IsTrue(HasRegistryRule(subKey, sid, inherited: false));
            Assert.IsTrue(
                HasRegistryRule(childKey, sid, inherited: true),
                "The key grant must reach existing subkeys.");

            Assert.IsNull(AclGrantManager.TryRevoke(grant, identity.SidBytes));

            Assert.IsFalse(HasRegistryRule(subKey, sid, inherited: null));
            Assert.IsFalse(
                HasRegistryRule(childKey, sid, inherited: null),
                "Revocation must also remove the inherited copies on subkeys.");
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(subKey, throwOnMissingSubKey: false);
        }
    }

    [TestMethod]
    [TestCategory("WindowsIntegration")]
    public void RevokeTreatsDeletedTargetsAsNothingToRevoke()
    {
        var root = Directory.CreateTempSubdirectory("Shackles-deleted-grant-").FullName;
        var subKey = $"Software\\Shackles.Tests\\{Guid.NewGuid():N}";
        var identity = NewUnregisteredIdentity();
        try
        {
            var folder = Path.Combine(root, "tree", "folder");
            var file = Path.Combine(root, "file.txt");
            Directory.CreateDirectory(folder);
            File.WriteAllText(file, "granted");
            using (Registry.CurrentUser.CreateSubKey(subKey + "\\Child"))
            {
            }

            var grants = new[]
            {
                AclGrantManager.Normalize(new FileSystemGrant(folder, true, FileSystemGrantAccess.ReadWriteDelete)),
                AclGrantManager.Normalize(new FileSystemGrant(file, false, FileSystemGrantAccess.ReadWriteDelete)),
                AclGrantManager.Normalize(new RegistryGrant($"HKCU\\{subKey}\\Child", RegistryGrantAccess.Read, RegistryGrantView.Automatic))
            };
            foreach (var grant in grants)
            {
                AclGrantManager.Apply(grant, identity.SidBytes);
            }

            Directory.Delete(Path.Combine(root, "tree"), recursive: true);
            File.Delete(file);
            Registry.CurrentUser.DeleteSubKeyTree(subKey);

            foreach (var grant in grants)
            {
                Assert.IsNull(AclGrantManager.TryRevoke(grant, identity.SidBytes), grant.Target);
            }
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(subKey, throwOnMissingSubKey: false);
            Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    [TestCategory("WindowsIntegration")]
    public void RevokeKeepsGrantsWhoseVolumeOrHiveIsUnavailable()
    {
        var identity = NewUnregisteredIdentity();
        var unusedDrive = Enumerable.Range('D', 'Z' - 'D' + 1)
            .Select(letter => $"{(char)letter}:\\")
            .First(root => !Directory.Exists(root));
        var grants = new[]
        {
            TrackedAclGrant.From(new FileSystemGrant(
                Path.Combine(unusedDrive, "Shackles", "folder"),
                true,
                FileSystemGrantAccess.ReadExecute)),
            TrackedAclGrant.From(new RegistryGrant(
                $"HKEY_USERS\\S-1-5-21-0-0-0-{Random.Shared.Next(100_000, 999_999)}\\Software\\Contoso",
                RegistryGrantAccess.Read,
                RegistryGrantView.Automatic))
        };

        foreach (var grant in grants)
        {
            StringAssert.Contains(AclGrantManager.TryRevoke(grant, identity.SidBytes), grant.Target);
        }
    }

    [TestMethod]
    [TestCategory("WindowsIntegration")]
    public void GrantRefusesATargetWithANullDacl()
    {
        var root = Directory.CreateTempSubdirectory("Shackles-null-dacl-").FullName;
        try
        {
            var file = Path.Combine(root, "open.txt");
            File.WriteAllText(file, "everyone");
            const SecurityInformation ProtectedDacl = (SecurityInformation)0x80000004;
            Assert.AreEqual(0u, NativeMethods.SetNamedSecurityInfo(
                file, SecurityObjectType.FileObject, ProtectedDacl, 0, 0, 0, 0));
            var grant = AclGrantManager.Normalize(new FileSystemGrant(file, false, FileSystemGrantAccess.ReadExecute));
            var identity = NewUnregisteredIdentity();

            var exception = Assert.ThrowsExactly<AppContainerException>(() =>
                AclGrantManager.Apply(grant, identity.SidBytes));

            StringAssert.Contains(exception.Message, "NULL DACL");
            Assert.AreEqual(0u, NativeMethods.GetNamedSecurityInfo(
                file, SecurityObjectType.FileObject, SecurityInformation.Dacl,
                out _, out _, out var dacl, out _, out var securityDescriptor));
            NativeMethods.LocalFree(securityDescriptor);
            Assert.AreEqual((nint)0, dacl, "The NULL DACL must be left unchanged.");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    internal static AppContainerIdentity NewUnregisteredIdentity() =>
        AppContainerIdentity.Derive(AppContainerIdentity.NewProfileName());

    private static bool HasRegistryRule(string subKey, SecurityIdentifier sid, bool? inherited)
    {
        using var key = Registry.CurrentUser.OpenSubKey(
            subKey,
            RegistryKeyPermissionCheck.Default,
            RegistryRights.ReadPermissions)!;
        return key.GetAccessControl()
            .GetAccessRules(true, true, typeof(SecurityIdentifier))
            .Cast<RegistryAccessRule>()
            .Any(rule => rule.IdentityReference.Equals(sid) &&
                         (inherited is null || rule.IsInherited == inherited));
    }
}
