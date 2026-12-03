using MonitorAndStart.v3.Enums;
using MonitorAndStart.v3.Models;
using System;
using System.Collections.Generic;

namespace MonitorAndStart.v3.Engine
{
    public sealed class StepRunResult
    {
        public string NodeId { get; init; } = string.Empty;
        public int? JobId { get; init; }
        public JobOutcome Outcome { get; init; }
        public int Attempts { get; init; }
        public TimeSpan Duration { get; init; }
        public string? Error { get; init; }
        public DateTime StartedUtc { get; init; }
    }

    public sealed class WorkflowRunResult
    {
        public int? RunId { get; init; }
        public int WorkflowId { get; init; }
        public bool Success { get; init; }
        public string? FailureReason { get; init; }
        public DateTime StartedUtc { get; init; }
        public DateTime EndedUtc { get; init; }
        public List<StepRunResult> Steps { get; init; } = new();
    }
}