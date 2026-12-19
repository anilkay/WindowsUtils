using System.Data;
using WindowsUtils.Core.Net;
using WindowsUtils.Localization;

namespace WindowsUtils.Utilities;

public class FirewallPortsControl : UtilityControl
{
    private readonly DataGridView _grid;
    private readonly DataTable _table = new();
    private readonly TextBox _filterBox = new() { PlaceholderText = L.T("Filter by rule name or port..."), Width = 260 };
    private readonly Button _refreshButton = new() { Text = L.T("Refresh"), AutoSize = true };
    private readonly Label _statusLabel = new();

    public FirewallPortsControl()
    {
        _table.Columns.Add("Protocol", typeof(string));
        _table.Columns.Add("LocalPorts", typeof(string));
        _table.Columns.Add("Name", typeof(string));
        _table.Columns.Add("Application", typeof(string));
        _table.Columns.Add("Profiles", typeof(string));


        _refreshButton.Click += async (_, _) => await LoadAsync();
        _filterBox.TextChanged += (_, _) => ApplyFilter();

        var topPanel = CreateToolbar(_refreshButton.AsAccent(), _filterBox, _statusLabel);

        _grid = CreateGrid();
        _grid.AutoGenerateColumns = false;
        AddBoundColumn(_grid, "Protocol", L.T("Protocol")).FillWeight = 10;
        AddBoundColumn(_grid, "LocalPorts", L.T("Local Ports")).FillWeight = 22;
        AddBoundColumn(_grid, "Name", L.T("Rule Name")).FillWeight = 38;
        AddBoundColumn(_grid, "Application", L.T("Application / Service")).FillWeight = 30;
        AddBoundColumn(_grid, "Profiles", L.T("Profiles")).FillWeight = 16;
        _grid.DataSource = _table;

        AddScreenLayout(_grid, CreateNote(L.T("Read-only view of enabled inbound allow rules (Windows Firewall).")), topPanel);

        _ = LoadAsync();
    }

    private Task LoadAsync() =>
        LoadIntoAsync(_refreshButton, _statusLabel, L.T("Reading firewall rules..."), () => FluentResults.Result.Ok(FirewallRules.GetInboundAllowRules()), rules =>
        {
            _table.Rows.Clear();
            foreach (var rule in rules)
                _table.Rows.Add(rule.Protocol, rule.LocalPorts, rule.Name, rule.Application, rule.Profiles);
            _table.DefaultView.Sort = "Protocol ASC, Name ASC";
            ApplyFilter();
            _statusLabel.Text = L.F("{0} enabled inbound allow rule(s).", rules.Count);
        });

    private void ApplyFilter()
    {
        var filter = EscapeLike(_filterBox.Text);
        _table.DefaultView.RowFilter = filter.Length == 0
            ? ""
            : $"Name LIKE '%{filter}%' OR LocalPorts LIKE '%{filter}%'";
    }
}
