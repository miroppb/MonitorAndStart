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
    public sealed class FileJob : Job
    {
        public string FileName { get; set; } = string.Empty;
        public string Parameters { get; set; } = string.Empty;
        public bool Restart { get; set; }
        public bool RunAsAdmin { get; set; }
        public bool RunOnce { get; set; }
        public bool ConsoleApp { get; set; }
        public ConsoleEngine ConsoleEngine { get; set; } = ConsoleEngine.WindowsTerminal;

        private bool _alreadyRan;
        private bool _running;
        public override JobType Type => JobType.File;
        public override string Describe() => $"File: {Path.GetFileName(FileName)} Params: {Parameters} Restart: {Restart} Admin: {RunAsAdmin} Once: {RunOnce} Console: {ConsoleApp}";

        public override void ResetRunState() => _alreadyRan = false;

        public override async Task<JobResult> ExecuteAsync(JobExecutionContext context, CancellationToken cancellationToken)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            context.Log?.Invoke($"[{Name}] Checking file/process.");

            if (!Enabled)
                return new JobResult { Outcome = JobOutcome.Skipped, Duration = sw.Elapsed };

            if (!context.Force && (RunOnce && _alreadyRan || _running))
                return new JobResult { Outcome = JobOutcome.Skipped, Duration = sw.Elapsed };

            if (!File.Exists(FileName))
            {
                context.Log?.Invoke($"[{Name}] File not found: {FileName}");
                return new JobResult { Outcome = JobOutcome.Failure, Error = "File not found", Duration = sw.Elapsed };
            }

            _running = true;
            try
            {
                if (!ProgramIsRunning(FileName))
                {
                    context.Log?.Invoke($"[{Name}] not running. Starting.");
                    TryStart();
                    _alreadyRan = true;
                    return new JobResult { Outcome = JobOutcome.Success, Duration = sw.Elapsed };
                }

                if (Restart)
                {
                    foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(FileName)))
                    {
                        if (ProcessMatches(process, FileName)) TryKill(process);
                    }
                    context.Log?.Invoke($"[{Name}] running, but restarting.");
                    TryStart();
                    _alreadyRan = true;
                    return new JobResult { Outcome = JobOutcome.Success, Duration = sw.Elapsed };
                }

                _alreadyRan = true;
                return new JobResult { Outcome = JobOutcome.Success, Duration = sw.Elapsed };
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

        private void TryStart()
        {
            if (ConsoleApp)
            {
                string workingDir = Path.GetDirectoryName(FileName) ?? Environment.CurrentDirectory;

                switch (ConsoleEngine)
                {
                    case ConsoleEngine.ConEmu64 when File.Exists("conemu64.exe"):
                        {
                            string newParameters = $"-dir \"{workingDir}\" -run -new_console:t:\"{Name}\" {(RunAsAdmin ? "-cur_console:a" : "")} \"{FileName}\" {Parameters}";
                            if (RunAsAdmin)
                                RunOnSta(() => ProcessRunner.ExecuteProcess("conemu64.exe", newParameters));
                            else
                                RunOnSta(() => ProcessRunner.ExecuteProcessUnElevated("conemu64.exe", newParameters));
                            break;
                        }
                    default:
                        {
                            string innerCommand = $"\"{FileName}\" {Parameters}".Trim();
                            string wtArgs = $"--window 0 new-tab --title \"{Name}\" --startingDirectory \"{workingDir}\" cmd /c {innerCommand}";
                            if (RunAsAdmin)
                                RunOnSta(() => ProcessRunner.ExecuteProcess("wt.exe", wtArgs));
                            else
                                RunOnSta(() => ProcessRunner.ExecuteProcessUnElevated("wt.exe", wtArgs));
                            break;
                        }
                }
            }
            else
            {
                if (RunAsAdmin)
                    RunOnSta(() => ProcessRunner.ExecuteProcess(FileName, Parameters));
                else
                    RunOnSta(() => ProcessRunner.ExecuteProcessUnElevated(FileName, Parameters));
            }
        }

        private static void TryKill(Process process)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(5000);
                }
            }
            catch { }
        }

        private static bool ProgramIsRunning(string fullPath)
        {
            string filePath = Path.GetDirectoryName(fullPath) ?? string.Empty;
            string fileName = Path.GetFileNameWithoutExtension(fullPath).ToLowerInvariant();
            try
            {
                foreach (var process in Process.GetProcessesByName(fileName))
                {
                    if (ProcessMatches(process, fullPath)) return true;
                }
            }
            catch { }
            return false;
        }

        private static bool ProcessMatches(Process process, string fullPath)
        {
            try
            {
                string path = process.MainModule?.FileName ?? string.Empty;
                return path.StartsWith(Path.GetDirectoryName(fullPath) ?? string.Empty, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static void RunOnSta(Action action)
        {
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try { action(); }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (failure is not null) throw failure;
        }
    }
}