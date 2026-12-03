using MonitorAndStart.v3.Enums;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace MonitorAndStart.v3.Models
{
    public abstract class Job
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string PcName { get; set; } = Environment.MachineName;
        public bool Enabled { get; set; } = true;
        /// <summary>Markdown notes shown in the workflow editor when this job is selected.</summary>
        public string Description { get; set; } = string.Empty;

        public abstract JobType Type { get; }
        public abstract string Describe();
        public abstract Task<JobResult> ExecuteAsync(JobExecutionContext context, CancellationToken cancellationToken = default);

        public virtual void ResetRunState() { }
    }

    public sealed class JobResult
    {
        public JobOutcome Outcome { get; init; } = JobOutcome.Success;
        public bool Success => Outcome is JobOutcome.Success or JobOutcome.Skipped;
        public string? Error { get; init; }
        public TimeSpan Duration { get; init; }
        public string? Output { get; init; }
        public Dictionary<string, object?> Variables { get; init; } = new();
    }

    public sealed class JobExecutionContext
    {
        public bool Force { get; init; }
        public IServiceProvider? Services { get; init; }
        public Action<string>? Log { get; init; }
    }
}