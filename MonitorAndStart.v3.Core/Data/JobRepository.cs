using Dapper;
using Dapper.Contrib.Extensions;
using MonitorAndStart.v3.Jobs;
using MonitorAndStart.v3.Models;
using MySqlConnector;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace MonitorAndStart.v3.Data
{
    public class MySqlJobRepository : IJobRepository
    {
        private readonly Func<MySqlConnection> _factory;
        public MySqlJobRepository(Func<MySqlConnection>? factory = null) => _factory = factory ?? Db.Open;

        public async Task<IReadOnlyList<Job>> GetAllAsync(string pcName)
        {
            using var db = _factory();
            var rows = await db.QueryAsync<TempJob>("SELECT * FROM jobs WHERE pcname = @pcName", new { pcName });
            return rows.Select(MapFromTemp).Where(j => j is not null).Cast<Job>().ToList();
        }

        public async Task<int> InsertAsync(Job job)
        {
            using var db = _factory();
            var temp = MapToTemp(job);
            temp.PcName = job.PcName;
            return (int)await db.InsertAsync(temp);
        }

        public async Task<bool> UpdateAsync(Job job)
        {
            using var db = _factory();
            var temp = MapToTemp(job);
            temp.Id = job.Id;
            temp.PcName = job.PcName;
            return await db.UpdateAsync(temp);
        }

        public async Task<bool> DeleteAsync(int jobId)
        {
            using var db = _factory();
            try
            {
                await db.ExecuteAsync("DELETE FROM jobs WHERE id = @id", new { id = jobId });
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static Job? MapFromTemp(TempJob t)
        {
            try
            {
                switch (t.Type)
                {
                    case 0:
                        var f = JsonConvert.DeserializeObject<FileJobJson>(t.Json)!;
                        return new FileJob { Id = t.Id, Enabled = t.Enabled, Name = t.Name, PcName = t.PcName, FileName = f.FileName ?? "", Parameters = f.Parameters ?? "", Restart = f.Restart, RunAsAdmin = f.RunAsAdmin, RunOnce = f.RunOnce, ConsoleApp = f.ConsoleApp, Description = f.Description ?? "" };
                    case 1:
                        var s = JsonConvert.DeserializeObject<ServiceJobJson>(t.Json)!;
                        return new ServiceJob { Id = t.Id, Enabled = t.Enabled, Name = t.Name, PcName = t.PcName, ServiceName = s.ServiceName ?? "", Description = s.Description ?? "" };
                    case 2:
                        var st = JsonConvert.DeserializeObject<StuckJobJson>(t.Json)!;
                        return new StuckJob { Id = t.Id, Enabled = t.Enabled, Name = t.Name, PcName = t.PcName, FileName = st.FileName ?? "", StuckLongerThanMinutes = st.StuckLongerThanMinutes, Description = st.Description ?? "" };
                    case 3:
                        var sc = JsonConvert.DeserializeObject<ScriptJobJson>(t.Json)!;
                        return new ScriptJob { Id = t.Id, Enabled = t.Enabled, Name = t.Name, PcName = t.PcName, FileName = sc.FileName ?? "", Parameters = sc.Parameters ?? "", RunAsAdmin = sc.RunAsAdmin, RunHidden = sc.RunHidden, RunOnce = sc.RunOnce, TimeoutSeconds = sc.TimeoutSeconds, Description = sc.Description ?? "" };
                    case 4:
                        var a = JsonConvert.DeserializeObject<ApiJobJson>(t.Json)!;
                        return new ApiJob { Id = t.Id, Enabled = t.Enabled, Name = t.Name, PcName = t.PcName, Url = a.Url ?? "", Cookies = a.Cookies ?? "", Output = a.Output ?? "", NotifyOnFailureButComplete = a.NotifyOnFailureButComplete, Description = a.Description ?? "" };
                    case 5:
                        var p = JsonConvert.DeserializeObject<PauseJobJson>(t.Json)!;
                        return new PauseJob { Id = t.Id, Enabled = t.Enabled, Name = t.Name, PcName = t.PcName, Seconds = p.Seconds, Description = p.Description ?? "" };
                }
            }
            catch
            {
            }
            return null;
        }

        private static TempJob MapToTemp(Job job)
        {
            var temp = new TempJob { Id = job.Id, Enabled = job.Enabled, Name = job.Name, Type = job switch
            {
                FileJob => 0,
                ServiceJob => 1,
                StuckJob => 2,
                ScriptJob => 3,
                ApiJob => 4,
                PauseJob => 5,
                _ => -1
            } };

            temp.Json = job switch
            {
                FileJob f => JsonConvert.SerializeObject(new FileJobJson { FileName = f.FileName, Parameters = f.Parameters, Restart = f.Restart, RunAsAdmin = f.RunAsAdmin, RunOnce = f.RunOnce, ConsoleApp = f.ConsoleApp, Description = f.Description }),
                ServiceJob s => JsonConvert.SerializeObject(new ServiceJobJson { ServiceName = s.ServiceName, Description = s.Description }),
                StuckJob st => JsonConvert.SerializeObject(new StuckJobJson { FileName = st.FileName, StuckLongerThanMinutes = st.StuckLongerThanMinutes, Description = st.Description }),
                ScriptJob sc => JsonConvert.SerializeObject(new ScriptJobJson { FileName = sc.FileName, Parameters = sc.Parameters, RunAsAdmin = sc.RunAsAdmin, RunHidden = sc.RunHidden, RunOnce = sc.RunOnce, TimeoutSeconds = sc.TimeoutSeconds, Description = sc.Description }),
                ApiJob a => JsonConvert.SerializeObject(new ApiJobJson { Url = a.Url, Cookies = a.Cookies, Output = a.Output, NotifyOnFailureButComplete = a.NotifyOnFailureButComplete, Description = a.Description }),
                PauseJob p => JsonConvert.SerializeObject(new PauseJobJson { Seconds = p.Seconds, Description = p.Description }),
                _ => "{}"
            };
            return temp;
        }

        private sealed class FileJobJson { public string? FileName; public string? Parameters; public bool Restart; public bool RunAsAdmin; public bool RunOnce; public bool ConsoleApp; public string? Description; }
        private sealed class ServiceJobJson { public string? ServiceName; public string? Description; }
        private sealed class StuckJobJson { public string? FileName; public int StuckLongerThanMinutes; public string? Description; }
        private sealed class ScriptJobJson { public string? FileName; public string? Parameters; public bool RunAsAdmin; public bool RunHidden; public bool RunOnce; public int TimeoutSeconds; public string? Description; }
        private sealed class ApiJobJson { public string? Url; public string? Cookies; public string? Output; public bool NotifyOnFailureButComplete; public string? Description; }
        private sealed class PauseJobJson { public int Seconds; public string? Description; }
    }
}