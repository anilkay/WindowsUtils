using FluentResults;
using WindowsUtils.Core.IO;
using WindowsUtils.Localization;

namespace WindowsUtils.Utilities;

/// <summary>Which cleanup list a <see cref="CleanupListControl"/> shows.</summary>
public enum CleanupListKind
{
    Temp,
    DevCache,
}

/// <summary>
/// Shared screen for the two cleanup lists (Temp Cleaner and Dev Cache Cleaner): fixed locations with
/// file counts and sizes, tick the rows to choose, and Clean Selected asks for a confirmation listing
/// the real folders before running the matching Core cleaner.
/// </summary>
public class CleanupListControl : UtilityControl
{
    private readonly CleanupListKind _kind;
    private readonly DataGridView _grid;
    private readonly Button _scanButton = new() { Text = L.T("Scan"), AutoSize = true };
    private readonly Button _cleanButton = new() { Text = L.T("Clean Selected"), AutoSize = true, Enabled = false };
    private readonly Button _cancelButton = new() { Text = L.T("Cancel"), AutoSize = true, Enabled = false };
    private readonly Label _statusLabel = new();
    private CancellationTokenSource? _cts;

    public CleanupListControl(CleanupListKind kind)
    {
        _kind = kind;
        _scanButton.Click += async (_, _) => await ScanAsync();
        _cleanButton.Click += async (_, _) => await CleanAsync();
        _cancelButton.Click += (_, _) => _cts?.Cancel();

        var topPanel = CreateToolbar(_scanButton, _cleanButton.AsAccent(), _cancelButton, _statusLabel);

        // Unbound grid: only the checkbox column is editable.
        _grid = CreateGrid();
        _grid.ReadOnly = false;
        _grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "Clean", HeaderText = L.T("Clean") });
        (string Name, string Header)[] columns = kind == CleanupListKind.Temp
            ? [("Location", L.T("Location")), ("Files", L.T("Files")), ("Size", L.T("Total Size")), ("Cleanable", L.T("Cleanable")), ("Description", L.T("Description"))]
            : [("Location", L.T("Cache")), ("Files", L.T("Files")), ("Size", L.T("Size")), ("Description", L.T("Description"))];
        foreach (var (name, header) in columns)
            _grid.Columns.Add(name, header);
        // Everything but Description is sized to its content so numbers are never cut off;
        // the checkbox column is the only editable one.
        foreach (DataGridViewColumn column in _grid.Columns)
        {
            column.ReadOnly = column.Index != 0;
            column.AutoSizeMode = column.Name == "Description"
                ? DataGridViewAutoSizeColumnMode.Fill
                : DataGridViewAutoSizeColumnMode.AllCells;
        }
        MakeUnsortable(_grid);
        // Commit the checkbox right away so the Clean button sees the new state.
        _grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (_grid.IsCurrentCellDirty)
                _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };

        var note = CreateNote(kind == CleanupListKind.Temp
            ? L.F("Only these folders are touched. Files changed in the last {0:0} h or in use are kept. Deletes permanently.", TempCleaner.MinimumAge.TotalHours)
            : L.T("Clears the selected package caches completely; files in use are skipped. Packages download again when needed."));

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
        _statusLabel.Text = _kind == CleanupListKind.Temp
            ? L.T("Measuring temp and cache folders...")
            : L.T("Measuring package caches...");
        try
        {
            var locations = await Task.Run(() => _kind == CleanupListKind.Temp ? TempCleaner.GetLocations() : DevCacheCleaner.GetLocations(), token);
            long total = 0, cleanable = 0;
            foreach (var location in locations)
            {
                var kind = _kind;
                var size = await Task.Run(() => Measure(kind, location, token), token);
                // Nothing is ticked by default: cleaning is permanent, so the user ticks each location to clear.
                object[] values = kind == CleanupListKind.Temp
                    ? [false, L.V(location.Name), size.Files.ToString("N0"), FormatBytes(size.Bytes),
                       FormatBytes(size.CleanableBytes), L.V(location.Description)]
                    : [false, L.V(location.Name), size.Files.ToString("N0"), FormatBytes(size.Bytes),
                       L.V(location.Description)];
                var row = _grid.Rows[_grid.Rows.Add(values)];
                row.Tag = size;
                row.Cells["Location"].ToolTipText = string.Join(Environment.NewLine, location.Roots.Take(10));
                if (size.CleanableBytes == 0)
                    row.DefaultCellStyle.ForeColor = Theme.SubtleText;
                total += size.Bytes;
                cleanable += size.CleanableBytes;
            }
            _statusLabel.Text = _kind == CleanupListKind.Temp
                ? L.F("{0} in {1} locations; {2} can be cleaned.", FormatBytes(total), locations.Count, FormatBytes(cleanable))
                : locations.Count == 0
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
            FinishRun(cts);
        }
    }

    private async Task CleanAsync()
    {
        var selected = _grid.Rows.Cast<DataGridViewRow>()
            .Where(r => r.Cells["Clean"].Value is true && r.Tag is CleanupSize { CleanableBytes: > 0 })
            .Select(r => (CleanupSize)r.Tag!)
            .ToList();
        if (selected.Count == 0)
        {
            _statusLabel.Text = _kind == CleanupListKind.Temp
                ? L.T("Tick at least one location with something to clean.")
                : L.T("Tick at least one cache to clean.");
            return;
        }

        // The real folders are listed, so a surprising one (a TEMP pointing somewhere odd or an environment override) shows up before anything is deleted.
        var lines = selected.Select(s => "  " + L.F("{0}: {1} ({2:N0} files)", L.V(s.Location.Name), FormatBytes(s.CleanableBytes), s.CleanableFiles) + "\n"
            + string.Join("\n", s.Location.Roots.Take(3).Select(r => $"      {r}"))
            + (s.Location.Roots.Count > 3 ? "\n      " + L.F("...and {0} more folders", s.Location.Roots.Count - 3) : ""));
        var bytes = selected.Sum(s => s.CleanableBytes);
        var caption = _kind == CleanupListKind.Temp ? L.T("Clean Temp Files") : L.T("Clean Dev Caches");
        var question = _kind == CleanupListKind.Temp
            ? L.F("Permanently delete {0} of temporary files?", FormatBytes(bytes))
            : L.F("Permanently delete {0} of package cache files?", FormatBytes(bytes));
        var footer = _kind == CleanupListKind.Temp
            ? L.T("The files are not moved to the Recycle Bin. Files in use are skipped.")
            : L.T("The files are not moved to the Recycle Bin. Files in use are skipped. Packages download again when needed.");
        var message = question + "\n\n" + string.Join("\n", lines) + "\n\n" + footer;
        if (_kind == CleanupListKind.DevCache)
            message += "\n\n" + L.T("Close IDEs and build servers before cleaning: files they keep open are skipped and can leave a cache partially cleaned.");
        var answer = MessageBox.Show(message, caption, MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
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
                var kind = _kind;
                var result = await Task.Run(() => Clean(kind, size.Location, token), token);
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
            // Reported below: the location being cleaned when Cancel was pressed is not in the totals.
        }
        catch (Exception ex)
        {
            ShowCleaningError(ex);
        }
        finally
        {
            FinishRun(cts);
        }

        await ScanAsync();
        var refusedHeading = _kind == CleanupListKind.Temp
            ? L.T("Some locations were not cleaned:")
            : L.T("Some caches were not cleaned:");
        ShowRefused(refused, refusedHeading, caption);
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

    private static CleanupSize Measure(CleanupListKind kind, CleanupLocation location, CancellationToken cancellationToken) =>
        kind == CleanupListKind.Temp
            ? TempCleaner.Measure(location, cancellationToken)
            : DevCacheCleaner.Measure(location, cancellationToken);

    private static Result<CleanupResult> Clean(CleanupListKind kind, CleanupLocation location, CancellationToken cancellationToken) =>
        kind == CleanupListKind.Temp
            ? TempCleaner.Clean(location, cancellationToken)
            : DevCacheCleaner.Clean(location, cancellationToken);

    private void FinishRun(CancellationTokenSource cts)
    {
        if (ReferenceEquals(_cts, cts))
            _cts = null;
        SetBusy(false);
    }

    private static void ShowCleaningError(Exception ex) =>
        MessageBox.Show(L.F("Cleaning stopped: {0}", ex.Message), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Error);

    private void SetBusy(bool busy)
    {
        _scanButton.Enabled = !busy;
        _cleanButton.Enabled = !busy;
        _cancelButton.Enabled = busy;
        _grid.Enabled = !busy;
    }
}
