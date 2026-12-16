using Axphi.Core.IO;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Editing;
using Axphi.Presentation.Input;
using Axphi.Presentation.Inspector;
using Axphi.Presentation.LineEditor;
using Axphi.Presentation.Services;
using Axphi.Presentation.ViewModels;
using CommunityToolkit.Mvvm.Input;

namespace Axphi.Presentation.Tests;

[TestClass]
public sealed class KeybindingsTests
{
    private string _dir = null!;

    [TestInitialize]
    public void Init()
    {
        _dir = Path.Combine(Path.GetTempPath(), "axphi-keybindings-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); }
        catch (IOException) { }
    }

    private string OverridesPath => Path.Combine(_dir, "keybindings.json");

    private static readonly RelayCommand Noop = new(() => { });

    private CommandRegistry CreateRegistry()
    {
        var r = new CommandRegistry(OverridesPath);
        r.Register("edit.undo", "撤销", Noop, "Ctrl+Z");
        r.Register("edit.redo", "重做", Noop, "Ctrl+Shift+Z");
        r.Register("edit.delete", "删除", Noop, "Delete", "X");
        r.Register("playback.toggle", "播放/暂停", Noop, "Space");
        r.Register("view.clearCache", "清除帧缓存", Noop);
        r.Register("custom.thing", "自定义", Noop);
        return r;
    }

    private static string[] Gestures(KeybindingsViewModel vm, string id) => vm.Find(id)!.CurrentGestures().ToArray();

    // ---------------- GestureText ----------------

    [TestMethod]
    [DataRow("Ctrl+Shift+Z", "Ctrl+Shift+Z")]
    [DataRow("shift+control+z", "Ctrl+Shift+z")]
    [DataRow("Alt+Ctrl+K", "Ctrl+Alt+K")]
    [DataRow("Win+A", "Meta+A")]
    [DataRow(" Space ", "Space")]
    [DataRow("Ctrl++", "Ctrl++")]
    [DataRow("", "")]
    [DataRow("Ctrl+", "")]
    [DataRow("Hyper+A", "")]
    public void GestureText_Normalize(string input, string expected) =>
        Assert.AreEqual(expected, GestureText.Normalize(input));

    [TestMethod]
    public void GestureText_AreEqual_IgnoresOrderAndCase()
    {
        Assert.IsTrue(GestureText.AreEqual("Shift+Ctrl+Z", "ctrl+shift+z"));
        Assert.IsFalse(GestureText.AreEqual("Ctrl+Z", "Ctrl+Shift+Z"));
    }

    // ---------------- CommandRegistry ----------------

    [TestMethod]
    public void Registry_FindConflicts_ReportsSharedGestures()
    {
        var r = CreateRegistry();
        Assert.IsEmpty(r.FindConflicts());
        r.SetGestures("edit.redo", ["Ctrl+Y", "ctrl+z"]);
        var conflicts = r.FindConflicts();
        Assert.HasCount(1, conflicts);
        Assert.AreEqual("Ctrl+z", conflicts[0].Gesture, ignoreCase: true);
        CollectionAssert.AreEquivalent(new[] { "edit.undo", "edit.redo" }, conflicts[0].Commands.Select(c => c.Id).ToArray());
    }

    [TestMethod]
    public void Registry_ResetAll_RestoresDefaultsAndPersists()
    {
        var r = CreateRegistry();
        r.SetGestures("edit.undo", ["Ctrl+U"]);
        r.SetGestures("playback.toggle", []);
        int changed = 0;
        r.Changed += (_, _) => changed++;

        r.ResetAll();

        Assert.AreEqual(1, changed);
        CollectionAssert.AreEqual(new[] { "Ctrl+Z" }, r.Find("edit.undo")!.Gestures.ToArray());
        CollectionAssert.AreEqual(new[] { "Space" }, r.Find("playback.toggle")!.Gestures.ToArray());
        var reloaded = CreateRegistry();
        CollectionAssert.AreEqual(new[] { "Ctrl+Z" }, reloaded.Find("edit.undo")!.Gestures.ToArray());
    }

    [TestMethod]
    public void Registry_ResetGestures_RestoresOneCommand()
    {
        var r = CreateRegistry();
        r.SetGestures("edit.undo", ["Ctrl+U"]);
        r.SetGestures("edit.redo", ["Ctrl+R"]);
        r.ResetGestures("edit.undo");
        CollectionAssert.AreEqual(new[] { "Ctrl+Z" }, r.Find("edit.undo")!.Gestures.ToArray());
        CollectionAssert.AreEqual(new[] { "Ctrl+R" }, r.Find("edit.redo")!.Gestures.ToArray());
    }

    [TestMethod]
    public void Registry_BatchSetGestures_SavesOnceAndRaisesChangedOnce()
    {
        var r = CreateRegistry();
        int changed = 0;
        r.Changed += (_, _) => changed++;
        r.SetGestures(new Dictionary<string, IReadOnlyList<string>>
        {
            ["edit.undo"] = ["Ctrl+U"],
            ["edit.redo"] = ["Ctrl+R"],
            ["no.such"] = ["F1"],
        });
        Assert.AreEqual(1, changed);
        var reloaded = CreateRegistry();
        CollectionAssert.AreEqual(new[] { "Ctrl+U" }, reloaded.Find("edit.undo")!.Gestures.ToArray());
        CollectionAssert.AreEqual(new[] { "Ctrl+R" }, reloaded.Find("edit.redo")!.Gestures.ToArray());
    }

    // ---------------- KeybindingsViewModel ----------------

    [TestMethod]
    public void Groups_FollowIdPrefixes_InKnownOrder()
    {
        var vm = new KeybindingsViewModel(CreateRegistry());
        CollectionAssert.AreEqual(new[] { "编辑", "播放", "视图", "custom" }, vm.Groups.Select(g => g.Name).ToArray());
        CollectionAssert.AreEqual(new[] { "撤销", "重做", "删除" }, vm.Groups[0].Items.Select(i => i.DisplayName).ToArray());
        CollectionAssert.AreEqual(new[] { "Delete", "X" }, Gestures(vm, "edit.delete"));
    }

    [TestMethod]
    public void Search_MatchesNameIdAndGesture()
    {
        var vm = new KeybindingsViewModel(CreateRegistry());
        vm.SearchText = "重做";
        CollectionAssert.AreEqual(new[] { "edit.redo" }, vm.Groups.SelectMany(g => g.Items).Select(i => i.Id).ToArray());

        vm.SearchText = "shift+ctrl+z"; // 修饰键顺序不同也能搜到
        CollectionAssert.AreEqual(new[] { "edit.redo" }, vm.Groups.SelectMany(g => g.Items).Select(i => i.Id).ToArray());

        vm.SearchText = "space";
        CollectionAssert.AreEqual(new[] { "playback.toggle" }, vm.Groups.SelectMany(g => g.Items).Select(i => i.Id).ToArray());

        vm.SearchText = "clearCache";
        CollectionAssert.AreEqual(new[] { "view.clearCache" }, vm.Groups.SelectMany(g => g.Items).Select(i => i.Id).ToArray());

        vm.SearchText = "";
        Assert.HasCount(6, vm.Groups.SelectMany(g => g.Items));
    }

    [TestMethod]
    public void AddGesture_RecordsIntoNewSlot()
    {
        var vm = new KeybindingsViewModel(CreateRegistry());
        var item = vm.Find("view.clearCache")!;
        item.AddGestureCommand.Execute(null);
        Assert.IsTrue(vm.IsRecording);
        Assert.AreEqual("按下快捷键…", item.Slots[0].DisplayText);

        vm.CommitRecording("shift+ctrl+F5");

        Assert.IsFalse(vm.IsRecording);
        CollectionAssert.AreEqual(new[] { "Ctrl+Shift+F5" }, Gestures(vm, "view.clearCache"));
        Assert.IsTrue(item.IsModified);
    }

    [TestMethod]
    public void Record_ReplacesExistingGesture()
    {
        var vm = new KeybindingsViewModel(CreateRegistry());
        var item = vm.Find("edit.delete")!;
        item.Slots[1].RecordCommand.Execute(null);
        vm.CommitRecording("Backspace");
        CollectionAssert.AreEqual(new[] { "Delete", "Backspace" }, Gestures(vm, "edit.delete"));
    }

    [TestMethod]
    public void CancelRecording_KeepsOldGesture_AndDropsNewEmptySlot()
    {
        var vm = new KeybindingsViewModel(CreateRegistry());
        var item = vm.Find("edit.delete")!;
        item.Slots[0].RecordCommand.Execute(null);
        vm.CancelRecording();
        CollectionAssert.AreEqual(new[] { "Delete", "X" }, Gestures(vm, "edit.delete"));

        item.AddGestureCommand.Execute(null);
        vm.CancelRecording();
        Assert.HasCount(2, item.Slots);
    }

    [TestMethod]
    public void ClearRecording_RemovesGesture()
    {
        var vm = new KeybindingsViewModel(CreateRegistry());
        var item = vm.Find("edit.delete")!;
        item.Slots[1].RecordCommand.Execute(null);
        vm.ClearRecording();
        CollectionAssert.AreEqual(new[] { "Delete" }, Gestures(vm, "edit.delete"));
        Assert.IsTrue(item.IsModified);
    }

    [TestMethod]
    public void RemoveCommand_RemovesSlot()
    {
        var vm = new KeybindingsViewModel(CreateRegistry());
        var item = vm.Find("edit.delete")!;
        item.Slots[0].RemoveCommand.Execute(null);
        CollectionAssert.AreEqual(new[] { "X" }, Gestures(vm, "edit.delete"));
    }

    [TestMethod]
    public void Recording_DuplicateWithinSameCommand_IsDropped()
    {
        var vm = new KeybindingsViewModel(CreateRegistry());
        var item = vm.Find("edit.delete")!;
        item.AddGestureCommand.Execute(null);
        vm.CommitRecording("x");
        CollectionAssert.AreEqual(new[] { "Delete", "X" }, Gestures(vm, "edit.delete"));
    }

    [TestMethod]
    public void StartingAnotherRecording_CancelsThePreviousOne()
    {
        var vm = new KeybindingsViewModel(CreateRegistry());
        var undo = vm.Find("edit.undo")!;
        var cache = vm.Find("view.clearCache")!;
        cache.AddGestureCommand.Execute(null);
        undo.Slots[0].RecordCommand.Execute(null);
        Assert.IsEmpty(cache.Slots);
        Assert.AreSame(undo.Slots[0], vm.RecordingSlot);
        Assert.IsTrue(undo.Slots[0].IsRecording);
    }

    [TestMethod]
    public void Conflict_IsDetected_AndCanBeRemovedFromOthers()
    {
        var vm = new KeybindingsViewModel(CreateRegistry());
        Assert.AreEqual(0, vm.ConflictCount);
        var redo = vm.Find("edit.redo")!;
        redo.AddGestureCommand.Execute(null);
        vm.CommitRecording("Ctrl+Z");

        Assert.AreEqual(1, vm.ConflictCount);
        Assert.IsTrue(vm.HasConflicts);
        var slot = redo.Slots.Single(s => s.Text == "Ctrl+Z");
        Assert.IsTrue(slot.HasConflict);
        CollectionAssert.AreEqual(new[] { "edit.undo" }, slot.ConflictsWith.Select(i => i.Id).ToArray());
        StringAssert.Contains(slot.ConflictText, "撤销");
        Assert.IsTrue(vm.Find("edit.undo")!.Slots[0].HasConflict);

        slot.RemoveFromOthersCommand.Execute(null);

        Assert.AreEqual(0, vm.ConflictCount);
        Assert.IsFalse(slot.HasConflict);
        Assert.IsEmpty(vm.Find("edit.undo")!.Slots);
    }

    [TestMethod]
    public void Reset_OneCommand_AndAll()
    {
        var vm = new KeybindingsViewModel(CreateRegistry());
        var undo = vm.Find("edit.undo")!;
        var del = vm.Find("edit.delete")!;
        undo.Slots[0].RemoveCommand.Execute(null);
        del.Slots[0].RemoveCommand.Execute(null);
        Assert.IsTrue(undo.IsModified);

        undo.ResetCommand.Execute(null);
        CollectionAssert.AreEqual(new[] { "Ctrl+Z" }, Gestures(vm, "edit.undo"));
        Assert.IsFalse(undo.IsModified);
        Assert.IsTrue(del.IsModified);

        vm.ResetAllCommand.Execute(null);
        CollectionAssert.AreEqual(new[] { "Delete", "X" }, Gestures(vm, "edit.delete"));
        Assert.IsFalse(vm.Items.Any(i => i.IsModified));
    }

    [TestMethod]
    public void ResetAll_RestoresDefaultsOverridenInRegistry()
    {
        var r = CreateRegistry();
        r.SetGestures("edit.undo", ["Ctrl+U"]);
        var vm = new KeybindingsViewModel(r);
        Assert.IsTrue(vm.Find("edit.undo")!.IsModified);
        vm.ResetAllCommand.Execute(null);
        vm.Apply();
        CollectionAssert.AreEqual(new[] { "Ctrl+Z" }, r.Find("edit.undo")!.Gestures.ToArray());
        Assert.AreEqual("{}", File.ReadAllText(OverridesPath).Trim());
    }

    [TestMethod]
    public void EditsAreDraft_UntilApply()
    {
        var r = CreateRegistry();
        var vm = new KeybindingsViewModel(r);
        vm.Find("edit.undo")!.Slots[0].RecordCommand.Execute(null);
        vm.CommitRecording("Ctrl+U");

        // 取消 = 不调用 Apply: 注册表和配置文件都不变
        CollectionAssert.AreEqual(new[] { "Ctrl+Z" }, r.Find("edit.undo")!.Gestures.ToArray());
        Assert.IsFalse(File.Exists(OverridesPath));
        var again = new KeybindingsViewModel(r);
        CollectionAssert.AreEqual(new[] { "Ctrl+Z" }, Gestures(again, "edit.undo"));
    }

    [TestMethod]
    public void Apply_WritesChangedCommandsAndPersists()
    {
        var r = CreateRegistry();
        int changed = 0;
        r.Changed += (_, _) => changed++;
        var vm = new KeybindingsViewModel(r);
        vm.Find("edit.undo")!.Slots[0].RecordCommand.Execute(null);
        vm.CommitRecording("Ctrl+U");
        vm.Find("playback.toggle")!.Slots[0].RemoveCommand.Execute(null);
        vm.Find("custom.thing")!.AddGestureCommand.Execute(null);
        vm.CommitRecording("Alt+F1");

        vm.Apply();

        Assert.AreEqual(1, changed);
        CollectionAssert.AreEqual(new[] { "Ctrl+U" }, r.Find("edit.undo")!.Gestures.ToArray());
        Assert.IsEmpty(r.Find("playback.toggle")!.Gestures);

        var reloaded = CreateRegistry();
        CollectionAssert.AreEqual(new[] { "Ctrl+U" }, reloaded.Find("edit.undo")!.Gestures.ToArray());
        Assert.IsEmpty(reloaded.Find("playback.toggle")!.Gestures);
        CollectionAssert.AreEqual(new[] { "Alt+F1" }, reloaded.Find("custom.thing")!.Gestures.ToArray());
        CollectionAssert.AreEqual(new[] { "Ctrl+Shift+Z" }, reloaded.Find("edit.redo")!.Gestures.ToArray());
    }

    [TestMethod]
    public void Apply_WithoutChanges_DoesNothing()
    {
        var r = CreateRegistry();
        int changed = 0;
        r.Changed += (_, _) => changed++;
        new KeybindingsViewModel(r).Apply();
        Assert.AreEqual(0, changed);
        Assert.IsFalse(File.Exists(OverridesPath));
    }

    [TestMethod]
    public void Apply_BackToDefault_RemovesOverride()
    {
        var r = CreateRegistry();
        r.SetGestures("edit.undo", ["Ctrl+U"]);
        var vm = new KeybindingsViewModel(r);
        vm.Find("edit.undo")!.Slots[0].RecordCommand.Execute(null);
        vm.CommitRecording("Ctrl+Z");
        vm.Apply();
        Assert.AreEqual("{}", File.ReadAllText(OverridesPath).Trim());
    }

    // ---------------- 主窗口注册的命令 ----------------

    private sealed class NullDialogs : IDialogService
    {
        public Task<string?> PickProjectToOpenAsync() => Task.FromResult<string?>(null);
        public Task<string?> PickProjectSavePathAsync(string suggestedName) => Task.FromResult<string?>(null);
        public string? OfficialChartPath { get; set; }
        public Task<string?> PickOfficialChartSavePathAsync(string suggestedName) => Task.FromResult(OfficialChartPath);
        public List<(string Title, string Message)> Errors { get; } = [];
        public Task<string?> PickAudioAsync() => Task.FromResult<string?>(null);
        public Task<string?> PickImageAsync() => Task.FromResult<string?>(null);
        public Task<string?> PickImportFileAsync(string title, string typeName, IReadOnlyList<string> patterns) => Task.FromResult(ImportPath);
        public Task<string?> PickExportPathAsync(string title, string suggestedName, string typeName, IReadOnlyList<string> patterns) => Task.FromResult(ExportPath);
        public string? ImportPath { get; set; }
        public string? ExportPath { get; set; }
        public Task<UnsavedChangesChoice> AskSaveChangesAsync(string documentName) => Task.FromResult(UnsavedChangesChoice.Cancel);
        public Task ShowErrorAsync(string title, string message)
        {
            Errors.Add((title, message));
            return Task.CompletedTask;
        }

        public bool KeybindingsResult { get; set; }
        public Func<KeybindingsViewModel, Task>? OnKeybindings { get; set; }

        public async Task<bool> ShowKeybindingsAsync(KeybindingsViewModel viewModel)
        {
            if (OnKeybindings is not null) await OnKeybindings(viewModel);
            return KeybindingsResult;
        }

        public int SettingsShown { get; private set; }

        /// <summary>"分析父子关系"对话框: 返回 true 表示点了应用 (没设置时相当于取消)。</summary>
        public Func<NullParentAnalysisViewModel, bool>? OnNullParents { get; set; }
        public NullParentAnalysisViewModel? LastNullParents { get; private set; }

        public Task<bool> ShowNullParentAnalysisAsync(NullParentAnalysisViewModel viewModel)
        {
            LastNullParents = viewModel;
            return Task.FromResult(OnNullParents?.Invoke(viewModel) ?? false);
        }

        public Task ShowSettingsAsync(SettingsViewModel viewModel)
        {
            SettingsShown++;
            return Task.CompletedTask;
        }

        public List<string> ProgressTitles { get; } = [];
        public List<ImportProgress> ProgressReports { get; } = [];
        public bool CancelProgress { get; set; }

        public IProgressDialog ShowProgress(string title)
        {
            ProgressTitles.Add(title);
            return new FakeProgress(this);
        }

        private sealed class FakeProgress(NullDialogs owner) : IProgressDialog
        {
            private readonly CancellationTokenSource _cts = new();
            public CancellationToken CancellationToken
            {
                get
                {
                    if (owner.CancelProgress) _cts.Cancel();
                    return _cts.Token;
                }
            }
            public void Report(ImportProgress value)
            {
                lock (owner.ProgressReports) owner.ProgressReports.Add(value);
            }
            public void Dispose() => _cts.Dispose();
        }
    }

    private sealed class NullLauncher : IInstanceLauncher
    {
        public void LaunchNewInstance(string? projectPath = null) { }
    }

    private MainWindowViewModel CreateMainWindow(NullDialogs dialogs)
    {
        var s = new DocumentSession();
        var preview = Fakes.CreatePreview(s);
        var t = preview.Timeline;
        var notes = t.Notes;
        var editor = new LineEditorViewModel(s, t.Playhead, t, notes, preview);
        return new MainWindowViewModel(s, dialogs, new NullLauncher(), new CommandRegistry(OverridesPath),
            new ProjectInfoViewModel(s), t, preview, editor, new NoteInspectorViewModel(s, t, notes),
            new ClipboardController(s, t, notes, editor, new FakeClipboard()),
            new Axphi.Presentation.Easings.EasingPanelViewModel(s, t, new FakeClipboard(),
                new Axphi.Presentation.Easings.EasingFavoritesStore(Path.Combine(Path.GetTempPath(), $"axphi-fav-{Guid.NewGuid():N}.json"))));
    }

    [TestMethod]
    public void MainWindow_DefaultGestures_HaveNoConflicts()
    {
        var main = CreateMainWindow(new NullDialogs());
        var conflicts = main.Registry.FindConflicts();
        Assert.IsEmpty(conflicts, string.Join("; ", conflicts.Select(c => $"{c.Gesture}: {string.Join(", ", c.Commands.Select(x => x.Id))}")));
        Assert.IsNotNull(main.Registry.Find("edit.keybindings"));
        // 所有默认手势都能规范化 (没有拼写错误的修饰键)
        foreach (var c in main.Registry.Commands)
            foreach (var g in c.DefaultGestures)
                Assert.AreNotEqual("", GestureText.Normalize(g), $"{c.Id}: {g}");
    }

    [TestMethod]
    public async Task MainWindow_ExportOfficial_WritesJson()
    {
        var path = Path.Combine(Path.GetTempPath(), $"axphi-official-{Guid.NewGuid():N}.json");
        var dialogs = new NullDialogs { OfficialChartPath = path };
        var main = CreateMainWindow(dialogs);
        main.Session.Chart.Lines[0].AddNote(new Axphi.Core.Model.Note(Axphi.Core.Model.NoteKind.Tap, Axphi.Core.Timing.TimeRef.Beat(4)));
        try
        {
            await main.ExportOfficialCommand.ExecuteAsync(null);
            Assert.IsEmpty(dialogs.Errors, string.Join("; ", dialogs.Errors));
            using var stream = File.OpenRead(path);
            var chart = System.Text.Json.JsonSerializer.Deserialize(stream, Axphi.Core.IO.Official.OfficialJsonContext.Default.OfficialChart)!;
            Assert.AreEqual(3, chart.FormatVersion);
            Assert.HasCount(main.Session.Chart.Lines.Count, chart.JudgeLineList);
            Assert.HasCount(1, chart.JudgeLineList[0].NotesAbove);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public async Task MainWindow_EditKeybindings_AppliesOnOkOnly()
    {
        var dialogs = new NullDialogs
        {
            OnKeybindings = vm =>
            {
                vm.Find("edit.undo")!.Slots[0].RecordCommand.Execute(null);
                vm.CommitRecording("Ctrl+U");
                return Task.CompletedTask;
            },
        };
        var main = CreateMainWindow(dialogs);

        dialogs.KeybindingsResult = false;
        await main.EditKeybindingsCommand.ExecuteAsync(null);
        CollectionAssert.AreEqual(new[] { "Ctrl+Z" }, main.Registry.Find("edit.undo")!.Gestures.ToArray());

        dialogs.KeybindingsResult = true;
        await main.EditKeybindingsCommand.ExecuteAsync(null);
        CollectionAssert.AreEqual(new[] { "Ctrl+U" }, main.Registry.Find("edit.undo")!.Gestures.ToArray());
    }

    [TestMethod]
    public async Task MainWindow_OpenSettings_ShowsDialog_RegisteredWithGesture()
    {
        var dialogs = new NullDialogs();
        var main = CreateMainWindow(dialogs);
        await main.OpenSettingsCommand.ExecuteAsync(null);
        Assert.AreEqual(1, dialogs.SettingsShown);
        var cmd = main.Registry.Find("edit.settings");
        Assert.IsNotNull(cmd);
        CollectionAssert.AreEqual(new[] { "Ctrl+Alt+OemSemicolon" }, cmd.Gestures.ToArray());
        // 设置里的"快捷键设置"打开快捷键对话框
        int shown = 0;
        dialogs.OnKeybindings = _ => { shown++; return Task.CompletedTask; };
        await main.Settings.EditKeybindingsCommand.ExecuteAsync(null);
        Assert.AreEqual(1, shown);
    }

    [TestMethod]
    public async Task MainWindow_AnalyzeParents_AppliesSelectedAsOneUndoStep()
    {
        var dialogs = new NullDialogs();
        var main = CreateMainWindow(dialogs);
        var chart = main.Session.Chart;
        NullParentCharts.AddGroups(chart);
        int lines = chart.Lines.Count;
        Assert.IsNotNull(main.Registry.Find("layer.analyzeParents"));

        // 取消: 不改谱面
        await main.AnalyzeParentsCommand.ExecuteAsync(null);
        CollectionAssert.AreEqual(new[] { "分析父子关系" }, dialogs.ProgressTitles);
        Assert.IsNotNull(dialogs.LastNullParents);
        Assert.HasCount(3, dialogs.LastNullParents.Items);
        Assert.HasCount(lines, chart.Lines);
        Assert.IsFalse(main.Session.History.CanUndo);

        // 应用默认选中的两组: 新建两条空对象线, 一步撤销
        dialogs.OnNullParents = _ => true;
        await main.AnalyzeParentsCommand.ExecuteAsync(null);
        Assert.IsEmpty(dialogs.Errors, string.Join("; ", dialogs.Errors));
        Assert.HasCount(lines + 2, chart.Lines);
        var nulls = chart.Lines.Where(l => l.Name.StartsWith("空对象线 ")).ToList();
        Assert.HasCount(2, nulls);
        Assert.IsTrue(chart.Lines.Where(l => l.Name is "C" or "D").All(l => nulls.Any(n => n.Id == l.ParentId)));
        Assert.AreEqual(1, main.Session.History.UndoCount);
        Assert.AreEqual("分析父子关系", main.Session.History.UndoDescription);

        main.Session.History.Undo();
        Assert.HasCount(lines, chart.Lines);
        Assert.IsTrue(chart.Lines.All(l => l.ParentId is null));
    }

    [TestMethod]
    public void MainWindow_SelectingNotes_SwitchesRightPanelToNoteTab()
    {
        var main = CreateMainWindow(new NullDialogs());
        Assert.AreEqual(MainWindowViewModel.RightPanelTabDisplay, main.RightPanelTab);
        var line = main.Session.Chart.Lines[0];
        var note = new Axphi.Core.Model.Note(Axphi.Core.Model.NoteKind.Tap, Axphi.Core.Timing.TimeRef.Beat(1));
        main.Session.Execute(new Axphi.Core.Editing.AddNotesCommand([(line, note)]));
        main.Timeline.Notes.Set([note]);
        Assert.AreEqual(MainWindowViewModel.RightPanelTabNote, main.RightPanelTab);

        // 取消选中不切换
        main.RightPanelTab = MainWindowViewModel.RightPanelTabDisplay;
        main.Timeline.Notes.Set([]);
        Assert.AreEqual(MainWindowViewModel.RightPanelTabDisplay, main.RightPanelTab);
    }

    [TestMethod]
    public void MainWindow_DisplayOptions_ScrubPlaybackSpeedAndDim()
    {
        var main = CreateMainWindow(new NullDialogs());
        var speed = main.DisplayOptions.PlaybackSpeed;
        Assert.AreEqual("1.00x", speed.DisplayText);
        speed.BeginScrub();
        speed.ScrubTo(0.5);
        speed.EndScrub();
        Assert.AreEqual(1.5, main.Playback.Speed, 1e-9);
        Assert.IsTrue(speed.TryCommitText("10"));
        Assert.AreEqual(4, main.Playback.Speed, 1e-9); // 夹到 4x
        Assert.IsTrue(speed.TryCommitText("0.5x"));
        Assert.AreEqual(0.5, main.Playback.Speed, 1e-9);
        Assert.IsFalse(speed.TryCommitText("abc"));

        var dim = main.DisplayOptions.BackgroundDim;
        double dim0 = main.Preview.BackgroundDim;
        dim.BeginScrub();
        dim.ScrubTo(5);
        dim.CancelScrub();
        Assert.AreEqual(dim0, main.Preview.BackgroundDim, 1e-9);
        Assert.IsTrue(dim.TryCommitText("0.3"));
        Assert.AreEqual(0.3, main.Preview.BackgroundDim, 1e-9);
        Assert.IsFalse(main.Session.History.CanUndo); // 视图设置不进撤销栈
    }

    [TestMethod]
    public async Task MainWindow_ImportOfficial_ShowsProgress_LoadsSiblingAssets_CancelKeepsProject()
    {
        string src = Path.Combine(_dir, "song.json");
        File.WriteAllText(src, """
            {"formatVersion":3,"offset":0,"judgeLineList":[
              {"bpm":120,"notesAbove":[],"notesBelow":[],"speedEvents":[],"judgeLineMoveEvents":[],"judgeLineRotateEvents":[],"judgeLineDisappearEvents":[]},
              {"bpm":120,"notesAbove":[],"notesBelow":[],"speedEvents":[],"judgeLineMoveEvents":[],"judgeLineRotateEvents":[],"judgeLineDisappearEvents":[]}]}
            """);
        File.WriteAllText(Path.Combine(_dir, "song.ogg"), "OggS");
        var dialogs = new NullDialogs { ImportPath = src };
        var main = CreateMainWindow(dialogs);
        await main.ImportOfficialCommand.ExecuteAsync(null);

        Assert.IsEmpty(dialogs.Errors, string.Join("; ", dialogs.Errors));
        CollectionAssert.AreEqual(new[] { "导入官谱" }, dialogs.ProgressTitles);
        lock (dialogs.ProgressReports)
            Assert.IsTrue(dialogs.ProgressReports.Any(r => r.Stage.StartsWith("拟合判定线")));
        Assert.HasCount(2, main.Session.Chart.Lines);
        Assert.AreEqual("song.ogg", main.Session.Project.Audio?.FileName);
        Assert.IsNotNull(main.Registry.Find("file.importOfficial"));

        // 取消: 不报错, 保留当前工程
        main.Session.Save(Path.Combine(_dir, "saved.axp"));
        var before = main.Session.Project;
        dialogs.CancelProgress = true;
        await main.ImportOfficialCommand.ExecuteAsync(null);
        Assert.IsEmpty(dialogs.Errors);
        Assert.AreSame(before, main.Session.Project);
    }

    [TestMethod]
    public async Task MainWindow_ImportRpe_OpensAsUnsavedProject_AndExportWritesPackage()
    {
        string src = Path.Combine(_dir, "my song.json");
        File.WriteAllText(src, """
            {"BPMList":[{"bpm":150,"startTime":[0,0,1]}],"META":{"RPEVersion":160,"name":"Song","offset":0},
             "judgeLineList":[{"Name":"A","father":-1,"eventLayers":[{"moveXEvents":[{"startTime":[0,0,1],"endTime":[2,0,1],"start":0,"end":675,"easingType":4}],
               "alphaEvents":[{"startTime":[0,0,1],"endTime":[1,0,1],"start":255,"end":255}],"speedEvents":[{"startTime":[0,0,1],"endTime":[1,0,1],"start":10,"end":10}]}],
               "notes":[{"type":1,"startTime":[1,0,1],"endTime":[1,0,1],"positionX":0,"above":1,"isFake":0,"speed":1,"size":1,"alpha":255,"yOffset":0,"visibleTime":999999}]},
              {"Name":"B","father":0,"eventLayers":[]}]}
            """);
        var dialogs = new NullDialogs { ImportPath = src };
        var main = CreateMainWindow(dialogs);
        await main.ImportRpeCommand.ExecuteAsync(null);

        var chart = main.Session.Chart;
        Assert.HasCount(2, chart.Lines);
        Assert.AreEqual(150, chart.Tempo.InitialBpm);
        Assert.AreEqual(chart.Lines[0].Id, chart.Lines[1].ParentId);
        Assert.HasCount(1, chart.Lines[0].Notes);
        Assert.IsTrue(main.Session.IsDirty, "导入的谱面还没保存");
        Assert.IsNull(main.Session.FilePath);
        Assert.AreEqual("my song", main.Session.DisplayName);
        Assert.IsNotNull(main.Registry.Find("file.importRpe"));

        string pez = Path.Combine(_dir, "out.pez");
        dialogs.ExportPath = pez;
        await main.ExportRpeCommand.ExecuteAsync(null);
        Assert.IsTrue(File.Exists(pez));
        var back = Axphi.Core.IO.Rpe.RpeChartImporter.ImportFile(pez).Project.Chart;
        Assert.HasCount(2, back.Lines);

        // 坏文件: 提示错误, 保留当前工程
        string bad = Path.Combine(_dir, "bad.json");
        File.WriteAllText(bad, "{not json");
        dialogs.ImportPath = bad;
        main.Session.Save(Path.Combine(_dir, "saved.axp"));
        await main.ImportRpeCommand.ExecuteAsync(null);
        Assert.IsTrue(dialogs.Errors.Any(e => e.Title.StartsWith("无法导入 RPE 谱面")));
        Assert.HasCount(2, main.Session.Chart.Lines);
    }

    [TestMethod]
    public async Task MainWindow_ImportOfficial_OpensAsUnsavedProject_RejectsRpe()
    {
        string src = Path.Combine(_dir, "official.json");
        File.WriteAllText(src, """
            {"formatVersion":3,"offset":0.1,"judgeLineList":[{"bpm":150,"notesAbove":[{"type":1,"time":32,"positionX":1,"holdTime":0,"speed":1,"floorPosition":0.75}],
             "notesBelow":[],"speedEvents":[{"startTime":0,"endTime":1e9,"value":1}],
             "judgeLineMoveEvents":[{"startTime":-999999,"endTime":1e9,"start":0.5,"end":0.5,"start2":0.5,"end2":0.5}],
             "judgeLineRotateEvents":[{"startTime":-999999,"endTime":1e9,"start":0,"end":0}],
             "judgeLineDisappearEvents":[{"startTime":-999999,"endTime":1e9,"start":1,"end":1}]}]}
            """);
        var dialogs = new NullDialogs { ImportPath = src };
        var main = CreateMainWindow(dialogs);
        await main.ImportOfficialCommand.ExecuteAsync(null);

        var chart = main.Session.Chart;
        Assert.HasCount(1, chart.Lines);
        Assert.AreEqual(150, chart.Tempo.InitialBpm);
        Assert.HasCount(1, chart.Lines[0].Notes);
        Assert.AreEqual(-100, main.Session.Metadata.AudioOffsetMs, 1e-9);
        Assert.IsTrue(main.Session.IsDirty, "导入的谱面还没保存");
        Assert.IsNull(main.Session.FilePath);
        Assert.AreEqual("official", main.Session.DisplayName);
        Assert.IsNotNull(main.Registry.Find("file.importOfficial"));

        // RPE 谱面: 提示不是官谱, 保留当前工程
        string rpe = Path.Combine(_dir, "rpe.json");
        File.WriteAllText(rpe, """{"BPMList":[],"META":{"RPEVersion":160},"judgeLineList":[]}""");
        dialogs.ImportPath = rpe;
        main.Session.Save(Path.Combine(_dir, "saved2.axp"));
        await main.ImportOfficialCommand.ExecuteAsync(null);
        Assert.IsTrue(dialogs.Errors.Any(e => e.Title == "无法导入官谱" && e.Message.Contains("RPE")));
        Assert.HasCount(1, main.Session.Chart.Lines);
    }
}
