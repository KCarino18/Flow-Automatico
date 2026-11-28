using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace FlowAutomatico;

public partial class MainWindow : Window
{
    readonly DocumentStore _store;
    readonly DispatcherTimer _timer;
    WorkflowDocument? _workflow;
    NodeRecord? _selected;
    string? _connectFrom;
    bool _connectMode;

    public MainWindow(string updateMessage) : this(new DocumentStore(AppPaths.DataDirectory), updateMessage)
    {
    }

    public MainWindow(DocumentStore store, string updateMessage)
    {
        InitializeComponent();
        _store = store;
        UpdateStatus.Text = updateMessage;
        NodeType.ItemsSource = ProductInfo.AllowedNodeTypes;
        NodeType.SelectedIndex = 0;
        ReloadList();
        RefreshProvider();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => RefreshHistory();
        _timer.Start();
    }

    public void ShowSample(WorkflowDocument workflow)
    {
        _workflow = workflow;
        WorkflowName.Text = workflow.Name;
        ScheduleBox.Text = workflow.ScheduleTime ?? "";
        FolderBox.Text = workflow.FolderTriggerPath ?? "";
        Roots.ItemsSource = workflow.AllowedRoots.ToList();
        Draw();
    }

    void ReloadList()
    {
        WorkflowList.ItemsSource = _store.ListWorkflows();
        RefreshHistory();
    }

    WorkflowEngine Engine()
    {
        var secrets = new WindowsCredentialStore();
        return new WorkflowEngine(_store, new DiskWorkflowFiles(Path.Combine(_store.Root, "backups")), new AiRouter(secrets), secrets.Values());
    }

    void RefreshProvider()
    {
        var settings = _store.LoadSettings();
        var caps = ProviderCatalog.Describe(settings.Provider);
        ProviderStatus.Text = caps.Local ? "Provider: Local" : "Provider: Bring your own key";
    }

    void New_Click(object sender, RoutedEventArgs e)
    {
        _workflow = new WorkflowDocument();
        _workflow.Nodes.Add(new NodeRecord { Type = NodeTypes.ManualStart, X = 80, Y = 80 });
        _store.SaveWorkflow(_workflow);
        ReloadList();
        ShowSample(_workflow);
        Status.Text = "New workflow. Add an allowed folder before any file step.";
    }

    void Save_Click(object sender, RoutedEventArgs e) => SaveCurrent();

    void SaveCurrent()
    {
        if (_workflow == null)
            return;
        _workflow.Name = string.IsNullOrWhiteSpace(WorkflowName.Text) ? "Untitled workflow" : WorkflowName.Text.Trim();
        _workflow.ScheduleTime = string.IsNullOrWhiteSpace(ScheduleBox.Text) ? null : ScheduleBox.Text.Trim();
        _workflow.FolderTriggerPath = string.IsNullOrWhiteSpace(FolderBox.Text) ? null : FolderBox.Text.Trim();
        CrashLog.Trace("save");
        CrashLog.SetContext(_workflow.Id, null, null);
        var errors = GraphValidator.Validate(_workflow);
        _store.SaveWorkflow(_workflow);
        if (!string.IsNullOrWhiteSpace(_workflow.ScheduleTime) || !string.IsNullOrWhiteSpace(_workflow.FolderTriggerPath))
        {
            try
            {
                TriggerSetup.Apply(_store, new WindowsTriggerRegistrar(), Environment.ProcessPath ?? AppPaths.InstalledExe);
            }
            catch (Exception ex)
            {
                var line = CrashLog.Fail("save", ex);
                Status.Text = "Saved. Triggers were not registered." + (string.IsNullOrWhiteSpace(line) ? "" : " " + line);
                ReloadList();
                return;
            }
        }
        Status.Text = errors.Count == 0 ? "Saved " + _workflow.Name + "." : "Saved with notes: " + string.Join(" ", errors);
        ReloadList();
        Draw();
    }

    void WorkflowList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (WorkflowList.SelectedItem is WorkflowDocument workflow)
            ShowSample(workflow);
    }

    void AddNode_Click(object sender, RoutedEventArgs e)
    {
        if (_workflow == null)
            New_Click(sender, e);
        if (_workflow == null)
            return;
        var type = NodeType.SelectedItem as string ?? NodeTypes.SetVariable;
        _workflow.Nodes.Add(new NodeRecord { Type = type, X = 80 + (_workflow.Nodes.Count % 4) * 200, Y = 80 + _workflow.Nodes.Count * 30 });
        Draw();
    }

    void Connect_Click(object sender, RoutedEventArgs e)
    {
        _connectMode = !_connectMode;
        _connectFrom = null;
        Status.Text = _connectMode ? "Click the source step, then the target step." : "Connect is off.";
    }

    void AddRoot_Click(object sender, RoutedEventArgs e)
    {
        if (_workflow == null)
            return;
        var dialog = new OpenFolderDialog { Title = "Choose an allowed folder" };
        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FolderName))
            return;
        if (_workflow.AllowedRoots.Contains(dialog.FolderName, StringComparer.OrdinalIgnoreCase))
            return;
        _workflow.AllowedRoots.Add(dialog.FolderName);
        Roots.ItemsSource = _workflow.AllowedRoots.ToList();
    }

    void DryRun_Click(object sender, RoutedEventArgs e) => StartRun(true);
    void Run_Click(object sender, RoutedEventArgs e) => StartRun(false);

    void StartRun(bool dryRun)
    {
        if (_workflow == null)
            return;
        SaveCurrent();
        var errors = GraphValidator.Validate(_workflow);
        if (errors.Count > 0)
        {
            Status.Text = string.Join(" ", errors);
            return;
        }
        var run = new RunDocument
        {
            WorkflowId = _workflow.Id,
            WorkflowVersion = _workflow.Version,
            DryRun = dryRun,
            StartMode = "manual"
        };
        _store.SaveRun(run);
        if (dryRun)
        {
            var engine = Engine();
            var outcome = engine.ExecuteAsync(_workflow, run, CancellationToken.None).GetAwaiter().GetResult();
            Status.Text = "Dry run: " + outcome.Status + ". " + (outcome.Message ?? "No files were changed.");
        }
        else
        {
            CrashLog.Trace("worker start");
            CrashLog.SetContext(_workflow.Id, run.Id, null);
            Process.Start(new ProcessStartInfo
            {
                FileName = Environment.ProcessPath ?? AppPaths.InstalledExe,
                Arguments = "--worker --run " + run.Id,
                UseShellExecute = false
            });
            Status.Text = "Run started. Destructive steps and AI sends wait for review.";
        }
        RefreshHistory();
    }

    void Undo_Click(object sender, RoutedEventArgs e)
    {
        Status.Text = Engine().UndoLatest(_workflow?.Id) ? "The last backed-up file change was restored." : "There is no file change to undo.";
    }

    void Describe_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new DescribeWindow(_store);
        if (dialog.ShowDialog() == true && dialog.Planned != null)
        {
            _store.SaveWorkflow(dialog.Planned);
            ReloadList();
            ShowSample(dialog.Planned);
            Status.Text = "Review the generated steps before you run them.";
        }
    }

    void Review_Click(object sender, RoutedEventArgs e)
    {
        if (History.SelectedItem is not RunDocument run || run.Status != RunStatus.WaitingForApproval)
        {
            Status.Text = "Select a run that is waiting for approval.";
            return;
        }
        var dialog = new ReviewWindow(_store, run);
        if (dialog.ShowDialog() == true)
        {
            CrashLog.Trace("worker start");
            CrashLog.SetContext(run.WorkflowId, run.Id, run.WaitingNodeId);
            Process.Start(new ProcessStartInfo
            {
                FileName = Environment.ProcessPath ?? AppPaths.InstalledExe,
                Arguments = "--worker --resume " + run.Id,
                UseShellExecute = false
            });
            Status.Text = "Approved. The run is continuing.";
        }
        RefreshHistory();
    }

    void Settings_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SettingsWindow(_store);
        dialog.ShowDialog();
        RefreshProvider();
    }

    void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_workflow == null)
            return;
        var dialog = new SaveFileDialog { Filter = "Workflow JSON|*.json", FileName = _workflow.Name + ".json" };
        if (dialog.ShowDialog() != true)
            return;
        try
        {
            var secrets = new WindowsCredentialStore().Values();
            File.WriteAllText(dialog.FileName, WorkflowExport.ToJson(_workflow, secrets));
            Status.Text = "Exported without credentials.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var line = CrashLog.Fail("export", ex);
            Status.Text = string.IsNullOrWhiteSpace(line) ? "The workflow could not be exported." : line;
        }
    }

    void History_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (History.SelectedItem is not RunDocument run)
            return;
        var lines = _store.ListActions(run.Id).Select(action => action.Action + " " + action.Before + " -> " + action.After);
        HistoryDetail.Text = run.Status + (string.IsNullOrWhiteSpace(run.PendingSummary) ? "" : "\n" + run.PendingSummary) + "\n" + string.Join("\n", lines);
    }

    void RefreshHistory()
    {
        if (_workflow == null)
            return;
        var selectedId = (History.SelectedItem as RunDocument)?.Id;
        var runs = _store.ListRuns().Where(run => run.WorkflowId == _workflow.Id).ToList();
        History.DisplayMemberPath = "HistoryLabel";
        History.ItemsSource = runs;
        if (selectedId != null)
            History.SelectedItem = runs.FirstOrDefault(run => run.Id == selectedId);
    }

    void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (_workflow == null || _selected == null)
            return;
        if (e.Key == Key.Delete)
        {
            _workflow.Nodes.Remove(_selected);
            _workflow.Edges.RemoveAll(edge => edge.Source == _selected.Id || edge.Target == _selected.Id);
            _selected = null;
            Draw();
            return;
        }
        var nudge = e.Key switch
        {
            Key.Left => (-12, 0),
            Key.Right => (12, 0),
            Key.Up => (0, -12),
            Key.Down => (0, 12),
            _ => (0, 0)
        };
        if (nudge != (0, 0))
        {
            _selected.X += nudge.Item1;
            _selected.Y += nudge.Item2;
            Draw();
        }
    }

    void Draw()
    {
        Graph.Children.Clear();
        Inspector.Children.Clear();
        if (_workflow == null)
            return;
        foreach (var edge in _workflow.Edges)
        {
            var source = _workflow.Nodes.FirstOrDefault(node => node.Id == edge.Source);
            var target = _workflow.Nodes.FirstOrDefault(node => node.Id == edge.Target);
            if (source == null || target == null)
                continue;
            Graph.Children.Add(new System.Windows.Shapes.Line
            {
                X1 = source.X + 160,
                Y1 = source.Y + 28,
                X2 = target.X,
                Y2 = target.Y + 28,
                Stroke = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#2DD4BF")),
                StrokeThickness = 2
            });
        }
        foreach (var node in _workflow.Nodes)
        {
            var card = new Border
            {
                Width = 160,
                Height = 56,
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F6F8FC")),
                BorderBrush = node == _selected
                    ? new SolidColorBrush((Color)ColorConverter.ConvertFromString("#7549DC"))
                    : new SolidColorBrush((Color)ColorConverter.ConvertFromString("#D5DDEA")),
                BorderThickness = new Thickness(2),
                CornerRadius = new CornerRadius(6),
                Child = new TextBlock
                {
                    Text = node.Type,
                    Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#101827")),
                    FontWeight = FontWeights.Bold,
                    Margin = new Thickness(8),
                    TextWrapping = TextWrapping.Wrap
                },
                Tag = node
            };
            card.MouseLeftButtonDown += NodeClicked;
            Canvas.SetLeft(card, node.X);
            Canvas.SetTop(card, node.Y);
            Graph.Children.Add(card);
        }
        BuildInspector();
    }

    void NodeClicked(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border border || border.Tag is not NodeRecord node || _workflow == null)
            return;
        if (_connectMode)
        {
            if (_connectFrom == null)
                _connectFrom = node.Id;
            else if (_connectFrom != node.Id)
            {
                _workflow.Edges.Add(new EdgeRecord { Source = _connectFrom, Target = node.Id });
                _connectFrom = null;
                _connectMode = false;
            }
        }
        _selected = node;
        Draw();
        e.Handled = true;
    }

    void BuildInspector()
    {
        if (_selected == null)
        {
            Inspector.Children.Add(new TextBlock { Text = "Select a step on the canvas.", TextWrapping = TextWrapping.Wrap });
            return;
        }
        var keys = _selected.Type switch
        {
            NodeTypes.ReadFile or NodeTypes.DeleteFile or NodeTypes.ListFolder => new[] { "path", "variable" },
            NodeTypes.WriteFile => new[] { "path", "content" },
            NodeTypes.CopyFile or NodeTypes.MoveFile => new[] { "from", "to" },
            NodeTypes.SetVariable => new[] { "name", "value" },
            NodeTypes.Compare or NodeTypes.Branch => new[] { "left", "op", "right" },
            NodeTypes.AiExtract => new[] { "prompt", "inputVariable", "variable", "provider", "model" },
            NodeTypes.FolderTrigger => new[] { "path" },
            NodeTypes.ScheduleTrigger => new[] { "time" },
            _ => Array.Empty<string>()
        };
        foreach (var key in keys)
        {
            Inspector.Children.Add(new TextBlock { Text = key, FontWeight = FontWeights.Bold, Foreground = Brushes.White, Margin = new Thickness(0, 6, 0, 2) });
            var box = new TextBox { Text = _selected.ConfigValue(key), FontFamily = new FontFamily("Consolas"), Tag = key };
            box.TextChanged += (_, _) =>
            {
                if (_selected != null && box.Tag is string configKey)
                    _selected.Config[configKey] = box.Text;
            };
            Inspector.Children.Add(box);
        }
    }
}
