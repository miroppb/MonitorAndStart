using MonitorAndStart.v3.Enums;
using MonitorAndStart.v3.Jobs;
using MonitorAndStart.v3.Models;
using System;
using System.IO;
using MessageBox = System.Windows.MessageBox;
using System.Windows;
using System.Windows.Input;

namespace MonitorAndStart.v3
{
    public partial class JobEditorWindow : Window
    {
        private Job? _existing;
        public Job? ResultJob { get; private set; }

        public JobEditorWindow() : this(null) { }

        private bool _isInitializing;

        public JobEditorWindow(Job? existing)
        {
            _existing = existing;
            _isInitializing = true;
            try
            {
                InitializeComponent();

                if (existing is not null)
                {
                    Title = "Edit Job";
                    SelectTypeForJob(existing);
                    if (NameBox is not null) NameBox.Text = existing.Name;
                    Populate(existing);
                }
                else
                {
                    if (TypeCombo is not null) TypeCombo.SelectedIndex = 0;
                }
                _isInitializing = false;
                UpdatePanels();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Job editor failed during initialization:\n{ex}", "Job Editor Error");
                throw;
            }
        }

        private void SelectTypeForJob(Job job)
        {
            string wanted = job.Type switch
            {
                JobType.File => "File",
                JobType.Service => "Service",
                JobType.Stuck => "Stuck",
                JobType.Script => "Script",
                JobType.Api => "API",
                JobType.Pause => "Pause",
                _ => "File"
            };

            foreach (var item in TypeCombo.Items)
            {
                if (item is System.Windows.Controls.ComboBoxItem cbi && cbi.Content?.ToString() == wanted)
                {
                    TypeCombo.SelectedItem = item;
                    return;
                }
            }

            if (TypeCombo.Items.Count > 0)
                TypeCombo.SelectedIndex = 0;
        }

        private void SelectType(string typeName)
        {
            var wanted = typeName switch
            {
                nameof(FileJob) => "File",
                nameof(ScriptJob) => "Script",
                nameof(ServiceJob) => "Service",
                nameof(StuckJob) => "Stuck",
                nameof(ApiJob) => "API",
                nameof(PauseJob) => "Pause",
                _ => "File"
            };
            foreach (var item in TypeCombo.Items)
            {
                if (item is System.Windows.Controls.ComboBoxItem cbi && cbi.Content?.ToString() == wanted)
                {
                    TypeCombo.SelectedItem = item;
                    break;
                }
            }
        }

        private void TypeCombo_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (!_isInitializing && _existing is not null)
                ConvertExistingJobToSelectedType();

            UpdatePanels();
        }

        private void ConvertExistingJobToSelectedType()
        {
            if (_existing is null) return;

            try
            {
            string oldType = TypeToContent(_existing.GetType().Name);
            string? newType = (TypeCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString();
            if (string.IsNullOrWhiteSpace(newType) || newType == oldType) return;

            // Preserve the name from the editor if it was changed. Other values are
            // taken from the original job to avoid relying on controls that may not
            // have been initialized yet.
            var job = _existing!;
            string name = string.IsNullOrWhiteSpace(NameBox?.Text) ? job.Name : NameBox.Text.Trim();
            Job converted = newType switch
            {
                "File" => new FileJob
                {
                    Name = name,
                    FileName = FileNameFor(job),
                    Parameters = ParametersFor(job),
                    Restart = false,
                    RunAsAdmin = RunAsAdminFor(job),
                    RunOnce = RunOnceFor(job),
                    ConsoleApp = false
                },
                "Script" => new ScriptJob
                {
                    Name = name,
                    FileName = FileNameFor(job),
                    Parameters = ParametersFor(job),
                    RunAsAdmin = RunAsAdminFor(job),
                    RunHidden = false,
                    RunOnce = RunOnceFor(job),
                    TimeoutSeconds = TimeoutFor(job)
                },
                "Service" => new ServiceJob { Name = name, ServiceName = ServiceNameFor(job) },
                "Stuck" => new StuckJob { Name = name, FileName = FileNameFor(job), StuckLongerThanMinutes = MinutesFor(job) },
                "API" => new ApiJob { Name = name, Url = UrlFor(job), Cookies = CookiesFor(job), Output = OutputFor(job), NotifyOnFailureButComplete = false },
                "Pause" => new PauseJob { Name = name, Seconds = SecondsFor(job) },
                _ => job
            };

            converted.Id = job.Id;
            converted.PcName = job.PcName;
            converted.Enabled = job.Enabled;
            converted.Description = DescriptionBox?.Text ?? job.Description;
            _existing = converted;
            Populate(_existing);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Unable to switch job type: {ex.Message}");
            }
        }

        private static string TypeToContent(string typeName) => typeName switch
        {
            nameof(FileJob) => "File",
            nameof(ScriptJob) => "Script",
            nameof(ServiceJob) => "Service",
            nameof(StuckJob) => "Stuck",
            nameof(ApiJob) => "API",
            nameof(PauseJob) => "Pause",
            _ => "File"
        };

        private static string FileNameFor(Job job) => job switch
        {
            FileJob f => f.FileName,
            ScriptJob s => s.FileName,
            StuckJob st => st.FileName,
            _ => PrimaryValue(job)
        };

        private static string ParametersFor(Job job) => job switch
        {
            FileJob f => f.Parameters,
            ScriptJob s => s.Parameters,
            _ => string.Empty
        };

        private static bool RunAsAdminFor(Job job) => job switch
        {
            FileJob f => f.RunAsAdmin,
            ScriptJob s => s.RunAsAdmin,
            _ => false
        };

        private static bool RunOnceFor(Job job) => job switch
        {
            FileJob f => f.RunOnce,
            ScriptJob s => s.RunOnce,
            _ => false
        };

        private static int TimeoutFor(Job job) => job is ScriptJob s ? s.TimeoutSeconds : 0;
        private static string ServiceNameFor(Job job) => job is ServiceJob sv ? sv.ServiceName : PrimaryValue(job);
        private static int MinutesFor(Job job) => job is StuckJob st ? st.StuckLongerThanMinutes : 5;
        private static string UrlFor(Job job) => job is ApiJob a ? a.Url : PrimaryValue(job);
        private static string CookiesFor(Job job) => job is ApiJob a ? a.Cookies : string.Empty;
        private static string OutputFor(Job job) => job is ApiJob a ? a.Output : string.Empty;
        private static int SecondsFor(Job job) => job is PauseJob p ? p.Seconds : int.TryParse(PrimaryValue(job), out var v) ? v : 0;

        private static string PrimaryValue(Job job) => job switch
        {
            FileJob f => f.FileName,
            ScriptJob s => s.FileName,
            ServiceJob sv => sv.ServiceName,
            StuckJob st => st.FileName,
            ApiJob a => a.Url,
            PauseJob p => p.Seconds.ToString(),
            _ => string.Empty
        };

        private void UpdatePanels()
        {
            var type = (TypeCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString();
            if (FilePanel != null) FilePanel.Visibility = type == "File" ? Visibility.Visible : Visibility.Collapsed;
            if (ScriptPanel != null) ScriptPanel.Visibility = type == "Script" ? Visibility.Visible : Visibility.Collapsed;
            if (ServicePanel != null) ServicePanel.Visibility = type == "Service" ? Visibility.Visible : Visibility.Collapsed;
            if (StuckPanel != null) StuckPanel.Visibility = type == "Stuck" ? Visibility.Visible : Visibility.Collapsed;
            if (ApiPanel != null) ApiPanel.Visibility = type == "API" ? Visibility.Visible : Visibility.Collapsed;
            if (PausePanel != null) PausePanel.Visibility = type == "Pause" ? Visibility.Visible : Visibility.Collapsed;
        }

        private void Populate(Job job)
        {
            if (DescriptionBox is not null) DescriptionBox.Text = job.Description ?? string.Empty;
            switch (job)
            {
                case FileJob f:
                    if (FileFileNameBox is not null) FileFileNameBox.Text = f.FileName;
                    if (FileParametersBox is not null) FileParametersBox.Text = f.Parameters;
                    if (FileRestartBox is not null) FileRestartBox.IsChecked = f.Restart;
                    if (FileRunAsAdminBox is not null) FileRunAsAdminBox.IsChecked = f.RunAsAdmin;
                    if (FileRunOnceBox is not null) FileRunOnceBox.IsChecked = f.RunOnce;
                    if (FileConsoleAppBox is not null) FileConsoleAppBox.IsChecked = f.ConsoleApp;
                    break;
                case ScriptJob s:
                    if (ScriptFileNameBox is not null) ScriptFileNameBox.Text = s.FileName;
                    if (ScriptParametersBox is not null) ScriptParametersBox.Text = s.Parameters;
                    if (ScriptRunAsAdminBox is not null) ScriptRunAsAdminBox.IsChecked = s.RunAsAdmin;
                    if (ScriptRunHiddenBox is not null) ScriptRunHiddenBox.IsChecked = s.RunHidden;
                    if (ScriptRunOnceBox is not null) ScriptRunOnceBox.IsChecked = s.RunOnce;
                    if (ScriptTimeoutBox is not null) ScriptTimeoutBox.Text = s.TimeoutSeconds.ToString();
                    break;
                case ServiceJob sv:
                    if (ServiceNameBox is not null) ServiceNameBox.Text = sv.ServiceName;
                    break;
                case StuckJob st:
                    if (StuckFileNameBox is not null) StuckFileNameBox.Text = st.FileName;
                    if (StuckMinutesBox is not null) StuckMinutesBox.Text = st.StuckLongerThanMinutes.ToString();
                    break;
                case ApiJob a:
                    if (ApiUrlBox is not null) ApiUrlBox.Text = a.Url;
                    if (ApiCookiesBox is not null) ApiCookiesBox.Text = a.Cookies;
                    if (ApiOutputBox is not null) ApiOutputBox.Text = a.Output;
                    if (ApiNotifyOnFailureBox is not null) ApiNotifyOnFailureBox.IsChecked = a.NotifyOnFailureButComplete;
                    break;
                case PauseJob p:
                    if (PauseSecondsBox is not null) PauseSecondsBox.Text = p.Seconds.ToString();
                    break;
            }
        }

        private void Ok_Click(object sender, RoutedEventArgs e)
        {
            var name = NameBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(name)) { MessageBox.Show("Enter a name."); return; }

            var type = (TypeCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString();

            if (_existing != null)
            {
                _existing.Name = name;
                _existing.Description = DescriptionBox?.Text ?? string.Empty;
                bool ok = ApplyToExisting(_existing, type);
                if (!ok) return;
                ResultJob = _existing;
                DialogResult = true;
                Close();
                return;
            }

            Job? job = Create(type, name);
            if (job is null) return;
            job.Description = DescriptionBox?.Text ?? string.Empty;
            ResultJob = job;
            DialogResult = true;
            Close();
        }

        private bool ApplyToExisting(Job job, string? type)
        {
            switch (job)
            {
                case FileJob f:
                    f.FileName = FileFileNameBox?.Text?.Trim() ?? f.FileName;
                    f.Parameters = FileParametersBox?.Text ?? f.Parameters;
                    f.Restart = FileRestartBox?.IsChecked == true;
                    f.RunAsAdmin = FileRunAsAdminBox?.IsChecked == true;
                    f.RunOnce = FileRunOnceBox?.IsChecked == true;
                    f.ConsoleApp = FileConsoleAppBox?.IsChecked == true;
                    break;
                case ScriptJob s:
                    s.FileName = ScriptFileNameBox?.Text?.Trim() ?? s.FileName;
                    s.Parameters = ScriptParametersBox?.Text ?? s.Parameters;
                    s.RunAsAdmin = ScriptRunAsAdminBox?.IsChecked == true;
                    s.RunHidden = ScriptRunHiddenBox?.IsChecked == true;
                    s.RunOnce = ScriptRunOnceBox?.IsChecked == true;
                    if (string.IsNullOrWhiteSpace(ScriptTimeoutBox?.Text) || int.TryParse(ScriptTimeoutBox.Text, out var sec))
                    {
                        if (int.TryParse(ScriptTimeoutBox?.Text ?? string.Empty, out var parsed)) s.TimeoutSeconds = parsed;
                    }
                    else
                    {
                        MessageBox.Show("Timeout must be a number.");
                        return false;
                    }
                    break;
                case ServiceJob sv:
                    sv.ServiceName = ServiceNameBox?.Text?.Trim() ?? sv.ServiceName;
                    break;
                case StuckJob st:
                    st.FileName = StuckFileNameBox?.Text?.Trim() ?? st.FileName;
                    if (string.IsNullOrWhiteSpace(StuckMinutesBox?.Text) || int.TryParse(StuckMinutesBox.Text, out var mins))
                    {
                        if (int.TryParse(StuckMinutesBox?.Text ?? string.Empty, out var parsed)) st.StuckLongerThanMinutes = parsed;
                    }
                    else
                    {
                        MessageBox.Show("Minutes must be a number.");
                        return false;
                    }
                    break;
                case ApiJob a:
                    a.Url = ApiUrlBox?.Text?.Trim() ?? a.Url;
                    a.Cookies = ApiCookiesBox?.Text ?? a.Cookies;
                    a.Output = ApiOutputBox?.Text ?? a.Output;
                    a.NotifyOnFailureButComplete = ApiNotifyOnFailureBox?.IsChecked == true;
                    break;
                case PauseJob p:
                    if (string.IsNullOrWhiteSpace(PauseSecondsBox?.Text) || int.TryParse(PauseSecondsBox.Text, out var seconds))
                    {
                        if (int.TryParse(PauseSecondsBox?.Text ?? string.Empty, out var parsed)) p.Seconds = parsed;
                    }
                    else
                    {
                        MessageBox.Show("Seconds must be a number.");
                        return false;
                    }
                    break;
            }
            return true;
        }

        private Job? Create(string? type, string name)
        {
            switch (type)
            {
                case "File":
                    return new FileJob
                    {
                        Name = name,
                        FileName = FileFileNameBox.Text.Trim(),
                        Parameters = FileParametersBox.Text,
                        Restart = FileRestartBox.IsChecked == true,
                        RunAsAdmin = FileRunAsAdminBox.IsChecked == true,
                        RunOnce = FileRunOnceBox.IsChecked == true,
                        ConsoleApp = FileConsoleAppBox.IsChecked == true
                    };
                case "Script":
                    if (!int.TryParse(ScriptTimeoutBox.Text, out var sec)) sec = 0;
                    return new ScriptJob
                    {
                        Name = name,
                        FileName = ScriptFileNameBox.Text.Trim(),
                        Parameters = ScriptParametersBox.Text,
                        RunAsAdmin = ScriptRunAsAdminBox.IsChecked == true,
                        RunHidden = ScriptRunHiddenBox.IsChecked == true,
                        RunOnce = ScriptRunOnceBox.IsChecked == true,
                        TimeoutSeconds = sec
                    };
                case "Service":
                    return new ServiceJob { Name = name, ServiceName = ServiceNameBox.Text.Trim() };
                case "Stuck":
                    if (!int.TryParse(StuckMinutesBox.Text, out var mins)) mins = 5;
                    return new StuckJob { Name = name, FileName = StuckFileNameBox.Text.Trim(), StuckLongerThanMinutes = mins };
                case "API":
                    return new ApiJob
                    {
                        Name = name,
                        Url = ApiUrlBox.Text.Trim(),
                        Cookies = ApiCookiesBox.Text,
                        Output = ApiOutputBox.Text,
                        NotifyOnFailureButComplete = ApiNotifyOnFailureBox.IsChecked == true
                    };
                case "Pause":
                    if (!int.TryParse(PauseSecondsBox.Text, out var seconds)) { MessageBox.Show("Seconds must be a number."); return null; }
                    return new PauseJob { Name = name, Seconds = seconds };
                default:
                    MessageBox.Show("Select a job type.");
                    return null;
            }
        }

        private void FileFileNameBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount != 2) return;
            BrowseForFile(FileFileNameBox);
            e.Handled = true;
        }

        private void ScriptFileNameBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount != 2) return;
            BrowseForFile(ScriptFileNameBox);
            e.Handled = true;
        }

        private static void BrowseForFile(System.Windows.Controls.TextBox box)
        {
            if (box is null) return;
            var current = box.Text?.Trim() ?? string.Empty;

            string? initialDirectory = null;
            string? fileName = null;
            if (!string.IsNullOrWhiteSpace(current))
            {
                try
                {
                    fileName = Path.GetFileName(current);
                    var dir = Path.GetDirectoryName(current);
                    if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                        initialDirectory = dir;
                    else if (Directory.Exists(current))
                        initialDirectory = current;
                }
                catch { }
            }

            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Select file",
                Filter = "All files (*.*)|*.*",
                CheckFileExists = false,
                Multiselect = false
            };
            if (!string.IsNullOrWhiteSpace(initialDirectory))
                dlg.InitialDirectory = initialDirectory;
            if (!string.IsNullOrWhiteSpace(fileName))
                dlg.FileName = fileName;

            if (dlg.ShowDialog() == true)
                box.Text = dlg.FileName;
        }

        private void MarkdownH1_Click(object sender, RoutedEventArgs e) => PrefixLine("# ");
        private void MarkdownH2_Click(object sender, RoutedEventArgs e) => PrefixLine("## ");
        private void MarkdownH3_Click(object sender, RoutedEventArgs e) => PrefixLine("### ");
        private void MarkdownBullet_Click(object sender, RoutedEventArgs e) => PrefixLine("- ");
        private void MarkdownNumbered_Click(object sender, RoutedEventArgs e) => PrefixLine("1. ");
        private void MarkdownQuote_Click(object sender, RoutedEventArgs e) => PrefixLine("> ");

        private void MarkdownBold_Click(object sender, RoutedEventArgs e) => WrapSelection("**", "**", "bold text");
        private void MarkdownItalic_Click(object sender, RoutedEventArgs e) => WrapSelection("*", "*", "italic text");
        private void MarkdownCode_Click(object sender, RoutedEventArgs e) => WrapSelection("`", "`", "code");
        private void MarkdownLink_Click(object sender, RoutedEventArgs e) => WrapSelection("[", "](https://)", "link text");
        private void MarkdownRule_Click(object sender, RoutedEventArgs e) => InsertAtCaret("\n---\n");

        private void PrefixLine(string prefix)
        {
            int caret = DescriptionBox.SelectionStart;
            int lineStart = DescriptionBox.Text.LastIndexOf('\n', Math.Max(0, caret - 1)) + 1;
            DescriptionBox.Text = DescriptionBox.Text.Insert(lineStart, prefix);
            DescriptionBox.SelectionStart = caret + prefix.Length;
            DescriptionBox.Focus();
        }

        private void WrapSelection(string open, string close, string placeholder)
        {
            int start = DescriptionBox.SelectionStart;
            int length = DescriptionBox.SelectionLength;
            string selected = length > 0 ? DescriptionBox.Text.Substring(start, length) : placeholder;
            DescriptionBox.Text = DescriptionBox.Text.Remove(start, length).Insert(start, open + selected + close);
            DescriptionBox.SelectionStart = start + open.Length;
            DescriptionBox.SelectionLength = selected.Length;
            DescriptionBox.Focus();
        }

        private void InsertAtCaret(string text)
        {
            int start = DescriptionBox.SelectionStart;
            int length = DescriptionBox.SelectionLength;
            DescriptionBox.Text = DescriptionBox.Text.Remove(start, length).Insert(start, text);
            DescriptionBox.SelectionStart = start + text.Length;
            DescriptionBox.Focus();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}