using MonitorAndStart.v3.Data;
using MonitorAndStart.v3.Engine;
using MonitorAndStart.v3.Enums;
using MonitorAndStart.v3.Jobs;
using MonitorAndStart.v3.Models;
using System;
using System.Linq;
using System.Threading.Tasks;

class Program
{
    static async Task Main(string[] args)
    {
        if (args.Contains("--smoke", StringComparer.OrdinalIgnoreCase))
        {
            await SmokeAsync();
            return;
        }

        if (args.Contains("--migrate", StringComparer.OrdinalIgnoreCase))
        {
            var v2 = Environment.GetEnvironmentVariable("MAS_V2_DB");
            var v3 = Environment.GetEnvironmentVariable("MAS_V3_DB");
            if (string.IsNullOrWhiteSpace(v2) || string.IsNullOrWhiteSpace(v3))
            {
                Console.WriteLine("Set MAS_V2_DB and MAS_V3_DB environment variables.");
                return;
            }
            await LegacyV2Migrator.MigrateAsync(v2, v3);
            Console.WriteLine("Migration completed.");
            return;
        }

        Db.ConnectionString = Environment.GetEnvironmentVariable("MAS_DB") ?? Db.ConnectionString;

        var wfRepo = new MySqlWorkflowRepository();
        var engine = new WorkflowEngine();

        var workflows = await wfRepo.GetAllAsync(Environment.MachineName);
        Console.WriteLine($"Loaded {workflows.Count} workflows.");

        foreach (var wf in workflows.Where(w => w.Enabled))
        {
            var ctx = new JobExecutionContext { Force = true, Log = Console.WriteLine };
            var result = await engine.RunAsync(wf, ctx);
            Console.WriteLine($"Workflow {wf.Name}: success={result.Success} steps={result.Steps.Count} reason={result.FailureReason}");
        }
    }

    static async Task SmokeAsync()
    {
        var okJob = new PauseJob { Id = 1, Name = "Pause OK", Seconds = 0, Enabled = true };
        var failingJob = new StuckJob { Id = 3, Name = "Stuck fail", FileName = "C:\\definitely-missing.txt", StuckLongerThanMinutes = 1, Enabled = true };

        var nodeA = new WorkflowNode { Id = "a", Job = okJob, JobType = JobSerializer.TypeOf(okJob), JobJson = JobSerializer.Serialize(okJob), Name = okJob.Name, NextOnSuccess = "b", NextOnFailure = "c" };
        var nodeB = new WorkflowNode { Id = "b", Job = failingJob, JobType = JobSerializer.TypeOf(failingJob), JobJson = JobSerializer.Serialize(failingJob), Name = failingJob.Name, NextOnSuccess = "done", NextOnFailure = "done" };
        var nodeC = new WorkflowNode { Id = "c", Job = okJob, JobType = JobSerializer.TypeOf(okJob), JobJson = JobSerializer.Serialize(okJob), Name = okJob.Name };
        var done = new WorkflowNode { Id = "done", Job = okJob, JobType = JobSerializer.TypeOf(okJob), JobJson = JobSerializer.Serialize(okJob), Name = okJob.Name };

        var wf = new Workflow
        {
            Id = 999,
            Name = "Smoke",
            Nodes = new() { nodeA, nodeB, nodeC, done },
            StartNodeId = "a",
            Enabled = true,
            Schedule = new WorkflowSchedule { Kind = ScheduleKind.ManualOnly }
        };
        var ctx = new JobExecutionContext { Force = true, Log = Console.WriteLine };
        var engine = new WorkflowEngine();
        var result = await engine.RunAsync(wf, ctx);
        Console.WriteLine($"SMOKE: success={result.Success} steps={result.Steps.Count} reason={result.FailureReason}");
        foreach (var s in result.Steps)
            Console.WriteLine($"  node={s.NodeId} outcome={s.Outcome} attempts={s.Attempts} error={s.Error}");
    }
}