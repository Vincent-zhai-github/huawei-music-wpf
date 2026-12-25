namespace HuaweiMusic.Core.Tests;

public sealed class QueueMathTests
{
    private static Track T(string id) => new() { Id = id, Title = id.ToUpperInvariant(), Artists = [] };

    private static string[] Ids(IReadOnlyList<Track> queue) => queue.Select(track => track.Id).ToArray();

    [Fact]
    public void SequentialSteppingStopsAtTheEdgesWhenRepeatIsOff()
    {
        Assert.Equal(new CursorStep(1, false), QueueMath.StepCursor(0, 3, 1, RepeatMode.Off));
        Assert.Equal(new CursorStep(2, true), QueueMath.StepCursor(2, 3, 1, RepeatMode.Off));
        Assert.Equal(new CursorStep(0, true), QueueMath.StepCursor(0, 3, -1, RepeatMode.Off));
    }

    [Fact]
    public void RepeatAllWrapsInBothDirections()
    {
        Assert.Equal(new CursorStep(0, false), QueueMath.StepCursor(2, 3, 1, RepeatMode.All));
        Assert.Equal(new CursorStep(2, false), QueueMath.StepCursor(0, 3, -1, RepeatMode.All));
    }

    [Fact]
    public void RepeatOneReplaysTheSameTrackAndNeverStops()
    {
        Assert.Equal(new CursorStep(1, false), QueueMath.OnEndedAction(1, 3, RepeatMode.One));
        Assert.Equal(new CursorStep(2, true), QueueMath.OnEndedAction(2, 3, RepeatMode.Off));
        Assert.Equal(new CursorStep(1, false), QueueMath.OnEndedAction(0, 3, RepeatMode.All));
    }

    [Fact]
    public void AnEmptyQueueNeverReportsAPlayablePosition()
    {
        Assert.Equal(new CursorStep(0, true), QueueMath.StepCursor(0, 0, 1, RepeatMode.All));
        Assert.Equal(new CursorStep(0, true), QueueMath.OnEndedAction(0, 0, RepeatMode.One));
        Assert.Empty(QueueMath.BuildShuffleOrder(0));
    }

    [Fact]
    public void AutoSkipAdvancesOnlyWithinTheFailureBudget()
    {
        Assert.Equal(new CursorStep(1, false), QueueMath.AutoSkipAfterFailure(0, 3, 1));
        Assert.Equal(new CursorStep(2, false), QueueMath.AutoSkipAfterFailure(1, 3, 2));
        Assert.Equal(new CursorStep(2, true), QueueMath.AutoSkipAfterFailure(2, 3, 3));
        Assert.Equal(new CursorStep(0, true), QueueMath.AutoSkipAfterFailure(0, 3, 4));
        Assert.Equal(new CursorStep(0, true), QueueMath.AutoSkipAfterFailure(0, 1, 1));
        Assert.Equal(new CursorStep(0, true), QueueMath.AutoSkipAfterFailure(0, 3, 0));
    }

    [Fact]
    public void ShuffleOrderKeepsEveryIndexExactlyOnceAndStartsOnTheActiveTrack()
    {
        var order = QueueMath.BuildShuffleOrder(10, 4, () => 0.5);
        Assert.Equal(10, order.Count);
        Assert.Equal(4, order[0]);
        Assert.Equal(
            Enumerable.Range(0, 10).ToList(),
            order.OrderBy(value => value).ToList());
    }

    [Fact]
    public void ShuffleOrderSurvivesAStartIndexAtTheEdges()
    {
        Assert.Equal(4, QueueMath.BuildShuffleOrder(5, 99, () => 0)[0]);
        Assert.Equal(0, QueueMath.BuildShuffleOrder(5, -3, () => 0)[0]);
    }

    [Fact]
    public void RecalculatingTheOrderKeepsTheActiveTrackFirst()
    {
        var order = QueueMath.OrderWithActiveFirst(6, 3, () => 0.9);
        Assert.Equal(3, order[0]);
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5 }, order.OrderBy(value => value).ToList());
        Assert.Empty(QueueMath.OrderWithActiveFirst(0, 2));
    }

    [Fact]
    public void ShuffleModeCanWalkBackThroughWhatWasActuallyPlayed()
    {
        var history = QueueMath.PushPlayHistory([], 3);
        history = QueueMath.PushPlayHistory(history, 7);
        Assert.Equal(new[] { 3, 7 }, history);
        var step = QueueMath.PopPlayHistory(history);
        Assert.Equal(7, step.Cursor);
        Assert.Equal(new[] { 3 }, step.History);
        var empty = QueueMath.PopPlayHistory([]);
        Assert.Null(empty.Cursor);
        Assert.Empty(empty.History);
        Assert.Empty(QueueMath.PushPlayHistory([], -1));
        Assert.Equal(new[] { 0 }, QueueMath.PushPlayHistory([], 0));
        Assert.Equal(new[] { 2, 3 }, QueueMath.PushPlayHistory([1, 2], 3, 2));
    }

    [Fact]
    public void HistoryReportingWaitsForARealListenAndNeverClaimsMoreThanWasPlayed()
    {
        Assert.Equal(new HistoryDecision(false, 5), QueueMath.HistoryReportDecision(5, 300, false));
        Assert.Equal(new HistoryDecision(true, 30), QueueMath.HistoryReportDecision(30, 300, false));
        Assert.Equal(new HistoryDecision(true, 2), QueueMath.HistoryReportDecision(2, 4, false));
        Assert.Equal(new HistoryDecision(true, 10), QueueMath.HistoryReportDecision(99, 10, false));
        Assert.Equal(new HistoryDecision(true, 60), QueueMath.HistoryReportDecision(60, null, false));
        Assert.Equal(new HistoryDecision(false, 0), QueueMath.HistoryReportDecision(60, 300, true));
        Assert.Equal(new HistoryDecision(false, 0), QueueMath.HistoryReportDecision(-3, 300, false));
        Assert.Equal(new HistoryDecision(false, 0), QueueMath.HistoryReportDecision(double.NaN, 300, false));
    }

    [Fact]
    public void QueueAutosaveSettlesWhenIdleButStillWritesDuringContinuousPlayback()
    {
        const double last = 1000;
        Assert.Equal(1500, QueueMath.AutosaveDelay(last, last));
        Assert.Equal(1000, QueueMath.AutosaveDelay(last + 4000, last));
        Assert.Equal(0, QueueMath.AutosaveDelay(last + 5000, last));
        Assert.Equal(0, QueueMath.AutosaveDelay(last + 60000, last));
        Assert.Equal(1500, QueueMath.AutosaveDelay(last - 5000, last));
    }

    [Fact]
    public void PlayNextInsertsANewTrackRightAfterTheCurrentOne()
    {
        var plan = QueueMath.PlanPlayNext([T("a"), T("b"), T("c")], [0, 1, 2], 0, T("x"));
        Assert.NotNull(plan);
        Assert.Equal(new[] { "a", "x", "b", "c" }, Ids(plan.Queue));
        Assert.Equal(new[] { 0, 1, 2, 3 }, plan.Order);
        Assert.Equal(0, plan.Cursor);
        Assert.Equal(QueueMath.OutcomeInserted, plan.Outcome);
    }

    [Fact]
    public void PlayNextMovesAnExistingTrackAndKeepsTheCursorOnThePlayingRow()
    {
        var plan = QueueMath.PlanPlayNext([T("a"), T("b"), T("c"), T("d")], [0, 1, 2, 3], 0, T("c"));
        Assert.NotNull(plan);
        Assert.Equal(new[] { "a", "c", "b", "d" }, Ids(plan.Queue));
        Assert.Equal(new[] { 0, 1, 2, 3 }, plan.Order);
        Assert.Equal(0, plan.Cursor);
        Assert.Equal(QueueMath.OutcomeMoved, plan.Outcome);
    }

    [Fact]
    public void PlayNextInsideAShuffledOrderKeepsTheRemainingShuffleIntact()
    {
        var plan = QueueMath.PlanPlayNext([T("a"), T("b"), T("c"), T("d")], [1, 3, 0, 2], 0, T("x"));
        Assert.NotNull(plan);
        Assert.Equal(new[] { "a", "b", "x", "c", "d" }, Ids(plan.Queue));
        Assert.Equal(new[] { 1, 2, 4, 0, 3 }, plan.Order);
        Assert.Equal(0, plan.Cursor);
    }

    [Fact]
    public void PlayNextWithNothingPlayingQueuesTheTrackAtTheHead()
    {
        var plan = QueueMath.PlanPlayNext([T("a"), T("b")], [0, 1], -1, T("x"));
        Assert.NotNull(plan);
        Assert.Equal(new[] { "x", "a", "b" }, Ids(plan.Queue));
        Assert.Equal(new[] { 0, 1, 2 }, plan.Order);
        Assert.Equal(QueueMath.OutcomeQueued, plan.Outcome);
    }

    [Fact]
    public void PlayNextRefusesJunkInputAndReportsTheCurrentTrack()
    {
        Assert.Null(QueueMath.PlanPlayNext(null, [0], 0, T("a")));
        Assert.Null(QueueMath.PlanPlayNext([T("a")], [0], 0, null));
        var plan = QueueMath.PlanPlayNext([T("a"), T("b")], [0, 1], 0, T("a"));
        Assert.NotNull(plan);
        Assert.Equal(QueueMath.OutcomeCurrent, plan.Outcome);
    }

    [Fact]
    public void PlayNextMovingAnEarlierRowKeepsTheCursorAlignedToTheSameTrack()
    {
        var plan = QueueMath.PlanPlayNext([T("a"), T("b"), T("c")], [1, 0, 2], 1, T("b"));
        Assert.NotNull(plan);
        Assert.Equal(new[] { "a", "b", "c" }, Ids(plan.Queue));
        Assert.Equal(new[] { 0, 1, 2 }, plan.Order);
        Assert.Equal(0, plan.Order[plan.Cursor]);
        Assert.Equal(1, plan.Order[plan.Cursor + 1]);
        Assert.Equal(QueueMath.OutcomeMoved, plan.Outcome);
    }

    [Fact]
    public void TwoConsecutivePlayNextRequestsStackNewestFirst()
    {
        var first = QueueMath.PlanPlayNext([T("a"), T("b"), T("c")], [0, 1, 2], 0, T("x"));
        Assert.NotNull(first);
        var second = QueueMath.PlanPlayNext(first.Queue, first.Order, first.Cursor, T("y"));
        Assert.NotNull(second);
        Assert.Equal(new[] { "a", "y", "x", "b", "c" }, Ids(second.Queue));
        Assert.Equal(new[] { 0, 1, 2, 3, 4 }, second.Order);
    }

    [Fact]
    public void RemovingARowBeforeThePlayingOneShiftsTheCursorBack()
    {
        var plan = QueueMath.PlanRemoveTrack([T("a"), T("b"), T("c")], [0, 1, 2], 2, 0);
        Assert.NotNull(plan);
        Assert.Equal(new[] { "b", "c" }, Ids(plan.Queue));
        Assert.Equal(new[] { 0, 1 }, plan.Order);
        Assert.Equal(1, plan.Cursor);
        Assert.Equal(1, plan.Order[plan.Cursor]);
        Assert.Equal(QueueMath.OutcomeRemoved, plan.Outcome);
    }

    [Fact]
    public void RemovingARowAfterThePlayingOneLeavesTheCursorUntouched()
    {
        var plan = QueueMath.PlanRemoveTrack([T("a"), T("b"), T("c")], [0, 1, 2], 0, 2);
        Assert.NotNull(plan);
        Assert.Equal(new[] { "a", "b" }, Ids(plan.Queue));
        Assert.Equal(new[] { 0, 1 }, plan.Order);
        Assert.Equal(0, plan.Cursor);
        Assert.Equal(QueueMath.OutcomeRemoved, plan.Outcome);
    }

    [Fact]
    public void RemovingThePlayingRowLandsTheCursorOnItsSuccessor()
    {
        var plan = QueueMath.PlanRemoveTrack([T("a"), T("b"), T("c")], [0, 1, 2], 1, 1);
        Assert.NotNull(plan);
        Assert.Equal(new[] { "a", "c" }, Ids(plan.Queue));
        Assert.Equal(new[] { 0, 1 }, plan.Order);
        Assert.Equal(1, plan.Cursor);
        Assert.Equal(1, plan.Order[plan.Cursor]);
        Assert.Equal(QueueMath.OutcomeActive, plan.Outcome);
    }

    [Fact]
    public void RemovingTheLastPlayingRowClampsToTheNewLastRow()
    {
        var plan = QueueMath.PlanRemoveTrack([T("a"), T("b")], [0, 1], 1, 1);
        Assert.NotNull(plan);
        Assert.Equal(new[] { "a" }, Ids(plan.Queue));
        Assert.Equal(new[] { 0 }, plan.Order);
        Assert.Equal(0, plan.Cursor);
        Assert.Equal(QueueMath.OutcomeActive, plan.Outcome);
    }

    [Fact]
    public void RemovingInsideAShuffledOrderKeepsTheRemainingShuffleIntact()
    {
        var plan = QueueMath.PlanRemoveTrack([T("a"), T("b"), T("c"), T("d")], [1, 3, 0, 2], 0, 0);
        Assert.NotNull(plan);
        Assert.Equal(new[] { "b", "c", "d" }, Ids(plan.Queue));
        Assert.Equal(new[] { 0, 2, 1 }, plan.Order);
        Assert.Equal(0, plan.Cursor);
        Assert.Equal(0, plan.Order[plan.Cursor]);
        Assert.Equal(2, plan.Order[plan.Cursor + 1]);
        Assert.Equal(QueueMath.OutcomeRemoved, plan.Outcome);
    }

    [Fact]
    public void RemovingThePlayingRowInsideAShuffledOrderHandsOverToTheShuffledSuccessor()
    {
        var plan = QueueMath.PlanRemoveTrack([T("a"), T("b"), T("c"), T("d")], [1, 3, 0, 2], 0, 1);
        Assert.NotNull(plan);
        Assert.Equal(new[] { "a", "c", "d" }, Ids(plan.Queue));
        Assert.Equal(new[] { 2, 0, 1 }, plan.Order);
        Assert.Equal(0, plan.Cursor);
        Assert.Equal(2, plan.Order[plan.Cursor]);
        Assert.Equal(QueueMath.OutcomeActive, plan.Outcome);
    }

    [Fact]
    public void RemovingTheOnlyTrackEmptiesTheQueueAndReportsAStop()
    {
        var plan = QueueMath.PlanRemoveTrack([T("a")], [0], 0, 0);
        Assert.NotNull(plan);
        Assert.Empty(plan.Queue);
        Assert.Empty(plan.Order);
        Assert.Equal(-1, plan.Cursor);
        Assert.Equal(QueueMath.OutcomeActive, plan.Outcome);
    }

    [Fact]
    public void RemovingWithNothingPlayingKeepsTheCursorAtMinusOne()
    {
        var plan = QueueMath.PlanRemoveTrack([T("a"), T("b")], [0, 1], -1, 1);
        Assert.NotNull(plan);
        Assert.Equal(new[] { "a" }, Ids(plan.Queue));
        Assert.Equal(new[] { 0 }, plan.Order);
        Assert.Equal(-1, plan.Cursor);
        Assert.Equal(QueueMath.OutcomeRemoved, plan.Outcome);
    }

    [Fact]
    public void RemoveRefusesJunkInput()
    {
        Assert.Null(QueueMath.PlanRemoveTrack(null, [0], 0, 0));
        Assert.Null(QueueMath.PlanRemoveTrack([T("a")], null, 0, 0));
        Assert.Null(QueueMath.PlanRemoveTrack([T("a")], [0], 0, -1));
        Assert.Null(QueueMath.PlanRemoveTrack([T("a")], [0], 0, 1));
        Assert.Null(QueueMath.PlanRemoveTrack([T("a"), T("b")], [0], 0, 1));
    }
}
