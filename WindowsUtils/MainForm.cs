using WindowsUtils.Localization;
using WindowsUtils.Utilities;

namespace WindowsUtils;

public class MainForm : Form
{
    private readonly Panel _contentPanel = new() { Dock = DockStyle.Fill };
    private readonly Dictionary<string, UserControl> _cache = new();
    private readonly Sidebar _sidebar;
    private readonly Panel _header = new() { Dock = DockStyle.Top, Height = 82 };
    private readonly Panel _frame = new() { Dock = DockStyle.Fill };
    private string _title = "";
    private string _description = "";
    private string _icon = "";

    internal static readonly string Home = L.T("Overview");
    internal static readonly string Catalog = L.T("All tools");

    // One catalog drives the sidebar, search, shortcuts and page headings.
    internal static readonly (string Title, (string Name, string Icon, string Description, Func<UserControl> Factory)[] Tools)[] Groups =
    [
        (L.T("Files and cleanup"), [
            (L.T("Folder Size Analyzer"), "\uE8B7", L.T("See what takes up space inside a folder."), () => new FolderSizeControl()),
            (L.T("Largest Files"), "\uE8A5", L.T("Find the biggest files on your drives."), () => new LargestFilesControl()),
            (L.T("Duplicate Files"), "\uE8C8", L.T("Find identical files and free up space."), () => new DuplicateFilesControl()),
            (L.T("Temp Cleaner"), "\uE74D", L.T("See and clean temporary and cache files."), () => new TempCleanerControl()),
            (L.T("Build Cleaner"), "\uE90F", L.T("Delete bin and obj build output folders in your .NET projects."), () => new BuildCleanerControl()),
            (L.T("Dev Cache Cleaner"), "\uE7B8", L.T("See and clean package manager caches (NuGet, npm, pip, uv, Cargo, Go...)."), () => new DevCacheCleanerControl()),
            (L.T("File Locks"), "\uE8D7", L.T("See which processes currently have a file open."), () => new FileLocksControl()),
            (L.T("File Hash Calculator"), "\uE928", L.T("Compute and verify MD5, SHA-1, SHA-256 and SHA-512 hashes."), () => new FileHashControl()),
        ]),
        (L.T("System"), [
            (L.T("System Information"), "\uE770", L.T("Operating system, hardware, PowerShell and WSL at a glance."), () => new SystemInfoControl()),
            (L.T("Update History"), "\uE895", L.T("Installed, failed and removed Windows updates."), () => new UpdateHistoryControl()),
            (L.T("Event Log Summary"), "\uE7BA", L.T("Recent errors and warnings in the event logs, by source."), () => new EventLogControl()),
            (L.T("Disk Info"), "\uEDA2", L.T("Capacity and free space for every drive."), () => new DiskInfoControl()),
            (L.T("Disk Health"), "\uE9D9", L.T("Physical disk health and SMART reliability counters."), () => new DiskHealthControl()),
            (L.T("Battery and Power"), "\uE83F", L.T("Battery health, charge state and the active power plan."), () => new BatteryControl()),
        ]),
        (L.T("Network and security"), [
            (L.T("Network Info"), "\uE968", L.T("Network adapters, addresses and a quick ping."), () => new NetworkInfoControl()),
            (L.T("TCP Traceroute"), "\uE774", L.T("Trace the network path to a host over TCP."), () => new TcpTracerouteControl()),
            (L.T("Firewall Ports"), "\uE72E", L.T("TCP/UDP ports opened by enabled inbound firewall rules."), () => new FirewallPortsControl()),
            (L.T("Open Ports"), "\uE839", L.T("Listening ports and connections with the owning process."), () => new OpenPortsControl()),
            (L.T("TLS Settings"), "\uEA18", L.T("SSL/TLS versions enabled in Windows, and a server's TLS version and certificate."), () => new TlsSettingsControl()),
            (L.T("Hosts and DNS"), "\uE909", L.T("Edit the hosts file, see and flush the DNS cache, and resolve hosts."), () => new HostsDnsControl()),
        ]),
        (L.T("Apps and accounts"), [
            (L.T("Installed Programs"), "\uE71D", L.T("Installed programs with size and install date."), () => new InstalledProgramsControl()),
            (L.T("Startup Programs"), "\uE7E8", L.T("Programs registered to start with Windows."), () => new StartupProgramsControl()),
            (L.T("Local Users"), "\uE716", L.T("Local user accounts, their status and last logon."), () => new LocalUsersControl()),
            (L.T("Environment Variables"), "\uE943", L.T("Browse user, machine and process variables."), () => new EnvironmentVariablesControl()),
        ]),
    ];

    internal static readonly (string Name, string Icon, string Description, Func<UserControl> Factory) Assistant =
        (L.T("AI Chat"), "\uE8F2", L.T("Ask an AI assistant that can inspect this PC."), () => new ChatControl());
    internal static readonly (string Name, string Icon, string Description, Func<UserControl> Factory)[] Utilities =
        [.. Groups.SelectMany(g => g.Tools), Assistant];

    public MainForm()
    {
        SuspendLayout();
        Text = L.T("Windows Utils");
        Icon = new Icon(typeof(MainForm), "Assets.WindowsUtils.ico");
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        MinimumSize = new Size(960, 620);
        Size = new Size(1240, 800);
        Font = Theme.BodyFont;
        BackColor = Theme.Background;
        ForeColor = Theme.Text;

        _sidebar = new Sidebar(Navigate) { Dock = DockStyle.Left, Width = 254, TabIndex = 0 };
        var workspace = new Panel { Dock = DockStyle.Fill, Padding = new Padding(30, 20, 30, 26), TabIndex = 1 };
        _frame.Paint += (_, e) =>
        {
            if (_title == Home || _title == Catalog)
                return;
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            e.Graphics.Tile(_frame.ClientRectangle, LogicalToDeviceUnits(14), Theme.Surface, Theme.Border);
        };
        _frame.Controls.Add(_contentPanel);
        _frame.Resize += (_, _) => _frame.Invalidate();
        _header.Paint += PaintHeader;
        _header.Resize += (_, _) => _header.Invalidate();
        workspace.Controls.Add(_frame);
        workspace.Controls.Add(_header);
        Controls.Add(workspace);
        Controls.Add(_sidebar);
        ResumeLayout(true);
        var workArea = Screen.FromControl(this).WorkingArea.Size;
        Size = new Size(Math.Min(Width, workArea.Width), Math.Min(Height, workArea.Height));
        Navigate(Home);
        Shown += (_, _) => _sidebar.FocusHome();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ApplyTitleBar(this);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.K))
        {
            _sidebar.FocusSearch();
            return true;
        }
        if (keyData == (Keys.Alt | Keys.Left) && _title != Home)
        {
            Navigate(Home);
            _sidebar.FocusHome();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void PaintHeader(object? sender, PaintEventArgs e)
    {
        var g = e.Graphics;
        int Px(int value) => LogicalToDeviceUnits(value);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        var icon = new Rectangle(0, Px(6), Px(52), Px(52));
        g.Tile(icon, Px(14), Theme.NavSelected);
        g.Glyph(_icon, Theme.Accent, icon, Theme.LargeIconFont);
        int x = Px(68), w = _header.Width - x;
        g.Label(_title, Theme.TitleFont, Theme.Text, new Rectangle(x, 0, w, Px(38)));
        g.Label(_description, Theme.BodyFont, Theme.SubtleText, new Rectangle(x, Px(39), w, Px(24)));
    }

    private void Navigate(string name)
    {
        _sidebar.SelectTool(name);
        if (_title == name)
            return;

        var landing = name == Home || name == Catalog;
        if (!landing)
        {
            var tool = Utilities.First(t => t.Name == name);
            _description = tool.Description;
            _icon = tool.Icon;
            if (!_cache.ContainsKey(name))
            {
                var utility = tool.Factory();
                utility.BackColor = Theme.Surface;
                Theme.Apply(utility);
                _cache.Add(name, utility);
            }
        }
        else if (!_cache.ContainsKey(name))
        {
            _cache.Add(name, name == Home ? new OverviewControl(Navigate) : new ToolCatalog(Navigate));
        }

        _title = name;
        _header.Visible = !landing;
        _header.AccessibleName = name;
        _header.Invalidate();
        _frame.Padding = new Padding(landing ? 0 : LogicalToDeviceUnits(12));
        _frame.Invalidate();
        _contentPanel.SuspendLayout();
        _contentPanel.Controls.Clear();
        _contentPanel.Controls.Add(_cache[name]);
        _contentPanel.ResumeLayout(true);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var page in _cache.Values)
                page.Dispose();
            _cache.Clear();
        }
        base.Dispose(disposing);
    }
}
