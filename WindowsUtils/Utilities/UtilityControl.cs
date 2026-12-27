using System.Data;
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
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        Font = Theme.BodyFont;
    }

    /// <summary>Actions stay visible when the window narrows or a translated status needs another line.</summary>
    protected static FlowLayoutPanel CreateToolbar(params Control[] controls)
    {
        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(0, 0, 0, 8),
        };
        foreach (var item in controls)
        {
            var control = item is TextBox box ? FrameInput(box) : item;
            control.Anchor = AnchorStyles.Left;
            control.Margin = new Padding(4);
            if (control is Label label)
            {
                label.AutoSize = true;
                label.ForeColor = Theme.SubtleText;
                label.UseMnemonic = false;
                label.Visible = label.Text.Length > 0;
                label.TextChanged += (_, _) => label.Visible = label.Text.Length > 0;
                // FlowLayoutPanel wraps controls as units. Allow long messages to wrap internally too.
                bar.SizeChanged += (_, _) =>
                    label.MaximumSize = new Size(Math.Max(1, bar.ClientSize.Width - label.Margin.Horizontal), label.Font.Height * 4);
                label.AutoEllipsis = true;
            }
            bar.Controls.Add(control);
        }
        // File paths can give up some width before the actions need to wrap.
        if (controls.OfType<TextBox>().FirstOrDefault() is { Width: >= 300, Parent: Panel field })
        {
            var preferred = field.Width;
            bar.ClientSizeChanged += (_, _) =>
            {
                var fixedWidth = bar.Controls.Cast<Control>()
                    .Where(c => c != field && (c != controls[^1] || c is not Label))
                    .Sum(c => c.Width + c.Margin.Horizontal);
                field.Width = Math.Clamp(bar.ClientSize.Width - fixedWidth - field.Margin.Horizontal,
                    bar.LogicalToDeviceUnits(180), bar.LogicalToDeviceUnits(preferred));
            };
        }
        return bar;
    }

    /// <summary>A starting hint for tools that need a file, folder or host before they can show results.</summary>
    protected static void ShowEmptyState(DataGridView grid, string icon, string title, string hint, Label status)
    {
        status.TextChanged += (_, _) => grid.Invalidate();
        grid.Resize += (_, _) => grid.Invalidate();
        grid.Paint += (_, e) =>
        {
            int Px(int n) => grid.LogicalToDeviceUnits(n);
            if (grid.RowCount > 0 || status.Text.Length > 0 || grid.Height < Px(170))
                return;
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            int y = (grid.Height + grid.ColumnHeadersHeight - Px(122)) / 2;
            var badge = new Rectangle((grid.Width - Px(54)) / 2, y, Px(54), Px(54));
            g.Tile(badge, Px(16), Theme.NavSelected);
            g.Glyph(icon, Theme.Accent, badge, Theme.LargeIconFont);
            g.Label(title, Theme.TileFont, Theme.Text, new Rectangle(0, y + Px(66), grid.Width, Px(24)), TextFormatFlags.HorizontalCenter);
            g.Label(hint, Theme.BodyFont, Theme.SubtleText, new Rectangle(0, y + Px(94), grid.Width, Px(24)), TextFormatFlags.HorizontalCenter);
        };
    }

    /// <summary>Keep raw numeric values for sorting and expose the formatted percentage for copy and accessibility.</summary>
    protected static void ShowPercentBar(DataGridView grid, DataGridViewColumn column, Func<double, Color> color)
    {
        column.MinimumWidth = grid.LogicalToDeviceUnits(148);
        grid.CellFormatting += (_, e) =>
        {
            if (e.ColumnIndex != column.Index || e.Value is not double value)
                return;
            e.Value = L.F("{0:0.#}%", value);
            e.FormattingApplied = true;
        };
        grid.CellPainting += (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex != column.Index || e.Value is not double value || e.Graphics is not { } g)
                return;
            int Px(int n) => grid.LogicalToDeviceUnits(n);
            var bounds = e.CellBounds;
            e.Paint(e.ClipBounds, DataGridViewPaintParts.All & ~DataGridViewPaintParts.ContentForeground);
            var track = new Rectangle(bounds.X + Px(12), bounds.Y + (bounds.Height - Px(6)) / 2, bounds.Width - Px(88), Px(6));
            var state = g.Save();
            g.SetClip(e.ClipBounds, System.Drawing.Drawing2D.CombineMode.Intersect);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Tile(track, Px(3), Theme.Blend(Theme.Surface, color(value), .16));
            if (value > 0)
            {
                track.Width = Math.Max(Px(6), (int)Math.Round(track.Width * value / 100));
                g.Tile(track, Px(3), color(value));
            }
            g.Label(e.FormattedValue?.ToString() ?? "", Theme.BodyFont, Theme.Text,
                new Rectangle(bounds.Right - Px(74), bounds.Y, Px(60), bounds.Height), TextFormatFlags.Right);
            g.Restore(state);
            e.Handled = true;
        };
    }

    protected static FlowLayoutPanel CreateActionBar(params Control[] controls)
    {
        var bar = CreateToolbar(controls);
        bar.Dock = DockStyle.Bottom;
        bar.Padding = new Padding(0, 8, 0, 0);
        return bar;
    }

    protected static Panel FrameInput(TextBox box)
    {
        var frame = new Panel { Width = box.Width, Height = 34, Padding = new Padding(11, 7, 11, 5) };
        box.BorderStyle = BorderStyle.None;
        box.BackColor = Theme.HeaderFill;
        box.ForeColor = Theme.Text;
        box.Dock = DockStyle.Fill;
        box.AccessibleName ??= box.PlaceholderText;
        box.GotFocus += (_, _) => frame.Invalidate();
        box.LostFocus += (_, _) => frame.Invalidate();
        frame.MouseDown += (_, _) => box.Focus();
        frame.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            e.Graphics.Tile(frame.ClientRectangle, frame.LogicalToDeviceUnits(7), Theme.HeaderFill,
                box.Focused ? Theme.Accent : Theme.ControlBorder);
        };
        frame.Controls.Add(box);
        return frame;
    }

    protected static Label CreateNote(string text)
    {
        var note = new Label
        {
            Dock = DockStyle.Bottom,
            Font = Theme.SmallFont,
            ForeColor = Theme.SubtleText,
            Text = text,
            UseMnemonic = false,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(6, 9, 6, 1),
        };
        void Fit() => note.Height = note.GetPreferredSize(new Size(note.Width, 0)).Height;
        note.SizeChanged += (_, _) => Fit();
        note.TextChanged += (_, _) => Fit();
        Fit();
        return note;
    }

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

    /// <summary>Replaces all rows while data loading is suspended.</summary>
    protected static void ReloadRows<T>(DataTable table, IEnumerable<T> items, Func<T, object?[]> rowFactory)
    {
        table.BeginLoadData();
        try
        {
            table.Rows.Clear();
            foreach (var item in items)
                table.Rows.Add(rowFactory(item));
        }
        finally
        {
            table.EndLoadData();
        }
    }

    protected static string EscapeLike(string text) => text.Trim()
        .Replace("[", "[[]")
        .Replace("%", "[%]")
        .Replace("*", "[*]")
        .Replace("'", "''");

    /// <summary>Builds an OR-combined DataView LIKE filter, or an empty filter for blank text.</summary>
    protected static string BuildTextFilter(string text, params string[] columns)
    {
        var filter = EscapeLike(text);
        return filter.Length == 0
            ? ""
            : string.Join(" OR ", columns.Select(column => $"{column} LIKE '%{filter}%'"));
    }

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
        grid.ColumnAdded += (_, e) =>
        {
            var column = e.Column;
            if (column.InheritedAutoSizeMode == DataGridViewAutoSizeColumnMode.Fill)
                column.MinimumWidth = Math.Clamp(TextRenderer.MeasureText(column.HeaderText, Theme.SemiboldFont).Width
                    + grid.LogicalToDeviceUnits(34), grid.LogicalToDeviceUnits(60), grid.LogicalToDeviceUnits(160));
        };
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
