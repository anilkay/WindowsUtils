using System.Data;
using WindowsUtils.Core.SystemInfo;
using WindowsUtils.Localization;

namespace WindowsUtils.Utilities;

// Three views switched with radio buttons: a summary (battery health + hardware), the installed device
// drivers, and devices with a problem (Device Manager's warning icon). Read-only.
public class HardwareReportControl : UtilityControl
{
    private const string DeviceColumn = "Device";
    private const string ClassColumn = "Class";

    private readonly RadioButton _summaryView = new() { Text = L.T("Battery and hardware"), AutoSize = true, Checked = true };
    private readonly RadioButton _driversView = new() { Text = L.T("Drivers"), AutoSize = true };
    private readonly RadioButton _problemsView = new() { Text = L.T("Problem devices"), AutoSize = true };
    private readonly TextBox _filterBox = new() { PlaceholderText = L.T("Filter by device, class or provider..."), Width = 240 };
    private readonly CheckBox _unsignedOnly = new() { Text = L.T("Only unsigned"), AutoSize = true };
    private readonly Button _refreshButton = new() { Text = L.T("Refresh"), AutoSize = true };
    private readonly Label _statusLabel = new();
    private readonly DataGridView _summaryGrid;
    private readonly DataGridView _driversGrid;
    private readonly DataGridView _problemsGrid;
    private readonly DataTable _drivers = new();
    private string _summaryStatus = "", _driversStatus = "", _problemsStatus = "";
    private bool _loading;

    public HardwareReportControl()
    {
        foreach (var column in new[] { DeviceColumn, ClassColumn, "Provider", "Version" })
            _drivers.Columns.Add(column, typeof(string));
        _drivers.Columns.Add("Date", typeof(DateTime));
        foreach (var column in new[] { "Signed", "Signer", "Inf" })
            _drivers.Columns.Add(column, typeof(string));
        _drivers.Columns.Add("Unsigned", typeof(bool));

        var topPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 46,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Padding = new Padding(4),
        };
        _refreshButton.Margin = new Padding(4, 6, 4, 4);
        _summaryView.Margin = new Padding(12, 11, 4, 4);
        _driversView.Margin = new Padding(4, 11, 4, 4);
        _problemsView.Margin = new Padding(4, 11, 4, 4);
        _filterBox.Margin = new Padding(12, 8, 4, 4);
        _unsignedOnly.Margin = new Padding(8, 11, 4, 4);
        _statusLabel.AutoSize = true;
        _statusLabel.Margin = new Padding(12, 12, 4, 4);

        _refreshButton.Click += async (_, _) => await LoadAsync();
        foreach (var view in new[] { _summaryView, _driversView, _problemsView })
            view.CheckedChanged += (_, _) => ShowView();
        _filterBox.TextChanged += (_, _) => ApplyFilter();
        _unsignedOnly.CheckedChanged += (_, _) => ApplyFilter();

        topPanel.Controls.Add(_refreshButton.AsAccent());
        topPanel.Controls.Add(_summaryView);
        topPanel.Controls.Add(_driversView);
        topPanel.Controls.Add(_problemsView);
        topPanel.Controls.Add(_filterBox);
        topPanel.Controls.Add(_unsignedOnly);
        topPanel.Controls.Add(_statusLabel);

        _summaryGrid = CreateGrid();
        _summaryGrid.SelectionMode = DataGridViewSelectionMode.CellSelect;
        _summaryGrid.Columns.Add("Property", L.T("Property"));
        _summaryGrid.Columns.Add("Value", L.T("Value"));
        _summaryGrid.Columns[0].FillWeight = 30;
        _summaryGrid.Columns[1].FillWeight = 70;
        MakeUnsortable(_summaryGrid);

        _driversGrid = CreateGrid();
        _driversGrid.AutoGenerateColumns = false;
        AddBoundColumn(_driversGrid, DeviceColumn, L.T(DeviceColumn)).FillWeight = 30;
        AddBoundColumn(_driversGrid, ClassColumn, L.T(ClassColumn)).AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells;
        AddBoundColumn(_driversGrid, "Provider", L.T("Provider")).FillWeight = 16;
        AddBoundColumn(_driversGrid, "Version", L.T("Version")).AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells;
        var date = AddBoundColumn(_driversGrid, "Date", L.T("Date"));
        date.AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells;
        date.DefaultCellStyle.Format = "d";
        AddBoundColumn(_driversGrid, "Signed", L.T("Signed")).AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells;
        AddBoundColumn(_driversGrid, "Signer", L.T("Signer")).FillWeight = 18;
        AddBoundColumn(_driversGrid, "Inf", "INF").AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells;
        _driversGrid.DataSource = _drivers;
        _driversGrid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex >= 0 && _driversGrid.Rows[e.RowIndex].DataBoundItem is DataRowView row && row["Unsigned"] is true)
                e.CellStyle!.ForeColor = Theme.Danger;
        };

        _problemsGrid = CreateGrid();
        _problemsGrid.Columns.Add(DeviceColumn, L.T(DeviceColumn));
        _problemsGrid.Columns.Add(ClassColumn, L.T(ClassColumn));
        _problemsGrid.Columns.Add("Code", L.T("Code"));
        _problemsGrid.Columns.Add("Problem", L.T("Problem"));
        _problemsGrid.Columns.Add("Id", L.T("Device ID"));
        _problemsGrid.Columns[0].FillWeight = 28;
        _problemsGrid.Columns[1].AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells;
        _problemsGrid.Columns[2].AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells;
        _problemsGrid.Columns[3].FillWeight = 26;
        _problemsGrid.Columns[4].FillWeight = 34;
        MakeUnsortable(_problemsGrid);

        var note = new Label
        {
            Dock = DockStyle.Bottom,
            Height = 26,
            Text = L.T("Read-only. Battery capacity and cycle count come from the battery driver; desktops, servers and virtual machines have no battery."),
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(6, 0, 0, 0),
        };

        Controls.Add(_summaryGrid);
        Controls.Add(_driversGrid);
        Controls.Add(_problemsGrid);
        Controls.Add(note);
        Controls.Add(topPanel);

        ShowView();
        _ = LoadAsync();
    }

    private void ShowView()
    {
        _summaryGrid.Visible = _summaryView.Checked;
        _driversGrid.Visible = _driversView.Checked;
        _problemsGrid.Visible = _problemsView.Checked;
        _filterBox.Visible = _unsignedOnly.Visible = _driversView.Checked;
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        if (_loading)
            return;
        if (_summaryView.Checked)
            _statusLabel.Text = _summaryStatus;
        else if (_driversView.Checked)
            _statusLabel.Text = _driversStatus;
        else
            _statusLabel.Text = _problemsStatus;
    }

    private async Task LoadAsync()
    {
        _refreshButton.Enabled = false;
        _loading = true;
        _statusLabel.Text = L.T("Reading battery, devices and drivers...");
        try
        {
            var (power, hardware, drivers, problems) = await Task.Run(() =>
                (PowerInfo.Get(), HardwareReport.GetSummary(), HardwareReport.GetDrivers(), HardwareReport.GetProblemDevices()));

            FillSummary(power, hardware);
            FillDrivers(drivers);
            FillProblems(problems);
        }
        finally
        {
            _loading = false;
            _refreshButton.Enabled = true;
            UpdateStatus();
        }
    }

    private void FillDrivers(FluentResults.Result<IReadOnlyList<DriverEntry>> drivers)
    {
        _drivers.BeginLoadData();
        _drivers.Rows.Clear();
        if (drivers.IsSuccess)
        {
            foreach (var d in drivers.Value)
            {
                _drivers.Rows.Add(d.Device, L.V(d.DeviceClass), d.Provider, d.Version, d.Date is { } when ? when : DBNull.Value,
                    d.IsSigned switch { true => L.T("Yes"), false => L.T("No"), null => "" }, d.Signer, d.InfName, d.IsSigned == false);
            }
        }
        _drivers.EndLoadData();
        _driversStatus = drivers.IsFailed
            ? drivers.Errors[0].Message
            : L.F("{0} driver(s), {1} unsigned.", drivers.Value.Count, drivers.Value.Count(d => d.IsSigned == false));
        ApplyFilter();
    }

    private void FillProblems(FluentResults.Result<IReadOnlyList<ProblemDevice>> problems)
    {
        _problemsGrid.Rows.Clear();
        var hasProblems = problems.IsSuccess && problems.Value.Count > 0;
        if (hasProblems)
        {
            foreach (var p in problems.Value)
                _problemsGrid.Rows.Add(p.Name, L.V(p.DeviceClass), p.ErrorCode, ProblemText(p), p.DeviceId);
        }
        if (problems.IsFailed)
            _problemsStatus = problems.Errors[0].Message;
        else if (hasProblems)
            _problemsStatus = L.F("{0} device(s) with a problem.", problems.Value.Count);
        else
            _problemsStatus = L.T("No device has a problem.");
        _problemsView.Text = hasProblems ? L.F("Problem devices ({0})", problems.Value.Count) : L.T("Problem devices");
        _problemsView.ForeColor = hasProblems ? Theme.Danger : Theme.Text;
    }

    private static string ProblemText(ProblemDevice p) =>
        p.Problem.StartsWith("Problem code ", StringComparison.Ordinal) ? L.F("Problem code {0}", p.ErrorCode) : L.V(p.Problem);

    private void FillSummary(PowerReport power, FluentResults.Result<IReadOnlyList<HardwareItem>> hardware)
    {
        _summaryGrid.Rows.Clear();
        FillBattery(power);
        FillHardware(power, hardware);
    }

    private void FillBattery(PowerReport power)
    {
        Heading(L.T("Battery"));
        if (!power.HasBattery)
        {
            Add(L.T("Battery"), L.T("No battery detected (desktop, server or virtual machine)."));
            return;
        }
        Add(L.T("Power source"), L.V(power.PowerSource));
        Add(L.T("Charge"), (power.ChargePercent is { } percent ? $"{percent}%, " : "") + L.V(power.ChargeState));
        foreach (var b in power.Batteries)
            AddBattery(b);
    }

    private void AddBattery(BatteryDetails b)
    {
        Add(L.T("Battery"), b.Name + (b.Manufacturer is null ? "" : $" ({b.Manufacturer})") + (b.Chemistry is null ? "" : $", {L.V(b.Chemistry)}"));
        Add(L.T("Design capacity"), b.DesignCapacity is { } design ? $"{design:N0} mWh" : NotReported);
        Add(L.T("Full charge capacity"), b.FullChargeCapacity is { } full ? $"{full:N0} mWh" : NotReported);
        Add(L.T("Health"), b.HealthPercent is { } health ? $"{health:0.#}%" : NotReported, b.HealthPercent < 60);
        Add(L.T("Cycle count"), b.CycleCount?.ToString("N0") ?? NotReported);
        Add(L.T("State"), b.State is null ? NotReported : L.V(b.State));
    }

    private void FillHardware(PowerReport power, FluentResults.Result<IReadOnlyList<HardwareItem>> hardware)
    {
        Heading(L.T("Hardware"));
        if (hardware.IsFailed)
        {
            Add(L.T("Status"), hardware.Errors[0].Message, true);
            _summaryStatus = hardware.Errors[0].Message;
            return;
        }
        foreach (var item in hardware.Value)
            Add(L.V(item.Component), item.Value);
        _summaryStatus = power.HasBattery
            ? L.F("{0} battery(ies), {1} hardware item(s).", power.Batteries.Count, hardware.Value.Count)
            : L.F("No battery, {0} hardware item(s).", hardware.Value.Count);
    }

    private void Heading(string text)
    {
        var row = _summaryGrid.Rows[_summaryGrid.Rows.Add(text, "")];
        row.Cells[0].Style.Font = Theme.SemiboldFont;
    }

    private void Add(string property, string value, bool attention = false)
    {
        var row = _summaryGrid.Rows[_summaryGrid.Rows.Add(property, value)];
        row.Cells[0].Style.ForeColor = Theme.SubtleText;
        if (attention)
            row.Cells[1].Style.ForeColor = Theme.Danger;
    }

    private void ApplyFilter()
    {
        var text = _filterBox.Text.Trim()
            .Replace("[", "[[]")
            .Replace("%", "[%]")
            .Replace("*", "[*]")
            .Replace("'", "''");
        var conditions = new List<string>();
        if (_unsignedOnly.Checked)
            conditions.Add("Unsigned = true");
        if (text.Length > 0)
            conditions.Add($"(Device LIKE '%{text}%' OR Class LIKE '%{text}%' OR Provider LIKE '%{text}%' OR Inf LIKE '%{text}%')");
        _drivers.DefaultView.RowFilter = string.Join(" AND ", conditions);
    }

    private static string NotReported => L.T("Not reported");
}
