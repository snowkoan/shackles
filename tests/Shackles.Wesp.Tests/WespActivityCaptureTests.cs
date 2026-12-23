using Shackles.Wesp.Internal;

namespace Shackles.Wesp.Tests;

[TestClass]
public sealed class WespActivityCaptureTests
{
    private const string Listening = "Listening for delayed, best-effort WESP activity.";

    [TestMethod]
    public void HealthyCaptureReportsOnlyTheCurrentStatus()
    {
        var health = CreateHealth(buffers: 4);

        Assert.IsFalse(health.HasLoss);
        Assert.AreEqual(Listening, health.Describe(Listening));
    }

    [TestMethod]
    public void QueuePressureRemainsVisibleAfterRecovery()
    {
        var health = CreateHealth(buffers: 4);
        health.RecordQueuePressure();
        health.RecordQueuePressure();

        var status = health.Describe("WESP activity capture recovered; earlier entries may be missing.");

        StringAssert.StartsWith(status, "WESP activity capture recovered");
        StringAssert.Contains(status, "full or under memory pressure 2 times");
    }

    [TestMethod]
    public void OneFailedRearmDoesNotReportThatCaptureStopped()
    {
        var health = CreateHealth(buffers: 4);
        health.RecordRearmFailure();

        var status = health.Describe(Listening);

        Assert.IsFalse(health.CaptureStopped);
        StringAssert.StartsWith(status, Listening);
        StringAssert.Contains(status, "1 of 4 notification buffers stopped");
        StringAssert.Contains(status, "capture continues with 3 buffers");
    }

    [TestMethod]
    public void CaptureStopsOnlyWhenEveryBufferIsLost()
    {
        var health = CreateHealth(buffers: 2);
        health.RecordRearmFailure();
        health.RecordCompletionFailure();

        var status = health.Describe(Listening);

        Assert.IsTrue(health.CaptureStopped);
        StringAssert.StartsWith(status, "WESP activity capture stopped");
        StringAssert.Contains(status, "1 could not be rearmed, 1 could not be completed");
    }

    [TestMethod]
    public void DecodeFailuresAndUnmatchedEntriesAreCounted()
    {
        var health = CreateHealth(buffers: 1);
        health.RecordDecodeFailure("First failure.");
        health.RecordDecodeFailure("WESP returned an unsupported activity notification layout.");
        health.RecordUnmatchedNotification();

        var status = health.Describe(Listening);

        StringAssert.Contains(status, "2 entries could not be decoded");
        StringAssert.Contains(status, "unsupported activity notification layout");
        Assert.DoesNotContain("First failure", status);
        StringAssert.Contains(status, "1 entry did not match a rule in this session and was not shown");
    }

    [TestMethod]
    public void AbortedBufferDuringTeardownIsNotCountedAsLoss()
    {
        const int operationAborted = unchecked((int)0x800703E3);

        Assert.IsFalse(WespEventQueue.IsBufferLoss(operationAborted, closing: true));
        Assert.IsTrue(WespEventQueue.IsBufferLoss(operationAborted, closing: false));
    }

    [TestMethod]
    public void OtherBufferFailuresAreLossEvenDuringTeardown()
    {
        const int accessDenied = unchecked((int)0x80070005);

        Assert.IsTrue(WespEventQueue.IsBufferLoss(accessDenied, closing: true));
        Assert.IsFalse(WespEventQueue.IsBufferLoss(0, closing: true));
        Assert.IsFalse(WespEventQueue.IsBufferLoss(0, closing: false));
    }

    private static WespActivityCaptureHealth CreateHealth(int buffers)
    {
        var health = new WespActivityCaptureHealth();
        for (var index = 0; index < buffers; index++)
        {
            health.RecordNotificationBufferArmed();
        }

        return health;
    }
}
