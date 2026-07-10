using miroppb;
using MonitorAndStart.v2.Data;
using MonitorAndStart.v2.Models;
using MonitorAndStart.v2.ViewModel;
using System;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace MonitorAndStart.v2
{
    /// <summary>
    /// Interaction logic for MainWindow.xaml
    /// </summary>
    public partial class MainWindow : Window
    {
        private readonly MainViewModel _viewModel;

        public MainWindow()
        {
            InitializeComponent();
            Libmiroppb.ConfigureLogger(Secrets.LogHostName, "MonitorAndStart2", Assembly.GetEntryAssembly()!.GetName().Version?.ToString());
            Libmiroppb.Log($"Welcome to Monitor and Start 2. v{Assembly.GetEntryAssembly()!.GetName().Version}");
            Title = $"Monitor and Start 2 v.{Assembly.GetEntryAssembly()!.GetName().Version}";
            bool ShowTbi = true;
            if (Environment.GetCommandLineArgs().Length > 1)
            {
                if (Environment.GetCommandLineArgs()[1] == "--silent")
                    ShowTbi = false;
            }

            _viewModel = new MainViewModel(new MainDataProvider(), new NotificationProvider(), this, ShowTbi);
            DataContext = _viewModel;

            ContentRendered += MainWindow_ContentRendered;
            TxtVar1.AddHandler(MouseLeftButtonDownEvent, new MouseButtonEventHandler(TxtVar1_MouseLeftButtonDown), true);
            _viewModel.ClosingRequest += (sender, e) => Close();
            StateChanged += MainWindow_StateChanged;
            _viewModel.ScriptOutputShown += (sender, e) =>
            {
                ScriptOutputTextBox.Focus();
                ScriptOutputTextBox.CaretIndex = ScriptOutputTextBox.Text.Length;
                ScriptOutputTextBox.ScrollToEnd();
            };
        }

        private async void MainWindow_ContentRendered(object? sender, EventArgs e)
        {
            StartupConfirmed = true;
            await _viewModel.LoadAsync();
            _viewModel.ExecuteTasks(true);
            Closing += MainWindow_Closing;
            await Task.Delay(1000);
            Hide();
        }

        private void MainWindow_StateChanged(object? sender, System.EventArgs e)
        {
            if (WindowState == WindowState.Minimized)
                Hide();
        }

        private void TxtVar1_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            // existing file picker logic intentionally left commented for now
        }

        private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            Libmiroppb.Log("Application closing");
            _viewModel.tbi.Dispose();
        }

        private bool isHandled = false;

        public bool StartupConfirmed { get; private set; }

        private async void TreeViewItem_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (isHandled)
            {
                // Reset the flag and return to prevent further handling
                isHandled = false;
                return;
            }

            if (sender is TreeViewItem item)
            {
                if (item.DataContext is Workflow workflow)
                {
                    // Handle double-click on Workflow
                    WorkflowWindow window = new();
                    window._viewmodel.CurrentWorkflow = workflow;
                    window.ShowDialog();
                    await _viewModel.LoadAsync();
                }
                else if (item.DataContext is Job job)
                {
                    // Not handling this right now
                }

                // Mark the event as handled to prevent it from bubbling up
                e.Handled = true;
                isHandled = true;
            }
        }

        // New: run buttons on UI call these to trigger appropriate VM methods
        private void WorkflowRunButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (DataContext is MainViewModel vm && vm.SelectedWorkflow != null)
                {
                    _ = vm.RunWorkflowById(vm.SelectedWorkflow.Id);
                }
            }
            catch (Exception ex)
            {
                Libmiroppb.Log($"WorkflowRunButton_Click error: {ex.Message}");
            }
        }

        private void JobRunButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (sender is Button btn && btn.DataContext is Job job)
                {
                    if (DataContext is MainViewModel vm)
                    {
                        _ = vm.RunJobById(job.Id);
                        //need to check if script and set focus
                        if (job is Script)
                        {
                            ScriptOutputTextBox.Focus();
                            ScriptOutputTextBox.CaretIndex = ScriptOutputTextBox.Text.Length;
                            ScriptOutputTextBox.ScrollToEnd();
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Libmiroppb.Log($"JobRunButton_Click error: {ex.Message}");
            }
        }

        // Allow mouse wheel scrolling when pointer is over the listbox items
        private void WorkflowListBox_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (sender is ListBox lb)
            {
                var sv = FindVisualChild<ScrollViewer>(lb);
                if (sv != null)
                {
                    sv.ScrollToVerticalOffset(sv.VerticalOffset - e.Delta / 3.0);
                    e.Handled = true;
                }
            }
        }

        private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
        {
            if (parent == null) return null;
            int count = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T t) return t;
                var result = FindVisualChild<T>(child);
                if (result != null) return result;
            }
            return null;
        }

        private void ClearSearch_Click(object sender, RoutedEventArgs e)
        {
            if (_viewModel != null)
                _viewModel.SearchField = string.Empty;
            TxtSearch.Focus();
        }

        private void SearchField_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                if (_viewModel != null)
                    _viewModel.SearchField = string.Empty;
                TxtSearch.Focus();
                e.Handled = true; // prevent bubbling
            }

        }
    }
}
