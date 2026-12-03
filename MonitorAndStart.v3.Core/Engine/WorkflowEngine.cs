using MonitorAndStart.v3.Data;
using MonitorAndStart.v3.Enums;
using MonitorAndStart.v3.Models;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace MonitorAndStart.v3.Engine
{
    public sealed class WorkflowEngine
    {
        private readonly ConcurrentDictionary<int, SemaphoreSlim> _locks = new();
        private readonly ConcurrentDictionary<int, byte> _activeWorkflows = new();
        private readonly ConcurrentDictionary<int, int> _activeJobs = new();
    private readonly ConcurrentDictionary<string, byte> _activeNodes = new();

        public bool IsWorkflowRunning(int workflowId) => _activeWorkflows.ContainsKey(workflowId);

        public bool IsJobRunning(int jobId) => _activeJobs.TryGetValue(jobId, out var count) && count > 0;

    public bool IsNodeRunning(string nodeId) => _activeNodes.ContainsKey(nodeId);

        public async Task<JobResult> ExecuteJobAsync(
            Job job,
            JobExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            if (job is null) throw new ArgumentNullException(nameof(job));
            if (context is null) throw new ArgumentNullException(nameof(context));

            _activeJobs.AddOrUpdate(job.Id, 1, (_, count) => count + 1);
            try
            {
                return await job.ExecuteAsync(context, cancellationToken);
            }
            finally
            {
                _activeJobs.AddOrUpdate(job.Id, 0, (_, count) => Math.Max(0, count - 1));
            }
        }

        public async Task<JobResult> ExecuteNodeAsync(
            WorkflowNode node,
            JobExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            if (node is null) throw new ArgumentNullException(nameof(node));
            if (context is null) throw new ArgumentNullException(nameof(context));

            var job = node.Job;
            if (job is null && node.JobType.HasValue)
                job = JobSerializer.Deserialize(node.JobType.Value, node.Name, node.IsJobEnabled, Environment.MachineName, node.JobJson);
            node.Job = job;

            if (job is null)
                return new JobResult { Outcome = JobOutcome.Skipped, Error = "No job configured" };

            _activeNodes.TryAdd(node.Id, 0);
            try
            {
                return await ExecuteJobAsync(job, context, cancellationToken);
            }
            finally
            {
                _activeNodes.TryRemove(node.Id, out _);
            }
        }

        public async Task<WorkflowRunResult> RunAsync(
            Workflow workflow,
    
            JobExecutionContext baseContext,
            CancellationToken cancellationToken = default,
            Action<string>? log = null)
        {
            if (workflow is null) throw new ArgumentNullException(nameof(workflow));

            var semaphore = _locks.GetOrAdd(workflow.Id, _ => new SemaphoreSlim(1, 1));
            if (!await semaphore.WaitAsync(0, cancellationToken))
                return new WorkflowRunResult { WorkflowId = workflow.Id, Success = false, FailureReason = "Already running", StartedUtc = DateTime.UtcNow, EndedUtc = DateTime.UtcNow };

            _activeWorkflows.TryAdd(workflow.Id, 0);
            var started = DateTime.UtcNow;
            workflow.IsRunning = true;
            workflow.CompletedSuccess = false;
            var steps = new List<StepRunResult>();

            string? failureReason = null;
            bool success = true;

            try
            {
                bool allPathsSucceeded = true;
                string? firstFailureReason = null;
                var startNodeIds = workflow.Nodes.Where(n => n.IsInject && n.Enabled).Select(n => n.Id).ToList();
                if (startNodeIds.Count == 0)
                {
                    if (!string.IsNullOrWhiteSpace(workflow.StartNodeId)) startNodeIds.Add(workflow.StartNodeId!);
                    else if (workflow.Nodes.Count > 0) startNodeIds.Add(workflow.Nodes.First().Id);
                }

                foreach (var startId in startNodeIds)
                {
                    success = true;
                    failureReason = null;
                    var visits = new Dictionary<string, int>();
                    string? current = startId;

                    while (!string.IsNullOrWhiteSpace(current))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var node = workflow.GetNode(current!);
                    if (node is null)
                    {
                        failureReason = $"Unknown node: {current}";
                        success = false;
                        break;
                    }

                    if (!node.Enabled)
                    {
                        steps.Add(new StepRunResult { NodeId = node.Id, JobId = node.JobId, Outcome = JobOutcome.Skipped, StartedUtc = DateTime.UtcNow });
                        current = node.NextOnSkipped ?? node.NextOnSuccess ?? node.NextAlways;
                        continue;
                    }

                    visits.TryGetValue(node.Id, out var v);
                    v++;
                    if (v > Math.Max(1, node.MaxVisits))
                    {
                        failureReason = $"Cycle detected at node {node.Id}";
                        success = false;
                        break;
                    }
                    visits[node.Id] = v;

                    if (node.IsInject)
                    {
                        steps.Add(new StepRunResult { NodeId = node.Id, JobId = null, Outcome = JobOutcome.Success, Attempts = 1, Duration = TimeSpan.Zero, StartedUtc = DateTime.UtcNow });
                        baseContext.Log?.Invoke($"[{workflow.Name}/{node.Id}] Inject node triggered.");
                        current = node.NextOnSuccess ?? node.NextAlways;
                        continue;
                    }

                    Job? job = node.Job;
                    if (job is null && node.JobType.HasValue)
                        job = JobSerializer.Deserialize(node.JobType.Value, node.Name, node.IsJobEnabled, workflow.PcName, node.JobJson);
                    if (job is not null && !node.JobId.HasValue)
                        node.JobId = job.Id;
                    node.Job = job;
                    if (job is not null)
                    {
                        job.Name = string.IsNullOrWhiteSpace(node.Name) ? job.Name : node.Name!;
                        job.Enabled = node.IsJobEnabled;
                    }

                    if (job is { Enabled: false })
                    {
                        steps.Add(new StepRunResult
                        {
                            NodeId = node.Id,
                            JobId = node.JobId,
                            Outcome = JobOutcome.Skipped,
                            StartedUtc = DateTime.UtcNow
                        });
                        baseContext.Log?.Invoke($"[{workflow.Name}/{node.Id}] Job '{job.Name}' is disabled; skipped.");
                        current = node.NextOnSkipped ?? node.NextOnSuccess ?? node.NextAlways;
                        continue;
                    }

                    var nodeStarted = DateTime.UtcNow;
                    JobOutcome outcome = JobOutcome.Skipped;
                    string? error = null;
                    int attempts = 0;
                    var retry = node.Retry ?? new RetryPolicy();
                    int maxAttempts = Math.Max(1, retry.MaxAttempts);
                    _activeNodes.TryAdd(node.Id, 0);

                    for (int attempt = 1; attempt <= maxAttempts; attempt++)
                    {
                        attempts = attempt;
                        if (job is null)
                        {
                            outcome = JobOutcome.Skipped; // no-op
                            error = "No job bound";
                            break;
                        }
                        try
                        {
                            using var attemptCts = node.TimeoutSeconds.HasValue
                                ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
                                : null;
                            if (attemptCts is not null && node.TimeoutSeconds.HasValue)
                                attemptCts.CancelAfter(TimeSpan.FromSeconds(node.TimeoutSeconds.Value));

                            var token = attemptCts?.Token ?? cancellationToken;
                            var ctx = new JobExecutionContext { Force = baseContext.Force, Services = baseContext.Services, Log = msg => { baseContext.Log?.Invoke($"[{workflow.Name}/{node.Id}] {msg}"); log?.Invoke($"[{workflow.Name}/{node.Id}] {msg}"); } };

                            JobResult result;
                            try
                            {
                                result = await ExecuteJobAsync(job, ctx, token);
                            }
                            catch (OperationCanceledException) when (attemptCts is not null && attemptCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
                            {
                                result = new JobResult { Outcome = JobOutcome.TimedOut, Error = "Node timed out" };
                            }
                            outcome = result.Outcome;
                            error = result.Error;
                        }
                        catch (Exception ex)
                        {
                            outcome = JobOutcome.Failure;
                            error = ex.Message;
                        }

                        bool retryable = outcome is JobOutcome.Failure or JobOutcome.TimedOut or JobOutcome.Cancelled;
                        bool shouldRetry = retryable && attempt < maxAttempts && ((retry.RetryOnFailure && outcome == JobOutcome.Failure) || (retry.RetryOnTimeout && outcome == JobOutcome.TimedOut) || outcome == JobOutcome.Cancelled);
                        if (!shouldRetry) break;

                        var delay = TimeSpan.FromTicks(retry.InitialDelay.Ticks * (long)Math.Pow(retry.BackoffMultiplier, attempt - 1));
                        if (delay > retry.MaxDelay) delay = retry.MaxDelay;
                        if (delay > TimeSpan.Zero)
                            await Task.Delay(delay, cancellationToken);
                    }

                    _activeNodes.TryRemove(node.Id, out _);
                    var stepDuration = DateTime.UtcNow - nodeStarted;
                    steps.Add(new StepRunResult
                    {
                        NodeId = node.Id,
                        JobId = node.JobId,
                        Outcome = outcome,
                        Attempts = attempts,
                        Duration = stepDuration,
                        Error = error,
                        StartedUtc = nodeStarted
                    });

                    // Determine next node.
                    string? next = outcome switch
                    {
                        JobOutcome.Success => node.NextOnSuccess ?? node.NextAlways,
                        JobOutcome.Skipped => node.NextOnSkipped ?? node.NextOnSuccess ?? node.NextAlways,
                        JobOutcome.TimedOut => node.NextOnTimeout ?? node.NextOnFailure ?? node.NextAlways,
                        JobOutcome.Cancelled => node.NextOnCancelled ?? node.NextOnFailure ?? node.NextAlways,
                        _ => node.NextOnFailure ?? node.NextAlways
                    };

                    if (string.Equals(next, current, StringComparison.Ordinal))
                    {
                        // avoid infinite self loop unless retry semantics desired
                        failureReason = $"Self-loop at node {node.Id}";
                        success = false;
                        break;
                    }
                    current = next;
                }

                success = success && !steps.Any(s => s.Outcome == JobOutcome.Failure || s.Outcome == JobOutcome.TimedOut || s.Outcome == JobOutcome.Cancelled);
                if (!success && failureReason is null)
                    failureReason = steps.LastOrDefault(s => s.Error is not null)?.Error;

                allPathsSucceeded = allPathsSucceeded && success;
                if (firstFailureReason is null) firstFailureReason = failureReason;
                }
                success = allPathsSucceeded;
                failureReason = firstFailureReason;
            }
            catch (OperationCanceledException)
            {
                success = false;
                failureReason = "Cancelled";
            }
            catch (Exception ex)
            {
                success = false;
                failureReason = ex.Message;
            }
            finally
            {
                workflow.CompletedSuccess = success;
                workflow.IsRunning = false;
                _activeWorkflows.TryRemove(workflow.Id, out _);
                semaphore.Release();
            }

            return new WorkflowRunResult
            {
                WorkflowId = workflow.Id,
                Success = success,
                FailureReason = failureReason,
                StartedUtc = started,
                EndedUtc = DateTime.UtcNow,
                Steps = steps
            };
        }
    }
}