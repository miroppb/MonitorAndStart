using MonitorAndStart.v3.Enums;
using MonitorAndStart.v3.Helpers;
using MonitorAndStart.v3.Models;
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace MonitorAndStart.v3.Jobs
{
    public sealed class ScriptJob : Job
    {
        public string FileName { get; set; } = string.Empty;
        public string Parameters { get; set; } = string.Empty;
        public bool RunAsAdmin { get; set; }
        public bool RunHidden { get; set; }
        public bool RunOnce { get; set; }
        public int TimeoutSeconds { get; set; }

        private bool _alreadyRan;
        private bool _running;
        public override JobType Type => JobType.Script;
        public override string Describe() => $"Script: {Path.GetFileName(FileName)} Params: {Parameters} Admin: {RunAsAdmin} Hidden: {RunHidden} Once: {RunOnce} Timeout: {TimeoutSeconds}";

        public override void ResetRunState() => _alreadyRan = false;

        public override async Task<JobResult> ExecuteAsync(JobExecutionContext context, CancellationToken cancellationToken)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            if (!Enabled) return new JobResult { Outcome = JobOutcome.Skipped, Duration = sw.Elapsed };
            if (!context.Force && RunOnce && _alreadyRan) return new JobResult { Outcome = JobOutcome.Skipped, Duration = sw.Elapsed };
            if (_running) return new JobResult { Outcome = JobOutcome.Skipped, Error = "Already running", Duration = sw.Elapsed };

            _running = true;
            string args = Parameters;
            if (FileName.Contains("python.exe", StringComparison.OrdinalIgnoreCase) && !Parameters.Contains("-u "))
                args = "-u " + Parameters;

            TimeSpan? timeout = TimeoutSeconds > 0 ? TimeSpan.FromSeconds(TimeoutSeconds) : null;
            try
            {
                if (RunAsAdmin)
                {
                    var psi = new ProcessStartInfo(FileName, args)
                    {
                        UseShellExecute = true,
                        Verb = "runas",
                        WindowStyle = RunHidden ? ProcessWindowStyle.Hidden : ProcessWindowStyle.Normal,
                        WorkingDirectory = Path.GetDirectoryName(FileName)
                    };

                    context.Log?.Invoke($"Starting {FileName} as admin.");
                    using var process = Process.Start(psi)!;
                    using var timeoutCts = timeout.HasValue ? new CancellationTokenSource(timeout.Value) : null;
                    var effective = timeoutCts is null ? cancellationToken : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token).Token;

                    try
                    {
                        await process.WaitForExitAsync(effective);
                        _alreadyRan = true;
                        return new JobResult { Outcome = JobOutcome.Success, Duration = sw.Elapsed };
                    }
                    catch (OperationCanceledException)
                    {
                        if (cancellationToken.IsCancellationRequested && timeoutCts?.IsCancellationRequested != true)
                        {
                            try { process.Kill(entireProcessTree: true); } catch { }
                            try { await process.WaitForExitAsync(); } catch { }
                            return new JobResult { Outcome = JobOutcome.Cancelled, Error = "Cancelled", Duration = sw.Elapsed };
                        }

                        try { process.Kill(entireProcessTree: true); } catch { }
                        try { await process.WaitForExitAsync(); } catch { }
                        context.Log?.Invoke($"Timeout reached for {FileName}; process killed.");
                        _alreadyRan = true;
                        return new JobResult { Outcome = JobOutcome.TimedOut, Error = "Timed out", Duration = sw.Elapsed };
                    }
                }
                else
                {
                    using var timeoutCts = timeout.HasValue ? new CancellationTokenSource(timeout.Value) : null;
                    var effective = timeoutCts is null ? cancellationToken : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token).Token;

                    bool success;
                    try
                    {
                        success = await NonAdminLauncherClient.LaunchProcessAsync(
                            FileName,
                            args,
                            Path.GetDirectoryName(FileName) ?? Environment.CurrentDirectory,
                            RunHidden,
                            line => context.Log?.Invoke(line),
                            effective);
                    }
                    catch (OperationCanceledException)
                    {
                        if (cancellationToken.IsCancellationRequested)
                            return new JobResult { Outcome = JobOutcome.Cancelled, Error = "Cancelled", Duration = sw.Elapsed };
                        return new JobResult { Outcome = JobOutcome.TimedOut, Error = "Timed out", Duration = sw.Elapsed };
                    }

                    _alreadyRan = true;
                    return new JobResult
                    {
                        Outcome = success ? JobOutcome.Success : JobOutcome.Failure,
                        Error = success ? null : "Non-admin launch failed or non-zero exit",
                        Duration = sw.Elapsed
                    };
                }
            }
            catch (Exception ex)
            {
                context.Log?.Invoke($"[{Name}] Failed: {ex.Message}");
                return new JobResult { Outcome = JobOutcome.Failure, Error = ex.Message, Duration = sw.Elapsed };
            }
            finally
            {
                _running = false;
            }
        }
    }
}