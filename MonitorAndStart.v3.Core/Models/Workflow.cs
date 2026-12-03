using Dapper.Contrib.Extensions;
using MonitorAndStart.v3.Enums;
using System;
using System.Collections.Generic;

namespace MonitorAndStart.v3.Models
{
    [Table("workflows")]
    public class Workflow
    {
        [Key]
        public int Id { get; set; } = -1;
        public string PcName { get; set; } = Environment.MachineName;
        public string Name { get; set; } = string.Empty;
        public bool Enabled { get; set; } = true;
        public bool RunOnStart { get; set; }
        public bool Notify { get; set; }
        public DateTime LastRun { get; set; }
        public DateTime NextTimeToRun { get; set; }

        public string GraphJson { get; set; } = string.Empty;
        public string ScheduleJson { get; set; } = string.Empty;

        [Computed]
        public string? StartNodeId { get; set; }
        [Computed]
        public List<WorkflowNode> Nodes { get; set; } = new();
        [Computed]
        public WorkflowSchedule Schedule { get; set; } = new();

        [Computed]
        public List<WorkflowNode> OrderedNodes
        {
            get
            {
                // Walk the graph from the start node so nodes are listed in execution order.
                var result = new List<WorkflowNode>();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                var visitedNodes = new HashSet<string>(StringComparer.Ordinal);
                var queue = new Queue<string>();
                if (!string.IsNullOrWhiteSpace(StartNodeId)) queue.Enqueue(StartNodeId!);
                else if (Nodes.Count > 0) queue.Enqueue(Nodes[0].Id);

                while (queue.Count > 0)
                {
                    var id = queue.Dequeue();
                    if (!visitedNodes.Add(id)) continue;
                    var node = GetNode(id);
                    if (node is null) continue;
                    if (seen.Add(node.Id)) result.Add(node);
                    foreach (var next in new[] { node.NextOnSuccess, node.NextOnFailure, node.NextAlways, node.NextOnSkipped, node.NextOnTimeout, node.NextOnCancelled })
                    {
                        if (!string.IsNullOrWhiteSpace(next) && !visitedNodes.Contains(next!))
                            queue.Enqueue(next!);
                    }
                }

                foreach (var node in Nodes)
                {
                    if (seen.Add(node.Id)) result.Add(node);
                }
                return result;
            }
        }

        [Computed]
        public bool IsRunning { get; set; }
        [Computed]
        public bool CompletedSuccess { get; set; }

        public WorkflowNode? GetNode(string id) => Nodes.FirstOrDefault(n => n.Id == id);

        public bool ApplyRunResult(bool success, DateTime now)
        {
            CompletedSuccess = success;
            LastRun = now;

            if (success)
            {
                Schedule.ConsecutiveFailures = 0;
                Schedule.TerminalFailureNotified = false;
                var next = Schedule.ComputeNext(now, now);
                NextTimeToRun = next ?? now.Add(Schedule.Interval <= TimeSpan.Zero ? TimeSpan.FromMinutes(1) : Schedule.Interval);
                return false;
            }

            Schedule.ConsecutiveFailures++;
            Schedule.LastFailureUtc = now;

            int maxRetries = Math.Max(1, Schedule.MaxRetryAttempts);
            if (Schedule.ConsecutiveFailures < maxRetries)
            {
                TimeSpan initial = Schedule.RetryInitialDelay <= TimeSpan.Zero ? Schedule.Interval : Schedule.RetryInitialDelay;
                if (initial <= TimeSpan.Zero) initial = TimeSpan.FromMinutes(1);
                double multiplier = Schedule.RetryBackoffMultiplier <= 1 ? 2 : Schedule.RetryBackoffMultiplier;
                TimeSpan delay = TimeSpan.FromTicks((long)(initial.Ticks * Math.Pow(multiplier, Schedule.ConsecutiveFailures - 1)));
                if (delay > Schedule.RetryMaxDelay) delay = Schedule.RetryMaxDelay;
                if (delay < TimeSpan.Zero) delay = TimeSpan.Zero;
                NextTimeToRun = now.Add(delay);
                return false;
            }

            bool terminal = !Schedule.TerminalFailureNotified;
            Schedule.TerminalFailureNotified = true;

            if (Schedule.AutoDisableAfterMaxRetries)
            {
                Enabled = false;
            }
            else
            {
                TimeSpan interval = Schedule.Interval <= TimeSpan.Zero ? TimeSpan.FromMinutes(1) : Schedule.Interval;
                NextTimeToRun = now.Add(interval);
            }

            return terminal;
        }

        public void UpdateTimes()
        {
            LastRun = DateTime.Now;
            if (CompletedSuccess)
            {
                var next = Schedule.ComputeNext(DateTime.Now, LastRun);
                if (next.HasValue) NextTimeToRun = next.Value;
            }
        }
    }
}