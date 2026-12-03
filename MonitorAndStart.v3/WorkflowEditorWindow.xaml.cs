using MonitorAndStart.v3.Data;
using MonitorAndStart.v3.Engine;
using MonitorAndStart.v3.Enums;
using MonitorAndStart.v3.Helpers;
using MonitorAndStart.v3.Jobs;
using MonitorAndStart.v3.Models;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;

namespace MonitorAndStart.v3
{
    public partial class WorkflowEditorWindow : Window
    {
    
        private readonly MySqlWorkflowRepository _workflowRepo;
        private readonly MySqlSettingsRepository _settingsRepo = new();
        private readonly WorkflowEngine _engine;
        private Workflow _workflow = new();
        private bool _isSaving;
        private readonly ObservableCollection<WorkflowNode> _nodes = new();
        private List<Job> _jobs = new();
        private WorkflowNode? _selectedNode;
        private WorkflowNode? _pendingSource;
        private string? _pendingOutcome;
        private const string ConnectionDragFormat = "MonitorAndStart.WorkflowConnection";
        private ConnectionDragData? _dragConnection;
        private ConnectionReference? _selectedConnection;
        private Point _portDragStart;
        private bool _portDragActive;
        private bool _portDragStarted;
        private bool _manualConnectionDrag;
        private System.Windows.Shapes.Path? _dragPreviewPath;
        private WorkflowNode? _dragSourceNode;
        private string? _dragOutcome;
        private Border? _paletteDragPreview;
        private Point _jobDragStart;
        private Job? _selectedJob;
        private bool _updatingJobEnabled;
        private bool _dragging;
        private WorkflowNode? _dragNode;
        private Point _dragOffset;
        private const double GridSpacing = 20;
        private const double NodeWidth = 180;
        private const double NodeHeight = 35; // Logical 35px placement; tall nodes render 5px above and below.
        private const double TallNodeHeight = 45;
        // Dot size and vertical gap between output dots. Adjust these to change port size/spacing.
        private const double DotSize = 8;
        private const double DotGap = 3;
        private const double RowHeight = DotSize + DotGap; // 11
        // Port centers relative to the node's outer top-left corner. These match the
        // overlay Canvas in the node template (input shares the middle row).
        private const double InputPortCenterY = 6.5 + RowHeight; // 17.5
        private const double FirstOutputCenterY = 6.5;
        private const double PortHitRadius = 18;

        public WorkflowEditorWindow(MySqlWorkflowRepository workflowRepo, WorkflowEngine engine, int? workflowId)
        {
            _workflowRepo = workflowRepo;
            _engine = engine;
            _workflowId = workflowId;
            InitializeComponent();
            NodesItems.ItemsSource = _nodes;
            DesignerGrid.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent,
                new MouseButtonEventHandler(Designer_PreviewMouseLeftButtonDown), true);
            DesignerGrid.AddHandler(UIElement.PreviewMouseMoveEvent,
                new MouseEventHandler(Designer_PreviewMouseMove), true);
            DesignerGrid.AddHandler(UIElement.PreviewMouseLeftButtonUpEvent,
                new MouseButtonEventHandler(Designer_MouseLeftButtonUp), true);
            _nodes.CollectionChanged += (_, _) => { UpdateNodeNames(); RefreshConnections(); };
            Loaded += async (_, _) => await LoadAsync();
        }

        private int? _workflowId;

        private async Task LoadAsync()
        {
            _jobs = new List<Job>
            {
                new PauseJob { Id = -1, Name = "Inject", Enabled = true, Seconds = 0 },
                new FileJob { Name = "File", Enabled = true },
                new ScriptJob { Name = "Script", Enabled = true },
                new ServiceJob { Name = "Service", Enabled = true },
                new StuckJob { Name = "Stuck", Enabled = true, StuckLongerThanMinutes = 5 },
                new ApiJob { Name = "API", Enabled = true },
                new PauseJob { Name = "Pause", Enabled = true, Seconds = 5 }
            };
            RefreshJobPalette();

            if (_workflowId.HasValue)
            {
                var wf = await _workflowRepo.GetAsync(_workflowId.Value);
                if (wf is not null) _workflow = wf;
            }
            else
            {
                _workflow = new Workflow { Name = "New workflow", Nodes = new(), Enabled = true, StartNodeId = null, Schedule = new WorkflowSchedule { Kind = ScheduleKind.ManualOnly, Interval = TimeSpan.FromMinutes(5) } };
                _workflowId = null;
            }

            WorkflowNameBox.Text = _workflow.Name;
            LoadScheduleControls(_workflow.Schedule, _workflow.RunOnStart);
            NotifyBox.IsChecked = _workflow.Notify;
            _selectedNode = null;
            ClearSelection();
            _pendingSource = null;
            _pendingOutcome = null;
            _nodes.Clear();
            foreach (var n in _workflow.Nodes) _nodes.Add(n);

            // Migrate legacy nodes that reference a job by name but have no JobJson/JobId.
            foreach (var node in _nodes)
            {
                if (node.IsInject) continue;
                if (string.IsNullOrEmpty(node.JobJson) && !node.JobId.HasValue && !string.IsNullOrWhiteSpace(node.Name))
                {
                    var job = _jobs.FirstOrDefault(candidate => candidate.Name == node.Name);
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

            UpdateNodeNames();

            int index = 0;
            foreach (var node in _nodes.Where(node => node.X == 0 && node.Y == 0))
            {
                node.X = 40 + (index % 4) * 240;
                node.Y = 40 + (index / 4) * 160;
                index++;
            }
            foreach (var node in _nodes)
            {
                node.X = SnapToGrid(node.X);
                node.Y = SnapToGrid(node.Y);
            }

            if (_selectedNode is null && _nodes.Count > 0) SelectNode(_nodes[0]);
            RefreshConnections();
            Status($"Loaded {(_workflow.Id > 0 ? _workflow.Name : "new workflow")} with {_nodes.Count} nodes.");
        }

        private void SelectNode(WorkflowNode node)
        {
            _selectedNode = node;
            _selectedConnection = null;
            PropertyPanel.DataContext = node;
            var job = ResolveJob(node);
            _updatingJobEnabled = true;
            if (node.IsInject)
            {
                JobEnabledBox.IsChecked = true;
                JobEnabledBox.IsEnabled = false;
            }
            else
            {
                JobEnabledBox.IsChecked = node.IsJobEnabled;
                JobEnabledBox.IsEnabled = job is not null;
            }
            _updatingJobEnabled = false;

            string description = node.IsInject
                ? "*Inject node — no job attached.*"
                : string.IsNullOrWhiteSpace(job?.Description)
                    ? "*No description yet. Add one in the Job Editor.*"
                    : job.Description;
            DescriptionViewer.Document = MarkdownRenderer.Render(description);
        }

        private static Job? ResolveJob(WorkflowNode node)
        {
            if (node.Job is not null) return node.Job;
            if (!node.JobType.HasValue) return null;
            return JobSerializer.Deserialize(node.JobType.Value, node.Name, node.IsJobEnabled,
                Environment.MachineName, node.JobJson);
        }

        private void ClearSelection()
        {
            PropertyPanel.DataContext = null;
            DescriptionViewer.Document = MarkdownRenderer.Render("*Select a node to see its job description.*");
        }

        private void UpdateNodeNames()
        {
            foreach (var node in _nodes)
            {
                if (node.IsInject)
                {
                    node.Name = "Inject";
                    node.IsJobEnabled = true;
                    node.JobType = null;
                    node.JobTypeIcon = "\uE768";
                    continue;
                }
                if (node.Job is null && node.JobType.HasValue)
                    node.Job = JobSerializer.Deserialize(node.JobType.Value, node.Name, node.IsJobEnabled, Environment.MachineName, node.JobJson);
                var job = node.Job;
                if (string.IsNullOrWhiteSpace(node.Name) && job is not null) node.Name = job.Name;
                if (string.IsNullOrWhiteSpace(node.Name)) node.Name = node.JobType?.ToString() ?? "Node";
                node.IsJobEnabled = job?.Enabled ?? node.IsJobEnabled;
                node.JobType = node.JobType ?? job?.Type;
                node.JobTypeIcon = node.JobType switch
                {
                    JobType.File => "\uE7C3",
                    JobType.Service => "\uE9F5",
                    JobType.Stuck => "\uE7BA",
                    JobType.Script => "\uE756",
                    JobType.Api => "\uE774",
                    JobType.Pause => "\uE769",
                    _ => "\uE770"
                };
            }
        }

        private void RefreshJobPalette()
        {
            var search = JobSearchBox.Text.Trim();
            JobPalette.ItemsSource = _jobs.Where(job =>
                string.IsNullOrWhiteSpace(search)
                || job.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                || job.Id.ToString(CultureInfo.CurrentCulture).Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        private void JobSearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            RefreshJobPalette();
        }

        private void JobPalette_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            _selectedJob = JobPalette.SelectedItem as Job;
        }

        private void RefreshConnections()
        {
            ConnectionCanvas.Children.Clear();
            foreach (var node in _nodes)
            {
                AddConnection(node, node.NextOnSuccess, Brushes.LimeGreen, 0);
                AddConnection(node, node.NextOnFailure, Brushes.OrangeRed, 1);
                AddConnection(node, node.NextAlways, Brushes.DodgerBlue, 2);
            }
            UpdateCanvasSize();
        }

        private void UpdateCanvasSize()
        {
            double width = 900;
            double height = 600;
            foreach (var node in _nodes)
            {
                width = Math.Max(width, node.X + NodeWidth + 260);
                height = Math.Max(height, node.Y + (node.IsInject || node.JobType == JobType.Pause ? NodeHeight : TallNodeHeight) + 260);
            }
            DesignerGrid.Width = width;
            DesignerGrid.Height = height;
            NodesItems.Width = width;
            NodesItems.Height = height;
            ConnectionCanvas.Width = width;
            ConnectionCanvas.Height = height;
        }

        private void AddConnection(WorkflowNode from, string? targetId, Brush brush, int outputIndex)
        {
            if (string.IsNullOrWhiteSpace(targetId)) return;
            var target = _nodes.FirstOrDefault(node => node.Id == targetId);
            if (target is null || target.Id == from.Id) return;

            var start = GetOutputPortCenter(from, outputIndex);
            var end = GetInputPortCenter(target);
            var geometry = BuildConnectionGeometry(start, end);
            var connection = new ConnectionReference(from, target, GetOutcome(outputIndex));
            bool selected = _selectedConnection?.Matches(connection) == true;
              // Node-RED draws separate outline and colored wire paths. The outline
              // keeps crossing and closely stacked wires legible on dark canvases.
              ConnectionCanvas.Children.Add(new System.Windows.Shapes.Path
              {
                  Data = geometry,
                  Stroke = Brushes.Black,
                  Opacity = 0.75,
                  StrokeThickness = selected ? 7 : 5.5,
                  StrokeLineJoin = PenLineJoin.Round,
                  StrokeStartLineCap = PenLineCap.Round,
                  StrokeEndLineCap = PenLineCap.Round,
                  IsHitTestVisible = false
              });
              ConnectionCanvas.Children.Add(new System.Windows.Shapes.Path
              {
                  Data = geometry,
                  Stroke = selected ? Brushes.White : brush,
                  StrokeThickness = selected ? 4 : 3,
                  StrokeLineJoin = PenLineJoin.Round,
                  StrokeStartLineCap = PenLineCap.Round,
                  StrokeEndLineCap = PenLineCap.Round,
                  IsHitTestVisible = false
              });
            var hitTarget = new System.Windows.Shapes.Path
            {
                Data = geometry,
                Stroke = Brushes.Transparent,
                StrokeThickness = 14,
                IsHitTestVisible = true,
                Tag = connection,
                Cursor = Cursors.Hand
            };
            hitTarget.MouseLeftButtonDown += Connection_MouseLeftButtonDown;
            ConnectionCanvas.Children.Add(hitTarget);
        }

        private static Point GetInputPortCenter(WorkflowNode node)
            => new Point(node.X + 2, node.Y + InputPortCenterY); // 2px inside from left edge

        private static Point GetOutputPortCenter(WorkflowNode node, int outputIndex)
        {
            // Inject and Pause expose a single output, which sits on the middle row.
            int effectiveIndex = node.IsInject || node.JobType == JobType.Pause ? 1 : outputIndex;
            // Port center 2px inside from the node's right edge (node.X + 180 - 2 = node.X + 178)
            return new Point(node.X + NodeWidth - 2, node.Y + FirstOutputCenterY + effectiveIndex * RowHeight);
        }

          private static PathGeometry BuildConnectionGeometry(Point start, Point end)
          {
              // Port of Node-RED view.js generateLinkPath, using WPF BezierSegments.
              // Node-RED uses a 100px reference width and 30px reference height,
              // independent of the actual rendered node width (180px here).
              const double referenceWidth = 100;
              const double referenceHeight = 30;
              const double lineCurveScale = 0.75;
              const double sc = 1; // Output on right, input on left.

              double dx = end.X - start.X;
              double dy = end.Y - start.Y;
              double delta = Math.Sqrt(dx * dx + dy * dy);
              double scale = lineCurveScale;
              double scaleY = 0;
              if (dx * sc > 0)
              {
                  if (delta < referenceWidth)
                      scale = 0.75 - 0.75 * ((referenceWidth - delta) / referenceWidth);
              }
              else
              {
                  scale = 0.4 - 0.2 * (Math.Max(0,
                      (referenceWidth - Math.Min(Math.Abs(dx), Math.Abs(dy))) / referenceWidth));
              }

              var figure = new PathFigure { StartPoint = start, IsClosed = false };
              void Curve(Point c1, Point c2, Point destination)
                  => figure.Segments.Add(new BezierSegment(c1, c2, destination, true));
              void Line(Point destination)
                  => figure.Segments.Add(new LineSegment(destination, true));
              static Point Reflect(Point control, Point around)
                  => new Point(2 * around.X - control.X, 2 * around.Y - control.Y);

              if (dx * sc > 0)
              {
                  Curve(new Point(start.X + sc * referenceWidth * scale,
                                  start.Y + scaleY * referenceHeight),
                        new Point(end.X - sc * scale * referenceWidth,
                                  end.Y - scaleY * referenceHeight), end);
              }
              else if (Math.Abs(dy) < 10)
              {
                  // Node-RED's near-level backward loop: rounded bends below the ports.
                  // The source/target status height is not represented by WorkflowNode,
                  // so use the normal 25px clearance rather than the 35px status variant.
                  double bottomY = Math.Max(start.Y, end.Y) + 25;
                  double startHeight = bottomY - start.Y;
                  double endHeight = bottomY - end.Y;
                  Point p2 = new Point(start.X + sc * 25, start.Y + startHeight / 2);
                  Point p5 = new Point(start.X, bottomY);
                  Point p8 = new Point(end.X - sc * 25, end.Y + endHeight / 2);
                  Curve(new Point(start.X + sc * 15, start.Y),
                        new Point(start.X + sc * 25, start.Y + 5), p2);
                  Curve(new Point(start.X + sc * 25, start.Y + startHeight - 5),
                        new Point(start.X + sc * 15, bottomY), p5);
                  Line(new Point(end.X, bottomY));
                  Curve(new Point(end.X - sc * 15, bottomY),
                        new Point(end.X - sc * 25, bottomY - 5), p8);
                  Curve(new Point(end.X - sc * 25, end.Y + 5),
                        new Point(end.X - sc * 15, end.Y), end);
              }
              else
              {
                  // Node-RED's stacked/backward multi-S path. SVG's S command
                  // reflects the preceding cubic control point around the join.
                  double cpHeight = referenceHeight / 2;
                  double midX = Math.Floor(end.X - dx / 2);
                  double midY = Math.Floor(end.Y - dy / 2);
                  double y1 = (end.Y + midY) / 2;
                  double topX = start.X + sc * referenceWidth * scale;
                  double topY = dy > 0
                      ? Math.Min(y1 - dy / 2, start.Y + cpHeight)
                      : Math.Max(y1 - dy / 2, start.Y - cpHeight);
                  double bottomX = end.X - sc * referenceWidth * scale;
                  double bottomY = dy > 0
                      ? Math.Max(y1, end.Y - cpHeight)
                      : Math.Min(y1, end.Y + cpHeight);
                  double x1 = (start.X + topX) / 2;
                  double scy = dy > 0 ? 1 : -1;

                  Point cp0 = new Point(x1, start.Y);
                  Point cp1 = new Point(topX, dy > 0
                      ? Math.Max(start.Y, topY - cpHeight)
                      : Math.Min(start.Y, topY + cpHeight));
                  Point cp2 = new Point(x1, dy > 0
                      ? Math.Min(midY, topY + cpHeight)
                      : Math.Max(midY, topY - cpHeight));
                  Point cp3 = new Point(bottomX, dy > 0
                      ? Math.Max(midY, bottomY - cpHeight)
                      : Math.Min(midY, bottomY + cpHeight));
                  Point cp4 = new Point((end.X + bottomX) / 2, end.Y);
                  if (cp2.Y == topY + scy * cpHeight)
                  {
                      if (Math.Abs(dy) < cpHeight * 10)
                      {
                          cp1.Y = topY - scy * cpHeight / 2;
                          cp3.Y = bottomY - scy * cpHeight / 2;
                      }
                      cp2.X = topX;
                  }

                  Point top = new Point(topX, topY);
                  Point middle = new Point(midX, midY);
                  Point bottom = new Point(bottomX, bottomY);
                  Curve(cp0, cp1, top);
                  Curve(Reflect(cp1, top), cp2, middle);
                  Curve(Reflect(cp2, middle), cp3, bottom);
                  Curve(Reflect(cp3, bottom), cp4, end);
              }

              var geometry = new PathGeometry();
              geometry.Figures.Add(figure);
              geometry.Freeze();
              return geometry;
          }
        private static double SnapToGrid(double value)
            => Math.Max(0, Math.Round(value / GridSpacing) * GridSpacing);

        private void LoadScheduleControls(WorkflowSchedule schedule, bool runOnStart)
        {
            RunOnStartBox.IsChecked = runOnStart;
            ScheduleKindCombo.SelectedIndex = schedule.Kind switch
            {
                ScheduleKind.ManualOnly => 0,
                ScheduleKind.Daily => 2,
                ScheduleKind.Weekly => 3,
                ScheduleKind.EveryNDaysAtTime => 4,
                _ => 1
            };
            var scheduledTime = schedule.TimesOfDay.Count > 0 ? schedule.TimesOfDay[0] : TimeSpan.FromHours(9);
            ScheduleTimeBox.Text = scheduledTime.ToString(@"hh\:mm", CultureInfo.InvariantCulture);
            SetWeekday(MondayBox, schedule.DaysOfWeek, DayOfWeek.Monday);
            SetWeekday(TuesdayBox, schedule.DaysOfWeek, DayOfWeek.Tuesday);
            SetWeekday(WednesdayBox, schedule.DaysOfWeek, DayOfWeek.Wednesday);
            SetWeekday(ThursdayBox, schedule.DaysOfWeek, DayOfWeek.Thursday);
            SetWeekday(FridayBox, schedule.DaysOfWeek, DayOfWeek.Friday);
            SetWeekday(SaturdayBox, schedule.DaysOfWeek, DayOfWeek.Saturday);
            SetWeekday(SundayBox, schedule.DaysOfWeek, DayOfWeek.Sunday);
            UpdateSchedulePanels();

            var interval = schedule.Interval <= TimeSpan.Zero ? TimeSpan.FromMinutes(5) : schedule.Interval;
            double value;
            int unitIndex;

            if (interval.TotalMinutes % (7 * 24 * 60) == 0)
            {
                value = interval.TotalMinutes / (7 * 24 * 60);
                unitIndex = 3;
            }
            else if (interval.TotalMinutes % (24 * 60) == 0)
            {
                value = interval.TotalMinutes / (24 * 60);
                unitIndex = 2;
            }
            else if (interval.TotalMinutes % 60 == 0)
            {
                value = interval.TotalMinutes / 60;
                unitIndex = 1;
            }
            else
            {
                value = interval.TotalMinutes;
                unitIndex = 0;
            }

            ScheduleValueBox.Text = value.ToString("0.##");
            ScheduleUnitCombo.SelectedIndex = unitIndex;
            EveryDaysValueBox.Text = Math.Max(1, (int)Math.Ceiling(interval.TotalDays)).ToString(CultureInfo.CurrentCulture);
        }

        private static void SetWeekday(CheckBox checkBox, System.Collections.Generic.IReadOnlyCollection<DayOfWeek> days, DayOfWeek day)
        {
            checkBox.IsChecked = days.Contains(day);
        }

        private void ScheduleKindCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateSchedulePanels();
        }

        private void UpdateSchedulePanels()
        {
            int selectedIndex = ScheduleKindCombo.SelectedIndex;
            IntervalSchedulePanel.Visibility = selectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
            TimeSchedulePanel.Visibility = selectedIndex is 2 or 3 or 4 ? Visibility.Visible : Visibility.Collapsed;
            WeeklyDaysPanel.Visibility = selectedIndex == 3 ? Visibility.Visible : Visibility.Collapsed;
            EveryDaysPanel.Visibility = selectedIndex == 4 ? Visibility.Visible : Visibility.Collapsed;
        }

        private TimeSpan ReadScheduleInterval()
        {
            if (!double.TryParse(ScheduleValueBox.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out var value) || value <= 0)
                value = 5;

            return ScheduleUnitCombo.SelectedIndex switch
            {
                1 => TimeSpan.FromHours(value),
                2 => TimeSpan.FromDays(value),
                3 => TimeSpan.FromDays(value * 7),
                _ => TimeSpan.FromMinutes(value)
            };
        }

        private void ApplyScheduleControls()
        {
            var previousKind = _workflow.Schedule.Kind;
            var previousInterval = _workflow.Schedule.Interval;
            var previousTime = _workflow.Schedule.TimesOfDay.FirstOrDefault();
            var configuredInterval = ReadScheduleInterval();
            _workflow.Schedule.Interval = configuredInterval;
            switch (ScheduleKindCombo.SelectedIndex)
            {
                case 2:
                    _workflow.Schedule.Kind = ScheduleKind.Daily;
                    _workflow.Schedule.TimesOfDay = new() { ReadScheduleTime() };
                    _workflow.Schedule.DaysOfWeek = Enum.GetValues<DayOfWeek>().ToList();
                    break;
                case 3:
                    var selectedDays = new List<DayOfWeek>();
                    if (MondayBox.IsChecked == true) selectedDays.Add(DayOfWeek.Monday);
                    if (TuesdayBox.IsChecked == true) selectedDays.Add(DayOfWeek.Tuesday);
                    if (WednesdayBox.IsChecked == true) selectedDays.Add(DayOfWeek.Wednesday);
                    if (ThursdayBox.IsChecked == true) selectedDays.Add(DayOfWeek.Thursday);
                    if (FridayBox.IsChecked == true) selectedDays.Add(DayOfWeek.Friday);
                    if (SaturdayBox.IsChecked == true) selectedDays.Add(DayOfWeek.Saturday);
                    if (SundayBox.IsChecked == true) selectedDays.Add(DayOfWeek.Sunday);
                    if (selectedDays.Count == 0)
                        throw new InvalidOperationException("Select at least one weekday for a weekly schedule.");
                    _workflow.Schedule.Kind = ScheduleKind.Weekly;
                    _workflow.Schedule.TimesOfDay = new() { ReadScheduleTime() };
                    _workflow.Schedule.DaysOfWeek = selectedDays;
                    break;
                case 4:
                    if (!int.TryParse(EveryDaysValueBox.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out var days) || days < 1 || days > 36500)
                        throw new InvalidOperationException("Enter a whole number of days from 1 to 36500.");
                    var scheduleTime = ReadScheduleTime();
                    var dayInterval = TimeSpan.FromDays(days);
                    bool keepAnchor = previousKind == ScheduleKind.EveryNDaysAtTime
                        && previousInterval == dayInterval
                        && previousTime == scheduleTime
                        && _workflow.Schedule.StartAt.HasValue;
                    _workflow.Schedule.Kind = ScheduleKind.EveryNDaysAtTime;
                    _workflow.Schedule.Interval = dayInterval;
                    _workflow.Schedule.TimesOfDay = new() { scheduleTime };
                    if (!keepAnchor)
                    {
                        var firstRun = DateTime.Today + scheduleTime;
                        if (firstRun < DateTime.Now) firstRun = firstRun.AddDays(days);
                        _workflow.Schedule.StartAt = firstRun;
                    }
                    break;
                case 1:
                    _workflow.Schedule.Kind = ScheduleKind.Interval;
                    break;
                default:
                    _workflow.Schedule.Kind = ScheduleKind.ManualOnly;
                    break;
            }
        }

        private TimeSpan ReadScheduleTime()
        {
            if (!TimeSpan.TryParseExact(ScheduleTimeBox.Text.Trim(), @"hh\:mm", CultureInfo.InvariantCulture, out var time)
                || time < TimeSpan.Zero || time >= TimeSpan.FromDays(1))
                throw new InvalidOperationException("Enter a valid time in 24-hour HH:mm format, for example 08:30.");
            return time;
        }

        private void Status(string msg)
        {
            StatusBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {msg}\r\n");
            StatusBox.ScrollToEnd();
        }

        private async void Save_Click(object sender, RoutedEventArgs e)
        {
            if (_isSaving) return;

            _isSaving = true;
            SaveButton.IsEnabled = false;
            CloseButton.IsEnabled = false;
            try
            {
                _workflow.Name = WorkflowNameBox.Text.Trim();
                if (string.IsNullOrWhiteSpace(_workflow.Name)) _workflow.Name = "Untitled workflow";
                var firstInject = _nodes.FirstOrDefault(n => n.IsInject && n.Enabled);
                if (firstInject is not null) _workflow.StartNodeId = firstInject.Id;
                else if (_workflow.StartNodeId is null && _nodes.Count > 0) _workflow.StartNodeId = _nodes[0].Id;
                _workflow.Nodes = _nodes.ToList();
                _workflow.RunOnStart = RunOnStartBox.IsChecked == true;
                _workflow.Notify = NotifyBox.IsChecked == true;
                ApplyScheduleControls();
                var now = DateTime.Now;
                if (_workflow.Schedule.Kind == ScheduleKind.Interval)
                {
                    var lastRun = _workflow.LastRun == default ? now : _workflow.LastRun;
                    var nextRun = lastRun.Add(_workflow.Schedule.Interval);
                    if (nextRun < now) nextRun = now.AddMinutes(1);
                    _workflow.NextTimeToRun = nextRun;
                }
                else
                {
                    _workflow.NextTimeToRun = _workflow.Schedule.ComputeNext(
                        now,
                        _workflow.LastRun == default ? null : _workflow.LastRun) ?? default;
                }

                if (_workflow.Id <= 0)
                {
                    _workflow.PcName = Environment.MachineName;
                    _workflow.Id = await _workflowRepo.InsertAsync(_workflow);
                }
                else
                {
                    await _workflowRepo.UpdateAsync(_workflow);
                }
                Status($"Saved workflow '{_workflow.Name}' (id {_workflow.Id}).");
            }
            catch (Exception ex)
            {
                Status("Save failed: " + ex.Message);
            }
            finally
            {
                _isSaving = false;
                SaveButton.IsEnabled = true;
                CloseButton.IsEnabled = true;
            }
        }

        private async void Run_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                _workflow.Name = WorkflowNameBox.Text.Trim();
                _workflow.Nodes = _nodes.ToList();
                _workflow.RunOnStart = RunOnStartBox.IsChecked == true;
                _workflow.Notify = NotifyBox.IsChecked == true;
                ApplyScheduleControls();
                var firstInject = _nodes.FirstOrDefault(n => n.IsInject && n.Enabled);
                if (firstInject is not null) _workflow.StartNodeId = firstInject.Id;
                else if (_workflow.StartNodeId is null && _nodes.Count > 0) _workflow.StartNodeId = _nodes[0].Id;

                var ctx = new JobExecutionContext { Force = true, Log = msg => Status(msg) };
                var result = await _engine.RunAsync(_workflow, ctx);
                await _workflowRepo.UpdateAsync(_workflow);
                Status($"Run finished: success={result.Success}, steps={result.Steps.Count}, reason={result.FailureReason}");
                if (_workflow.Notify)
                    await SendRunNotificationAsync(result.Success);
            }
            catch (Exception ex)
            {
                Status("Run failed: " + ex.Message);
            }
        }

        private async Task SendRunNotificationAsync(bool success)
        {
            try
            {
                var settings = await _settingsRepo.GetAsync(Environment.MachineName);
                if (settings is null)
                {
                    Status("Notification was not sent: configure a notification engine in Settings.");
                    return;
                }

                bool sent = await new NotificationProvider().SendNotification(
                    settings.NotificationEngine,
                    settings.ApiChannel,
                    $"{_workflow.Name} has finished running. Result: {(success ? "Success" : "Failed")}");
                Status(sent
                    ? "Workflow result notification sent."
                    : "Notification was not sent: check the notification engine and channel in Settings.");
            }
            catch (Exception ex)
            {
                Status("Notification failed: " + ex.Message);
            }
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = true;
            Close();
        }

        private void JobPalette_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _dragInProgress = null;
            _jobDragStart = e.GetPosition(JobPalette);
            if (ItemsControl.ContainerFromElement(JobPalette, e.OriginalSource as DependencyObject) is ListBoxItem item
                && item.DataContext is Job job)
            {
                _dragInProgress = job;
                JobPalette.SelectedItem = job;
            }
        }

        private void JobPalette_MouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed || _dragInProgress is not Job job) return;
            var current = e.GetPosition(JobPalette);
            if (Math.Abs(current.X - _jobDragStart.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(current.Y - _jobDragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;

            _dragInProgress = null;
            DragDrop.DoDragDrop(JobPalette, job, DragDropEffects.Copy);
        }

        private Job? _dragInProgress;



        private async void JobPalette_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (JobPalette.SelectedItem is Job job)
                Status($"Template '{job.Name}': drag onto canvas to use.");
        }

        private async Task EditNodeAsync(WorkflowNode node)
        {
            try
            {
                var job = node.Job;
                if (job is null && node.JobType.HasValue)
                    job = JobSerializer.Deserialize(node.JobType.Value, node.Name, node.IsJobEnabled, Environment.MachineName, node.JobJson);
                if (job is null) job = new PauseJob { Name = node.Name ?? "Node" };
                var editor = new JobEditorWindow(job) { Owner = this };
                if (editor.ShowDialog() != true || editor.ResultJob is null)
                    return;

                var editedJob = editor.ResultJob;
                node.JobType = JobSerializer.TypeOf(editedJob);
                node.Name = editedJob.Name;
                node.IsJobEnabled = editedJob.Enabled;
                node.JobJson = JobSerializer.Serialize(editedJob);
                node.Job = editedJob;
                UpdateNodeNames();
                if (_selectedNode is not null) SelectNode(_selectedNode);
                RefreshConnections();
                Status($"Updated node {editedJob.Name}.");
            }
            catch (Exception ex)
            {
                Status("Edit job failed: " + ex.Message);
            }
        }

        private async void DeleteSelectedJob_Click(object sender, RoutedEventArgs e)
        {
            Status("Jobs are now nodes; delete the node on the canvas instead.");
            return;

        }

        private async void RemoveUnusedJobs_Click(object sender, RoutedEventArgs e)
        {
            Status("Not applicable: jobs are now nodes inside workflows.");
            return;
        }

        private static Job? GetJobFromData(IDataObject data)
        {
            if (data.GetData(typeof(Job)) is Job job) return job;
            foreach (var format in data.GetFormats())
            {
                try
                {
                    if (data.GetData(format) is Job candidate) return candidate;
                }
                catch { }
            }
            return null;
        }

        private void Canvas_DragOver(object sender, DragEventArgs e)
        {
            var connection = GetConnectionData(e.Data);
            if (connection is not null)
            {
                var target = FindNodeAt(e.GetPosition(ConnectionCanvas));
                e.Effects = target is not null && target.Id != connection.Node.Id
                    ? DragDropEffects.Link
                    : DragDropEffects.None;
            }
            else
            {
                var job = GetJobFromData(e.Data);
                e.Effects = job is not null ? DragDropEffects.Copy : DragDropEffects.None;
                if (job is not null)
                {
                    if (_paletteDragPreview is null)
                    {
                        _paletteDragPreview = new Border
                        {
                            Width = NodeWidth,
                            Height = NodeHeight,
                            Background = (Brush)FindResource("NodeBrush"),
                            BorderBrush = (Brush)FindResource("GlassBorder"),
                            BorderThickness = new Thickness(1),
                            CornerRadius = new CornerRadius(10),
                            Opacity = 0.6,
                            IsHitTestVisible = false
                        };
                        _paletteDragPreview.Child = new TextBlock
                        {
                            Text = job.Name,
                            Foreground = Brushes.White,
                            FontWeight = FontWeights.Bold,
                            Margin = new Thickness(10, 6, 10, 6),
                            TextWrapping = TextWrapping.Wrap
                        };
                        ConnectionCanvas.Children.Add(_paletteDragPreview);
                    }
                    var pos = e.GetPosition(ConnectionCanvas);
                    Canvas.SetLeft(_paletteDragPreview, Math.Max(0, pos.X - NodeWidth / 2));
                    Canvas.SetTop(_paletteDragPreview, Math.Max(0, pos.Y - NodeHeight / 2));
                }
            }
            e.Handled = true;
        }

        private void Canvas_Drop(object sender, DragEventArgs e)
        {
            try
            {
                if (_paletteDragPreview is not null)
                {
                    ConnectionCanvas.Children.Remove(_paletteDragPreview);
                    _paletteDragPreview = null;
                }
                if (GetConnectionData(e.Data) is ConnectionDragData connection)
                {
                    var target = FindNodeAt(e.GetPosition(ConnectionCanvas));
                    if (target is not null)
                        ConnectNodes(connection, target, e);
                    return;
                }
                if (GetJobFromData(e.Data) is not Job job) return;
                AddJobNode(job, e.GetPosition(ConnectionCanvas));
                e.Effects = DragDropEffects.Copy;
                e.Handled = true;
            }
            catch (Exception ex)
            {
                Status("Drop failed: " + ex.Message);
            }
        }

        private void Node_DragOver(object sender, DragEventArgs e)
        {
            var target = (sender as FrameworkElement)?.DataContext as WorkflowNode;
            var connection = GetConnectionData(e.Data);
            if (connection is not null)
                e.Effects = target is not null && connection.Node.Id != target.Id ? DragDropEffects.Link : DragDropEffects.None;
            else
                e.Effects = GetJobFromData(e.Data) is not null ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void Node_Drop(object sender, DragEventArgs e)
        {
            if (_paletteDragPreview is not null)
            {
                ConnectionCanvas.Children.Remove(_paletteDragPreview);
                _paletteDragPreview = null;
            }
            var target = (sender as FrameworkElement)?.DataContext as WorkflowNode;
            if (target is null) return;
            if (GetConnectionData(e.Data) is ConnectionDragData connection)
            {
                ConnectNodes(connection, target, e);
                return;
            }
            if (GetJobFromData(e.Data) is Job job)
            {
                AddJobNode(job, e.GetPosition(ConnectionCanvas));
                e.Effects = DragDropEffects.Copy;
                e.Handled = true;
            }
        }

        private void AddSelectedJobToCanvas_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedJob is null) return;
            var position = FindNextNodePosition();
            AddJobNode(_selectedJob, position);
        }

        private void AddInjectNode_Click(object sender, RoutedEventArgs e)
        {
            var position = FindNextNodePosition();
            var node = new WorkflowNode
            {
                IsInject = true,
                Name = "Inject",
                IsJobEnabled = true,
                X = SnapToGrid(Math.Max(0, position.X - NodeWidth / 2)),
                Y = SnapToGrid(Math.Max(0, position.Y - NodeHeight / 2)),
                JobTypeIcon = "\uE768"
            };
            _nodes.Add(node);
            SelectNode(node);
            if (_workflow.StartNodeId is null) _workflow.StartNodeId = node.Id;
            Status("Added inject node.");
        }

        private Point FindNextNodePosition()
        {
            const double left = 40;
            const double top = 40;
            const double horizontalStep = 240;
            const double verticalStep = 160;
            int columns = Math.Max(1, (int)Math.Floor((DesignerGrid.MinWidth - left - NodeWidth) / horizontalStep) + 1);

            for (int index = 0; index < 10000; index++)
            {
                double x = left + (index % columns) * horizontalStep;
                double y = top + (index / columns) * verticalStep;
                bool occupied = _nodes.Any(node =>
                    x < node.X + NodeWidth + 20 && x + NodeWidth + 20 > node.X
                    && y < node.Y + NodeHeight + 20 && y + NodeHeight + 20 > node.Y);
                if (!occupied)
                    return new Point(x + NodeWidth / 2, y + NodeHeight / 2);
            }

            throw new InvalidOperationException("Could not find an available position for another workflow node.");
        }

        private void AddJobNode(Job job, Point position)
        {
            if (job.Id == -1 || job.Name == "Inject")
            {
                var inj = new WorkflowNode
                {
                    IsInject = true,
                    Name = "Inject",
                    IsJobEnabled = true,
                    X = SnapToGrid(Math.Max(0, position.X - NodeWidth / 2)),
                    Y = SnapToGrid(Math.Max(0, position.Y - NodeHeight / 2)),
                    JobTypeIcon = "\uE768"
                };
                _nodes.Add(inj);
                SelectNode(inj);
                if (_workflow.StartNodeId is null) _workflow.StartNodeId = inj.Id;
                Status("Added inject node.");
                return;
            }
            var node = new WorkflowNode
            {
                JobType = JobSerializer.TypeOf(job),
                Name = job.Name,
                IsJobEnabled = job.Enabled,
                JobJson = JobSerializer.Serialize(job),
                Job = job,
                X = SnapToGrid(Math.Max(0, position.X - NodeWidth / 2)),
                Y = SnapToGrid(Math.Max(0, position.Y - NodeHeight / 2))
            };
            job.Name = node.Name ?? job.Name;
            _nodes.Add(node);
            SelectNode(node);
            if (_workflow.StartNodeId is null) _workflow.StartNodeId = node.Id;
            Status($"Added node for job '{job.Name}'.");
        }

        private async void Node_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            var border = sender as Border;
            var node = border?.DataContext as WorkflowNode;
            if (node is null) return;

            if (e.ClickCount == 2 && !IsInsideButton(e.OriginalSource as DependencyObject))
            {
                await EditNodeAsync(node);
                e.Handled = true;
                return;
            }

            if (IsInsideButton(e.OriginalSource as DependencyObject))
            {
                SelectNode(node);
                e.Handled = true;
                return;
            }

            if (_pendingSource is not null && _pendingSource != node)
            {
                switch (_pendingOutcome)
                {
                    case "Success":
                        _pendingSource.NextOnSuccess = node.Id;
                        break;
                    case "Failure":
                        _pendingSource.NextOnFailure = node.Id;
                        break;
                    case "Fallback":
                        _pendingSource.NextAlways = node.Id;
                        break;
                }
                _pendingSource = null;
                _pendingOutcome = null;
                SelectNode(node);
                HintText.Text = "Drag jobs onto the grid. Drag an output to another node's input, or click an output and then its target node. Press Delete to remove a selected node.";
                RefreshConnections();
                e.Handled = true;
                return;
            }

            SelectNode(node);

            if (border is not null)
            {
                Keyboard.Focus(border);
                border.CaptureMouse();
                _dragging = true;
                _dragNode = node;
                _dragOffset = e.GetPosition(border);
            }
            e.Handled = true;
        }

        private void Node_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_dragging || _dragNode is null) return;
            var pos = e.GetPosition(ConnectionCanvas);
            // Snap to grid during movement (jerky, grid-locked) instead of smooth.
            _dragNode.X = SnapToGrid(Math.Max(0, pos.X - _dragOffset.X));
            _dragNode.Y = SnapToGrid(Math.Max(0, pos.Y - _dragOffset.Y));
            RefreshConnections();
        }

        private void Node_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_dragging)
            {
                _dragging = false;
                if (_dragNode is not null)
                {
                    _dragNode.X = SnapToGrid(_dragNode.X);
                    _dragNode.Y = SnapToGrid(_dragNode.Y);
                }
                _dragNode = null;
                if (sender is Border border) border.ReleaseMouseCapture();
                RefreshConnections();
            }
        }

        private void Designer_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            var button = FindOutputButton(e.OriginalSource as DependencyObject);
            if (button?.DataContext is not WorkflowNode node)
                return;

            _dragConnection = new ConnectionDragData(node, button.Tag?.ToString() ?? string.Empty);
            _portDragStart = e.GetPosition(DesignerGrid);
            _portDragActive = true;
            _portDragStarted = false;
            _dragSourceNode = node;
            _dragOutcome = button.Tag?.ToString();
        }

        private async void JobEnabledBox_Click(object sender, RoutedEventArgs e)
        {
            if (_updatingJobEnabled || _selectedNode is null)
                return;

            if (_selectedNode is null) return;

            var node = _selectedNode!;
            bool previousState = node.IsJobEnabled;
            node.IsJobEnabled = JobEnabledBox.IsChecked == true;
            if (node.Job is not null) node.Job.Enabled = node.IsJobEnabled;
            UpdateNodeNames();
            RefreshConnections();
            Status($"Node '{node.Name}' {(node.IsJobEnabled ? "enabled" : "disabled")}. Disabled nodes are skipped by workflows.");
        }

        private void Designer_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed)
                return;
            if (!_portDragActive && !_manualConnectionDrag)
                return;
            if (_dragConnection is null && !_manualConnectionDrag)
                return;

            var currentGrid = e.GetPosition(DesignerGrid);
            if (Math.Abs(currentGrid.X - _portDragStart.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(currentGrid.Y - _portDragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;

            if (!_portDragStarted)
            {
                _portDragStarted = true;
                _manualConnectionDrag = true;
                _portDragActive = false;

                _dragPreviewPath = new System.Windows.Shapes.Path
                {
                    Stroke = _dragOutcome switch { "Success" => Brushes.LimeGreen, "Failure" => Brushes.OrangeRed, _ => Brushes.DodgerBlue },
                    StrokeThickness = 2.5,
                    StrokeDashArray = new DoubleCollection { 4, 3 },
                    IsHitTestVisible = false
                };
                Canvas.SetZIndex(_dragPreviewPath, 10);
                ConnectionCanvas.Children.Add(_dragPreviewPath);
                Mouse.Capture(DesignerGrid);
            }

            if (_manualConnectionDrag && _dragPreviewPath is not null && _dragSourceNode is not null)
            {
                var currentCanvas = e.GetPosition(ConnectionCanvas);
                var start = GetOutputPortCenter(_dragSourceNode, OutputIndexForOutcome(_dragOutcome));
                // Snap the preview to a nearby input port so it is obvious where the
                // link will land. Releasing anywhere in the port's hit radius connects.
                var target = FindConnectionTarget(currentCanvas, _dragSourceNode);
                var end = target is not null ? GetInputPortCenter(target) : currentCanvas;
                _dragPreviewPath.Data = BuildConnectionGeometry(start, end);
                e.Handled = true;
            }
        }

        private void Designer_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!_manualConnectionDrag) return;
            _manualConnectionDrag = false;
            if (_dragPreviewPath is not null)
            {
                ConnectionCanvas.Children.Remove(_dragPreviewPath);
                _dragPreviewPath = null;
            }
            if (Mouse.Captured == DesignerGrid) Mouse.Capture(null);

            var pos = e.GetPosition(ConnectionCanvas);
            var source = _dragSourceNode;
            var target = source is null ? null : FindConnectionTarget(pos, source);
            if (target is not null && source is not null)
            {
                SetConnectionTarget(source, _dragOutcome, target);
                _pendingSource = null;
                _pendingOutcome = null;
                _selectedConnection = null;
                RefreshConnections();
                Status($"Connected {_dragOutcome} output from '{source.Name}' to '{target.Name}'.");
            }
            _dragConnection = null;
            _dragSourceNode = null;
            _dragOutcome = null;
            _portDragActive = false;
            // Leave _portDragStarted set so the Button's Click event (raised after this
            // mouse-up) does not also start click-to-connect. The next mouse-down resets it.
            e.Handled = true;
        }

        private void OutputPort_MouseEnter(object sender, MouseEventArgs e)
        {
            if (sender is Button button)
                button.RenderTransform = new ScaleTransform(1.6, 1.6);
        }

        private void OutputPort_MouseLeave(object sender, MouseEventArgs e)
        {
            if (sender is Button button)
                button.RenderTransform = new ScaleTransform(1, 1);
        }

        private static Button? FindOutputButton(DependencyObject? element)
        {
            while (element is not null)
            {
                if (element is Button button && button.Tag is string outcome
                    && outcome is "Success" or "Failure" or "Fallback")
                    return button;
                element = VisualTreeHelper.GetParent(element);
            }
            return null;
        }

        private void Port_Click(object sender, RoutedEventArgs e)
        {
            if (_portDragStarted || sender is not Button button || button.DataContext is not WorkflowNode node)
                return;

            _portDragActive = false;
            _dragConnection = null;
            _pendingSource = node;
            _pendingOutcome = button.Tag?.ToString();
            HintText.Text = $"Select a target node for the {_pendingOutcome} output from '{node.Name}'.";
        }

        private static bool IsInsideButton(DependencyObject? element)
        {
            while (element is not null)
            {
                if (element is Button) return true;
                element = VisualTreeHelper.GetParent(element);
            }
            return false;
        }

        private void InputPort_DragOver(object sender, DragEventArgs e)
        {
            var connection = GetConnectionData(e.Data);
            if (connection is null)
            {
                // Not a connection drag (e.g. a job from the palette): let the canvas
                // handle it so the enlarged port hit area does not swallow job drops.
                e.Handled = false;
                return;
            }

            var target = (sender as FrameworkElement)?.DataContext as WorkflowNode;
            e.Effects = target is not null && connection.Node.Id != target.Id
                ? DragDropEffects.Link
                : DragDropEffects.None;
            e.Handled = true;
        }

        private void InputPort_Drop(object sender, DragEventArgs e)
        {
            var connection = GetConnectionData(e.Data);
            if (connection is null)
            {
                e.Handled = false;
                return;
            }

            var target = (sender as FrameworkElement)?.DataContext as WorkflowNode;
            if (target is not null)
                ConnectNodes(connection, target, e);
        }

        private void Canvas_DragLeave(object sender, DragEventArgs e)
        {
            if (_paletteDragPreview is not null)
            {
                ConnectionCanvas.Children.Remove(_paletteDragPreview);
                _paletteDragPreview = null;
            }
        }

        private static ConnectionDragData? GetConnectionData(IDataObject data)
            => data.GetData(ConnectionDragFormat) as ConnectionDragData;

        private static bool IsInsideNode(WorkflowNode node, Point position)
            => position.X >= node.X && position.X <= node.X + NodeWidth
                && position.Y >= node.Y - (node.IsInject || node.JobType == JobType.Pause ? 0 : 5) && position.Y <= node.Y + (node.IsInject || node.JobType == JobType.Pause ? NodeHeight : 40);

        private WorkflowNode? FindNodeAt(Point position)
            => FindNodeAtCore(position, excludeId: null);

        private WorkflowNode? FindConnectionTarget(Point position, WorkflowNode source)
            => FindNodeAtCore(position, source.Id);

        private WorkflowNode? FindNodeAtCore(Point position, string? excludeId)
        {
            // Prefer the topmost node body under the cursor.
            for (int i = _nodes.Count - 1; i >= 0; i--)
            {
                var node = _nodes[i];
                if (node.Id != excludeId && IsInsideNode(node, position))
                    return node;
            }

            // Then accept a drop anywhere inside the enlarged input-port hit area.
            WorkflowNode? nearest = null;
            double bestDistance = PortHitRadius;
            foreach (var node in _nodes)
            {
                if (node.Id == excludeId) continue;
                var port = GetInputPortCenter(node);
                double dx = position.X - port.X;
                double dy = position.Y - port.Y;
                double distance = Math.Sqrt(dx * dx + dy * dy);
                if (distance <= bestDistance)
                {
                    bestDistance = distance;
                    nearest = node;
                }
            }
            return nearest;
        }

        private static int OutputIndexForOutcome(string? outcome)
            => outcome switch { "Success" => 0, "Failure" => 1, _ => 2 };

        private static void SetConnectionTarget(WorkflowNode source, string? outcome, WorkflowNode target)
        {
            switch (outcome)
            {
                case "Success":
                    source.NextOnSuccess = target.Id;
                    break;
                case "Failure":
                    source.NextOnFailure = target.Id;
                    break;
                case "Fallback":
                    source.NextAlways = target.Id;
                    break;
            }
        }

        private void ConnectNodes(ConnectionDragData connection, WorkflowNode target, DragEventArgs e)
        {
            if (connection.Node.Id == target.Id)
            {
                e.Effects = DragDropEffects.None;
                e.Handled = true;
                return;
            }

            SetConnectionTarget(connection.Node, connection.Outcome, target);
            if (connection.Outcome is not ("Success" or "Failure" or "Fallback"))
                return;

            _pendingSource = null;
            _pendingOutcome = null;
            _selectedConnection = null;
            RefreshConnections();
            Status($"Connected {connection.Outcome} output from '{connection.Node.Name}' to '{target.Name}'.");
            e.Effects = DragDropEffects.Link;
            e.Handled = true;
        }

        private void Connection_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is not System.Windows.Shapes.Path { Tag: ConnectionReference connection })
                return;

            ClearSelection();
            _selectedConnection = connection;
            Keyboard.Focus(DesignerGrid);
            RefreshConnections();
            HintText.Text = $"Selected {connection.Outcome} connection. Press Delete to remove it.";
            e.Handled = true;
        }

        private static string GetOutcome(int outputIndex)
            => outputIndex switch { 0 => "Success", 1 => "Failure", _ => "Fallback" };

        private sealed record ConnectionDragData(WorkflowNode Node, string Outcome);

        private sealed record ConnectionReference(WorkflowNode Source, WorkflowNode Target, string Outcome)
        {
            public bool Matches(ConnectionReference other)
                => Source.Id == other.Source.Id && Target.Id == other.Target.Id && Outcome == other.Outcome;
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Delete || !DesignerGrid.IsKeyboardFocusWithin
                || (_selectedNode is null && _selectedConnection is null))
                return;

            if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase
                or ComboBox
                or System.Windows.Controls.Primitives.ButtonBase)
                return;

            if (_selectedConnection is not null)
                DeleteConnection(_selectedConnection);
            else if (_selectedNode is not null)
                DeleteNode(_selectedNode);
            e.Handled = true;
        }

        private void DeleteConnection(ConnectionReference connection)
        {
            switch (connection.Outcome)
            {
                case "Success" when connection.Source.NextOnSuccess == connection.Target.Id:
                    connection.Source.NextOnSuccess = null;
                    break;
                case "Failure" when connection.Source.NextOnFailure == connection.Target.Id:
                    connection.Source.NextOnFailure = null;
                    break;
                case "Fallback" when connection.Source.NextAlways == connection.Target.Id:
                    connection.Source.NextAlways = null;
                    break;
                default:
                    _selectedConnection = null;
                    RefreshConnections();
                    return;
            }

            _selectedConnection = null;
            RefreshConnections();
            Status($"Deleted {connection.Outcome} connection from '{connection.Source.Name}' to '{connection.Target.Name}'.");
        }

        private void DeleteNode_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is WorkflowNode node)
                DeleteNode(node);
        }

        private void DeleteNode(WorkflowNode node)
        {
            if (_selectedConnection is not null
                && (_selectedConnection.Source.Id == node.Id || _selectedConnection.Target.Id == node.Id))
                _selectedConnection = null;
            if (_pendingSource == node)
            {
                _pendingSource = null;
                _pendingOutcome = null;
            }
            foreach (var current in _nodes)
            {
                if (current.NextOnSuccess == node.Id) current.NextOnSuccess = null;
                if (current.NextOnFailure == node.Id) current.NextOnFailure = null;
                if (current.NextAlways == node.Id) current.NextAlways = null;
                if (current.NextOnSkipped == node.Id) current.NextOnSkipped = null;
                if (current.NextOnTimeout == node.Id) current.NextOnTimeout = null;
                if (current.NextOnCancelled == node.Id) current.NextOnCancelled = null;
            }
            _nodes.Remove(node);
            _workflow.Nodes = _nodes.ToList();
            if (_workflow.StartNodeId == node.Id)
                _workflow.StartNodeId = _nodes.FirstOrDefault()?.Id;
            if (_selectedNode == node)
                ClearSelection();
            RefreshConnections();
        }

        private async void NewJobInEditor_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var editor = new JobEditorWindow();
                editor.Owner = this;
                if (editor.ShowDialog() == true && editor.ResultJob is not null)
                {
                    var rj = editor.ResultJob;
                    var newNode = new WorkflowNode
                    {
                        JobType = JobSerializer.TypeOf(rj),
                        Name = rj.Name,
                        IsJobEnabled = rj.Enabled,
                        JobJson = JobSerializer.Serialize(rj),
                        Job = rj,
                        X = SnapToGrid(40 + (_nodes.Count % 4) * 240),
                        Y = SnapToGrid(40 + (_nodes.Count / 4) * 160)
                    };
                    _nodes.Add(newNode);
                    if (_workflow.StartNodeId is null) _workflow.StartNodeId = newNode.Id;
                    UpdateNodeNames();
                    RefreshConnections();
                    Status($"Created node {editor.ResultJob.Name} and added it to the workflow.");
                }
            }
            catch (Exception ex)
            {
                Status("New job failed: " + ex.Message);
            }
        }

    }
}



