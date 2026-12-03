# MonitorAndStart v3 (engine + data foundation)

This folder contains the redesigned engine and persistence layer for version 3. UI is not yet ported; version 2 remains usable while migration is in progress.

## What changed

- `Job.ExecuteAsync(...)` now returns `JobResult` with outcome/error/duration/variables.
- Workflows are now directed graphs (nodes + success/failure/skipped/timeout/cancelled edges).
- Each node owns retry policy, timeout, and max visit count (cycle guard).
- Scheduling uses `WorkflowSchedule` with daily/weekly times, interval, one-time, misfire policies and jitter.
- A background scheduler (`WorkflowSchedulerHost`) polls for due workflows instead of a fixed one-minute timer.
- MySQL schema added in `Sql/schema.sql`.

## Migration from v2

1. Run `Sql/schema.sql`.
2. v2 jobs map directly by `jobs.type` and JSON payload.
3. Convert each v2 workflow linear job list into a v3 graph:
   - Start node = first job.
   - Each node `NextOnSuccess` = following job id.
   - Set `NextOnFailure` to a terminal node or omitempty to stop.
4. Intervals convert to `WorkflowSchedule` (Interval kind).
5. `scripts/jobs` values remain compatible.