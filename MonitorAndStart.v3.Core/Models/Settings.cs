using Dapper.Contrib.Extensions;
using System;

namespace MonitorAndStart.v3.Models
{
    [Table("settings")]
    public class Settings
    {
        public int Id { get; set; }
        public string PcName { get; set; } = Environment.MachineName;
        public string NotificationEngine { get; set; } = string.Empty;
        public string ApiChannel { get; set; } = string.Empty;
        public int? Console { get; set; }
        public bool RunServer { get; set; }
        public int ServerPort { get; set; } = 5000;
        public string WebUsername { get; set; } = string.Empty;
        public string WebPassword { get; set; } = string.Empty;
    }
}