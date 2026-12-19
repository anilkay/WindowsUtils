using FluentResults;
using WindowsUtils.Core;
using WindowsUtils.Localization;

namespace WindowsUtils.Utilities;

/// <summary>Base class for all utility screens with shared UI helpers.</summary>
public abstract class UtilityControl : UserControl
{
    protected UtilityControl()
    {
        Dock = DockStyle.Fill;
    }

    /// <summary>The bar at the top of a screen: controls left to right, each given the usual margin
    /// for its kind unless it already has its own (status labels also size to their text).</summary>
    protected static FlowLayoutPanel CreateToolbar(params Control[] controls)
    {
        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 46,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Padding = new Padding(4),
        };
        foreach (var control in controls)
        {
            if (control.Margin == DefaultControlMargin)
            {
                control.Margin = control switch
                {
                    ButtonBase and not CheckBox and not RadioButton => new Padding(4, 6, 4, 4),
                    CheckBox or RadioButton => new Padding(12, 11, 4, 4),
                    Label => new Padding(12, 12, 4, 4),
                    _ => new Padding(4, 8, 4, 4),
                };
            }
            if (control is Label)
                control.AutoSize = true;
            bar.Controls.Add(control);
        }
        return bar;
    }

    private static readonly Padding DefaultControlMargin = new Label().Margin;

    /// <summary>The one-line hint at the bottom of a screen.</summary>
    protected static Label CreateNote(string text) => new()
    {
        Dock = DockStyle.Bottom,
        Height = 26,
        Text = text,
        TextAlign = ContentAlignment.MiddleLeft,
        Padding = new Padding(6, 0, 0, 0),
    };

    /// <summary>Adds the usual screen layout in docking order: the filling body, then the bottom note, then the top bar.</summary>
    protected void AddScreenLayout(Control body, Control? note, Control toolbar)
    {
        Controls.Add(body);
        if (note is not null)
            Controls.Add(note);
        Controls.Add(toolbar);
    }

    /// <summary>Runs <paramref name="load"/> off the UI thread while <paramref name="button"/> is disabled and
    /// <paramref name="status"/> shows <paramref name="busyText"/>; then shows the value, or the failure's
    /// message. Unexpected exceptions read "Error: ..." in the status line, as before.</summary>
    protected static async Task LoadIntoAsync<T>(Button button, Label status, string busyText, Func<Result<T>> load, Action<T> show)
    {
        button.Enabled = false;
        status.Text = busyText;
        try
        {
            var result = await Task.Run(load);
            if (result.IsFailed)
                status.Text = result.Errors[0].Message;
            else
                show(result.Value);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            status.Text = L.F("Error: {0}", ex.GetBaseException().Message);
        }
        finally
        {
            button.Enabled = true;
        }
    }

    /// <summary>Sends the files of <paramref name="rows"/> (their FullPath column) to the Recycle Bin one by one,
    /// deletes the row of each recycled file, calls <paramref name="afterDelete"/>, then reports the outcome in
    /// <paramref name="status"/> and lists failures in a message box.</summary>
    protected void RecycleRows(IReadOnlyList<System.Data.DataRowView> rows, Label status, Action afterDelete)
    {
        var deleted = 0;
        var kept = 0;
        var failures = new List<string>();
        var owner = FindForm()?.Handle ?? Handle;
        foreach (var row in rows)
        {
            var path = (string)row["FullPath"];
            var error = TryRecycle(path, owner, out var recycled);
            if (error is not null)
                failures.Add($"{path}: {error}");
            else if (!recycled)
                kept++; // could not be recycled and the user declined permanent deletion
            else
            {
                row.Row.Delete();
                deleted++;
            }
        }

        afterDelete();
        status.Text = L.F("Deleted {0} file(s).", deleted)
            + (kept > 0 ? " " + L.F("Kept {0} that could not be recycled.", kept) : "")
            + (failures.Count > 0 ? " " + L.F("{0} failed.", failures.Count) : "");

        if (failures.Count > 0)
        {
            MessageBox.Show(
                string.Join(Environment.NewLine, failures.Take(5)),
                L.T("Some files could not be deleted"),
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    // Null when the shell call went through (recycled says whether the file is gone), else the error text.
    private static string? TryRecycle(string path, IntPtr owner, out bool recycled)
    {
        recycled = false;
        try
        {
            recycled = WindowsUtils.Core.IO.RecycleBin.SendToRecycleBin(path, owner);
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ex.Message;
        }
    }

    /// <summary>Escapes typed text for a DataView RowFilter LIKE pattern.</summary>
    /// <summary>
    /// True once Cancel was pressed for the run that owns <paramref name="token"/>. A method rather than an inline
    /// check: the token is cancelled from another handler, which Sonar's flow analysis cannot see (S2583).
    /// </summary>
    protected static bool WasCancelled(CancellationToken token) => token.IsCancellationRequested;

    /// <summary>Shows the reasons some items were not processed, or nothing when every item was.</summary>
    protected static void ShowRefused(IReadOnlyList<string> reasons, string heading, string caption)
    {
        if (reasons.Count == 0)
            return;
        MessageBox.Show(heading + "\n\n" + string.Join("\n", reasons), caption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    protected static string EscapeLike(string text) => text.Trim()
        .Replace("[", "[[]")
        .Replace("%", "[%]")
        .Replace("*", "[*]")
        .Replace("'", "''");

    protected static DataGridView CreateGrid()
    {
        var grid = new DataGridView
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToOrderColumns = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = false,
            RowHeadersVisible = false,
        };
        // Styled here (not in Theme.Apply) so the row height applies to rows added in constructors.
        Theme.StyleGrid(grid);
        return grid;
    }

    /// <summary>Adds a text column bound to a data source property.
    /// Explicit columns work even when DataSource is assigned before the control is parented
    /// (auto-generated columns are only created once the control gets a BindingContext).</summary>
    protected static DataGridViewTextBoxColumn AddBoundColumn(DataGridView grid, string propertyName, string header)
    {
        var column = new DataGridViewTextBoxColumn
        {
            Name = propertyName,
            HeaderText = header,
            DataPropertyName = propertyName,
        };
        grid.Columns.Add(column);
        return column;
    }

    /// <summary>Disables sorting for grids that are filled manually (unbound).</summary>
    protected static void MakeUnsortable(DataGridView grid)
    {
        foreach (DataGridViewColumn column in grid.Columns)
            column.SortMode = DataGridViewColumnSortMode.NotSortable;
    }

    protected static string FormatBytes(long bytes) => ByteFormatter.FormatBytes(bytes);
}
