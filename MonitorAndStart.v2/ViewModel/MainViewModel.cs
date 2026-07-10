using AutoUpdaterDotNET;
using Hardcodet.Wpf.TaskbarNotification;
using miroppb;
using MonitorAndStart.v2.Command;
using MonitorAndStart.v2.Data;
using MonitorAndStart.v2.Enums;
using MonitorAndStart.v2.Helpers;
using MonitorAndStart.v2.Models;
using MonitorAndStart.v2.Web;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Timers;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace MonitorAndStart.v2.ViewModel
{
	public class MainViewModel : ClosableViewModel, INotifyPropertyChanged
	{
		private readonly IMainDataProvider _mainDataProvider;
		private readonly INotificationProvider _notificationProvider;

		public DelegateCommand AddNewJob { get; }
		public DelegateCommand SaveJob { get; }
		public DelegateCommand DeleteJob { get; }
		public DelegateCommand RunJob { get; }
		public DelegateCommand EditWorkflow { get; }
		public DelegateCommand ShowSettingsWindow { get; }
		public DelegateCommand SendNotification { get; }

		public TaskbarIcon tbi;

		public event PropertyChangedEventHandler? PropertyChanged;

		public static MainWindow? MainWindow { get; set; }

		private readonly ContextMenu _contextMenu;
		private Timer? _executionTimer;

		// Guard running workflows to avoid re-entrancy and stuck IsRunning flags
		private readonly HashSet<int> _runningWorkflows = new();
		private readonly object _runningWorkflowsLock = new();
		private DispatcherTimer? _cleanupTimer;

		// Web server host (keeps host alive while app runs)
		private WebServerHost? _webServerHost;

		protected virtual void RaisePropertyChanged([CallerMemberName] string? propertyName = null)
		{
			PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
		}

		public Settings? CurrentSettings { get; set; }

        public ObservableCollection<Workflow> Workflows { get; } = [];
		public ObservableCollection<Workflow> FilteredWorkflows { get; } = [];


        public static List<Job> AllJobs { get; } = new();

		private Workflow? _SelectedWorkflow;

		public Workflow? SelectedWorkflow
		{
           get => _SelectedWorkflow;
			set
			{
				var previous = _SelectedWorkflow;
				_SelectedWorkflow = value;
				// update job subscriptions
				UnsubscribeFromJobs(previous);
				SubscribeToJobs(_SelectedWorkflow);
				if (SelectedWorkflow != null)
				{
					Var1Visible = Var2Visible = Var3Visible = Var4Visible = Var5Visible = Var6Visible = Var7Visible = Var8Visible = Visibility.Hidden;
					SelectedInterval = (int)SelectedWorkflow.SelectedInterval;
					switch (SelectedWorkflow.SelectedInterval)
					{
						case Enums.Intervals.Minutes:
							IntervalInMinutes = SelectedWorkflow.IntervalInMinutes;
							break;
						case Enums.Intervals.Hours:
							IntervalInMinutes = SelectedWorkflow.IntervalInMinutes / 60;
							break;
						case Enums.Intervals.Days:
							IntervalInMinutes = SelectedWorkflow.IntervalInMinutes / 60 / 24;
							break;
						case Enums.Intervals.Weeks:
							IntervalInMinutes = SelectedWorkflow.IntervalInMinutes / 60 / 24 / 7;
							break;
					}
                    Interval = $"{IntervalInMinutes} {SelectedWorkflow.SelectedInterval}";
                    RunOnStart = SelectedWorkflow.RunOnStart;
					StartDate = SelectedWorkflow.LastRun;
					ShowLastRun = $"Last Run: {SelectedWorkflow.LastRun}";
					ShowNextRun = $"Next Run: {SelectedWorkflow.NextTimeToRun}";
				}
				RaisePropertyChanged();
				RaisePropertyChanged(nameof(SelectedWorkflowIsBusy));
			}
		}

		private readonly List<Job> _subscribedJobs = new();
		private Workflow? _subscribedWorkflow = null;

		private void SubscribeToJobs(Workflow? wf)
		{
			if (wf == null) return;
			try
			{
				foreach (var job in wf.Jobs)
				{
					if (job is INotifyPropertyChanged inpc && !_subscribedJobs.Contains(job))
					{
						inpc.PropertyChanged += Job_PropertyChanged;
						_subscribedJobs.Add(job);
					}
				}

				// subscribe to workflow property changes so we can update SelectedWorkflowIsBusy
				if (_subscribedWorkflow != wf)
				{
					if (_subscribedWorkflow is INotifyPropertyChanged prevWf)
						prevWf.PropertyChanged -= Workflow_PropertyChanged;
					_subscribedWorkflow = wf;
					if (wf is INotifyPropertyChanged inpwf)
						inpwf.PropertyChanged += Workflow_PropertyChanged;
				}
			}
			catch { }
		}

		private void UnsubscribeFromJobs(Workflow? wf)
		{
			if (wf == null) return;
			try
			{
				foreach (var job in wf.Jobs)
				{
					if (job is INotifyPropertyChanged inpc && _subscribedJobs.Contains(job))
					{
						inpc.PropertyChanged -= Job_PropertyChanged;
						_subscribedJobs.Remove(job);
					}
				}

				if (_subscribedWorkflow is INotifyPropertyChanged prevWf)
				{
					prevWf.PropertyChanged -= Workflow_PropertyChanged;
					_subscribedWorkflow = null;
				}
			}
			catch { }
		}

		private void Job_PropertyChanged(object? sender, PropertyChangedEventArgs e)
		{
			if (e.PropertyName == nameof(Job.IsRunning))
				RaisePropertyChanged(nameof(SelectedWorkflowIsBusy));
		}

		private void Workflow_PropertyChanged(object? sender, PropertyChangedEventArgs e)
		{
			if (e.PropertyName == nameof(Workflow.IsRunning))
				RaisePropertyChanged(nameof(SelectedWorkflowIsBusy));
		}

		public bool SelectedWorkflowIsBusy => SelectedWorkflow != null && (SelectedWorkflow.IsRunning || SelectedWorkflow.Jobs.Any(j => j.IsRunning));

		private Job? _SelectedJob;

		public Job? SelectedJob
		{
			get => _SelectedJob!;
			set
			{
				_SelectedJob = value;
				if (SelectedJob != null)
				{
					if (SelectedJob is File file)
					{
						Var1Text = File.Vars[0];
						Var1 = file.filename;
						Var2Text = File.Vars[1];
						Var2 = file.parameters;
						Var3Text = File.Vars[2];
						Var3 = file.restart;
						Var4Text = File.Vars[3];
						Var4 = file.runAsAdmin;
						Var6Text = File.Vars[4];
						Var6 = file.runOnce;
						Var8Text = File.Vars[5];
						Var8 = file.consoleApp;
						Var1Visible = Var2Visible = Var3Visible = Var4Visible = Var6Visible = Var8Visible = Visibility.Visible;
						Var5Visible = Var7Visible = Visibility.Hidden;
					}
					else if (SelectedJob is Service service)
					{
						Var5Text = File.Vars[1];
						Var5 = Service.GetServices();
						SelectedVar5 = service.ServiceName;
						Var5Visible = Visibility.Visible;
						Var1Visible = Var2Visible = Var3Visible = Var4Visible = Var6Visible = Var7Visible = Var8Visible = Visibility.Hidden;
					}
					else if (SelectedJob is Stuck stuck)
					{
						Var1Text = File.Vars[0];
						Var1 = stuck.Filename;
						Var2Text = Stuck.Vars[1];
						Var2 = stuck.StuckLongerThanMinutes.ToString();
						Var1Visible = Var2Visible = Visibility.Visible;
						Var3Visible = Var4Visible = Var5Visible = Var6Visible = Var7Visible = Var8Visible = Visibility.Hidden;
					}
					else if (SelectedJob is Script script)
					{
						Var1Text = Script.Vars[0];
						Var1 = script.filename;
						Var2Text = Script.Vars[1];
						Var2 = script.parameters;
						Var3Text = Script.Vars[2];
						Var3 = script.runAsAdmin;
						Var4Text = Script.Vars[3];
						Var4 = script.runHidden;
						Var6Text = Script.Vars[4];
						Var6 = script.runOnce;
						Var7Text = Script.Vars[5];
						Var7 = script.timeoutSeconds.ToString();
                        Var1Visible = Var2Visible = Var3Visible = Var4Visible = Var6Visible = Var7Visible = Visibility.Visible;
						Var5Visible = Var8Visible = Visibility.Hidden;
                    }
					else if (SelectedJob is API api)
					{
						Var1Text = API.Vars[0];
						Var2Text = API.Vars[1];
						Var7Text = API.Vars[2];
						Var1 = api.url;
						Var2 = api.cookies;
						Var7 = api.output;
						Var1Visible = Var2Visible = Var7Visible = Visibility.Visible;
						Var5Visible = Var3Visible = Var4Visible = Var6Visible = Var8Visible = Visibility.Hidden;
					}
					else if (SelectedJob is Pause pause)
					{
						Var1Text = Pause.Vars[0];
						Var1Visible = Visibility.Visible;
						Var2Visible = Var3Visible = Var4Visible = Var5Visible = Var6Visible = Var7Visible = Var8Visible = Visibility.Hidden;
					}
                }
				else
				{
					Var1 = Var1Text = Var2 = Var2Text = Var7 = Var3Text = Var4Text = Var5Text = Var6Text = Var7Text = string.Empty;
					Var1Visible = Var2Visible = Var3Visible = Var4Visible = Var5Visible = Var6Visible = Var7Visible = Visibility.Collapsed;
				}

                UpdateScriptOutputDisplay();
                RaisePropertyChanged();
			}
		}

		public MainViewModel(IMainDataProvider mainDataProvider, INotificationProvider notificationProvider, MainWindow mainWindow, bool ShowTbi)
		{
			AutoUpdater.ApplicationExitEvent += AutoUpdater_ApplicationExitEvent;
			_mainDataProvider = mainDataProvider;
			_notificationProvider = notificationProvider;
			AddNewJob = new DelegateCommand(ExecuteAddNewJob, () => true);
			SaveJob = new DelegateCommand(ExecuteSaveJob, () => true);
			DeleteJob = new DelegateCommand(ExecuteDeleteJob, () => true);
			RunJob = new DelegateCommand(ExecuteRunCurrentJob, () => true);
			EditWorkflow = new DelegateCommand(ExecuteEditWorkflow, () => true);
			ShowSettingsWindow = new DelegateCommand(ExecuteShowSettingsWindow, () => true);
            SendNotification = new DelegateCommand(ExecuteSendNotification, () => true);

            MainWindow = mainWindow;
			_contextMenu = new ContextMenu();

			MenuItem menuShowWindow = new()
			{
				Header = "Show"
			};
			menuShowWindow.Click += MenuShowWindow_Click;
			MenuItem menuExit = new()
			{
				Header = "Exit"
			};
			menuExit.Click += MenuExit_Click;

			_contextMenu.Items.Add(menuShowWindow);
			_contextMenu.Items.Add(menuExit);

			tbi = new TaskbarIcon
			{
				Icon = System.Drawing.Icon.ExtractAssociatedIcon("monitor.ico"),
				ToolTipText = "Monitor And Start",
				ContextMenu = _contextMenu,
				Visibility = ShowTbi ? Visibility.Visible : Visibility.Collapsed
			};

			GetSettings();
			SetupTimer();
			SetupUpdateTimer();
			SetupCleanupTimer();

			// Subscribe to script output events so UI can update live
			try
			{
				ScriptOutputStore.LineAdded += ScriptOutputStore_LineAdded;
			}
			catch { }
		}

		private void ScriptOutputStore_LineAdded(int jobId, string line)
		{
			// Only update if the added line belongs to the currently selected job
			if (SelectedJob == null) return;
			if (SelectedJob.Id != jobId) return;

			// Update ScriptOutput on UI thread
			try
			{
				// Update the bound property first on the UI thread, then schedule scrolling
				var dispatcher = MainWindow?.Dispatcher ?? Application.Current?.Dispatcher;
				if (dispatcher != null)
				{
					dispatcher.Invoke(() =>
					{
						if (string.IsNullOrEmpty(ScriptOutput))
							ScriptOutput = line;
						else
							ScriptOutput = ScriptOutput + "\r\n" + line;
					});

					// Schedule scrolling after layout/binding completes so caret/scroll isn't overridden
					dispatcher.BeginInvoke(new Action(() =>
					{
						try
						{
							if (MainWindow?.ScriptOutputTextBox != null)
							{
								var tb = MainWindow.ScriptOutputTextBox;
								tb.CaretIndex = tb.Text.Length;
								tb.ScrollToEnd();
							}
						}
						catch { }
					}), DispatcherPriority.Background);
				}
			}
			catch { }
		}

		private void SetupCleanupTimer()
		{
			_cleanupTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
			_cleanupTimer.Tick += (s, e) => CleanStuckWorkflows();
			_cleanupTimer.Start();
		}

		private void CleanStuckWorkflows()
		{
			try
			{
				foreach (var wf in Workflows)
				{
					if (wf.IsRunning && (wf.Jobs == null || wf.Jobs.All(j => !j.IsRunning)))
					{
						Libmiroppb.Log($"Cleaning stuck IsRunning for workflow {wf.Name}");
						wf.IsRunning = false;
						int key = wf.Id > 0 ? wf.Id : RuntimeHelpers.GetHashCode(wf);
						lock (_runningWorkflowsLock)
						{
							_runningWorkflows.Remove(key);
						}
						if (SelectedWorkflow != null && SelectedWorkflow.Id == wf.Id)
							RaisePropertyChanged(nameof(SelectedWorkflowIsBusy));
					}
				}
			}
			catch { }
		}

        private void MenuExit_Click(object sender, RoutedEventArgs e)
		{
			OnClosingRequest();
		}

		private void MenuShowWindow_Click(object sender, RoutedEventArgs e)
		{
			if (MainWindow != null)
			{
				MainWindow.Show();
				MainWindow.WindowState = WindowState.Normal;
			}
		}

		private void ExecuteSaveJob(object obj)
		{
			if (SelectedJob != null)
			{
				if (_mainDataProvider.UpdateJob(SelectedJob))
					MessageBox.Show("Saved");
			}
			else if (SelectedWorkflow != null)
			{
				UpdateIntervalInMinutes();
				SelectedWorkflow.NextTimeToRun = SelectedWorkflow.LastRun.AddMinutes(SelectedWorkflow.IntervalInMinutes);
				if (_mainDataProvider.UpdateWorkflow(SelectedWorkflow))
					MessageBox.Show("Saved");
			}
		}

		private void ExecuteDeleteJob(object obj)
		{
			if (SelectedJob != null)
			{
				if (MessageBox.Show($"Delete job {SelectedJob.Name}?", "", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
				{
					_mainDataProvider.DeleteJob(SelectedJob, SelectedWorkflow!.Id);
					SelectedWorkflow!.Jobs.Remove(SelectedJob);
					_mainDataProvider.UpdateWorkflow(SelectedWorkflow!);
					SelectedJob = SelectedWorkflow!.Jobs.LastOrDefault()!;
				}
			}
			if (SelectedWorkflow != null)
			{
				if (MessageBox.Show($"Delete workflow {SelectedWorkflow.Name}?", "", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
				{
					bool UnusedJobs = MessageBox.Show("Delete jobs that aren't used anywhere else?", "", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
					_mainDataProvider.DeleteWorkflow(SelectedWorkflow, UnusedJobs);
					Workflows.Remove(SelectedWorkflow);
					SelectedWorkflow = Workflows.LastOrDefault();
				}
			}
		}

		private void ExecuteRunCurrentJob(object obj)
		{
			if (SelectedJob != null && SelectedJob.Enabled)
				SelectedJob.ExecuteJob(true);
			else if (SelectedJob != null && !SelectedJob.Enabled)
				MessageBox.Show("Current job is disabled. Please enable it before running.");
			if (SelectedWorkflow != null)
			{
				if (SelectedWorkflow.Jobs.Any(x => !x.Enabled))
					MessageBox.Show("Some jobs are disabled in this workflow. They will not run.");
				_ = ExecuteWorkflowJobsAndUpdateTimes(SelectedWorkflow, true);
			}
		}

		private async void ExecuteShowSettingsWindow(object obj)
		{
			SettingsWindow settingsWindow = new();
			settingsWindow.ShowDialog();
			CurrentSettings = await _mainDataProvider.GetSettings();
		}

        private async void ExecuteSendNotification(object obj)
        {
            if (CurrentSettings != null)
            {
                try
                {
                    await _notificationProvider.SendNotification(
                        CurrentSettings!.NotificationEngine,
                        CurrentSettings.APIChannel,
                        "This is a test notification from Monitor And Start."
                    );
                    MessageBox.Show("Notification sent successfully.");
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Failed to send notification: {ex.Message}");
                }
            }
            else
            {
                MessageBox.Show("Current settings not found. Please check your configuration.");
            }
        }

        private void UpdateIntervalInMinutes()
		{
			switch (SelectedWorkflow!.SelectedInterval)
			{
				case Enums.Intervals.Minutes:
					SelectedWorkflow.IntervalInMinutes = IntervalInMinutes;
					break;
				case Enums.Intervals.Hours:
					SelectedWorkflow.IntervalInMinutes = IntervalInMinutes * 60;
                    break;
				case Enums.Intervals.Days:
					SelectedWorkflow.IntervalInMinutes = IntervalInMinutes * 60 * 24;
                    break;
				case Enums.Intervals.Weeks:
					SelectedWorkflow.IntervalInMinutes = IntervalInMinutes * 60 * 24 * 7;
                    break;
			}
		}

        private async void GetSettings()
        {
            CurrentSettings = await _mainDataProvider.GetSettings();
			if (CurrentSettings != null && CurrentSettings.Console == ConsoleEngine.ConEmu64)
			{
				if (!System.IO.File.Exists("conemu64.exe"))
				{
					Libmiroppb.Log("ConEmu64 not found. Setting Default ConsoleEngine to WindowsTerminal");
					CurrentSettings.Console = ConsoleEngine.WindowsTerminal;
					_mainDataProvider.SaveSettings(CurrentSettings).GetAwaiter().GetResult();
                }
			}

			// Start embedded web server if configured
			if (CurrentSettings != null && CurrentSettings.RunServer)
			{
				try
				{
					_webServerHost = new WebServerHost();
					_ = _webServerHost.StartAsync(this, CurrentSettings.ServerPort);
					Libmiroppb.Log($"Web server started on http://localhost:{CurrentSettings.ServerPort}");
				}
				catch (Exception ex)
				{
					Libmiroppb.Log($"Failed to start web server: {ex.Message}");
				}
			}
        }

        private void SetupTimer()
		{
			int minutes = 1;
			Libmiroppb.Log($"Setting up the Timer for every {minutes} minutes");
			_executionTimer = new Timer(TimeSpan.FromMinutes(minutes));
			_executionTimer.Elapsed += ExecutionTimer_Elapsed;
			_executionTimer.Start();
		}

		private void ExecutionTimer_Elapsed(object? sender, ElapsedEventArgs e) => ExecuteTasks(false);

		private static void SetupUpdateTimer()
		{
			int minutes = 60;
			Libmiroppb.Log($"Setting up the Updater for every {minutes} minutes");
			DispatcherTimer timer = new() { Interval = TimeSpan.FromMinutes(minutes) };
			timer.Tick += delegate
			{
				CheckUpdate();
			};
			timer.Start();

			CheckUpdate();

		}

		private async void AutoUpdater_ApplicationExitEvent()
		{
			Libmiroppb.Log("Update available");
			await Task.Delay(2000);
			Application.Current.Shutdown();
		}

		internal async Task LoadAsync()
		{
			if (Workflows.Any())
				Workflows.Clear();
			if (AllJobs.Count != 0)
				AllJobs.Clear();

			var work_jobs = await TryGetWorkflowsAsync();
			work_jobs.Item1?.ToList().ForEach(Workflows.Add);
			work_jobs.Item2?.ToList().ForEach(AllJobs.Add);
			// Update filtered list after loading workflows
			UpdateFilteredWorkflows();
		}

		private async Task<(IEnumerable<Workflow>?, IEnumerable<Job>?)> TryGetWorkflowsAsync()
		{
			IEnumerable<Workflow>? workflows = null;
			IEnumerable<Job>? jobs = null;
			while (workflows == null && jobs == null)
			{
				var results = await _mainDataProvider.GetWorkflowsAndJobsAsync();
				workflows = results.Item1;
				jobs = results.Item2;
				if (workflows == null)
					await Task.Delay(TimeSpan.FromHours(1));
				else
					SelectedWorkflow = workflows.FirstOrDefault();

				if (jobs == null)
					await Task.Delay(TimeSpan.FromHours(1));
			}
			return (workflows, jobs);
		}

		internal void ExecuteTasks(bool start)
		{
			foreach (Workflow workflow in Workflows.Where(x => x.Enabled))
			{
				try
				{
					if (workflow.NextTimeToRun <= DateTime.Now)
					{
						_ = ExecuteWorkflowJobsAndUpdateTimes(workflow, false);
					}
					else if (start & workflow.RunOnStart)
					{
                        _ = ExecuteWorkflowJobsAndUpdateTimes(workflow, true);
                    }
				}
				catch (Exception ex) { Libmiroppb.Log($"Error while executing job: {ex.Message}"); }
			}
		}

		private async Task ExecuteWorkflowJobsAndUpdateTimes(Workflow workflow, bool force)
		{
			if (!workflow.Enabled)
			{
				Libmiroppb.Log("Workflow is disabled");
				return;
			}

			// Guard against concurrent runs using a workflow key (Id when available)
			int wfKey = workflow.Id > 0 ? workflow.Id : RuntimeHelpers.GetHashCode(workflow);

			lock (_runningWorkflowsLock)
			{
				if (_runningWorkflows.Contains(wfKey))
				{
					Libmiroppb.Log($"Workflow {workflow.Name} is already running (guard)");
					return;
				}
				_runningWorkflows.Add(wfKey);
			}

			workflow.IsRunning = true;

			try
			{
				foreach (Job job in workflow.Jobs)
				{
					try
					{
						job.IsRunning = true;
						await job.ExecuteJob(force);
					}
					finally
					{
						job.IsRunning = false;
					}

					Libmiroppb.Log($"Job {job.Name} completed: {job.CompletedSuccess}");
				}

				workflow.CompletedSuccess = workflow.Jobs.All(x => x.CompletedSuccess);
				Libmiroppb.Log($"Workflow {workflow.Name} completed: {workflow.CompletedSuccess}");

				if (CurrentSettings != null && workflow.Notify)
				{
					try
					{
						await _notificationProvider.SendNotification(
							CurrentSettings!.NotificationEngine,
							CurrentSettings.APIChannel,
							$"{workflow.Name} has finished running. Result: {(workflow.CompletedSuccess ? "Success" : "Failed") }"
						);
					}
					catch (Exception ex)
					{
						Libmiroppb.Log($"Notification failed: {ex.Message}");
					}
				}

				if (workflow.CompletedSuccess)
				{
					workflow.UpdateTimes();
					_mainDataProvider.UpdateWorkflow(workflow);
				}
			}
			catch (Exception ex)
			{
				Libmiroppb.Log($"Error while executing workflow {workflow.Name}: {ex.Message}");
			}
			finally
			{
				workflow.IsRunning = false;
				lock (_runningWorkflowsLock)
				{
					_runningWorkflows.Remove(wfKey);
				}
			}
		}

		/// <summary>
		/// Public wrapper used by the web server to trigger a workflow by id
		/// </summary>
		public Task RunWorkflowById(int id)
		{
			var wf = Workflows.FirstOrDefault(w => w.Id == id);
			if (wf == null)
			{
				Libmiroppb.Log($"RunWorkflowById: workflow {id} not found");
				return Task.CompletedTask;
			}
			// Keep semantics consistent with manual runs — force = true
			return ExecuteWorkflowJobsAndUpdateTimes(wf, true);
		}

		/// <summary>
		/// Public wrapper used by the web server to trigger a job by id
		/// </summary>
		public Task RunJobById(int id)
		{
			var job = AllJobs.FirstOrDefault(j => j.Id == id);
			if (job == null)
			{
				Libmiroppb.Log($"RunJobById: job {id} not found");
				return Task.CompletedTask;
			}
            return RunJobWithIndicator(job);
		}

		private async Task RunJobWithIndicator(Job job)
		{
			try
			{
				job.IsRunning = true;
				await job.ExecuteJob(true);
			}
			finally
			{
				job.IsRunning = false;
			}
			return;
		}

		private async void ExecuteAddNewJob(object a)
		{
			WorkflowWindow win = new();
			win.ShowDialog();
			await LoadAsync();
		}

		internal void InsertNewJob(Job? obj)
		{
			if (obj != null)
				_mainDataProvider.InsertJob(obj);
		}

		private async void ExecuteEditWorkflow(object obj)
		{
			if (SelectedWorkflow != null)
			{
				WorkflowWindow WorkWin = new();
				WorkWin._viewmodel.CurrentWorkflow = SelectedWorkflow;
				WorkWin.ShowDialog();
				Workflow Current = SelectedWorkflow;
                await LoadAsync();
				SelectedWorkflow = Workflows.FirstOrDefault(x => x.Id == Current.Id);
			}
		}

		private static void CheckUpdate()
		{
			Libmiroppb.Log("Checking update");
			AutoUpdater.UpdateMode = Mode.ForcedDownload;
			AutoUpdater.Start(Secrets.UpdateURL);
		}

		private string _SearchField = string.Empty;

		public string SearchField
		{
			get => _SearchField;
			set
			{
               if (_SearchField == value) return;
				_SearchField = value;
				UpdateFilteredWorkflows();

				RaisePropertyChanged();
			}
		}

		private void UpdateFilteredWorkflows()
		{
			FilteredWorkflows.Clear();
			if (string.IsNullOrWhiteSpace(SearchField))
			{
				foreach (var wf in Workflows)
					FilteredWorkflows.Add(wf);
				return;
			}
			var filtered = Workflows.Where(x => x.Name.Contains(SearchField, StringComparison.OrdinalIgnoreCase));
			foreach (Workflow wf in filtered)
				FilteredWorkflows.Add(wf);
		}

		public static ObservableCollection<string> Intervals => new() { "Weeks", "Days", "Hours", "Minutes" };

		private int _SelectedInterval = 3;

		public int SelectedInterval
		{
			get => _SelectedInterval;
			set
			{
				_SelectedInterval = value;
				SelectedWorkflow!.SelectedInterval = (Intervals)SelectedInterval;
				RaisePropertyChanged();
			}
		}

		private string _Var1Text = string.Empty;

		public string Var1Text
		{
			get => _Var1Text;
			set
			{
				_Var1Text = value;
				RaisePropertyChanged();
			}
		}

		private string _Var1 = string.Empty;

		public string Var1
		{
			get => _Var1;
			set
			{
				_Var1 = value;
				if (SelectedJob is File)
					(SelectedJob as File)!.filename = Var1;
				else if (SelectedJob is Stuck)
					(SelectedJob as Stuck)!.Filename = Var1;
				else if (SelectedJob is Script)
					(SelectedJob as Script)!.filename = Var1;
				else if (SelectedJob is API)
					(SelectedJob as API)!.url = Var1;
				else if (SelectedJob is Pause)
					(SelectedJob as Pause)!.seconds = Convert.ToInt32(Var1);

					RaisePropertyChanged();
			}
		}

		private string _Var2Text = string.Empty;

		public string Var2Text
		{
			get => _Var2Text;
			set
			{
				_Var2Text = value;
				RaisePropertyChanged();
			}
		}

		private string _Var2 = string.Empty;

		public string Var2
		{
			get => _Var2;
			set
			{
				_Var2 = value;
				if (SelectedJob is File)
					(SelectedJob as File)!.parameters = Var2;
				else if (SelectedJob is Stuck)
					(SelectedJob as Stuck)!.StuckLongerThanMinutes = int.Parse(Var2);
				else if (SelectedJob is Script)
					(SelectedJob as Script)!.parameters = Var2;
				else if (SelectedJob is API)
					(SelectedJob as API)!.cookies = Var2;

				RaisePropertyChanged();
			}
		}

		private string _Var3Text = string.Empty;

		public string Var3Text
		{
			get => _Var3Text;
			set
			{
				_Var3Text = value;
				RaisePropertyChanged();
			}
		}

		private bool _Var3;

		public bool Var3
		{
			get => _Var3;
			set
			{
				_Var3 = value;
				if (SelectedJob is File)
					(SelectedJob as File)!.restart = Var3;
				else if (SelectedJob is Script)
					(SelectedJob as Script)!.runAsAdmin = Var3;

				RaisePropertyChanged();
			}
		}

		private string _Var4Text = string.Empty;

		public string Var4Text
		{
			get => _Var4Text;
			set
			{
				_Var4Text = value;
				RaisePropertyChanged();
			}
		}

		private bool _Var4;

		public bool Var4
		{
			get => _Var4;
			set
			{
				_Var4 = value;
				if (SelectedJob is File)
					(SelectedJob as File)!.runAsAdmin = Var4;
				else if (SelectedJob is Script)
					(SelectedJob as Script)!.runHidden = Var4;

				RaisePropertyChanged();
			}
		}

		private string _Var5Text = string.Empty;

		public string Var5Text
		{
			get => _Var5Text;
			set
			{
				_Var5Text = value;
				RaisePropertyChanged();
			}
		}

		private string _SelectedVar5 = string.Empty;

		public string SelectedVar5
		{
			get => _SelectedVar5;
			set
			{
				_SelectedVar5 = value;
				if (SelectedJob is Service)
					(SelectedJob as Service)!.ServiceName = SelectedVar5;
				RaisePropertyChanged();
			}
		}

		private List<string> _Var5 = new();

		public List<string> Var5
		{
			get => _Var5;
			set
			{
				_Var5 = value;
				RaisePropertyChanged();
			}
		}

		private bool _Var6;

		public bool Var6
		{
			get => _Var6;
			set
			{
				_Var6 = value;
				RaisePropertyChanged();
			}
		}

		private string _Var6Text = string.Empty;

		public string Var6Text
		{
			get => _Var6Text;
			set
			{
				_Var6Text = value;
				RaisePropertyChanged();
			}
		}

		private string _Var7Text = string.Empty;

		public string Var7Text
		{
			get => _Var7Text;
			set
			{
				_Var7Text = value;
				RaisePropertyChanged();
			}
		}

		private string _Var7 = string.Empty;

		public string Var7
		{
			get => _Var7;
			set
			{
				_Var7 = value;
				if (SelectedJob is API)
					(SelectedJob as API)!.output = Var7;
				else if (SelectedJob is Script)
					(SelectedJob as Script)!.timeoutSeconds = int.Parse(Var7);

				RaisePropertyChanged();
			}
		}

        private string _Var8Text = string.Empty;

        public string Var8Text
        {
            get => _Var8Text;
            set
            {
                _Var8Text = value;
                RaisePropertyChanged();
            }
        }

        private bool _Var8;

        public bool Var8
        {
            get => _Var8;
            set
            {
                _Var8 = value;
                RaisePropertyChanged();
            }
        }

        private Visibility _Var1Visible = Visibility.Hidden;

		public Visibility Var1Visible
		{
			get => _Var1Visible;
			set
			{
				_Var1Visible = value;
				RaisePropertyChanged();
			}
		}
		private Visibility _Var2Visible = Visibility.Hidden;

		public Visibility Var2Visible
		{
			get => _Var2Visible;
			set
			{
				_Var2Visible = value;
				RaisePropertyChanged();
			}
		}
		private Visibility _Var3Visible = Visibility.Hidden;

		public Visibility Var3Visible
		{
			get => _Var3Visible;
			set
			{
				_Var3Visible = value;
				RaisePropertyChanged();
			}
		}
		private Visibility _Var4Visible = Visibility.Hidden;

		public Visibility Var4Visible
		{
			get => _Var4Visible;
			set
			{
				_Var4Visible = value;
				RaisePropertyChanged();
			}
		}
		private Visibility _Var5Visible = Visibility.Hidden;

		public Visibility Var5Visible
		{
			get => _Var5Visible;
			set
			{
				_Var5Visible = value;
				RaisePropertyChanged();
			}
		}

		private Visibility _Var6Visible = Visibility.Hidden;

		public Visibility Var6Visible
		{
			get => _Var6Visible;
			set
			{
				_Var6Visible = value;
				RaisePropertyChanged();
			}
		}

		private Visibility _Var7Visible = Visibility.Hidden;

		public Visibility Var7Visible
		{
			get => _Var7Visible;
			set
			{
				_Var7Visible = value;
				RaisePropertyChanged();
			}
		}

        private Visibility _Var8Visible = Visibility.Hidden;

        public Visibility Var8Visible
        {
            get => _Var8Visible;
            set
            {
                _Var8Visible = value;
                RaisePropertyChanged();
            }
        }

        private bool _RunOnStart;

		public bool RunOnStart
		{
			get => _RunOnStart;
			set
			{
				_RunOnStart = value;
				SelectedWorkflow!.RunOnStart = _RunOnStart;
				RaisePropertyChanged();
			}
		}

		private int _IntervalInMinutes;

		public int IntervalInMinutes
		{
			get => _IntervalInMinutes;
			set
			{
				_IntervalInMinutes = value;
				UpdateIntervalInMinutes();
				RaisePropertyChanged();
			}
		}

		private string _Interval = string.Empty;

		public string Interval
		{
			get => _Interval;
			set
			{
				_Interval = value;
				RaisePropertyChanged();
			}
		}

		private DateTime? _StartDate = DateTime.Now;

		public DateTime? StartDate
		{
			get => _StartDate;
			set
			{
				_StartDate = value;
				SelectedWorkflow!.LastRun = _StartDate!.Value;
				RaisePropertyChanged();
			}
		}

		private string _ShowLastRun = string.Empty;

		public string ShowLastRun
		{
			get => _ShowLastRun;
			set
			{
				_ShowLastRun = value;
				RaisePropertyChanged();
			}
		}

		private string _ShowNextRun = string.Empty;

		public string ShowNextRun
		{
			get => _ShowNextRun;
			set
			{
				_ShowNextRun = value;
				RaisePropertyChanged();
			}
		}


		private bool _IsJobSelected = false;

		public bool IsJobSelected
		{
			get => _IsJobSelected;
			set
			{
				_IsJobSelected = value;
				RaisePropertyChanged();
			}
		}

		private string _ScriptOutput = string.Empty;

		public string ScriptOutput
		{
			get => _ScriptOutput;
			set
			{
				_ScriptOutput = value;
                RaisePropertyChanged();
			}
		}

		private Visibility _ShowScriptOutput = Visibility.Collapsed;

		public Visibility ShowScriptOutput
		{
			get => _ShowScriptOutput;
			set
			{
				_ShowScriptOutput = value;
				RaisePropertyChanged();
			}
		}

		public event EventHandler? ScriptOutputShown;

        private void UpdateScriptOutputDisplay()
        {
            if (SelectedJob is Script script)
            {
                ShowScriptOutput = Visibility.Visible;
                var lines = ScriptOutputStore.GetLines(script.Id);
                ScriptOutput = string.Join("\r\n", lines);
				// Raise event after layout/binding so UI has applied the new ScriptOutput
				try
				{
					var dispatcher = MainWindow?.Dispatcher ?? System.Windows.Application.Current?.Dispatcher;
					if (dispatcher != null)
					{
						dispatcher.BeginInvoke(new Action(() => ScriptOutputShown?.Invoke(this, EventArgs.Empty)), System.Windows.Threading.DispatcherPriority.Background);
					}
					else
					{
						ScriptOutputShown?.Invoke(this, EventArgs.Empty);
					}
				}
				catch { }
            }
            else
            {
                ShowScriptOutput = Visibility.Collapsed;
                ScriptOutput = string.Empty;
            }
        }

    }
}
