using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Shackles.App.Controls;
using Shackles.App.Models;
using Shackles.App.Views;
using Shackles.ExperimentalSandboxes;

namespace Shackles.App.Tests;

[TestClass]
[DoNotParallelize]
public sealed class ExperimentalWorkspaceLaunchTests
{
    private static readonly string Command = Path.Combine(Environment.SystemDirectory, "cmd.exe");

    [TestMethod]
    public async Task ImmediateExitOfTheFirstLaunchLeavesNoTrackedProcess()
    {
        var exited = ExperimentalTestProcesses.StartExited();
        try
        {
            await SandboxWorkspaceLifecycleTests.OnUi(async () =>
            {
                var launches = new List<ExperimentalSandboxLaunchOptions>();
                using var view = new ExperimentalSandboxWorkspaceView(() => new ExperimentalSandboxManager(
                    () => Support(null),
                    (_, _, launch, _) =>
                    {
                        launches.Add(launch);
                        return ExperimentalTestProcesses.Track(exited);
                    }));
                await view.InitializeAsync();
                var card = AddRestrictedDraft(view);
                Control<TextBox>(view, "ExecutablePathTextBox").Text = $"\"{Command}\"";
                Control<TextBox>(view, "WorkingDirectoryTextBox").Text = $"  \"{Environment.SystemDirectory}\" ";

                Assert.IsNull(await view.LaunchLoadedCardAsync());

                Assert.IsTrue(card.IsActive);
                Assert.AreEqual(Command, launches.Single().FileName);
                Assert.AreEqual(Environment.SystemDirectory, launches.Single().WorkingDirectory);
                await WaitUntil(() => card.MemberCountText == "0 tracked launches");
                StringAssert.StartsWith(
                    Control<TextBlock>(view, "WorkspaceNoticeText").Text,
                    $"Launched PID {exited.Id} without an AppContainer profile.");
                Assert.IsEmpty(await view.CloseAllAsync());
            });
        }
        finally
        {
            ExperimentalTestProcesses.Stop(exited);
        }
    }

    [TestMethod]
    public async Task LaterExitUpdatesTheActiveCardWithoutAManualRefresh()
    {
        var running = ExperimentalTestProcesses.StartRunning();
        try
        {
            await SandboxWorkspaceLifecycleTests.OnUi(async () =>
            {
                using var view = new ExperimentalSandboxWorkspaceView(() => new ExperimentalSandboxManager(
                    () => Support(null),
                    (_, _, _, _) => ExperimentalTestProcesses.Track(running)));
                await view.InitializeAsync();
                var card = AddRestrictedDraft(view);
                Control<TextBox>(view, "ExecutablePathTextBox").Text = Command;

                Assert.IsNull(await view.LaunchLoadedCardAsync());
                Assert.AreEqual("1 tracked launch", card.MemberCountText);

                running.Kill();
                await WaitUntil(() => card.MemberCountText == "0 tracked launches");
                Assert.AreEqual("0", Control<TextBlock>(view, "MemberCountSummaryText").Text);
                Assert.IsEmpty(await view.CloseAllAsync());
            });
        }
        finally
        {
            ExperimentalTestProcesses.Stop(running);
        }
    }

    [TestMethod]
    public async Task QuotedAndTrailingSeparatorRulePathsUpdateTheSameRule()
    {
        var directory = Directory.CreateTempSubdirectory("Shackles-ui-rule-").FullName;
        try
        {
            await SandboxWorkspaceLifecycleTests.OnUi(async () =>
            {
                using var view = new ExperimentalSandboxWorkspaceView(() => new ExperimentalSandboxManager(() => Support(null)));
                await view.InitializeAsync();
                var card = new ExperimentalSandboxCard("Rules");
                Cards(view).Add(card);
                Control<InstanceTabStrip>(view, "SandboxList").SelectedItem = card;
                var path = Control<TextBox>(view, "FileSystemPathTextBox");
                var access = Control<ComboBox>(view, "FileSystemAccessComboBox");
                var add = Control<Button>(view, "AddFileSystemRuleButton");

                path.Text = $" \"{directory}{Path.DirectorySeparatorChar}\" ";
                access.SelectedIndex = 1;
                add.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                var rule = card.Draft.FileRules.Single();
                Assert.AreEqual(directory, rule.Path);
                Assert.AreEqual(1, rule.AccessIndex);
                Layout(view);
                var editor = RuleAccessEditor(view, rule);
                Assert.AreEqual(1, editor.SelectedIndex);

                path.Text = directory.ToUpperInvariant();
                access.SelectedIndex = 2;
                add.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

                Assert.AreSame(rule, card.Draft.FileRules.Single());
                Assert.AreEqual(2, rule.AccessIndex);
                Assert.AreEqual("Deny", rule.AccessSummary);
                Assert.AreEqual(2, editor.SelectedIndex);
                Assert.AreEqual("The existing rule was updated.", Control<TextBlock>(view, "WorkspaceNoticeText").Text);
                Assert.HasCount(1, ExperimentalSandboxWorkspaceView.BuildSandboxOptions(card.Draft).FileSystemRules);
            });
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public async Task UnsupportedPolicyChecksIgnoreRulesThatAreNotSentWithoutAppContainer()
    {
        await SandboxWorkspaceLifecycleTests.OnUi(async () =>
        {
            using var view = new ExperimentalSandboxWorkspaceView(() => new ExperimentalSandboxManager(() => Support(0x1)));
            await view.InitializeAsync();
            var draft = new ExperimentalSandboxDraft
            {
                Name = "Restricted draft",
                UseAppContainer = false,
                ExecutablePath = Command,
                NetworkModeIndex = 2,
                ProxyUrl = "http://127.0.0.1:8080"
            };
            draft.FileRules.Add(new ExperimentalSandboxFileRuleDraft("C:\\Denied", 2));

            Assert.IsTrue(view.ValidateLaunchDraft(draft));

            draft.UseAppContainer = true;
            Assert.IsFalse(view.ValidateLaunchDraft(draft));
            StringAssert.Contains(Control<TextBlock>(view, "WorkspaceNoticeText").Text, "deny rules");

            draft.FileRules.Clear();
            Assert.IsFalse(view.ValidateLaunchDraft(draft));
            StringAssert.Contains(Control<TextBlock>(view, "WorkspaceNoticeText").Text, "proxy");
        });
    }

    [TestMethod]
    public void CloseAndLaunchTextMentionsAProfileOnlyForAppContainerSandboxes()
    {
        Assert.AreEqual("Close 'Plain'?", ExperimentalSandboxWorkspaceView.BuildCloseQuestion("Plain", 0, false));
        Assert.IsFalse(ExperimentalSandboxWorkspaceView.BuildCloseQuestion("Plain", 2, false)
            .Contains("profile", StringComparison.OrdinalIgnoreCase));
        StringAssert.Contains(ExperimentalSandboxWorkspaceView.BuildCloseQuestion("Plain", 2, false), "terminates 2 directly launched processes.");
        Assert.AreEqual(
            "Close 'Isolated' and delete its Windows profile?",
            ExperimentalSandboxWorkspaceView.BuildCloseQuestion("Isolated", 0, true));
        StringAssert.Contains(
            ExperimentalSandboxWorkspaceView.BuildCloseQuestion("Isolated", 1, true),
            "terminates 1 directly launched process and deletes its Windows profile.");

        var launch = new ExperimentalSandboxLaunchResult(42, 0, ["Job note."]);
        Assert.AreEqual(
            "Launched PID 42 without an AppContainer profile. Job note.",
            ExperimentalSandboxWorkspaceView.DescribeLaunch(launch, "Shackles.Experimental.Test", false));
        Assert.AreEqual(
            "Launched PID 42 with AppContainer profile Shackles.Experimental.Test. Job note.",
            ExperimentalSandboxWorkspaceView.DescribeLaunch(launch, "Shackles.Experimental.Test", true));
    }

    private static ExperimentalSandboxSupport Support(ulong? capabilities) => new(
        ExperimentalSandboxAvailability.Available, "Fake support", new Version(10, 0), null,
        true, capabilities.HasValue, capabilities, null, []);

    private static ExperimentalSandboxCard AddRestrictedDraft(ExperimentalSandboxWorkspaceView view)
    {
        var card = new ExperimentalSandboxCard("Restricted draft");
        card.Draft.UseAppContainer = false;
        Cards(view).Add(card);
        Control<InstanceTabStrip>(view, "SandboxList").SelectedItem = card;
        return card;
    }

    private static ComboBox RuleAccessEditor(ExperimentalSandboxWorkspaceView view, ExperimentalSandboxFileRuleDraft rule)
    {
        var container = (ListBoxItem)Control<ListBox>(view, "FileSystemRuleList")
            .ItemContainerGenerator.ContainerFromItem(rule);
        Assert.IsNotNull(container, "The rule row was not generated.");
        return Descendant<ComboBox>(container) ?? throw new AssertFailedException("The rule row has no access editor.");
    }

    private static T? Descendant<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match) { return match; }
            if (Descendant<T>(child) is { } nested) { return nested; }
        }

        return null;
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) { Assert.Fail("Timed out waiting for the workspace to update."); }
            await Task.Delay(20);
        }
    }

    private static ObservableCollection<ExperimentalSandboxCard> Cards(ExperimentalSandboxWorkspaceView view) =>
        (ObservableCollection<ExperimentalSandboxCard>)Control<InstanceTabStrip>(view, "SandboxList").ItemsSource;

    private static void Layout(ExperimentalSandboxWorkspaceView view)
    {
        view.Measure(new Size(952, 650));
        view.Arrange(new Rect(0, 0, 952, 650));
        view.UpdateLayout();
    }

    private static T Control<T>(ExperimentalSandboxWorkspaceView view, string name) where T : class => (T)view.FindName(name);
}
