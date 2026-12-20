using System.Data;
using FluentResults;
using WindowsUtils.Core.IO;
using WindowsUtils.Localization;

namespace WindowsUtils.Utilities;

public class FolderSizeControl : UtilityControl
{
    private readonly DataTable _table = new();
    private readonly Label _statusLabel = new();
    private CancellationTokenSource? _cts;

    public FolderSizeControl()
    {
        _table.Columns.Add("Name", typeof(string));
        _table.Columns.Add("Type", typeof(string));
        _table.Columns.Add("Size", typeof(long));
        _table.Columns.Add("Share", typeof(double));

        var pathBox = new TextBox { PlaceholderText = L.T("Select a folder..."), Width = 376 };
        var browseButton = new Button { Text = L.T("Browse..."), AutoSize = true };
        var analyzeButton = new Button { Text = L.T("Analyze"), AutoSize = true }.AsAccent();
        var topPanel = CreateToolbar(pathBox, browseButton, analyzeButton, _statusLabel);
        browseButton.Click += async (_, _) =>
        {
            using var dialog = new FolderBrowserDialog();
            if (dialog.ShowDialog() == DialogResult.OK)
            {
                pathBox.Text = dialog.SelectedPath;
                await AnalyzeAsync(dialog.SelectedPath);
            }
        };
        analyzeButton.Click += async (_, _) => await AnalyzeAsync(pathBox.Text.Trim().Trim('"'));
        pathBox.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter)
                return;
            e.SuppressKeyPress = true;
            analyzeButton.PerformClick();
        };

        var grid = CreateGrid();
        grid.AutoGenerateColumns = false;
        AddBoundColumn(grid, "Name", L.T("Name")).FillWeight = 42;
        AddBoundColumn(grid, "Type", L.T("Type")).FillWeight = 14;
        AddBoundColumn(grid, "Size", L.T("Size")).FillWeight = 16;
        var share = AddBoundColumn(grid, "Share", L.T("Share of total"));
        share.FillWeight = 28;
        ShowPercentBar(grid, share, _ => Theme.Blue);
        ShowEmptyState(grid, "\uE8B7", L.T("Choose a folder to analyze"),
            L.T("Browse for a folder or paste its path and press Enter."), _statusLabel);
        grid.DataSource = _table;
        grid.CellFormatting += (_, e) =>
        {
            if (e.Value is long bytes)
            {
                e.Value = FormatBytes(bytes);
                e.FormattingApplied = true;
            }
        };
        Controls.Add(grid);
        Controls.Add(topPanel);
        Disposed += (_, _) => _cts?.Cancel();
    }

    private static Result<IReadOnlyList<FolderItem>> Scan(string path, CancellationToken token)
    {
        if (!Directory.Exists(path))
            return Result.Fail(L.T("Select an existing folder."));
        try
        {
            return Result.Ok(FileScanner.GetFolderContents(path, token));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result.Fail(new ExceptionalError(L.F("Error: {0}", ex.Message), ex));
        }
    }

    private async Task AnalyzeAsync(string path)
    {
        _cts?.Cancel();
        using var cts = new CancellationTokenSource();
        _cts = cts;
        var token = cts.Token;
        _statusLabel.Text = L.T("Analyzing...");
        _table.Rows.Clear();
        try
        {
            var result = await Task.Run(() => Scan(path, token), token);
            token.ThrowIfCancellationRequested();
            if (result.IsFailed)
            {
                _statusLabel.Text = result.Errors[0].Message;
                return;
            }
            var rows = result.Value;
            var total = rows.Sum(row => row.Size);
            _table.BeginLoadData();
            foreach (var item in rows)
                _table.Rows.Add(item.Name, item.IsFolder ? L.T("Folder") : L.T("File"), item.Size,
                    total > 0 ? 100.0 * item.Size / total : 0);
            _table.EndLoadData();
            _table.DefaultView.Sort = "Size DESC";
            _statusLabel.Text = L.F("Done: {0} items, total {1}.", rows.Count, FormatBytes(total));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // A newer analysis owns the results.
        }
        finally
        {
            if (ReferenceEquals(_cts, cts))
                _cts = null;
        }
    }
}
