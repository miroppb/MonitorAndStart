using MonitorAndStart.v3.Enums;
using MonitorAndStart.v3.Models;
using System;
using System.ServiceProcess;
using System.Threading;
using System.Threading.Tasks;

namespace MonitorAndStart.v3.Jobs
{
    public sealed class ServiceJob : Job
    {
        public string ServiceName { get; set; } = string.Empty;
        public override JobType Type => JobType.Service;
        public override string Describe() => $"Service: {ServiceName}";

        public override Task<JobResult> ExecuteAsync(JobExecutionContext context, CancellationToken cancellationToken)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            if (!Enabled) return Task.FromResult(new JobResult { Outcome = JobOutcome.Skipped, Duration = sw.Elapsed });

            try
            {
                using var sc = new ServiceController(ServiceName);
                try { sc.Stop(); sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30)); }
                catch { }
                sc.Start();
                sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
                return Task.FromResult(new JobResult { Outcome = JobOutcome.Success, Duration = sw.Elapsed });
            }
            catch (Exception ex)
            {
                return Task.FromResult(new JobResult { Outcome = JobOutcome.Failure, Error = ex.Message, Duration = sw.Elapsed });
            }
        }
    }
}