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
            try
            {
                // Explicit UTF-8 without BOM; align NewLine framing with client
                using var sr = new StreamReader(server, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true, bufferSize: 4096, leaveOpen: true);
                using var sw = new StreamWriter(server, new UTF8Encoding(false), bufferSize: 4096, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };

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
                    await sw.WriteLineAsync(JsonSerializer.Serialize(new StreamMessage
                    {
                        Type = "meta",
                        Text = "exit:-1"
                    }));
                    return;
                }

                // Send ACK immediately so client can start reading
                await sw.WriteLineAsync(JsonSerializer.Serialize(new StreamMessage
                {
                    Type = "meta",
                    Text = $"ack:pid={process.Id}"
                }));

                // Stream stdout
                var stdoutTask = Task.Run(async () =>
                {
                    try
                    {
                        string? line;
                        while ((line = await process.StandardOutput.ReadLineAsync()) != null)
                        {
                            await sw.WriteLineAsync(JsonSerializer.Serialize(new StreamMessage { Type = "stdout", Text = line }));
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[stdout pipe broken: {ex.GetType().Name}] {ex.Message}");
                    }
                });

                // Stream stderr
                var stderrTask = Task.Run(async () =>
                {
                    try
                    {
                        string? line;
                        while ((line = await process.StandardError.ReadLineAsync()) != null)
                        {
                            await sw.WriteLineAsync(JsonSerializer.Serialize(new StreamMessage { Type = "stderr", Text = line }));
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[stderr pipe broken: {ex.GetType().Name}] {ex.Message}");
                    }
                });

                // Wait for process to exit
                await Task.Run(() => process.WaitForExit());

                await Task.WhenAll(stdoutTask, stderrTask);

                // Send final exit code
                try
                {
                    await sw.WriteLineAsync(JsonSerializer.Serialize(new StreamMessage { Type = "meta", Text = "exit:" + process.ExitCode }));
                    await sw.FlushAsync();
                }
                catch (IOException)
                {
                    // Client disconnected; safe to ignore
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Pipe server error: {ex}");
            }
            finally
            {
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
    }
}
