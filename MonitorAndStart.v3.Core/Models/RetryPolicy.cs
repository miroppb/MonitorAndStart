using System;

namespace MonitorAndStart.v3.Models
{
    public sealed class RetryPolicy
    {
        public int MaxAttempts { get; set; } = 1;
        public TimeSpan InitialDelay { get; set; }
        public double BackoffMultiplier { get; set; } = 2.0;
        public TimeSpan MaxDelay { get; set; } = TimeSpan.FromMinutes(5);
        public bool RetryOnFailure { get; set; }
        public bool RetryOnTimeout { get; set; } = true;
        public int MaxNodeVisits { get; set; } = 50;
    }
}