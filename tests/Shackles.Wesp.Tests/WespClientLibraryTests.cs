using Shackles.Wesp.Interop;

namespace Shackles.Wesp.Tests;

[TestClass]
public sealed class WespClientLibraryTests
{
    [TestMethod]
    public void ExplicitOverrideWinsWithoutProbingAppLocalLibrary()
    {
        var overridePath = Path.Combine(
            Path.GetTempPath(),
            "configured-wesp",
            NativeMethods.WespLibrary);
        var appLocalWasProbed = false;

        var candidate = WespClientLibrary.GetCandidatePath(
            overridePath,
            Path.Combine(Path.GetTempPath(), "app-local"),
            Environment.SystemDirectory,
            _ =>
            {
                appLocalWasProbed = true;
                return true;
            });

        Assert.AreEqual(Path.GetFullPath(overridePath), candidate);
        Assert.IsFalse(appLocalWasProbed);
    }

    [TestMethod]
    public void AppLocalLibraryWinsWhenItExists()
    {
        var appDirectory = Path.Combine(Path.GetTempPath(), "app-local");
        var appLocalPath = Path.Combine(appDirectory, NativeMethods.WespLibrary);

        var candidate = WespClientLibrary.GetCandidatePath(
            configured: null,
            appDirectory,
            Environment.SystemDirectory,
            path => StringComparer.OrdinalIgnoreCase.Equals(path, appLocalPath));

        Assert.AreEqual(appLocalPath, candidate);
    }

    [TestMethod]
    public void System32LibraryIsFallbackWhenAppLocalLibraryIsMissing()
    {
        var systemDirectory = Path.Combine(Path.GetTempPath(), "system32");

        var candidate = WespClientLibrary.GetCandidatePath(
            configured: "  ",
            Path.Combine(Path.GetTempPath(), "app-local"),
            systemDirectory,
            _ => false);

        Assert.AreEqual(
            Path.Combine(systemDirectory, NativeMethods.WespLibrary),
            candidate);
    }

    [TestMethod]
    public void ResolverLoadsOneCopyForEveryImportEvenAfterTheCandidateChanges()
    {
        var loads = new List<string>();
        var library = new WespClientLibrary(path =>
        {
            loads.Add(path);
            return 0x1000 + loads.Count;
        });
        var selected = @"C:\Windows\System32\espclient.dll";

        var first = library.GetOrLoad(() => selected);
        selected = @"C:\Shackles\espclient.dll";
        var second = library.GetOrLoad(() => selected);

        Assert.AreEqual(first, second);
        Assert.AreEqual(@"C:\Windows\System32\espclient.dll", loads.Single());
        Assert.AreEqual(@"C:\Windows\System32\espclient.dll", library.LoadedPath);
    }

    [TestMethod]
    public void LoadingTheSamePathAgainReusesTheLoadedCopy()
    {
        var loadCount = 0;
        var library = new WespClientLibrary(_ => 0x1000 + ++loadCount);

        var first = library.Load(@"C:\Shackles\espclient.dll");
        var second = library.Load(@"c:\shackles\ESPCLIENT.dll");

        Assert.AreEqual(first, second);
        Assert.AreEqual(1, loadCount);
    }

    [TestMethod]
    public void LoadingADifferentCopyRequiresRestartInsteadOfMixingImports()
    {
        var loadCount = 0;
        var library = new WespClientLibrary(_ => 0x1000 + ++loadCount);
        _ = library.Load(@"C:\Windows\System32\espclient.dll");

        var exception = Assert.ThrowsExactly<WespException>(() =>
            library.Load(@"C:\Shackles\espclient.dll"));

        Assert.AreEqual(WespOperation.CheckSupport, exception.Operation);
        StringAssert.Contains(exception.Message, "Restart Shackles");
        Assert.AreEqual(1, loadCount);
        Assert.AreEqual(@"C:\Windows\System32\espclient.dll", library.LoadedPath);
    }

    [TestMethod]
    public void FailedLoadIsNotCachedSoALaterAttemptCanSucceed()
    {
        var results = new Queue<nint>([0, 0x2000]);
        var library = new WespClientLibrary(_ => results.Dequeue());

        _ = Assert.ThrowsExactly<DllNotFoundException>(() => library.Load(@"C:\Shackles\espclient.dll"));
        Assert.IsNull(library.LoadedPath);

        Assert.AreEqual(0x2000, library.Load(@"C:\Shackles\espclient.dll"));
        Assert.AreEqual(@"C:\Shackles\espclient.dll", library.LoadedPath);
    }

    [TestMethod]
    public void ConflictIsReportedOnlyForADifferentLoadedPath()
    {
        Assert.IsNull(WespClientLibrary.DescribeConflict(null, @"C:\Shackles\espclient.dll"));
        Assert.IsNull(WespClientLibrary.DescribeConflict(
            @"C:\Shackles\espclient.dll",
            @"C:\Shackles\.\ESPCLIENT.DLL"));
        StringAssert.Contains(
            WespClientLibrary.DescribeConflict(
                @"C:\Windows\System32\espclient.dll",
                @"C:\Shackles\espclient.dll"),
            @"C:\Windows\System32\espclient.dll");
    }

    [TestMethod]
    public void SupportProbeRequiresRestartWhenRefreshSelectsAnotherCopy()
    {
        var appDirectory = Path.Combine(Path.GetTempPath(), "app-local");
        var appLocalPath = Path.Combine(appDirectory, NativeMethods.WespLibrary);
        var systemDirectory = Path.Combine(Path.GetTempPath(), "system32");
        var systemPath = Path.Combine(systemDirectory, NativeMethods.WespLibrary);
        var inspected = false;

        var support = WespSupport.ProbeLibrarySearch(
            configured: null,
            appDirectory,
            systemDirectory,
            _ => true,
            path =>
            {
                inspected = true;
                return new WespSupportInfo(WespAvailability.Available, "ready", path, []);
            },
            loadedLibraryPath: systemPath);

        Assert.AreEqual(WespAvailability.ClientLibraryRestartRequired, support.Availability);
        Assert.IsFalse(support.IsAvailable);
        Assert.AreEqual(appLocalPath, support.ClientLibraryPath);
        StringAssert.Contains(support.Summary, systemPath);
        Assert.IsFalse(inspected);
    }

    [TestMethod]
    public void SupportProbeInspectsTheLoadedCopyWhenItIsStillSelected()
    {
        var appDirectory = Path.Combine(Path.GetTempPath(), "app-local");
        var appLocalPath = Path.Combine(appDirectory, NativeMethods.WespLibrary);

        var support = WespSupport.ProbeLibrarySearch(
            configured: null,
            appDirectory,
            Path.Combine(Path.GetTempPath(), "system32"),
            _ => true,
            path => new WespSupportInfo(WespAvailability.Available, "ready", path, []),
            loadedLibraryPath: appLocalPath);

        Assert.AreEqual(WespAvailability.Available, support.Availability);
        Assert.AreEqual(appLocalPath, support.ClientLibraryPath);
    }
}
