namespace HuaweiMusic.Core.Tests;

public sealed class SessionTransitionTests
{
    [Fact]
    public void FailedReplacementPreservesAnExistingSession()
    {
        Assert.Equal(SessionSaveOutcome.Preserve, SessionTransition.Outcome(true, false));
    }

    [Fact]
    public void FirstLoginMayRemainMemoryOnlyWhenSecurePersistenceIsUnavailable()
    {
        Assert.Equal(SessionSaveOutcome.MemoryOnly, SessionTransition.Outcome(false, false));
    }

    [Fact]
    public void PersistedCandidateReplacesThePreviousSession()
    {
        Assert.Equal(SessionSaveOutcome.Replace, SessionTransition.Outcome(true, true));
    }
}
