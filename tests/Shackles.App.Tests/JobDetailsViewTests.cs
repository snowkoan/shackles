using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Shackles.App.Models;
using Shackles.App.Services;
using Shackles.App.ViewModels;
using Shackles.App.Views;

namespace Shackles.App.Tests;

[TestClass]
[DoNotParallelize]
public sealed class JobDetailsViewTests
{
    [TestMethod]
    public async Task UnverifiedJobKeepsOverviewUsableAndDisablesOnlyEditableTabs()
    {
        await SandboxWorkspaceLifecycleTests.OnUi(async () =>
        {
            using var job = new JobViewModel(new ViewSession(), JobCapabilitySet.Unavailable("test"), 1);
            var view = new JobDetailsView { DataContext = job };
            await FlushBindingsAsync(view);
            var tabs = (TabControl)view.FindName("SettingsTabs");
            var contents = tabs.Items.Cast<TabItem>().Select(tab => (UIElement)tab.Content).ToArray();

            Assert.IsFalse(job.CanEditDraft);
            Assert.IsTrue(tabs.IsEnabled);
            Assert.IsInstanceOfType<OverviewView>(contents[0]);
            Assert.IsTrue(contents[0].IsEnabled, "The read-only overview must stay usable while editing is unavailable.");
            Assert.IsTrue(contents.Skip(1).All(content => !content.IsEnabled));

            await job.InitializeAsync();
            await FlushBindingsAsync(view);
            Assert.IsTrue(job.CanEditDraft);
            Assert.IsTrue(contents.All(content => content.IsEnabled));
        });
    }

    [TestMethod]
    public async Task FailedOperationMessageIsEmphasizedAndAnnouncedAssertively()
    {
        await SandboxWorkspaceLifecycleTests.OnUi(async () =>
        {
            var session = new ViewSession();
            using var job = new JobViewModel(session, JobCapabilitySet.Unavailable("test"), 1);
            var view = new JobDetailsView { DataContext = job };
            await FlushBindingsAsync(view);
            var message = (TextBox)view.FindName("OperationMessageText");
            var normalColor = ((SolidColorBrush)message.Foreground).Color;
            Assert.AreEqual(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(message));
            Assert.AreEqual(FontWeights.Normal, message.FontWeight);

            session.SnapshotError = new InvalidOperationException("state unavailable");
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(job.RefreshAsync);
            await FlushBindingsAsync(view);

            Assert.IsTrue(job.LastOperationFailed);
            Assert.AreEqual("state unavailable", message.Text);
            Assert.AreEqual(AutomationLiveSetting.Assertive, AutomationProperties.GetLiveSetting(message));
            Assert.AreEqual(FontWeights.SemiBold, message.FontWeight);
            Assert.AreNotEqual(normalColor, ((SolidColorBrush)message.Foreground).Color);
        });
    }

    [TestMethod]
    public async Task ViolationTelemetryColumnShowsTheSampleTime()
    {
        await SandboxWorkspaceLifecycleTests.OnUi(() =>
        {
            var overview = new OverviewView();
            var list = LogicalDescendants(overview).OfType<ListView>()
                .Single(item => AutomationProperties.GetName(item) == "Current sampled limit violation telemetry");
            var column = ((GridView)list.View).Columns.Last();

            Assert.AreEqual("Sampled", column.Header);
            Assert.AreEqual(nameof(LimitViolationDisplay.SampledAtDisplay), ((Binding)column.DisplayMemberBinding).Path.Path);
            return Task.CompletedTask;
        });
    }

    [TestMethod]
    public void SampleTimeUsesLocalTimeInTheCurrentCulture()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            var sampled = new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.Zero);
            var display = new LimitViolationDisplay("Job memory", "Limit exceeded", sampled);

            Assert.AreEqual(sampled.ToLocalTime().ToString("G", CultureInfo.GetCultureInfo("de-DE")), display.SampledAtDisplay);
            Assert.IsFalse(display.SampledAtDisplay.Contains("+00:00", StringComparison.Ordinal), display.SampledAtDisplay);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    private static async Task FlushBindingsAsync(DispatcherObject element) =>
        await element.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);

    private static IEnumerable<DependencyObject> LogicalDescendants(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var descendant in LogicalDescendants(child)) { yield return descendant; }
        }
    }

    private sealed class ViewSession : IJobSession
    {
        public Exception? SnapshotError { get; set; }
        public string? Name => null;
        public bool CreatedNew => true;
        public bool HasOwnedNotificationDelivery => true;
        public event EventHandler<LiveJobNotificationDisplay>? NotificationReceived { add { } remove { } }
        public JobSessionSnapshot GetSnapshot() => SnapshotError is null
            ? new(RestrictionProfile.Empty, [], JobAccountingDisplay.Empty, [])
            : throw SnapshotError;
        public void ApplyRestrictions(RestrictionProfile restrictions) { }
        public IReadOnlyList<AssignmentOutcome> AssignProcesses(IReadOnlyCollection<ProcessIdentity> processes) => [];
        public LaunchOutcome LaunchProcess(LaunchRequest request) => new(42, "worker");
        public void Dispose() { }
    }
}
