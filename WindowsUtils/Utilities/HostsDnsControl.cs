using System.Data;
using WindowsUtils.Core.Net;
using WindowsUtils.Localization;

namespace WindowsUtils.Utilities;

public class HostsDnsControl : UtilityControl
{
    private readonly TextBox _hostsBox = new();
    private readonly Button _reloadButton = new() { Text = L.T("Reload"), AutoSize = true };
    private readonly Button _saveButton = new() { Text = L.T("Save"), AutoSize = true };
    private readonly Label _hostsStatus = new();
    private string _savedHosts = "";

    private readonly TextBox _resolveBox = new() { PlaceholderText = L.T("Host name or IP address (e.g. example.com)"), Width = 260 };
    private readonly Button _resolveButton = new() { Text = L.T("Resolve"), AutoSize = true };
    private readonly Button _resolveCancelButton = new() { Text = L.T("Cancel"), AutoSize = true, Enabled = false };
    private readonly Label _resolveStatus = new();
    private CancellationTokenSource? _resolveCts;

    private readonly TextBox _filterBox = new() { PlaceholderText = L.T("Filter cache entries..."), Width = 220 };
    private readonly Button _refreshCacheButton = new() { Text = L.T("Refresh"), AutoSize = true };
    private readonly Button _flushButton = new() { Text = L.T("Flush DNS Cache"), AutoSize = true };
    private readonly Label _cacheStatus = new();
    private readonly DataTable _cacheTable = new();
    private IReadOnlyList<DnsCacheEntry> _cacheEntries = [];
    private bool _loadingCache;

    public HostsDnsControl()
    {
        // ---- Hosts file editor ----
        _hostsBox.Multiline = true;
        _hostsBox.WordWrap = false;
        _hostsBox.ScrollBars = ScrollBars.Both;
        _hostsBox.MaxLength = 0; // ad-blocking hosts files can be several MB; the 32,767 default would cut them
        _hostsBox.AcceptsReturn = true;
        _hostsBox.Font = Theme.MonoFont;
        _hostsBox.AccessibleName = L.T("Hosts file content");
        _hostsBox.HandleCreated += (_, _) => ChatTranscriptView.UseDarkScrollBars(_hostsBox);
        var hostsFrame = FrameInput(_hostsBox);
        hostsFrame.Dock = DockStyle.Fill;
        hostsFrame.Margin = new Padding(0, 0, 0, 4);
        _reloadButton.Click += (_, _) => LoadHosts(confirmDiscard: true);
        _saveButton.Click += async (_, _) => await SaveHostsAsync();
        var hostsBar = CreateToolbar(Heading(L.T("Hosts file")), _reloadButton, _saveButton.AsAccent(), _hostsStatus);

        // ---- Resolve a host ----
        _resolveBox.KeyDown += async (_, e) =>
        {
            if (e.KeyCode != Keys.Enter)
                return;
            e.SuppressKeyPress = true;
            await ResolveAsync();
        };
        _resolveButton.Click += async (_, _) => await ResolveAsync();
        _resolveCancelButton.Click += (_, _) => _resolveCts?.Cancel();
        var resolveBar = CreateToolbar(Heading(L.T("Resolve a host")), _resolveBox, _resolveButton, _resolveCancelButton, _resolveStatus);

        // ---- DNS cache ----
        _filterBox.TextChanged += (_, _) =>
        {
            FillCache();
            if (!_loadingCache)
                UpdateCacheStatus();
        };
        _refreshCacheButton.Click += async (_, _) => await LoadCacheAsync();
        _flushButton.Click += async (_, _) => await FlushAsync();
        var cacheBar = CreateToolbar(Heading(L.T("DNS cache")), _filterBox, _refreshCacheButton, _flushButton, _cacheStatus);

        _cacheTable.Columns.Add("Name", typeof(string));
        _cacheTable.Columns.Add("Type", typeof(string));
        _cacheTable.Columns.Add("Data", typeof(string));
        _cacheTable.Columns.Add("Ttl", typeof(int));
        _cacheTable.Columns.Add("Status", typeof(string));
        var cacheGrid = CreateGrid();
        cacheGrid.AutoGenerateColumns = false;
        AddBoundColumn(cacheGrid, "Name", L.T("Name")).FillWeight = 42;
        AddBoundColumn(cacheGrid, "Type", L.T("Type")).AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells;
        AddBoundColumn(cacheGrid, "Data", L.T("Data")).FillWeight = 38;
        AddBoundColumn(cacheGrid, "Ttl", L.T("TTL (s)")).AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells;
        AddBoundColumn(cacheGrid, "Status", L.T("Status")).AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells;
        cacheGrid.DataSource = _cacheTable;

        var note = CreateNote(L.F("Hosts file: {0}. Saving needs Administrator; a backup is written next to it first. "
            + "DNS cache entries come from the Windows DNS Client.", HostsFile.FilePath));

        // Sections stacked vertically; the editor and the cache grid share the remaining height.
        AutoScroll = true;
        var layout = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 1, RowCount = 6 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        RowStyle[] rows =
        [
            new(SizeType.AutoSize), new(SizeType.Percent, 34), new(SizeType.AutoSize),
            new(SizeType.AutoSize), new(SizeType.Percent, 66), new(SizeType.AutoSize),
        ];
        foreach (var row in rows)
            layout.RowStyles.Add(row);
        Control[] sections = [hostsBar, hostsFrame, resolveBar, cacheBar, cacheGrid, note];
        for (var i = 0; i < sections.Length; i++)
            layout.Controls.Add(sections[i], 0, i);
        Controls.Add(layout);
        Resize += (_, _) => layout.Height = Math.Max(ClientSize.Height, LogicalToDeviceUnits(600));

        LoadHosts(confirmDiscard: false);
        _ = LoadCacheAsync();
    }

    private static Label Heading(string text) => new() { Text = text, Font = Theme.SemiboldFont };

    private void LoadHosts(bool confirmDiscard)
    {
        if (confirmDiscard && _hostsBox.Text != _savedHosts)
        {
            var discard = MessageBox.Show(L.T("Discard unsaved changes to the hosts file?"), L.T("Hosts file"),
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
            if (discard != DialogResult.Yes)
                return;
        }
        var result = HostsFile.Read();
        if (result.IsFailed)
        {
            _hostsStatus.Text = result.Errors[0].Message;
            return;
        }
        _hostsBox.Text = result.Value;
        _savedHosts = result.Value;
        _hostsStatus.Text = L.F("{0} active entries.", HostsFile.Parse(result.Value).Count);
    }

    private async Task SaveHostsAsync()
    {
        var content = _hostsBox.Text;
        if (content == _savedHosts)
        {
            _hostsStatus.Text = L.T("No changes to save.");
            return;
        }
        var answer = MessageBox.Show(L.T("Save the changes to the hosts file? A backup of the current file is saved next to it first."),
            L.T("Save Hosts File"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes)
            return;

        _saveButton.Enabled = false;
        _reloadButton.Enabled = false;
        _hostsStatus.Text = L.T("Saving the hosts file...");
        try
        {
            var result = await Task.Run(() => HostsFile.Save(content), CancellationToken.None);
            if (result.IsFailed)
            {
                _hostsStatus.Text = result.Errors[0].Message;
                return;
            }
            _savedHosts = content;
            _hostsStatus.Text = L.F("Saved with {0} active entries. Backup: {1}", HostsFile.Parse(content).Count, result.Value.BackupPath);
        }
        catch (Exception ex)
        {
            _hostsStatus.Text = ErrorText(ex);
        }
        finally
        {
            _saveButton.Enabled = true;
            _reloadButton.Enabled = true;
        }
    }

    private async Task ResolveAsync()
    {
        var host = _resolveBox.Text.Trim();
        if (host.Length == 0)
        {
            _resolveStatus.Text = L.T("Enter a host name or IP address.");
            return;
        }
        if (_resolveCts is { } previous)
            await previous.CancelAsync();
        using var cts = new CancellationTokenSource();
        _resolveCts = cts;
        var token = cts.Token;
        _resolveButton.Enabled = false;
        _resolveCancelButton.Enabled = true;
        _resolveStatus.Text = L.F("Resolving {0}...", host);
        try
        {
            var result = await DnsTools.ResolveAsync(host, token);
            if (!ReferenceEquals(_resolveCts, cts))
                return;
            if (WasCancelled(token))
            {
                _resolveStatus.Text = L.T("Resolve cancelled.");
                return;
            }
            if (result.IsFailed)
            {
                _resolveStatus.Text = result.Errors[0].Message;
                return;
            }
            var name = result.Value.HostName.Length > 0 ? result.Value.HostName : host;
            _resolveStatus.Text = L.F("Resolved {0}: {1}", name, string.Join(", ", result.Value.Addresses));
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(_resolveCts, cts))
                _resolveStatus.Text = L.T("Resolve cancelled.");
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(_resolveCts, cts))
                _resolveStatus.Text = ErrorText(ex);
        }
        finally
        {
            if (ReferenceEquals(_resolveCts, cts))
            {
                _resolveCts = null;
                _resolveButton.Enabled = true;
                _resolveCancelButton.Enabled = false;
            }
        }
    }

    private async Task LoadCacheAsync()
    {
        if (_loadingCache)
            return;
        _loadingCache = true;
        SetCacheBusy(true);
        _cacheStatus.Text = L.T("Reading the DNS cache...");
        try
        {
            var result = await Task.Run(DnsTools.GetCache, CancellationToken.None);
            if (result.IsFailed)
            {
                _cacheEntries = [];
                FillCache();
                _cacheStatus.Text = result.Errors[0].Message;
                return;
            }
            _cacheEntries = result.Value;
            FillCache();
            UpdateCacheStatus();
        }
        catch (Exception ex)
        {
            _cacheEntries = [];
            FillCache();
            _cacheStatus.Text = ErrorText(ex);
        }
        finally
        {
            _loadingCache = false;
            SetCacheBusy(false);
        }
    }

    private async Task FlushAsync()
    {
        if (_loadingCache)
            return;
        _loadingCache = true;
        SetCacheBusy(true);
        _cacheStatus.Text = L.T("Flushing the DNS cache...");
        try
        {
            var flushed = await Task.Run(DnsTools.FlushCache, CancellationToken.None);
            if (flushed.IsFailed)
            {
                _cacheStatus.Text = flushed.Errors[0].Message;
                return;
            }
            var reloaded = await Task.Run(DnsTools.GetCache, CancellationToken.None);
            if (reloaded.IsFailed)
            {
                _cacheEntries = [];
                FillCache();
                _cacheStatus.Text = L.T("DNS cache flushed.") + " " + reloaded.Errors[0].Message;
                return;
            }
            _cacheEntries = reloaded.Value;
            FillCache();
            UpdateCacheStatus();
            _cacheStatus.Text = L.T("DNS cache flushed.") + " " + _cacheStatus.Text;
        }
        catch (Exception ex)
        {
            _cacheStatus.Text = ErrorText(ex);
        }
        finally
        {
            _loadingCache = false;
            SetCacheBusy(false);
        }
    }

    private static string ErrorText(Exception ex) => L.F("Error: {0}", ex.Message);

    private void FillCache()
    {
        var filter = _filterBox.Text.Trim();
        var rows = filter.Length == 0
            ? _cacheEntries
            : _cacheEntries.Where(e => e.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || e.Data.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || e.Type.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || e.Status.ToString() == filter).ToList();
        _cacheTable.BeginLoadData();
        _cacheTable.Rows.Clear();
        foreach (var entry in rows)
            _cacheTable.Rows.Add(entry.Name, entry.Type, entry.Data, entry.Ttl, entry.Status == 0 ? L.T("OK") : entry.Status.ToString());
        _cacheTable.EndLoadData();
    }

    private void UpdateCacheStatus()
    {
        var total = _cacheEntries.Count;
        var shown = _cacheTable.Rows.Count;
        _cacheStatus.Text = shown == total
            ? L.F("{0} cached entries.", total)
            : L.F("{0} of {1} cached entries shown.", shown, total);
    }

    private void SetCacheBusy(bool busy)
    {
        _refreshCacheButton.Enabled = !busy;
        _flushButton.Enabled = !busy;
    }
}
