using MonitorAndStart.v3.Enums;
using Newtonsoft.Json;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace MonitorAndStart.v3.Models
{
    public sealed class WorkflowNode : INotifyPropertyChanged
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public int? JobId { get; set; } // Legacy reference; kept for migration. New nodes store their job inline.
        public string? JobJson { get; set; } // Serialized type-specific payload of this node's job.
        [JsonIgnore]
        public Job? Job { get; set; } // Runtime instance, hydrated from JobJson.
        private string? _name;
        public string? Name
        {
            get => _name;
            set { if (_name != value) { _name = value; RaisePropertyChanged(); } }
        }
        private bool _isJobEnabled = true;
        public bool IsJobEnabled
        {
            get => _isJobEnabled;
            set { if (_isJobEnabled != value) { _isJobEnabled = value; RaisePropertyChanged(); } }
        }
        public bool Enabled { get; set; } = true;
        public string? NextOnSuccess { get; set; }
        public string? NextOnFailure { get; set; }
        public string? NextAlways { get; set; }
        public string? NextOnSkipped { get; set; }
        public string? NextOnTimeout { get; set; }
        public string? NextOnCancelled { get; set; }
        public int? TimeoutSeconds { get; set; }
        public bool IsInject { get; set; }
        public JobType? JobType { get; set; }
        public string? JobTypeIcon { get; set; }

        private double _x;
        public double X
        {
            get => _x;
            set { if (_x != value) { _x = value; RaisePropertyChanged(); } }
        }

        private double _y;
        public double Y
        {
            get => _y;
            set { if (_y != value) { _y = value; RaisePropertyChanged(); } }
        }

        public RetryPolicy Retry { get; set; } = new();
        public int MaxVisits { get; set; } = 25;

        public event PropertyChangedEventHandler? PropertyChanged;

        private void RaisePropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}