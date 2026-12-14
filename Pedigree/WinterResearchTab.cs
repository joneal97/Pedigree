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
    private Label? _statusLabel;
    private Label? _recordPositionLabel;
    private Label? _matchScoreLabel;
    private CheckBox? _filterRecordsCheckBox;
    private Button? _autoAssignButton;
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
        public string? SelectedPersonKey { get; set; }
        public string? SelectedRecordFileName { get; set; }
        public string? SelectedNoteId { get; set; }
        public string PeopleSearch { get; set; } = "";
        public string RecordSearch { get; set; } = "";
        public bool FilterRecordsToSelectedPerson { get; set; }
        public string DraftNoteText { get; set; } = "";
        public string? DraftNotePersonKey { get; set; }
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
        tabs.TabPages.Add(researchTab);
        tabs.TabPages.Add(dataTab);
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
        var heading = new Label
        {
            Dock = DockStyle.Fill,
            Font = new Font("Segoe UI", 14F, FontStyle.Bold),
            ForeColor = Color.FromArgb(41, 74, 122),
            Text = "Winter research · browse genealogy records and keep notes linked to people",
            TextAlign = ContentAlignment.MiddleLeft
        };
        var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1 };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 290F));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 480F));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        body.Controls.Add(BuildPeoplePanel(), 0, 0);
        body.Controls.Add(BuildNotesPanel(), 1, 0);
        body.Controls.Add(BuildRecordsPanel(), 2, 0);
        _statusLabel = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        root.Controls.Add(heading, 0, 0);
        root.Controls.Add(body, 0, 1);
        root.Controls.Add(_statusLabel, 0, 2);
        return root;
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
        var notesLabel = new Label { Dock = DockStyle.Fill, Text = "Saved notes (select one to edit or attach)", TextAlign = ContentAlignment.MiddleLeft };
        _notesList = new ListBox { Dock = DockStyle.Fill, Font = new Font("Segoe UI", 9F), IntegralHeight = false };
        _noteEditor = new TextBox { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical, WordWrap = true, PlaceholderText = "Write research notes here..." };
        _notesList.SelectedIndexChanged += (_, _) => LoadSelectedNote();
        _noteEditor.TextChanged += (_, _) => NoteEditorChanged();
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoScroll = true };
        var newNote = new Button { Text = "New note", Width = 90, Height = 34 };
        newNote.Click += (_, _) => StartNewNote();
        var saveNote = new Button { Text = "Save note", Width = 95, Height = 34 };
        saveNote.Click += (_, _) => SaveCurrentNote();
        var attach = new Button { Text = "Attach to person", Width = 130, Height = 34 };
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
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36F));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38F));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 76F));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 180F));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40F));
        var title = new Label { Dock = DockStyle.Fill, Font = new Font("Segoe UI", 11F, FontStyle.Bold), Text = "Tracker content · select a record to read its full JSON", TextAlign = ContentAlignment.MiddleLeft };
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
        _recordsList.SelectedIndexChanged += (_, _) => { if (!_refreshingRecords) ShowSelectedRecord(true); };
        _recordViewer = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Font = new Font("Consolas", 9F), BackColor = Color.White };
        var aiBox = new GroupBox { Dock = DockStyle.Fill, Text = "AI · match signal" };
        var aiLayout = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Padding = new Padding(6, 4, 0, 0), AutoScroll = true };
        _autoAssignButton = new Button { Text = "Auto-assign JSON", Width = 150, Height = 34, FlatStyle = FlatStyle.Flat };
        _autoAssignButton.Click += (_, _) => AutoAssignSelectedRecord();
        var attachRecord = new Button { Text = "Attach to selected person", Width = 180, Height = 34 };
        attachRecord.Click += (_, _) => AttachSelectedRecordToPerson();
        aiLayout.Controls.Add(_autoAssignButton);
        aiLayout.Controls.Add(attachRecord);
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
        var navigation = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight };
        var previous = new Button { Text = "◀ Previous", Width = 110, Height = 32 };
        previous.Click += (_, _) => MoveRecord(-1);
        var next = new Button { Text = "Next ▶", Width = 100, Height = 32 };
        next.Click += (_, _) => MoveRecord(1);
        _recordPositionLabel = new Label { AutoSize = true, Padding = new Padding(12, 8, 0, 0), Text = "No record selected" };
        navigation.Controls.Add(previous);
        navigation.Controls.Add(next);
        navigation.Controls.Add(_recordPositionLabel);
        layout.Controls.Add(title, 0, 0);
        layout.Controls.Add(searchRow, 0, 1);
        layout.Controls.Add(aiBox, 0, 2);
        layout.Controls.Add(_recordsList, 0, 3);
        layout.Controls.Add(_recordViewer, 0, 4);
        layout.Controls.Add(navigation, 0, 5);
        return layout;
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
        foreach (SavedPerson person in _state.People)
            if (string.IsNullOrWhiteSpace(person.Key) || string.IsNullOrWhiteSpace(person.Name))
                throw new InvalidDataException("Winter state contains a person without a name or key.");
        foreach (SavedNote note in _state.Notes)
            if (note.PersonKeys == null) throw new InvalidDataException("Winter state contains a note with an invalid person attachment list.");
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
            if (match != null) AddRecordLink(record, match, reason, 7, true);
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
        RefreshNotesList();
        RefreshRecordsList();
        RefreshMatchIndicator();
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
    }

    private void ShowSelectedRecord(bool attemptAutomaticLink)
    {
        if (_recordsList?.SelectedItem is not RecordListItem item) return;
        ResearchRecord record = item.Record;
        _state.SelectedRecordFileName = record.FileName;
        _recordViewer!.Text = record.Json;
        _recordPositionLabel!.Text = $"{_recordsList.SelectedIndex + 1} of {_recordsList.Items.Count} · {record.FileName}";
        if (attemptAutomaticLink && !_loadingState && TryAutoLink(record)) RefreshRecordsList();
        RefreshMatchIndicator();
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
            UpdateStatus("No unique exact TG or source-profile name match was found. The AI lights only indicate similarity; no link was created.");
            return;
        }
        AddRecordLink(item.Record, person, reason, 7, true);
        _selectedPerson = person;
        _state.SelectedPersonKey = person.Key;
        _peopleSearch!.Clear();
        RefreshPeopleList();
        _peopleList!.SelectedItem = person;
        RefreshRecordsList();
        SaveImmediately($"Auto-assigned {item.Record.FileName} to {person} using an exact, unique match.");
    }

    private bool TryAutoLink(ResearchRecord record)
    {
        ResearchPerson? person = FindCertainPerson(record, out string reason);
        if (person == null || _state.RecordLinks.Any(link => link.RecordFileName == record.FileName && link.PersonKey == person.Key)) return false;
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
        AddRecordLink(item.Record, _selectedPerson, "Manually attached by the user.", GetMatchLevel(_selectedPerson, item.Record), false);
        RefreshRecordsList();
        SaveImmediately($"Manually attached {item.Record.FileName} to {_selectedPerson}.");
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
