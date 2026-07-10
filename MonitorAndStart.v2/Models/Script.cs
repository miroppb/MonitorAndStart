using miroppb;
using MonitorAndStart.v2.Helpers;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace MonitorAndStart.v2
{
    class Script : Job
    {
        public string filename;
        public string parameters;
        public bool runAsAdmin;
        public bool runHidden;
        public bool runOnce;
        public int timeoutSeconds; // 0 = ignore
        bool alreadyRan;
        bool IsActuallyRunning; // separate from IsRunning to handle the case where the process is still running but we don't want to start another instance

        public Script(string _Name, string _Filename, string _Parameters, bool _RunAsAdmin, bool _RunHidden, bool _RunOnce, int _TimeoutSeconds)
        {
            Name = _Name;
            filename = _Filename;
            parameters = _Parameters;
            runAsAdmin = _RunAsAdmin;
            runHidden = _RunHidden;
            runOnce = _RunOnce;
            timeoutSeconds = _TimeoutSeconds;
        }

        public override int TypeOfJob => 3;

        public static List<string> Vars => ["Filename", "Parameters", "Run as Admin", "Run Hidden", "Run Once", "Timeout"];

        public override async Task ExecuteJob(bool force)
        {
            if (ShouldRun(force))
            {
                IsActuallyRunning = true;
                IsRunning = true;
                CompletedSuccess = false;
                ProcessWindowStyle ws = runHidden ? ProcessWindowStyle.Minimized : ProcessWindowStyle.Normal;

                if (filename.Contains("python.exe") && !parameters.Contains("-u "))
                    parameters = "-u " + parameters; //force unbuffered for python scripts to get real-time output

                // Create a cancellation token source for the optional timeout. If timeoutSeconds == 0, use CancellationToken.None
                using var timeoutCts = timeoutSeconds > 0 ? new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds)) : null;
                var ct = timeoutCts?.Token ?? System.Threading.CancellationToken.None;

                try
                {
                    if (runAsAdmin)
                    {
                        // Admin path using runas
                        try
                        {
                            ProcessStartInfo psi = new()
                            {
                                FileName = filename,
                                Arguments = parameters,
                                Verb = "runas",
                                UseShellExecute = true,
                                WindowStyle = ws,
                                WorkingDirectory = Path.GetDirectoryName(filename)
                            };

                            using Process p = Process.Start(psi)!;
                            Libmiroppb.Log($"'{psi.FileName}' started as admin with arguments '{psi.Arguments}'");
                            try { ScriptOutputStore.AddLine(Id, $"'{psi.FileName}' started as admin with arguments '{psi.Arguments}'"); } catch { }
                            try
                            {
                                // Wait for exit or cancellation
                                await p.WaitForExitAsync(ct);
                                CompletedSuccess = true;
                            }
                            catch (OperationCanceledException)
                            {
                                // Timeout occurred - attempt to kill process
                                Libmiroppb.Log($"Timeout reached while waiting for '{filename}'. Attempting to kill process...");
                                try { p.Kill(entireProcessTree: true); } catch { }
                                try { await p.WaitForExitAsync(); } catch { }
                                CompletedSuccess = false;
                                try { ScriptOutputStore.AddLine(Id, $"Timeout reached while waiting for '{filename}'. Process killed."); } catch { }
                            }
                        }
                        catch (Exception ex)
                        {
                            Libmiroppb.Log($"Admin launch failed: {ex.Message}");
                            try { ScriptOutputStore.AddLine(Id, $"Admin launch failed: {ex.Message}"); } catch { }
                            CompletedSuccess = false;
                        }
                    }
                    else
                    {
                        // Non-admin path using async pipe client
                        try
                        {
                            bool success = await NonAdminLauncherClient.LaunchProcessAsync(
                                filename,
                                parameters,
                                Path.GetDirectoryName(filename)!,
                                runHidden,
                                line =>
                                {
                                    // Log to central logger and store recent script output in memory for UI
                                    Libmiroppb.Log(line);
                                    try { ScriptOutputStore.AddLine(Id, line); } catch { }
                                },
                                ct
                            );

                            CompletedSuccess = success;
                            Libmiroppb.Log($"'{filename}' finished with success={success}");
                            try { ScriptOutputStore.AddLine(Id, $"'{filename}' finished with success={success}"); } catch { }
                        }
                        catch (OperationCanceledException)
                        {
                            Libmiroppb.Log($"Timeout reached while waiting for non-admin launch of '{filename}'.");
                            try { ScriptOutputStore.AddLine(Id, $"Timeout reached while waiting for non-admin launch of '{filename}'."); } catch { }
                            CompletedSuccess = false;
                        }
                        catch (Exception ex)
                        {
                            Libmiroppb.Log($"Non-admin launch failed for '{filename}'. Message: {ex.Message}");
                            try { ScriptOutputStore.AddLine(Id, $"Non-admin launch failed for '{filename}'. Message: {ex.Message}"); } catch { }
                            CompletedSuccess = false;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Libmiroppb.Log($"Error starting '{filename}'. Message: {ex.Message}");
                    try { ScriptOutputStore.AddLine(Id, $"Error starting '{filename}'. Message: {ex.Message}"); } catch { }
                    CompletedSuccess = false;
                }
                finally
                {
                    IsActuallyRunning = false;
                    IsRunning = false;
                    alreadyRan = true;
                }
            }

            if (!Enabled)
                CompletedSuccess = true;
            alreadyRan = true;
            IsActuallyRunning = false;
            IsRunning = false;
        }

        private bool ShouldRun(bool ForceRun)
        {
            if (!Enabled) { Libmiroppb.Log($"{Name} Disabled..."); return false; } //job is disabled
            if (IsActuallyRunning) { Libmiroppb.Log($"{Name} Already Running..."); return false; } // Job is already running
            if (ForceRun) return true; // Force run even if already
            if (runOnce && alreadyRan) return false; // Job should run only once and has already run
            return true; // Default case: job should run
        }

        public override string ToString => $"Filename: {Path.GetFileName(filename)} Parameters: {parameters.Length > 0} Admin: {runAsAdmin} Once: {runOnce}";
    }
}
