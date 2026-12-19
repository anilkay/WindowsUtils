using WindowsUtils.Core.SystemInfo;
using WindowsUtils.Localization;

namespace WindowsUtils.Utilities;

// One column per physical disk, one row per property: there are rarely more than a few disks,
// and eleven properties side by side do not fit the window.
public class DiskHealthControl : UtilityControl
{
    private static readonly string[] Properties =
    [
        "Name",
        "Type",
        "Size",
        "Health",
        "Operational status",
        "SMART failure prediction",
        "Temperature",
        "Wear",
        "Power-on hours",
        "Uncorrected read errors",
        "Uncorrected write errors",
        "Start/stop cycles",
    ];

    private readonly DataGridView _grid;
    private readonly Button _refreshButton = new() { Text = L.T("Refresh"), AutoSize = true };
    private readonly Label _statusLabel = new();

    public DiskHealthControl()
    {
        _refreshButton.Click += async (_, _) => await LoadAsync();

        var topPanel = CreateToolbar(_refreshButton.AsAccent(), _statusLabel);

        _grid = CreateGrid();
        _grid.SelectionMode = DataGridViewSelectionMode.CellSelect;

        AddScreenLayout(_grid, CreateNote(L.T("Read-only. Temperature, wear and error counters need Administrator and a drive that reports them.")), topPanel);

        _ = LoadAsync();
    }

    private Task LoadAsync() =>
        LoadIntoAsync(_refreshButton, _statusLabel, L.T("Reading disk health..."), DiskHealth.Get, disks =>
        {
            Fill(disks);
            var attention = disks.Count(d => d.NeedsAttention);
            _statusLabel.Text = attention == 0
                ? L.F("{0} disk(s), all healthy.", disks.Count)
                : L.F("{0} disk(s), {1} need attention.", disks.Count, attention);
        });

    private void Fill(IReadOnlyList<DiskHealthInfo> disks)
    {
        _grid.Rows.Clear();
        _grid.Columns.Clear();
        var property = new DataGridViewTextBoxColumn { Name = "Property", HeaderText = "", AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells };
        property.DefaultCellStyle.ForeColor = Theme.SubtleText;
        _grid.Columns.Add(property);
        foreach (var disk in disks)
            _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = L.F("Disk {0}", disk.DeviceId), FillWeight = 70f / Math.Max(1, disks.Count) });
        MakeUnsortable(_grid);

        var values = disks.Select(Values).ToList();
        for (var row = 0; row < Properties.Length; row++)
        {
            var cells = new object[disks.Count + 1];
            cells[0] = L.T(Properties[row]);
            for (var d = 0; d < disks.Count; d++)
                cells[d + 1] = values[d][row];
            _grid.Rows.Add(cells);
        }

        // Mark the problem cells, not the whole disk.
        for (var d = 0; d < disks.Count; d++)
        {
            var disk = disks[d];
            if (disk.Health != "Healthy")
                _grid.Rows[3].Cells[d + 1].Style.ForeColor = Theme.Danger;
            if (disk.PredictsFailure == true)
                _grid.Rows[5].Cells[d + 1].Style.ForeColor = Theme.Danger;
            if (disk.WearPercent >= 90)
                _grid.Rows[7].Cells[d + 1].Style.ForeColor = Theme.Danger;
            if (disk.ReadErrorsUncorrected > 0)
                _grid.Rows[9].Cells[d + 1].Style.ForeColor = Theme.Danger;
            if (disk.WriteErrorsUncorrected > 0)
                _grid.Rows[10].Cells[d + 1].Style.ForeColor = Theme.Danger;
        }
    }

    // Same order as Properties.
    private static string[] Values(DiskHealthInfo d) =>
    [
        d.Name,
        $"{L.V(d.MediaType)}, {L.V(d.BusType)}",
        FormatBytes(d.SizeBytes),
        L.V(d.Health),
        string.Join(", ", d.OperationalStatus.Split(", ").Select(L.V)),
        d.PredictsFailure switch { true => L.T("Failure predicted"), false => L.T("No failure predicted"), null => NotReported },
        d.TemperatureC is { } t ? $"{t} °C" + (d.TemperatureMaxC is { } max ? " " + L.F("(max {0} °C)", max) : "") : NotReported,
        d.WearPercent is { } w ? $"{w}%" : NotReported,
        d.PowerOnHours is { } h ? $"{h:N0}" : NotReported,
        d.ReadErrorsUncorrected?.ToString("N0") ?? NotReported,
        d.WriteErrorsUncorrected?.ToString("N0") ?? NotReported,
        d.StartStopCycles?.ToString("N0") ?? NotReported,
    ];

    private static string NotReported => L.T("Not reported");
}
