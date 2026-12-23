using System.IO;
using System.Windows.Controls;
using Shackles.App.Views;
using Shackles.Wesp;

namespace Shackles.App.Tests;

[TestClass]
public sealed class WespWorkspaceInputTests
{
    private readonly List<string> _temporaryDirectories = [];

    [TestCleanup]
    public void Cleanup()
    {
        foreach (var directory in _temporaryDirectories)
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [TestMethod]
    public void QuotedFolderAndWorkingDirectoryPathsAreAccepted()
    {
        var directory = CreateTemporaryDirectory();

        Assert.IsNull(WespWorkspaceView.NormalizeFolderInput($"  \"{directory}\\\"  ", out var folder));
        Assert.AreEqual(directory, folder);
        Assert.IsNull(WespWorkspaceView.NormalizeWorkingDirectoryInput($"\"{directory}\"", out var workingDirectory));
        Assert.AreEqual(directory, workingDirectory);
    }

    [TestMethod]
    public void BlankWorkingDirectoryMeansTheRootFolder()
    {
        Assert.IsNull(WespWorkspaceView.NormalizeWorkingDirectoryInput("  ", out var workingDirectory));
        Assert.IsNull(workingDirectory);
        Assert.IsNull(WespWorkspaceView.NormalizeWorkingDirectoryInput("\"\"", out workingDirectory));
        Assert.IsNull(workingDirectory);
    }

    [TestMethod]
    public void MissingFoldersAreRejected()
    {
        var missing = Path.Combine(CreateTemporaryDirectory(), "missing");

        Assert.AreEqual("The folder does not exist.", WespWorkspaceView.NormalizeFolderInput(missing, out _));
        Assert.AreEqual(
            "The working directory does not exist.",
            WespWorkspaceView.NormalizeWorkingDirectoryInput(missing, out var workingDirectory));
        Assert.IsNull(workingDirectory);
        Assert.AreEqual("Enter or choose a folder first.", WespWorkspaceView.NormalizeFolderInput("\"\"", out _));
    }

    [TestMethod]
    public void QuotedRootExecutableIsAccepted()
    {
        var executable = Path.Combine(Environment.SystemDirectory, "cmd.exe");

        Assert.IsNull(WespWorkspaceView.NormalizeExecutableInput($"\"{executable}\" ", out var path));
        Assert.AreEqual(executable, path, ignoreCase: true);
    }

    [TestMethod]
    [DataRow("install.bat")]
    [DataRow("install.CMD")]
    public void BatchScriptRootsAreRejected(string fileName)
    {
        var script = Path.Combine(CreateTemporaryDirectory(), fileName);
        File.WriteAllText(script, "@echo off");

        var error = WespWorkspaceView.NormalizeExecutableInput($"\"{script}\"", out _);

        Assert.IsNotNull(error);
        StringAssert.Contains(error, "cmd.exe");
    }

    [TestMethod]
    [DataRow("powershell.exe ", "powershell.exe")]
    [DataRow("  powershell.exe  ", "powershell.exe")]
    [DataRow(@"""C:\Program Files\Tools\utility.exe""", "utility.exe")]
    [DataRow(@"C:\Program Files\Tools\utility.exe  ", "utility.exe")]
    public void ChildExecutableNamesTolerateQuotesAndSurroundingSpaces(string input, string expected)
    {
        Assert.IsNull(WespWorkspaceView.NormalizeChildExecutableInput(input, out var imageName));
        Assert.AreEqual(expected, imageName);
    }

    [TestMethod]
    [DataRow(@"tools\bad.exe")]
    [DataRow(@"""C:\one.exe"" ""D:\two.exe""")]
    [DataRow("bad?.exe")]
    [DataRow("bad.exe.")]
    public void InvalidChildExecutableNamesAreRejected(string input)
    {
        Assert.IsNotNull(WespWorkspaceView.NormalizeChildExecutableInput(input, out _));
    }

    [TestMethod]
    [DataRow("=cmd|' /C calc'!A0", "'=cmd|' /C calc'!A0")]
    [DataRow("+SUM(1,1)", "'+SUM(1,1)")]
    [DataRow("-2+3", "'-2+3")]
    [DataRow("@SUM(A1)", "'@SUM(A1)")]
    [DataRow("\t=1", "\"'\t=1\"")]
    [DataRow(@"C:\Tools\app.exe", @"C:\Tools\app.exe")]
    [DataRow("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [DataRow("", "")]
    public void TsvFieldsCannotBecomeSpreadsheetFormulas(string value, string expected)
    {
        Assert.AreEqual(expected, WespWorkspaceView.EscapeTsvField(value));
    }

    [TestMethod]
    public void FailedExportLeavesTheExistingLogIntact()
    {
        var directory = CreateTemporaryDirectory();
        var path = Path.Combine(directory, "activity.tsv");
        File.WriteAllText(path, "previous log");

        _ = Assert.ThrowsExactly<InvalidOperationException>(() =>
            WespWorkspaceView.WriteFileAtomically(path, writer =>
            {
                writer.WriteLine("partial");
                throw new InvalidOperationException("export failed");
            }));

        Assert.AreEqual("previous log", File.ReadAllText(path));
        Assert.HasCount(1, Directory.GetFiles(directory));
    }

    [TestMethod]
    public void SuccessfulExportReplacesTheExistingLog()
    {
        var directory = CreateTemporaryDirectory();
        var path = Path.Combine(directory, "activity.tsv");
        File.WriteAllText(path, "previous log that is longer than the replacement");

        WespWorkspaceView.WriteFileAtomically(path, writer => writer.Write("new"));

        Assert.AreEqual("new", File.ReadAllText(path));
        Assert.HasCount(1, Directory.GetFiles(directory));
    }

    [TestMethod]
    public void ActivityLogNamesTheProcessRoleAndNeutralizesFreeText()
    {
        var rows = new[]
        {
            WespWorkspaceView.CreateActivityRow(new WespActivity(
                DateTimeOffset.Parse("2026-12-22T10:00:00+00:00", System.Globalization.CultureInfo.InvariantCulture),
                WespActivityKind.Blocked,
                WespActivityResourceKind.Process,
                "Child application launch blocked",
                "=evil.exe",
                @"C:\Tools\=evil.exe",
                "=evil.exe",
                501,
                EventId: 9)
            {
                ProcessRole = WespActivityProcessRole.NewProcess,
                CreatorProcessName = "=launcher.exe",
                CreatorProcessId = 400
            }),
            WespWorkspaceView.CreateActivityRow(new WespActivity(
                DateTimeOffset.Parse("2026-12-22T10:00:01+00:00", System.Globalization.CultureInfo.InvariantCulture),
                WespActivityKind.Blocked,
                WespActivityResourceKind.Process,
                "Child application launch blocked",
                "other.exe",
                @"C:\Tools\other.exe",
                "other.exe",
                502,
                EventId: 10)
            {
                ProcessRole = WespActivityProcessRole.NewProcess
            })
        };
        using var writer = new StringWriter();

        WespWorkspaceView.WriteActivityLog(
            writer,
            rows,
            context: null,
            "Listening. Activity loss since the session started: 1 entry could not be decoded.",
            DateTimeOffset.UnixEpoch);
        var lines = writer.ToString().Split(Environment.NewLine);

        Assert.AreEqual("Format version\t3", lines[1]);
        StringAssert.StartsWith(lines[3], "Activity capture\tListening. Activity loss");
        var header = lines.Single(line => line.StartsWith("ObservedAt\t", StringComparison.Ordinal)).Split('\t');
        var row = lines.Single(line => line.Contains("\t501\t", StringComparison.Ordinal)).Split('\t');
        Assert.AreEqual("NewProcess", row[Array.IndexOf(header, "ProcessRole")]);
        Assert.AreEqual("'=evil.exe", row[Array.IndexOf(header, "ProcessName")]);
        Assert.AreEqual("'=launcher.exe", row[Array.IndexOf(header, "CreatorProcessName")]);
        Assert.AreEqual("400", row[Array.IndexOf(header, "CreatorProcessId")]);
        Assert.AreEqual("'=evil.exe", row[Array.IndexOf(header, "ConfiguredRule")]);
        var withoutCreator = lines.Single(line => line.Contains("\t502\t", StringComparison.Ordinal)).Split('\t');
        Assert.AreEqual(string.Empty, withoutCreator[Array.IndexOf(header, "CreatorProcessName")]);
        Assert.AreEqual(string.Empty, withoutCreator[Array.IndexOf(header, "CreatorProcessId")]);
    }

    [TestMethod]
    public void ChildLaunchRowsWithoutACreatorAreLabeledAsTheChildProcess()
    {
        var blocked = WespWorkspaceView.CreateActivityRow(Activity(WespActivityKind.Blocked, WespActivityProcessRole.NewProcess));
        var started = WespWorkspaceView.CreateActivityRow(Activity(WespActivityKind.ProcessStarted, WespActivityProcessRole.NewProcess));
        var actor = WespWorkspaceView.CreateActivityRow(Activity(WespActivityKind.Blocked, WespActivityProcessRole.Actor));

        Assert.AreEqual("Blocked child: child.exe · PID 77", blocked.Process);
        Assert.AreEqual(@"Target: C:\Tools\child.exe", blocked.Target);
        Assert.AreEqual("Child process: child.exe · PID 77", started.Process);
        Assert.AreEqual("Process: child.exe · PID 77", actor.Process);
    }

    [TestMethod]
    public void ChildLaunchRowsWithACreatorNameTheCreatorAndTheChild()
    {
        var blocked = WespWorkspaceView.CreateActivityRow(
            Activity(WespActivityKind.Blocked, WespActivityProcessRole.NewProcess) with
            {
                CreatorProcessName = "Cursor.exe",
                CreatorProcessId = 4120
            });
        var started = WespWorkspaceView.CreateActivityRow(
            Activity(WespActivityKind.ProcessStarted, WespActivityProcessRole.NewProcess) with
            {
                CreatorProcessName = "Unknown process",
                CreatorProcessId = 4120
            });

        Assert.AreEqual("Process: Cursor.exe · PID 4120", blocked.Process);
        Assert.AreEqual(@"Blocked child: C:\Tools\child.exe · PID 77", blocked.Target);
        Assert.AreEqual("Process: Unknown process · PID 4120", started.Process);
        Assert.AreEqual(@"Child process: C:\Tools\child.exe · PID 77", started.Target);
    }

    [TestMethod]
    public void CreatorIsIgnoredForRowsThatAreNotChildLaunches()
    {
        var actor = WespWorkspaceView.CreateActivityRow(
            Activity(WespActivityKind.Blocked, WespActivityProcessRole.Actor) with
            {
                CreatorProcessName = "Cursor.exe",
                CreatorProcessId = 4120
            });

        Assert.IsFalse(actor.HasCreator);
        Assert.AreEqual("Process: child.exe · PID 77", actor.Process);
        Assert.AreEqual(@"Target: C:\Tools\child.exe", actor.Target);
    }

    [TestMethod]
    public async Task LaunchElevatedIsOffByDefault()
    {
        await SandboxWorkspaceLifecycleTests.OnUi(() =>
        {
            using var view = new WespWorkspaceView();
            var checkBox = (CheckBox)view.FindName("LaunchElevatedCheckBox");

            Assert.IsFalse(checkBox.IsChecked);
            StringAssert.Contains(checkBox.Content?.ToString(), "administrator token");
            return Task.CompletedTask;
        });
    }

    private static WespActivity Activity(WespActivityKind kind, WespActivityProcessRole role) =>
        new(
            DateTimeOffset.UnixEpoch,
            kind,
            WespActivityResourceKind.Process,
            "Child application",
            string.Empty,
            @"C:\Tools\child.exe",
            "child.exe",
            77,
            EventId: 1)
        {
            ProcessRole = role
        };

    private string CreateTemporaryDirectory()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "Shackles.App.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        _temporaryDirectories.Add(directory);
        return directory;
    }
}
