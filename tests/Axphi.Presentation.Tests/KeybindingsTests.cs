using Axphi.Core.Audio;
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

    [TestMethod]
    [DataRow("OemComma", ",")]
    [DataRow("OemPeriod", ".")]
    [DataRow("Ctrl+Alt+OemSemicolon", "Ctrl+Alt+;")]
    [DataRow("alt+oemopenbrackets", "Alt+[")]
    [DataRow("Alt+OemCloseBrackets", "Alt+]")]
    [DataRow("Ctrl+D0", "Ctrl+0")]
    [DataRow("Shift+Left", "Shift+←")]
    [DataRow("Right", "→")]
    [DataRow("Ctrl+Shift+Z", "Ctrl+Shift+Z")]
    [DataRow("PageUp", "PageUp")]
    [DataRow("Ctrl++", "Ctrl++")]
    [DataRow("", "")]
    [DataRow("Hyper+A", "Hyper+A")]
    public void GestureText_ToDisplay_ShowsSymbols(string input, string expected) =>
        Assert.AreEqual(expected, GestureText.ToDisplay(input));

    [TestMethod]
    public void Keybindings_ShowSymbols_ButStoreKeyNames()
    {
        var vm = new KeybindingsViewModel(CreateRegistry());
        var item = vm.Find("view.clearCache")!;
        item.AddGestureCommand.Execute(null);
        vm.CommitRecording("Ctrl+OemComma");
        Assert.AreEqual("Ctrl+,", item.Slots[0].DisplayText);
        CollectionAssert.AreEqual(new[] { "Ctrl+OemComma" }, Gestures(vm, "view.clearCache"), "存的仍是按键名");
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

        public List<(string Title, string Message)> Messages { get; } = [];

        public Task ShowMessageAsync(string title, string message)
        {
            Messages.Add((title, message));
            return Task.CompletedTask;
        }

        /// <summary>导入官谱的选项对话框: 返回值 (false 相当于取消)。</summary>
        public bool ImportOptionsResult { get; set; }
        public OfficialImportOptionsViewModel? LastImportOptions { get; private set; }

        public Task<bool> ShowOfficialImportOptionsAsync(OfficialImportOptionsViewModel viewModel)
        {
            LastImportOptions = viewModel;
            return Task.FromResult(ImportOptionsResult);
        }

        public bool BpmAnalysisResult { get; set; }
        public BpmAnalysisViewModel? LastBpmAnalysis { get; private set; }

        public Task<bool> ShowBpmAnalysisAsync(BpmAnalysisViewModel viewModel)
        {
            LastBpmAnalysis = viewModel;
            return Task.FromResult(BpmAnalysisResult);
        }

        public bool KeybindingsResult { get; set; }
        public Func<KeybindingsViewModel, Task>? OnKeybindings { get; set; }

        public async Task<bool> ShowKeybindingsAsync(KeybindingsViewModel viewModel)
        {
            if (OnKeybindings is not null) await OnKeybindings(viewModel);
            return KeybindingsResult;
        }

        public int SettingsShown { get; private set; }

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
        var editor = new LineEditorViewModel(s, t.Playhead, t.Grid, t.Selection, t, notes, preview);
        return new MainWindowViewModel(s, dialogs, new NullLauncher(), new CommandRegistry(OverridesPath),
            new ProjectInfoViewModel(s), t.Selection, t, preview, editor, new NoteInspectorViewModel(s, t.Grid, t, notes),
            new ClipboardController(s, t.Grid, t.Selection, t, notes, editor, new FakeClipboard()),
            new Axphi.Presentation.Easings.EasingPanelViewModel(s, t.Selection,
                new Axphi.Presentation.Easings.EasingFavoritesStore(Path.Combine(Path.GetTempPath(), $"axphi-fav-{Guid.NewGuid():N}.json"))));
    }

    [TestMethod]
    public void MainWindow_DefaultGestures_HaveNoConflicts()
    {
        var main = CreateMainWindow(new NullDialogs());
        var conflicts = main.Registry.FindConflicts();
        Assert.IsEmpty(conflicts, string.Join("; ", conflicts.Select(c => $"{c.Gesture}: {string.Join(", ", c.Commands.Select(x => x.Id))}")));
        Assert.IsNotNull(main.Registry.Find("edit.keybindings"));
        // U: 显示有动画的属性 (同 AE); 单键, 在文本框和表达式编辑器里打字时不响应
        var reveal = main.Registry.Find("view.revealAnimated")!;
        CollectionAssert.AreEqual(new[] { "U" }, reveal.DefaultGestures.ToArray());
        Assert.IsFalse(reveal.WorksInTextInput);
        // 所有默认手势都能规范化 (没有拼写错误的修饰键)
        foreach (var c in main.Registry.Commands)
            foreach (var g in c.DefaultGestures)
                Assert.AreNotEqual("", GestureText.Normalize(g), $"{c.Id}: {g}");
    }

    [TestMethod]
    public void MainWindow_CreateRuler_IsCtrlR_ShownInSettings()
    {
        var main = CreateMainWindow(new NullDialogs());
        var c = main.Registry.Find("ruler.create")!;
        CollectionAssert.AreEqual(new[] { "Ctrl+R" }, c.DefaultGestures.ToArray());
        main.Timeline.Playhead.Ms = 2600;
        c.Command.Execute(null);
        Assert.IsTrue(main.Timeline.IsCreatingRuler);
        c.Command.Execute(null);
        Assert.IsFalse(main.Timeline.IsCreatingRuler);
        Assert.AreEqual("创建尺子", main.Session.History.UndoDescription);
    }

    [TestMethod]
    public void MainWindow_DeleteSelectedRuler_XAndDelete_OnlyWhileARulerIsSelected()
    {
        var main = CreateMainWindow(new NullDialogs());
        var t = main.Timeline;
        var c = main.Registry.Find("ruler.deleteSelected")!;
        Assert.AreEqual("删除选中的尺子", c.DisplayName);
        CollectionAssert.AreEqual(new[] { "Delete", "X" }, c.DefaultGestures.ToArray());
        Assert.AreEqual("尺子", KeybindingsViewModel.CategoryOf(c.Id), "在快捷键设置里的分类");
        t.RulerService.MakeTuplet(1, 2, Axphi.Core.Timing.TupletMode.PerPulse, 3);
        var r = main.Session.Chart.Rulers.Rulers.Last(x => !x.IsRoot);

        // 没选中尺子: X 是平时的删除
        Assert.AreEqual("edit.delete", CommandRegistry.Pick(WithGesture(main.Registry, "X"), inTextInput: false)?.Id);
        t.Selection.SelectRuler(r.Id);
        var picked = CommandRegistry.Pick(WithGesture(main.Registry, "X"), inTextInput: false)!;
        Assert.AreEqual("ruler.deleteSelected", picked.Id);
        picked.Command.Execute(null);
        Assert.IsFalse(main.Session.Chart.Rulers.Contains(r.Id));
        Assert.IsNull(t.Selection.Ruler);
        Assert.AreEqual("edit.delete", CommandRegistry.Pick(WithGesture(main.Registry, "Delete"), inTextInput: false)?.Id);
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

    /// <summary>三条线在第 0~64 T 一起向右平移 (两段不同速度; 官谱 json)。</summary>
    private static string TogetherChartJson()
    {
        static string Line(double y) =>
            "{\"bpm\":120,\"notesAbove\":[],\"notesBelow\":[],\"speedEvents\":[],\"judgeLineRotateEvents\":[],\"judgeLineDisappearEvents\":[]," +
            $"\"judgeLineMoveEvents\":[{{\"startTime\":0,\"endTime\":32,\"start\":0.2,\"end\":0.6,\"start2\":{y},\"end2\":{y}}}," +
            $"{{\"startTime\":32,\"endTime\":64,\"start\":0.6,\"end\":0.8,\"start2\":{y},\"end2\":{y}}}," +
            $"{{\"startTime\":64,\"endTime\":1000000000,\"start\":0.8,\"end\":0.8,\"start2\":{y},\"end2\":{y}}}]}}";
        return "{\"formatVersion\":3,\"offset\":0,\"judgeLineList\":[" + string.Join(",", Line(0.3), Line(0.5), Line(0.7)) + "]}";
    }

    [TestMethod]
    public async Task MainWindow_ImportOfficial_AsksOptions_ThenImportsWithProgressAndShowsResult()
    {
        var dir = Directory.CreateTempSubdirectory("axphi-import-");
        try
        {
            var path = Path.Combine(dir.FullName, "together.json");
            await File.WriteAllTextAsync(path, TogetherChartJson());
            var dialogs = new NullDialogs { ImportPath = path };
            var main = CreateMainWindow(dialogs);
            int linesBefore = main.Session.Chart.Lines.Count;
            Assert.IsNull(main.Registry.Find("layer.analyzeParents"));
            Assert.IsNull(main.Registry.Find("edit.mergeUnitRamps"));

            // 选项对话框里取消: 不导入
            await main.ImportOfficialCommand.ExecuteAsync(null);
            Assert.AreEqual("together.json", dialogs.LastImportOptions?.FileName);
            Assert.IsEmpty(dialogs.ProgressTitles);
            Assert.IsEmpty(dialogs.Messages);
            Assert.HasCount(linesBefore, main.Session.Chart.Lines);

            // 导入: 进度弹窗, 完成后显示结果; 三条线挂到一条空对象线下
            dialogs.ImportOptionsResult = true;
            main.ImportOptions.AnalyzeParents = true;
            main.ImportOptions.MergeUnitRamps = true;
            await main.ImportOfficialCommand.ExecuteAsync(null);
            Assert.IsEmpty(dialogs.Errors, string.Join("; ", dialogs.Errors));
            CollectionAssert.AreEqual(new[] { "导入官谱" }, dialogs.ProgressTitles);
            Assert.HasCount(1, dialogs.Messages);
            Assert.AreEqual("导入成功", dialogs.Messages[0].Title);
            StringAssert.Contains(dialogs.Messages[0].Message, "判定线 3 条 + 空对象线 1 条");
            StringAssert.Contains(dialogs.Messages[0].Message, "父子关系: 1 组 (平移)");
            StringAssert.Contains(dialogs.Messages[0].Message, "1 T 斜坡合并为定格: 0 处");
            var chart = main.Session.Chart;
            Assert.HasCount(4, chart.Lines);
            var nullLine = chart.Lines.Single(l => l.Name == "空对象线 1");
            Assert.IsTrue(chart.Lines.Where(l => l != nullLine).All(l => l.ParentId == nullLine.Id));
            Assert.IsFalse(main.Session.History.CanUndo); // 导入是打开新工程, 不在撤销栈里

            // 不分析父子关系: 没有空对象线, 结果里也不提
            dialogs.Messages.Clear();
            main.ImportOptions.AnalyzeParents = false;
            main.ImportOptions.MergeUnitRamps = false;
            await main.ImportOfficialPathAsync(path, main.ImportOptions.ToOptions()); // 当前工程未保存, 菜单命令会先问是否保存
            Assert.HasCount(3, main.Session.Chart.Lines);
            Assert.DoesNotContain("父子关系", dialogs.Messages[0].Message);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [TestMethod]
    public void ImportOptions_ToOptions_ClampsTolerances()
    {
        var vm = new OfficialImportOptionsViewModel { PositionTolerancePercent = 0.5, RotationTolerance = 0.1, MergeUnitRamps = true };
        var o = vm.ToOptions();
        Assert.AreEqual(0.005, o.PositionTolerance, 1e-12);
        Assert.AreEqual(0.1, o.RotationTolerance, 1e-12);
        Assert.IsTrue(o.AnalyzeParents);
        Assert.IsTrue(o.MergeUnitRamps);
        vm.PositionTolerancePercent = 100;
        vm.RotationTolerance = double.NaN;
        o = vm.ToOptions();
        Assert.AreEqual(OfficialImportOptionsViewModel.MaxPositionTolerancePercent / 100, o.PositionTolerance, 1e-12);
        Assert.AreEqual(OfficialImportOptionsViewModel.DefaultRotationTolerance, o.RotationTolerance, 1e-12);
        vm.ResetTolerancesCommand.Execute(null);
        Assert.AreEqual(OfficialImportOptionsViewModel.DefaultPositionTolerancePercent, vm.PositionTolerancePercent, 1e-12);
        StringAssert.Contains(vm.PositionToleranceHint, "3.84 像素");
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
        Assert.AreEqual("1.00", speed.DisplayText);
        Assert.AreEqual("x", speed.DisplayUnit); // 单位符号单独画成暗色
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
        var dialogs = new NullDialogs { ImportPath = src, ImportOptionsResult = true };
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
        var dialogs = new NullDialogs { ImportPath = src, ImportOptionsResult = true };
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
    public async Task MainWindow_OpenLegacyProject_ConvertsAndOpensAsUnsaved()
    {
        string src = Path.Combine(_dir, "old song.axp");
        using (var zip = System.IO.Compression.ZipFile.Open(src, System.IO.Compression.ZipArchiveMode.Create))
        using (var w = new StreamWriter(zip.CreateEntry("chart.json").Open()))
            w.Write("""
                {"Duration":640,"SoneName":"旧曲","Rank":1,"InitialBpm":103,"BpmKeyFrames":[],"KeyFrameEasingDirection":1,
                 "JudgementLines":[{"ID":"a","ParentLineId":null,"Name":"","InitialSpeed":1,"SpeedKeyFrames":[],"SpeedMode":"Realtime",
                   "StartTick":0,"DurationTicks":7680,"Notes":[{"ID":"n","InitialKind":1,"KindKeyFrames":[],"HitTime":64,"HoldDuration":32}]}],
                 "formatVersion":"1.0"}
                """);
        byte[] before = File.ReadAllBytes(src);
        var dialogs = new NullDialogs();
        var main = CreateMainWindow(dialogs);
        await main.OpenPathAsync(src);

        Assert.IsEmpty(dialogs.Errors, string.Join("; ", dialogs.Errors));
        var chart = main.Session.Chart;
        Assert.AreEqual("旧曲", chart.Info.SongName);
        Assert.AreEqual(Axphi.Core.Model.NoteKind.Hold, chart.Lines[0].Notes[0].Properties.Kind.InitialValue);
        Assert.IsNull(main.Session.FilePath, "转换的工程没有路径, 保存时另存为新格式");
        Assert.IsTrue(main.Session.IsDirty);
        Assert.AreEqual("old song", main.Session.DisplayName);
        Assert.IsTrue(dialogs.Messages.Any(m => m.Title == "已转换旧版工程"));
        CollectionAssert.AreEqual(before, File.ReadAllBytes(src)); // 原文件不动

        // 坏的旧版工程: 提示错误
        string bad = Path.Combine(_dir, "bad.axp");
        using (var zip = System.IO.Compression.ZipFile.Open(bad, System.IO.Compression.ZipArchiveMode.Create))
        using (var w = new StreamWriter(zip.CreateEntry("chart.json").Open()))
            w.Write("{\"JudgementLines\":[{\"Notes\":5}]}");
        await main.OpenPathAsync(bad);
        Assert.IsTrue(dialogs.Errors.Any(e => e.Title == "无法转换旧版工程"));
        Assert.AreEqual("旧曲", main.Session.Chart.Info.SongName);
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
        var dialogs = new NullDialogs { ImportPath = src, ImportOptionsResult = true };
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

    // ---------------- 场合: 同一个键分给场合互斥的命令 ----------------

    private static IEnumerable<AppCommand> WithGesture(CommandRegistry r, string gesture) =>
        r.Commands.Where(c => c.Gestures.Any(g => GestureText.AreEqual(g, gesture)));

    [TestMethod]
    public void MainWindow_R_FlickWithPointerInLineEditor_RevealRotationOtherwise_NotAConflict()
    {
        var main = CreateMainWindow(new NullDialogs());
        var r = main.Registry;
        CollectionAssert.AreEquivalent(new[] { "note.flick", "view.revealRotation" }, WithGesture(r, "R").Select(c => c.Id).ToArray());

        main.LineEditor.Layout = Axphi.Presentation.LineEditor.CenterLayout.Preview;
        Assert.AreEqual("view.revealRotation", CommandRegistry.Pick(WithGesture(r, "R"), inTextInput: false)?.Id);
        CommandRegistry.Pick(WithGesture(r, "R"), inTextInput: false)!.Command.Execute(null);
        Assert.IsTrue(main.Timeline.IsLineExpanded(main.Session.Chart.Lines[0]), "R: 只显示旋转");
        Assert.IsTrue(main.Timeline.Rows.OfType<Axphi.Presentation.Timeline.PropertyRow>().Any(p => p.Owner is not null && p.Id == "rotation"));

        // 编辑模式, 鼠标在编辑区里: Flick (选没选中图层都一样)
        main.LineEditor.Layout = Axphi.Presentation.LineEditor.CenterLayout.Overlay;
        main.LineEditor.IsPointerInside = true;
        Assert.AreEqual("note.flick", CommandRegistry.Pick(WithGesture(r, "R"), inTextInput: false)?.Id, "编辑模式, 鼠标在编辑区: Flick");
        main.Timeline.Selection.SelectLine(main.Session.Chart.Lines[0], toggle: false);
        Assert.AreEqual("note.flick", CommandRegistry.Pick(WithGesture(r, "R"), inTextInput: false)?.Id, "选中了图层也是 Flick");
        main.LineEditor.Layout = Axphi.Presentation.LineEditor.CenterLayout.Split;
        Assert.AreEqual("note.flick", CommandRegistry.Pick(WithGesture(r, "R"), inTextInput: false)?.Id);
        Assert.IsNull(CommandRegistry.Pick(WithGesture(r, "R"), inTextInput: true), "打字时不响应");

        // 编辑模式, 鼠标不在编辑区里 (例如在时间线上): R 显示旋转
        main.LineEditor.IsPointerInside = false;
        Assert.AreEqual("view.revealRotation", CommandRegistry.Pick(WithGesture(r, "R"), inTextInput: false)?.Id, "鼠标在编辑区外");
        main.Timeline.Selection.ClearLayers();
        Assert.AreEqual("view.revealRotation", CommandRegistry.Pick(WithGesture(r, "R"), inTextInput: false)?.Id, "没选中图层也是旋转");

        // 预览模式下鼠标标记不起作用
        main.LineEditor.IsPointerInside = true;
        main.LineEditor.Layout = Axphi.Presentation.LineEditor.CenterLayout.Preview;
        Assert.AreEqual("view.revealRotation", CommandRegistry.Pick(WithGesture(r, "R"), inTextInput: false)?.Id, "非编辑模式");

        // A P S T、Shift+键、速度 V
        CollectionAssert.AreEqual(new[] { "A" }, r.Find("view.revealAnchor")!.Gestures.ToArray());
        CollectionAssert.AreEqual(new[] { "P" }, r.Find("view.revealPosition")!.Gestures.ToArray());
        CollectionAssert.AreEqual(new[] { "S" }, r.Find("view.revealScale")!.Gestures.ToArray());
        CollectionAssert.AreEqual(new[] { "T" }, r.Find("view.revealOpacity")!.Gestures.ToArray());
        CollectionAssert.AreEqual(new[] { "Shift+P" }, r.Find("view.revealPositionAdd")!.Gestures.ToArray());
        CollectionAssert.AreEqual(new[] { "V" }, r.Find("view.revealSpeed")!.Gestures.ToArray());
        CollectionAssert.AreEqual(new[] { "Shift+V" }, r.Find("view.revealSpeedAdd")!.Gestures.ToArray());
        Assert.IsFalse(r.Find("view.revealPosition")!.WorksInTextInput);

        // 快捷键设置: 默认的 R 不算冲突
        var vm = new KeybindingsViewModel(r);
        Assert.AreEqual(0, vm.ConflictCount);
        Assert.IsFalse(vm.Find("note.flick")!.Slots[0].HasConflict);
        Assert.AreEqual("仅在判定线编辑模式 (鼠标在编辑区里)", vm.Find("note.flick")!.ContextText);
        Assert.AreEqual("仅在非判定线编辑模式, 或鼠标不在编辑区里", vm.Find("view.revealRotation")!.ContextText);
        // 放置 Tap (判定线编辑模式) 和显示旋转可能同时生效 (编辑模式里选中了图层时): 分给同一个键算冲突; 和 Flick 也算
        Assert.IsTrue(ShortcutContext.CanOverlap(r.Find("note.tap")!.Context, r.Find("view.revealRotation")!.Context));
        Assert.IsTrue(ShortcutContext.CanOverlap(r.Find("note.tap")!.Context, r.Find("note.flick")!.Context));
        Assert.IsFalse(ShortcutContext.CanOverlap(r.Find("note.flick")!.Context, r.Find("view.revealRotation")!.Context), "Flick 和显示旋转互斥");
        Assert.AreEqual("", vm.Find("view.revealPosition")!.ContextText);
        // 把 R 再分给一个不限场合的命令: 和两个都冲突
        vm.Find("view.revealPosition")!.Slots[0].Text = "R";
        vm.OnGesturesEdited();
        Assert.AreEqual(1, vm.ConflictCount);
        CollectionAssert.AreEquivalent(new[] { "note.flick", "view.revealRotation" },
            vm.Find("view.revealPosition")!.Slots[0].ConflictsWith.Select(i => i.Id).ToArray());
        CollectionAssert.AreEqual(new[] { "view.revealPosition" }, vm.Find("note.flick")!.Slots[0].ConflictsWith.Select(i => i.Id).ToArray());
    }

    [TestMethod]
    public void Registry_Contexts_ExclusiveContextsDoNotConflict_SameOrFreeContextsDo()
    {
        bool editing = false;
        var on = new ShortcutContext("中间区域", "判定线编辑模式", () => editing);
        var off = new ShortcutContext("中间区域", "非判定线编辑模式", () => !editing);
        var r = CreateRegistry();
        r.Register("a.one", "一", Noop, "R").Context = on;
        r.Register("a.two", "二", Noop, "R").Context = off;
        Assert.IsEmpty(r.FindConflicts());

        r.Register("a.three", "三", Noop, "R").Context = on; // 同一个场合: 冲突
        var c = r.FindConflicts().Single();
        CollectionAssert.AreEquivalent(new[] { "a.one", "a.three" }, c.Commands.Select(x => x.Id).ToArray());

        // 限定场合 (生效中) 的优先于不限场合的; 不生效的跳过; 不能执行的跳过
        var free = r.Register("a.free", "自由", Noop, "Q");
        var scoped = r.Register("a.scoped", "限定", Noop, "Q");
        scoped.Context = on;
        Assert.AreSame(free, CommandRegistry.Pick([free, scoped], false));
        editing = true;
        Assert.AreSame(scoped, CommandRegistry.Pick([free, scoped], false));
        var disabled = r.Register("a.disabled", "禁用", new RelayCommand(() => { }, () => false), "Q");
        disabled.Context = on;
        Assert.AreSame(scoped, CommandRegistry.Pick([disabled, scoped, free], false));
    }

    [TestMethod]
    public void MainWindow_ArrowKeys_StepPlayhead_NotInTextInput()
    {
        var main = CreateMainWindow(new NullDialogs());
        var r = main.Registry;
        CollectionAssert.AreEqual(new[] { "PageUp", "Left" }, r.Find("time.prevTick")!.Gestures.ToArray());
        CollectionAssert.AreEqual(new[] { "PageDown", "Right" }, r.Find("time.nextTick")!.Gestures.ToArray());
        CollectionAssert.AreEqual(new[] { "Shift+PageUp", "Shift+Left" }, r.Find("time.jumpBackTicks")!.Gestures.ToArray());
        CollectionAssert.AreEqual(new[] { "Shift+PageDown", "Shift+Right" }, r.Find("time.jumpForwardTicks")!.Gestures.ToArray());
        Assert.IsFalse(r.Commands.Any(c => c.DisplayName.Contains("10")), "名字里没有写死的 10");
        foreach (var id in new[] { "time.prevTick", "time.nextTick", "time.jumpBackTicks", "time.jumpForwardTicks" })
            Assert.IsFalse(r.Find(id)!.WorksInTextInput, id);
        Assert.IsNull(CommandRegistry.Pick(WithGesture(r, "Right"), inTextInput: true), "文本框里的方向键留给文本框");

        var t = main.Timeline;
        t.Snapper.BeatDivision = 4;
        CommandRegistry.Pick(WithGesture(r, "Right"), inTextInput: false)!.Command.Execute(null);
        Assert.AreEqual(125, t.Playhead.Ms, 1e-9);
        CommandRegistry.Pick(WithGesture(r, "Shift+Right"), inTextInput: false)!.Command.Execute(null);
        Assert.AreEqual(125 + 16 * 125, t.Playhead.Ms, 1e-9, "Shift: 默认 16 个刻度");
        CommandRegistry.Pick(WithGesture(r, "Left"), inTextInput: false)!.Command.Execute(null);
        Assert.AreEqual(16 * 125, t.Playhead.Ms, 1e-9);
        main.Settings.ShiftStepTicks = 8; // 设置 → 编辑器
        CommandRegistry.Pick(WithGesture(r, "Shift+Left"), inTextInput: false)!.Command.Execute(null);
        Assert.AreEqual(8 * 125, t.Playhead.Ms, 1e-9);
    }

    [TestMethod]
    public void MainWindow_UpDown_InLineEditMode_StepOneTick_LikeWheel()
    {
        var main = CreateMainWindow(new NullDialogs());
        var r = main.Registry;
        CollectionAssert.AreEqual(new[] { "time.editorTickUp" }, WithGesture(r, "Up").Select(c => c.Id).ToArray(), "↑ 没有别的用处");
        CollectionAssert.AreEqual(new[] { "time.editorTickDown" }, WithGesture(r, "Down").Select(c => c.Id).ToArray());
        Assert.AreSame(main.EditingLine, r.Find("time.editorTickUp")!.Context);
        Assert.IsFalse(r.Find("time.editorTickUp")!.WorksInTextInput);
        Assert.IsEmpty(r.FindConflicts());
        Assert.AreEqual("时间导航", KeybindingsViewModel.CategoryOf("time.editorTickUp"), "在快捷键设置里显示");

        var t = main.Timeline;
        t.Snapper.BeatDivision = 4;
        main.LineEditor.Layout = Axphi.Presentation.LineEditor.CenterLayout.Preview;
        Assert.IsNull(CommandRegistry.Pick(WithGesture(r, "Up"), inTextInput: false), "不在判定线编辑模式: 不响应");

        main.LineEditor.Layout = Axphi.Presentation.LineEditor.CenterLayout.Overlay;
        main.Settings.LineEditorWheelTicksText = "8"; // 滚轮每格的刻度数不影响方向键
        CommandRegistry.Pick(WithGesture(r, "Up"), inTextInput: false)!.Command.Execute(null);
        Assert.AreEqual(125, t.Playhead.Ms, 1e-9, "↑ = 滚轮向上 = 往后一个刻度");
        CommandRegistry.Pick(WithGesture(r, "Down"), inTextInput: false)!.Command.Execute(null);
        Assert.AreEqual(0, t.Playhead.Ms, 1e-9);
        main.Settings.ReverseLineEditorWheel = true;
        CommandRegistry.Pick(WithGesture(r, "Down"), inTextInput: false)!.Command.Execute(null);
        Assert.AreEqual(125, t.Playhead.Ms, 1e-9, "反转滚轮方向后 ↓ = 往后");
        Assert.IsNull(CommandRegistry.Pick(WithGesture(r, "Up"), inTextInput: true), "打字时不响应");
    }

    [TestMethod]
    public void MainWindow_V_RevealsSpeed_ShiftV_Adds_InBothModes()
    {
        var main = CreateMainWindow(new NullDialogs());
        var r = main.Registry;
        CollectionAssert.AreEqual(new[] { "view.revealSpeed" }, WithGesture(r, "V").Select(c => c.Id).ToArray(), "V 没有别的用处");
        CollectionAssert.AreEqual(new[] { "view.revealSpeedAdd" }, WithGesture(r, "Shift+V").Select(c => c.Id).ToArray());
        Assert.IsFalse(r.Find("view.revealSpeed")!.WorksInTextInput);
        Assert.IsNull(r.Find("view.revealSpeed")!.Context, "同 A P S T: 不限场合");

        var line = main.Session.Chart.Lines[0];
        foreach (var layout in new[] { Axphi.Presentation.LineEditor.CenterLayout.Preview, Axphi.Presentation.LineEditor.CenterLayout.Overlay })
        {
            main.LineEditor.Layout = layout;
            main.Timeline.RevealProperty("position", additive: false);
            CommandRegistry.Pick(WithGesture(r, "V"), inTextInput: false)!.Command.Execute(null);
            CollectionAssert.AreEqual(new[] { "speed" }, Shown(main, line), $"{layout}: V 只显示速度");
            CommandRegistry.Pick(WithGesture(r, "Shift+P"), inTextInput: false)!.Command.Execute(null);
            CommandRegistry.Pick(WithGesture(r, "Shift+V"), inTextInput: false)!.Command.Execute(null);
            CollectionAssert.AreEqual(new[] { "position", "speed" }, Shown(main, line), $"{layout}: Shift+V 保留速度");
        }
    }

    [TestMethod]
    public void MainWindow_N_RevealsNotesEverywhere_ShiftNAdds_WorkAreaOnCommaPeriod()
    {
        var main = CreateMainWindow(new NullDialogs());
        var r = main.Registry;
        Assert.IsEmpty(r.FindConflicts());
        Assert.IsFalse(r.Find("view.revealNotes")!.WorksInTextInput);
        Assert.IsNull(r.Find("view.revealNotes")!.Context, "N 不分场合");
        CollectionAssert.AreEqual(new[] { "N" }, r.Find("view.revealNotes")!.Gestures.ToArray());
        CollectionAssert.AreEqual(new[] { "Shift+N" }, r.Find("view.revealNotesAdd")!.Gestures.ToArray());
        // 工作区: , 和 . (B 空出来了)
        CollectionAssert.AreEqual(new[] { "OemComma" }, r.Find("time.workStart")!.Gestures.ToArray());
        CollectionAssert.AreEqual(new[] { "OemPeriod" }, r.Find("time.workEnd")!.Gestures.ToArray());
        Assert.IsNull(r.Find("time.workEnd")!.Context);
        Assert.IsNull(CommandRegistry.Pick(WithGesture(r, "B"), inTextInput: false));
        var line = main.Session.Chart.Lines[0];
        main.Timeline.Selection.SelectLine(line, toggle: false);

        foreach (var layout in new[] { Axphi.Presentation.LineEditor.CenterLayout.Preview, Axphi.Presentation.LineEditor.CenterLayout.Overlay })
        {
            main.LineEditor.Layout = layout;
            // Shift+N: 只追加
            CommandRegistry.Pick(WithGesture(r, "Shift+N"), inTextInput: false)!.Command.Execute(null);
            Assert.IsTrue(main.Timeline.Rows.OfType<Axphi.Presentation.Timeline.NoteRow>().Any(), $"{layout}: Shift+N 加入 note 行");
            CommandRegistry.Pick(WithGesture(r, "Shift+N"), inTextInput: false)!.Command.Execute(null);
            Assert.IsTrue(main.Timeline.Rows.OfType<Axphi.Presentation.Timeline.NoteRow>().Any());
            main.Timeline.RevealProperty("position", false);

            // N: 只显示 note 行, 再按一次折叠
            var n = CommandRegistry.Pick(WithGesture(r, "N"), inTextInput: false)!;
            Assert.AreEqual("view.revealNotes", n.Id, $"{layout}");
            n.Command.Execute(null);
            Assert.IsEmpty(Shown(main, line), "只显示 note 行, 不显示属性");
            Assert.IsTrue(main.Timeline.Rows.OfType<Axphi.Presentation.Timeline.NoteRow>().Any());
            CommandRegistry.Pick(WithGesture(r, "N"), inTextInput: false)!.Command.Execute(null);
            Assert.IsFalse(main.Timeline.IsLineExpanded(line), "再按一次折叠");
        }

        // , / . 在游标处设置工作区的开头 / 结尾
        main.LineEditor.Layout = Axphi.Presentation.LineEditor.CenterLayout.Preview;
        main.Timeline.Playhead.Ms = 1000;
        CommandRegistry.Pick(WithGesture(r, "OemComma"), inTextInput: false)!.Command.Execute(null);
        main.Timeline.Playhead.Ms = 3000;
        CommandRegistry.Pick(WithGesture(r, "OemPeriod"), inTextInput: false)!.Command.Execute(null);
        Assert.AreEqual(1000, main.Timeline.WorkAreaMs.Start, 1);
        Assert.AreEqual(3000, main.Timeline.WorkAreaMs.End, 1);
    }

    private static string[] Shown(MainWindowViewModel main, Axphi.Core.Model.JudgeLine line) =>
        main.Timeline.Rows.OfType<Axphi.Presentation.Timeline.PropertyRow>()
            .Where(p => ReferenceEquals(p.Owner, line) && p.NoteOwner is null).Select(p => p.Id).ToArray();

    [TestMethod]
    public void Conflicts_ListedInDialogAndSettings_RowsMarked_ContextSeparatedNotListed()
    {
        var main = CreateMainWindow(new NullDialogs());
        var r = main.Registry;
        Assert.IsFalse(main.Settings.HasKeybindingConflicts, "默认没有冲突 (R 分给了互斥的场合, 不算)");
        Assert.IsEmpty(main.Settings.KeybindingConflicts);

        // 快捷键设置对话框: 把 Ctrl+D 也分给 "只显示位置"
        var vm = new KeybindingsViewModel(r);
        Assert.IsEmpty(vm.ConflictLines);
        vm.Find("view.revealPosition")!.Slots[0].Text = "Ctrl+D";
        vm.OnGesturesEdited();
        CollectionAssert.AreEqual(new[] { "Ctrl+D: 重复图层、只显示位置" }, vm.ConflictLines.ToArray());
        Assert.IsTrue(vm.HasConflicts);
        Assert.IsTrue(vm.Find("view.revealPosition")!.HasConflict, "冲突的行标出来");
        Assert.IsTrue(vm.Find("edit.duplicate")!.HasConflict);
        Assert.IsFalse(vm.Find("note.flick")!.HasConflict);
        Assert.IsFalse(vm.Find("view.revealRotation")!.HasConflict);
        Assert.IsFalse(vm.Find("edit.copy")!.HasConflict);

        // 确定: 设置的快捷键页也显示警告
        var changed = new List<string?>();
        main.Settings.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        vm.Apply();
        CollectionAssert.Contains(changed, nameof(SettingsViewModel.HasKeybindingConflicts));
        Assert.IsTrue(main.Settings.HasKeybindingConflicts);
        CollectionAssert.AreEqual(new[] { "Ctrl+D: 重复图层、只显示位置" }, main.Settings.KeybindingConflicts.ToArray());
        StringAssert.Contains(main.Settings.KeybindingConflictTitle, "1 个快捷键冲突");

        // 同一个场合的两个命令共用一个键也算冲突; 改回去警告消失
        r.SetGestures("note.tap", ["E"]);
        CollectionAssert.AreEquivalent(new[] { "Ctrl+D: 重复图层、只显示位置", "E: 放置 Tap、放置 Drag" }, main.Settings.KeybindingConflicts.ToArray());
        r.ResetAll();
        Assert.IsFalse(main.Settings.HasKeybindingConflicts);
        Assert.AreEqual("", main.Settings.KeybindingConflictTitle);
        Assert.IsEmpty(new KeybindingsViewModel(r).ConflictLines);
    }

    [TestMethod]
    public void MainWindow_Delete_NotesAndKeyframesTogether_OneUndo()
    {
        var main = CreateMainWindow(new NullDialogs());
        var line = main.Session.Chart.Lines[0];
        var note = new Axphi.Core.Model.Note(Axphi.Core.Model.NoteKind.Tap, Axphi.Core.Timing.TimeRef.Beat(1));
        var other = new Axphi.Core.Model.Note(Axphi.Core.Model.NoteKind.Tap, Axphi.Core.Timing.TimeRef.Beat(2));
        line.AddNote(note);
        line.AddNote(other);
        var rot = line.Properties.Rotation;
        rot.Add(new Axphi.Core.Animation.Keyframe<double>(Axphi.Core.Timing.TimeRef.Ms(1000), 10));
        rot.Add(new Axphi.Core.Animation.Keyframe<double>(Axphi.Core.Timing.TimeRef.Ms(3000), 20));
        main.Session.MarkDirty();
        int undo = main.Session.History.UndoCount;
        main.Timeline.Notes.Set([note]);
        main.Timeline.Selection.SelectKeyframes([new Axphi.Presentation.Timeline.KeyframeRef(rot, rot.Keyframes[0])]);
        main.DeleteCommand.Execute(null);
        CollectionAssert.AreEqual(new[] { 20.0 }, rot.Keyframes.Select(k => k.Value).ToArray(), "删了选中的关键帧");
        CollectionAssert.AreEqual(new[] { other }, line.Notes.ToArray(), "也删了选中的 note");
        Assert.HasCount(1, line.Notes);
        Assert.AreEqual(undo + 1, main.Session.History.UndoCount, "一步撤销");
        Assert.AreEqual("删除关键帧和 note", main.Session.History.UndoDescription);
        main.Session.History.Undo();
        Assert.HasCount(2, rot.Keyframes);
        Assert.HasCount(2, line.Notes);

        // 只选中了 note: 只删 note
        main.Timeline.Notes.Set([other]);
        main.DeleteCommand.Execute(null);
        CollectionAssert.AreEqual(new[] { note }, line.Notes.ToArray());
        Assert.HasCount(2, rot.Keyframes);
    }

    // ---------------- 分析 BPM ----------------

    private static Axphi.Core.Audio.AudioClip ClickClip(double bpm, double offsetMs, double durationMs, int sampleRate = 22050)
    {
        var clicks = new List<double>();
        for (double t = offsetMs; t < durationMs - 100; t += 60000 / bpm) clicks.Add(t);
        return new Axphi.Core.Audio.AudioClip(BpmAnalyzerTests.ClickTrack(clicks, durationMs, sampleRate), sampleRate, 1);
    }

    [TestMethod]
    public async Task AnalyzeBpm_NoAudio_ShowsMessage_AudioRowMenuToo()
    {
        var dialogs = new NullDialogs();
        var main = CreateMainWindow(dialogs);
        await main.AnalyzeBpmCommand.ExecuteAsync(null);
        Assert.HasCount(1, dialogs.Messages);
        StringAssert.Contains(dialogs.Messages[0].Message, "导入音频");
        Assert.IsNull(dialogs.LastBpmAnalysis);

        // 音频行的右键菜单: 没有音频时禁用
        var t = main.Timeline;
        var audioRow = t.Rows.OfType<Axphi.Presentation.Timeline.AudioRow>().First();
        var item = t.ContextActions(audioRow).Single(a => a.Header == "分析 BPM...");
        Assert.IsFalse(item.IsEnabled);
        t.Audio.Clip = ClickClip(120, 0, 6000);
        Assert.IsTrue(t.ContextActions(audioRow).Single(a => a.Header == "分析 BPM...").IsEnabled);
    }

    [TestMethod]
    public async Task AnalyzeBpm_Apply_SetsBpmAndOffset_OneUndo()
    {
        var dialogs = new NullDialogs { BpmAnalysisResult = true };
        var main = CreateMainWindow(dialogs);
        var s = main.Session;
        main.Timeline.Audio.Clip = ClickClip(128, 1234, 20_000);
        int undo = s.History.UndoCount;

        await main.AnalyzeBpmCommand.ExecuteAsync(null);
        Assert.Contains("分析 BPM", dialogs.ProgressTitles);
        var vm = dialogs.LastBpmAnalysis!;
        Assert.AreEqual(128, vm.SelectedOption!.Proposal.Bpm, 0.5);
        Assert.IsTrue(vm.Options.Any(o => Math.Abs(o.Proposal.Bpm - 64) < 0.5));
        StringAssert.Contains(vm.PlanText, "音频偏移");

        Assert.AreEqual(128, s.Chart.Tempo.InitialBpm, 0.5);
        Assert.IsEmpty(s.Chart.Tempo.Keyframes);
        // 第一拍 (音频 1234ms) 对齐到谱面第 3 拍 (3 × 468.75ms): 偏移 ≈ 172ms, 在 0 到一拍之间
        Assert.AreEqual(3 * 60000 / 128.0 - 1234, s.Metadata.AudioOffsetMs, 10);
        Assert.AreEqual(undo + 1, s.History.UndoCount, "一步撤销");
        Assert.AreEqual("应用 BPM 分析", s.History.UndoDescription);

        s.History.Undo();
        Assert.AreEqual(120, s.Chart.Tempo.InitialBpm);
        Assert.AreEqual(0, s.Metadata.AudioOffsetMs);
    }

    [TestMethod]
    public async Task AnalyzeBpm_CancelDialog_ChangesNothing()
    {
        var dialogs = new NullDialogs { BpmAnalysisResult = false };
        var main = CreateMainWindow(dialogs);
        main.Timeline.Audio.Clip = ClickClip(150, 100, 12_000);
        await main.AnalyzeBpmCommand.ExecuteAsync(null);
        Assert.IsNotNull(dialogs.LastBpmAnalysis);
        Assert.AreEqual(120, main.Session.Chart.Tempo.InitialBpm);
        Assert.AreEqual(0, main.Session.History.UndoCount);

        // 取消进度条: 不弹出建议
        var d2 = new NullDialogs { BpmAnalysisResult = true, CancelProgress = true };
        var m2 = CreateMainWindow(d2);
        m2.Timeline.Audio.Clip = ClickClip(150, 100, 12_000);
        await m2.AnalyzeBpmCommand.ExecuteAsync(null);
        Assert.IsNull(d2.LastBpmAnalysis);
        Assert.AreEqual(120, m2.Session.Chart.Tempo.InitialBpm);
    }
}
