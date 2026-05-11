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
        bool alreadyRan;
        bool IsActuallyRunning; // separate from IsRunning to handle the case where the process is still running but we don't want to start another instance

        public Script(string _Name, string _Filename, string _Parameters, bool _RunAsAdmin, bool _RunHidden, bool _RunOnce)
        {
            Name = _Name;
            filename = _Filename;
            parameters = _Parameters;
            runAsAdmin = _RunAsAdmin;
            runHidden = _RunHidden;
            runOnce = _RunOnce;
        }
        public override int TypeOfJob => 3;

        public static List<string> Vars => ["Filename", "Parameters", "Run as Admin", "Run Hidden", "Run Once"];

        public override async Task ExecuteJob(bool force)
        {
            if (ShouldRun(force))
            {
                IsActuallyRunning = true;
                CompletedSuccess = false;
                ProcessWindowStyle ws = runHidden ? ProcessWindowStyle.Minimized : ProcessWindowStyle.Normal;

                if (filename.Contains("python.exe") && !parameters.Contains("-u "))
                    parameters = "-u " + parameters; //force unbuffered for python scripts to get real-time output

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
                            await Task.Run(() => p.WaitForExit()); // async wait
                            CompletedSuccess = true;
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
                                }
                            );

                            CompletedSuccess = success;
                            Libmiroppb.Log($"'{filename}' finished with success={success}");
                            try { ScriptOutputStore.AddLine(Id, $"'{filename}' finished with success={success}"); } catch { }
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
            }

            if (!Enabled)
                CompletedSuccess = true;
            alreadyRan = true;
            IsActuallyRunning = false;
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
