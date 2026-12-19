using System.Data;
using WindowsUtils.Core.Security;
using WindowsUtils.Core.SystemInfo;
using WindowsUtils.Localization;

namespace WindowsUtils.Utilities;

// Two lists on one page, switched with radio buttons: services and scheduled tasks. Both check the
// Authenticode signature of the file that runs and mark suspicious rows in red. Read-only.
public class ServicesTasksControl : UtilityControl
{
    private readonly RadioButton _servicesView = new() { Text = L.T("Services"), AutoSize = true, Checked = true };
    private readonly RadioButton _tasksView = new() { Text = L.T("Scheduled tasks"), AutoSize = true };
    private readonly TextBox _filterBox = new() { PlaceholderText = L.T("Filter by name, account or path..."), Width = 240 };
    private readonly CheckBox _suspiciousOnly = new() { Text = L.T("Only suspicious"), AutoSize = true };
    private readonly CheckBox _hideMicrosoftTasks = new() { Text = L.T("Hide built-in Microsoft tasks"), AutoSize = true, Checked = true };
    private readonly Button _refreshButton = new() { Text = L.T("Refresh"), AutoSize = true };
    private readonly Label _statusLabel = new();
    private readonly DataGridView _servicesGrid;
    private readonly DataGridView _tasksGrid;
    private readonly DataTable _services = new();
    private readonly DataTable _tasks = new();
    private IReadOnlyList<ServiceEntry> _serviceList = [];
    private ScheduledTaskList _taskList = new([], 0);
    private string _servicesError = "";
    private string _tasksError = "";
    private CancellationTokenSource? _cts;
    private bool _loading;

    public ServicesTasksControl()
    {
        foreach (var column in new[] { "DisplayName", "Name", "State", "StartMode", "Account", "Signature", "Warnings", "Path" })
            _services.Columns.Add(column, typeof(string));
        _services.Columns.Add("Suspicious", typeof(bool));
        foreach (var column in new[] { "Path", "State", "Triggers" })
            _tasks.Columns.Add(column, typeof(string));
        _tasks.Columns.Add("LastRun", typeof(DateTime));
        _tasks.Columns.Add("LastResult", typeof(string));
        _tasks.Columns.Add("NextRun", typeof(DateTime));
        foreach (var column in new[] { "RunAs", "Signature", "Warnings", "Action" })
            _tasks.Columns.Add(column, typeof(string));
        _tasks.Columns.Add("Suspicious", typeof(bool));
        _tasks.Columns.Add("Microsoft", typeof(bool));

        var topPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 46,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Padding = new Padding(4),
        };
        _refreshButton.Margin = new Padding(4, 6, 4, 4);
        _servicesView.Margin = new Padding(12, 11, 4, 4);
        _tasksView.Margin = new Padding(4, 11, 4, 4);
        _filterBox.Margin = new Padding(12, 8, 4, 4);
        _suspiciousOnly.Margin = new Padding(12, 11, 4, 4);
        _hideMicrosoftTasks.Margin = new Padding(8, 11, 4, 4);
        _statusLabel.AutoSize = true;
        _statusLabel.Margin = new Padding(12, 12, 4, 4);

        _refreshButton.Click += async (_, _) => await LoadAsync();
        _servicesView.CheckedChanged += (_, _) => ShowView();
        _filterBox.TextChanged += (_, _) => ApplyFilter();
        _suspiciousOnly.CheckedChanged += (_, _) => ApplyFilter();
        _hideMicrosoftTasks.CheckedChanged += (_, _) => ApplyFilter();

        topPanel.Controls.Add(_refreshButton.AsAccent());
        topPanel.Controls.Add(_servicesView);
        topPanel.Controls.Add(_tasksView);
        topPanel.Controls.Add(_filterBox);
        topPanel.Controls.Add(_suspiciousOnly);
        topPanel.Controls.Add(_hideMicrosoftTasks);
        topPanel.Controls.Add(_statusLabel);

        _servicesGrid = CreateGrid();
        _servicesGrid.AutoGenerateColumns = false;
        Column(_servicesGrid, "DisplayName", L.T("Display Name"), 22);
        Column(_servicesGrid, "Name", L.T("Name"), 12);
        Column(_servicesGrid, "State", L.T("State"), 0);
        Column(_servicesGrid, "StartMode", L.T("Start Type"), 0);
        Column(_servicesGrid, "Account", L.T("Account"), 12);
        Column(_servicesGrid, "Signature", L.T("Signature"), 16);
        Column(_servicesGrid, "Warnings", L.T("Warnings"), 14);
        Column(_servicesGrid, "Path", L.T("Path"), 24);
        _servicesGrid.DataSource = _services;
        _servicesGrid.CellFormatting += MarkSuspicious;

        _tasksGrid = CreateGrid();
        _tasksGrid.AutoGenerateColumns = false;
        Column(_tasksGrid, "Path", L.T("Task"), 24);
        Column(_tasksGrid, "State", L.T("State"), 0);
        Column(_tasksGrid, "Triggers", L.T("Triggers"), 10);
        Column(_tasksGrid, "LastRun", L.T("Last Run"), 0);
        Column(_tasksGrid, "LastResult", L.T("Last Result"), 0);
        Column(_tasksGrid, "NextRun", L.T("Next Run"), 0);
        Column(_tasksGrid, "RunAs", L.T("Run As"), 8);
        Column(_tasksGrid, "Signature", L.T("Signature"), 14);
        Column(_tasksGrid, "Warnings", L.T("Warnings"), 12);
        Column(_tasksGrid, "Action", L.T("Action"), 22);
        _tasksGrid.DataSource = _tasks;
        _tasksGrid.CellFormatting += MarkSuspicious;
        _tasksGrid.Visible = false;

        var note = new Label
        {
            Dock = DockStyle.Bottom,
            Height = 26,
            Text = L.T("Read-only. Red rows: unsigned or missing file, a user-writable folder, an unquoted path or an encoded command. Some task folders need Administrator."),
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(6, 0, 0, 0),
        };

        Controls.Add(_servicesGrid);
        Controls.Add(_tasksGrid);
        Controls.Add(note);
        Controls.Add(topPanel);

        ShowView();
        _ = LoadAsync();
    }

    // Fill weight 0 = size to content.
    private static void Column(DataGridView grid, string property, string header, int fillWeight)
    {
        var column = AddBoundColumn(grid, property, header);
        if (fillWeight == 0)
            column.AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells;
        else
        {
            column.FillWeight = fillWeight;
            column.MinimumWidth = 80;
        }
        if (column.ValueType == typeof(DateTime) || property is "LastRun" or "NextRun")
            column.DefaultCellStyle.Format = "g";
    }

    private static void MarkSuspicious(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (sender is DataGridView grid && e.RowIndex >= 0
            && grid.Rows[e.RowIndex].DataBoundItem is DataRowView row && row["Suspicious"] is true)
            e.CellStyle!.ForeColor = Theme.Danger;
    }

    private void ShowView()
    {
        var services = _servicesView.Checked;
        _servicesGrid.Visible = services;
        _tasksGrid.Visible = !services;
        _hideMicrosoftTasks.Visible = !services;
        UpdateStatus();
    }

    private async Task LoadAsync()
    {
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _refreshButton.Enabled = false;
        _loading = true;
        _statusLabel.Text = L.T("Reading services and tasks, checking signatures...");
        try
        {
            var servicesTask = Task.Run(() => WindowsServices.Get(token), token);
            var tasksTask = Task.Run(() => ScheduledTasks.Get(token), token);
            var services = await servicesTask;
            var tasks = await tasksTask;
            if (token.IsCancellationRequested)
                return;

            _servicesError = services.IsFailed ? services.Errors[0].Message : "";
            _serviceList = services.IsSuccess ? services.Value : [];
            _tasksError = tasks.IsFailed ? tasks.Errors[0].Message : "";
            _taskList = tasks.IsSuccess ? tasks.Value : new ScheduledTaskList([], 0);
            _loading = false;
            Fill();
        }
        catch (OperationCanceledException)
        {
            // A newer refresh replaced this one.
        }
        finally
        {
            if (!token.IsCancellationRequested)
                _refreshButton.Enabled = true;
        }
    }

    private void Fill()
    {
        _services.BeginLoadData();
        _services.Rows.Clear();
        foreach (var s in _serviceList)
        {
            _services.Rows.Add(s.DisplayName, s.Name, L.V(s.State), L.V(s.StartMode), s.Account, Signature(s.Signature),
                Warnings(s.Warnings), s.ExecutablePath ?? s.CommandLine, s.IsSuspicious);
        }
        _services.EndLoadData();

        _tasks.BeginLoadData();
        _tasks.Rows.Clear();
        foreach (var t in _taskList.Tasks)
        {
            _tasks.Rows.Add(t.Path, L.V(t.State), string.Join(", ", t.Triggers.Select(L.V)),
                t.LastRun is { } last ? last : DBNull.Value, L.V(t.LastResult),
                t.NextRun is { } next ? next : DBNull.Value, t.RunAs, Signature(t.Signature), Warnings(t.Warnings),
                t.Action, t.IsSuspicious, t.Path.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase));
        }
        _tasks.EndLoadData();
        ApplyFilter();
    }

    private static string Signature(FileSignature? signature) =>
        signature is null ? ""
            : signature.Signer is { } signer ? L.F("{0} ({1})", L.V(signature.State), signer) : L.V(signature.State);

    private static string Warnings(IReadOnlyList<string> warnings) => string.Join("; ", warnings.Select(L.V));

    private void ApplyFilter()
    {
        var text = _filterBox.Text.Trim()
            .Replace("[", "[[]")
            .Replace("%", "[%]")
            .Replace("*", "[*]")
            .Replace("'", "''");
        var conditions = new List<string>();
        if (_suspiciousOnly.Checked)
            conditions.Add("Suspicious = true");
        if (text.Length > 0)
            conditions.Add($"(DisplayName LIKE '%{text}%' OR Name LIKE '%{text}%' OR Account LIKE '%{text}%' OR Path LIKE '%{text}%')");
        _services.DefaultView.RowFilter = string.Join(" AND ", conditions);

        conditions.Clear();
        if (_suspiciousOnly.Checked)
            conditions.Add("Suspicious = true");
        else if (_hideMicrosoftTasks.Checked)
            conditions.Add("(Microsoft = false OR Suspicious = true)");
        if (text.Length > 0)
            conditions.Add($"(Path LIKE '%{text}%' OR Action LIKE '%{text}%' OR RunAs LIKE '%{text}%')");
        _tasks.DefaultView.RowFilter = string.Join(" AND ", conditions);
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        if (_loading)
            return;
        if (_servicesView.Checked)
        {
            _statusLabel.Text = _servicesError.Length > 0
                ? _servicesError
                : L.F("{0} services, {1} running, {2} suspicious.", _serviceList.Count,
                    _serviceList.Count(s => s.State == "Running"), _serviceList.Count(s => s.IsSuspicious));
        }
        else
        {
            _statusLabel.Text = _tasksError.Length > 0
                ? _tasksError
                : L.F("{0} tasks, {1} suspicious.", _taskList.Tasks.Count, _taskList.Tasks.Count(t => t.IsSuspicious))
                  + (_taskList.UnreadableFolders > 0 ? " " + L.F("{0} folder(s) need Administrator.", _taskList.UnreadableFolders) : "");
        }
    }
}
