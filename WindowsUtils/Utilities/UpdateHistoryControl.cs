using System.Data;
using WindowsUtils.Core.SystemInfo;
using WindowsUtils.Localization;

namespace WindowsUtils.Utilities;

public class UpdateHistoryControl : UtilityControl
{
    private readonly DataGridView _grid;
    private readonly DataTable _table = new();
    private readonly TextBox _filterBox = new() { PlaceholderText = L.T("Filter by title or KB..."), Width = 260 };
    private readonly CheckBox _failedOnly = new() { Text = L.T("Failed only"), AutoSize = true };
    private readonly Button _refreshButton = new() { Text = L.T("Refresh"), AutoSize = true };
    private readonly Label _statusLabel = new();

    public UpdateHistoryControl()
    {
        _table.Columns.Add("Date", typeof(DateTime));
        _table.Columns.Add("Title", typeof(string));
        _table.Columns.Add("Kb", typeof(string));
        _table.Columns.Add("Operation", typeof(string));
        _table.Columns.Add("Result", typeof(string));
        _table.Columns.Add("Succeeded", typeof(bool));
        _table.Columns.Add("ErrorCode", typeof(string));


        _refreshButton.Click += async (_, _) => await LoadAsync();
        _filterBox.TextChanged += (_, _) => ApplyFilter();
        _failedOnly.CheckedChanged += (_, _) => ApplyFilter();

        var topPanel = CreateToolbar(_refreshButton.AsAccent(), _filterBox, _failedOnly, _statusLabel);

        _grid = CreateGrid();
        _grid.AutoGenerateColumns = false;
        var date = AddBoundColumn(_grid, "Date", L.T("Date"));
        date.AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells;
        date.DefaultCellStyle.Format = "g";
        var title = AddBoundColumn(_grid, "Title", L.T("Update"));
        title.FillWeight = 70;
        title.MinimumWidth = 240;
        AddBoundColumn(_grid, "Kb", "KB").AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells;
        AddBoundColumn(_grid, "Operation", L.T("Operation")).AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells;
        AddBoundColumn(_grid, "Result", L.T("Result")).AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells;
        AddBoundColumn(_grid, "ErrorCode", L.T("Error Code")).AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells;
        _grid.DataSource = _table;
        _grid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex >= 0 && _grid.Columns[e.ColumnIndex].DataPropertyName == "Result"
                && _grid.Rows[e.RowIndex].DataBoundItem is DataRowView { Row: var row } && row["Succeeded"] is false)
            {
                e.CellStyle!.ForeColor = Theme.Danger;
            }
        };

        AddScreenLayout(_grid, CreateNote(L.T("Read-only (Windows Update Agent history, newest first, up to 500 entries).")), topPanel);

        _ = LoadAsync();
    }

    private Task LoadAsync() =>
        LoadIntoAsync(_refreshButton, _statusLabel, L.T("Reading Windows Update history..."), () => WindowsUpdateHistory.Get(500), entries =>
        {
            _table.BeginLoadData();
            _table.Rows.Clear();
            foreach (var e in entries)
                _table.Rows.Add(e.Date, e.Title, e.KbArticle, L.V(e.Operation), L.V(e.ResultText), e.Succeeded, e.ErrorCode);
            _table.EndLoadData();
            _table.DefaultView.Sort = "Date DESC";
            ApplyFilter();
            _statusLabel.Text = L.F("{0} entries, {1} failed.", entries.Count, entries.Count(e => !e.Succeeded));
        });

    private void ApplyFilter()
    {
        var filter = EscapeLike(_filterBox.Text);
        var parts = new List<string>();
        if (filter.Length > 0)
            parts.Add($"(Title LIKE '%{filter}%' OR Kb LIKE '%{filter}%')");
        if (_failedOnly.Checked)
            parts.Add("Succeeded = false");
        _table.DefaultView.RowFilter = string.Join(" AND ", parts);
    }
}
