using System.Net.NetworkInformation;
using Shackles.Wfp.Interop;

namespace Shackles.Wfp;

public static class WfpNetworkInterfaces
{
    public static IReadOnlyList<WfpNetworkInterface> GetAll()
    {
        if (!OperatingSystem.IsWindows())
        {
            return [];
        }

        var interfaces = new List<WfpNetworkInterface>();
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (!Guid.TryParse(adapter.Id, out var interfaceGuid))
            {
                continue;
            }

            var error = NativeMethods.ConvertInterfaceGuidToLuid(
                in interfaceGuid,
                out var luid);
            if (error != 0 || luid == 0)
            {
                continue;
            }

            uint? ipv4Index = null;
            uint? ipv6Index = null;
            try
            {
                (ipv4Index, ipv6Index) = GetInterfaceIndexes(adapter.GetIPProperties());
            }
            catch (NetworkInformationException)
            {
                // The stable LUID remains useful even when optional index
                // metadata cannot be queried for a transient adapter.
            }

            interfaces.Add(new WfpNetworkInterface(
                luid,
                adapter.Name,
                adapter.Description,
                adapter.NetworkInterfaceType.ToString(),
                adapter.OperationalStatus.ToString(),
                ipv4Index,
                ipv6Index));
        }

        return interfaces
            .DistinctBy(item => item.Luid)
            .OrderByDescending(item => string.Equals(item.Status, "Up", StringComparison.Ordinal))
            .ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    // Each Get*Properties call throws on an adapter without that protocol, so a
    // single-stack adapter must still report the index of the family it has.
    internal static (uint? Ipv4Index, uint? Ipv6Index) GetInterfaceIndexes(
        IPInterfaceProperties properties) =>
        (TryGetIndex(() => properties.GetIPv4Properties()?.Index),
         TryGetIndex(() => properties.GetIPv6Properties()?.Index));

    private static uint? TryGetIndex(Func<int?> getIndex)
    {
        try
        {
            return getIndex() is { } index ? checked((uint)index) : null;
        }
        catch (NetworkInformationException)
        {
            return null;
        }
    }
}
