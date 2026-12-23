using Shackles.App.Dialogs;
using Shackles.App.Models;
using Shackles.App.ViewModels;

namespace Shackles.App.Tests;

[TestClass]
public sealed class JobProcessListTests
{
    private const string ShacklesPath = "C:\\Program Files\\Shackles\\Shackles.exe";
    private const long SnapshotStarted = 1_000;

    [TestMethod]
    public void ProcessThatPredatesTheSnapshotKeepsItsVerifiedIdentityAndImagePath()
    {
        var entry = MainViewModel.CreateProcessEntry(
            42,
            "notepad",
            1,
            4096,
            new ProcessIdentityCaptureResult(SnapshotStarted - 1, null, "C:\\Windows\\System32\\notepad.exe"),
            isCurrentProcess: false,
            SnapshotStarted);

        Assert.IsTrue(entry.IsAssignable);
        Assert.AreEqual(SnapshotStarted - 1, entry.CreationTimeUtcFileTime);
        Assert.AreEqual("C:\\Windows\\System32\\notepad.exe", entry.ImagePath);
    }

    [TestMethod]
    public void ProcessCreatedAfterTheSnapshotStartedIsNotAssignable()
    {
        var entry = MainViewModel.CreateProcessEntry(
            42,
            "notepad",
            1,
            4096,
            new ProcessIdentityCaptureResult(SnapshotStarted, null, "C:\\Tools\\other.exe"),
            isCurrentProcess: false,
            SnapshotStarted);

        Assert.IsFalse(entry.IsAssignable);
        Assert.IsNull(entry.CreationTimeUtcFileTime);
        Assert.IsNull(entry.ImagePath);
        StringAssert.Contains(entry.AssignmentHint, "started after the process list was read");
    }

    [TestMethod]
    public void FailedIdentityCaptureIsPreserved()
    {
        var failure = new ProcessIdentityQueryFailure("OpenProcess", 5, "Access is denied.");

        var entry = MainViewModel.CreateProcessEntry(
            4,
            "System",
            0,
            4096,
            new ProcessIdentityCaptureResult(null, failure),
            isCurrentProcess: false,
            SnapshotStarted);

        Assert.IsFalse(entry.IsAssignable);
        Assert.AreSame(failure, entry.IdentityQueryFailure);
    }

    [TestMethod]
    public void OtherInstancesAreMatchedByFullPathOnly()
    {
        Assert.IsTrue(RunningProcessPickerDialog.IsOtherShacklesInstance(Entry("Shackles", ShacklesPath), ShacklesPath));
        Assert.IsTrue(RunningProcessPickerDialog.IsOtherShacklesInstance(Entry("Shackles", ShacklesPath.ToUpperInvariant()), ShacklesPath));
        Assert.IsFalse(RunningProcessPickerDialog.IsOtherShacklesInstance(Entry("Shackles", "C:\\Elsewhere\\Shackles.exe"), ShacklesPath));
        Assert.IsFalse(RunningProcessPickerDialog.IsOtherShacklesInstance(Entry("Shackles", null), ShacklesPath));
    }

    [TestMethod]
    public void DotnetHostedInstanceDoesNotExcludeOtherDotnetProcesses()
    {
        const string dotnet = "C:\\Program Files\\dotnet\\dotnet.exe";

        Assert.IsFalse(RunningProcessPickerDialog.IsOtherShacklesInstance(Entry("dotnet", dotnet), dotnet));
        Assert.IsFalse(RunningProcessPickerDialog.IsOtherShacklesInstance(Entry("Shackles", ShacklesPath), dotnet));
    }

    private static ProcessEntry Entry(string name, string? imagePath) =>
        new(42, name, imagePath, 1, 4096, 100, null, IsCurrentProcess: false);
}
