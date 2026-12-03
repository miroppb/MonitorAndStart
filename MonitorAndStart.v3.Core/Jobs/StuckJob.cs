using MonitorAndStart.v3.Enums;
using MonitorAndStart.v3.Models;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace MonitorAndStart.v3.Jobs
{
    public sealed class StuckJob : Job
    {
        public string FileName { get; set; } = string.Empty;
        public int StuckLongerThanMinutes { get; set; }
        public override JobType Type => JobType.Stuck;
        public override string Describe() => $"Stuck: {Path.GetFileName(FileName)} > {StuckLongerThanMinutes} min";

        public override async Task<JobResult> ExecuteAsync(JobExecutionContext context, CancellationToken cancellationToken)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            if (!Enabled) return new JobResult { Outcome = JobOutcome.Skipped, Duration = sw.Elapsed };

            if (!File.Exists(FileName))
                return new JobResult { Outcome = JobOutcome.Success, Duration = sw.Elapsed };

            try
            {
                var created = File.GetCreationTime(FileName);
                if (created > DateTime.Now.AddMinutes(-StuckLongerThanMinutes))
                    return new JobResult { Outcome = JobOutcome.Success, Duration = sw.Elapsed };

                File.Delete(FileName);
                context.Log?.Invoke($"Deleted stuck file {FileName}");
                return new JobResult { Outcome = JobOutcome.Success, Duration = sw.Elapsed };
            }
            catch (Exception ex)
            {
                context.Log?.Invoke($"Failed deleting {FileName}: {ex.Message}");
                return new JobResult { Outcome = JobOutcome.Failure, Error = ex.Message, Duration = sw.Elapsed };
            }
        }
    }
}