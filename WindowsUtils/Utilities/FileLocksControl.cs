using System.Data;
using WindowsUtils.Core.IO;
using WindowsUtils.Localization;

namespace WindowsUtils.Utilities;

public class FileLocksControl : UtilityControl
{
    private readonly DataGridView _grid;
    private readonly DataTable _table = new();
    private readonly TextBox _pathBox = new() { PlaceholderText = L.T("Select a file..."), Width = 420 };
    private readonly Button _checkButton = new() { Text = L.T("Check Locks"), AutoSize = true };
    private readonly Label _statusLabel = new();

    public FileLocksControl()
    {
        _table.Columns.Add("Process", typeof(string));
        _table.Columns.Add("ProcessId", typeof(int));
        _table.Columns.Add("Service", typeof(string));
        _table.Columns.Add("Type", typeof(string));
        _table.Columns.Add("Application", typeof(string));

        var browseButton = new Button { Text = L.T("Browse..."), AutoSize = true };
        _checkButton.AsAccent();

        _pathBox.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                _ = CheckAsync();
            }
        };
        browseButton.Click += (_, _) => Browse();
        _checkButton.Click += async (_, _) => await CheckAsync();
        _statusLabel.Text = L.T("Select a file, then check which processes have it open.");

        var topPanel = CreateToolbar(_pathBox, browseButton, _checkButton, _statusLabel);

        _grid = CreateGrid();
        _grid.AutoGenerateColumns = false;
        AddBoundColumn(_grid, "Process", L.T("Process")).FillWeight = 22;
        AddBoundColumn(_grid, "ProcessId", "PID").AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells;
        AddBoundColumn(_grid, "Service", L.T("Service")).FillWeight = 18;
        AddBoundColumn(_grid, "Type", L.T("Type")).FillWeight = 16;
        AddBoundColumn(_grid, "Application", L.T("Application")).FillWeight = 34;
        _grid.DataSource = _table;

        AddScreenLayout(_grid, CreateNote(L.T("Read-only: uses the Windows Restart Manager and does not close files or end processes.")), topPanel);
    }

    private void Browse()
    {
        using var dialog = new OpenFileDialog { Filter = L.T("All files (*.*)|*.*") };
        if (dialog.ShowDialog() != DialogResult.OK)
            return;
        _pathBox.Text = dialog.FileName;
        _ = CheckAsync();
    }

    private async Task CheckAsync()
    {
        var path = _pathBox.Text.Trim().Trim('"');
        _table.Rows.Clear();
        if (!File.Exists(path))
        {
            _statusLabel.Text = L.T("Select an existing file first.");
            return;
        }

        _checkButton.Enabled = false;
        _statusLabel.Text = L.T("Checking which processes have the file open...");
        try
        {
            var result = await Task.Run(() => FileLocks.Get(path));
            if (result.IsFailed)
            {
                _statusLabel.Text = result.Errors[0].Message;
                return;
            }
            var locks = result.Value;
            foreach (var entry in locks)
            {
                var process = entry.ProcessName.Length > 0 ? entry.ProcessName
                    : entry.AppName.Length > 0 ? entry.AppName
                    : "?";
                _table.Rows.Add(process, entry.ProcessId, entry.ServiceName, L.V(entry.ApplicationType), entry.AppName);
            }
            _statusLabel.Text = locks.Count == 0
                ? L.T("No process has this file open.")
                : L.F("{0} process(es) have this file open.", locks.Count);
        }
        catch (Exception ex)
        {
            _statusLabel.Text = L.F("Error: {0}", ex.Message);
        }
        finally
        {
            _checkButton.Enabled = true;
        }
    }
}
