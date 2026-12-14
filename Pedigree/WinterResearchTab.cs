using System.Drawing;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace Pedigree;

internal sealed class WinterResearchTab
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private static readonly Color[] MatchColors =
    {
        Color.FromArgb(33, 72, 130),
        Color.FromArgb(35, 122, 184),
        Color.FromArgb(41, 169, 178),
        Color.FromArgb(77, 165, 91),
        Color.FromArgb(207, 204, 59),
        Color.FromArgb(226, 130, 48),
        Color.FromArgb(211, 52, 48)
    };

    private readonly IWin32Window _owner;
    private readonly List<ResearchPerson> _people = new();
    private readonly List<ResearchRecord> _records = new();
    private readonly System.Windows.Forms.Timer _saveTimer;
    private readonly System.Windows.Forms.Timer _pulseTimer;
    private WinterState _state = new();
    private string? _trackerDirectory;
    private string? _notesPath;
    private string? _statePath;
    private ListBox? _peopleList;
    private ListBox? _notesList;
    private ListBox? _recordsList;
    private TextBox? _peopleSearch;
    private TextBox? _recordSearch;
    private TextBox? _personDetails;
    private TextBox? _noteEditor;
    private TextBox? _recordViewer;
    private TextBox? _stateViewer;
    private TextBox? _snapshotViewer;
    private Label? _selectedPersonLabel;
    private Label? _graphNameLabel;
    private Label? _graphVitalDetailsLabel;
    private Label? _graphSourceLabel;
    private FlowLayoutPanel? _graphParentsPanel;
    private TabControl? _graphMarriageTabs;
    private ListBox? _graphNotesList;
    private TextBox? _graphNoteEditor;
    private string? _graphActiveNoteId;
    private string? _graphDisplayedPersonKey;
    private string? _graphContextKey;
    private ResearchRecord? _graphProfileRecord;
    private bool _updatingGraphNoteEditor;
    private Label? _statusLabel;
    private Label? _recordPositionLabel;
    private Label? _recordActionPersonLabel;
    private Label? _matchScoreLabel;
    private CheckBox? _filterRecordsCheckBox;
    private Button? _autoAssignButton;
    private Button? _attachRecordButton;
    private Button? _detachRecordButton;
    private readonly List<Panel> _matchLights = new();
    private ResearchPerson? _selectedPerson;
    private string? _activeNoteId;
    private int _pulseStep;
    private bool _updatingNoteEditor;
    private bool _refreshingRecords;
    private bool _loadingState;

    private sealed class WinterState
    {
        public int Schema { get; set; } = 1;
        public List<SavedPerson> People { get; set; } = new();
        public List<SavedNote> Notes { get; set; } = new();
        public List<RecordPersonLink> RecordLinks { get; set; } = new();
        public List<RecordPersonLink> SuppressedAutoLinks { get; set; } = new();
        public string? SelectedPersonKey { get; set; }
        public string? SelectedRecordFileName { get; set; }
        public string? SelectedNoteId { get; set; }
        public string PeopleSearch { get; set; } = "";
        public string RecordSearch { get; set; } = "";
        public bool FilterRecordsToSelectedPerson { get; set; }
        public string DraftNoteText { get; set; } = "";
        public string? DraftNotePersonKey { get; set; }
        public Dictionary<string, string> GraphDraftNotes { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> GraphSelectedNoteIds { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class NotesMirror
    {
        public int Schema { get; set; } = 1;
        public List<SavedPerson> People { get; set; } = new();
        public List<SavedNote> Notes { get; set; } = new();
    }

    private sealed class SavedPerson
    {
        public string Key { get; set; } = "";
        public string Name { get; set; } = "";
        public string Tg { get; set; } = "";
        public string Details { get; set; } = "";
    }

    private sealed class SavedNote
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Text { get; set; } = "";
        public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
        public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
        public List<string> PersonKeys { get; set; } = new();
        public List<string> RecordFileNames { get; set; } = new();
    }

    private sealed class RecordPersonLink
    {
        public string RecordFileName { get; set; } = "";
        public string PersonKey { get; set; } = "";
        public string Reason { get; set; } = "";
        public int MatchLevel { get; set; }
        public bool AutoAssigned { get; set; }
        public DateTimeOffset LinkedAt { get; set; } = DateTimeOffset.Now;
    }

    private sealed class ResearchPerson(string key, string name, string tg, string details, string profile, IReadOnlyList<string> aliases)
    {
        public string Key { get; } = key;
        public string Name { get; } = name;
        public string Tg { get; } = tg;
        public string Details { get; } = details;
        public string Profile { get; } = profile;
        public IReadOnlyList<string> Aliases { get; } = aliases;
        public bool MatchesName(string value) =>
            string.Equals(Name, value?.Trim(), StringComparison.OrdinalIgnoreCase) ||
            Aliases.Any(alias => string.Equals(alias, value?.Trim(), StringComparison.OrdinalIgnoreCase));
        public override string ToString() => string.IsNullOrWhiteSpace(Tg) ? $"{Name} (no TG)" : $"{Name} ({Tg})";
    }

    private sealed record ResearchRecord(string FileName, string Title, string Json);
    private sealed record NoteListItem(string Id, string Label)
    {
        public override string ToString() => Label;
    }
    private sealed record RecordListItem(ResearchRecord Record, string Label)
    {
        public override string ToString() => Label;
    }

    private WinterResearchTab(IWin32Window owner)
    {
        _owner = owner;
        _saveTimer = new System.Windows.Forms.Timer { Interval = 600 };
        _saveTimer.Tick += (_, _) => SavePendingChanges();
        _pulseTimer = new System.Windows.Forms.Timer { Interval = 1200 };
        _pulseTimer.Tick += (_, _) => PulseControls();
        _pulseTimer.Start();
        if (_owner is Form form)
        {
            form.FormClosing += (_, args) =>
            {
                _saveTimer.Stop();
                try
                {
                    PersistStateAndNotes();
                }
                catch (Exception ex)
                {
                    args.Cancel = true;
                    MessageBox.Show(_owner, ex.Message, "Winter research save error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            };
        }
    }

    public static void AddTo(TabControl tabs, IWin32Window owner)
    {
        var workspace = new WinterResearchTab(owner);
        var researchTab = new TabPage("Winter research") { BackColor = Color.White };
        researchTab.Controls.Add(workspace.BuildResearchView());
        var dataTab = new TabPage("Winter data") { BackColor = Color.White };
        dataTab.Controls.Add(workspace.BuildDataView());
        var graphicalTab = new TabPage("Winter-graphical") { BackColor = Color.White };
        graphicalTab.Controls.Add(workspace.BuildGraphicalView());
        tabs.TabPages.Add(researchTab);
        tabs.TabPages.Add(dataTab);
        tabs.TabPages.Add(graphicalTab);
        workspace.LoadData();
    }

    private Control BuildResearchView()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(12),
            ColumnCount = 1,
            RowCount = 3
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 40F));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 28F));
        var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120F));
        var heading = new Label
        {
            Dock = DockStyle.Fill,
            Font = new Font("Segoe UI", 14F, FontStyle.Bold),
            ForeColor = Color.FromArgb(41, 74, 122),
            Text = "Winter research · browse genealogy records and keep notes linked to people",
            TextAlign = ContentAlignment.MiddleLeft
        };
        var exportButton = new Button { Dock = DockStyle.Fill, Text = "Export", Margin = new Padding(6, 2, 0, 2) };
        exportButton.Click += (_, _) => ExportWinterResearchData();
        header.Controls.Add(heading, 0, 0);
        header.Controls.Add(exportButton, 1, 0);
        var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1 };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 290F));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 480F));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        body.Controls.Add(BuildPeoplePanel(), 0, 0);
        body.Controls.Add(BuildNotesPanel(), 1, 0);
        body.Controls.Add(BuildRecordsPanel(), 2, 0);
        _statusLabel = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        root.Controls.Add(header, 0, 0);
        root.Controls.Add(body, 0, 1);
        root.Controls.Add(_statusLabel, 0, 2);
        return root;
    }

    private void ExportWinterResearchData()
    {
        const string exportDirectory = @"E:\14";
        try
        {
            if (_statePath == null) throw new InvalidOperationException("Winter research storage locations have not been initialized.");
            _saveTimer.Stop();
            PersistStateAndNotes();
            Directory.CreateDirectory(exportDirectory);
            string stateDestination = Path.Combine(exportDirectory, "winter-tab-state.json");
            File.Copy(_statePath, stateDestination, true);

            foreach (ResearchRecord record in _records)
                File.WriteAllText(Path.Combine(exportDirectory, record.FileName), record.Json);

            RefreshStateViewerIfVisible();
            string message = $"Exported winter-tab-state.json and {_records.Count} tracker JSON record(s) to {exportDirectory}.";
            UpdateStatus(message);
            MessageBox.Show(_owner, message, "Winter research export", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or JsonException)
        {
            UpdateStatus("Winter research export failed: " + ex.Message);
            MessageBox.Show(_owner, ex.Message, "Winter research export error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private Control BuildPeoplePanel()
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(0, 4, 8, 4), ColumnCount = 1, RowCount = 3 };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36F));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
        _peopleSearch = new TextBox { Dock = DockStyle.Fill, PlaceholderText = "Search name or TG" };
        _peopleList = new ListBox { Dock = DockStyle.Fill, Font = new Font("Segoe UI", 10F), IntegralHeight = false };
        _peopleSearch.TextChanged += (_, _) =>
        {
            _state.PeopleSearch = _peopleSearch.Text;
            RefreshPeopleList();
            SchedulePersistence();
        };
        _peopleList.SelectedIndexChanged += (_, _) => SelectPerson();
        var addPerson = new Button { Dock = DockStyle.Fill, Text = "Add person (TG optional)" };
        addPerson.Click += (_, _) => AddPerson();
        layout.Controls.Add(_peopleSearch, 0, 0);
        layout.Controls.Add(_peopleList, 0, 1);
        layout.Controls.Add(addPerson, 0, 2);
        return layout;
    }

    private Control BuildNotesPanel()
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(8, 4, 8, 4), ColumnCount = 1, RowCount = 6 };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38F));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 118F));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28F));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 150F));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42F));
        _selectedPersonLabel = new Label { Dock = DockStyle.Fill, Font = new Font("Segoe UI", 11F, FontStyle.Bold), TextAlign = ContentAlignment.MiddleLeft, Text = "Select a person" };
        _personDetails = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, WordWrap = true, BackColor = Color.White };
        var notesLabel = new Label { Dock = DockStyle.Fill, Text = "Saved notes (select one to edit or attach to a person)", TextAlign = ContentAlignment.MiddleLeft };
        _notesList = new ListBox { Dock = DockStyle.Fill, Font = new Font("Segoe UI", 9F), IntegralHeight = false };
        _noteEditor = new TextBox { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical, WordWrap = true, PlaceholderText = "Write research notes here..." };
        _notesList.SelectedIndexChanged += (_, _) => LoadSelectedNote();
        _noteEditor.TextChanged += (_, _) => NoteEditorChanged();
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoScroll = true };
        var newNote = new Button { Text = "New note", Width = 90, Height = 34 };
        newNote.Click += (_, _) => StartNewNote();
        var saveNote = new Button { Text = "Save note", Width = 95, Height = 34 };
        saveNote.Click += (_, _) => SaveCurrentNote();
        var attach = new Button { Text = "Attach note to person", Width = 175, Height = 34 };
        attach.Click += (_, _) => AttachSelectedNote();
        actions.Controls.Add(newNote);
        actions.Controls.Add(saveNote);
        actions.Controls.Add(attach);
        layout.Controls.Add(_selectedPersonLabel, 0, 0);
        layout.Controls.Add(_personDetails, 0, 1);
        layout.Controls.Add(notesLabel, 0, 2);
        layout.Controls.Add(_notesList, 0, 3);
        layout.Controls.Add(_noteEditor, 0, 4);
        layout.Controls.Add(actions, 0, 5);
        return layout;
    }

    private Control BuildRecordsPanel()
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(8, 4, 0, 4), ColumnCount = 1, RowCount = 6 };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38F));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 52F));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40F));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 130F));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40F));
        var searchRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 190F));
        _recordSearch = new TextBox { Dock = DockStyle.Fill, PlaceholderText = "Search record content" };
        _filterRecordsCheckBox = new CheckBox { Dock = DockStyle.Fill, Text = "Filter to selected person", TextAlign = ContentAlignment.MiddleLeft };
        _recordSearch.TextChanged += (_, _) =>
        {
            _state.RecordSearch = _recordSearch.Text;
            RefreshRecordsList();
            SchedulePersistence();
        };
        _filterRecordsCheckBox.CheckedChanged += (_, _) =>
        {
            _state.FilterRecordsToSelectedPerson = _filterRecordsCheckBox.Checked;
            RefreshRecordsList();
            SchedulePersistence();
        };
        searchRow.Controls.Add(_recordSearch, 0, 0);
        searchRow.Controls.Add(_filterRecordsCheckBox, 1, 0);
        _recordsList = new ListBox { Dock = DockStyle.Fill, Font = new Font("Segoe UI", 9F), IntegralHeight = false };
        _recordsList.SelectedIndexChanged += (_, _) =>
        {
            if (_refreshingRecords) return;
            if (_recordsList.SelectedItem is RecordListItem) ShowSelectedRecord(true);
            else UpdateRecordActions();
        };
        _recordViewer = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Font = new Font("Consolas", 9F), BackColor = Color.White };
        var aiBox = new GroupBox { Dock = DockStyle.Fill, Text = "AI · match signal" };
        var aiLayout = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Padding = new Padding(6, 4, 0, 0), AutoScroll = true };
        _autoAssignButton = new Button { Text = "Auto-assign JSON", Width = 150, Height = 34, FlatStyle = FlatStyle.Flat };
        _autoAssignButton.Click += (_, _) => AutoAssignSelectedRecord();
        aiLayout.Controls.Add(_autoAssignButton);
        for (int i = 0; i < MatchColors.Length; i++)
        {
            var light = new Panel
            {
                Width = 24,
                Height = 22,
                Margin = new Padding(4, 7, 2, 2),
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = Color.FromArgb(225, 228, 233),
                AccessibleName = $"Match strength light {i + 1} of 7"
            };
            _matchLights.Add(light);
            aiLayout.Controls.Add(light);
        }
        _matchScoreLabel = new Label { AutoSize = true, Padding = new Padding(5, 11, 0, 0), Text = "Match: 0/7" };
        aiLayout.Controls.Add(_matchScoreLabel);
        aiBox.Controls.Add(aiLayout);
        var recordActions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoScroll = true };
        _recordActionPersonLabel = new Label { AutoSize = false, Width = 240, Height = 32, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, Text = "Target: select a person" };
        _attachRecordButton = new Button { Text = "Attach JSON record to person", Width = 225, Height = 32, Enabled = false };
        _attachRecordButton.Click += (_, _) => AttachSelectedRecordToPerson();
        _detachRecordButton = new Button { Text = "Undo JSON attachment", Width = 175, Height = 32, Enabled = false };
        _detachRecordButton.Click += (_, _) => DetachSelectedRecordFromPerson();
        recordActions.Controls.Add(_recordActionPersonLabel);
        recordActions.Controls.Add(_attachRecordButton);
        recordActions.Controls.Add(_detachRecordButton);
        var navigation = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight };
        var openAiSignal = new Button { Text = "Open AI signal", Width = 145, Height = 32 };
        openAiSignal.Click += (_, _) =>
        {
            openAiSignal.Enabled = false;
            var aiWindow = new Form { Text = "Winter research · AI match signal", StartPosition = FormStartPosition.CenterParent, Size = new Size(1080, 180), MinimumSize = new Size(700, 150) };
            layout.Controls.Remove(aiBox);
            aiBox.Dock = DockStyle.Fill;
            aiWindow.Controls.Add(aiBox);
            aiWindow.FormClosing += (_, args) =>
            {
                aiWindow.Controls.Remove(aiBox);
                layout.Controls.Add(aiBox, 0, 1);
                aiBox.Dock = DockStyle.Fill;
                openAiSignal.Enabled = true;
                layout.PerformLayout();
            };
            aiWindow.Show(_owner);
        };
        navigation.Controls.Add(openAiSignal);
        var previous = new Button { Text = "◀ Previous", Width = 110, Height = 32 };
        previous.Click += (_, _) => MoveRecord(-1);
        var next = new Button { Text = "Next ▶", Width = 100, Height = 32 };
        next.Click += (_, _) => MoveRecord(1);
        _recordPositionLabel = new Label { AutoSize = true, Padding = new Padding(12, 8, 0, 0), Text = "No record selected" };
        navigation.Controls.Add(previous);
        navigation.Controls.Add(next);
        navigation.Controls.Add(_recordPositionLabel);
        layout.Controls.Add(searchRow, 0, 0);
        layout.Controls.Add(aiBox, 0, 1);
        layout.Controls.Add(recordActions, 0, 2);
        layout.Controls.Add(_recordsList, 0, 3);
        layout.Controls.Add(_recordViewer, 0, 4);
        layout.Controls.Add(navigation, 0, 5);
        UpdateRecordActions();
        return layout;
    }

    private Control BuildGraphicalView()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(14), ColumnCount = 2, RowCount = 2 };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 68F));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 32F));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 48F));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        var heading = new Label
        {
            Dock = DockStyle.Fill,
            Font = new Font("Segoe UI", 15F, FontStyle.Bold),
            ForeColor = Color.FromArgb(41, 74, 122),
            Text = "Winter graphical · family profile",
            TextAlign = ContentAlignment.MiddleLeft
        };
        var profile = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(6), ColumnCount = 1, RowCount = 3 };
        profile.RowStyles.Add(new RowStyle(SizeType.Absolute, 125F));
        profile.RowStyles.Add(new RowStyle(SizeType.Absolute, 34F));
        profile.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        var identity = new GroupBox { Dock = DockStyle.Fill, Text = "Selected person" };
        var identityLayout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(8, 2, 8, 4), ColumnCount = 1, RowCount = 3 };
        identityLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34F));
        identityLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 50F));
        identityLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        _graphNameLabel = new Label { Dock = DockStyle.Fill, Font = new Font("Segoe UI", 14F, FontStyle.Bold), ForeColor = Color.FromArgb(41, 74, 122), Text = "Select a person in Winter research", TextAlign = ContentAlignment.MiddleLeft };
        _graphVitalDetailsLabel = new Label { Dock = DockStyle.Fill, Font = new Font("Segoe UI", 10F), Text = "Birth date · Birth place · Sex", TextAlign = ContentAlignment.MiddleLeft };
        _graphSourceLabel = new Label { Dock = DockStyle.Fill, ForeColor = Color.FromArgb(45, 99, 164), Text = "Source profile will appear here", TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
        identityLayout.Controls.Add(_graphNameLabel, 0, 0);
        identityLayout.Controls.Add(_graphVitalDetailsLabel, 0, 1);
        identityLayout.Controls.Add(_graphSourceLabel, 0, 2);
        identity.Controls.Add(identityLayout);
        profile.Controls.Add(identity, 0, 0);
        profile.Controls.Add(new Label { Dock = DockStyle.Fill, Text = "Family connections · select a linked name to open that person", Font = new Font("Segoe UI", 10F, FontStyle.Italic), TextAlign = ContentAlignment.MiddleLeft }, 0, 1);
        var family = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, BackColor = Color.FromArgb(246, 249, 253), Padding = new Padding(8) };
        family.RowStyles.Add(new RowStyle(SizeType.Absolute, 156F));
        family.RowStyles.Add(new RowStyle(SizeType.Absolute, 28F));
        family.RowStyles.Add(new RowStyle(SizeType.Absolute, 82F));
        family.RowStyles.Add(new RowStyle(SizeType.Absolute, 28F));
        family.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        var parents = new GroupBox { Dock = DockStyle.Fill, Text = "Parents" };
        var parentsLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(4) };
        parentsLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36F));
        parentsLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        _graphParentsPanel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = true, Padding = new Padding(8, 0, 4, 4), AutoScroll = true };
        var openParents = new Button { Text = "Open parents in a larger window", Dock = DockStyle.Left, Width = 230, Height = 32 };
        openParents.Click += (_, _) =>
        {
            openParents.Enabled = false;
            if (_graphParentsPanel.Parent is not TableLayoutPanel parentsContent)
                throw new InvalidOperationException("The parents panel is not available.");
            var parentsWindow = new Form { Text = "Winter graphical · Parents", StartPosition = FormStartPosition.CenterParent, Size = new Size(1000, 600), MinimumSize = new Size(600, 400) };
            parentsContent.Controls.Remove(_graphParentsPanel);
            _graphParentsPanel.Dock = DockStyle.Fill;
            parentsWindow.Controls.Add(_graphParentsPanel);
            parentsWindow.FormClosed += (_, _) =>
            {
                parentsWindow.Controls.Remove(_graphParentsPanel);
                parentsContent.Controls.Add(_graphParentsPanel, 0, 1);
                _graphParentsPanel.Dock = DockStyle.Fill;
                openParents.Enabled = true;
            };
            parentsWindow.Show(_owner);
        };
        parentsLayout.Controls.Add(openParents, 0, 0);
        parentsLayout.Controls.Add(_graphParentsPanel, 0, 1);
        parents.Controls.Add(parentsLayout);
        var personNode = new Panel { Dock = DockStyle.Fill, BackColor = Color.FromArgb(218, 232, 252), BorderStyle = BorderStyle.FixedSingle };
        personNode.Controls.Add(new Label { Name = "graphCentralNodeName", Dock = DockStyle.Fill, Font = new Font("Segoe UI", 13F, FontStyle.Bold), ForeColor = Color.FromArgb(41, 74, 122), Text = "Selected person", TextAlign = ContentAlignment.MiddleCenter });
        _graphMarriageTabs = new TabControl { Dock = DockStyle.Fill, Font = new Font("Segoe UI", 9F) };
        family.Controls.Add(parents, 0, 0);
        family.Controls.Add(new Label { Dock = DockStyle.Fill, Text = "▼", ForeColor = Color.FromArgb(87, 116, 153), Font = new Font("Segoe UI", 12F, FontStyle.Bold), TextAlign = ContentAlignment.MiddleCenter }, 0, 1);
        family.Controls.Add(personNode, 0, 2);
        family.Controls.Add(new Label { Dock = DockStyle.Fill, Text = "▼  spouse and children", ForeColor = Color.FromArgb(87, 116, 153), Font = new Font("Segoe UI", 9F, FontStyle.Bold), TextAlign = ContentAlignment.MiddleCenter }, 0, 3);
        family.Controls.Add(_graphMarriageTabs, 0, 4);
        profile.Controls.Add(family, 0, 2);

        var notes = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(10, 6, 6, 6), ColumnCount = 1, RowCount = 5 };
        notes.RowStyles.Add(new RowStyle(SizeType.Absolute, 38F));
        notes.RowStyles.Add(new RowStyle(SizeType.Absolute, 220F));
        notes.RowStyles.Add(new RowStyle(SizeType.Absolute, 34F));
        notes.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        notes.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
        notes.Controls.Add(new Label { Dock = DockStyle.Fill, Font = new Font("Segoe UI", 11F, FontStyle.Bold), Text = "Notes for this person", TextAlign = ContentAlignment.MiddleLeft }, 0, 0);
        _graphNotesList = new ListBox { Dock = DockStyle.Fill, Font = new Font("Segoe UI", 9F), IntegralHeight = false };
        _graphNotesList.SelectedIndexChanged += (_, _) => LoadGraphNote();
        notes.Controls.Add(_graphNotesList, 0, 1);
        notes.Controls.Add(new Label { Dock = DockStyle.Fill, Text = "Notes are attached to the selected person and saved in winter-tab-state.json.", TextAlign = ContentAlignment.MiddleLeft }, 0, 2);
        _graphNoteEditor = new TextBox { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical, WordWrap = true, PlaceholderText = "Write notes about this person..." };
        _graphNoteEditor.TextChanged += (_, _) => GraphNoteEditorChanged();
        notes.Controls.Add(_graphNoteEditor, 0, 3);
        var noteActions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight };
        var newGraphNote = new Button { Text = "New note", Width = 100, Height = 34 };
        newGraphNote.Click += (_, _) => StartNewGraphNote();
        var saveGraphNote = new Button { Text = "Save note", Width = 100, Height = 34 };
        saveGraphNote.Click += (_, _) => SaveGraphNote();
        noteActions.Controls.Add(newGraphNote);
        noteActions.Controls.Add(saveGraphNote);
        notes.Controls.Add(noteActions, 0, 4);
        root.Controls.Add(heading, 0, 0);
        root.SetColumnSpan(heading, 2);
        root.Controls.Add(profile, 0, 1);
        root.Controls.Add(notes, 1, 1);
        return root;
    }

    private void RefreshGraphicalView()
    {
        if (_graphNameLabel == null || _graphMarriageTabs == null || _graphParentsPanel == null) return;
        ResearchRecord? profileRecord = _selectedPerson == null ? null : FindObservationProfile(_selectedPerson);
        string? contextKey = profileRecord == null
            ? (_selectedPerson == null ? null : "person:" + _selectedPerson.Key)
            : "record:" + profileRecord.FileName;
        if (_graphContextKey != contextKey)
        {
            SaveGraphDraftForCurrentPerson();
            _graphContextKey = contextKey;
            _graphDisplayedPersonKey = _selectedPerson?.Key;
            _graphActiveNoteId = null;
        }
        _graphProfileRecord = profileRecord;
        _graphParentsPanel.Controls.Clear();
        _graphMarriageTabs.TabPages.Clear();
        if (_selectedPerson == null)
        {
            _graphNameLabel.Text = "Select a person in Winter research";
            _graphVitalDetailsLabel!.Text = "Birth date · Birth place · Sex";
            _graphSourceLabel!.Text = "Source profile will appear here";
            _graphNotesList!.Items.Clear();
            _updatingGraphNoteEditor = true;
            _graphNoteEditor!.Clear();
            _updatingGraphNoteEditor = false;
            return;
        }

        ResearchPerson selectedPerson = _selectedPerson;
        _graphNameLabel.Text = selectedPerson.ToString();
        var centralNode = _graphParentsPanel.Parent?.Parent?.Controls.Find("graphCentralNodeName", true).FirstOrDefault() as Label;
        if (centralNode != null) centralNode.Text = selectedPerson.Name;

        if (profileRecord == null)
        {
            _graphVitalDetailsLabel!.Text = string.IsNullOrWhiteSpace(selectedPerson.Details) ? "No matching observation profile is linked yet." : selectedPerson.Details;
            _graphSourceLabel!.Text = "No observation source URL is available for this person.";
            AddFamilyNode(_graphParentsPanel, "No linked parent profile", "Attach a matching observation record in Winter research to show family connections.", false, null);
            AddMarriageTab("Family", null, null, Array.Empty<string>());
        }
        else
        {
            using JsonDocument document = JsonDocument.Parse(profileRecord.Json);
            JsonElement root = document.RootElement;
            JsonElement person = root.TryGetProperty("person", out JsonElement personElement) ? personElement : default;
            JsonElement fields = person.ValueKind == JsonValueKind.Object && person.TryGetProperty("fields", out JsonElement fieldsElement) ? fieldsElement : default;
            string birthDate = GetField(fields, "Birth Date", "Birth year");
            string birthPlace = GetField(fields, "Birth place");
            string sex = GetField(fields, "Sex");
            var vitalDetails = new List<string>();
            if (!string.IsNullOrWhiteSpace(birthDate)) vitalDetails.Add("Birth: " + birthDate);
            if (!string.IsNullOrWhiteSpace(birthPlace)) vitalDetails.Add("Place: " + birthPlace);
            if (!string.IsNullOrWhiteSpace(sex)) vitalDetails.Add("Sex: " + sex);
            _graphVitalDetailsLabel!.Text = vitalDetails.Count == 0 ? (string.IsNullOrWhiteSpace(selectedPerson.Details) ? "No birth or vital details in the linked source." : selectedPerson.Details) : string.Join("    ·    ", vitalDetails);
            string source = person.ValueKind == JsonValueKind.Object ? GetString(person, "source") : "";
            if (string.IsNullOrWhiteSpace(source) && person.ValueKind == JsonValueKind.Object) source = GetString(person, "source_url");
            _graphSourceLabel!.Text = string.IsNullOrWhiteSpace(source) ? "Source: " + profileRecord.FileName : "Source: " + source;
            _graphSourceLabel.Tag = source;
            _graphSourceLabel.Cursor = string.IsNullOrWhiteSpace(source) ? Cursors.Default : Cursors.Hand;
            _graphSourceLabel.Click -= OpenGraphSource;
            _graphSourceLabel.Click += OpenGraphSource;
            BuildParents(person, fields);
            BuildMarriageTabs(person, fields);
        }
        RefreshGraphNotes();
    }

    private ResearchRecord? FindObservationProfile(ResearchPerson person)
    {
        if (_state.SelectedRecordFileName != null)
        {
            ResearchRecord? selected = _records.FirstOrDefault(record => record.FileName == _state.SelectedRecordFileName);
            if (selected != null && !IsAutoLinkSuppressed(selected.FileName, person.Key) && IsObservationForPerson(selected, person)) return selected;
        }
        foreach (RecordPersonLink link in _state.RecordLinks.Where(link => link.PersonKey == person.Key))
        {
            ResearchRecord? linked = _records.FirstOrDefault(record => record.FileName == link.RecordFileName);
            if (linked != null && IsObservationForPerson(linked, person)) return linked;
        }
        return _records.FirstOrDefault(record => !IsAutoLinkSuppressed(record.FileName, person.Key) && IsObservationForPerson(record, person));
    }

    private static bool IsObservationForPerson(ResearchRecord record, ResearchPerson person)
    {
        using JsonDocument document = JsonDocument.Parse(record.Json);
        JsonElement root = document.RootElement;
        if (!string.Equals(GetString(root, "kind"), "observation", StringComparison.OrdinalIgnoreCase) ||
            !root.TryGetProperty("person", out JsonElement profile) || profile.ValueKind != JsonValueKind.Object) return false;
        return person.MatchesName(GetString(profile, "name"));
    }

    private static string GetField(JsonElement fields, params string[] names)
    {
        if (fields.ValueKind != JsonValueKind.Object) return "";
        foreach (string name in names)
            if (fields.TryGetProperty(name, out JsonElement value) && !string.IsNullOrWhiteSpace(GetElementString(value))) return GetElementString(value);
        return "";
    }

    private void BuildParents(JsonElement person, JsonElement fields)
    {
        var parents = new List<(string Name, string Role)>();
        if (person.TryGetProperty("supplemental", out JsonElement supplemental) &&
            supplemental.TryGetProperty("parent_profiles", out JsonElement parentProfiles) && parentProfiles.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement parent in parentProfiles.EnumerateArray())
            {
                string name = GetString(parent, "name");
                if (!string.IsNullOrWhiteSpace(name)) parents.Add((name, GetString(parent, "sex")));
            }
        }
        if (parents.Count == 0)
        {
            string father = GetField(fields, "name of father", "Father", "Father's name");
            string mother = GetField(fields, "name of mother", "Mother", "Mother's name");
            if (father.Length > 0) parents.Add((father, "Father"));
            if (mother.Length > 0) parents.Add((mother, "Mother"));
        }
        if (parents.Count == 0)
        {
            AddFamilyNode(_graphParentsPanel!, "No parent names in this profile", "", false, null);
            return;
        }
        foreach ((string name, string role) in parents.DistinctBy(parent => parent.Name, StringComparer.OrdinalIgnoreCase))
            AddFamilyNode(_graphParentsPanel!, name, string.IsNullOrWhiteSpace(role) ? "Parent" : role, true, name);
    }

    private void BuildMarriageTabs(JsonElement person, JsonElement fields)
    {
        if (person.TryGetProperty("marriages", out JsonElement marriages) && marriages.ValueKind == JsonValueKind.Array && marriages.GetArrayLength() > 0)
        {
            int index = 0;
            foreach (JsonElement marriage in marriages.EnumerateArray())
            {
                string spouse = GetString(marriage, "spouse");
                string date = GetString(marriage, "date");
                string place = GetString(marriage, "place");
                var children = new List<string>();
                if (marriage.TryGetProperty("children", out JsonElement childArray) && childArray.ValueKind == JsonValueKind.Array)
                    foreach (JsonElement child in childArray.EnumerateArray()) AddChildName(children, GetElementString(child));
                if (marriage.TryGetProperty("child_profiles", out JsonElement childProfiles) && childProfiles.ValueKind == JsonValueKind.Array)
                    foreach (JsonElement child in childProfiles.EnumerateArray())
                        AddChildName(children, child.ValueKind == JsonValueKind.Object ? GetString(child, "name") : GetElementString(child));
                AddMarriageTab(string.IsNullOrWhiteSpace(spouse) ? $"Marriage {++index}" : spouse, spouse, (date, place), children);
            }
        }
        else
        {
            string spouseNames = GetField(fields, "name of spouse", "Spouse");
            string date = GetField(fields, "date of marriage", "Date of marriage");
            string place = GetField(fields, "place of marriage", "Place of marriage");
            string childrenValue = GetField(fields, "name of child", "Children");
            string[] children = childrenValue.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            string[] spouses = spouseNames.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (spouses.Length == 0) AddMarriageTab("Family", null, (date, place), children);
            else foreach (string spouse in spouses) AddMarriageTab(spouse, spouse, (date, place), children);
        }
    }

    private static void AddChildName(List<string> names, string name)
    {
        if (!string.IsNullOrWhiteSpace(name) && !names.Contains(name.Trim(), StringComparer.OrdinalIgnoreCase)) names.Add(name.Trim());
    }

    private void AddMarriageTab(string tabName, string? spouse, (string Date, string Place)? datePlace, IReadOnlyList<string> children)
    {
        var page = new TabPage(tabName.Length > 28 ? tabName[..28] : tabName) { Padding = new Padding(8) };
        var contents = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
        if (!string.IsNullOrWhiteSpace(spouse)) AddFamilyNode(contents, spouse, "Spouse", true, spouse);
        if (datePlace.HasValue)
        {
            string dateText = string.IsNullOrWhiteSpace(datePlace.Value.Date) ? "Marriage date not specified" : "Marriage: " + datePlace.Value.Date;
            if (!string.IsNullOrWhiteSpace(datePlace.Value.Place)) dateText += " · " + datePlace.Value.Place;
            contents.Controls.Add(new Label { AutoSize = true, Text = dateText, Padding = new Padding(4, 6, 4, 6) });
        }
        var childrenPanel = new FlowLayoutPanel { AutoSize = true, MaximumSize = new Size(800, 0), FlowDirection = FlowDirection.LeftToRight, WrapContents = true };
        if (children.Count == 0) childrenPanel.Controls.Add(new Label { AutoSize = true, Text = "No children listed in this marriage profile." });
        else foreach (string child in children) AddFamilyNode(childrenPanel, child, "Child", true, child);
        var childGroup = new GroupBox { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Text = "Children", Padding = new Padding(8) };
        childGroup.Controls.Add(childrenPanel);
        contents.Controls.Add(childGroup);
        page.Controls.Add(contents);
        _graphMarriageTabs!.TabPages.Add(page);
    }

    private void AddFamilyNode(FlowLayoutPanel parent, string name, string relationship, bool link, string? personName)
    {
        var node = new Panel { AutoSize = true, MinimumSize = new Size(175, 54), MaximumSize = new Size(330, 100), Margin = new Padding(6), Padding = new Padding(8), BorderStyle = BorderStyle.FixedSingle, BackColor = Color.White };
        var layout = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, RowCount = 2, Dock = DockStyle.Fill };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        if (link && personName != null)
        {
            var nameLink = new LinkLabel { AutoSize = true, Text = name, Font = new Font("Segoe UI", 10F, FontStyle.Bold), LinkColor = Color.FromArgb(37, 91, 158), MaximumSize = new Size(290, 0) };
            nameLink.Click += (_, _) => NavigateToRelative(personName);
            layout.Controls.Add(nameLink, 0, 0);
        }
        else layout.Controls.Add(new Label { AutoSize = true, Text = name, Font = new Font("Segoe UI", 10F, FontStyle.Bold), MaximumSize = new Size(290, 0) }, 0, 0);
        if (!string.IsNullOrWhiteSpace(relationship)) layout.Controls.Add(new Label { AutoSize = true, Text = relationship, ForeColor = Color.DimGray, Font = new Font("Segoe UI", 8F) }, 0, 1);
        node.Controls.Add(layout);
        parent.Controls.Add(node);
    }

    private void NavigateToRelative(string name)
    {
        ResearchPerson[] matches = _people.Where(person => person.MatchesName(name)).DistinctBy(person => person.Key).ToArray();
        if (matches.Length != 1)
        {
            UpdateStatus(matches.Length == 0 ? $"{name} is linked in the source but is not in the people catalog." : $"More than one catalog person matches {name}; select them from the people list.");
            return;
        }
        _peopleSearch!.Clear();
        _selectedPerson = matches[0];
        RefreshPeopleList();
        _peopleList!.SelectedItem = matches[0];
        SchedulePersistence();
    }

    private void OpenGraphSource(object? sender, EventArgs e)
    {
        if (_graphSourceLabel?.Tag is not string source || !Uri.TryCreate(source, UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)) return;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            UpdateStatus("Could not open source profile: " + ex.Message);
        }
    }

    private void RefreshGraphNotes()
    {
        if (_graphNotesList == null || _graphNoteEditor == null) return;
        _graphNotesList.BeginUpdate();
        _graphNotesList.Items.Clear();
        if (_selectedPerson == null)
        {
            _graphNotesList.EndUpdate();
            return;
        }
        IEnumerable<SavedNote> personNotes = _state.Notes.Where(note =>
            note.PersonKeys.Contains(_selectedPerson.Key, StringComparer.Ordinal) &&
            (_graphProfileRecord == null
                ? note.RecordFileNames.Count == 0
                : note.RecordFileNames.Contains(_graphProfileRecord.FileName, StringComparer.Ordinal)));
        foreach (SavedNote note in personNotes.OrderByDescending(note => note.UpdatedAt))
        {
            string firstLine = note.Text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "(empty note)";
            _graphNotesList.Items.Add(new NoteListItem(note.Id, firstLine.Length > 80 ? firstLine[..80] + "…" : firstLine));
        }
        _graphNotesList.EndUpdate();
        string contextKey = _graphContextKey ?? "person:" + _selectedPerson.Key;
        string? noteId = _state.GraphSelectedNoteIds.TryGetValue(contextKey, out string? selectedNote) ? selectedNote : null;
        int selectedIndex = -1;
        if (noteId != null)
            for (int i = 0; i < _graphNotesList.Items.Count; i++)
                if (((NoteListItem)_graphNotesList.Items[i]!).Id == noteId) { selectedIndex = i; break; }
        if (selectedIndex < 0 && _graphNotesList.Items.Count > 0) selectedIndex = 0;
        if (selectedIndex >= 0)
        {
            _graphNotesList.SelectedIndex = selectedIndex;
            LoadGraphNote();
        }
        else
        {
            _graphActiveNoteId = null;
            _updatingGraphNoteEditor = true;
            _graphNoteEditor.Text = _state.GraphDraftNotes.TryGetValue(contextKey, out string? draft) ? draft : "";
            _updatingGraphNoteEditor = false;
        }
    }

    private void LoadGraphNote()
    {
        if (_selectedPerson == null || _graphNotesList?.SelectedItem is not NoteListItem item) return;
        SavedNote? note = _state.Notes.FirstOrDefault(candidate => candidate.Id == item.Id);
        if (note == null) return;
        _graphActiveNoteId = note.Id;
        _state.GraphSelectedNoteIds[_graphContextKey ?? "person:" + _selectedPerson.Key] = note.Id;
        _updatingGraphNoteEditor = true;
        _graphNoteEditor!.Text = note.Text;
        _updatingGraphNoteEditor = false;
        SchedulePersistence();
    }

    private void GraphNoteEditorChanged()
    {
        if (_updatingGraphNoteEditor || _selectedPerson == null || _graphNoteEditor == null) return;
        string contextKey = _graphContextKey ?? "person:" + _selectedPerson.Key;
        if (_graphActiveNoteId == null)
        {
            _state.GraphDraftNotes[contextKey] = _graphNoteEditor.Text;
        }
        else
        {
            SavedNote? note = _state.Notes.FirstOrDefault(candidate => candidate.Id == _graphActiveNoteId);
            if (note != null)
            {
                note.Text = _graphNoteEditor.Text;
                note.UpdatedAt = DateTimeOffset.Now;
            }
        }
        SchedulePersistence();
        RefreshNotesList();
    }

    private void StartNewGraphNote()
    {
        if (_selectedPerson == null)
        {
            ShowMessage("Select a person before writing a graphical-profile note.", "Winter-graphical");
            return;
        }
        string contextKey = _graphContextKey ?? "person:" + _selectedPerson.Key;
        _graphActiveNoteId = null;
        _state.GraphSelectedNoteIds.Remove(contextKey);
        _state.GraphDraftNotes[contextKey] = "";
        _graphNotesList!.ClearSelected();
        _updatingGraphNoteEditor = true;
        _graphNoteEditor!.Clear();
        _updatingGraphNoteEditor = false;
        _graphNoteEditor.Focus();
        SchedulePersistence();
    }

    private void SaveGraphNote()
    {
        if (_selectedPerson == null)
        {
            ShowMessage("Select a person before saving a graphical-profile note.", "Winter-graphical");
            return;
        }
        if (string.IsNullOrWhiteSpace(_graphNoteEditor!.Text))
        {
            ShowMessage("Enter some note text before saving.", "Winter-graphical");
            return;
        }
        SavedNote? note = _graphActiveNoteId == null ? null : _state.Notes.FirstOrDefault(candidate => candidate.Id == _graphActiveNoteId);
        if (note == null)
        {
            note = new SavedNote();
            _state.Notes.Add(note);
            _graphActiveNoteId = note.Id;
        }
        note.Text = _graphNoteEditor.Text;
        note.UpdatedAt = DateTimeOffset.Now;
        if (!note.PersonKeys.Contains(_selectedPerson.Key, StringComparer.Ordinal)) note.PersonKeys.Add(_selectedPerson.Key);
        if (_graphProfileRecord != null && !note.RecordFileNames.Contains(_graphProfileRecord.FileName, StringComparer.Ordinal))
            note.RecordFileNames.Add(_graphProfileRecord.FileName);
        string contextKey = _graphContextKey ?? "person:" + _selectedPerson.Key;
        _state.GraphSelectedNoteIds[contextKey] = note.Id;
        _state.GraphDraftNotes.Remove(contextKey);
        SaveImmediately($"Saved graphical note for {_selectedPerson}.");
        RefreshGraphNotes();
        RefreshNotesList();
    }

    private void SaveGraphDraftForCurrentPerson()
    {
        if (_graphDisplayedPersonKey == null || _graphContextKey == null || _graphNoteEditor == null || _updatingGraphNoteEditor) return;
        if (_graphActiveNoteId == null) _state.GraphDraftNotes[_graphContextKey] = _graphNoteEditor.Text;
    }

    private Control BuildDataView()
    {
        var tabs = new TabControl { Dock = DockStyle.Fill };
        var stateTab = new TabPage("State JSON");
        var stateLayout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 2 };
        stateLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42F));
        stateLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        var stateHeader = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight };
        stateHeader.Controls.Add(new Label { AutoSize = true, Padding = new Padding(0, 9, 0, 0), Text = "Saved Winter research state · read-only" });
        var refreshState = new Button { Text = "Refresh", Width = 100, Height = 32 };
        refreshState.Click += (_, _) => RefreshStateViewer();
        stateHeader.Controls.Add(refreshState);
        _stateViewer = CreateJsonViewer();
        stateLayout.Controls.Add(stateHeader, 0, 0);
        stateLayout.Controls.Add(_stateViewer, 0, 1);
        stateTab.Controls.Add(stateLayout);

        var snapshotTab = new TabPage("Complete Winter data");
        var snapshotLayout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 2 };
        snapshotLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42F));
        snapshotLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        var snapshotHeader = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight };
        snapshotHeader.Controls.Add(new Label { AutoSize = true, Padding = new Padding(0, 9, 0, 0), Text = "Full catalog, notes, links, and tracker JSON records · generated on request" });
        var buildSnapshot = new Button { Text = "Build full snapshot", Width = 150, Height = 32 };
        buildSnapshot.Click += async (_, _) => await BuildFullSnapshotAsync(buildSnapshot);
        snapshotHeader.Controls.Add(buildSnapshot);
        _snapshotViewer = CreateJsonViewer();
        snapshotLayout.Controls.Add(snapshotHeader, 0, 0);
        snapshotLayout.Controls.Add(_snapshotViewer, 0, 1);
        snapshotTab.Controls.Add(snapshotLayout);
        tabs.TabPages.Add(stateTab);
        tabs.TabPages.Add(snapshotTab);
        tabs.SelectedIndexChanged += (_, _) =>
        {
            if (tabs.SelectedTab == stateTab) RefreshStateViewer();
        };
        return tabs;
    }

    private static TextBox CreateJsonViewer() => new()
    {
        Dock = DockStyle.Fill,
        Multiline = true,
        ReadOnly = true,
        ScrollBars = ScrollBars.Both,
        WordWrap = false,
        Font = new Font("Consolas", 9F),
        BackColor = Color.White
    };

    private void LoadData()
    {
        try
        {
            _trackerDirectory = FindTrackerDirectory();
            string root = Directory.GetParent(_trackerDirectory)!.FullName;
            _notesPath = Path.Combine(root, "winter-notes.json");
            _statePath = Path.Combine(root, "winter-tab-state.json");
            LoadRegistry();
            LoadPersistentState();
            LoadManualPeople();
            LoadRecords();
            AutoAttachObviousRecords();
            RestoreUiState();
            PersistStateAndNotes();
            UpdateStatus($"Loaded {_people.Count} people and {_records.Count} tracker records. State: {_statePath}");
        }
        catch (Exception ex)
        {
            UpdateStatus("Winter research could not load: " + ex.Message);
            MessageBox.Show(_owner, ex.Message, "Winter research load error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static string FindTrackerDirectory()
    {
        string[] starts = { AppContext.BaseDirectory, Environment.CurrentDirectory };
        foreach (string start in starts)
        {
            DirectoryInfo? directory = new(Path.GetFullPath(start));
            while (directory != null)
            {
                string candidate = Path.Combine(directory.FullName, "GenealogyRecordTracker");
                if (File.Exists(Path.Combine(candidate, "tg_registry.json"))) return candidate;
                directory = directory.Parent;
            }
        }
        string userCandidate = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "source", "repos", "Pedigree", "GenealogyRecordTracker");
        if (File.Exists(Path.Combine(userCandidate, "tg_registry.json"))) return userCandidate;
        throw new DirectoryNotFoundException("Could not find GenealogyRecordTracker\\tg_registry.json. Place the tracker folder next to the application repository or under your source\\repos\\Pedigree folder.");
    }

    private void LoadRegistry()
    {
        string path = Path.Combine(_trackerDirectory!, "tg_registry.json");
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
        if (!document.RootElement.TryGetProperty("records", out JsonElement records) || records.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("tg_registry.json does not contain a records array.");
        foreach (JsonElement record in records.EnumerateArray())
        {
            string name = GetString(record, "Name");
            if (string.IsNullOrWhiteSpace(name)) continue;
            string tg = GetString(record, "TG");
            string details = record.TryGetProperty("original", out JsonElement original) ? GetString(original, "details") : "";
            string personNumber = record.TryGetProperty("original", out original) ? GetString(original, "person_no") : "";
            string key = string.IsNullOrWhiteSpace(tg) ? "registry:" + personNumber : "tg:" + tg.ToUpperInvariant();
            _people.Add(new ResearchPerson(key, name, tg, details, JsonSerializer.Serialize(record, JsonOptions), ReadAliases(record)));
        }
    }

    private static IReadOnlyList<string> ReadAliases(JsonElement record)
    {
        var aliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (record.TryGetProperty("aliases", out JsonElement aliasArray) && aliasArray.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement alias in aliasArray.EnumerateArray())
            {
                if (alias.ValueKind == JsonValueKind.String) AddAlias(alias.GetString());
                else if (alias.ValueKind == JsonValueKind.Object)
                    foreach (string property in new[] { "name", "display_name", "alias" })
                        if (alias.TryGetProperty(property, out JsonElement value)) AddAlias(GetElementString(value));
            }
        }
        if (record.TryGetProperty("identifiers", out JsonElement identifiers) && identifiers.ValueKind == JsonValueKind.Array)
            foreach (JsonElement identifier in identifiers.EnumerateArray())
                if (identifier.ValueKind == JsonValueKind.Object && identifier.TryGetProperty("display_name", out JsonElement value)) AddAlias(GetElementString(value));
        return aliases.ToArray();

        void AddAlias(string? value)
        {
            if (!string.IsNullOrWhiteSpace(value)) aliases.Add(value.Trim());
        }
    }

    private void LoadPersistentState()
    {
        if (File.Exists(_statePath!))
        {
            _state = JsonSerializer.Deserialize<WinterState>(File.ReadAllText(_statePath!), JsonOptions)
                ?? throw new InvalidDataException("winter-tab-state.json is empty or invalid.");
        }
        else if (File.Exists(_notesPath!))
        {
            NotesMirror legacy = JsonSerializer.Deserialize<NotesMirror>(File.ReadAllText(_notesPath!), JsonOptions)
                ?? throw new InvalidDataException("winter-notes.json is empty or invalid.");
            _state.Schema = legacy.Schema;
            _state.People = legacy.People;
            _state.Notes = legacy.Notes;
        }
        if (_state.Schema != 1 || _state.People == null || _state.Notes == null || _state.RecordLinks == null)
            throw new InvalidDataException("winter-tab-state.json has an unsupported or invalid format.");
        _state.SuppressedAutoLinks ??= new List<RecordPersonLink>();
        _state.GraphDraftNotes ??= new Dictionary<string, string>(StringComparer.Ordinal);
        _state.GraphSelectedNoteIds ??= new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (SavedPerson person in _state.People)
            if (string.IsNullOrWhiteSpace(person.Key) || string.IsNullOrWhiteSpace(person.Name))
                throw new InvalidDataException("Winter state contains a person without a name or key.");
        foreach (SavedNote note in _state.Notes)
        {
            if (note.PersonKeys == null) throw new InvalidDataException("Winter state contains a note with an invalid person attachment list.");
            note.RecordFileNames ??= new List<string>();
        }
    }

    private void LoadManualPeople()
    {
        foreach (SavedPerson person in _state.People)
        {
            if (!string.IsNullOrWhiteSpace(person.Tg) && _people.Any(existing => existing.Tg.Equals(person.Tg, StringComparison.OrdinalIgnoreCase))) continue;
            if (_people.Any(existing => existing.Key == person.Key)) continue;
            _people.Add(new ResearchPerson(person.Key, person.Name, person.Tg, person.Details, "Added in Winter research", Array.Empty<string>()));
        }
    }

    private void LoadRecords()
    {
        foreach (string path in Directory.GetFiles(_trackerDirectory!, "event-*.json").OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            string json = File.ReadAllText(path);
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            string kind = GetString(root, "kind");
            string id = GetString(root, "id");
            string name = root.TryGetProperty("person", out JsonElement person) && person.ValueKind == JsonValueKind.Object ? GetString(person, "name") : "";
            string title = string.IsNullOrWhiteSpace(name) ? $"{kind} · {id}" : $"{kind} · {name}";
            _records.Add(new ResearchRecord(Path.GetFileName(path), title, json));
        }
    }

    private void AutoAttachObviousRecords()
    {
        foreach (ResearchRecord record in _records)
        {
            ResearchPerson? match = FindCertainPerson(record, out string reason);
            if (match != null && !IsAutoLinkSuppressed(record.FileName, match.Key)) AddRecordLink(record, match, reason, 7, true);
        }
    }

    private ResearchPerson? FindCertainPerson(ResearchRecord record, out string reason)
    {
        reason = "";
        using JsonDocument document = JsonDocument.Parse(record.Json);
        JsonElement root = document.RootElement;
        JsonElement personData = default;
        bool hasPersonObject = root.TryGetProperty("person", out personData) && personData.ValueKind == JsonValueKind.Object;
        string tg = hasPersonObject ? GetString(personData, "TG") : "";
        if (string.IsNullOrWhiteSpace(tg)) tg = hasPersonObject ? GetString(personData, "tg") : "";
        if (!string.IsNullOrWhiteSpace(tg))
        {
            ResearchPerson[] matches = _people.Where(person => person.Tg.Equals(tg, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length == 1)
            {
                reason = "Exact TG identifier in the record's person profile.";
                return matches[0];
            }
        }
        string name = hasPersonObject ? GetString(personData, "name") : "";
        if (string.IsNullOrWhiteSpace(name)) return null;
        ResearchPerson[] nameMatches = _people.Where(person => person.MatchesName(name)).DistinctBy(person => person.Key).ToArray();
        if (nameMatches.Length != 1) return null;
        reason = "Exact source profile name; unique catalog match.";
        return nameMatches[0];
    }

    private static string GetString(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out JsonElement value) || value.ValueKind == JsonValueKind.Null) return "";
        return GetElementString(value);
    }

    private static string GetElementString(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.ToString();

    private void RestoreUiState()
    {
        _loadingState = true;
        _peopleSearch!.Text = _state.PeopleSearch ?? "";
        _recordSearch!.Text = _state.RecordSearch ?? "";
        _filterRecordsCheckBox!.Checked = _state.FilterRecordsToSelectedPerson;
        _selectedPerson = _state.SelectedPersonKey == null ? null : FindPerson(_state.SelectedPersonKey);
        RefreshPeopleList();
        if (_selectedPerson != null) _peopleList!.SelectedItem = _peopleList.Items.Cast<ResearchPerson>().FirstOrDefault(person => person.Key == _selectedPerson.Key);
        RefreshNotesList();
        _activeNoteId = _state.SelectedNoteId;
        if (_activeNoteId != null)
        {
            for (int i = 0; i < _notesList!.Items.Count; i++)
                if (((NoteListItem)_notesList.Items[i]!).Id == _activeNoteId) { _notesList.SelectedIndex = i; break; }
        }
        if (_activeNoteId == null)
        {
            _updatingNoteEditor = true;
            _noteEditor!.Text = _state.DraftNoteText;
            _updatingNoteEditor = false;
        }
        RefreshRecordsList();
        _loadingState = false;
        RefreshMatchIndicator();
    }

    private void RefreshPeopleList()
    {
        if (_peopleList == null) return;
        string search = _peopleSearch?.Text.Trim() ?? "";
        _peopleList.BeginUpdate();
        _peopleList.Items.Clear();
        foreach (ResearchPerson person in _people.OrderBy(person => person.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            if (search.Length > 0 && !person.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase) && !person.Tg.Contains(search, StringComparison.OrdinalIgnoreCase) && !person.Aliases.Any(alias => alias.Contains(search, StringComparison.CurrentCultureIgnoreCase))) continue;
            _peopleList.Items.Add(person);
        }
        if (_selectedPerson != null)
            for (int i = 0; i < _peopleList.Items.Count; i++)
                if (((ResearchPerson)_peopleList.Items[i]!).Key == _selectedPerson.Key) { _peopleList.SelectedIndex = i; break; }
        _peopleList.EndUpdate();
    }

    private void SelectPerson()
    {
        if (_peopleList?.SelectedItem is not ResearchPerson person) return;
        _selectedPerson = person;
        _state.SelectedPersonKey = person.Key;
        _selectedPersonLabel!.Text = person.ToString();
        _personDetails!.Text = string.IsNullOrWhiteSpace(person.Details) ? person.Profile : person.Details + Environment.NewLine + Environment.NewLine + person.Profile;
        UpdateRecordActions();
        RefreshNotesList();
        RefreshRecordsList();
        RefreshMatchIndicator();
        RefreshGraphicalView();
        SchedulePersistence();
    }

    private void RefreshNotesList()
    {
        if (_notesList == null) return;
        string? selectedId = _activeNoteId ?? _state.SelectedNoteId;
        _notesList.BeginUpdate();
        _notesList.Items.Clear();
        foreach (SavedNote note in _state.Notes.OrderByDescending(note => note.UpdatedAt))
        {
            string attached = string.Join(", ", note.PersonKeys.Select(FindPerson).Where(person => person != null).Select(person => person!.Name));
            string firstLine = note.Text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "(empty note)";
            string summary = firstLine.Length > 64 ? firstLine[..64] + "…" : firstLine;
            _notesList.Items.Add(new NoteListItem(note.Id, $"{summary}  [{(attached.Length == 0 ? "unattached" : attached)}]"));
        }
        if (selectedId != null)
            for (int i = 0; i < _notesList.Items.Count; i++)
                if (((NoteListItem)_notesList.Items[i]!).Id == selectedId) { _notesList.SelectedIndex = i; break; }
        _notesList.EndUpdate();
    }

    private ResearchPerson? FindPerson(string key) => _people.FirstOrDefault(person => person.Key == key);

    private void LoadSelectedNote()
    {
        if (_notesList?.SelectedItem is not NoteListItem item) return;
        SavedNote? note = _state.Notes.FirstOrDefault(candidate => candidate.Id == item.Id);
        if (note == null) return;
        _activeNoteId = note.Id;
        _state.SelectedNoteId = note.Id;
        _updatingNoteEditor = true;
        _noteEditor!.Text = note.Text;
        _updatingNoteEditor = false;
        UpdateStatus($"Selected note · created {note.CreatedAt.LocalDateTime:g} · updated {note.UpdatedAt.LocalDateTime:g}");
        SchedulePersistence();
    }

    private void NoteEditorChanged()
    {
        if (_updatingNoteEditor || _noteEditor == null) return;
        _state.DraftNoteText = _noteEditor.Text;
        _state.DraftNotePersonKey = _selectedPerson?.Key;
        if (_activeNoteId != null)
        {
            SavedNote? note = _state.Notes.FirstOrDefault(candidate => candidate.Id == _activeNoteId);
            if (note != null)
            {
                note.Text = _noteEditor.Text;
                note.UpdatedAt = DateTimeOffset.Now;
            }
        }
        UpdateStatus("Winter research changes will be saved automatically.");
        SchedulePersistence();
        RefreshNotesList();
    }

    private void StartNewNote()
    {
        if (_selectedPerson == null)
        {
            ShowMessage("Select a person before creating a note.", "Winter research");
            return;
        }
        _activeNoteId = null;
        _state.SelectedNoteId = null;
        _state.DraftNotePersonKey = _selectedPerson.Key;
        _notesList!.ClearSelected();
        _updatingNoteEditor = true;
        _noteEditor!.Text = _state.DraftNoteText;
        _updatingNoteEditor = false;
        UpdateStatus("New note draft for " + _selectedPerson + " is saved automatically.");
        SchedulePersistence();
        _noteEditor.Focus();
    }

    private void SaveCurrentNote()
    {
        if (_selectedPerson == null)
        {
            ShowMessage("Select a person before saving a note.", "Winter research");
            return;
        }
        if (string.IsNullOrWhiteSpace(_noteEditor!.Text))
        {
            ShowMessage("Enter some note text before saving.", "Winter research");
            return;
        }
        SavedNote? note = _activeNoteId == null ? null : _state.Notes.FirstOrDefault(candidate => candidate.Id == _activeNoteId);
        if (note == null)
        {
            note = new SavedNote();
            _state.Notes.Add(note);
            _activeNoteId = note.Id;
        }
        note.Text = _noteEditor.Text;
        note.UpdatedAt = DateTimeOffset.Now;
        if (!note.PersonKeys.Contains(_selectedPerson.Key, StringComparer.Ordinal)) note.PersonKeys.Add(_selectedPerson.Key);
        _state.SelectedNoteId = note.Id;
        _state.DraftNoteText = "";
        _state.DraftNotePersonKey = null;
        SaveImmediately("Saved note for " + _selectedPerson + ".");
        RefreshNotesList();
    }

    private void AttachSelectedNote()
    {
        if (_selectedPerson == null || _activeNoteId == null)
        {
            ShowMessage("Select a person and a saved note to attach.", "Winter research");
            return;
        }
        SavedNote? note = _state.Notes.FirstOrDefault(candidate => candidate.Id == _activeNoteId);
        if (note == null)
        {
            ShowMessage("The selected note has not been saved yet.", "Winter research");
            return;
        }
        if (!note.PersonKeys.Contains(_selectedPerson.Key, StringComparer.Ordinal)) note.PersonKeys.Add(_selectedPerson.Key);
        note.UpdatedAt = DateTimeOffset.Now;
        SaveImmediately("Attached selected note to " + _selectedPerson + ".");
        RefreshNotesList();
    }

    private void AddPerson()
    {
        using var dialog = new Form
        {
            Text = "Add research person",
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MinimizeBox = false,
            MaximizeBox = false,
            ClientSize = new Size(420, 170)
        };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 2, RowCount = 3 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 105F));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38F));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38F));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        var nameBox = new TextBox { Dock = DockStyle.Fill, PlaceholderText = "Required" };
        var tgBox = new TextBox { Dock = DockStyle.Fill, PlaceholderText = "Optional, e.g. TG123456" };
        layout.Controls.Add(new Label { Text = "Person name", TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill }, 0, 0);
        layout.Controls.Add(nameBox, 1, 0);
        layout.Controls.Add(new Label { Text = "TG identifier", TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill }, 0, 1);
        layout.Controls.Add(tgBox, 1, 1);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        var add = new Button { Text = "Add", DialogResult = DialogResult.OK, Width = 90 };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Width = 90 };
        buttons.Controls.Add(add);
        buttons.Controls.Add(cancel);
        layout.Controls.Add(buttons, 0, 2);
        layout.SetColumnSpan(buttons, 2);
        dialog.Controls.Add(layout);
        dialog.AcceptButton = add;
        dialog.CancelButton = cancel;
        add.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(nameBox.Text))
            {
                ShowMessage("Enter a name for the person.", "Add research person");
                dialog.DialogResult = DialogResult.None;
                return;
            }
            if (!string.IsNullOrWhiteSpace(tgBox.Text) && !Regex.IsMatch(tgBox.Text.Trim(), "^TG[0-9]+$", RegexOptions.IgnoreCase))
            {
                ShowMessage("A TG identifier must look like TG123456, or leave it blank.", "Add research person");
                dialog.DialogResult = DialogResult.None;
            }
        };
        if (dialog.ShowDialog(_owner) != DialogResult.OK) return;
        string tg = tgBox.Text.Trim().ToUpperInvariant();
        ResearchPerson? existing = !string.IsNullOrWhiteSpace(tg) ? _people.FirstOrDefault(person => person.Tg.Equals(tg, StringComparison.OrdinalIgnoreCase)) : null;
        if (existing != null)
        {
            _peopleSearch!.Clear();
            _selectedPerson = existing;
            RefreshPeopleList();
            _peopleList!.SelectedItem = existing;
            UpdateStatus("That TG already exists in the catalog; selected " + existing);
            return;
        }
        string key = string.IsNullOrWhiteSpace(tg) ? "manual:" + Guid.NewGuid().ToString("N") : "tg:" + tg;
        var savedPerson = new SavedPerson { Key = key, Name = nameBox.Text.Trim(), Tg = tg, Details = "" };
        _state.People.Add(savedPerson);
        var person = new ResearchPerson(key, savedPerson.Name, tg, "", "Added in Winter research", Array.Empty<string>());
        _people.Add(person);
        _peopleSearch!.Clear();
        _selectedPerson = person;
        RefreshPeopleList();
        _peopleList!.SelectedItem = person;
        SaveImmediately("Added " + person + " to the research catalog.");
    }

    private void RefreshRecordsList()
    {
        if (_recordsList == null) return;
        string search = _recordSearch?.Text.Trim() ?? "";
        bool filterToPerson = _filterRecordsCheckBox?.Checked == true && _selectedPerson != null;
        string? selectedFile = _state.SelectedRecordFileName;
        _refreshingRecords = true;
        _recordsList.BeginUpdate();
        _recordsList.Items.Clear();
        foreach (ResearchRecord record in _records)
        {
            if (filterToPerson && !record.Json.Contains(_selectedPerson!.Name, StringComparison.OrdinalIgnoreCase) &&
                (string.IsNullOrWhiteSpace(_selectedPerson.Tg) || !record.Json.Contains(_selectedPerson.Tg, StringComparison.OrdinalIgnoreCase))) continue;
            if (search.Length > 0 && !record.Title.Contains(search, StringComparison.OrdinalIgnoreCase) && !record.FileName.Contains(search, StringComparison.OrdinalIgnoreCase) && !record.Json.Contains(search, StringComparison.OrdinalIgnoreCase)) continue;
            string links = string.Join(", ", _state.RecordLinks.Where(link => link.RecordFileName == record.FileName).Select(link => FindPerson(link.PersonKey)?.Name).Where(name => !string.IsNullOrWhiteSpace(name)));
            string label = links.Length == 0 ? record.Title : record.Title + "  [linked: " + links + "]";
            _recordsList.Items.Add(new RecordListItem(record, label));
        }
        _recordsList.EndUpdate();
        int selectedIndex = -1;
        for (int i = 0; i < _recordsList.Items.Count; i++)
            if (((RecordListItem)_recordsList.Items[i]!).Record.FileName == selectedFile) { selectedIndex = i; break; }
        if (selectedIndex < 0 && _recordsList.Items.Count > 0) selectedIndex = 0;
        if (selectedIndex >= 0) _recordsList.SelectedIndex = selectedIndex;
        _refreshingRecords = false;
        if (selectedIndex >= 0) ShowSelectedRecord(false);
        else
        {
            _state.SelectedRecordFileName = null;
            _recordViewer!.Clear();
            _recordPositionLabel!.Text = "No matching records";
            RefreshMatchIndicator();
            if (!_loadingState) UpdateStatus(filterToPerson ? "No tracker records directly reference the selected person's name or TG." : "No tracker records match the search.");
        }
        UpdateRecordActions();
    }

    private void ShowSelectedRecord(bool attemptAutomaticLink)
    {
        if (_recordsList?.SelectedItem is not RecordListItem item) return;
        ResearchRecord record = item.Record;
        _state.SelectedRecordFileName = record.FileName;
        _recordViewer!.Text = record.Json;
        _recordPositionLabel!.Text = $"{_recordsList.SelectedIndex + 1} of {_recordsList.Items.Count} · {record.FileName}";
        if (attemptAutomaticLink && !_loadingState && TryAutoLink(record)) RefreshRecordsList();
        UpdateRecordActions();
        RefreshMatchIndicator();
        RefreshGraphicalView();
        SchedulePersistence();
    }

    private void AutoAssignSelectedRecord()
    {
        if (_recordsList?.SelectedItem is not RecordListItem item)
        {
            ShowMessage("Select a JSON record to auto-assign.", "AI auto-assign");
            return;
        }
        ResearchPerson? person = FindCertainPerson(item.Record, out string reason);
        if (person == null)
        {
            UpdateStatus("No unique exact TG or source-profile name match was found. No link was created; select a person and use Attach selected JSON for a manual link.");
            return;
        }
        RemoveSuppressedAutoLink(item.Record.FileName, person.Key);
        AddRecordLink(item.Record, person, reason, 7, true);
        _selectedPerson = person;
        _state.SelectedPersonKey = person.Key;
        _peopleSearch!.Clear();
        RefreshPeopleList();
        _peopleList!.SelectedItem = person;
        RefreshRecordsList();
        RefreshGraphicalView();
        SaveImmediately($"Auto-assigned {item.Record.FileName} to {person} using an exact, unique match.");
    }

    private bool TryAutoLink(ResearchRecord record)
    {
        ResearchPerson? person = FindCertainPerson(record, out string reason);
        if (person == null || IsAutoLinkSuppressed(record.FileName, person.Key) ||
            _state.RecordLinks.Any(link => link.RecordFileName == record.FileName && link.PersonKey == person.Key)) return false;
        AddRecordLink(record, person, reason, 7, true);
        UpdateStatus($"Automatically linked {record.FileName} to {person}: {reason}");
        SchedulePersistence();
        return true;
    }

    private void AttachSelectedRecordToPerson()
    {
        if (_selectedPerson == null || _recordsList?.SelectedItem is not RecordListItem item)
        {
            ShowMessage("Select a person and a JSON record before attaching.", "Winter research");
            return;
        }
        if (_state.RecordLinks.Any(link => link.RecordFileName == item.Record.FileName && link.PersonKey == _selectedPerson.Key))
        {
            UpdateStatus("That JSON record is already linked to " + _selectedPerson);
            return;
        }
        RemoveSuppressedAutoLink(item.Record.FileName, _selectedPerson.Key);
        AddRecordLink(item.Record, _selectedPerson, "Manually attached by the user.", GetMatchLevel(_selectedPerson, item.Record), false);
        RefreshRecordsList();
        RefreshGraphicalView();
        UpdateRecordActions();
        SaveImmediately($"Manually attached {item.Record.FileName} to {_selectedPerson}.");
    }

    private void DetachSelectedRecordFromPerson()
    {
        if (_selectedPerson == null || _recordsList?.SelectedItem is not RecordListItem item)
        {
            ShowMessage("Select a person and a JSON record before detaching.", "Winter research");
            return;
        }
        int removed = _state.RecordLinks.RemoveAll(link =>
            link.RecordFileName == item.Record.FileName && link.PersonKey == _selectedPerson.Key);
        if (removed == 0)
        {
            UpdateStatus("The selected JSON record is not attached to " + _selectedPerson + ".");
            return;
        }
        AddSuppressedAutoLink(item.Record.FileName, _selectedPerson.Key);
        RefreshRecordsList();
        RefreshGraphicalView();
        UpdateRecordActions();
        SaveImmediately($"Detached {item.Record.FileName} from {_selectedPerson}.");
    }

    private void UpdateRecordActions()
    {
        ResearchPerson? person = _selectedPerson;
        RecordListItem? selectedItem = _recordsList?.SelectedItem as RecordListItem;
        bool isLinked = person != null && selectedItem != null && _state.RecordLinks.Any(link =>
            link.RecordFileName == selectedItem.Record.FileName && link.PersonKey == person.Key);
        if (_recordActionPersonLabel != null)
            _recordActionPersonLabel.Text = person == null ? "Target: select a person" : "Target: " + person;
        if (_attachRecordButton != null) _attachRecordButton.Enabled = person != null && selectedItem != null && !isLinked;
        if (_detachRecordButton != null) _detachRecordButton.Enabled = person != null && selectedItem != null && isLinked;
    }

    private void AddRecordLink(ResearchRecord record, ResearchPerson person, string reason, int matchLevel, bool autoAssigned)
    {
        if (_state.RecordLinks.Any(link => link.RecordFileName == record.FileName && link.PersonKey == person.Key)) return;
        _state.RecordLinks.Add(new RecordPersonLink
        {
            RecordFileName = record.FileName,
            PersonKey = person.Key,
            Reason = reason,
            MatchLevel = matchLevel,
            AutoAssigned = autoAssigned,
            LinkedAt = DateTimeOffset.Now
        });
    }

    private bool IsAutoLinkSuppressed(string fileName, string personKey) =>
        _state.SuppressedAutoLinks.Any(link => link.RecordFileName == fileName && link.PersonKey == personKey);

    private void AddSuppressedAutoLink(string fileName, string personKey)
    {
        if (!IsAutoLinkSuppressed(fileName, personKey))
            _state.SuppressedAutoLinks.Add(new RecordPersonLink { RecordFileName = fileName, PersonKey = personKey, Reason = "Detached by user." });
    }

    private void RemoveSuppressedAutoLink(string fileName, string personKey) =>
        _state.SuppressedAutoLinks.RemoveAll(link => link.RecordFileName == fileName && link.PersonKey == personKey);

    private void RefreshMatchIndicator()
    {
        ResearchRecord? record = (_recordsList?.SelectedItem as RecordListItem)?.Record;
        int score = GetMatchLevel(_selectedPerson, record);
        for (int i = 0; i < _matchLights.Count; i++)
            _matchLights[i].BackColor = i < score ? MatchColors[i] : Color.FromArgb(225, 228, 233);
        if (_matchScoreLabel != null) _matchScoreLabel.Text = $"Match: {score}/7";
        PulseLastMatchLight(score);
    }

    private int GetMatchLevel(ResearchPerson? person, ResearchRecord? record)
    {
        if (person == null || record == null) return 0;
        using JsonDocument document = JsonDocument.Parse(record.Json);
        JsonElement root = document.RootElement;
        if (root.TryGetProperty("person", out JsonElement personData) && personData.ValueKind == JsonValueKind.Object)
        {
            string tg = GetString(personData, "TG");
            if (string.IsNullOrWhiteSpace(tg)) tg = GetString(personData, "tg");
            if (!string.IsNullOrWhiteSpace(tg) && tg.Equals(person.Tg, StringComparison.OrdinalIgnoreCase)) return 7;
            string rootName = GetString(personData, "name");
            if (!string.IsNullOrWhiteSpace(rootName) && person.MatchesName(rootName)) return 7;
        }
        if (ContainsExactCandidateName(root, person)) return 6;
        if (!string.IsNullOrWhiteSpace(person.Tg) && record.Json.Contains(person.Tg, StringComparison.OrdinalIgnoreCase)) return 4;
        if (record.Json.Contains(person.Name, StringComparison.OrdinalIgnoreCase)) return 5;
        string[] tokens = person.Name.Split(new[] { ' ', '\'', '"', '-', ',' }, StringSplitOptions.RemoveEmptyEntries)
            .Where(token => token.Length > 1).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        int tokenMatches = tokens.Count(token => record.Json.Contains(token, StringComparison.OrdinalIgnoreCase));
        if (tokenMatches >= 2) return 4;
        if (tokenMatches == 1) return 2;
        string birthYear = Regex.Match(person.Details, "(?<!\\d)(?:1[0-8]\\d{2})(?!\\d)").Value;
        if (!string.IsNullOrEmpty(birthYear) && record.Json.Contains(birthYear, StringComparison.Ordinal)) return 1;
        return 0;
    }

    private static bool ContainsExactCandidateName(JsonElement root, ResearchPerson person)
    {
        if (!root.TryGetProperty("result", out JsonElement result) || !result.TryGetProperty("candidate_details", out JsonElement candidates) || candidates.ValueKind != JsonValueKind.Array) return false;
        foreach (JsonElement candidate in candidates.EnumerateArray())
        {
            if (candidate.ValueKind == JsonValueKind.Object && person.MatchesName(GetString(candidate, "name"))) return true;
        }
        return false;
    }

    private void PulseControls()
    {
        Color[] pulseColors = { Color.FromArgb(65, 165, 83), Color.FromArgb(232, 153, 44), Color.FromArgb(202, 56, 49) };
        if (_autoAssignButton != null) _autoAssignButton.BackColor = pulseColors[_pulseStep % pulseColors.Length];
        _pulseStep++;
        int score = GetMatchLevel(_selectedPerson, (_recordsList?.SelectedItem as RecordListItem)?.Record);
        PulseLastMatchLight(score);
    }

    private void PulseLastMatchLight(int score)
    {
        if (_matchLights.Count < 7 || score < 7) return;
        _matchLights[6].BackColor = _pulseStep % 2 == 0 ? MatchColors[6] : Color.FromArgb(255, 190, 185);
    }

    private void MoveRecord(int delta)
    {
        if (_recordsList == null || _recordsList.Items.Count == 0) return;
        int nextIndex = Math.Clamp(_recordsList.SelectedIndex + delta, 0, _recordsList.Items.Count - 1);
        _recordsList.SelectedIndex = nextIndex;
    }

    private void SchedulePersistence()
    {
        if (_loadingState || _statePath == null) return;
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void SavePendingChanges()
    {
        _saveTimer.Stop();
        try
        {
            PersistStateAndNotes();
            RefreshStateViewerIfVisible();
            UpdateStatus("Winter tab state saved.");
        }
        catch (Exception ex)
        {
            UpdateStatus("Could not save Winter tab state: " + ex.Message);
            MessageBox.Show(_owner, ex.Message, "Winter research save error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void SaveImmediately(string successMessage)
    {
        try
        {
            _saveTimer.Stop();
            PersistStateAndNotes();
            RefreshStateViewerIfVisible();
            UpdateStatus(successMessage + " Saved to " + _statePath);
        }
        catch (Exception ex)
        {
            UpdateStatus("Could not save Winter research: " + ex.Message);
            MessageBox.Show(_owner, ex.Message, "Winter research save error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void PersistStateAndNotes()
    {
        if (_statePath == null || _notesPath == null) throw new InvalidOperationException("Winter research storage locations have not been initialized.");
        WriteAtomically(_statePath, JsonSerializer.Serialize(_state, JsonOptions));
        var mirror = new NotesMirror { Schema = _state.Schema, People = _state.People, Notes = _state.Notes };
        WriteAtomically(_notesPath, JsonSerializer.Serialize(mirror, JsonOptions));
    }

    private static void WriteAtomically(string path, string content)
    {
        string temporaryPath = path + ".tmp";
        try
        {
            File.WriteAllText(temporaryPath, content);
            File.Move(temporaryPath, path, true);
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }

    private void RefreshStateViewerIfVisible()
    {
        if (_stateViewer?.IsHandleCreated == true && _stateViewer.Visible) RefreshStateViewer();
    }

    private void RefreshStateViewer()
    {
        if (_stateViewer == null || _statePath == null) return;
        try
        {
            _stateViewer.Text = File.Exists(_statePath) ? File.ReadAllText(_statePath) : "Winter tab state has not been saved yet.";
        }
        catch (Exception ex)
        {
            _stateViewer.Text = "Unable to read winter-tab-state.json: " + ex.Message;
        }
    }

    private async Task BuildFullSnapshotAsync(Button buildButton)
    {
        if (_snapshotViewer == null || _statePath == null) return;
        buildButton.Enabled = false;
        _snapshotViewer.Text = "Building complete Winter research snapshot...";
        try
        {
            _saveTimer.Stop();
            PersistStateAndNotes();
            string stateJson = JsonSerializer.Serialize(_state, JsonOptions);
            string peopleJson = JsonSerializer.Serialize(_people.Select(person => new
            {
                person.Key,
                person.Name,
                person.Tg,
                person.Details,
                profileJson = person.Profile
            }).ToArray(), JsonOptions);
            (string FileName, string Title, string Json)[] records = _records.Select(record => (record.FileName, record.Title, record.Json)).ToArray();
            string snapshot = await Task.Run(() => BuildSnapshotJson(stateJson, peopleJson, records));
            _snapshotViewer.Text = snapshot;
            UpdateStatus($"Complete Winter snapshot built ({snapshot.Length:N0} characters).");
        }
        catch (Exception ex)
        {
            _snapshotViewer.Text = "Unable to build Winter snapshot: " + ex.Message;
            UpdateStatus("Could not build Winter snapshot: " + ex.Message);
        }
        finally
        {
            buildButton.Enabled = true;
        }
    }

    private static string BuildSnapshotJson(string stateJson, string peopleJson, IReadOnlyList<(string FileName, string Title, string Json)> records)
    {
        var output = new StringBuilder();
        output.Append("{\"winterTabState\":").Append(stateJson);
        output.Append(",\"people\":").Append(peopleJson);
        output.Append(",\"trackerRecords\":[");
        for (int i = 0; i < records.Count; i++)
        {
            if (i > 0) output.Append(',');
            output.Append("{\"fileName\":").Append(JsonSerializer.Serialize(records[i].FileName));
            output.Append(",\"title\":").Append(JsonSerializer.Serialize(records[i].Title));
            output.Append(",\"content\":").Append(records[i].Json).Append('}');
        }
        return output.Append("]}").ToString();
    }

    private void UpdateStatus(string message)
    {
        if (_statusLabel != null) _statusLabel.Text = message;
    }

    private void ShowMessage(string message, string title) => MessageBox.Show(_owner, message, title, MessageBoxButtons.OK, MessageBoxIcon.Information);
}
