namespace HuaweiMusic.Core;

public enum SessionSaveOutcome
{
    Replace,
    Preserve,
    MemoryOnly,
}

public static class SessionTransition
{
    public static SessionSaveOutcome Outcome(bool hasPreviousSession, bool persisted)
    {
        if (persisted)
        {
            return SessionSaveOutcome.Replace;
        }

        return hasPreviousSession ? SessionSaveOutcome.Preserve : SessionSaveOutcome.MemoryOnly;
    }
}
