using MonitorAndStart.v3.Enums;
using MonitorAndStart.v3.Models;
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MonitorAndStart.v3.Jobs
{
    public sealed class ApiJob : Job
    {
        public string Url { get; set; } = string.Empty;
        public string Cookies { get; set; } = string.Empty;
        public string Output { get; set; } = string.Empty;
        public bool NotifyOnFailureButComplete { get; set; }
        public override JobType Type => JobType.Api;
        public override string Describe() => $"API: {Url}";

        public override async Task<JobResult> ExecuteAsync(JobExecutionContext context, CancellationToken cancellationToken)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            if (!Enabled) return new JobResult { Outcome = JobOutcome.Skipped, Duration = sw.Elapsed };

            try
            {
                using var handler = new HttpClientHandler();
                using var client = new HttpClient(handler) { BaseAddress = new Uri(Url) };
                if (!string.IsNullOrWhiteSpace(Cookies))
                {
                    var container = new CookieContainer();
                    handler.CookieContainer = container;
                    foreach (var cookie in Cookies.Split(';', StringSplitOptions.RemoveEmptyEntries))
                    {
                        var parts = cookie.Split('=', 2);
                        if (parts.Length == 2)
                            container.Add(client.BaseAddress, new Cookie(parts[0].Trim(), parts[1].Trim()));
                    }
                }

                var response = await client.GetAsync(string.Empty, cancellationToken);
                if (response.IsSuccessStatusCode)
                {
                    if (!string.IsNullOrWhiteSpace(Output))
                    {
                        var content = await response.Content.ReadAsStringAsync(cancellationToken);
                        await File.WriteAllTextAsync(Output, content, cancellationToken);
                    }
                    return new JobResult { Outcome = JobOutcome.Success, Duration = sw.Elapsed };
                }

                if (NotifyOnFailureButComplete)
                {
                    // Mark success when notification-only failure handling is requested.
                    return new JobResult { Outcome = JobOutcome.Success, Error = $"HTTP {(int)response.StatusCode}", Duration = sw.Elapsed };
                }

                return new JobResult { Outcome = JobOutcome.Failure, Error = $"HTTP {(int)response.StatusCode}", Duration = sw.Elapsed };
            }
            catch (Exception ex)
            {
                if (NotifyOnFailureButComplete)
                    return new JobResult { Outcome = JobOutcome.Success, Error = ex.Message, Duration = sw.Elapsed };
                return new JobResult { Outcome = JobOutcome.Failure, Error = ex.Message, Duration = sw.Elapsed };
            }
        }
    }
}