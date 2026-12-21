using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using RevitMcp.Core;
using RevitMcp.Mcp;

namespace RevitMcp.UI
{
    /// <summary>Modeless window listing every registered MCP tool (code-only WPF, no XAML).</summary>
    public sealed class ToolsWindow : Window
    {
        public sealed class Row
        {
            public string Name { get; set; }
            public string Category { get; set; }
            public string Mode { get; set; }
            public string Batch { get; set; }
            public string Description { get; set; }
            public string Schema { get; set; }
        }

        private static ToolsWindow _instance;

        private readonly TextBlock _status = new TextBlock { FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) };
        private readonly TextBlock _notes = new TextBlock { Foreground = Brushes.DarkOrange, TextWrapping = TextWrapping.Wrap };
        private readonly TextBox _search = new TextBox { MinWidth = 260, Margin = new Thickness(0, 0, 8, 0), VerticalContentAlignment = VerticalAlignment.Center };
        private readonly ComboBox _category = new ComboBox { MinWidth = 180, Margin = new Thickness(0, 0, 8, 0) };
        private readonly TextBlock _count = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        private readonly ListView _list = new ListView();
        private readonly TextBox _detail = new TextBox
        {
            IsReadOnly = true, FontFamily = new FontFamily("Consolas"), TextWrapping = TextWrapping.NoWrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        private List<Row> _rows = new List<Row>();

        public static void ShowSingleton(IntPtr owner)
        {
            if (_instance != null)
            {
                _instance.Reload();
                if (_instance.WindowState == WindowState.Minimized) _instance.WindowState = WindowState.Normal;
                _instance.Activate();
                return;
            }
            _instance = new ToolsWindow();
            if (owner != IntPtr.Zero) new WindowInteropHelper(_instance).Owner = owner;
            _instance.Closed += (s, e) => _instance = null;
            _instance.Show();
        }

        public static void RefreshIfOpen() => _instance?.Reload();

        private ToolsWindow()
        {
            Title = "Revit MCP - Tools";
            Width = 1100; Height = 680; MinWidth = 700; MinHeight = 400;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;

            var root = new Grid { Margin = new Thickness(10) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(5) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var header = new StackPanel();
            header.Children.Add(_status);
            header.Children.Add(_notes);
            Grid.SetRow(header, 0); root.Children.Add(header);

            var filter = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 6) };
            filter.Children.Add(new TextBlock { Text = "Search:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            filter.Children.Add(_search);
            filter.Children.Add(new TextBlock { Text = "Category:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            filter.Children.Add(_category);
            filter.Children.Add(_count);
            Grid.SetRow(filter, 1); root.Children.Add(filter);

            var grid = new GridView();
            grid.Columns.Add(new GridViewColumn { Header = "Tool", Width = 210, DisplayMemberBinding = new Binding(nameof(Row.Name)) });
            grid.Columns.Add(new GridViewColumn { Header = "Category", Width = 140, DisplayMemberBinding = new Binding(nameof(Row.Category)) });
            grid.Columns.Add(new GridViewColumn { Header = "Mode", Width = 70, DisplayMemberBinding = new Binding(nameof(Row.Mode)) });
            grid.Columns.Add(new GridViewColumn { Header = "Batch", Width = 50, DisplayMemberBinding = new Binding(nameof(Row.Batch)) });
            var desc = new FrameworkElementFactory(typeof(TextBlock));
            desc.SetBinding(TextBlock.TextProperty, new Binding(nameof(Row.Description)));
            desc.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
            grid.Columns.Add(new GridViewColumn { Header = "Description", Width = 560, CellTemplate = new DataTemplate { VisualTree = desc } });
            _list.View = grid;
            Grid.SetRow(_list, 2); root.Children.Add(_list);

            var splitter = new GridSplitter { Height = 5, HorizontalAlignment = HorizontalAlignment.Stretch, Background = Brushes.Transparent };
            Grid.SetRow(splitter, 3); root.Children.Add(splitter);

            var detailBox = new GroupBox { Header = "Input schema of the selected tool", Content = _detail };
            Grid.SetRow(detailBox, 4); root.Children.Add(detailBox);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
            buttons.Children.Add(MakeButton("Copy endpoint", (s, e) => CopyEndpoint()));
            buttons.Children.Add(MakeButton("Copy tool list (Markdown)", (s, e) => CopyMarkdown()));
            buttons.Children.Add(MakeButton("Refresh", (s, e) => Reload()));
            buttons.Children.Add(MakeButton("Close", (s, e) => Close()));
            Grid.SetRow(buttons, 5); root.Children.Add(buttons);

            Content = root;

            _search.TextChanged += (s, e) => ApplyFilter();
            _category.SelectionChanged += (s, e) => ApplyFilter();
            _list.SelectionChanged += (s, e) =>
                _detail.Text = _list.SelectedItem is Row r ? $"{r.Name}  [{r.Category}]  mode={r.Mode}\n\n{r.Description}\n\n{r.Schema}" : "";

            Reload();
        }

        private static Button MakeButton(string text, RoutedEventHandler click)
        {
            var b = new Button { Content = text, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(6, 0, 0, 0), MinWidth = 80 };
            b.Click += click;
            return b;
        }

        private void Reload()
        {
            var app = App.Instance;
            if (app == null) { _status.Text = "Revit MCP is not initialised."; return; }

            var s = app.Settings;
            _status.Text = $"Server: {app.StatusLine()}    |    Tools: {app.Registry?.All.Count ?? 0}    |    " +
                           $"Auth token: {(string.IsNullOrEmpty(s?.AuthToken) ? "off" : "on")}    |    Handles: {app.Handles?.Count ?? 0}";
            _status.Foreground = app.IsServerRunning ? Brushes.DarkGreen : Brushes.DimGray;

            var notes = new List<string>();
            notes.AddRange(app.StartupErrors.Select(x => "Error: " + x));
            if (app.Registry != null) notes.AddRange(app.Registry.Notes.Where(n => !app.StartupErrors.Contains(n)));
            notes.Add("Settings: " + McpSettings.FilePath + "    Log: " + Logger.LogPath);
            _notes.Text = string.Join("\n", notes);

            _rows = (app.Registry?.All ?? (IReadOnlyCollection<McpTool>)Array.Empty<McpTool>())
                .OrderBy(t => t.Category).ThenBy(t => t.Name)
                .Select(t => new Row
                {
                    Name = t.Name, Category = t.Category, Mode = t.Mode.ToString(), Batch = t.AllowInBatch ? "yes" : "no",
                    Description = t.Description, Schema = t.InputSchema.ToJsonString(J.Pretty)
                }).ToList();

            var selected = _category.SelectedItem as string;
            _category.Items.Clear();
            _category.Items.Add("(all)");
            foreach (var c in _rows.Select(r => r.Category).Distinct()) _category.Items.Add(c);
            _category.SelectedItem = selected != null && _category.Items.Contains(selected) ? selected : "(all)";
            ApplyFilter();
        }

        private IEnumerable<Row> Filtered()
        {
            var q = (_search.Text ?? "").Trim();
            var cat = _category.SelectedItem as string;
            return _rows.Where(r =>
                (cat == null || cat == "(all)" || r.Category == cat) &&
                (q.Length == 0 || r.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                 r.Description.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0));
        }

        private void ApplyFilter()
        {
            var items = Filtered().ToList();
            _list.ItemsSource = items;
            _count.Text = $"{items.Count} / {_rows.Count} tools";
        }

        private void CopyEndpoint()
        {
            var app = App.Instance;
            var url = app != null && app.IsServerRunning ? app.Server.Url : $"http://localhost:{app?.Settings?.Port ?? 8765}/mcp";
            TrySetClipboard(url);
        }

        private void CopyMarkdown()
        {
            var sb = new StringBuilder("| Tool | Category | Mode | Description |\n|---|---|---|---|\n");
            foreach (var r in Filtered())
                sb.Append($"| `{r.Name}` | {r.Category} | {r.Mode} | {r.Description.Replace("|", "\\|")} |\n");
            TrySetClipboard(sb.ToString());
        }

        private static void TrySetClipboard(string text)
        {
            try { Clipboard.SetText(text); }
            catch (Exception ex) { MessageBox.Show("Clipboard is busy, please try again.\n" + ex.Message, "Revit MCP"); }
        }
    }
}
