using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Shackles.Wfp.Tests;

[TestClass]
public sealed class WfpNetworkInterfacesTests
{
    [TestMethod]
    public void SingleStackAdapterKeepsTheIndexOfItsOnlyFamily()
    {
        Assert.AreEqual(
            ((uint?)7, (uint?)null),
            WfpNetworkInterfaces.GetInterfaceIndexes(new FakeInterfaceProperties(ipv4Index: 7, ipv6Index: null)));
        Assert.AreEqual(
            ((uint?)null, (uint?)9),
            WfpNetworkInterfaces.GetInterfaceIndexes(new FakeInterfaceProperties(ipv4Index: null, ipv6Index: 9)));
        Assert.AreEqual(
            ((uint?)3, (uint?)4),
            WfpNetworkInterfaces.GetInterfaceIndexes(new FakeInterfaceProperties(ipv4Index: 3, ipv6Index: 4)));
    }

    [TestMethod]
    [TestCategory("WindowsIntegration")]
    public void EnumeratedInterfacesHaveDistinctNonZeroLuids()
    {
        var interfaces = WfpNetworkInterfaces.GetAll();

        Assert.IsTrue(interfaces.All(item => item.Luid != 0));
        Assert.HasCount(interfaces.Count, interfaces.Select(item => item.Luid).Distinct());
    }

    private sealed class FakeInterfaceProperties(int? ipv4Index, int? ipv6Index) : IPInterfaceProperties
    {
        public override IPAddressInformationCollection AnycastAddresses => throw new NotSupportedException();
        public override IPAddressCollection DhcpServerAddresses => throw new NotSupportedException();
        public override IPAddressCollection DnsAddresses => throw new NotSupportedException();
        public override string DnsSuffix => throw new NotSupportedException();
        public override GatewayIPAddressInformationCollection GatewayAddresses => throw new NotSupportedException();
        public override bool IsDnsEnabled => throw new NotSupportedException();
        public override bool IsDynamicDnsEnabled => throw new NotSupportedException();
        public override MulticastIPAddressInformationCollection MulticastAddresses => throw new NotSupportedException();
        public override UnicastIPAddressInformationCollection UnicastAddresses => throw new NotSupportedException();
        public override IPAddressCollection WinsServersAddresses => throw new NotSupportedException();

        public override IPv4InterfaceProperties GetIPv4Properties() => ipv4Index is { } index
            ? new FakeIpv4Properties(index)
            : throw new NetworkInformationException((int)SocketError.ProtocolNotSupported);

        public override IPv6InterfaceProperties GetIPv6Properties() => ipv6Index is { } index
            ? new FakeIpv6Properties(index)
            : throw new NetworkInformationException((int)SocketError.ProtocolNotSupported);
    }

    private sealed class FakeIpv4Properties(int index) : IPv4InterfaceProperties
    {
        public override int Index => index;
        public override bool IsAutomaticPrivateAddressingActive => false;
        public override bool IsAutomaticPrivateAddressingEnabled => false;
        public override bool IsDhcpEnabled => false;
        public override bool IsForwardingEnabled => false;
        public override int Mtu => 1500;
        public override bool UsesWins => false;
    }

    private sealed class FakeIpv6Properties(int index) : IPv6InterfaceProperties
    {
        public override int Index => index;
        public override int Mtu => 1500;
    }
}
