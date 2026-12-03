using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using MonitorAndStart.v3.Data;
using MonitorAndStart.v3.Engine;
using MonitorAndStart.v3.Models;
using System.Collections.Concurrent;
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MonitorAndStart.v3.Web
{
    public sealed class WebServerHost : IDisposable
    {
        private IHost? _host;
        private readonly MySqlWorkflowRepository _workflowRepo;
    
        private readonly WorkflowEngine _engine;
        private readonly MySqlSettingsRepository _settingsRepo;
        private readonly ConcurrentDictionary<int, byte> _activeWorkflowRuns = new();
        private readonly ConcurrentDictionary<string, byte> _activeJobRuns = new();
        private readonly ConcurrentDictionary<int, WebRunStatus> _workflowRunStates = new();
        private readonly ConcurrentDictionary<string, WebRunStatus> _jobRunStates = new();
        private readonly Action<string>? _log;

        private sealed record WebRunStatus(bool IsRunning, string Message);

        public WebServerHost(MySqlWorkflowRepository workflowRepo, WorkflowEngine engine, MySqlSettingsRepository settingsRepo, Action<string>? log = null)
        {
            _workflowRepo = workflowRepo;
    
            _engine = engine;
            _settingsRepo = settingsRepo;
            _log = log;
        }

        public async Task StartAsync(int port = 5000, string? webUsername = null, string? webPassword = null, CancellationToken cancellationToken = default)
        {
            if (_host != null) return;

            var builder = Host.CreateDefaultBuilder()
                .ConfigureWebHostDefaults(webBuilder =>
                {
                    webBuilder.UseUrls($"http://localhost:{port}");
                    webBuilder.ConfigureServices(services =>
                    {
                        services.AddRouting();
                    });

                    webBuilder.Configure(app =>
                    {
                        string exeBase = AppContext.BaseDirectory ?? Directory.GetCurrentDirectory();
                        string candidate1 = Path.Combine(exeBase, "wwwroot");
                        string candidate2 = Path.Combine(exeBase, "Web", "wwwroot");
                        string projectCandidate = Path.GetFullPath(Path.Combine(exeBase, "..", "..", "..", "wwwroot"));

                        string webRoot = Directory.Exists(candidate1) ? candidate1
                            : Directory.Exists(candidate2) ? candidate2
                            : Directory.Exists(projectCandidate) ? projectCandidate
                            : candidate1;

                        var fileProvider = new PhysicalFileProvider(webRoot);

                        app.Use(async (context, next) =>
                        {
                            var path = context.Request.Path;

                            if (path.StartsWithSegments("/api") || path.Equals("/health", StringComparison.OrdinalIgnoreCase))
                            {
                                await next();
                                return;
                            }

                            var authHeader = context.Request.Headers["Authorization"].FirstOrDefault();
                            if (string.IsNullOrEmpty(authHeader) || !authHeader.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
                            {
                                context.Response.StatusCode = 401;
                                context.Response.Headers["WWW-Authenticate"] = "Basic realm=\"MonitorAndStart\"";
                                await context.Response.WriteAsync("Authorization required");
                                return;
                            }

                            string decoded;
                            try
                            {
                                decoded = Encoding.UTF8.GetString(Convert.FromBase64String(authHeader.Substring("Basic ".Length).Trim()));
                            }
                            catch
                            {
                                context.Response.StatusCode = 400;
                                await context.Response.WriteAsync("Invalid Authorization header");
                                return;
                            }

                            var parts = decoded.Split(':', 2);
                            if (parts.Length != 2 || parts[0] != webUsername || parts[1] != webPassword)
                            {
                                context.Response.StatusCode = 401;
                                context.Response.Headers["WWW-Authenticate"] = "Basic realm=\"MonitorAndStart\"";
                                await context.Response.WriteAsync("Unauthorized");
                                return;
                            }

                            await next();
                        });

                        app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = fileProvider });
                        app.UseStaticFiles(new StaticFileOptions { FileProvider = fileProvider });

                        app.UseRouting();
                        app.UseEndpoints(endpoints =>
                        {
                            endpoints.MapGet("/health", async ctx => await ctx.Response.WriteAsync("OK"));

                            endpoints.MapGet("/api/workflows", async context =>
                            {
                                var workflows = await _workflowRepo.GetAllAsync(Environment.MachineName);
                                
                                var dto = workflows.Select(w =>
                                {
                                    var workflowState = _workflowRunStates.GetValueOrDefault(w.Id);
                                    return new
                                    {
                                        id = w.Id,
                                        name = w.Name,
                                        enabled = w.Enabled,
                                        lastRun = w.LastRun,
                                        nextTimeToRun = w.NextTimeToRun,
                                        isRunning = workflowState?.IsRunning ?? false,
                                        runStatus = workflowState?.Message,
                                        jobs = w.OrderedNodes.Select(node => new
                                        {
                                            id = node.Id,
                                            name = node.Name ?? node.Job?.Name ?? "Node",
                                            enabled = node.IsJobEnabled,
                                            type = node.JobType.HasValue ? (int)node.JobType.Value : 0,
                                            isRunning = _engine.IsNodeRunning(node.Id),
                                            runStatus = _jobRunStates.TryGetValue(node.Id, out var ns) ? ns.Message : null
                                        }).ToList()
                                    };
                                });

                                context.Response.ContentType = "application/json";
                                await context.Response.WriteAsJsonAsync(dto, cancellationToken);
                            });

                            endpoints.MapGet("/api/jobs", async context =>
                            {
                                context.Response.ContentType = "application/json";
                                await context.Response.WriteAsJsonAsync(Array.Empty<object>(), cancellationToken);
                            });

                            endpoints.MapPost("/api/workflows/{id}/run", async context =>
                            {
                                if (!int.TryParse(context.Request.RouteValues["id"]?.ToString(), out var id))
                                {
                                    context.Response.StatusCode = 400;
                                    await context.Response.WriteAsync("Invalid id", cancellationToken);
                                    return;
                                }

                                var workflow = await _workflowRepo.GetAsync(id);
                                if (workflow is null)
                                {
                                    context.Response.StatusCode = 404;
                                    await context.Response.WriteAsync("Not found", cancellationToken);
                                    return;
                                }

                                if (!_activeWorkflowRuns.TryAdd(id, 0))
                                {
                                    context.Response.StatusCode = 409;
                                    await context.Response.WriteAsync("Workflow is already running", cancellationToken);
                                    return;
                                }

                                _workflowRunStates[id] = new WebRunStatus(true, "Running");
                                _ = Task.Run(async () =>
                                {
                                    try
                                    {
                                        
                                        var ctx = new JobExecutionContext { Force = true, Log = msg => _log?.Invoke(msg) };
                                        var result = await _engine.RunAsync(workflow, ctx);
                                        workflow.ApplyRunResult(result.Success, DateTime.Now);
                                        await _workflowRepo.UpdateAsync(workflow);
                                        string message = result.Success
                                            ? $"Completed successfully ({result.Steps.Count} steps)"
                                            : $"Failed: {result.FailureReason ?? "workflow did not succeed"}";
                                        _workflowRunStates[id] = new WebRunStatus(false, message);
                                        _log?.Invoke($"Workflow {workflow.Name}: success={result.Success}, steps={result.Steps.Count}, reason={result.FailureReason}");
                                    }
                                    catch (Exception ex)
                                    {
                                        _workflowRunStates[id] = new WebRunStatus(false, $"Run failed: {ex.Message}");
                                        _log?.Invoke($"Workflow {workflow.Name}: run failed: {ex.Message}");
                                    }
                                    finally
                                    {
                                        _activeWorkflowRuns.TryRemove(id, out _);
                                    }
                                });

                                context.Response.StatusCode = 202;
                                await context.Response.WriteAsync("Accepted", cancellationToken);
                            });


                            endpoints.MapPost("/api/workflows/{wfId}/nodes/{nodeId}/run", async context =>
                            {
                                var nodeId = context.Request.RouteValues["nodeId"]?.ToString();
                                await RunNodeAsync(context, nodeId);
                            });

                            endpoints.MapPost("/api/jobs/{nodeId}/run", async context =>
                            {
                                var nodeId = context.Request.RouteValues["nodeId"]?.ToString();
                                await RunNodeAsync(context, nodeId);
                            });

                            endpoints.MapPost("/api/workflows/{wfId}/nodes/{nodeId}/enable", async context =>
                            {
                                if (!int.TryParse(context.Request.RouteValues["wfId"]?.ToString(), out var wfId)) { context.Response.StatusCode = 400; await context.Response.WriteAsync("Invalid workflow id"); return; }
                                var nodeId = context.Request.RouteValues["nodeId"]?.ToString();
                                var workflow = await _workflowRepo.GetAsync(wfId);
                                if (workflow is null || nodeId is null || workflow.GetNode(nodeId) is null) { context.Response.StatusCode = 404; await context.Response.WriteAsync("Not found"); return; }
                                var node = workflow.GetNode(nodeId)!;
                                node.IsJobEnabled = true;
                                if (node.Job is not null) node.Job.Enabled = true;
                                await _workflowRepo.UpdateAsync(workflow);
                                context.Response.StatusCode = 200; await context.Response.WriteAsync("Enabled");
                            });
                            endpoints.MapPost("/api/workflows/{wfId}/nodes/{nodeId}/disable", async context =>
                            {
                                if (!int.TryParse(context.Request.RouteValues["wfId"]?.ToString(), out var wfId)) { context.Response.StatusCode = 400; await context.Response.WriteAsync("Invalid workflow id"); return; }
                                var nodeId = context.Request.RouteValues["nodeId"]?.ToString();
                                var workflow = await _workflowRepo.GetAsync(wfId);
                                if (workflow is null || nodeId is null || workflow.GetNode(nodeId) is null) { context.Response.StatusCode = 404; await context.Response.WriteAsync("Not found"); return; }
                                var node = workflow.GetNode(nodeId)!;
                                node.IsJobEnabled = false;
                                if (node.Job is not null) node.Job.Enabled = false;
                                await _workflowRepo.UpdateAsync(workflow);
                                context.Response.StatusCode = 200; await context.Response.WriteAsync("Disabled");
                            });

                            endpoints.MapPost("/api/jobs/{nodeId}/enable", async context =>
                            {
                                var nodeId = context.Request.RouteValues["nodeId"]?.ToString();
                                if (string.IsNullOrWhiteSpace(nodeId)) { context.Response.StatusCode = 400; await context.Response.WriteAsync("Invalid node id"); return; }
                                var workflows = await _workflowRepo.GetAllAsync(Environment.MachineName);
                                Workflow? wf = null; WorkflowNode? nd = null;
                                foreach (var w in workflows) { var n = w.GetNode(nodeId); if (n is not null) { wf = w; nd = n; break; } }
                                if (wf is null || nd is null) { context.Response.StatusCode = 404; await context.Response.WriteAsync("Not found"); return; }
                                nd.IsJobEnabled = true;
                                if (nd.Job is not null) nd.Job.Enabled = true;
                                await _workflowRepo.UpdateAsync(wf);
                                context.Response.StatusCode = 200; await context.Response.WriteAsync("Enabled");
                            });

                            endpoints.MapPost("/api/jobs/{nodeId}/disable", async context =>
                            {
                                var nodeId = context.Request.RouteValues["nodeId"]?.ToString();
                                if (string.IsNullOrWhiteSpace(nodeId)) { context.Response.StatusCode = 400; await context.Response.WriteAsync("Invalid node id"); return; }
                                var workflows = await _workflowRepo.GetAllAsync(Environment.MachineName);
                                Workflow? wf = null; WorkflowNode? nd = null;
                                foreach (var w in workflows) { var n = w.GetNode(nodeId); if (n is not null) { wf = w; nd = n; break; } }
                                if (wf is null || nd is null) { context.Response.StatusCode = 404; await context.Response.WriteAsync("Not found"); return; }
                                nd.IsJobEnabled = false;
                                if (nd.Job is not null) nd.Job.Enabled = false;
                                await _workflowRepo.UpdateAsync(wf);
                                context.Response.StatusCode = 200; await context.Response.WriteAsync("Disabled");
                            });

                            endpoints.MapPost("/api/workflows/{id}/enable", async context => await SetWorkflowEnabledAsync(context, true));
                            endpoints.MapPost("/api/workflows/{id}/disable", async context => await SetWorkflowEnabledAsync(context, false));

                            endpoints.MapGet("/api/logs", async context =>
                            {
                                try
                                {
                                    string logFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MonitorAndStart.v3");
                                    string logPath = Path.Combine(logFolder, "log.log");
                                    if (!File.Exists(logPath))
                                    {
                                        context.Response.ContentType = "text/plain; charset=utf-8";
                                        await context.Response.WriteAsync(string.Empty, cancellationToken);
                                        return;
                                    }

                                    string content = await File.ReadAllTextAsync(logPath, cancellationToken);
                                    context.Response.ContentType = "text/plain; charset=utf-8";
                                    await context.Response.WriteAsync(content, cancellationToken);
                                }
                                catch (Exception ex)
                                {
                                    context.Response.StatusCode = 500;
                                    await context.Response.WriteAsync($"Error reading logs: {ex.Message}", cancellationToken);
                                }
                            });
                        });
                    });
                });

            _host = builder.Build();
            await _host.StartAsync(cancellationToken);
        }

        private async Task RunNodeAsync(HttpContext context, string? nodeId)
    {
        if (string.IsNullOrWhiteSpace(nodeId))
        {
            context.Response.StatusCode = 400;
            await context.Response.WriteAsync("Invalid node id");
            return;
        }

        Workflow? workflow = null;
        WorkflowNode? node = null;
        var workflows = await _workflowRepo.GetAllAsync(Environment.MachineName);
        foreach (var w in workflows)
        {
            var n = w.GetNode(nodeId);
            if (n is not null) { workflow = w; node = n; break; }
        }

        if (workflow is null || node is null)
        {
            context.Response.StatusCode = 404;
            await context.Response.WriteAsync("Node not found");
            return;
        }

        if (!_activeJobRuns.TryAdd(nodeId, 0))
        {
            context.Response.StatusCode = 409;
            await context.Response.WriteAsync("Node is already running");
            return;
        }

        _jobRunStates[nodeId] = new WebRunStatus(true, "Running");
        _ = Task.Run(async () =>
        {
            try
            {
                var ctx = new JobExecutionContext { Force = true, Log = msg => _log?.Invoke(msg) };
                var result = await _engine.ExecuteNodeAsync(node, ctx, CancellationToken.None);
                string message = result.Error is null ? result.Outcome.ToString() : $"{result.Outcome}: {result.Error}";
                _jobRunStates[nodeId] = new WebRunStatus(false, message);
                _log?.Invoke($"Node {node.Name ?? nodeId}: {message}");
            }
            catch (Exception ex)
            {
                _jobRunStates[nodeId] = new WebRunStatus(false, $"Run failed: {ex.Message}");
                _log?.Invoke($"Node {node.Name ?? nodeId}: run failed: {ex.Message}");
            }
            finally
            {
                _activeJobRuns.TryRemove(nodeId, out _);
            }
        });

        context.Response.StatusCode = 202;
        await context.Response.WriteAsync("Accepted");
    }

    private async Task SetWorkflowEnabledAsync(HttpContext context, bool enabled)
        {
            if (!int.TryParse(context.Request.RouteValues["id"]?.ToString(), out var id))
            {
                context.Response.StatusCode = 400;
                await context.Response.WriteAsync("Invalid id");
                return;
            }

            var wf = await _workflowRepo.GetAsync(id);
            if (wf is null)
            {
                context.Response.StatusCode = 404;
                await context.Response.WriteAsync("Not found");
                return;
            }

            wf.Enabled = enabled;
            await _workflowRepo.UpdateAsync(wf);
            context.Response.StatusCode = 200;
            await context.Response.WriteAsync(enabled ? "Enabled" : "Disabled");
        }

        public async Task StopAsync(CancellationToken cancellationToken = default)
        {
            if (_host != null)
            {
                await _host.StopAsync(cancellationToken);
                _host.Dispose();
                _host = null;
            }
        }

        public void Dispose()
        {
            try
            {
                _host?.Dispose();
                _host = null;
            }
            catch { }
        }
    }
}
