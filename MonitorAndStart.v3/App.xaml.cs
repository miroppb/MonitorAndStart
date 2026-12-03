using AutoUpdaterDotNET;
using MonitorAndStart.v3.Data;
using System.Windows;
using System.Windows.Threading;
using Application = System.Windows.Application;
using MessageBox = System.Windows.MessageBox;

namespace MonitorAndStart.v3
{
    public partial class App : Application
    {
        private const int UpdateCheckIntervalMinutes = 60;
        private static Mutex? _singleInstanceMutex;
        private DispatcherTimer? _updateTimer;
        private string? _updateUrl;

        protected override void OnStartup(StartupEventArgs e)
        {
            bool createdNew;
            _singleInstanceMutex = new Mutex(true, @"Global\MonitorAndStart.v3", out createdNew);

            if (!createdNew)
            {
                MessageBox.Show("Monitor and Start v3 is already running.", "Already running",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown();
                return;
            }

            base.OnStartup(e);

            try
            {
                Db.LoadFromDirectory(AppContext.BaseDirectory);
                var envCs = Environment.GetEnvironmentVariable("MAS_DB");
                if (!string.IsNullOrWhiteSpace(envCs))
                    Db.ConnectionString = envCs;
            }
            catch { }

            MainWindow = new MainWindow();
            MainWindow.Show();
            StartUpdateChecks();
        }

        private void StartUpdateChecks()
        {
            _updateUrl = Db.UpdateUrl;
            if (string.IsNullOrWhiteSpace(_updateUrl))
                return;

            if (!Uri.TryCreate(_updateUrl, UriKind.Absolute, out var updateUri)
                || (updateUri.Scheme != Uri.UriSchemeHttp
                    && updateUri.Scheme != Uri.UriSchemeHttps
                    && updateUri.Scheme != Uri.UriSchemeFtp))
            {
                MessageBox.Show("The Updates:Url setting in appsettings.json must be an absolute HTTP, HTTPS, or FTP URL.",
                    "Invalid update URL", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            AutoUpdater.ApplicationExitEvent += AutoUpdater_ApplicationExitEvent;
            _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(UpdateCheckIntervalMinutes) };
            _updateTimer.Tick += (_, _) => CheckForUpdates();
            _updateTimer.Start();
            CheckForUpdates();
        }

        private void CheckForUpdates()
        {
            if (!string.IsNullOrWhiteSpace(_updateUrl))
                AutoUpdater.Start(_updateUrl);
        }

        private async void AutoUpdater_ApplicationExitEvent()
        {
            await Task.Delay(TimeSpan.FromSeconds(2));
            Shutdown();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            _updateTimer?.Stop();
            AutoUpdater.ApplicationExitEvent -= AutoUpdater_ApplicationExitEvent;
            try { _singleInstanceMutex?.ReleaseMutex(); } catch { }
            _singleInstanceMutex?.Dispose();

            System.Diagnostics.Process p = new();
            p = System.Diagnostics.Process.GetProcessesByName("NonAdminLauncher")[0];
            p?.Kill();

            base.OnExit(e);
        }
    }
}
