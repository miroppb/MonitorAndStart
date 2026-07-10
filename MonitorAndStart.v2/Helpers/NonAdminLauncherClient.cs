using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MonitorAndStart.v2.Helpers
{
    public class NonAdminLauncherClient
    {
        private const string PipeName = "MonitorAndStart_NonAdminLauncherPipe_v1";

        public static async Task<bool> LaunchProcessAsync(
            string exe,
            string args,
            string workingDir,
            bool hidden = false,
            Action<string>? logCallback = null,
            CancellationToken cancellationToken = default)
        {
            using var client = new NamedPipeClientStream(
                ".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await client.ConnectAsync(2000, cancellationToken);

            // Ensure UTF-8 and leave stream open because both reader & writer share the pipe
            using var sr = new StreamReader(client, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true, bufferSize: 4096, leaveOpen: true);
            using var sw = new StreamWriter(client, new UTF8Encoding(false), bufferSize: 4096, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };

            // Send launch request
            var request = new
            {
                Executable = exe,
                Arguments = args,
                WorkingDirectory = workingDir,
                Hidden = hidden
            };
            string json = JsonSerializer.Serialize(request);
            await sw.WriteLineAsync(json);

            // Wait for ACK (server must send one)
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(5)); // avoid hanging forever on a bad server

            string? ack;
            try
            {
                var ackTask = sr.ReadLineAsync();
                var completed = await Task.WhenAny(ackTask, Task.Delay(Timeout.Infinite, cts.Token));
                if (completed != ackTask)
                    throw new OperationCanceledException(cts.Token);
                ack = await ackTask;
            }
            catch (OperationCanceledException)
            {
                // No ACK received within timeout
                return false;
            }

            if (string.IsNullOrWhiteSpace(ack))
                return false;

            // If the caller cancels, notify the server to kill the launched process (best-effort)
            using var killRegistration = cancellationToken.Register(() =>
            {
                try
                {
                    var ctrl = JsonSerializer.Serialize(new { Command = "kill" });
                    // Fire-and-forget the write so we don't block inside the registration callback
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            await sw.WriteLineAsync(ctrl);
                            await sw.FlushAsync();
                        }
                        catch { }
                    });
                }
                catch { }
            });

            // (Optional) You can parse the ACK if you want to extract PID or status
            // var ackMsg = JsonSerializer.Deserialize<StreamMessage>(ack);

            // Track exit code
            int exitCode = -1;

            // Stream output until we get exit message
            while (true)
            {
                string? line;
                try
                {
                    var readTask = sr.ReadLineAsync();
                    var completed = await Task.WhenAny(readTask, Task.Delay(Timeout.Infinite, cancellationToken));
                    if (completed != readTask)
                        throw new OperationCanceledException(cancellationToken);
                    line = await readTask;
                }
                catch (OperationCanceledException)
                {
                    // Cancellation requested (timeout or external)
                    return false;
                }

                if (line == null) break;

                try
                {
                    var msg = JsonSerializer.Deserialize<StreamMessage>(line);
                    if (msg == null) continue;

                    if (msg.Type == "stdout" || msg.Type == "stderr")
                        logCallback?.Invoke($"{msg.Type}: {msg.Text}");
                    else if (msg.Type == "meta" && msg.Text?.StartsWith("exit:") == true)
                    {
                        if (int.TryParse(msg.Text.Substring(5), out int code))
                            exitCode = code;
                        break; // process finished
                    }
                }
                catch { /* ignore parse errors */ }
            }

            return exitCode == 0;
        }

        private class StreamMessage
        {
            public string Type { get; set; } = "stdout"; // "stdout", "stderr", "meta"
            public string Text { get; set; } = "";
        }
    }
}