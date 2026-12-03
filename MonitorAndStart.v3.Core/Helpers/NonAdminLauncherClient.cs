using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MonitorAndStart.v3.Helpers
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

            using var sr = new StreamReader(client, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true, bufferSize: 4096, leaveOpen: true);
            using var sw = new StreamWriter(client, new UTF8Encoding(false), bufferSize: 4096, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };

            var request = new
            {
                Executable = exe,
                Arguments = args,
                WorkingDirectory = workingDir,
                Hidden = hidden
            };
            await sw.WriteLineAsync(JsonSerializer.Serialize(request));

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(5));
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
                return false;
            }

            if (string.IsNullOrWhiteSpace(ack)) return false;

            using var killRegistration = cancellationToken.Register(() =>
            {
                try
                {
                    var ctrl = JsonSerializer.Serialize(new { Command = "kill" });
                    _ = Task.Run(async () =>
                    {
                        try { await sw.WriteLineAsync(ctrl); await sw.FlushAsync(); } catch { }
                    });
                }
                catch { }
            });

            int exitCode = -1;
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
                        if (int.TryParse(msg.Text.Substring(5), out int code)) exitCode = code;
                        break;
                    }
                }
                catch { }
            }

            return exitCode == 0;
        }

        private class StreamMessage
        {
            public string Type { get; set; } = "stdout";
            public string Text { get; set; } = "";
        }
    }
}