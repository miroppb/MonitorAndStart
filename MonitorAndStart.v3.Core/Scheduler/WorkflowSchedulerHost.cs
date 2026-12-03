using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MonitorAndStart.v3.Data;
using MonitorAndStart.v3.Engine;
using MonitorAndStart.v3.Enums;
using MonitorAndStart.v3.Models;

namespace MonitorAndStart.v3.Scheduler
{
    public sealed class WorkflowSchedulerHost : BackgroundService
    {
        private readonly IWorkflowRepository _workflowRepository;
    
        private readonly WorkflowEngine _engine;
        private readonly IServiceProvider? _services;
        private readonly ILogger<WorkflowSchedulerHost>? _logger;
        private readonly TimeSpan _pollInterval;
        private readonly Action<string>? _log;
        private readonly HashSet<int> _startupRuns = new();

        public WorkflowSchedulerHost(
            IWorkflowRepository workflowRepository,
    
            WorkflowEngine engine,
            IServiceProvider? services = null,
            ILogger<WorkflowSchedulerHost>? logger = null,
            TimeSpan? pollInterval = null,
            Action<string>? log = null)
        {
            _workflowRepository = workflowRepository;

            _engine = engine;
            _services = services;
            _logger = logger;
            _pollInterval = pollInterval ?? TimeSpan.FromSeconds(15);
            _log = log;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try { await RunDueOnceAsync(stoppingToken); }
                catch (Exception ex) { Report("Scheduler loop failure: " + ex.Message, ex); }
                await Task.Delay(_pollInterval, stoppingToken);
            }
        }

        private void Report(string message, Exception? exception = null)
        {
            if (exception is null)
                _logger?.LogInformation("{Message}", message);
            else
                _logger?.LogError(exception, "{Message}", message);
            _log?.Invoke(message);
        }

        public async Task RunDueOnceAsync(CancellationToken cancellationToken)
        {
            var pcName = Environment.MachineName;
            var workflows = await _workflowRepository.GetAllAsync(pcName);


            var now = DateTime.Now;
            foreach (var wf in workflows.Where(w => w.Enabled))
            {
                if (wf.RunOnStart && _startupRuns.Add(wf.Id))
                {
                    Report($"Workflow '{wf.Name}' is running because it is configured for application startup.");
                    await RunWorkflowAsync(wf, force: true, cancellationToken);
                    continue;
                }

                // Manual-only workflows never become due on their own, even if an old
                // row still carries a NextTimeToRun value from a previous schedule.
                if (wf.Schedule.Kind == ScheduleKind.ManualOnly)
                    continue;

                if (wf.NextTimeToRun == default)
                    wf.NextTimeToRun = wf.Schedule.ComputeNext(now, wf.LastRun) ?? now;

                if (wf.NextTimeToRun <= now)
                {
                    Report($"Workflow '{wf.Name}' is due; starting scheduled run.");
                    await RunWorkflowAsync(wf, force: false, cancellationToken);
                }
            }
        }

        private async Task RunWorkflowAsync(Workflow workflow, bool force, CancellationToken cancellationToken)
        {
            var context = new JobExecutionContext { Force = force, Services = _services };
            var result = await _engine.RunAsync(workflow, context, cancellationToken, msg => Report(msg));

            bool terminalFailure = workflow.ApplyRunResult(result.Success, DateTime.Now);
            if (!await _workflowRepository.UpdateAsync(workflow))
                Report($"Workflow '{workflow.Name}' finished, but its schedule state could not be saved.");
            Report($"Workflow '{workflow.Name}' finished: success={result.Success}, steps={result.Steps.Count}, next run={workflow.NextTimeToRun:G}.");

            if (!workflow.Notify)
                return;

            try
            {
                var settings = await new MySqlSettingsRepository(
                    () => new MySqlConnector.MySqlConnection(MonitorAndStart.v3.Data.Db.ConnectionString))
                    .GetAsync(Environment.MachineName);
                if (settings is null)
                {
                    Report($"Notification for '{workflow.Name}' was not sent: no notification settings are configured.");
                    return;
                }

                bool sent = await new NotificationProvider().SendNotification(
                    settings.NotificationEngine,
                    settings.ApiChannel,
                    $"{workflow.Name} has finished running. Result: {(result.Success ? "Success" : "Failed")}{(terminalFailure ? " (disabled after repeated failures)" : string.Empty)}");
                if (!sent)
                    Report($"Notification for '{workflow.Name}' was not sent: check the notification engine and channel in Settings.");
            }
            catch (Exception ex)
            {
                Report($"Notification for '{workflow.Name}' failed: {ex.Message}", ex);
            }
        }
    }
}