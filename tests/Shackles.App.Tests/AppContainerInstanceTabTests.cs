using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Shackles.App.Controls;
using Shackles.App.Models;
using Shackles.App.Views;
using Shackles.AppContainers;
using Shackles.AppContainers.Internal;

namespace Shackles.App.Tests;

[TestClass]
[DoNotParallelize]
public sealed class AppContainerInstanceTabTests
{
    [TestMethod]
    public async Task LaunchTrackingExplanationScrollsWithTheSummary()
    {
        await Run(fixture =>
        {
            fixture.Tabs.SelectedItem = fixture.AddDraft("Draft");
            fixture.Layout();
            var summary = Control<ScrollViewer>(fixture.View, "SandboxSummaryScrollViewer");
            Assert.IsTrue(summary.IsAncestorOf(Control<TextBlock>(fixture.View, "LifecycleExplanationText")));
            Assert.IsFalse(summary.IsAncestorOf(Control<Button>(fixture.View, "CreateAndLaunchButton")));
            Assert.IsFalse(summary.IsAncestorOf(Control<Button>(fixture.View, "CloseSandboxButton")));
            return Task.CompletedTask;
        });
    }

    [TestMethod]
    public async Task PreviewEventsRefreshTheDraftHeaderOnce()
    {
        await Run(fixture =>
        {
            var card = fixture.AddDraft("Draft");
            fixture.Tabs.SelectedItem = card;
            var notices = new List<string?>();
            card.PropertyChanged += (_, args) => notices.Add(args.PropertyName);
            Control<TextBox>(fixture.View, "SandboxNameTextBox").Text = "Renamed";
            Assert.AreEqual("Renamed", card.DisplayName);
            Assert.HasCount(4, notices);

            var internet = Control<CheckBox>(fixture.View, "InternetClientCheckBox");
            notices.Clear();
            internet.IsChecked = true;
            Assert.IsTrue(card.Draft.InternetClient);
            StringAssert.Contains(card.PolicySummary, "1 network grant");
            Assert.HasCount(4, notices);
            internet.IsChecked = false;
            Assert.IsFalse(card.Draft.InternetClient);
            return Task.CompletedTask;
        });
    }

    [TestMethod]
    public async Task NewActionReusesTheExistingDraftAndItsEdits()
    {
        await Run(async fixture =>
        {
            fixture.Layout();
            var newButton = (Button)fixture.Tabs.Template.FindName("PART_NewButton", fixture.Tabs);
            newButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var draft = fixture.Cards.Single();
            Control<TextBox>(fixture.View, "SandboxNameTextBox").Text = "Edited draft";
            Control<TextBox>(fixture.View, "ExecutablePathTextBox").Text = "draft.exe";
            var active = fixture.AddActive("Existing sandbox", _ => null);
            fixture.Tabs.SelectedItem = active;

            newButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            Assert.HasCount(2, fixture.Cards);
            Assert.AreSame(draft, fixture.Tabs.SelectedItem);
            Assert.AreEqual("Edited draft", draft.DisplayName);
            Assert.AreEqual("draft.exe", draft.Draft.ExecutablePath);
            Assert.IsTrue(fixture.Tabs.IsNewEnabled);
            Assert.AreEqual("Edited draft", Control<TextBox>(fixture.View, "SandboxNameTextBox").Text);
            await Task.CompletedTask;
        });
    }

    [TestMethod]
    public async Task ClosingABackgroundDraftPreservesTheSelectedSandbox()
    {
        var confirmations = 0;
        await Run(async fixture =>
        {
            var draft = fixture.AddDraft("Draft to discard");
            var profileDeletes = 0;
            var selected = fixture.AddActive("Selected sandbox", _ => { profileDeletes++; return null; });
            fixture.Tabs.SelectedItem = selected;

            fixture.Layout();
            Assert.IsTrue(fixture.Tabs.RequestClose(draft), "The strip must route close to the clicked background card.");
            await Task.CompletedTask;

            Assert.HasCount(1, fixture.Cards);
            Assert.AreSame(selected, fixture.Tabs.SelectedItem);
            Assert.AreEqual("Selected sandbox", Control<TextBlock>(fixture.View, "SandboxHeaderNameText").Text);
            Assert.AreEqual(0, profileDeletes, "Discarding the draft must not clean the selected sandbox.");
            Assert.AreEqual(0, confirmations, "Discarding an uncreated draft does not need native cleanup confirmation.");
        }, (_, _) => { confirmations++; return true; });
    }

    [TestMethod]
    public async Task ClosingABackgroundSandboxConfirmsAndCleansThatTarget()
    {
        var question = string.Empty;
        await Run(async fixture =>
        {
            var profileDeletes = 0;
            var target = fixture.AddActive("Background sandbox", _ => { profileDeletes++; return null; });
            var selected = fixture.AddDraft("Selected draft");
            fixture.Tabs.SelectedItem = selected;

            await fixture.View.CloseSandboxAsync(target);

            StringAssert.Contains(question, "Background sandbox");
            Assert.AreEqual(1, profileDeletes);
            Assert.HasCount(1, fixture.Cards);
            Assert.AreSame(selected, fixture.Tabs.SelectedItem);
            Assert.AreEqual("Selected draft", Control<TextBox>(fixture.View, "SandboxNameTextBox").Text);
            Assert.IsEmpty(fixture.Manager.Sandboxes);
        }, (text, _) => { question = text; return true; });
    }

    [TestMethod]
    public async Task CancelingABackgroundClosePreservesBothTabsAndSelection()
    {
        await Run(async fixture =>
        {
            var profileDeletes = 0;
            var target = fixture.AddActive("Background sandbox", _ => { profileDeletes++; return null; });
            var selected = fixture.AddDraft("Selected draft");
            fixture.Tabs.SelectedItem = selected;

            await fixture.View.CloseSandboxAsync(target);

            Assert.HasCount(2, fixture.Cards);
            Assert.AreSame(selected, fixture.Tabs.SelectedItem);
            Assert.AreEqual(0, profileDeletes);
            Assert.IsFalse(target.Sandbox!.IsClosed);
        }, (_, _) => false);
    }

    [TestMethod]
    public async Task FailedBackgroundCleanupKeepsItsTabAndRetriesOnlyThatSandbox()
    {
        var reportedWarnings = new List<string>();
        await Run(async fixture =>
        {
            var attempts = 0;
            var target = fixture.AddActive("Background sandbox", _ => ++attempts == 1 ? "Profile is temporarily busy." : null);
            var selected = fixture.AddDraft("Selected draft");
            fixture.Tabs.SelectedItem = selected;

            await fixture.View.CloseSandboxAsync(target);

            Assert.HasCount(2, fixture.Cards);
            Assert.AreEqual("CLEANUP NEEDED", target.StateBadge);
            Assert.AreSame(selected, fixture.Tabs.SelectedItem);
            Assert.HasCount(1, reportedWarnings);
            Assert.AreSame(target.Sandbox, fixture.Manager.Sandboxes.Single());
            Assert.IsTrue(Control<Button>(fixture.View, "CreateAndLaunchButton").IsEnabled,
                "The selected draft remains editable after cleanup of another tab fails.");

            await fixture.View.CloseSandboxAsync(target);

            Assert.HasCount(1, fixture.Cards);
            Assert.AreSame(selected, fixture.Tabs.SelectedItem);
            Assert.AreEqual(2, attempts);
            Assert.IsEmpty(fixture.Manager.Sandboxes);
            fixture.View.Dispose();
            Assert.AreEqual(2, attempts, "Completed tab cleanup must not repeat during workspace disposal.");
        }, reportCleanupWarnings: warnings => reportedWarnings.AddRange(warnings));
    }

    [TestMethod]
    public async Task BusyCleanupDisablesTabActionsAndIgnoresAnotherClose()
    {
        await Run(async fixture =>
        {
            using var release = new ManualResetEventSlim();
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var target = fixture.AddActive("Closing sandbox", _ =>
            {
                started.SetResult();
                release.Wait();
                return null;
            });
            var selected = fixture.AddDraft("Selected draft");
            fixture.Tabs.SelectedItem = selected;
            var closing = fixture.View.CloseSandboxAsync(target);
            try
            {
                await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.IsTrue(fixture.View.IsBusy);
                Assert.IsFalse(fixture.Tabs.IsEnabled);
                Assert.IsFalse(fixture.Tabs.IsNewEnabled);
                Assert.IsFalse(Control<Button>(fixture.View, "EmptyNewSandboxButton").IsEnabled);
                await fixture.View.CloseSandboxAsync(selected);
                Assert.HasCount(2, fixture.Cards);
            }
            finally { release.Set(); }

            await closing;
            Assert.IsFalse(fixture.View.IsBusy);
            Assert.IsTrue(fixture.Tabs.IsEnabled);
            Assert.IsTrue(fixture.Tabs.IsNewEnabled);
            Assert.AreSame(selected, fixture.Tabs.SelectedItem);
        });
    }

    [TestMethod]
    public async Task ClosingSelectedAndLastTabsSelectsANeighborThenShowsTheEmptyState()
    {
        await Run(async fixture =>
        {
            var target = fixture.AddActive("Selected sandbox", _ => null);
            var neighbor = fixture.AddDraft("Neighbor draft");
            fixture.Tabs.SelectedItem = target;

            await fixture.View.CloseSandboxAsync(target);
            Assert.AreSame(neighbor, fixture.Tabs.SelectedItem);
            Assert.AreEqual("Neighbor draft", Control<TextBlock>(fixture.View, "SandboxHeaderNameText").Text);

            await fixture.View.CloseSandboxAsync(neighbor);
            Assert.IsEmpty(fixture.Cards);
            Assert.IsNull(fixture.Tabs.SelectedItem);
            Assert.AreEqual(Visibility.Visible, Control<Border>(fixture.View, "EmptyEditorState").Visibility);
            Assert.IsTrue(fixture.Tabs.IsNewEnabled);
        });
    }

    [TestMethod]
    public async Task HorizontalTabsAndSelectedEditorUseTheFullWorkspaceWidth()
    {
        await Run(fixture =>
        {
            var draft = fixture.AddDraft("Layout draft");
            fixture.Tabs.SelectedItem = draft;
            fixture.Layout();
            var editor = Control<Grid>(fixture.View, "SandboxEditorHost");

            Assert.AreEqual(fixture.View.ActualWidth, fixture.Tabs.ActualWidth, 1);
            Assert.AreEqual(fixture.View.ActualWidth, editor.ActualWidth, 1);
            Assert.AreEqual(0d, editor.TranslatePoint(new Point(), fixture.View).X, 1);
            Assert.IsTrue(editor.TranslatePoint(new Point(), fixture.View).Y >
                          fixture.Tabs.TranslatePoint(new Point(), fixture.View).Y + fixture.Tabs.ActualHeight);
            Assert.IsNotNull(fixture.Tabs.ItemTemplate);
            return Task.CompletedTask;
        });
    }

    [TestMethod]
    public async Task LoadingAndInitializationFailureAreVisibleWhenNoTabIsSelected()
    {
        await SandboxWorkspaceLifecycleTests.OnUi(async () =>
        {
            using var release = new ManualResetEventSlim();
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var view = new AppContainerWorkspaceView(() =>
            {
                started.SetResult();
                release.Wait();
                throw new IOException("Recovery could not read the saved session.");
            });
            var initializing = view.InitializeAsync();
            try
            {
                await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.AreEqual(Visibility.Visible, Control<Border>(view, "EmptyWorkspaceNotice").Visibility);
                StringAssert.Contains(Control<TextBlock>(view, "EmptyWorkspaceNoticeText").Text, "Loading");
                Assert.IsFalse(Control<InstanceTabStrip>(view, "SandboxList").IsNewEnabled);
                Assert.AreEqual(Visibility.Collapsed, Control<Border>(view, "WorkspaceNotice").Visibility);
            }
            finally { release.Set(); }

            await initializing;
            Assert.IsFalse(view.IsBusy);
            Assert.AreEqual(Visibility.Visible, Control<Border>(view, "EmptyWorkspaceNotice").Visibility);
            StringAssert.Contains(Control<TextBlock>(view, "EmptyWorkspaceNoticeText").Text, "Recovery could not read");
            Assert.IsFalse(Control<InstanceTabStrip>(view, "SandboxList").IsNewEnabled);
        });
    }

    [TestMethod]
    public async Task RecoveryWarningsAreVisibleBeforeTheFirstDraft()
    {
        var directory = Directory.CreateTempSubdirectory("Shackles-app-tab-notice-").FullName;
        try
        {
            var journalFileName = $"Shackles.{Guid.NewGuid():N}.json";
            File.WriteAllText(Path.Combine(directory, journalFileName), "{ invalid journal }");
            await SandboxWorkspaceLifecycleTests.OnUi(async () =>
            {
                AppContainerManager? manager = null;
                using var view = new AppContainerWorkspaceView(() => manager = new AppContainerManager(directory, new FakeBfs()));
                await view.InitializeAsync();

                Assert.IsNotNull(manager);
                Assert.HasCount(1, manager.RecoveryResult.Warnings, "The fixture must exercise the recovery-warning path.");
                Assert.AreEqual(Visibility.Visible, Control<Border>(view, "EmptyWorkspaceNotice").Visibility);
                StringAssert.Contains(Control<TextBlock>(view, "EmptyWorkspaceNoticeText").Text, journalFileName);
                Assert.AreEqual(manager.RecoveryResult.Warnings.Single(),
                    Control<TextBlock>(view, "EmptyWorkspaceNoticeText").ToolTip);
                Assert.IsTrue(Control<InstanceTabStrip>(view, "SandboxList").IsNewEnabled);
                Assert.AreEqual(Visibility.Collapsed, Control<Border>(view, "WorkspaceNotice").Visibility);
            });
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [TestMethod]
    public async Task SelectingATabMovesTheNoticeIntoItsSummaryWithoutDuplicatingIt()
    {
        await Run(async fixture =>
        {
            Assert.AreEqual(Visibility.Visible, Control<Border>(fixture.View, "EmptyWorkspaceNotice").Visibility);
            var draft = fixture.AddDraft("Selected draft");
            fixture.Tabs.SelectedItem = draft;

            Assert.AreEqual(Visibility.Collapsed, Control<Border>(fixture.View, "EmptyWorkspaceNotice").Visibility);
            Assert.AreEqual(Visibility.Visible, Control<Border>(fixture.View, "WorkspaceNotice").Visibility);
            Assert.IsFalse(string.IsNullOrWhiteSpace(Control<TextBlock>(fixture.View, "WorkspaceNoticeText").Text));

            await fixture.View.CloseSandboxAsync(draft);
            Assert.AreEqual(Visibility.Visible, Control<Border>(fixture.View, "EmptyWorkspaceNotice").Visibility);
            Assert.AreEqual(Visibility.Collapsed, Control<Border>(fixture.View, "WorkspaceNotice").Visibility);
        });
    }

    [TestMethod]
    public async Task CleanupThatFinishedBeforeTheViewSubscribedIsReportedOnce()
    {
        var reports = new List<IReadOnlyList<string>>();
        await Run(async fixture =>
        {
            var executable = Path.Combine(fixture.JournalDirectory, "tool.exe");
            File.WriteAllText(executable, string.Empty);
            var identity = new AppContainerIdentity($"Shackles.{Guid.NewGuid():N}", "S-1-15-2-1", []);
            var sandbox = new AppContainerSandbox(identity, [], new AppContainerSandboxOptions
            {
                DisplayName = "Early exit",
                FileSystemPolicyBackend = AppContainerFileSystemPolicyBackend.BrokeredFileSystem
            }, CleanupJournal.Create(fixture.JournalDirectory, identity, "Early exit",
                AppContainerFileSystemPolicyBackend.BrokeredFileSystem),
                new FakeBfs { ClearWarning = "Simulated BFS cleanup failure." }, _ => null,
                (_, _) => throw new InvalidOperationException("Simulated launch failure."));
            fixture.Manager.TrackSandbox(sandbox);
            var launch = new AppContainerLaunchOptions(executable);
            Assert.ThrowsExactly<InvalidOperationException>(() => sandbox.Launch(launch));
            var card = fixture.AddDraft("Early exit");
            fixture.Tabs.SelectedItem = card;

            fixture.View.AttachCreatedSandbox(card, sandbox);
            fixture.View.ReportMissedResourcePolicyCleanup(card);
            Assert.HasCount(1, reports, "A release that finished before subscription must still be reported.");

            Assert.ThrowsExactly<InvalidOperationException>(() => sandbox.Launch(launch));
            fixture.View.ReportMissedResourcePolicyCleanup(card);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            fixture.View.ReportMissedResourcePolicyCleanup(card);

            Assert.HasCount(2, reports, "The event and the direct check must not report the same release twice.");
            Assert.IsTrue(reports.All(warnings => warnings.Single() == "Simulated BFS cleanup failure."));
        }, reportIdleCleanupWarnings: reports.Add);
    }

    [TestMethod]
    public async Task FileGrantPathsAreUnquotedTrimmedAndDeduplicated()
    {
        await Run(fixture =>
        {
            var card = fixture.AddDraft("Draft");
            fixture.Tabs.SelectedItem = card;
            var folder = Directory.CreateDirectory(Path.Combine(fixture.JournalDirectory, "granted")).FullName;
            var pathBox = Control<TextBox>(fixture.View, "FileSystemPathTextBox");
            var add = FindButton(fixture.View, "_Add path");

            pathBox.Text = $" \"{folder}{Path.DirectorySeparatorChar}\" ";
            Click(add);
            pathBox.Text = folder;
            Click(add);

            Assert.AreEqual(folder, card.Draft.FileGrants.Single().Path);
            StringAssert.Contains(Control<TextBlock>(fixture.View, "WorkspaceNoticeText").Text, "already");
            return Task.CompletedTask;
        });
    }

    [TestMethod]
    public async Task RegistryGrantPathsAreValidatedCanonicalizedAndDeduplicated()
    {
        await Run(fixture =>
        {
            var card = fixture.AddDraft("Draft");
            fixture.Tabs.SelectedItem = card;
            var keyBox = Control<TextBox>(fixture.View, "RegistryKeyTextBox");
            var notice = Control<TextBlock>(fixture.View, "WorkspaceNoticeText");
            var add = FindButton(fixture.View, "_Add key");

            keyBox.Text = @"Computer\HKEY_CURRENT_USER\Software\";
            Click(add);
            Assert.AreEqual(@"HKEY_CURRENT_USER\Software", card.Draft.RegistryGrants.Single().Path);

            keyBox.Text = @"hkcu\Software";
            Click(add);
            StringAssert.Contains(notice.Text, "already");

            keyBox.Text = $@"HKCU\Software\Shackles.Tests.Missing.{Guid.NewGuid():N}";
            Click(add);
            StringAssert.Contains(notice.Text, "does not exist");

            keyBox.Text = "HKCU";
            Click(add);
            StringAssert.Contains(notice.Text, "cannot be granted");

            Assert.HasCount(1, card.Draft.RegistryGrants);
            return Task.CompletedTask;
        });
    }

    [TestMethod]
    public void LaunchOptionsUseUnquotedPaths()
    {
        var draft = new AppContainerSandboxDraft
        {
            ExecutablePath = " \"C:\\Tools\\app.exe\" ",
            WorkingDirectory = "\"C:\\Work\""
        };

        var options = AppContainerWorkspaceView.BuildLaunchOptions(draft);
        Assert.AreEqual(@"C:\Tools\app.exe", options.FileName);
        Assert.AreEqual(@"C:\Work", options.WorkingDirectory);

        draft.WorkingDirectory = "\"\"";
        Assert.IsNull(AppContainerWorkspaceView.BuildLaunchOptions(draft).WorkingDirectory);
    }

    [TestMethod]
    public async Task CloseAllWarningsNameTheSandboxWithoutTheWorkspacePrefix()
    {
        await Run(async fixture =>
        {
            fixture.AddActive("Retained sandbox", _ => "Profile is temporarily busy.");

            var warnings = await fixture.View.CloseAllAsync();

            Assert.IsNotEmpty(warnings);
            Assert.IsTrue(warnings.All(warning => warning.StartsWith("Sandbox 'Retained sandbox': ", StringComparison.Ordinal)),
                string.Join(Environment.NewLine, warnings));
        });
    }

    [TestMethod]
    public async Task CustomCapabilitiesAreValidatedAndAddedToTheSandboxOptions()
    {
        await Run(fixture =>
        {
            var card = fixture.AddDraft("Draft");
            fixture.Tabs.SelectedItem = card;
            Control<CheckBox>(fixture.View, "PicturesLibraryCheckBox").IsChecked = true;
            var custom = Control<TextBox>(fixture.View, "CustomCapabilitiesTextBox");

            custom.Text = " documentsLibrary \r\n\r\npicturesLibrary\r\nDocumentsLibrary";

            CollectionAssert.AreEqual(ExpectedCapabilities,
                AppContainerWorkspaceView.BuildSandboxOptions(card.Draft).CapabilityNames.ToArray());
            Assert.AreEqual("1 curated, 2 custom", Control<TextBlock>(fixture.View, "CapabilitiesSummaryText").Text);

            custom.Text = "documentsLibrary\r\nnot a capability";
            Click(Control<Button>(fixture.View, "CreateAndLaunchButton"));

            StringAssert.Contains(Control<TextBlock>(fixture.View, "WorkspaceNoticeText").Text,
                "'not a capability' is not a valid capability name");
            Assert.AreSame(Control<TabItem>(fixture.View, "CapabilitiesTab"),
                Control<TabControl>(fixture.View, "SharedAccessTabs").SelectedItem);
            Assert.IsEmpty(fixture.Manager.Sandboxes);
            return Task.CompletedTask;
        });
    }

    private static readonly string[] ExpectedCapabilities = ["picturesLibrary", "documentsLibrary"];

    private static Task Run(
        Func<WorkspaceFixture, Task> action,
        Func<string, MessageBoxImage, bool>? confirmSandboxClose = null,
        Action<IReadOnlyList<string>>? reportCleanupWarnings = null,
        Action<IReadOnlyList<string>>? reportIdleCleanupWarnings = null) =>
        SandboxWorkspaceLifecycleTests.OnUi(async () =>
        {
            using var fixture = new WorkspaceFixture(confirmSandboxClose, reportCleanupWarnings, reportIdleCleanupWarnings);
            await fixture.View.InitializeAsync();
            await action(fixture);
        });

    private static T Control<T>(AppContainerWorkspaceView view, string name) where T : class => (T)view.FindName(name);

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    private static Button FindButton(DependencyObject root, string content) =>
        FindButtonOrNull(root, content) ?? throw new AssertFailedException($"No '{content}' button was found.");

    private static Button? FindButtonOrNull(DependencyObject parent, string content)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            if (child is Button { Content: string text } button && text == content)
            {
                return button;
            }

            if (FindButtonOrNull(child, content) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }

    private sealed class WorkspaceFixture : IDisposable
    {
        private readonly string _directory = Directory.CreateTempSubdirectory("Shackles-app-tabs-").FullName;
        private readonly FakeBfs _bfs = new();

        internal WorkspaceFixture(
            Func<string, MessageBoxImage, bool>? confirmSandboxClose,
            Action<IReadOnlyList<string>>? reportCleanupWarnings,
            Action<IReadOnlyList<string>>? reportIdleCleanupWarnings)
        {
            Manager = new AppContainerManager(_directory, _bfs);
            View = new AppContainerWorkspaceView(() => Manager,
                confirmSandboxClose ?? ((_, _) => true), reportCleanupWarnings ?? (_ => { }),
                reportIdleCleanupWarnings ?? (_ => { }));
            Tabs = Control<InstanceTabStrip>(View, "SandboxList");
            Cards = (ObservableCollection<AppContainerSandboxCard>)Tabs.ItemsSource;
        }

        internal string JournalDirectory => _directory;

        internal AppContainerManager Manager { get; }
        internal AppContainerWorkspaceView View { get; }
        internal InstanceTabStrip Tabs { get; }
        internal ObservableCollection<AppContainerSandboxCard> Cards { get; }

        internal void Layout()
        {
            View.ApplyTemplate();
            View.Measure(new Size(1040, 700));
            View.Arrange(new Rect(0, 0, 1040, 700));
            View.UpdateLayout();
            Tabs.ApplyTemplate();
            Tabs.UpdateLayout();
        }

        internal AppContainerSandboxCard AddDraft(string name)
        {
            var card = new AppContainerSandboxCard(name);
            Cards.Add(card);
            return card;
        }

        internal AppContainerSandboxCard AddActive(string name, Func<string, string?> deleteProfile)
        {
            var identity = new AppContainerIdentity($"Shackles.{Guid.NewGuid():N}", "S-1-15-2-1", []);
            var journal = CleanupJournal.Create(_directory, identity, name);
            var sandbox = new AppContainerSandbox(identity, [], new AppContainerSandboxOptions { DisplayName = name },
                journal, _bfs, deleteProfile);
            Manager.TrackSandbox(sandbox);
            var card = new AppContainerSandboxCard(name);
            card.Attach(sandbox);
            Cards.Add(card);
            return card;
        }

        public void Dispose()
        {
            View.Dispose();
            Directory.Delete(_directory, recursive: true);
        }
    }

    private sealed class FakeBfs : IBrokeredFileSystemConfigurator
    {
        public BrokeredFileSystemSupport Support { get; } = new(BrokeredFileSystemAvailability.Available,
            "Fake policy backend", new Version(10, 0), null, null, false, []);
        internal string? ClearWarning { get; init; }
        public void AddPolicy(string appContainerName, TrackedAclGrant grant) { }
        public string? TryClearPolicy(string appContainerName) => ClearWarning;
    }
}
