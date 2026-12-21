using WinForms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace RevitMcp;

/// <summary>
/// Modeless window listing every MCP tool (from the generated ToolCatalog) with live server status.
/// Uses no Revit API calls, so it is safe to keep open while Revit works.
/// </summary>
internal sealed class ToolListForm : WinForms.Form
{
    static ToolListForm? open;

    readonly WinForms.Label status = new() { Dock = WinForms.DockStyle.Fill, AutoSize = false, TextAlign = Drawing.ContentAlignment.MiddleLeft, Padding = new WinForms.Padding(4, 0, 0, 0) };
    readonly WinForms.TextBox search = new() { Dock = WinForms.DockStyle.Fill, PlaceholderText = "Filter by tool name, group or description..." };
    readonly WinForms.ComboBox access = new() { Dock = WinForms.DockStyle.Fill, DropDownStyle = WinForms.ComboBoxStyle.DropDownList };
    readonly WinForms.ListView list = new()
    {
        Dock = WinForms.DockStyle.Fill, View = WinForms.View.Details, FullRowSelect = true, GridLines = true,
        MultiSelect = true, HideSelection = false, ShowItemToolTips = true
    };
    readonly WinForms.Label count = new() { AutoSize = true, Anchor = WinForms.AnchorStyles.Left, Padding = new WinForms.Padding(0, 6, 0, 0) };
    readonly WinForms.Timer timer = new() { Interval = 2000 };

    sealed class Owner(IntPtr handle) : WinForms.IWin32Window { public IntPtr Handle => handle; }

    public static void ShowSingle(IntPtr revitWindow)
    {
        if (open is { IsDisposed: false })
        {
            if (open.WindowState == WinForms.FormWindowState.Minimized) open.WindowState = WinForms.FormWindowState.Normal;
            open.Activate();
            open.RefreshStatus();
            return;
        }
        open = new ToolListForm();
        open.Show(new Owner(revitWindow)); // owned by Revit: stays on top of Revit, minimises with it
    }

    ToolListForm()
    {
        Text = $"Revit MCP - Toolset ({ToolCatalog.All.Length} tools)";
        AutoScaleMode = WinForms.AutoScaleMode.Dpi;
        StartPosition = WinForms.FormStartPosition.CenterScreen;
        Size = new Drawing.Size(980, 620);
        MinimumSize = new Drawing.Size(640, 360);
        ShowInTaskbar = false;
        Font = new Drawing.Font("Segoe UI", 9f);

        list.Columns.Add("Tool", 170);
        list.Columns.Add("Access", 70);
        list.Columns.Add("Description", 680);

        access.Items.AddRange(new object[] { "All tools", "Read-only", "Write" });
        access.SelectedIndex = 0;

        var filterRow = new WinForms.TableLayoutPanel { Dock = WinForms.DockStyle.Fill, ColumnCount = 2, Margin = new WinForms.Padding(0) };
        filterRow.ColumnStyles.Add(new WinForms.ColumnStyle(WinForms.SizeType.Percent, 100));
        filterRow.ColumnStyles.Add(new WinForms.ColumnStyle(WinForms.SizeType.Absolute, 130));
        filterRow.Controls.Add(search, 0, 0);
        filterRow.Controls.Add(access, 1, 0);

        var copy = new WinForms.Button { Text = "Copy names", AutoSize = true };
        var close = new WinForms.Button { Text = "Close", AutoSize = true, DialogResult = WinForms.DialogResult.Cancel };
        var buttons = new WinForms.FlowLayoutPanel { Dock = WinForms.DockStyle.Fill, FlowDirection = WinForms.FlowDirection.RightToLeft, WrapContents = false };
        buttons.Controls.Add(close);
        buttons.Controls.Add(copy);
        buttons.Controls.Add(count);

        var layout = new WinForms.TableLayoutPanel { Dock = WinForms.DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new WinForms.Padding(8) };
        layout.RowStyles.Add(new WinForms.RowStyle(WinForms.SizeType.Absolute, 30));
        layout.RowStyles.Add(new WinForms.RowStyle(WinForms.SizeType.Absolute, 32));
        layout.RowStyles.Add(new WinForms.RowStyle(WinForms.SizeType.Percent, 100));
        layout.RowStyles.Add(new WinForms.RowStyle(WinForms.SizeType.Absolute, 40));
        layout.Controls.Add(status, 0, 0);
        layout.Controls.Add(filterRow, 0, 1);
        layout.Controls.Add(list, 0, 2);
        layout.Controls.Add(buttons, 0, 3);
        Controls.Add(layout);
        CancelButton = close;

        search.TextChanged += (_, _) => Populate();
        access.SelectedIndexChanged += (_, _) => Populate();
        copy.Click += (_, _) => CopySelected();
        close.Click += (_, _) => Close();
        list.KeyDown += (_, e) => { if (e.Control && e.KeyCode == WinForms.Keys.C) CopySelected(); };
        list.Resize += (_, _) => FitDescriptionColumn();
        timer.Tick += (_, _) => RefreshStatus();
        FormClosed += (_, _) => { timer.Stop(); timer.Dispose(); open = null; };

        Populate();
        RefreshStatus();
        timer.Start();
    }

    void Populate()
    {
        string q = search.Text.Trim();
        int mode = access.SelectedIndex;
        list.BeginUpdate();
        list.Items.Clear();
        list.Groups.Clear();
        var groups = new Dictionary<string, WinForms.ListViewGroup>();
        int shown = 0;
        foreach (var t in ToolCatalog.All)
        {
            if (mode == 1 && t.Write || mode == 2 && !t.Write) continue;
            if (q.Length > 0 && !(t.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                                  || t.Group.Contains(q, StringComparison.OrdinalIgnoreCase)
                                  || t.Description.Contains(q, StringComparison.OrdinalIgnoreCase))) continue;
            if (!groups.TryGetValue(t.Group, out var g))
            {
                g = new WinForms.ListViewGroup(t.Group, t.Group);
                groups[t.Group] = g;
                list.Groups.Add(g);
            }
            var item = new WinForms.ListViewItem(new[] { t.Name, t.Write ? "Write" : "Read", t.Description }, g)
            {
                ToolTipText = t.Description,
                ForeColor = t.Write ? Drawing.Color.FromArgb(170, 60, 0) : Drawing.SystemColors.WindowText,
            };
            list.Items.Add(item);
            shown++;
        }
        list.EndUpdate();
        FitDescriptionColumn();
        int writes = ToolCatalog.All.Count(t => t.Write);
        count.Text = $"Showing {shown} of {ToolCatalog.All.Length}  ({ToolCatalog.All.Length - writes} read, {writes} write)";
    }

    void FitDescriptionColumn()
    {
        if (list.Columns.Count < 3) return;
        int w = list.ClientSize.Width - list.Columns[0].Width - list.Columns[1].Width - 4;
        if (w > 200) list.Columns[2].Width = w;
    }

    void CopySelected()
    {
        var names = list.SelectedItems.Cast<WinForms.ListViewItem>().Select(i => i.Text).ToArray();
        if (names.Length == 0) names = list.Items.Cast<WinForms.ListViewItem>().Select(i => i.Text).ToArray();
        if (names.Length > 0) WinForms.Clipboard.SetText(string.Join(Environment.NewLine, names));
    }

    void RefreshStatus()
    {
        var app = BridgeApp.Instance;
        if (app?.IsRunning == true)
        {
            status.ForeColor = Drawing.Color.FromArgb(0, 120, 60);
            status.Text = $"\u25CF MCP server ON  |  {app.Url}  |  since {app.StartedAt:HH:mm:ss}  |  requests: {RequestHandler.Handled} (errors: {RequestHandler.Failed})";
        }
        else
        {
            status.ForeColor = Drawing.Color.FromArgb(160, 30, 30);
            status.Text = "\u25CB MCP server OFF - use the 'MCP Server' button on the Add-Ins tab to start it"
                          + (app?.LastError is { } e ? $"  |  last error: {e}" : "");
        }
    }
}
