namespace MonitorAndStart.v3.Enums
{
    public enum JobType
    {
        File = 0,
        Service = 1,
        Stuck = 2,
        Script = 3,
        Api = 4,
        Pause = 5
    }

    public enum JobOutcome
    {
        Success = 0,
        Failure = 1,
        Skipped = 2,
        Cancelled = 3,
        TimedOut = 4
    }

    public enum ScheduleKind
    {
        ManualOnly,
        Interval,
        Daily,
        Weekly,
        CronLike,        // simple subset
        OneTime,
        EveryNDaysAtTime
    }

    public enum MisfirePolicy
    {
        Skip,
        RunNow,
        RunOnceCatchUp
    }
}