using MonitorAndStart.v3.Data;
using MonitorAndStart.v3.Engine;
using MonitorAndStart.v3.Jobs;
using MonitorAndStart.v3.Models;
using MonitorAndStart.v3.Scheduler;
using MonitorAndStart.v3.Web;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Brushes = System.Windows.Media.Brushes;
using MessageBox = System.Windows.MessageBox;
using WinForms = System.Windows.Forms;

namespace MonitorAndStart.v3
{
    public partial class MainWindow : Window
    {
        private const int MaxActivityLogCharacters = 100_000;
        private const int RetainedActivityLogCharacters = 80_000;

    
        private readonly MySqlWorkflowRepository _workflowRepo = new();
        private readonly MySqlSettingsRepository _settingsRepo = new();
        private readonly WorkflowEngine _engine = new();
        private readonly DispatcherTimer _runStateTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
        private int _activityLogCharacters;
        private readonly CancellationTokenSource _schedulerCts = new();
        private WorkflowSchedulerHost? _scheduler;
        private WebServerHost? _webHost;
        private Settings? _webSettings;
        private WinForms.NotifyIcon? _trayIcon;
        private bool _startHiddenInTray;
        private bool _exitRequested;

        private List<Workflow> _workflows = new();
    
        private TreeSelection? _selected;
        private int? _selectedWorkflowId;
        private string? _selectedNodeId;

        public MainWindow()
        {
            InitializeComponent();
            _startHiddenInTray = StartupPreferencesStore.Load().StartHiddenInTray;
            ConfigureTrayIcon(_startHiddenInTray);
            _runStateTimer.Tick += (_, _) => UpdateRunningIndicator();
            _runStateTimer.Start();
            Closing += MainWindow_Closing;
            Loaded += async (_, _) =>
            {
                if (_startHiddenInTray)
                    Hide();

                try
                {
                    await ReloadAsync();
                }
                catch (Exception ex)
                {
                    Log("Startup failed: " + ex.Message);
                }

                try
                {
                    var scheduler = new WorkflowSchedulerHost(
                        _workflowRepo,
                        _engine,
                        pollInterval: TimeSpan.FromSeconds(15),
                        log: message =>
                        {
                            if (!Dispatcher.HasShutdownStarted)
                                Dispatcher.BeginInvoke(new Action(() => Log(message)));
                        });
                    _scheduler = scheduler;
                    await scheduler.StartAsync(_schedulerCts.Token);
                    Log("Scheduler started (15s polling while the application is open).");
                }
                catch (Exception ex)
                {
                    Log("Scheduler startup failed: " + ex.Message);
                }

                try
                {
                    var webSettings = await _settingsRepo.GetAsync(Environment.MachineName);
                    await ApplyWebSettingsAsync(webSettings);
                }
                catch (Exception ex)
                {
                    Log("Web settings load failed: " + ex.Message);
                }
            };

            WorkflowTree.SelectedItemChanged += (_, _) =>
            {
                _selected = WorkflowTree.SelectedItem is TreeViewItem item ? item.Tag as TreeSelection : null;
                RunWorkflowButton.IsEnabled = _selected?.Workflow != null;
                RunJobButton.IsEnabled = _selected?.Node != null;
                ToggleEnabledButton.IsEnabled = _selected != null;
                DeleteSelectionButton.IsEnabled = _selected != null;
                UpdateDetails();
                UpdateRunningIndicator();
            };
            SearchBox.TextChanged += (_, _) => BuildTree();
        }

        private void ConfigureTrayIcon(bool enabled)
        {
            _startHiddenInTray = enabled;
            if (!enabled)
            {
                if (_trayIcon is not null)
                {
                    _trayIcon.Visible = false;
                    _trayIcon.ContextMenuStrip?.Dispose();
                    _trayIcon.Dispose();
                    _trayIcon = null;
                }
                return;
            }

            if (_trayIcon is not null)
                return;

            var menu = new WinForms.ContextMenuStrip();
            menu.Items.Add("Open main window", null, (_, _) => ShowMainWindow());
            menu.Items.Add("Hide main window", null, (_, _) => Hide());
            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add("Exit", null, (_, _) =>
            {
                _exitRequested = true;
                Close();
            });

            _trayIcon = new WinForms.NotifyIcon
            {
                Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!),
                Text = "Monitor and Start",
                ContextMenuStrip = menu,
                Visible = true
            };
            _trayIcon.DoubleClick += (_, _) => ShowMainWindow();
        }

        private void ShowMainWindow()
        {
            Show();
            if (WindowState == WindowState.Minimized)
                WindowState = WindowState.Normal;
            Activate();
        }

        private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            if (_startHiddenInTray && !_exitRequested)
            {
                e.Cancel = true;
                Hide();
                return;
            }

            _runStateTimer.Stop();
            _schedulerCts.Cancel();
            if (_trayIcon is not null)
            {
                _trayIcon.Visible = false;
                _trayIcon.ContextMenuStrip?.Dispose();
                _trayIcon.Dispose();
                _trayIcon = null;
            }
            _ = Task.Run(async () => { try { await (_webHost?.StopAsync() ?? Task.CompletedTask); } catch { } });
        }

        private async Task ReloadAsync()
        {
            _selectedWorkflowId = _selected?.Workflow?.Id ?? _selectedWorkflowId;
            _selectedNodeId = _selected?.Node?.Id ?? _selectedNodeId;

            _workflows = (await _workflowRepo.GetAllAsync(Environment.MachineName)).ToList();

            BuildTree();
            RestoreSelection();
            UpdateDetails();
        }

        private void BuildTree()
        {
            WorkflowTree.Items.Clear();
            var search = SearchBox.Text?.Trim() ?? string.Empty;

            foreach (var wf in _workflows.OrderBy(w => w.Id))
            {
                bool workflowMatches = string.IsNullOrWhiteSpace(search) ||
                    wf.Name.Contains(search, StringComparison.OrdinalIgnoreCase);

                var wfNode = new TreeSelection { Workflow = wf };
                var wfItem = new TreeViewItem
                {
                    Header = CreateTreeHeader(wf.Name + (wf.Enabled ? string.Empty : " [disabled]"), wf.Enabled),
                    Tag = wfNode,
                    Foreground = wf.Enabled ? Brushes.White : Brushes.Gray,
                    IsExpanded = true
                };

                bool addedChild = false;
                foreach (var node in wf.OrderedNodes)
                {
                    if (node.IsInject) continue;
                    var name = node.Name ?? node.Job?.Name ?? "Node";
                    bool nodeEnabled = node.IsJobEnabled;
                    bool nodeMatches = string.IsNullOrWhiteSpace(search) ||
                        name.Contains(search, StringComparison.OrdinalIgnoreCase);
                    if (!workflowMatches && !nodeMatches) continue;

                    var jobNode = new TreeSelection { Workflow = wf, Node = node };
                    var jobItem = new TreeViewItem
                    {
                        Header = CreateTreeHeader(name + (nodeEnabled ? string.Empty : " [disabled]"), nodeEnabled),
                        Tag = jobNode,
                        Foreground = nodeEnabled ? Brushes.White : Brushes.Gray
                    };
                    wfItem.Items.Add(jobItem);
                    addedChild = true;
                }

                if (!workflowMatches && !addedChild) continue;
                WorkflowTree.Items.Add(wfItem);
            }
        }

        private static StackPanel CreateTreeHeader(string text, bool enabled)
        {
            var runningIndicator = new ProgressBar
            {
                Width = 24,
                Height = 12,
                IsIndeterminate = true,
                Visibility = Visibility.Collapsed,
                Margin = new Thickness(0, 0, 6, 0),
                ToolTip = "Running"
            };
            var label = new TextBlock
            {
                Text = text,
                Foreground = enabled ? Brushes.White : Brushes.Gray,
                VerticalAlignment = VerticalAlignment.Center
            };
            return new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children = { runningIndicator, label }
            };
        }

        private void RestoreSelection()
        {
            if (_selectedWorkflowId is null) return;
            foreach (TreeViewItem wfItem in WorkflowTree.Items)
            {
                if (wfItem.Tag is not TreeSelection wfNode || wfNode.Workflow is null || wfNode.Workflow.Id != _selectedWorkflowId.Value) continue;

                if (_selectedNodeId is not null)
                {
                    foreach (TreeViewItem jobItem in wfItem.Items)
                    {
                        if (jobItem.Tag is TreeSelection jobNode && jobNode.Node?.Id == _selectedNodeId)
                        {
                            jobItem.IsSelected = true;
                            return;
                        }
                    }
                }

                wfItem.IsSelected = true;
                return;
            }
        }

        private void UpdateRunningIndicator()
        {
            var workflow = _selected?.Workflow;
            bool isRunning = workflow is not null &&
                (_engine.IsWorkflowRunning(workflow.Id)
                 || workflow.OrderedNodes.Any(n => _engine.IsNodeRunning(n.Id)));
            RunningIndicator.Visibility = isRunning ? Visibility.Visible : Visibility.Collapsed;

            foreach (TreeViewItem workflowItem in WorkflowTree.Items)
            {
                if (workflowItem.Tag is not TreeSelection workflowSelection || workflowSelection.Workflow is null) continue;
                SetTreeItemRunning(workflowItem, _engine.IsWorkflowRunning(workflowSelection.Workflow.Id));

                foreach (TreeViewItem jobItem in workflowItem.Items)
                {
                    if (jobItem.Tag is TreeSelection jobSelection && jobSelection.Node is not null)
                        SetTreeItemRunning(jobItem, _engine.IsNodeRunning(jobSelection.Node.Id));
                }
            }
        }

        private static void SetTreeItemRunning(TreeViewItem item, bool isRunning)
        {
            if (item.Header is StackPanel header && header.Children.Count > 0 && header.Children[0] is ProgressBar indicator)
                indicator.Visibility = isRunning ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateDetails()
        {
            if (_selected is null)
            {
                SelectionTitle.Text = "Select a workflow or job";
                SelectionSubtitle.Text = "";
                DetailName.Text = "";
                DetailType.Text = "";
                DetailEnabled.Text = "";
                DetailLastRun.Text = "";
                DetailNextRun.Text = "";
                DetailJobs.Inlines.Clear();
                return;
            }

            if (_selected.Node is null)
            {
                var wf = _selected!.Workflow!;
                SelectionTitle.Text = wf.Name;
                SelectionSubtitle.Text = "Workflow selected. Run Workflow runs all jobs in graph order.";
                DetailName.Text = wf.Name;
                DetailType.Text = "Workflow";
                DetailEnabled.Text = wf.Enabled ? "Yes" : "No";
                DetailLastRun.Text = wf.LastRun == default ? "—" : wf.LastRun.ToString("G");
                DetailNextRun.Text = wf.NextTimeToRun == default ? "—" : wf.NextTimeToRun.ToString("G");
                DetailJobs.Inlines.Clear();
                bool firstJob = true;
                foreach (var node in wf.OrderedNodes)
                {
                    if (node.IsInject) continue;
                    var name = node.Name ?? node.Job?.Name ?? "Node";
                    if (!firstJob) DetailJobs.Inlines.Add(new Run(", ") { Foreground = Brushes.White });
                    firstJob = false;
                    DetailJobs.Inlines.Add(new Run(name) { Foreground = node.IsJobEnabled ? Brushes.White : Brushes.Gray });
                }
            }
            else
            {
                var node = _selected.Node!;
                var job = node.Job;
                var name = node.Name ?? job?.Name ?? "Node";
                SelectionTitle.Text = name;
                SelectionSubtitle.Text = $"Node selected inside {_selected!.Workflow!.Name}. Run Node runs only this node.";
                DetailName.Text = name;
                DetailType.Text = node.JobType?.ToString() ?? "Node";
                DetailEnabled.Text = node.IsJobEnabled ? "Yes" : "No";
                DetailLastRun.Text = "—";
                DetailNextRun.Text = "—";
                DetailJobs.Inlines.Clear();
            }
        }

        private async void Reload_Click(object sender, RoutedEventArgs e)
        {
            try { await ReloadAsync(); }
            catch (Exception ex) { Log(ex.Message); }
        }

        private async void NewWorkflow_Click(object sender, RoutedEventArgs e) => await OpenWorkflowEditorAsync(null);

        private async void NewJob_Click(object sender, RoutedEventArgs e)
        {
            // Jobs are now nodes inside workflows; open the workflow editor to add one.
            if (_selected?.Workflow is not null)
                await OpenWorkflowEditorAsync(_selected.Workflow);
            else
                Log("Select a workflow first, then use the editor's palette to add a job node.");
        }

        private async void EditSelection_Click(object sender, RoutedEventArgs e)
        {
            if (_selected is null)
            {
                MessageBox.Show("Select a workflow or job.");
                return;
            }
            if (_selected.Node is not null)
            {
                await OpenJobEditorAsync(_selected.Node);
            }
            else
            {
                await OpenWorkflowEditorAsync(_selected.Workflow);
            }
        }

        private async void DeleteSelection_Click(object sender, RoutedEventArgs e)
        {
            if (_selected is null)
                return;

            try
            {
                if (_selected.Node is WorkflowNode node)
                {
                    var wf = _selected.Workflow!;
                    // remove node from this workflow
                    var nodesToRemove = new List<WorkflowNode> { node };
                    foreach (var n in wf.Nodes)
                    {
                        if (n.NextOnSuccess == node.Id) n.NextOnSuccess = null;
                        if (n.NextOnFailure == node.Id) n.NextOnFailure = null;
                        if (n.NextAlways == node.Id) n.NextAlways = null;
                        if (n.NextOnSkipped == node.Id) n.NextOnSkipped = null;
                        if (n.NextOnTimeout == node.Id) n.NextOnTimeout = null;
                        if (n.NextOnCancelled == node.Id) n.NextOnCancelled = null;
                    }
                    wf.Nodes.Remove(node);
                    if (wf.StartNodeId == node.Id) wf.StartNodeId = wf.Nodes.FirstOrDefault()?.Id;
                    await _workflowRepo.UpdateAsync(wf);
                }
                else if (false) { }
                else if (_selected.Workflow is Workflow workflow)
                {
                    if (MessageBox.Show(this, $"Permanently delete workflow '{workflow.Name}'? Jobs in the workflow will be kept.", "Delete workflow", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                        return;

                    if (!await _workflowRepo.DeleteAsync(workflow.Id, deleteUnusedJobs: false))
                    {
                        Log($"Could not delete workflow {workflow.Name}.");
                        MessageBox.Show(this, $"Could not delete workflow '{workflow.Name}'.", "Delete workflow", MessageBoxButton.OK, MessageBoxImage.Error);
                        return;
                    }
                    Log($"Deleted workflow {workflow.Name}; its jobs were kept.");
                }

                _selected = null;
                _selectedWorkflowId = null;
                _selectedNodeId = null;
                await ReloadAsync();
            }
            catch (Exception ex)
            {
                Log("Delete failed: " + ex.Message);
                MessageBox.Show(this, "Delete failed: " + ex.Message, "Delete", MessageBoxButton.OK, MessageBoxImage.Error);
                await ReloadAsync();
            }
        }

        private async Task OpenWorkflowEditorAsync(Workflow? workflow)
        {
            try
            {
                var editor = new WorkflowEditorWindow(_workflowRepo, _engine, workflow?.Id > 0 ? workflow.Id : null);
                editor.Owner = this;
                if (editor.ShowDialog() == true)
                    await ReloadAsync();
            }
            catch (Exception ex) { Log("Editor failed: " + ex.Message); }
        }

        private async Task OpenJobEditorAsync(WorkflowNode node)
        {
            try
            {
                var job = node.Job;
                if (job is null && node.JobType.HasValue)
                    job = JobSerializer.Deserialize(node.JobType.Value, node.Name, node.IsJobEnabled, Environment.MachineName, node.JobJson);
                if (job is null) job = new PauseJob { Name = node.Name ?? "Node" };
                var editor = new JobEditorWindow(job);
                editor.Owner = this;
                if (editor.ShowDialog() == true && editor.ResultJob is not null)
                {
                    var rj = editor.ResultJob;
                    node.JobType = JobSerializer.TypeOf(rj);
                    node.Name = rj.Name;
                    node.IsJobEnabled = rj.Enabled;
                    node.JobJson = JobSerializer.Serialize(rj);
                    node.Job = rj;
                    if (_selected?.Workflow is not null) await _workflowRepo.UpdateAsync(_selected.Workflow);
                    Log($"Updated node {rj.Name}.");
                    await ReloadAsync();
                }
            }
            catch (Exception ex) { Log("Edit node failed: " + ex.Message); }
        }

        private async void RunWorkflow_Click(object sender, RoutedEventArgs e)
        {
            var workflow = _selected?.Workflow;
            if (workflow is null)
            {
                MessageBox.Show("Select a workflow or a job inside a workflow.");
                return;
            }
            await RunWorkflowAsync(workflow);
        }

        private async void RunJob_Click(object sender, RoutedEventArgs e)
        {
            var node = _selected?.Node;
            if (node is null)
            {
                MessageBox.Show("Select a node.");
                return;
            }
            await RunJobAsync(node);
        }

        private async Task RunWorkflowAsync(Workflow wf)
        {
            UpdateRunningIndicator();
            try
            {
                // Migrate legacy nodes that have no job payload but whose name matches an existing job.
                try
                {
                    var jobRepo = new MySqlJobRepository();
                    var jobs = await jobRepo.GetAllAsync(Environment.MachineName);
                    foreach (var node in wf.Nodes)
                    {
                        if (node.IsInject) continue;
                        if (string.IsNullOrEmpty(node.JobJson) && !node.JobId.HasValue && !string.IsNullOrWhiteSpace(node.Name))
                        {
                            var job = jobs.FirstOrDefault(candidate => candidate.Name == node.Name);
                            if (job is not null)
                            {
                                node.JobType = JobSerializer.TypeOf(job);
                                node.JobJson = JobSerializer.Serialize(job);
                                node.Job = job;
                                node.JobId = job.Id;
                                node.IsJobEnabled = job.Enabled;
                            }
                        }
                        if (node.Job is null && node.JobType.HasValue)
                            node.Job = JobSerializer.Deserialize(node.JobType.Value, node.Name, node.IsJobEnabled, Environment.MachineName, node.JobJson);
                    }
                    await _workflowRepo.UpdateAsync(wf);
                }
                catch (Exception migrationEx)
                {
                    Log("Job migration failed: " + migrationEx.Message);
                }

                var ctx = new JobExecutionContext { Force = true, Log = msg => Log(msg) };
                var runTask = _engine.RunAsync(wf, ctx);
                UpdateRunningIndicator();
                var result = await runTask;
                bool terminalFailure = wf.ApplyRunResult(result.Success, DateTime.Now);
                try { await _workflowRepo.UpdateAsync(wf); } catch { }
                Log($"Workflow {wf.Name}: success={result.Success}, steps={result.Steps.Count}, reason={result.FailureReason}, terminalFailure={terminalFailure}");

                if (wf.Notify)
                {
                    try
                    {
                        var settings = await _settingsRepo.GetAsync(Environment.MachineName);
                        if (settings != null)
                        {
                            var np = new NotificationProvider();
                            await np.SendNotification(settings.NotificationEngine, settings.ApiChannel,
                                $"{wf.Name} has finished running. Result: {(result.Success ? "Success" : "Failed")}");
                        }
                    }
                    catch (Exception ex) { Log("Notification failed: " + ex.Message); }
                }
            }
            catch (Exception ex) { Log("Run failed: " + ex.Message); }
            finally { UpdateRunningIndicator(); }
        }

        private async Task RunJobAsync(WorkflowNode node)
        {
            UpdateRunningIndicator();
            try
            {
                var ctx = new JobExecutionContext { Force = true, Log = msg => Log(msg) };
                var runTask = _engine.ExecuteNodeAsync(node, ctx, CancellationToken.None);
                UpdateRunningIndicator();
                var result = await runTask;
                Log($"Node {node.Name}: {result.Outcome}" + (result.Error is null ? string.Empty : $" ({result.Error})"));
            }
            catch (Exception ex) { Log("Job run failed: " + ex.Message); }
            finally { UpdateRunningIndicator(); }
        }

        private async void ToggleEnabled_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_selected?.Node is WorkflowNode node)
                {
                    node.IsJobEnabled = !node.IsJobEnabled;
                    if (node.Job is not null) node.Job.Enabled = node.IsJobEnabled;
                    if (_selected.Workflow is not null) await _workflowRepo.UpdateAsync(_selected.Workflow);
                }
                else if (_selected?.Workflow is Workflow wf)
                {
                    wf.Enabled = !wf.Enabled;
                    await _workflowRepo.UpdateAsync(wf);
                }
                await ReloadAsync();
            }
            catch (Exception ex) { Log("Toggle failed: " + ex.Message); }
        }

        private void WorkflowTree_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (_selected is null) return;
            _ = _selected.Node is null ? OpenWorkflowEditorAsync(_selected.Workflow) : OpenJobEditorAsync(_selected.Node);
        }

        private async void OpenSettings_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var win = new SettingsWindow(_settingsRepo);
                win.Owner = this;
                if (win.ShowDialog() == true && win.ResultSettings is not null)
                {
                    ConfigureTrayIcon(StartupPreferencesStore.Load().StartHiddenInTray);
                    await ApplyWebSettingsAsync(win.ResultSettings);
                    Log("Settings saved.");
                }
            }
            catch (Exception ex)
            {
                Log("Settings failed: " + ex.Message);
            }
        }

        private async Task ApplyWebSettingsAsync(Settings? settings)
        {
            if (settings is null)
                settings = await _settingsRepo.GetAsync(Environment.MachineName);

            if (settings is null)
            {
                settings = new Settings
                {
                    PcName = Environment.MachineName,
                    RunServer = false,
                    ServerPort = 5000,
                    WebUsername = "admin",
                    WebPassword = "monitor"
                };
            }

            _webSettings = settings;

            if (_webHost is not null)
            {
                try { await _webHost.StopAsync(); } catch { }
                _webHost = null;
            }

            if (!settings.RunServer)
            {
                Log("Web server disabled for this PC.");
                return;
            }

            _webHost = new WebServerHost(_workflowRepo, _engine, _settingsRepo, msg => Dispatcher.Invoke(() => Log(msg)));
            int port = settings.ServerPort > 0 ? settings.ServerPort : 5000;
            string user = string.IsNullOrWhiteSpace(settings.WebUsername) ? "admin" : settings.WebUsername;
            string pass = string.IsNullOrWhiteSpace(settings.WebPassword) ? "monitor" : settings.WebPassword;

            _ = Task.Run(async () =>
            {
                try
                {
                    await _webHost.StartAsync(port, user, pass);
                    Dispatcher.Invoke(() => Log($"Web server started on http://localhost:{port} for {Environment.MachineName}"));
                }
                catch (Exception ex)
                {
                    Dispatcher.Invoke(() => Log("Web server failed: " + ex.Message));
                }
            });
        }

        private void Log(string msg)
        {
            string entry = $"[{DateTime.Now:HH:mm:ss}] {msg}\r\n";
            LogText.AppendText(entry);
            _activityLogCharacters += entry.Length;

            if (_activityLogCharacters > MaxActivityLogCharacters)
            {
                string logText = LogText.Text;
                int trimBefore = logText.Length - RetainedActivityLogCharacters;
                int nextLine = logText.IndexOf('\n', trimBefore);
                int trimLength = nextLine >= 0 ? nextLine + 1 : trimBefore;
                LogText.Select(0, trimLength);
                LogText.SelectedText = string.Empty;
                _activityLogCharacters = logText.Length - trimLength;
            }

            LogText.ScrollToEnd();
        }

        private class TreeSelection : DependencyObject
        {
            public Workflow? Workflow { get; set; }
            public WorkflowNode? Node { get; set; }
        public Job? Job { get; set; }
        }
    }
}
