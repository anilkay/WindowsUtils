using WindowsUtils.Core.Net;
using WindowsUtils.Core.SystemInfo;
using WindowsUtils.Localization;

namespace WindowsUtils.Utilities;

// Three parts on one page: firewall state per profile, Microsoft Defender status (with detected threats),
// and the inbound allow rules matched against the ports that are listening now. Read-only.
public class FirewallDefenderControl : UtilityControl
{
    private readonly Button _refreshButton = new() { Text = L.T("Refresh"), AutoSize = true };
    private readonly Label _statusLabel = new();
    private readonly CheckBox _inUseOnly = new() { Text = L.T("Only rules with a listening port"), AutoSize = true, Checked = true };
    private readonly Label _rulesStatus = new();
    private readonly DataGridView _profileGrid;
    private readonly DataGridView _defenderGrid;
    private readonly DataGridView _rulesGrid;
    private IReadOnlyList<FirewallRuleUsage> _rules = [];

    public FirewallDefenderControl()
    {
        var topBar = Bar();
        topBar.Controls.Add(Heading(L.T("Firewall profiles")));
        _refreshButton.Margin = new Padding(12, 6, 4, 4);
        _refreshButton.Click += async (_, _) => await LoadAsync();
        topBar.Controls.Add(_refreshButton.AsAccent());
        _statusLabel.AutoSize = true;
        _statusLabel.Margin = new Padding(12, 12, 4, 4);
        topBar.Controls.Add(_statusLabel);

        _profileGrid = CreateGrid();
        _profileGrid.Columns.Add("Profile", L.T("Profile"));
        _profileGrid.Columns.Add("Active", L.T("Active network"));
        _profileGrid.Columns.Add("Firewall", L.T("Firewall"));
        _profileGrid.Columns.Add("Inbound", L.T("Default inbound"));
        _profileGrid.Columns.Add("Outbound", L.T("Default outbound"));
        _profileGrid.Columns.Add("BlockAll", L.T("Block all inbound"));
        MakeUnsortable(_profileGrid);

        var defenderBar = Bar();
        defenderBar.Controls.Add(Heading(L.T("Microsoft Defender")));

        _defenderGrid = CreateGrid();
        _defenderGrid.SelectionMode = DataGridViewSelectionMode.CellSelect;
        _defenderGrid.Columns.Add("Property", L.T("Property"));
        _defenderGrid.Columns.Add("Value", L.T("Value"));
        _defenderGrid.Columns[0].FillWeight = 30;
        _defenderGrid.Columns[1].FillWeight = 70;
        MakeUnsortable(_defenderGrid);

        var rulesBar = Bar();
        rulesBar.Controls.Add(Heading(L.T("Inbound allow rules")));
        _inUseOnly.Margin = new Padding(12, 11, 4, 4);
        _inUseOnly.CheckedChanged += (_, _) => FillRules();
        rulesBar.Controls.Add(_inUseOnly);
        _rulesStatus.AutoSize = true;
        _rulesStatus.Margin = new Padding(12, 12, 4, 4);
        rulesBar.Controls.Add(_rulesStatus);

        _rulesGrid = CreateGrid();
        _rulesGrid.Columns.Add("Rule", L.T("Rule"));
        _rulesGrid.Columns.Add("Protocol", L.T("Protocol"));
        _rulesGrid.Columns.Add("Ports", L.T("Ports"));
        _rulesGrid.Columns.Add("Program", L.T("Program"));
        _rulesGrid.Columns.Add("Profiles", L.T("Profiles"));
        _rulesGrid.Columns.Add("Listening", L.T("Listening now"));
        _rulesGrid.Columns[0].FillWeight = 26;
        _rulesGrid.Columns[1].AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells;
        _rulesGrid.Columns[2].FillWeight = 12;
        _rulesGrid.Columns[3].FillWeight = 22;
        _rulesGrid.Columns[4].AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells;
        _rulesGrid.Columns[5].FillWeight = 26;
        MakeUnsortable(_rulesGrid);

        var note = new Label
        {
            Dock = DockStyle.Fill,
            Text = L.T("Read-only. Threat history needs Administrator. A rule is matched to a listener by protocol, port and program."),
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(6, 0, 0, 0),
        };

        // Rows: top bar, profiles, Defender bar, Defender grid, rules bar, rules grid, note.
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
        // Header + three profile rows, with room for the row borders so no scroll bar appears.
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38 + 3 * 34 + 12));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 55));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        layout.Controls.Add(topBar, 0, 0);
        layout.Controls.Add(_profileGrid, 0, 1);
        layout.Controls.Add(defenderBar, 0, 2);
        layout.Controls.Add(_defenderGrid, 0, 3);
        layout.Controls.Add(rulesBar, 0, 4);
        layout.Controls.Add(_rulesGrid, 0, 5);
        layout.Controls.Add(note, 0, 6);
        Controls.Add(layout);

        _ = LoadAsync();
    }

    private static FlowLayoutPanel Bar() => new()
    {
        Dock = DockStyle.Fill,
        FlowDirection = FlowDirection.LeftToRight,
        WrapContents = false,
        Padding = new Padding(4, 4, 4, 0),
        Margin = Padding.Empty,
    };

    private static Label Heading(string text) => new()
    {
        Text = text,
        AutoSize = true,
        Font = Theme.SemiboldFont,
        Margin = new Padding(4, 12, 4, 4),
    };

    private async Task LoadAsync()
    {
        _refreshButton.Enabled = false;
        _statusLabel.Text = L.T("Reading firewall and Defender status...");
        try
        {
            var (profiles, defender, rules) = await Task.Run(() =>
                (FirewallStatus.GetProfiles(), DefenderStatus.Get(), FirewallStatus.GetRuleUsage()));
            var problems = FillProfiles(profiles);
            FillDefender(defender);
            if (defender.IsSuccess && defender.Value.NeedsAttention)
                problems++;
            SetRules(rules);
            if (profiles.IsSuccess)
                _statusLabel.Text = problems == 0 ? L.T("Firewall and Defender look fine.") : L.F("{0} item(s) need attention.", problems);
        }
        finally
        {
            _refreshButton.Enabled = true;
        }
    }

    private int FillProfiles(FluentResults.Result<IReadOnlyList<FirewallProfileState>> profiles)
    {
        _profileGrid.Rows.Clear();
        if (profiles.IsFailed)
        {
            _statusLabel.Text = profiles.Errors[0].Message;
            return 0;
        }
        foreach (var p in profiles.Value)
        {
            var row = _profileGrid.Rows[_profileGrid.Rows.Add(L.V(p.Profile), p.IsActive ? L.T("Yes") : L.T("No"),
                p.Enabled ? L.T("On") : L.T("Off"), L.V(p.DefaultInbound), L.V(p.DefaultOutbound),
                p.BlockAllInbound ? L.T("Yes") : L.T("No"))];
            if (!p.Enabled)
                row.Cells[2].Style.ForeColor = p.IsActive ? Theme.Danger : Theme.SubtleText;
            if (p.IsActive)
                row.Cells[0].Style.Font = Theme.SemiboldFont;
        }
        return profiles.Value.Count(p => p.NeedsAttention);
    }

    private void SetRules(FluentResults.Result<IReadOnlyList<FirewallRuleUsage>> rules)
    {
        _rules = rules.IsSuccess ? rules.Value : [];
        _rulesStatus.Text = rules.IsFailed ? rules.Errors[0].Message : "";
        FillRules();
    }

    private void FillDefender(FluentResults.Result<DefenderReport> result)
    {
        _defenderGrid.Rows.Clear();
        if (result.IsFailed)
        {
            Add(L.T("Status"), result.Errors[0].Message, true);
            return;
        }

        var d = result.Value;
        if (d.OtherAntivirus.Count > 0)
            Add(L.T("Other antivirus"), string.Join(", ", d.OtherAntivirus));
        if (!d.Available)
        {
            Add(L.T("Status"), L.T("Not available (removed, or replaced by another antivirus)."), d.OtherAntivirus.Count == 0);
            return;
        }

        Add(L.T("Running mode"), d.RunningMode is { } mode ? L.V(mode) : NotReported);
        Add(L.T("Antivirus"), OnOff(d.AntivirusEnabled), d.AntivirusEnabled == false);
        Add(L.T("Real-time protection"), OnOff(d.RealTimeProtection), d.RealTimeProtection == false);
        Add(L.T("Behavior monitoring"), OnOff(d.BehaviorMonitor), d.BehaviorMonitor == false);
        Add(L.T("Tamper protection"), OnOff(d.TamperProtection));
        Add(L.T("Signature version"), d.SignatureVersion ?? NotReported);
        Add(L.T("Signatures updated"), SignatureUpdated(d), d.SignatureAgeDays > 7);
        Add(L.T("Engine / product version"), $"{d.EngineVersion ?? "?"} / {d.ProductVersion ?? "?"}");
        Add(L.T("Last quick scan"), d.LastQuickScan?.ToString("g") ?? L.T("Never"));
        Add(L.T("Last full scan"), d.LastFullScan?.ToString("g") ?? L.T("Never"));
        if (d.Threats is null)
            Add(L.T("Detected threats"), L.T("Not readable (needs Administrator)."));
        else if (d.Threats.Count == 0)
            Add(L.T("Detected threats"), L.T("None"));
        else
        {
            Add(L.T("Detected threats"), L.F("{0} detection(s), {1} still active.", d.Threats.Count, d.Threats.Count(t => t.IsActive)),
                d.Threats.Any(t => t.IsActive));
            foreach (var t in d.Threats.Take(50))
            {
                Add($"  {t.Detected?.ToString("g") ?? "?"}",
                    L.F("{0} ({1}), {2}", t.Name, L.V(t.Severity), L.V(t.Status)) + (t.Resources.Length > 0 ? ": " + t.Resources : ""),
                    t.IsActive);
            }
        }
    }

    private static string SignatureUpdated(DefenderReport d)
    {
        if (d.SignatureUpdated is not { } updated)
            return NotReported;
        return d.SignatureAgeDays is { } age
            ? updated.ToString("g") + " " + L.F("({0} day(s) old)", age)
            : updated.ToString("g");
    }

    private void Add(string property, string value, bool attention = false)
    {
        var row = _defenderGrid.Rows[_defenderGrid.Rows.Add(property, value)];
        row.Cells[0].Style.ForeColor = Theme.SubtleText;
        if (attention)
            row.Cells[1].Style.ForeColor = Theme.Danger;
    }

    private void FillRules()
    {
        _rulesGrid.Rows.Clear();
        var rows = _inUseOnly.Checked ? _rules.Where(r => r.IsInUse).ToList() : _rules.ToList();
        foreach (var u in rows)
        {
            var r = u.Rule;
            _rulesGrid.Rows.Add(r.Name, r.Protocol == "Any" ? L.T("Any") : r.Protocol,
                r.LocalPorts == "All ports" ? L.T("All ports") : r.LocalPorts, r.Application,
                string.Join(", ", r.Profiles.Split(", ").Select(L.V)),
                u.IsInUse ? string.Join(", ", u.Listeners.Select(l => $"{l.LocalPort} {l.ProcessName} (PID {l.ProcessId})")) : "");
        }
        if (_rules.Count > 0)
            _rulesStatus.Text = L.F("{0} enabled rule(s), {1} with a listening port.", _rules.Count, _rules.Count(r => r.IsInUse));
    }

    private static string OnOff(bool? value) => value switch { true => L.T("On"), false => L.T("Off"), null => NotReported };

    private static string NotReported => L.T("Not reported");
}
