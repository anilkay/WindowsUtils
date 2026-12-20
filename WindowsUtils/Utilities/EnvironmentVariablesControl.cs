using System.Collections;
using System.Data;
using WindowsUtils.Localization;

namespace WindowsUtils.Utilities;

public class EnvironmentVariablesControl : UtilityControl
{
    private readonly DataGridView _grid;
    private readonly DataTable _table = new();
    private readonly ComboBox _targetBox = new();

    public EnvironmentVariablesControl()
    {
        _table.Columns.Add("Name", typeof(string));
        _table.Columns.Add("Value", typeof(string));

        _targetBox.DropDownStyle = ComboBoxStyle.DropDownList;
        _targetBox.Items.AddRange([L.T("User"), L.T("Machine"), L.T("Process")]);
        _targetBox.SelectedIndex = 0;
        _targetBox.SelectedIndexChanged += (_, _) => LoadVariables();
        var topPanel = CreateToolbar(new Label { Text = L.T("Target:") }, _targetBox);

        _grid = CreateGrid();
        _grid.AutoGenerateColumns = false;
        AddBoundColumn(_grid, "Name", L.T("Name")).FillWeight = 30;
        AddBoundColumn(_grid, "Value", L.T("Value")).FillWeight = 70;
        _grid.DataSource = _table;

        Controls.Add(_grid);
        Controls.Add(topPanel);

        LoadVariables();
    }

    private void LoadVariables()
    {
        var target = _targetBox.SelectedIndex switch
        {
            0 => EnvironmentVariableTarget.User,
            1 => EnvironmentVariableTarget.Machine,
            _ => EnvironmentVariableTarget.Process,
        };

        _table.Rows.Clear();
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables(target))
            _table.Rows.Add(entry.Key.ToString(), entry.Value?.ToString() ?? "");
        _table.DefaultView.Sort = "Name ASC";
    }
}
