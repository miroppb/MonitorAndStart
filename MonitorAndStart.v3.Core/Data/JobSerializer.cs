using MonitorAndStart.v3.Enums;
using MonitorAndStart.v3.Jobs;
using MonitorAndStart.v3.Models;
using Newtonsoft.Json;
using System;

namespace MonitorAndStart.v3.Data
{
    /// <summary>
    /// Converts between <see cref="Job"/> instances and the inline
    /// (type + JSON payload) representation used by workflow nodes.
    /// Mirrors the former TempJob mapping so payloads stay compatible.
    /// </summary>
    public static class JobSerializer
    {
        public static string Serialize(Job job)
        {
            return job switch
            {
                FileJob f => JsonConvert.SerializeObject(new FileJobJson { FileName = f.FileName, Parameters = f.Parameters, Restart = f.Restart, RunAsAdmin = f.RunAsAdmin, RunOnce = f.RunOnce, ConsoleApp = f.ConsoleApp, Description = f.Description }),
                ServiceJob s => JsonConvert.SerializeObject(new ServiceJobJson { ServiceName = s.ServiceName, Description = s.Description }),
                StuckJob st => JsonConvert.SerializeObject(new StuckJobJson { FileName = st.FileName, StuckLongerThanMinutes = st.StuckLongerThanMinutes, Description = st.Description }),
                ScriptJob sc => JsonConvert.SerializeObject(new ScriptJobJson { FileName = sc.FileName, Parameters = sc.Parameters, RunAsAdmin = sc.RunAsAdmin, RunHidden = sc.RunHidden, RunOnce = sc.RunOnce, TimeoutSeconds = sc.TimeoutSeconds, Description = sc.Description }),
                ApiJob a => JsonConvert.SerializeObject(new ApiJobJson { Url = a.Url, Cookies = a.Cookies, Output = a.Output, NotifyOnFailureButComplete = a.NotifyOnFailureButComplete, Description = a.Description }),
                PauseJob p => JsonConvert.SerializeObject(new PauseJobJson { Seconds = p.Seconds, Description = p.Description }),
                _ => "{}"
            };
        }

        public static Job? Deserialize(JobType type, string? name, bool enabled, string? pcName, string? json)
        {
            try
            {
                pcName = string.IsNullOrWhiteSpace(pcName) ? Environment.MachineName : pcName;
                name = string.IsNullOrWhiteSpace(name) ? "Unnamed" : name;
                switch (type)
                {
                    case JobType.File:
                        var f = JsonConvert.DeserializeObject<FileJobJson>(json ?? "{}") ?? new FileJobJson();
                        return new FileJob { Name = name!, Enabled = enabled, PcName = pcName!, FileName = f.FileName ?? "", Parameters = f.Parameters ?? "", Restart = f.Restart, RunAsAdmin = f.RunAsAdmin, RunOnce = f.RunOnce, ConsoleApp = f.ConsoleApp, Description = f.Description ?? "" };
                    case JobType.Service:
                        var s = JsonConvert.DeserializeObject<ServiceJobJson>(json ?? "{}") ?? new ServiceJobJson();
                        return new ServiceJob { Name = name!, Enabled = enabled, PcName = pcName!, ServiceName = s.ServiceName ?? "", Description = s.Description ?? "" };
                    case JobType.Stuck:
                        var st = JsonConvert.DeserializeObject<StuckJobJson>(json ?? "{}") ?? new StuckJobJson();
                        return new StuckJob { Name = name!, Enabled = enabled, PcName = pcName!, FileName = st.FileName ?? "", StuckLongerThanMinutes = st.StuckLongerThanMinutes, Description = st.Description ?? "" };
                    case JobType.Script:
                        var sc = JsonConvert.DeserializeObject<ScriptJobJson>(json ?? "{}") ?? new ScriptJobJson();
                        return new ScriptJob { Name = name!, Enabled = enabled, PcName = pcName!, FileName = sc.FileName ?? "", Parameters = sc.Parameters ?? "", RunAsAdmin = sc.RunAsAdmin, RunHidden = sc.RunHidden, RunOnce = sc.RunOnce, TimeoutSeconds = sc.TimeoutSeconds, Description = sc.Description ?? "" };
                    case JobType.Api:
                        var a = JsonConvert.DeserializeObject<ApiJobJson>(json ?? "{}") ?? new ApiJobJson();
                        return new ApiJob { Name = name!, Enabled = enabled, PcName = pcName!, Url = a.Url ?? "", Cookies = a.Cookies ?? "", Output = a.Output ?? "", NotifyOnFailureButComplete = a.NotifyOnFailureButComplete, Description = a.Description ?? "" };
                    case JobType.Pause:
                        var p = JsonConvert.DeserializeObject<PauseJobJson>(json ?? "{}") ?? new PauseJobJson();
                        return new PauseJob { Name = name!, Enabled = enabled, PcName = pcName!, Seconds = p.Seconds, Description = p.Description ?? "" };
                }
            }
            catch
            {
            }
            return null;
        }

        public static JobType TypeOf(Job job) => job switch
        {
            FileJob => JobType.File,
            ServiceJob => JobType.Service,
            StuckJob => JobType.Stuck,
            ScriptJob => JobType.Script,
            ApiJob => JobType.Api,
            PauseJob => JobType.Pause,
            _ => JobType.File
        };

        private sealed class FileJobJson { public string? FileName; public string? Parameters; public bool Restart; public bool RunAsAdmin; public bool RunOnce; public bool ConsoleApp; public string? Description; }
        private sealed class ServiceJobJson { public string? ServiceName; public string? Description; }
        private sealed class StuckJobJson { public string? FileName; public int StuckLongerThanMinutes; public string? Description; }
        private sealed class ScriptJobJson { public string? FileName; public string? Parameters; public bool RunAsAdmin; public bool RunHidden; public bool RunOnce; public int TimeoutSeconds; public string? Description; }
        private sealed class ApiJobJson { public string? Url; public string? Cookies; public string? Output; public bool NotifyOnFailureButComplete; public string? Description; }
        private sealed class PauseJobJson { public int Seconds; public string? Description; }
    }
}