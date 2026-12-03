using MonitorAndStart.v3.Enums;
using MonitorAndStart.v3.Models;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace MonitorAndStart.v3.Jobs
{
    public sealed class PauseJob : Job
    {
        public int Seconds { get; set; }
        public override JobType Type => JobType.Pause;
        public override string Describe() => $"Pause {Seconds} seconds";

        public override async Task<JobResult> ExecuteAsync(JobExecutionContext context, CancellationToken cancellationToken)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            if (!Enabled) return new JobResult { Outcome = JobOutcome.Skipped, Duration = sw.Elapsed };
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(Seconds), cancellationToken);
                return new JobResult { Outcome = JobOutcome.Success, Duration = sw.Elapsed };
            }
            catch (OperationCanceledException)
            {
                return new JobResult { Outcome = JobOutcome.Cancelled, Duration = sw.Elapsed };
            }
        }
    }
}