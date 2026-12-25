namespace HuaweiMusic.Core;

public enum RepeatMode
{
    Off,
    All,
    One,
}

public sealed record CursorStep(int Cursor, bool Stopped);

public sealed record PlayHistoryStep(int? Cursor, IReadOnlyList<int> History);

public sealed record HistoryDecision(bool Report, int Seconds);

public sealed record QueuePlan(IReadOnlyList<Track> Queue, IReadOnlyList<int> Order, int Cursor, string Outcome);

public static class QueueMath
{
    public const int DefaultAutoSkipLimit = 3;

    public const string OutcomeInserted = "inserted";

    public const string OutcomeMoved = "moved";

    public const string OutcomeCurrent = "current";

    public const string OutcomeQueued = "queued";

    public const string OutcomeRemoved = "removed";

    public const string OutcomeActive = "active";

    public static CursorStep StepCursor(int cursor, int count, int delta, RepeatMode repeatMode)
    {
        if (count <= 0)
        {
            return new CursorStep(0, true);
        }

        var next = cursor + delta;
        if (next >= 0 && next < count)
        {
            return new CursorStep(next, false);
        }

        if (repeatMode == RepeatMode.Off)
        {
            return new CursorStep(cursor, true);
        }

        return new CursorStep(((next % count) + count) % count, false);
    }

    public static CursorStep OnEndedAction(int cursor, int count, RepeatMode repeatMode, int delta = 1)
    {
        if (count <= 0)
        {
            return new CursorStep(0, true);
        }

        if (repeatMode == RepeatMode.One)
        {
            return new CursorStep(cursor, false);
        }

        return StepCursor(cursor, count, delta, repeatMode);
    }

    public static CursorStep AutoSkipAfterFailure(
        int cursor,
        int count,
        int consecutiveFailures,
        int limit = DefaultAutoSkipLimit)
    {
        if (count <= 1 || consecutiveFailures <= 0 || consecutiveFailures > limit)
        {
            return new CursorStep(cursor, true);
        }

        return StepCursor(cursor, count, 1, RepeatMode.Off);
    }

    public static IReadOnlyList<int> BuildShuffleOrder(int count, int startIndex = 0, Func<double>? random = null)
    {
        var order = new List<int>(Math.Max(0, count));
        for (var index = 0; index < count; index += 1)
        {
            order.Add(index);
        }

        var pick = random ?? Random.Shared.NextDouble;
        for (var i = order.Count - 1; i > 0; i -= 1)
        {
            var j = (int)(pick() * (i + 1));
            (order[i], order[j]) = (order[j], order[i]);
        }

        if (count > 0)
        {
            var start = Math.Min(Math.Max(0, startIndex), count - 1);
            var at = order.IndexOf(start);
            if (at > 0)
            {
                (order[0], order[at]) = (order[at], order[0]);
            }
        }

        return order;
    }

    public static IReadOnlyList<int> OrderWithActiveFirst(int count, int activeIndex, Func<double>? random = null)
    {
        if (count <= 0)
        {
            return Array.Empty<int>();
        }

        var order = new List<int>(BuildShuffleOrder(count, activeIndex, random));
        if (activeIndex < 0 || activeIndex >= count)
        {
            return order;
        }

        var at = order.IndexOf(activeIndex);
        if (at > 0)
        {
            (order[0], order[at]) = (order[at], order[0]);
        }

        return order;
    }

    public static IReadOnlyList<int> PushPlayHistory(IReadOnlyList<int> history, int cursor, int limit = 200)
    {
        if (cursor < 0)
        {
            return history;
        }

        var next = new List<int>(history) { cursor };
        return next.Count > limit ? next.Skip(next.Count - limit).ToList() : next;
    }

    public static PlayHistoryStep PopPlayHistory(IReadOnlyList<int> history)
    {
        if (history.Count == 0)
        {
            return new PlayHistoryStep(null, Array.Empty<int>());
        }

        return new PlayHistoryStep(history[^1], history.Take(history.Count - 1).ToList());
    }

    public static HistoryDecision HistoryReportDecision(
        double listenedSeconds,
        double? durationSeconds,
        bool alreadyReported,
        double minSeconds = 30,
        double ratio = 0.5)
    {
        if (alreadyReported)
        {
            return new HistoryDecision(false, 0);
        }

        var listened = Math.Max(0, Math.Floor(double.IsFinite(listenedSeconds) ? listenedSeconds : 0));
        var duration = durationSeconds.HasValue
            && double.IsFinite(durationSeconds.Value)
            && durationSeconds.Value > 0
            ? durationSeconds
            : null;
        var threshold = duration == null
            ? minSeconds
            : Math.Min(minSeconds, Math.Max(1, Math.Ceiling(duration.Value * ratio)));
        if (listened < threshold)
        {
            return new HistoryDecision(false, (int)listened);
        }

        return new HistoryDecision(
            true,
            duration == null ? (int)listened : (int)Math.Min(listened, Math.Ceiling(duration.Value)));
    }

    public static double AutosaveDelay(double nowMs, double lastSaveMs, double settleMs = 1500, double intervalMs = 5000)
    {
        var elapsed = Math.Max(0, nowMs - lastSaveMs);
        if (elapsed >= intervalMs)
        {
            return 0;
        }

        return Math.Min(settleMs, intervalMs - elapsed);
    }

    public static QueuePlan? PlanPlayNext(
        IReadOnlyList<Track>? queue, IReadOnlyList<int>? order, int cursor, Track? track)
    {
        if (queue == null || order == null || track == null)
        {
            return null;
        }

        var activeIndex = cursor >= 0 && cursor < order.Count ? order[cursor] : -1;
        if (activeIndex >= 0 && queue[activeIndex].Id == track.Id)
        {
            return new QueuePlan(queue, order, cursor, OutcomeCurrent);
        }

        var at = activeIndex + 1;
        var existing = IndexOfId(queue, track.Id);
        if (existing == -1)
        {
            var nextQueue = new List<Track>(queue);
            nextQueue.Insert(at, track);
            var nextOrder = order.Select(value => value >= at ? value + 1 : value).ToList();
            nextOrder.Insert(cursor + 1, at);
            return new QueuePlan(nextQueue, nextOrder, cursor, cursor < 0 ? OutcomeQueued : OutcomeInserted);
        }

        var target = existing < at ? at - 1 : at;
        var requeued = new List<Track>(queue);
        requeued.RemoveAt(existing);
        requeued.Insert(target, track);
        int Remap(int index)
        {
            if (index == existing)
            {
                return target;
            }

            if (index < existing)
            {
                return index < target ? index : index + 1;
            }

            return index - 1 < target ? index - 1 : index;
        }

        var nextOrder2 = order.Select(Remap).ToList();
        var activeRemapped = Remap(activeIndex);
        var position = nextOrder2.IndexOf(target);
        nextOrder2.RemoveAt(position);
        var insertAtOrder = activeIndex < 0 ? 0 : nextOrder2.IndexOf(activeRemapped) + 1;
        nextOrder2.Insert(insertAtOrder, target);
        var nextCursor = activeIndex < 0 ? -1 : nextOrder2.IndexOf(activeRemapped);
        return new QueuePlan(requeued, nextOrder2, nextCursor, OutcomeMoved);
    }

    public static QueuePlan? PlanRemoveTrack(
        IReadOnlyList<Track>? queue, IReadOnlyList<int>? order, int cursor, int index)
    {
        if (queue == null || order == null)
        {
            return null;
        }

        if (index < 0 || index >= queue.Count)
        {
            return null;
        }

        var position = IndexOf(order, index);
        if (position == -1)
        {
            return null;
        }

        var nextQueue = queue.Where((_, at) => at != index).ToList();
        var nextOrder = order
            .Where(value => value != index)
            .Select(value => value > index ? value - 1 : value)
            .ToList();
        if (position == cursor)
        {
            var nextCursor = nextOrder.Count > 0 ? Math.Min(position, nextOrder.Count - 1) : -1;
            return new QueuePlan(nextQueue, nextOrder, nextCursor, OutcomeActive);
        }

        return new QueuePlan(nextQueue, nextOrder, position < cursor ? cursor - 1 : cursor, OutcomeRemoved);
    }

    private static int IndexOfId(IReadOnlyList<Track> queue, string id)
    {
        for (var index = 0; index < queue.Count; index += 1)
        {
            if (queue[index].Id == id)
            {
                return index;
            }
        }

        return -1;
    }

    private static int IndexOf(IReadOnlyList<int> order, int value)
    {
        for (var index = 0; index < order.Count; index += 1)
        {
            if (order[index] == value)
            {
                return index;
            }
        }

        return -1;
    }
}
