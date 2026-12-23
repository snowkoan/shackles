namespace Shackles.Wfp.Tests;

[TestClass]
[TestCategory("WindowsIntegration")]
public sealed class WfpNativeInteropTests
{
    [TestMethod]
    public void SupportProbeReportsTheSameElevationAsTheTokenQuery()
    {
        var elevated = WfpSupport.IsCurrentProcessElevated();
        var support = WfpSupport.Probe();

        Assert.AreEqual(elevated, support.IsElevated);
        if (!support.IsAvailable)
        {
            Assert.Inconclusive(support.Summary);
        }
    }

    [TestMethod]
    public void ElevatedSessionAddsRemovesAndClosesAScopedRule()
    {
        if (!WfpSupport.IsCurrentProcessElevated())
        {
            Assert.Inconclusive("Adding WFP policy requires an elevated test process.");
        }

        // TEST-NET-1 and the discard port keep the temporary block from affecting real traffic.
        var options = new WfpBlockRuleOptions(
            typeof(WfpSession).Assembly.Location,
            WfpTrafficDirection.Outbound,
            WfpIpVersion.Ipv4,
            WfpTransportProtocol.Tcp,
            RemotePort: 9,
            RemoteNetwork: "192.0.2.0/24");
        using var session = WfpSession.Open();

        var rule = session.AddBlockRule(options);
        Assert.IsNotEmpty(rule.Filters);
        Assert.AreEqual(1, session.RuleCount);
        Assert.IsTrue(session.RemoveRule(rule.RuleKey));
        Assert.AreEqual(0, session.RuleCount);

        var close = session.Close();
        Assert.IsTrue(close.ExplicitRemovalSucceeded, string.Join(" ", close.Warnings));
        Assert.IsTrue(close.DynamicSessionClosed, string.Join(" ", close.Warnings));
    }
}
