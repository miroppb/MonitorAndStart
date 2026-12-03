using Dapper;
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
    public static class LegacyV2Migrator
    {
        public static async Task MigrateAsync(string v2ConnectionString, string v3ConnectionString)
        {
            if (string.IsNullOrWhiteSpace(v2ConnectionString) || string.IsNullOrWhiteSpace(v3ConnectionString))
                throw new ArgumentException("Both v2 and v3 connection strings are required.");

            // Copy jobs verbatim (same schema/payload) into v3.
            using (var v2 = new MySqlConnection(v2ConnectionString))
            using (var v3 = new MySqlConnection(v3ConnectionString))
            {
                await v2.OpenAsync();
                await v3.OpenAsync();

                // Reset target tables (assumes a blank/import v3 database).
                using (var reset = v3.CreateCommand())
                {
                    reset.CommandText = "DELETE FROM workflows; DELETE FROM jobs; ALTER TABLE jobs AUTO_INCREMENT = 1; ALTER TABLE workflows AUTO_INCREMENT = 1;";
                    await reset.ExecuteNonQueryAsync();
                }

                var legacyJobs = (await v2.QueryAsync<dynamic>("SELECT id, enabled, pcname, type, name, json FROM jobs")).ToList();

                foreach (var row in legacyJobs)
                {
                    using var insert = v3.CreateCommand();
                    insert.CommandText = "INSERT INTO jobs (id, enabled, pcname, type, name, json) VALUES (@id, @enabled, @pcname, @type, @name, @json)";
                    insert.Parameters.AddWithValue("@id", (int)row.id);
                    insert.Parameters.AddWithValue("@enabled", (int)row.enabled);
                    insert.Parameters.AddWithValue("@pcname", (string)(row.pcname ?? Environment.MachineName));
                    insert.Parameters.AddWithValue("@type", (int)row.type);
                    insert.Parameters.AddWithValue("@name", (string)(row.name ?? "Unnamed"));
                    insert.Parameters.AddWithValue("@json", (string)(row.json ?? "{}"));
                    await insert.ExecuteNonQueryAsync();
                }

                var legacyWorkflows = (await v2.QueryAsync<LegacyWorkflow>("SELECT id, pcname, name, jobIDs, intervalinminutes, selectedinterval, nexttimetorun, lastrun, runonstart, enabled, notify FROM workflows")).ToList();

                var workflowRepo = new MySqlWorkflowRepository(() => new MySqlConnection(v3ConnectionString));
                foreach (var lw in legacyWorkflows)
                {
                    var ids = string.IsNullOrWhiteSpace(lw.JobIDs)
                        ? Array.Empty<int>()
                        : lw.JobIDs.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(s => int.Parse(s.Trim())).ToArray();

                    var nodes = new List<WorkflowNode>();
                    string? prevId = null;
                    int i = 0;
                    foreach (var jobId in ids)
                    {
                        var node = new WorkflowNode
                        {
                            JobId = jobId,
                            X = 50 + (i % 4) * 190,
                            Y = 50 + (i / 4) * 130
                        };
                        if (prevId is not null)
                        {
                            var prevNode = nodes.First(n => n.Id == prevId);
                            // V2 runs jobs sequentially even after a failure.
                            prevNode.NextAlways = node.Id;
                        }
                        nodes.Add(node);
                        prevId = node.Id;
                        i++;
                    }

                    var schedule = new WorkflowSchedule
                    {
                        Kind = ScheduleKind.Interval,
                        Interval = TimeSpan.FromMinutes(lw.IntervalInMinutes <= 0 ? 1 : lw.IntervalInMinutes)
                    };

                    var wf = new Workflow
                    {
                        PcName = string.IsNullOrWhiteSpace(lw.PcName) ? Environment.MachineName : lw.PcName,
                        Name = string.IsNullOrWhiteSpace(lw.Name) ? "Imported workflow" : lw.Name,
                        Enabled = lw.Enabled != 0,
                        RunOnStart = lw.RunOnStart != 0,
                        Notify = lw.Notify != 0,
                        Nodes = nodes,
                        StartNodeId = nodes.FirstOrDefault()?.Id,
                        Schedule = schedule,
                        LastRun = lw.LastRun == default ? DateTime.Now : lw.LastRun,
                        NextTimeToRun = lw.NextTimeToRun == default ? DateTime.Now.AddMinutes(1) : lw.NextTimeToRun
                    };

                    await workflowRepo.InsertAsync(wf);
                }

                // Fix auto increments based on max ids.
                using (var fixJobs = v3.CreateCommand())
                {
                    fixJobs.CommandText = "ALTER TABLE jobs AUTO_INCREMENT = 0;"; // mysql resets to max+1 in modern versions
                    await fixJobs.ExecuteNonQueryAsync();
                }
                using (var fixWorkflows = v3.CreateCommand())
                {
                    fixWorkflows.CommandText = "ALTER TABLE workflows AUTO_INCREMENT = 0;";
                    await fixWorkflows.ExecuteNonQueryAsync();
                }
            }
        }

        private sealed class LegacyWorkflow
        {
            public int Id { get; set; }
            public string PcName { get; set; } = string.Empty;
            public string Name { get; set; } = string.Empty;
            public string JobIDs { get; set; } = string.Empty;
            public int IntervalInMinutes { get; set; }
            public int SelectedInterval { get; set; }
            public DateTime NextTimeToRun { get; set; }
            public DateTime LastRun { get; set; }
            public int RunOnStart { get; set; }
            public int Enabled { get; set; }
            public int Notify { get; set; }
        }
    }
}