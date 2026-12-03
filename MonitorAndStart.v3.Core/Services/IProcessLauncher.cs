using System.Threading;
using System.Threading.Tasks;

namespace MonitorAndStart.v3.Services
{
    public sealed record ProcessLaunchRequest(
        string FileName,
        string Arguments,
        string? WorkingDirectory,
        bool RunAsAdmin,
        bool RunHidden,
        bool CaptureOutput,
        TimeSpan? Timeout);

    public sealed record ProcessLaunchResult(
        bool Success,
        int ExitCode,
        string StandardOutput,
        string StandardError,
        bool TimedOut);

    public interface IProcessLauncher
    {
        Task<ProcessLaunchResult> LaunchAsync(ProcessLaunchRequest request, CancellationToken cancellationToken);
    }

    public class DefaultProcessLauncher : IProcessLauncher
    {
        public async Task<ProcessLaunchResult> LaunchAsync(ProcessLaunchRequest request, CancellationToken cancellationToken)
        {
            var psi = new System.Diagnostics.ProcessStartInfo(request.FileName, request.Arguments)
            {
                WorkingDirectory = request.WorkingDirectory ?? string.Empty,
                UseShellExecute = !request.CaptureOutput,
                RedirectStandardOutput = request.CaptureOutput,
                RedirectStandardError = request.CaptureOutput,
                CreateNoWindow = request.RunHidden && request.CaptureOutput
            };
            if (request.RunAsAdmin) psi.Verb = "runas";

            using var process = new System.Diagnostics.Process { StartInfo = psi };
            var stdout = new System.Text.StringBuilder();
            var stderr = new System.Text.StringBuilder();
            if (request.CaptureOutput)
            {
                process.OutputDataReceived += (_, e) => { if (e.Data is not null) stdout.AppendLine(e.Data); };
                process.ErrorDataReceived += (_, e) => { if (e.Data is not null) stderr.AppendLine(e.Data); };
            }
            process.Start();
            if (request.CaptureOutput)
            {
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
            }

            bool timedOut = false;
            using var timeoutCts = request.Timeout.HasValue ? new CancellationTokenSource(request.Timeout.Value) : null;
            var effective = timeoutCts is not null ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token).Token : cancellationToken;

            try
            {
                await process.WaitForExitAsync(effective);
            }
            catch (OperationCanceledException)
            {
                timedOut = true;
                try { process.Kill(true); } catch { }
                try { await process.WaitForExitAsync(); } catch { }
            }

            return new ProcessLaunchResult(!timedOut && process.ExitCode == 0, process.HasExited ? process.ExitCode : -1, stdout.ToString(), stderr.ToString(), timedOut);
        }
    }
}