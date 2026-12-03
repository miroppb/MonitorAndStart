using Dapper;
using Dapper.Contrib.Extensions;
using MonitorAndStart.v3.Enums;
using MonitorAndStart.v3.Models;
using MySqlConnector;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace MonitorAndStart.v3.Data
{
    public class MySqlWorkflowRepository : IWorkflowRepository
    {
        private readonly Func<MySqlConnection> _factory;
        public MySqlWorkflowRepository(Func<MySqlConnection>? factory = null) => _factory = factory ?? Db.Open;

        public async Task<IReadOnlyList<Workflow>> GetAllAsync(string pcName)
        {
            using var db = _factory();
            var rows = await db.QueryAsync<Workflow>("SELECT * FROM workflows WHERE pcname = @pcName", new { pcName });
            // Dapper maps columns to properties; complex lists handled by hydrating from JSON columns.
            var result = new List<Workflow>();
            foreach (var row in rows)
            {
                Hydrate(row);
                result.Add(row);
            }
            return result;
        }

        public async Task<Workflow?> GetAsync(int id)
        {
            using var db = _factory();
            var row = await db.QueryFirstOrDefaultAsync<Workflow>("SELECT * FROM workflows WHERE id = @id", new { id });
            if (row is not null) Hydrate(row);
            return row;
        }

        public async Task<int> InsertAsync(Workflow workflow)
        {
            using var db = _factory();
            Serialize(workflow);
            workflow.PcName = string.IsNullOrWhiteSpace(workflow.PcName) ? Environment.MachineName : workflow.PcName;
            return (int)await db.InsertAsync(workflow);
        }

        public async Task<bool> UpdateAsync(Workflow workflow)
        {
            using var db = _factory();
            Serialize(workflow);
            return await db.UpdateAsync(workflow);
        }

        public async Task<bool> DeleteAsync(int workflowId, bool deleteUnusedJobs)
        {
            using var db = _factory();
            return await db.DeleteAsync(new Workflow { Id = workflowId });
        }

        private static void Serialize(Workflow workflow)
        {
            workflow.Schedule.Normalize();
            var doc = new WorkflowDocument { StartNodeId = workflow.StartNodeId, Nodes = workflow.Nodes };
            workflow.GraphJson = JsonConvert.SerializeObject(doc, Formatting.None);
            workflow.ScheduleJson = JsonConvert.SerializeObject(workflow.Schedule, Formatting.None);
        }

        private static void Hydrate(Workflow workflow)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(workflow.GraphJson))
                {
                    var doc = JsonConvert.DeserializeObject<WorkflowDocument>(workflow.GraphJson);
                    if (doc is not null)
                    {
                        workflow.StartNodeId = doc.StartNodeId;
                        workflow.Nodes = doc.Nodes ?? new List<WorkflowNode>();
                    }
                    foreach (var node in workflow.Nodes)
                    {
                        if (node.Job is null && node.JobType.HasValue)
                            node.Job = JobSerializer.Deserialize(node.JobType.Value, node.Name, node.IsJobEnabled, workflow.PcName, node.JobJson);
                        if (node.Job is not null)
                        {
                            node.Name = string.IsNullOrWhiteSpace(node.Name) ? node.Job.Name : node.Name;
                            node.Job.Name = node.Name ?? node.Job.Name;
                            node.Job.Enabled = node.IsJobEnabled;
                        }
                    }
                }
            }
            catch { }
            try
            {
                if (!string.IsNullOrWhiteSpace(workflow.ScheduleJson))
                    workflow.Schedule = JsonConvert.DeserializeObject<WorkflowSchedule>(workflow.ScheduleJson) ?? new WorkflowSchedule();
            }
            catch { }

            var scheduleRepaired = workflow.Schedule.Normalize();
            if (scheduleRepaired && workflow.Schedule.Kind != ScheduleKind.ManualOnly)
            {
                // Legacy corruption changed which days the schedule really ran on, so
                // the persisted NextTimeToRun may point at the wrong day. Recompute it
                // from the repaired schedule (the next successful save persists this).
                var repairedNext = workflow.Schedule.ComputeNext(
                    DateTime.Now,
                    workflow.LastRun == default ? null : workflow.LastRun);
                if (repairedNext.HasValue) workflow.NextTimeToRun = repairedNext.Value;
            }

            // Runtime defaults. Manual-only workflows deliberately have no next run.
            if (workflow.NextTimeToRun == default && workflow.Schedule.Kind != ScheduleKind.ManualOnly)
                workflow.NextTimeToRun = DateTime.Now;
        }

        private sealed class WorkflowDocument
        {
            public string? StartNodeId { get; set; }
            public List<WorkflowNode>? Nodes { get; set; }
        }
    }
}