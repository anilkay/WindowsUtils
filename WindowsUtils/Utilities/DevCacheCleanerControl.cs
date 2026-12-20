using WindowsUtils.Core.IO;
using WindowsUtils.Localization;

namespace WindowsUtils.Utilities;

public class DevCacheCleanerControl : UtilityControl
{
    private readonly DataGridView _grid;
    private readonly Button _scanButton = new() { Text = L.T("Scan"), AutoSize = true };
    private readonly Button _cleanButton = new() { Text = L.T("Clean Selected"), AutoSize = true, Enabled = false };
    private readonly Button _cancelButton = new() { Text = L.T("Cancel"), AutoSize = true, Enabled = false };
    private readonly Label _statusLabel = new();
    private CancellationTokenSource? _cts;

    public DevCacheCleanerControl()
    {
        _scanButton.Click += async (_, _) => await ScanAsync();
        _cleanButton.Click += async (_, _) => await CleanAsync();
        _cancelButton.Click += (_, _) => _cts?.Cancel();

        var topPanel = CreateToolbar(_scanButton, _cleanButton.AsAccent(), _cancelButton, _statusLabel);

        // Unbound grid: only the checkbox column is editable.
        _grid = CreateGrid();
        _grid.ReadOnly = false;
        _grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "Clean", HeaderText = L.T("Clean") });
        _grid.Columns.Add("Cache", L.T("Cache"));
        _grid.Columns.Add("Files", L.T("Files"));
        _grid.Columns.Add("Size", L.T("Size"));
        _grid.Columns.Add("Description", L.T("Description"));
        // Everything but Description is sized to its content so numbers are never cut off.
        foreach (DataGridViewColumn column in _grid.Columns)
        {
            column.ReadOnly = column.Name != "Clean";
            if (column.Name != "Description")
                column.AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells;
        }
        MakeUnsortable(_grid);
        // Commit the checkbox right away so the Clean button sees the new state.
        _grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (_grid.IsCurrentCellDirty)
                _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };

        var note = CreateNote(L.T("Clears the selected package caches completely; files in use are skipped. Packages download again when needed."));
        AddScreenLayout(_grid, note, topPanel);

        _ = ScanAsync();
    }

    private async Task ScanAsync()
    {
        if (_cts is { } previous)
            await previous.CancelAsync();
        using var cts = new CancellationTokenSource();
        _cts = cts;
        var token = cts.Token;
        SetBusy(true);
        _grid.Rows.Clear();
        _statusLabel.Text = L.T("Measuring package caches...");
        try
        {
            var locations = await Task.Run(DevCacheCleaner.GetLocations, token);
            long total = 0;
            foreach (var location in locations)
            {
                var size = await Task.Run(() => DevCacheCleaner.Measure(location, token), token);
                var row = _grid.Rows[_grid.Rows.Add(size.Bytes > 0, L.V(location.Name), size.Files.ToString("N0"),
                    FormatBytes(size.Bytes), L.V(location.Description))];
                row.Tag = size;
                row.Cells["Cache"].ToolTipText = string.Join(Environment.NewLine, location.Roots.Take(10));
                if (size.Bytes == 0)
                    row.DefaultCellStyle.ForeColor = Theme.SubtleText;
                total += size.Bytes;
            }
            _statusLabel.Text = locations.Count == 0
                ? L.T("No developer cache folders found on this PC.")
                : L.F("{0} in {1} caches; all of it can be cleaned.", FormatBytes(total), locations.Count);
        }
        catch (OperationCanceledException)
        {
            _statusLabel.Text = L.T("Scan cancelled.");
        }
        catch (Exception ex)
        {
            _statusLabel.Text = L.F("Error: {0}", ex.Message);
        }
        finally
        {
            if (ReferenceEquals(_cts, cts))
                _cts = null;
            SetBusy(false);
        }
    }

    private async Task CleanAsync()
    {
        var selected = _grid.Rows.Cast<DataGridViewRow>()
            .Where(r => r.Cells["Clean"].Value is true && r.Tag is CleanupSize { Bytes: > 0 })
            .Select(r => (CleanupSize)r.Tag!)
            .ToList();
        if (selected.Count == 0)
        {
            _statusLabel.Text = L.T("Tick at least one cache to clean.");
            return;
        }

        // The real folders are listed, so a surprising one (an environment override) shows up before anything is deleted.
        var lines = selected.Select(s => "  " + L.F("{0}: {1} ({2:N0} files)", L.V(s.Location.Name), FormatBytes(s.Bytes), s.Files) + "\n"
            + string.Join("\n", s.Location.Roots.Take(3).Select(r => $"      {r}"))
            + (s.Location.Roots.Count > 3 ? "\n      " + L.F("...and {0} more folders", s.Location.Roots.Count - 3) : ""));
        var message = L.F("Permanently delete {0} of package cache files?", FormatBytes(selected.Sum(s => s.Bytes))) + "\n\n"
            + string.Join("\n", lines)
            + "\n\n" + L.T("The files are not moved to the Recycle Bin. Files in use are skipped. Packages download again when needed.");
        var answer = MessageBox.Show(message, L.T("Clean Dev Caches"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes)
            return;

        if (_cts is { } previous)
            await previous.CancelAsync();
        using var cts = new CancellationTokenSource();
        _cts = cts;
        var token = cts.Token;
        SetBusy(true);
        long deleted = 0, freed = 0, skipped = 0;
        var refused = new List<string>();
        try
        {
            foreach (var size in selected)
            {
                _statusLabel.Text = L.F("Cleaning {0}...", L.V(size.Location.Name));
                var result = await Task.Run(() => DevCacheCleaner.Clean(size.Location, token), token);
                if (result.IsFailed)
                {
                    refused.Add(result.Errors[0].Message);
                    continue;
                }
                deleted += result.Value.DeletedFiles;
                freed += result.Value.FreedBytes;
                skipped += result.Value.SkippedFiles;
            }
        }
        catch (OperationCanceledException)
        {
            // Reported below: the cache being cleaned when Cancel was pressed is not in the totals.
        }
        catch (Exception ex)
        {
            MessageBox.Show(L.F("Cleaning stopped: {0}", ex.Message), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            if (ReferenceEquals(_cts, cts))
                _cts = null;
            SetBusy(false);
        }

        await ScanAsync();
        ShowRefused(refused, L.T("Some caches were not cleaned:"), L.T("Clean Dev Caches"));
        if (WasCancelled(token))
        {
            _statusLabel.Text = L.T("Cleaning cancelled; some files may already be deleted (sizes above are current).") + " " + _statusLabel.Text;
            return;
        }
        _statusLabel.Text = (skipped > 0
                ? L.F("Freed {0} ({1:N0} files deleted, {2:N0} in use or protected were kept).", FormatBytes(freed), deleted, skipped)
                : L.F("Freed {0} ({1:N0} files deleted).", FormatBytes(freed), deleted))
            + " " + _statusLabel.Text;
    }

    private void SetBusy(bool busy)
    {
        _scanButton.Enabled = !busy;
        _cleanButton.Enabled = !busy;
        _cancelButton.Enabled = busy;
        _grid.Enabled = !busy;
    }
}
