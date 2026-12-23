namespace Shackles.Wesp.Internal;

// Loss is counted for the whole session so a later status update, such as
// "recovered", cannot hide that entries were already missed. Not thread-safe.
internal sealed class WespActivityCaptureHealth
{
    internal int NotificationBuffers { get; private set; }

    internal int QueuePressureEvents { get; private set; }

    internal int DecodeFailures { get; private set; }

    internal string? LastDecodeFailure { get; private set; }

    internal int RearmFailures { get; private set; }

    internal int CompletionFailures { get; private set; }

    internal int UnmatchedNotifications { get; private set; }

    internal int ActiveNotificationBuffers =>
        Math.Max(0, NotificationBuffers - RearmFailures - CompletionFailures);

    internal bool CaptureStopped => NotificationBuffers != 0 && ActiveNotificationBuffers == 0;

    internal bool HasLoss =>
        QueuePressureEvents != 0 ||
        DecodeFailures != 0 ||
        RearmFailures != 0 ||
        CompletionFailures != 0 ||
        UnmatchedNotifications != 0;

    internal void RecordNotificationBufferArmed() => NotificationBuffers++;

    internal void RecordQueuePressure() => QueuePressureEvents++;

    internal void RecordDecodeFailure(string detail)
    {
        DecodeFailures++;
        LastDecodeFailure = detail;
    }

    internal void RecordRearmFailure() => RearmFailures++;

    internal void RecordCompletionFailure() => CompletionFailures++;

    internal void RecordUnmatchedNotification() => UnmatchedNotifications++;

    internal string Describe(string currentStatus)
    {
        var status = CaptureStopped
            ? "WESP activity capture stopped because no notification buffer could be rearmed. Close and start the session again to resume capture."
            : currentStatus;
        if (!HasLoss)
        {
            return status;
        }

        var losses = new List<string>();
        if (QueuePressureEvents != 0)
        {
            losses.Add(
                $"the queue reported it was full or under memory pressure {Count(QueuePressureEvents, "time", "times")}, so entries may be missing");
        }

        if (DecodeFailures != 0)
        {
            losses.Add(
                $"{Count(DecodeFailures, "entry", "entries")} could not be decoded (last error: {LastDecodeFailure?.TrimEnd('.')})");
        }

        if (UnmatchedNotifications != 0)
        {
            losses.Add(
                $"{Count(UnmatchedNotifications, "entry", "entries")} did not match a rule in this session and {(UnmatchedNotifications == 1 ? "was" : "were")} not shown");
        }

        var lostBuffers = RearmFailures + CompletionFailures;
        if (lostBuffers != 0)
        {
            var remaining = CaptureStopped
                ? string.Empty
                : $"; capture continues with {Count(ActiveNotificationBuffers, "buffer", "buffers")}";
            losses.Add(
                $"{lostBuffers} of {Count(NotificationBuffers, "notification buffer", "notification buffers")} stopped " +
                $"({RearmFailures} could not be rearmed, {CompletionFailures} could not be completed){remaining}");
        }

        return $"{status} Activity loss since the session started: {string.Join("; ", losses)}.";
    }

    private static string Count(int value, string singular, string plural) =>
        $"{value:N0} {(value == 1 ? singular : plural)}";
}
