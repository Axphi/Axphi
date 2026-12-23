using Axphi.Core.Animation;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Input;
using Axphi.Presentation.LineEditor;
using Axphi.Presentation.Timeline;
using Axphi.Presentation.ViewModels;

namespace Axphi.Presentation.Tests;

/// <summary>设置对话框 (非法模式、缓动方向、帧缓存、快捷键入口), 以及从时间线打开判定线编辑区。</summary>
[TestClass]
public sealed class SettingsTests
{
    private static (DocumentSession S, SettingsViewModel Vm, Preview.PreviewViewModel P) Create(Func<Task>? keybindings = null)
    {
        var s = new DocumentSession();
        var p = Fakes.CreatePreview(s);
        return (s, new SettingsViewModel(s, p, keybindings), p);
    }

    [TestMethod]
    public void Navigation_SwitchesPage_IgnoresNull()
    {
        var (_, vm, _) = Create();
        Assert.HasCount(4, SettingsViewModel.Pages);
        Assert.IsTrue(vm.IsProjectPage);
        Assert.IsFalse(vm.IsCachePage);

        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        vm.ShowPage(SettingsViewModel.PageCache);
        Assert.IsTrue(vm.IsCachePage);
        Assert.IsFalse(vm.IsProjectPage);
        CollectionAssert.Contains(changed, nameof(SettingsViewModel.IsCachePage));
        CollectionAssert.Contains(changed, nameof(SettingsViewModel.IsProjectPage));

        vm.SelectedPage = null!; // 列表取消选中
        Assert.IsTrue(vm.IsCachePage);
        vm.ShowPage("nope");
        Assert.IsTrue(vm.IsCachePage);
        vm.SelectedPage = SettingsViewModel.Pages[3];
        Assert.IsTrue(vm.IsKeybindingsPage);
    }

    [TestMethod]
    public void IllegalMode_ToggleIsUndoable_AndNotifies()
    {
        var (s, vm, _) = Create();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        vm.IsIllegalMode = true;
        Assert.IsTrue(s.Chart.IsIllegalMode);
        Assert.AreEqual("开启非法模式", s.History.UndoDescription);
        Assert.IsTrue(s.IsDirty);
        CollectionAssert.Contains(changed, nameof(SettingsViewModel.IsIllegalMode));

        s.History.Undo();
        Assert.IsFalse(s.Chart.IsIllegalMode);
        Assert.IsFalse(vm.IsIllegalMode);
    }

    [TestMethod]
    public void EasingDirection_DefaultToNext_ChangeIsUndoable_AndAffectsEvaluation()
    {
        var (s, vm, _) = Create();
        Assert.AreEqual(EasingDirection.ToNext, vm.EasingDirection);
        Assert.AreEqual(EasingDirection.ToNext, vm.SelectedEasingDirection!.Value);
        Assert.HasCount(2, SettingsViewModel.EasingDirections);

        // 0 拍 (定格) → 2 拍 (线性): 向后时中点定格在 0, 向前时线性到 50
        var rotation = s.Chart.Lines[0].Properties.Rotation;
        rotation.Add(new Keyframe<double>(TimeRef.Beat(0), 0, Easing.Hold));
        rotation.Add(new Keyframe<double>(TimeRef.Beat(2), 100, Easing.Linear));
        double mid = s.Chart.Rulers.ToMs(TimeRef.Beat(1));
        double before = rotation.Evaluate(mid, s.Chart.Rulers);

        vm.SelectedEasingDirection = SettingsViewModel.EasingDirections[1];
        Assert.AreEqual(EasingDirection.FromPrevious, s.Chart.EasingDirection);
        Assert.AreEqual("修改缓动方向", s.History.UndoDescription);
        double after = rotation.Evaluate(mid, s.Chart.Rulers);
        Assert.AreEqual(0, before, 1e-9);
        Assert.AreEqual(50, after, 1e-6);

        s.History.Undo();
        Assert.AreEqual(EasingDirection.ToNext, vm.EasingDirection);
        Assert.AreEqual(before, rotation.Evaluate(mid, s.Chart.Rulers), 1e-9);
        s.History.Redo();
        Assert.AreEqual(EasingDirection.FromPrevious, vm.EasingDirection);
    }

    [TestMethod]
    public void EasingDirection_ChangeInvalidatesFrameCache()
    {
        var (_, vm, p) = Create();
        _ = p.Frame;
        Assert.AreEqual(1, p.Cache.Count);
        vm.EasingDirection = EasingDirection.FromPrevious;
        Assert.AreEqual(0, p.Cache.Count);
    }

    [TestMethod]
    public void ClearCache_EmptiesCache_AndUpdatesInfo()
    {
        var (s, vm, p) = Create();
        _ = p.Frame;
        p.Playhead.Ms = 1000;
        _ = p.Frame;
        Assert.AreEqual(2, p.Cache.Count);
        StringAssert.Contains(vm.CacheInfo, "2 帧");
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        vm.ClearCacheCommand.Execute(null);
        Assert.AreEqual(0, p.Cache.Count);
        StringAssert.Contains(vm.CacheInfo, "0 帧");
        CollectionAssert.Contains(changed, nameof(SettingsViewModel.CacheInfo));
        Assert.IsFalse(s.History.CanUndo);
    }

    [TestMethod]
    public async Task EditKeybindings_InvokesCallback()
    {
        int calls = 0;
        var (_, vm, _) = Create(() => { calls++; return Task.CompletedTask; });
        await vm.EditKeybindingsCommand.ExecuteAsync(null);
        Assert.AreEqual(1, calls);
    }

    // ================= 从时间线打开判定线编辑区 =================

    private static (DocumentSession S, TimelineViewModel T, LineEditorViewModel E) CreateEditor()
    {
        var s = new DocumentSession();
        var p = Fakes.CreatePreview(s);
        var t = p.Timeline;
        t.SetViewport(1000, 400);
        t.ScrollTo(ms: 0, y: 0);
        var e = new LineEditorViewModel(s, t.Playhead, t.Grid, t.Selection, t, t.Notes, p);
        return (s, t, e);
    }

    [TestMethod]
    public void OpenFor_SetsActiveLine_OpensOverlay_KeepsSplit()
    {
        var (s, t, e) = CreateEditor();
        t.NewLineCommand.Execute(null);
        var line2 = s.Chart.Lines[1];
        int opened = 0;
        e.OpenRequested += (_, _) => opened++;
        Assert.AreEqual(CenterLayout.Preview, e.Layout);
        Assert.IsNull(t.EditingLine);

        e.OpenFor(line2);
        Assert.AreSame(line2, e.ActiveLine);
        Assert.AreEqual(CenterLayout.Overlay, e.Layout);
        Assert.AreSame(line2, t.EditingLine);
        Assert.AreEqual(1, opened);

        // 已经并排时保持并排
        e.Layout = CenterLayout.Split;
        e.OpenFor(s.Chart.Lines[0]);
        Assert.AreEqual(CenterLayout.Split, e.Layout);
        Assert.AreSame(s.Chart.Lines[0], t.EditingLine);

        // 关闭编辑区后时间线上不再高亮
        e.Escape();
        Assert.AreEqual(CenterLayout.Preview, e.Layout);
        Assert.IsNull(t.EditingLine);
    }

    [TestMethod]
    public void TimelineHeaderEditButton_OpensEditorOnThatLine()
    {
        var (s, t, e) = CreateEditor();
        t.NewLineCommand.Execute(null);
        var line2 = s.Chart.Lines[1];
        var row2 = t.Rows.OfType<LineRow>().First(r => ReferenceEquals(r.Line, line2));
        double x = t.Layout.EditLineX + HeaderLayout.EditLineWidth / 2, y = row2.Top + row2.Height / 2 - t.ScrollY;
        Assert.AreEqual(HeaderZone.EditLine, t.HitTestHeader(x, y).Zone);
        // 名称区仍然是名称
        Assert.AreEqual(HeaderZone.Name, t.HitTestHeader(t.Layout.NameX(0) + 4, y).Zone);

        var top = s.History.Top;
        t.HeaderPointerPressed(x, y, InputModifiers.None, PointerButton.Left, 1);
        t.HeaderPointerReleased(x, y, InputModifiers.None);
        Assert.AreSame(line2, e.ActiveLine);
        Assert.AreEqual(CenterLayout.Overlay, e.Layout);
        Assert.IsTrue(t.Selection.IsLineSelected(line2));
        Assert.AreSame(top, s.History.Top); // 不修改谱面
    }

    [TestMethod]
    public void TimelineContextMenu_HasEditLineAction()
    {
        var (s, t, e) = CreateEditor();
        t.NewLineCommand.Execute(null);
        var line2 = s.Chart.Lines[1];
        var row2 = t.Rows.OfType<LineRow>().First(r => ReferenceEquals(r.Line, line2));
        var action = t.ContextActions(row2).Single(a => a.Header.StartsWith("编辑判定线"));
        action.Execute!();
        Assert.AreSame(line2, e.ActiveLine);
        Assert.AreEqual(CenterLayout.Overlay, e.Layout);

        // 不是判定线行时没有这一项
        Assert.IsFalse(t.ContextActions(null).Any(a => a.Header.StartsWith("编辑判定线")));
    }

    [TestMethod]
    public void ShiftStepTicks_Default16_SavedLocally_Clamped2To256()
    {
        string path = Path.Combine(Path.GetTempPath(), $"axphi-prefs-{Guid.NewGuid():N}.json");
        try
        {
            var prefs = new Services.UserPreferences(path);
            var s = new DocumentSession();
            var vm = new SettingsViewModel(s, Fakes.CreatePreview(s), null, prefs);
            Assert.AreEqual(16, vm.ShiftStepTicks);
            var changed = new List<string?>();
            vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
            vm.ShiftStepTicks = 32;
            CollectionAssert.Contains(changed, nameof(SettingsViewModel.ShiftStepTicks));
            Assert.AreEqual(32, new Services.UserPreferences(path).ShiftStepTicks, "存在本机");
            vm.ShiftStepTicks = 1;
            Assert.AreEqual(2, vm.ShiftStepTicks);
            vm.ShiftStepTicks = 999;
            Assert.AreEqual(256, vm.ShiftStepTicks);

            File.WriteAllText(path, "{ \"shiftStepTicks\": 0 }");
            Assert.AreEqual(2, new Services.UserPreferences(path).ShiftStepTicks, "文件里的值超出范围: 夹住");
            File.WriteAllText(path, "{ \"reverseLineEditorWheel\": true }");
            Assert.AreEqual(16, new Services.UserPreferences(path).ShiftStepTicks, "旧文件没有这一项: 默认 16");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void RulerRebindMode_DefaultAllowsOtherRulers_ChangesTimelineAndHint()
    {
        var (_, vm, preview) = Create();
        Assert.AreEqual(RulerRebindMode.AnyDivided, vm.SelectedRulerRebindMode!.Value);
        Assert.HasCount(3, SettingsViewModel.RulerRebindModes);
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        vm.SelectedRulerRebindMode = SettingsViewModel.RulerRebindModes.Single(x => x.Value == RulerRebindMode.RootOnly);
        Assert.AreEqual(RulerRebindMode.RootOnly, preview.Timeline.Preferences.RulerRebindMode);
        CollectionAssert.Contains(changed, nameof(SettingsViewModel.RulerRebindHint));
        CollectionAssert.Contains(changed, nameof(SettingsViewModel.SelectedRulerRebindMode));
    }

    /// <summary>设置文件的格式 (字段名、枚举存名字、缩进、没设置过的触摸板习惯不写) 不变, 旧文件照常能读。</summary>
    [TestMethod]
    public void PreferencesFile_FormatIsStable()
    {
        string path = Path.Combine(Path.GetTempPath(), $"axphi-prefs-{Guid.NewGuid():N}.json");
        try
        {
            var prefs = new Services.UserPreferences(path);
            prefs.ReverseLineEditorWheel = true;
            prefs.CoordinateUnit = CoordinateUnit.Pixels;
            prefs.TempoDragMode = Services.TempoDragMode.FrozenGrid;
            prefs.RulerRebindMode = RulerRebindMode.Ancestors;
            prefs.NoteCullScale = 2.5;
            Assert.AreEqual(Expected.ReplaceLineEndings("\n"), File.ReadAllText(path).ReplaceLineEndings("\n"));

            prefs.TrackpadMode = false;
            StringAssert.Contains(File.ReadAllText(path), "\"trackpadMode\": false");

            var reloaded = new Services.UserPreferences(path);
            Assert.IsTrue(reloaded.ReverseLineEditorWheel);
            Assert.AreEqual(CoordinateUnit.Pixels, reloaded.CoordinateUnit);
            Assert.AreEqual(Services.TempoDragMode.FrozenGrid, reloaded.TempoDragMode);
            Assert.AreEqual(RulerRebindMode.Ancestors, reloaded.RulerRebindMode);
            Assert.AreEqual(2.5, reloaded.NoteCullScale);
            Assert.IsFalse(reloaded.TrackpadMode);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private const string Expected = """
        {
          "reverseLineEditorWheel": true,
          "coordinateConvention": "Axphi",
          "coordinateUnit": "Pixels",
          "lineEditorWheelTicks": 2,
          "lineEditorZoomStep": 1.1,
          "outputLatencyMs": 0,
          "shiftStepTicks": 16,
          "parentingBehavior": "KeepPlacement",
          "tempoDragMode": "FrozenGrid",
          "groupDragSnap": "Grabbed",
          "rulerRebindMode": "Ancestors",
          "mathEasingLimitFactor": 10000,
          "noteCullScale": 2.5
        }
        """;
}
