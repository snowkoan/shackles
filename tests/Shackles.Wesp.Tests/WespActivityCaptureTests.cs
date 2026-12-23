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
    public void DrainSucceedsImmediatelyWithoutCallbacks()
    {
        var tracker = new WespCallbackTracker();

        Assert.IsTrue(tracker.WaitForDrain(0));
    }

    [TestMethod]
    public void DrainTimesOutWhileACallbackIsRunning()
    {
        var tracker = new WespCallbackTracker();
        tracker.Enter();

        Assert.IsFalse(tracker.WaitForDrain(20));
        Assert.AreEqual(1, tracker.InFlight);

        tracker.Exit();
        Assert.IsTrue(tracker.WaitForDrain(0));
    }

    [TestMethod]
    public void DrainWaitsForACallbackOnAnotherThread()
    {
        var tracker = new WespCallbackTracker();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var callback = Task.Run(() =>
        {
            tracker.Enter();
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(10));
            tracker.Exit();
        });
        Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(10)));

        var drain = Task.Run(() => tracker.WaitForDrain(10_000));
        Assert.IsFalse(drain.Wait(50));
        release.Set();

        Assert.IsTrue(drain.Wait(TimeSpan.FromSeconds(10)));
        Assert.IsTrue(drain.Result);
        Assert.IsTrue(callback.Wait(TimeSpan.FromSeconds(10)));
    }

    [TestMethod]
    public void ExitWithoutEnterIsRejected()
    {
        var tracker = new WespCallbackTracker();

        _ = Assert.ThrowsExactly<InvalidOperationException>(tracker.Exit);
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
