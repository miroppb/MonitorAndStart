using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace NonAdminLauncher
{
    internal class Program
    {
        private const string PipeName = "MonitorAndStart_NonAdminLauncherPipe_v1";

        static async Task Main()
        {
            Console.WriteLine("NonAdminLauncher starting...");

            while (true)
            {
                // Create a dedicated pipe for each client
#pragma warning disable CA1416 // Validate platform compatibility
                var server = new NamedPipeServerStream(
                    PipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Message,
                    PipeOptions.Asynchronous
                );
#pragma warning restore CA1416 // Validate platform compatibility

                Console.WriteLine($"Waiting for client on pipe: {PipeName}");
                await server.WaitForConnectionAsync();
                Console.WriteLine("Client connected.");

                // Handle the client in a background task
                _ = Task.Run(() => HandleClientAsync(server));
            }
        }

        private static async Task HandleClientAsync(NamedPipeServerStream server)
        {
            // We'll keep these in outer scope so finally can dispose them safely after we finish
            StreamReader? sr = null;
            StreamWriter? sw = null;
            Task? stdoutTask = null;
            Task? stderrTask = null;
            Task? controlTask = null;

            try
            {
                // Explicit UTF-8 without BOM; align NewLine framing with client
                sr = new StreamReader(server, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true, bufferSize: 4096, leaveOpen: true);
                sw = new StreamWriter(server, new UTF8Encoding(false), bufferSize: 4096, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };

                // A semaphore to serialize all writes to the stream (StreamWriter is not safe for concurrent async writes)
                var writeLock = new System.Threading.SemaphoreSlim(1, 1);
                var writerBroken = false;

                async Task SafeWriteAsync(StreamMessage msg)
                {
                    if (sw == null || writerBroken) return;
                    var json = JsonSerializer.Serialize(msg);
                    await writeLock.WaitAsync();
                    try
                    {
                        try
                        {
                            await sw.WriteLineAsync(json);
                            await sw.FlushAsync();
                        }
                        catch (Exception ex)
                        {
                            // Mark writer as broken so we stop trying to write concurrently
                            writerBroken = true;
                            Console.WriteLine($"[pipe write error: {ex.GetType().Name}] {ex.Message}");
                        }
                    }
                    finally
                    {
                        writeLock.Release();
                    }
                }

                // Read the launch request
                string? json = await sr.ReadLineAsync();
                if (string.IsNullOrWhiteSpace(json)) return;

                var cmd = JsonSerializer.Deserialize<LaunchRequest>(json);
                if (cmd == null) return;

                //Prepare PSI
                var psi = new ProcessStartInfo(cmd.Executable, cmd.Arguments ?? "")
                {
                    WorkingDirectory = !string.IsNullOrWhiteSpace(cmd.WorkingDirectory) ? cmd.WorkingDirectory : Environment.CurrentDirectory,
                    UseShellExecute = false,
                    CreateNoWindow = cmd.Hidden,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };

                using var process = Process.Start(psi);
                if (process == null)
                {
                    await SafeWriteAsync(new StreamMessage { Type = "meta", Text = "exit:-1" });
                    return;
                }

                // Send ACK immediately so client can start reading
                await SafeWriteAsync(new StreamMessage { Type = "meta", Text = $"ack:pid={process.Id}" });

                // Stream stdout
                stdoutTask = Task.Run(async () =>
                {
                    try
                    {
                        string? line;
                        while ((line = await process.StandardOutput.ReadLineAsync()) != null)
                        {
                            if (writerBroken) break;
                            await SafeWriteAsync(new StreamMessage { Type = "stdout", Text = line });
                        }
                    }
                    catch (OperationCanceledException) { Console.WriteLine("[stdout pipe broken: OperationCanceledException] The operation was canceled."); }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[stdout pipe broken: {ex.GetType().Name}] {ex.Message}");
                    }
                });

                // Stream stderr
                stderrTask = Task.Run(async () =>
                {
                    try
                    {
                        string? line;
                        while ((line = await process.StandardError.ReadLineAsync()) != null)
                        {
                            if (writerBroken) break;
                            await SafeWriteAsync(new StreamMessage { Type = "stderr", Text = line });
                        }
                    }
                    catch (OperationCanceledException) { Console.WriteLine("[stderr pipe broken: OperationCanceledException] The operation was canceled."); }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[stderr pipe broken: {ex.GetType().Name}] {ex.Message}");
                    }
                });

                // Listen for control messages from client (e.g., kill)
                controlTask = Task.Run(async () =>
                {
                    try
                    {
                        string? cmdLine;
                        while ((cmdLine = await sr.ReadLineAsync()) != null)
                        {
                            try
                            {
                                var ctrl = JsonSerializer.Deserialize<ControlMessage>(cmdLine);
                                if (ctrl?.Command?.Equals("kill", StringComparison.OrdinalIgnoreCase) == true)
                                {
                                    try
                                    {
                                        Console.WriteLine($"Received kill command from client for pid={process.Id}");
                                        process.Kill(entireProcessTree: true);
                                    }
                                    catch (Exception ex)
                                    {
                                        Console.WriteLine($"Failed to kill process: {ex.Message}");
                                    }
                                }
                            }
                            catch { /* ignore parse errors */ }
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"Control reader error: {ex.GetType().Name} {ex.Message}");
                    }
                });

                // Wait for process to exit
                await Task.Run(() => process.WaitForExit());

                // Send final exit code immediately so client knows process finished even if stream draining blocks
                await SafeWriteAsync(new StreamMessage { Type = "meta", Text = "exit:" + process.ExitCode });

                // Ensure control reader finishes (client may close the pipe)
                try { if (controlTask != null) await controlTask; } catch { }

                // Give stdout/stderr a short grace period to finish, but don't block indefinitely
                try
                {
                    var drainTask = (stdoutTask != null && stderrTask != null) ? Task.WhenAll(stdoutTask, stderrTask) : Task.CompletedTask;
                    var completed = await Task.WhenAny(drainTask, Task.Delay(TimeSpan.FromSeconds(2)));
                    if (completed == drainTask)
                    {
                        try { await drainTask; } catch { }
                    }
                    // if timed out, proceed to dispose but swallow dispose-time races below
                }
                catch { }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Pipe server error: {ex}");
            }
            finally
            {
                // Dispose writer/reader safely; writing tasks should have finished or we tolerate failures on dispose
                try { sw?.Dispose(); } catch (Exception) { }
                try { sr?.Dispose(); } catch (Exception) { }
                server.Dispose();
            }
        }

        private class LaunchRequest
        {
            public string Executable { get; set; } = "";
            public string Arguments { get; set; } = "";
            public string WorkingDirectory { get; set; } = "";
            public bool Hidden { get; set; }
        }

        private class StreamMessage
        {
            public string Type { get; set; } = "stdout"; // "stdout", "stderr", "meta"
            public string Text { get; set; } = "";
        }

        private class ControlMessage
        {
            public string Command { get; set; } = ""; // e.g., "kill"
        }
    }
}
