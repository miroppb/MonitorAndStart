using MonitorAndStart.v3.Data;
using MonitorAndStart.v3.Models;
using System;
using MessageBox = System.Windows.MessageBox;
using System.Windows;

namespace MonitorAndStart.v3
{
    public partial class SettingsWindow : Window
    {
        private readonly MySqlSettingsRepository _repo;
        private Settings? _current;
        public Settings? ResultSettings { get; private set; }

        public SettingsWindow(MySqlSettingsRepository repo)
        {
            _repo = repo;
            InitializeComponent();
            Loaded += async (_, _) => await LoadAsync();
        }

        private async Task LoadAsync()
        {
            _current = await _repo.GetAsync(Environment.MachineName);
            if (_current is null)
            {
                _current = new Settings { PcName = Environment.MachineName, WebUsername = "admin", WebPassword = "monitor" };
            }

            foreach (var item in NotificationEngineCombo.Items)
            {
                if (item is System.Windows.Controls.ComboBoxItem cbi && cbi.Content?.ToString() == (_current.NotificationEngine ?? "None"))
                {
                    NotificationEngineCombo.SelectedItem = item;
                    break;
                }
            }
            if (NotificationEngineCombo.SelectedItem is null && NotificationEngineCombo.Items.Count > 0)
                NotificationEngineCombo.SelectedIndex = 0;

            ApiChannelBox.Text = _current.ApiChannel ?? string.Empty;
            ConsoleCombo.SelectedIndex = _current.Console ?? 0;
            RunServerBox.IsChecked = _current.RunServer;
            ServerPortBox.Text = (_current.ServerPort > 0 ? _current.ServerPort : 5000).ToString();
            WebUsernameBox.Text = string.IsNullOrWhiteSpace(_current.WebUsername) ? "admin" : _current.WebUsername;
            WebPasswordBox.Text = string.IsNullOrWhiteSpace(_current.WebPassword) ? "monitor" : _current.WebPassword;
            StartHiddenInTrayBox.IsChecked = StartupPreferencesStore.Load().StartHiddenInTray;
        }

        private async void Save_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var engine = (NotificationEngineCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "None";
                if (engine == "None") engine = string.Empty;

                if (!int.TryParse(ServerPortBox.Text, out var port) || port <= 0) port = 5000;
                if (!int.TryParse(ConsoleCombo.SelectedIndex.ToString(), out var console)) console = 0;

                var save = _current ?? new Settings { PcName = Environment.MachineName };
                save.NotificationEngine = engine;
                save.ApiChannel = ApiChannelBox.Text.Trim();
                save.Console = console;
                save.RunServer = RunServerBox.IsChecked == true;
                save.ServerPort = port;
                save.WebUsername = WebUsernameBox.Text.Trim();
                save.WebPassword = WebPasswordBox.Text;

                ResultSettings = await _repo.SaveAsync(save);
                StartupPreferencesStore.Save(new StartupPreferences
                {
                    StartHiddenInTray = StartHiddenInTrayBox.IsChecked == true
                });
                DialogResult = true;
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to save settings: {ex.Message}");
            }
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}