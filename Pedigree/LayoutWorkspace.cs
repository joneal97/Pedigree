using System.Drawing;
using System.Drawing.Imaging;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace Pedigree;

internal sealed class LayoutWorkspace
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly Form _owner;
    private readonly TabControl _tabs;
    private readonly Form1 _mainView;
    private readonly string _layoutPath;
    private readonly string _defaultCssPath;
    private readonly Dictionary<TabPage, Form> _floating = new();
    private readonly Dictionary<TabPage, TabControl> _floatingHosts = new();
    private LayoutDocument _document = new();
    private readonly List<LayoutPageState> _layoutPages = new();
    private readonly List<TextBox> _cssPathBoxes = new();
    private readonly List<TextBox> _cssEditors = new();
    private bool _restoring;

    private sealed class LayoutPageState
    {
        public CheckBox Mode { get; set; } = null!;
        public ListBox Tabs { get; set; } = null!;
        public ComboBox Presets { get; set; } = null!;
        public TextBox PresetName { get; set; } = null!;
        public FlowLayoutPanel Actions { get; set; } = null!;
    }

    private sealed class LayoutDocument
    {
        public int Schema { get; set; } = 1;
        public string? ActivePreset { get; set; }
        public List<LayoutPreset> Presets { get; set; } = new();
        public bool LayoutModeEnabled { get; set; }
        public string CssPath { get; set; } = "";
    }

    private sealed class LayoutPreset
    {
        public string Title { get; set; } = "";
        public List<string> TabOrder { get; set; } = new();
        public List<string> FloatingTabs { get; set; } = new();
        public Dictionary<string, bool> PersonalCardFields { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public int PersonalCardFontScale { get; set; } = 100;
        public List<FloatingWindow> WindowBounds { get; set; } = new();
    }

    private sealed class FloatingWindow
    {
        public string TabName { get; set; } = "";
        public int X { get; set; }
        public int Y { get; set; }
        public int Width { get; set; } = 900;
        public int Height { get; set; } = 700;
    }

    private sealed record TabChoice(TabPage Page)
    {
        public override string ToString() => Page.Text;
    }

    public LayoutWorkspace(Form owner, TabControl tabs, Form1 mainView)
    {
        _owner = owner;
        _tabs = tabs;
        _mainView = mainView;
        string root = FindRepositoryRoot();
        _layoutPath = Path.Combine(root, "tree-layout.json");
        _defaultCssPath = Path.Combine(root, "layout-styles.css");
        LoadDocument();
    }

    private static string FindRepositoryRoot()
    {
        foreach (string start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            for (DirectoryInfo? directory = new DirectoryInfo(start); directory != null; directory = directory.Parent)
            {
                string gitMarker = Path.Combine(directory.FullName, ".git");
                if (Directory.Exists(gitMarker) || File.Exists(gitMarker)) return directory.FullName;
            }
        }
        return Environment.CurrentDirectory;
    }

    public void AddTabs()
    {
        var layout = new TabPage("Layout") { BackColor = Color.White };
        layout.Controls.Add(BuildLayoutPage());
        var style = new TabPage("Layout-style") { BackColor = Color.White };
        style.Controls.Add(BuildLayoutPage());
        var css = new TabPage("Layout-CSS") { BackColor = Color.White };
        css.Controls.Add(BuildCssPage());
        _tabs.TabPages.Add(layout);
        _tabs.TabPages.Add(style);
        _tabs.TabPages.Add(css);
        RebuildTabList();
        ApplyCurrentPreset();
        _restoring = true;
        foreach (LayoutPageState page in _layoutPages) page.Mode.Checked = _document.LayoutModeEnabled;
        _restoring = false;
        ApplyCssFile();
    }

    private Control BuildLayoutPage()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(18), ColumnCount = 1, RowCount = 6 };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 72F));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 58F));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 80F));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 46F));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
        var heading = new Label
        {
            Dock = DockStyle.Fill,
            Font = new Font("Segoe UI", 14F, FontStyle.Bold),
            Text = "Arrange tabs, float panels, and save named layout presets. Changes apply to the main workspace.",
            TextAlign = ContentAlignment.MiddleLeft
        };
        var state = new LayoutPageState();
        _layoutPages.Add(state);
        var modeRow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false };
        state.Mode = new CheckBox { AutoSize = true, Font = new Font("Segoe UI", 11F, FontStyle.Bold), Text = "Enable layout editing", Padding = new Padding(4, 8, 8, 0) };
        state.Mode.CheckedChanged += (_, _) =>
        {
            if (_restoring) return;
            _document.LayoutModeEnabled = state.Mode.Checked;
            _restoring = true;
            foreach (LayoutPageState page in _layoutPages) page.Mode.Checked = state.Mode.Checked;
            _restoring = false;
            ApplyLayoutMode();
            SaveDocument();
        };
        modeRow.Controls.Add(state.Mode);
        modeRow.Controls.Add(new Label { AutoSize = true, Padding = new Padding(10, 11, 0, 0), Text = "When enabled, move tabs up/down or open them in movable windows." });
        var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55F));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45F));
        state.Tabs = new ListBox { Dock = DockStyle.Fill, Font = new Font("Segoe UI", 11F), IntegralHeight = false };
        state.Tabs.SelectedIndexChanged += (_, _) => UpdateLayoutButtons();
        body.Controls.Add(state.Tabs, 0, 0);
        body.Controls.Add(BuildPersonalCardSettings(), 1, 0);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoScroll = true };
        state.Actions = actions;
        AddAction("Move up", 95, () => MoveSelectedTab(-1, state));
        AddAction("Move down", 105, () => MoveSelectedTab(1, state));
        AddAction("Open floating", 135, () => FloatSelectedTab(state));
        AddAction("Return to tabs", 135, () => ReturnAllFloatingTabs(state));
        var presets = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoScroll = true };
        state.Presets = new ComboBox { Width = 220, DropDownStyle = ComboBoxStyle.DropDownList };
        state.PresetName = new TextBox { Width = 190, PlaceholderText = "Layout title" };
        var save = new Button { Text = "Save layout", Width = 120, Height = 34 };
        save.Click += (_, _) => SaveNamedPreset(state);
        var restore = new Button { Text = "Restore selected", Width = 140, Height = 34 };
        restore.Click += (_, _) => RestoreSelectedPreset(state);
        var remove = new Button { Text = "Delete", Width = 80, Height = 34 };
        remove.Click += (_, _) => DeleteSelectedPreset(state);
        presets.Controls.Add(state.Presets);
        presets.Controls.Add(state.PresetName);
        presets.Controls.Add(save);
        presets.Controls.Add(restore);
        presets.Controls.Add(remove);
        var footer = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight };
        var screenshot = new Button { Text = "Screenshot layout", Width = 160, Height = 36 };
        screenshot.Click += (_, _) => SaveScreenshot(root);
        var openWindow = new Button { Text = "Open Layout in separate window", Width = 240, Height = 36 };
        openWindow.Click += (_, _) =>
        {
            Control page = BuildLayoutPage();
            OpenWorkspaceWindow("Layout", page, _layoutPages.Last());
        };
        footer.Controls.Add(screenshot);
        footer.Controls.Add(openWindow);
        root.Controls.Add(heading, 0, 0);
        root.Controls.Add(modeRow, 0, 1);
        root.Controls.Add(body, 0, 2);
        root.Controls.Add(actions, 0, 3);
        root.Controls.Add(presets, 0, 4);
        root.Controls.Add(footer, 0, 5);
        _restoring = true;
        state.Mode.Checked = _document.LayoutModeEnabled;
        _restoring = false;
        RebuildTabList();
        RefreshPresetList();
        UpdateLayoutButtons();
        return root;

        void AddAction(string text, int width, Action action)
        {
            var button = new Button { Text = text, Width = width, Height = 36, Enabled = false };
            button.Tag = action;
            button.Click += (_, _) => action();
            actions.Controls.Add(button);
        }
    }

    private Control BuildPersonalCardSettings()
    {
        var group = new GroupBox { Dock = DockStyle.Fill, Text = "Experimental · Personal Card fields and text size" };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(10), ColumnCount = 2, RowCount = 6 };
        for (int row = 0; row < 6; row++) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
        string[] fields = { "Name", "TG Number", "Born", "Died", "Parents", "Spouse", "Children", "Fun Fact" };
        for (int i = 0; i < fields.Length; i++)
        {
            string field = fields[i];
            bool visible = GetActivePreset().PersonalCardFields.TryGetValue(field, out bool configured) ? configured : true;
            var check = new CheckBox { Text = field, Checked = visible, Dock = DockStyle.Fill, Font = new Font("Segoe UI", 10F) };
            check.CheckedChanged += (_, _) =>
            {
                GetActivePreset().PersonalCardFields[field] = check.Checked;
                _mainView.ApplyPersonalCardLayout(GetActivePreset().PersonalCardFields, GetActivePreset().PersonalCardFontScale);
                SaveDocument();
            };
            layout.Controls.Add(check, i % 2, i / 2);
        }
        var smaller = new Button { Text = "A−", Width = 64, Height = 34 };
        smaller.Click += (_, _) => ChangePersonalCardScale(-10);
        var bigger = new Button { Text = "A+", Width = 64, Height = 34 };
        bigger.Click += (_, _) => ChangePersonalCardScale(10);
        var scaleLabel = new Label { AutoSize = true, Padding = new Padding(8, 9, 0, 0), Text = "Adjust card text" };
        var sizeRow = new FlowLayoutPanel { Dock = DockStyle.Fill };
        sizeRow.Controls.Add(smaller);
        sizeRow.Controls.Add(bigger);
        sizeRow.Controls.Add(scaleLabel);
        layout.Controls.Add(sizeRow, 0, 4);
        layout.SetColumnSpan(sizeRow, 2);
        var cardWindow = new Button { Text = "Open Personal Card in a large window", Dock = DockStyle.Fill, Height = 38 };
        cardWindow.Click += (_, _) => _mainView.OpenPersonalCardWindow();
        layout.Controls.Add(cardWindow, 0, 5);
        layout.SetColumnSpan(cardWindow, 2);
        group.Controls.Add(layout);
        return group;
    }

    private Control BuildCssPage()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16), ColumnCount = 1, RowCount = 4 };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 62F));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 42F));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
        root.Controls.Add(new Label
        {
            Dock = DockStyle.Fill,
            Text = "Edit layout-styles.css. Selectors: Form, TabPage, Label, TextBox, Button, GroupBox, ListBox. Properties: background-color/color (#RRGGBB), font-size (6–36pt), font-family.",
            TextAlign = ContentAlignment.MiddleLeft,
            Font = new Font("Segoe UI", 10F)
        }, 0, 0);
        var pathRow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false };
        var cssPathBox = new TextBox { Width = 760, ReadOnly = true };
        _cssPathBoxes.Add(cssPathBox);
        var choose = new Button { Text = "Choose CSS file", Width = 135, Height = 34 };
        choose.Click += (_, _) => ChooseCssFile();
        pathRow.Controls.Add(cssPathBox);
        pathRow.Controls.Add(choose);
        root.Controls.Add(pathRow, 0, 1);
        var cssEditor = new TextBox { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Both, WordWrap = false, Font = new Font("Consolas", 10F) };
        _cssEditors.Add(cssEditor);
        root.Controls.Add(cssEditor, 0, 2);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight };
        var apply = new Button { Text = "Save and apply CSS", Width = 170, Height = 36 };
        apply.Click += (_, _) => SaveAndApplyCss(cssEditor);
        var screenshot = new Button { Text = "Screenshot CSS tab", Width = 170, Height = 36 };
        screenshot.Click += (_, _) => SaveScreenshot(root);
        var openWindow = new Button { Text = "Open CSS editor in separate window", Width = 255, Height = 36 };
        openWindow.Click += (_, _) =>
        {
            Control page = BuildCssPage();
            OpenWorkspaceWindow("Layout-CSS", page, cssEditor: _cssEditors.Last(), cssPathBox: _cssPathBoxes.Last());
            ApplyCssFile();
        };
        actions.Controls.Add(apply);
        actions.Controls.Add(screenshot);
        actions.Controls.Add(openWindow);
        root.Controls.Add(actions, 0, 3);
        return root;
    }

    private void LoadDocument()
    {
        if (File.Exists(_layoutPath))
        {
            _document = JsonSerializer.Deserialize<LayoutDocument>(File.ReadAllText(_layoutPath), JsonOptions)
                ?? throw new InvalidDataException("tree-layout.json is invalid.");
            if (_document.Schema != 1 || _document.Presets == null) throw new InvalidDataException("tree-layout.json uses an unsupported format.");
        }
        else
        {
            _document.CssPath = _defaultCssPath;
            EnsureDefaultCss();
        }
        if (string.IsNullOrWhiteSpace(_document.CssPath)) _document.CssPath = _defaultCssPath;
    }

    private void EnsureDefaultCss()
    {
        if (File.Exists(_defaultCssPath)) return;
        File.WriteAllText(_defaultCssPath,
            "Form { background-color: #F5F9FF; color: #23364D; font-family: Segoe UI; font-size: 10pt; }\r\n" +
            "TabPage { background-color: #FFFFFF; color: #23364D; }\r\n" +
            "GroupBox { background-color: #FFFFFF; color: #294A7A; }\r\n" +
            "TextBox { background-color: #FFFFFF; color: #202020; font-size: 10pt; }\r\n" +
            "Button { background-color: #E1ECFC; color: #23364D; font-size: 9pt; }\r\n");
    }

    private void ApplyCurrentPreset()
    {
        LayoutPreset preset = GetActivePreset();
        _restoring = true;
        ApplyPresetOrder(preset);
        ApplyFloatingWindows(preset);
        _mainView.ApplyPersonalCardLayout(preset.PersonalCardFields, preset.PersonalCardFontScale);
        RefreshPresetList();
        _restoring = false;
    }

    private LayoutPreset GetActivePreset()
    {
        if (string.IsNullOrWhiteSpace(_document.ActivePreset)) return EnsureDefaultPreset();
        LayoutPreset? active = _document.Presets.FirstOrDefault(preset => preset.Title == _document.ActivePreset);
        return active ?? EnsureDefaultPreset();
    }

    private LayoutPreset EnsureDefaultPreset()
    {
        LayoutPreset? preset = _document.Presets.FirstOrDefault(item => item.Title == "Default");
        if (preset == null)
        {
            preset = new LayoutPreset { Title = "Default" };
            _document.Presets.Add(preset);
        }
        _document.ActivePreset ??= preset.Title;
        return preset;
    }

    private void RebuildTabList()
    {
        foreach (LayoutPageState state in _layoutPages)
        {
            string? selectedName = (state.Tabs.SelectedItem as TabChoice)?.Page.Text;
            state.Tabs.BeginUpdate();
            state.Tabs.Items.Clear();
            foreach (TabPage page in _tabs.TabPages) state.Tabs.Items.Add(new TabChoice(page));
            state.Tabs.SelectedItem = state.Tabs.Items.Cast<TabChoice>().FirstOrDefault(choice => choice.Page.Text == selectedName)
                ?? state.Tabs.Items.Cast<TabChoice>().FirstOrDefault();
            state.Tabs.EndUpdate();
        }
    }

    private void RefreshPresetList()
    {
        foreach (LayoutPageState state in _layoutPages)
        {
            string? selected = _document.ActivePreset;
            state.Presets.Items.Clear();
            foreach (LayoutPreset preset in _document.Presets.OrderBy(preset => preset.Title, StringComparer.CurrentCultureIgnoreCase)) state.Presets.Items.Add(preset.Title);
            state.Presets.SelectedItem = selected;
        }
    }

    private void ApplyPresetOrder(LayoutPreset preset)
    {
        foreach (string tabName in preset.FloatingTabs.ToArray())
        {
            TabPage? page = FindTab(tabName);
            if (page != null && page.Parent == _tabs) FloatTab(page, FindWindowBounds(preset, tabName));
        }
        var orderedPages = preset.TabOrder.Select(FindTab).Where(page => page != null && page.Parent == _tabs).Cast<TabPage>()
            .Concat(_tabs.TabPages.Cast<TabPage>().Where(page => !preset.TabOrder.Contains(page.Text, StringComparer.OrdinalIgnoreCase))).ToArray();
        _tabs.SuspendLayout();
        _tabs.TabPages.Clear();
        foreach (TabPage page in orderedPages) _tabs.TabPages.Add(page);
        _tabs.ResumeLayout();
        RebuildTabList();
    }

    private TabPage? FindTab(string title) => _tabs.TabPages.Cast<TabPage>().FirstOrDefault(page => page.Text.Equals(title, StringComparison.OrdinalIgnoreCase))
        ?? _floating.Keys.FirstOrDefault(page => page.Text.Equals(title, StringComparison.OrdinalIgnoreCase));

    private static FloatingWindow? FindWindowBounds(LayoutPreset preset, string title) => preset.WindowBounds.FirstOrDefault(window => window.TabName == title);

    private void ApplyFloatingWindows(LayoutPreset preset)
    {
        foreach (string title in preset.FloatingTabs)
        {
            TabPage? page = FindTab(title);
            if (page != null && !_floating.ContainsKey(page)) FloatTab(page, FindWindowBounds(preset, title));
        }
    }

    private void ApplyLayoutMode()
    {
        bool enabled = _document.LayoutModeEnabled;
        UpdateLayoutButtons();
        UpdateStatus(enabled ? "Layout editing enabled. Use Move up/down or Open floating." : "Layout editing disabled.");
    }

    private void UpdateLayoutButtons()
    {
        foreach (LayoutPageState state in _layoutPages)
        {
            bool enabled = state.Mode.Checked && state.Tabs.SelectedItem is TabChoice;
            foreach (Control control in state.Actions.Controls)
                if (control is Button button) button.Enabled = enabled;
        }
    }

    private void MoveSelectedTab(int delta, LayoutPageState state)
    {
        if (!state.Mode.Checked || state.Tabs.SelectedItem is not TabChoice choice) return;
        int index = _tabs.TabPages.IndexOf(choice.Page);
        int next = Math.Clamp(index + delta, 0, _tabs.TabPages.Count - 1);
        if (index < 0 || next == index) return;
        _tabs.TabPages.Remove(choice.Page);
        _tabs.TabPages.Insert(next, choice.Page);
        RebuildTabList();
        foreach (LayoutPageState pageState in _layoutPages)
            pageState.Tabs.SelectedItem = pageState.Tabs.Items.Cast<TabChoice>().FirstOrDefault(item => item.Page == choice.Page);
        SaveDocument();
    }

    private void FloatSelectedTab(LayoutPageState state)
    {
        if (!state.Mode.Checked || state.Tabs.SelectedItem is not TabChoice choice) return;
        if (choice.Page.Text is "Layout" or "Layout-style" or "Layout-CSS")
        {
            ShowMessage("Keep the Layout and CSS editor tabs docked so they remain available.", "Layout");
            return;
        }
        FloatTab(choice.Page, null);
        RebuildTabList();
        SaveDocument();
    }

    private void FloatTab(TabPage page, FloatingWindow? bounds)
    {
        if (_floating.ContainsKey(page)) return;
        _tabs.TabPages.Remove(page);
        var window = new Form
        {
            Text = page.Text,
            StartPosition = bounds == null ? FormStartPosition.CenterParent : FormStartPosition.Manual,
            Size = new Size(Math.Max(400, bounds?.Width ?? 950), Math.Max(300, bounds?.Height ?? 720)),
            MinimumSize = new Size(420, 320)
        };
        if (bounds != null) window.Location = new Point(bounds.X, bounds.Y);
        var floatingHost = new TabControl { Dock = DockStyle.Fill };
        floatingHost.TabPages.Add(page);
        window.Controls.Add(floatingHost);
        _floating.Add(page, window);
        _floatingHosts.Add(page, floatingHost);
        window.FormClosing += (_, args) =>
        {
            if (_owner.IsDisposed) return;
            args.Cancel = true;
            ReturnTab(page, window);
        };
        window.ResizeEnd += (_, _) => SaveDocument();
        window.Move += (_, _) => { if (!_restoring) SaveDocument(); };
        window.Show(_owner);
        RebuildTabList();
    }

    private void ReturnTab(TabPage page, Form window)
    {
        if (!_floating.Remove(page)) return;
        if (_floatingHosts.Remove(page, out TabControl? floatingHost))
        {
            floatingHost.TabPages.Remove(page);
            window.Controls.Remove(floatingHost);
            floatingHost.Dispose();
        }
        page.Dock = DockStyle.Fill;
        _tabs.TabPages.Add(page);
        window.Dispose();
        RebuildTabList();
        SaveDocument();
    }

    private void ReturnAllFloatingTabs(LayoutPageState state)
    {
        if (!state.Mode.Checked) return;
        foreach (var item in _floating.ToArray()) ReturnTab(item.Key, item.Value);
        SaveDocument();
    }

    private void SaveNamedPreset(LayoutPageState state)
    {
        if (!state.Mode.Checked)
        {
            ShowMessage("Check Enable layout editing before saving a layout.", "Layout");
            return;
        }
        string title = state.PresetName.Text.Trim();
        if (title.Length == 0)
        {
            ShowMessage("Enter a title for this layout.", "Layout");
            return;
        }
        LayoutPreset? preset = _document.Presets.FirstOrDefault(item => item.Title.Equals(title, StringComparison.OrdinalIgnoreCase));
        if (preset == null)
        {
            preset = new LayoutPreset { Title = title };
            _document.Presets.Add(preset);
        }
        CapturePreset(preset);
        _document.ActivePreset = preset.Title;
        RefreshPresetList();
        SaveDocument();
        UpdateStatus("Saved layout: " + preset.Title);
    }

    private void CapturePreset(LayoutPreset preset)
    {
        preset.TabOrder = _tabs.TabPages.Cast<TabPage>().Select(page => page.Text).ToList();
        preset.FloatingTabs = _floating.Keys.Select(page => page.Text).ToList();
        preset.WindowBounds = _floating.Select(item => new FloatingWindow
        {
            TabName = item.Key.Text,
            X = item.Value.Location.X,
            Y = item.Value.Location.Y,
            Width = item.Value.Width,
            Height = item.Value.Height
        }).ToList();
        preset.PersonalCardFields = _mainView.GetPersonalCardFields().ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
        preset.PersonalCardFontScale = _mainView.PersonalCardFontScale;
    }

    private void RestoreSelectedPreset(LayoutPageState state)
    {
        if (state.Presets.SelectedItem is not string title) return;
        LayoutPreset? preset = _document.Presets.FirstOrDefault(item => item.Title == title);
        if (preset == null) return;
        _restoring = true;
        ReturnAllFloatingTabsCore();
        _document.ActivePreset = preset.Title;
        ApplyPresetOrder(preset);
        ApplyFloatingWindows(preset);
        _mainView.ApplyPersonalCardLayout(preset.PersonalCardFields, preset.PersonalCardFontScale);
        _restoring = false;
        SaveDocument();
        UpdateStatus("Restored layout: " + preset.Title);
    }

    private void ReturnAllFloatingTabsCore()
    {
        foreach (var item in _floating.ToArray())
        {
            _floating.Remove(item.Key);
            if (_floatingHosts.Remove(item.Key, out TabControl? floatingHost))
            {
                floatingHost.TabPages.Remove(item.Key);
                item.Value.Controls.Remove(floatingHost);
                floatingHost.Dispose();
            }
            _tabs.TabPages.Add(item.Key);
            item.Value.Dispose();
        }
    }

    private void DeleteSelectedPreset(LayoutPageState state)
    {
        if (state.Presets.SelectedItem is not string title) return;
        if (title == "Default")
        {
            ShowMessage("The Default layout cannot be deleted.", "Layout");
            return;
        }
        _document.Presets.RemoveAll(preset => preset.Title == title);
        if (_document.ActivePreset == title) _document.ActivePreset = "Default";
        RefreshPresetList();
        SaveDocument();
    }

    private void ChangePersonalCardScale(int adjustment)
    {
        LayoutPreset preset = GetActivePreset();
        SavePersonalCardFontScale(Math.Clamp(preset.PersonalCardFontScale + adjustment, 70, 180));
    }

    internal void SavePersonalCardFontScale(int fontScale)
    {
        GetActivePreset().PersonalCardFontScale = Math.Clamp(fontScale, 70, 180);
        SaveDocument();
    }

    private void ChooseCssFile()
    {
        using var dialog = new OpenFileDialog { Filter = "CSS files (*.css)|*.css|All files (*.*)|*.*", CheckFileExists = true };
        if (dialog.ShowDialog(_owner) != DialogResult.OK) return;
        _document.CssPath = dialog.FileName;
        ApplyCssFile();
        SaveDocument();
    }

    private void SaveAndApplyCss(TextBox editor)
    {
        try
        {
            EnsureDefaultCss();
            File.WriteAllText(_document.CssPath, editor.Text);
            ApplyCssText(editor.Text);
            SaveDocument();
            UpdateStatus("Saved and applied stylesheet: " + _document.CssPath);
        }
        catch (Exception ex)
        {
            ShowError("Could not save/apply the stylesheet: " + ex.Message, "Layout CSS");
        }
    }

    private void ApplyCssFile()
    {
        try
        {
            if (!File.Exists(_document.CssPath)) EnsureDefaultCss();
            string css = File.ReadAllText(_document.CssPath);
            foreach (TextBox editor in _cssEditors) editor.Text = css;
                foreach (TextBox pathBox in _cssPathBoxes) pathBox.Text = _document.CssPath;
            ApplyCssText(css);
        }
        catch (Exception ex)
        {
            ShowError("Could not read the stylesheet: " + ex.Message, "Layout CSS");
        }
    }

    private void ApplyCssText(string css)
    {
        MatchCollection rules = Regex.Matches(css, "(?<selector>[A-Za-z]+)\\s*\\{(?<body>[^}]*)\\}");
        foreach (Match rule in rules)
        {
            string selector = rule.Groups["selector"].Value;
            Dictionary<string, string> declarations = Regex.Matches(rule.Groups["body"].Value, "(?<name>[A-Za-z-]+)\\s*:\\s*(?<value>[^;]+)")
                .Cast<Match>().ToDictionary(match => match.Groups["name"].Value.Trim().ToLowerInvariant(), match => match.Groups["value"].Value.Trim(), StringComparer.OrdinalIgnoreCase);
            IEnumerable<Control> styledControls = new Control[] { _owner }
                .Concat(EnumerateControls(_owner))
                .Concat(_floating.Values.SelectMany(window => new Control[] { window }.Concat(EnumerateControls(window))));
            foreach (Control control in styledControls)
            {
                if (!MatchesSelector(control, selector)) continue;
                ApplyDeclarations(control, declarations);
            }
        }
    }

    private static IEnumerable<Control> EnumerateControls(Control parent)
    {
        foreach (Control control in parent.Controls)
        {
            yield return control;
            foreach (Control child in EnumerateControls(control)) yield return child;
        }
    }

    private static bool MatchesSelector(Control control, string selector) => selector switch
    {
        "Form" => control is Form,
        "TabPage" => control is TabPage,
        "Label" => control is Label,
        "TextBox" => control is TextBox,
        "Button" => control is Button,
        "GroupBox" => control is GroupBox,
        "ListBox" => control is ListBox,
        _ => false
    };

    private static void ApplyDeclarations(Control control, IReadOnlyDictionary<string, string> declarations)
    {
        if (declarations.TryGetValue("background-color", out string? background) && TryCssColor(background, out Color backColor)) control.BackColor = backColor;
        if (declarations.TryGetValue("color", out string? foreground) && TryCssColor(foreground, out Color foreColor)) control.ForeColor = foreColor;
        if (declarations.TryGetValue("font-size", out string? fontSize))
        {
            Match size = Regex.Match(fontSize, "^(?<size>[0-9]+(?:\\.[0-9]+)?)");
            if (size.Success && float.TryParse(size.Groups["size"].Value, System.Globalization.CultureInfo.InvariantCulture, out float points) && points is >= 6 and <= 36)
                control.Font = new Font(control.Font.FontFamily, points, control.Font.Style);
        }
        if (declarations.TryGetValue("font-family", out string? fontFamily))
        {
            string family = fontFamily.Trim(' ', '\'', '"');
            try { control.Font = new Font(family, control.Font.Size, control.Font.Style); }
            catch (ArgumentException ex) { throw new InvalidDataException($"Unsupported CSS font family '{family}'.", ex); }
        }
    }

    private static bool TryCssColor(string value, out Color color)
    {
        color = Color.Empty;
        if (!Regex.IsMatch(value, "^#[0-9a-fA-F]{6}$")) return false;
        color = ColorTranslator.FromHtml(value);
        return true;
    }

    private void SaveScreenshot(Control source)
    {
        using var dialog = new SaveFileDialog
        {
            Title = "Save layout screenshot",
            Filter = "PNG image (*.png)|*.png|JPEG image (*.jpg;*.jpeg)|*.jpg;*.jpeg",
            FileName = "styles.png",
            InitialDirectory = Directory.Exists(@"C:\styles") ? @"C:\styles" : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            AddExtension = true
        };
        if (dialog.ShowDialog(_owner) != DialogResult.OK) return;
        try
        {
            using var bitmap = new Bitmap(Math.Max(1, source.Width), Math.Max(1, source.Height));
            source.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
            bitmap.Save(dialog.FileName, Path.GetExtension(dialog.FileName).Equals(".jpg", StringComparison.OrdinalIgnoreCase) || Path.GetExtension(dialog.FileName).Equals(".jpeg", StringComparison.OrdinalIgnoreCase) ? ImageFormat.Jpeg : ImageFormat.Png);
            string stylesDirectory = @"C:\styles";
            Directory.CreateDirectory(stylesDirectory);
            string cssCopyPath = Path.Combine(stylesDirectory, "layout-styles.css");
            if (!Path.GetFullPath(_document.CssPath).Equals(Path.GetFullPath(cssCopyPath), StringComparison.OrdinalIgnoreCase))
                File.Copy(_document.CssPath, cssCopyPath, true);
            File.WriteAllText(Path.Combine(stylesDirectory, "readme.txt"), "Layout CSS source file currently read by Pedigree:" + Environment.NewLine + _document.CssPath + Environment.NewLine);
            UpdateStatus("Screenshot saved: " + dialog.FileName + " · CSS copy and stylesheet path saved under C:\\styles.");
        }
        catch (Exception ex)
        {
            ShowError("Could not save screenshot or CSS companion files: " + ex.Message, "Layout screenshot");
        }
    }

    private void OpenWorkspaceWindow(string title, Control content, LayoutPageState? layoutState = null, TextBox? cssEditor = null, TextBox? cssPathBox = null)
    {
        var window = new Form { Text = title, StartPosition = FormStartPosition.CenterParent, Size = new Size(1100, 820), MinimumSize = new Size(800, 600) };
        content.Dock = DockStyle.Fill;
        window.Controls.Add(content);
        window.FormClosed += (_, _) =>
        {
            content.Parent?.Controls.Remove(content);
            if (layoutState != null) _layoutPages.Remove(layoutState);
            if (cssEditor != null) _cssEditors.Remove(cssEditor);
            if (cssPathBox != null) _cssPathBoxes.Remove(cssPathBox);
            if (title == "Layout" && _tabs.TabPages.Cast<TabPage>().FirstOrDefault(page => page.Text == "Layout") is TabPage layoutPage)
                layoutPage.Controls.Add(BuildLayoutPage());
            if (title == "Layout-CSS" && _tabs.TabPages.Cast<TabPage>().FirstOrDefault(page => page.Text == "Layout-CSS") is TabPage cssPage)
            {
                cssPage.Controls.Add(BuildCssPage());
                ApplyCssFile();
            }
            content.Dispose();
        };
        window.Show(_owner);
    }

    private void SaveDocument()
    {
        if (_restoring) return;
        CapturePreset(GetActivePreset());
        _document.LayoutModeEnabled = _layoutPages.FirstOrDefault()?.Mode.Checked ?? _document.LayoutModeEnabled;
        string temporary = _layoutPath + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(_document, JsonOptions));
            File.Move(temporary, _layoutPath, true);
            RefreshPresetList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            ShowError("Could not save tree-layout.json: " + ex.Message, "Layout persistence");
        }
        finally
        {
            try
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
            catch (IOException ex)
            {
                ShowError("Could not remove the temporary layout file: " + ex.Message, "Layout persistence");
            }
        }
    }

    private void ShowMessage(string text, string title) => MessageBox.Show(_owner, text, title, MessageBoxButtons.OK, MessageBoxIcon.Information);
    private void ShowError(string text, string title) => MessageBox.Show(_owner, text, title, MessageBoxButtons.OK, MessageBoxIcon.Error);
    private void UpdateStatus(string text) => _mainView.SetLayoutStatus(text);

    }
