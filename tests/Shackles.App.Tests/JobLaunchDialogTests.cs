using Shackles.App.Dialogs;

namespace Shackles.App.Tests;

[TestClass]
public sealed class JobLaunchDialogTests
{
    [TestMethod]
    [DataRow(@"C:\Tools\build.bat")]
    [DataRow(@"C:\Tools\build.CMD")]
    [DataRow(@"C:\Tools\build.cmd.")]
    [DataRow(@"C:\Tools\build.bat ")]
    [DataRow(@"C:\Tools\build.cmd. . ")]
    public void BatchScriptsAreRecognizedTheWayWindowsResolvesTheName(string path)
    {
        Assert.IsTrue(LaunchProcessDialog.IsBatchScript(path));
    }

    [TestMethod]
    [DataRow(@"C:\Tools\build.exe")]
    [DataRow(@"C:\Tools\build.bat.exe")]
    [DataRow(@"C:\Tools\batch")]
    [DataRow(@"C:\Tools\cmd")]
    public void ExecutablesAreNotTreatedAsBatchScripts(string path)
    {
        Assert.IsFalse(LaunchProcessDialog.IsBatchScript(path));
    }
}
