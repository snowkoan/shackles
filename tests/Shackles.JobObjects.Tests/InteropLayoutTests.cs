using System.Runtime.InteropServices;
using Shackles.JobObjects.Interop;

namespace Shackles.JobObjects.Tests;

[TestClass]
public sealed class InteropLayoutTests
{
    [TestMethod]
    public void NativeStructuresMatchWindowsSdkLayout()
    {
        if (IntPtr.Size == 8)
        {
            Assert.AreEqual(64, Marshal.SizeOf<NativeBasicLimitInformation>());
            Assert.AreEqual(144, Marshal.SizeOf<NativeExtendedLimitInformation>());
            Assert.AreEqual(16, Marshal.SizeOf<NativeGroupAffinity>());
            Assert.AreEqual(104, Marshal.SizeOf<NativeStartupInfo>());
            Assert.AreEqual(24, Marshal.SizeOf<NativeProcessInformation>());
            Assert.AreEqual(16, Marshal.SizeOf<NativeAssociateCompletionPort>());
        }
        else
        {
            // LARGE_INTEGER members give these structures 8-byte alignment on x86 as well.
            Assert.AreEqual(48, Marshal.SizeOf<NativeBasicLimitInformation>());
            Assert.AreEqual(112, Marshal.SizeOf<NativeExtendedLimitInformation>());
            Assert.AreEqual(12, Marshal.SizeOf<NativeGroupAffinity>());
            Assert.AreEqual(68, Marshal.SizeOf<NativeStartupInfo>());
            Assert.AreEqual(16, Marshal.SizeOf<NativeProcessInformation>());
            Assert.AreEqual(8, Marshal.SizeOf<NativeAssociateCompletionPort>());
        }

        Assert.AreEqual(48, Marshal.SizeOf<NativeBasicAccountingInformation>());
        Assert.AreEqual(96, Marshal.SizeOf<NativeBasicAndIoAccountingInformation>());
        Assert.AreEqual(8, Marshal.SizeOf<NativeCpuRateControlInformation>());
        Assert.AreEqual(16, Marshal.SizeOf<NativeNetworkRateControlInformation>());
        Assert.AreEqual(72, Marshal.SizeOf<NativeNotificationLimitInformation2>());
        Assert.AreEqual(104, Marshal.SizeOf<NativeLimitViolationInformation2>());
    }
}
