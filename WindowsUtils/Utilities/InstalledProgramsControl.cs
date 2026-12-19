using System.Data;
using WindowsUtils.Core.SystemInfo;
using WindowsUtils.Localization;

namespace WindowsUtils.Utilities;

public class InstalledProgramsControl : UtilityControl
{
    private readonly DataGridView _grid;
    private readonly DataTable _table = new();
    private readonly TextBox _filterBox = new() { PlaceholderText = L.T("Filter by name or publisher..."), Width = 260 };
    private readonly Button _refreshButton = new() { Text = L.T("Refresh"), AutoSize = true };
    private readonly Label _statusLabel = new();

    public InstalledProgramsControl()
    {
        // Typed columns, so clicking Size or Installed sorts by value, not by the formatted text.
        _table.Columns.Add("Name", typeof(string));
        _table.Columns.Add("Version", typeof(string));
        _table.Columns.Add("Publisher", typeof(string));
        _table.Columns.Add("Size", typeof(long));
        _table.Columns.Add("Installed", typeof(DateTime));
        _table.Columns.Add("Scope", typeof(string));
        _table.Columns.Add("Location", typeof(string));


        _refreshButton.Click += async (_, _) => await LoadAsync();
        _filterBox.TextChanged += (_, _) => ApplyFilter();

        var topPanel = CreateToolbar(_refreshButton.AsAccent(), _filterBox, _statusLabel);

        _grid = CreateGrid();
        _grid.AutoGenerateColumns = false;
        AddBoundColumn(_grid, "Name", L.T("Name")).FillWeight = 50;
        AddBoundColumn(_grid, "Version", L.T("Version")).FillWeight = 22;
        AddBoundColumn(_grid, "Publisher", L.T("Publisher")).FillWeight = 28;
        // Short values: sized to their content so they are never cut off; Name and Publisher share the rest.
        AddBoundColumn(_grid, "Size", L.T("Size")).AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells;
        var installed = AddBoundColumn(_grid, "Installed", L.T("Installed"));
        installed.AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells;
        installed.DefaultCellStyle.Format = "d";
        AddBoundColumn(_grid, "Scope", L.T("Scope")).AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells;
        AddBoundColumn(_grid, "Location", L.T("Location")).Visible = false;
        _grid.DataSource = _table;
        _grid.CellFormatting += (_, e) =>
        {
            if (e.Value is long bytes && _grid.Columns[e.ColumnIndex].DataPropertyName == "Size")
            {
                e.Value = FormatBytes(bytes);
                e.FormattingApplied = true;
            }
        };
        _grid.CellToolTipTextNeeded += (_, e) =>
        {
            if (e.RowIndex >= 0 && _grid.Rows[e.RowIndex].DataBoundItem is DataRowView row && row["Location"] is string { Length: > 0 } location)
                e.ToolTipText = location;
        };

        AddScreenLayout(_grid, CreateNote(L.T("Read-only (registry Uninstall keys). Click a header to sort. Blank size/date: not recorded by the installer.")), topPanel);

        _ = LoadAsync();
    }

    private Task LoadAsync() =>
        LoadIntoAsync(_refreshButton, _statusLabel, L.T("Reading installed programs..."), () => FluentResults.Result.Ok(InstalledPrograms.Get()), programs =>
        {
            _table.BeginLoadData();
            _table.Rows.Clear();
            foreach (var p in programs)
            {
                _table.Rows.Add(p.Name, p.Version, p.Publisher, p.SizeBytes is long size ? size : DBNull.Value,
                    p.InstallDate is DateTime date ? date : DBNull.Value, p.Scope, p.InstallLocation);
            }
            _table.EndLoadData();
            ApplyFilter();
            _statusLabel.Text = L.F("{0} programs, {1} reported size.", programs.Count, FormatBytes(programs.Sum(p => p.SizeBytes ?? 0)));
        });

    private void ApplyFilter()
    {
        var filter = EscapeLike(_filterBox.Text);
        _table.DefaultView.RowFilter = filter.Length == 0
            ? ""
            : $"Name LIKE '%{filter}%' OR Publisher LIKE '%{filter}%'";
    }
}
