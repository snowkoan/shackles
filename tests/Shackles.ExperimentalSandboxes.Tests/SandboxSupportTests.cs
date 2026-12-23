using Shackles.ExperimentalSandboxes.Internal;
using Shackles.ExperimentalSandboxes.Interop;

namespace Shackles.ExperimentalSandboxes.Tests;

[TestClass]
public sealed class SandboxSupportTests
{
    [TestMethod]
    [TestCategory("WindowsIntegration")]
    public void ProbeAlwaysReportsKnownFeatureIds()
    {
        using var manager = new ExperimentalSandboxManager();
        var support = manager.Support;

        Assert.IsFalse(string.IsNullOrWhiteSpace(support.Summary));
        CollectionAssert.AreEquivalent(
            new uint[] { 61389575, 61155944, 48433719 },
            support.RequiredFeatures.Select(feature => feature.Id).ToArray());
    }

    [TestMethod]
    [TestCategory("WindowsIntegration")]
    public void RefreshSupportReturnsCurrentSnapshot()
    {
        using var manager = new ExperimentalSandboxManager();

        var refreshed = manager.RefreshSupport();

        Assert.AreEqual(manager.Support, refreshed);
    }

    [TestMethod]
    public void DecodeFeatureConfigurationReadsEnabledUserOverride()
    {
        Assert.AreEqual(
            ExperimentalFeatureConfigurationState.Enabled,
            SandboxSupportProbe.DecodeFeatureConfigurationState(0x28));
    }

    [TestMethod]
    [DataRow(50, true)]
    [DataRow(120, true)]
    [DataRow(unchecked((int)0x80004001), true)]
    [DataRow(0, false)]
    [DataRow(5, false)]
    [DataRow(87, false)]
    public void OnlyUnsupportedErrorsIndicateAnUnavailableContract(int error, bool unsupported)
    {
        Assert.AreEqual(unsupported, SandboxSupportProbe.IsUnsupportedError(error));
    }

    [TestMethod]
    public void FailedSupportQueryIsAProbeFailureAndSkipsTheCreateCall()
    {
        var api = new FakeSandboxApi
        {
            QueryExportPresent = true,
            QueryResult = () => (false, 0, 5)
        };

        var support = SandboxSupportProbe.Probe(api.Load, []);

        Assert.AreEqual(ExperimentalSandboxAvailability.ProbeFailed, support.Availability);
        Assert.AreEqual(5, support.ProbeErrorCode);
        Assert.IsNull(support.CapabilityMask);
        Assert.IsTrue(support.QueryExportPresent);
        Assert.IsEmpty(api.CreateCalls);
        Assert.IsTrue(api.Disposed);
    }

    [TestMethod]
    [DataRow(0x0UL, ExperimentalSandboxAvailability.FeatureDisabled)]
    [DataRow(0x6UL, ExperimentalSandboxAvailability.FeatureDisabled)]
    [DataRow(0xFUL, ExperimentalSandboxAvailability.Available)]
    public void SupportQueryAnswerIsAuthoritative(
        ulong capabilities,
        ExperimentalSandboxAvailability expected)
    {
        var api = new FakeSandboxApi
        {
            QueryExportPresent = true,
            QueryResult = () => (true, capabilities, 0)
        };

        var support = SandboxSupportProbe.Probe(api.Load, []);

        Assert.AreEqual(expected, support.Availability);
        Assert.AreEqual(capabilities, support.CapabilityMask);
        Assert.AreEqual(1, api.QueryCalls);
        Assert.IsEmpty(api.CreateCalls);
    }

    [TestMethod]
    [DataRow(50, ExperimentalSandboxAvailability.FeatureDisabled)]
    [DataRow(120, ExperimentalSandboxAvailability.FeatureDisabled)]
    [DataRow(87, ExperimentalSandboxAvailability.Available)]
    [DataRow(5, ExperimentalSandboxAvailability.ProbeFailed)]
    [DataRow(1450, ExperimentalSandboxAvailability.ProbeFailed)]
    [DataRow(0, ExperimentalSandboxAvailability.ProbeFailed)]
    public void CreateCallProbeRunsOnlyWithoutQueryExportAndNeverGuessesAvailability(
        int error,
        ExperimentalSandboxAvailability expected)
    {
        var api = new FakeSandboxApi { CreateResult = _ => (false, default, error) };

        var support = SandboxSupportProbe.Probe(api.Load, []);

        Assert.AreEqual(expected, support.Availability);
        Assert.IsFalse(support.QueryExportPresent);
        Assert.AreEqual(0, api.QueryCalls);
        Assert.AreEqual(
            new FakeCreateCall(null, null, null, null, ProcessCreationFlags.None, 0),
            api.CreateCalls.Single());
    }

    [TestMethod]
    public void ProcessUnexpectedlyCreatedByTheProbeIsTerminated()
    {
        var running = TestProcesses.StartRunning();
        try
        {
            var api = new FakeSandboxApi
            {
                CreateResult = _ => (true, new NativeProcessInformation
                {
                    Process = TestProcesses.OpenHandle(running),
                    ProcessId = (uint)running.Id
                }, 0)
            };

            var support = SandboxSupportProbe.Probe(api.Load, []);

            Assert.AreEqual(ExperimentalSandboxAvailability.ProbeFailed, support.Availability);
            StringAssert.Contains(support.Summary, "terminated");
            Assert.IsTrue(running.WaitForExit(TimeSpan.FromSeconds(10)));
        }
        finally
        {
            TestProcesses.Stop(running);
        }
    }

    [TestMethod]
    public void KnownFeatureGatesIncludeTheRolloutDependency()
    {
        CollectionAssert.AreEqual(
            new uint[] { 61389575, 61155944, 48433719 },
            SandboxSupportProbe.ReadKnownFeatureStates()
                .Select(feature => feature.Id)
                .ToArray());
    }

    [TestMethod]
    public void DisabledSummaryNamesTheGateThatIsOffWithoutClaimingCompleteness()
    {
        var summary = SandboxSupportProbe.BuildDisabledSummary(
            [
                Feature(61389575, ExperimentalFeatureConfigurationState.Enabled),
                Feature(61155944, ExperimentalFeatureConfigurationState.Enabled),
                Feature(48433719, ExperimentalFeatureConfigurationState.Disabled)
            ],
            null);

        StringAssert.Contains(summary, "48433719 (disabled)");
        StringAssert.Contains(summary, "only the known gates");
        Assert.IsFalse(summary.Contains("Both", StringComparison.Ordinal));
    }

    [TestMethod]
    public void AllEnabledSummaryStillAllowsForUnknownGates()
    {
        var summary = SandboxSupportProbe.BuildDisabledSummary(
            [
                Feature(61389575, ExperimentalFeatureConfigurationState.Enabled),
                Feature(61155944, ExperimentalFeatureConfigurationState.Enabled),
                Feature(48433719, ExperimentalFeatureConfigurationState.Enabled)
            ],
            50);

        StringAssert.StartsWith(summary, "Windows returned 50");
        StringAssert.Contains(summary, "48433719 (enabled)");
        StringAssert.Contains(summary, "other gates that Shackles does not read");
        Assert.IsFalse(summary.Contains("Both", StringComparison.Ordinal));
    }

    private static ExperimentalFeatureState Feature(
        uint id,
        ExperimentalFeatureConfigurationState state) =>
        new(id, $"Feature {id}", state, null);
}
