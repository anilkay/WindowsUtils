using System.Data;
using WindowsUtils.Core.Net;
using WindowsUtils.Localization;

namespace WindowsUtils.Utilities;

public class OpenPortsControl : UtilityControl
{
    private readonly DataGridView _grid;
    private readonly DataTable _table = new();
    private readonly TextBox _filterBox = new() { PlaceholderText = L.T("Filter by process, port or address..."), Width = 260 };
    private readonly CheckBox _listeningOnly = new() { Text = L.T("Listening only"), AutoSize = true, Checked = true };
    private readonly Button _refreshButton = new() { Text = L.T("Refresh"), AutoSize = true };
    private readonly Label _statusLabel = new();
    private IReadOnlyList<PortEntry> _ports = [];

    public OpenPortsControl()
    {
        // Typed port columns, so clicking the header sorts numerically.
        _table.Columns.Add("Protocol", typeof(string));
        _table.Columns.Add("LocalAddress", typeof(string));
        _table.Columns.Add("LocalPort", typeof(int));
        _table.Columns.Add("RemoteAddress", typeof(string));
        _table.Columns.Add("RemotePort", typeof(int));
        _table.Columns.Add("State", typeof(string));
        _table.Columns.Add("ProcessId", typeof(int));
        _table.Columns.Add("ProcessName", typeof(string));


        _refreshButton.Click += async (_, _) => await LoadAsync();
        _filterBox.TextChanged += (_, _) => ApplyFilter();
        _listeningOnly.CheckedChanged += (_, _) => Fill();

        var topPanel = CreateToolbar(_refreshButton.AsAccent(), _filterBox, _listeningOnly, _statusLabel);

        _grid = CreateGrid();
        _grid.AutoGenerateColumns = false;
        AddBoundColumn(_grid, "Protocol", L.T("Protocol")).AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells;
        var localAddress = AddBoundColumn(_grid, "LocalAddress", L.T("Local Address"));
        localAddress.FillWeight = 26;
        localAddress.MinimumWidth = 120;
        AddBoundColumn(_grid, "LocalPort", L.T("Local Port")).AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells;
        var remoteAddress = AddBoundColumn(_grid, "RemoteAddress", L.T("Remote Address"));
        remoteAddress.FillWeight = 26;
        remoteAddress.MinimumWidth = 120;
        AddBoundColumn(_grid, "RemotePort", L.T("Remote Port")).AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells;
        AddBoundColumn(_grid, "State", L.T("State")).AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells;
        AddBoundColumn(_grid, "ProcessId", "PID").AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells;
        var process = AddBoundColumn(_grid, "ProcessName", L.T("Process"));
        process.FillWeight = 22;
        process.MinimumWidth = 110;
        _grid.DataSource = _table;

        AddScreenLayout(_grid, CreateNote(L.T("Read-only (like netstat -ano). Process names of other users' services need Administrator.")), topPanel);

        _ = LoadAsync();
    }

    private Task LoadAsync() =>
        LoadIntoAsync(_refreshButton, _statusLabel, L.T("Reading connection tables..."), OpenPorts.Get, ports =>
        {
            _ports = ports;
            Fill();
        });

    private void Fill()
    {
        var rows = _listeningOnly.Checked ? _ports.Where(p => p.IsListening).ToList() : _ports.ToList();
        _table.BeginLoadData();
        _table.Rows.Clear();
        foreach (var p in rows)
        {
            _table.Rows.Add(p.Protocol, p.LocalAddress, p.LocalPort, p.RemoteAddress,
                p.RemotePort is int remote ? remote : DBNull.Value, L.V(p.State), p.ProcessId, p.ProcessName);
        }
        _table.EndLoadData();
        ApplyFilter();
        var listening = _ports.Count(p => p.IsListening);
        _statusLabel.Text = L.F("{0} listening, {1} other connection(s).", listening, _ports.Count - listening);
    }

    private void ApplyFilter()
    {
        var filter = EscapeLike(_filterBox.Text);
        _table.DefaultView.RowFilter = filter.Length == 0
            ? ""
            : $"ProcessName LIKE '%{filter}%' OR LocalAddress LIKE '%{filter}%' OR RemoteAddress LIKE '%{filter}%' "
              + $"OR CONVERT(LocalPort, 'System.String') = '{filter}' OR CONVERT(RemotePort, 'System.String') = '{filter}' "
              + $"OR CONVERT(ProcessId, 'System.String') = '{filter}'";
    }
}
