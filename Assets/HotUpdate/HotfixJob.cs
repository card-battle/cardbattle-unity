/// <summary>
/// Base class for a hotfix job. Inherit this for each new fix, then register the
/// instance against a scene name in HotfixRunner.JobsByScene — the runner decides
/// which scenes get which jobs, not the job itself.
/// </summary>
public abstract class HotfixJob
{
    /// <summary>Seconds to wait after the scene loads before the first Execute() call. 0 (default) = run immediately.</summary>
    public virtual float DelaySeconds => 0f;

    /// <summary>0 (default) = run once (after DelaySeconds) and stop. Greater than 0 = also repeat at this interval while the scene stays active.</summary>
    public virtual float RepeatIntervalSeconds => 0f;

    public abstract void Execute();
}
