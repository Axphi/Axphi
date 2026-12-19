using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Easings;
using Axphi.Presentation.Problems;
using Axphi.Presentation.Services;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

/// <summary>问题栏: 各个来源的问题随谱面出现和消失、计数与排序、节流、点一条问题跳过去。</summary>
[TestClass]
public sealed class ProblemServiceTests
{
    private string _dir = "";

    [TestInitialize]
    public void Init() => _dir = Directory.CreateTempSubdirectory("axphi-problems-").FullName;

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private sealed record Env(DocumentSession S, TimelineViewModel T, ProblemService P, ProblemsViewModel Vm, EasingPanelViewModel Easing)
    {
        public JudgeLine Line => S.Chart.Lines[0];
    }

    /// <summary>默认立即检查 (不节流)。时间线视口 1000×600。</summary>
    private Env Create(IUiScheduler? scheduler = null, TimeProvider? time = null)
    {
        var s = new DocumentSession();
        // 没有音频输出: 播放按时钟走 (测试用手动时钟)
        var t = Fakes.CreateTimeline(s, new FakeAudioEngine { IsAvailable = false }, time);
        t.SetViewport(1000, 600);
        var easing = new EasingPanelViewModel(s, t.Selection, new EasingFavoritesStore(Path.Combine(_dir, "fav.json")));
        var p = new ProblemService(s, t.Playhead, t.Playback, scheduler);
        return new Env(s, t, p, new ProblemsViewModel(p, t, easing), easing);
    }

    /// <summary>手动执行的调度器: 记下安排的事, 测试调用 <see cref="RunAll"/> 时才执行。</summary>
    private sealed class ManualScheduler : IUiScheduler
    {
        public List<Action> Pending { get; } = [];

        public void Schedule(TimeSpan delay, Action action) => Pending.Add(action);

        public void RunAll()
        {
            var list = Pending.ToList();
            Pending.Clear();
            foreach (var a in list) a();
        }
    }

    private static void SetExpression(DocumentSession s, IExpressionTarget target, string text, bool enabled = true) =>
        s.Execute(new SetExpressionCommand(target, enabled, text));

    private static void AddKeyframes<T>(DocumentSession s, AnimatedProperty<T> prop, params Keyframe<T>[] keyframes) where T : struct =>
        s.Execute(new KeyframesCommand("加关键帧", keyframes.Select(k => new KeyframeChange(prop, null, k)).ToList()));

    private static void Replace<T>(DocumentSession s, AnimatedProperty<T> prop, Keyframe<T> from, Keyframe<T> to) where T : struct =>
        s.Execute(new KeyframesCommand("改关键帧", [new KeyframeChange(prop, from, to)]));

    private static MathEasing Sine => new("sin(x)", 0, 2 * Math.PI);

    // ================= 属性表达式 =================

    [TestMethod]
    public void PropertyExpression_SyntaxError_AppearsAndDisappears()
    {
        var e = Create();
        var rot = e.Line.Properties.Rotation;
        Assert.IsEmpty(e.P.Problems);

        SetExpression(e.S, rot, "value +");
        var p = e.P.Problems.Single();
        Assert.AreEqual(ProblemLevel.Error, p.Level);
        Assert.AreEqual(ProblemSource.PropertyExpression, p.Source);
        StringAssert.StartsWith(p.Message, "语法错误");
        Assert.AreSame(rot, p.Location.Property);
        Assert.AreSame(e.Line, p.Location.Line);
        Assert.IsNull(p.Location.Note);
        Assert.AreEqual("1 · 旋转", p.LocationText);
        Assert.AreEqual(1, e.P.ErrorCount);
        Assert.AreEqual(0, e.P.WarningCount);
        Assert.IsTrue(e.Vm.HasErrors);
        Assert.IsFalse(e.Vm.IsClean);

        SetExpression(e.S, rot, "value + 1");
        Assert.IsEmpty(e.P.Problems);
        Assert.IsTrue(e.Vm.IsClean);

        // 撤销回到出错的文本: 问题回来; 停用表达式: 消失
        e.S.History.Undo();
        Assert.AreEqual(1, e.P.ErrorCount);
        SetExpression(e.S, rot, "value +", enabled: false);
        Assert.IsEmpty(e.P.Problems);
    }

    [TestMethod]
    public void PropertyExpression_RuntimeError_SameAsTimelineMark()
    {
        var e = Create();
        var rot = e.Line.Properties.Rotation;
        SetExpression(e.S, rot, "noSuchFunction()");
        var p = e.P.Problems.Single();
        StringAssert.StartsWith(p.Message, "运行错误");
        e.T.ExpandLine(e.Line);
        var row = e.T.PropertyRowOf(rot)!;
        Assert.AreEqual(e.T.ExpressionErrorOf(row), p.Message, "问题栏和时间线上的错误标记一致");
    }

    [TestMethod]
    public void PropertyExpression_DependsOnPlayhead_RecheckedWhenStoppedNotWhilePlaying()
    {
        var clock = new ManualTime();
        var e = Create(time: clock);
        var rot = e.Line.Properties.Rotation;
        SetExpression(e.S, rot, "time > 1000 ? noSuchFunction() : value");
        Assert.IsEmpty(e.P.Problems, "游标在 0: 不出错");

        e.T.Playhead.Ms = 2000;
        Assert.AreEqual(1, e.P.ErrorCount, "游标停着时移动: 重查");

        e.T.Playhead.Ms = 0;
        Assert.AreEqual(0, e.P.ErrorCount);

        // 播放中游标走到 2000 不重查; 停下后重查
        e.T.Playback.Play();
        clock.Ms += 2000;
        e.T.Playback.Tick();
        Assert.IsGreaterThan(1000, e.T.Playhead.Ms);
        Assert.AreEqual(0, e.P.ErrorCount, "播放中不重查");
        e.T.Playback.Pause();
        Assert.IsGreaterThan(1000, e.T.Playhead.Ms);
        Assert.AreEqual(1, e.P.ErrorCount, "停下后重查");
    }

    [TestMethod]
    public void PropertyExpression_Timeout_IsError()
    {
        var e = Create();
        SetExpression(e.S, e.Line.Properties.Rotation, "while (true) {} return value;");
        var p = e.P.Problems.Single();
        Assert.AreEqual(ProblemLevel.Error, p.Level);
        Assert.AreEqual(Axphi.Expressions.ExpressionRuntime.TimeoutError, p.Message);
    }

    [TestMethod]
    public void NoteExpression_LocationNamesTheNote()
    {
        var e = Create();
        var note = new Note(NoteKind.Tap, TimeRef.Ms(500));
        e.S.Execute(new AddNotesCommand([(e.Line, new Note(NoteKind.Tap, TimeRef.Ms(100))), (e.Line, note)]));
        SetExpression(e.S, note.Properties.Rotation, "value +");
        var p = e.P.Problems.Single();
        Assert.AreSame(note, p.Location.Note);
        Assert.AreEqual("1 · note #2 · 角度", p.LocationText);
    }

    // ================= 关键帧表达式 =================

    [TestMethod]
    public void KeyframeExpression_Error_AppearsAndDisappears()
    {
        var e = Create();
        var rot = e.Line.Properties.Rotation;
        var a = new Keyframe<double>(TimeRef.Ms(0), 0);
        var b = new Keyframe<double>(TimeRef.Ms(1500), 10);
        AddKeyframes(e.S, rot, a, b);
        Assert.IsEmpty(e.P.Problems);

        var bad = b.WithExpression(false, "value *");
        Replace(e.S, rot, b, bad);
        var p = e.P.Problems.Single();
        Assert.AreEqual(ProblemSource.KeyframeExpression, p.Source);
        Assert.AreSame(bad, p.Location.Keyframe);
        Assert.IsFalse(p.Location.InSlot);
        Assert.AreEqual(1500, p.Location.TimeMs);
        Assert.AreEqual("1 · 旋转 · 00:01.500", p.LocationText);
        Assert.AreEqual(e.T.KeyframeExpressionErrorOf(rot, bad, false), p.Message, "与关键帧上的错误标记一致");

        Replace(e.S, rot, bad, bad.WithExpression(false, "value * 2"));
        Assert.IsEmpty(e.P.Problems);
    }

    // ================= 缓动 =================

    [TestMethod]
    public void EasingConflict_WarningAppearsAndDisappears()
    {
        var e = Create();
        var rot = e.Line.Properties.Rotation;
        var a = new Keyframe<double>(TimeRef.Ms(0), 0) { Easing = Sine };
        var b = new Keyframe<double>(TimeRef.Ms(1000), 90);
        AddKeyframes(e.S, rot, a, b);
        var p = e.P.Problems.Single();
        Assert.AreEqual(ProblemLevel.Warning, p.Level);
        Assert.AreEqual(ProblemSource.EasingConflict, p.Source);
        Assert.AreEqual(EasingConflicts.LinearFallbackMessage, p.Message);
        Assert.AreSame(a, p.Location.Keyframe, "位置是缓动所在的关键帧");
        Assert.AreEqual(1, e.P.WarningCount);
        Assert.IsTrue(e.Vm.HasWarnings);
        Assert.IsFalse(e.Vm.HasErrors);

        // 两端值相同: 按幅度动, 不冲突
        Replace(e.S, rot, b, b with { Value = 0 });
        Assert.IsEmpty(e.P.Problems);
    }

    [TestMethod]
    public void EasingConflict_FollowsEasingDirection()
    {
        var e = Create();
        var rot = e.Line.Properties.Rotation;
        var a = new Keyframe<double>(TimeRef.Ms(0), 0);
        var b = new Keyframe<double>(TimeRef.Ms(1000), 90) { Easing = Sine };
        AddKeyframes(e.S, rot, a, b);
        Assert.IsEmpty(e.P.Problems, "到下一个: b 的缓动没有用到");

        e.S.Chart.EasingDirection = EasingDirection.FromPrevious;
        e.S.MarkDirty();
        Assert.AreSame(b, e.P.Problems.Single().Location.Keyframe);
    }

    [TestMethod]
    public void MathEasing_ErrorAndClampWarning()
    {
        var e = Create();
        var rot = e.Line.Properties.Rotation;
        var broken = new MathEasing("x +", 0, 1);
        Assert.IsFalse(broken.IsValid);
        var clamped = new MathEasing("1/(x-0.5)", 0, 1);
        Assert.IsNotNull(clamped.Warning, "测试前提: 有值被截取");

        var a = new Keyframe<double>(TimeRef.Ms(0), 0) { Easing = broken };
        var b = new Keyframe<double>(TimeRef.Ms(1000), 10) { Easing = clamped };
        var c = new Keyframe<double>(TimeRef.Ms(2000), 20);
        AddKeyframes(e.S, rot, a, b, c);
        Assert.HasCount(2, e.P.Problems);
        var error = e.P.Problems[0];
        Assert.AreEqual(ProblemLevel.Error, error.Level);
        Assert.AreEqual(ProblemSource.EasingFormula, error.Source);
        Assert.AreEqual(broken.Error + EasingProblems.LinearSuffix, error.Message);
        var warning = e.P.Problems[1];
        Assert.AreEqual(ProblemLevel.Warning, warning.Level);
        Assert.AreEqual(clamped.Warning, warning.Message);

        Replace(e.S, rot, a, a with { Easing = Easing.Linear });
        Assert.AreEqual(ProblemLevel.Warning, e.P.Problems.Single().Level);
        Replace(e.S, rot, b, b with { Easing = Easing.Linear });
        Assert.IsEmpty(e.P.Problems);
    }

    [TestMethod]
    public void LegalMode_HiddenIllegalPropertiesAreNotChecked()
    {
        var e = Create();
        var note = new Note(NoteKind.Tap, TimeRef.Ms(500));
        e.S.Execute(new AddNotesCommand([(e.Line, note)]));
        SetExpression(e.S, note.Properties.Opacity, "value +");
        Assert.IsFalse(e.S.Chart.IsIllegalMode);
        Assert.IsEmpty(e.P.Problems, "合法模式下 note 的不透明度是隐藏的非法属性");
        e.S.Chart.IsIllegalMode = true;
        e.S.MarkDirty();
        Assert.HasCount(1, e.P.Problems);
    }

    // ================= 计数、排序、节流 =================

    [TestMethod]
    public void Ordering_ErrorsFirst_ThenTimelineOrder_ThenTime()
    {
        var e = Create();
        var first = e.Line;
        var second = new JudgeLine { Name = "B" };
        e.S.Execute(new AddLineCommand(e.S.Chart, second));
        // 时间线上 B 在 1 的上面 (新线插在最上面) 还是下面按布局为准
        var order = e.S.Chart.Layout.Descendants().OfType<LineTrack>().Select(t => t.LineId).ToList();
        var top = e.S.Chart.FindLine(order[0])!;
        var bottom = e.S.Chart.FindLine(order[1])!;

        // 下面那条线: 旋转表达式出错 (错误); 上面那条线: 位置有两段冲突 (警告), 不透明度表达式出错 (错误)
        SetExpression(e.S, bottom.Properties.Rotation, "value +");
        SetExpression(e.S, top.Properties.Opacity, "value +");
        var r = top.Properties.Rotation;
        var k0 = new Keyframe<double>(TimeRef.Ms(2000), 0) { Easing = Sine };
        var k1 = new Keyframe<double>(TimeRef.Ms(3000), 50) { Easing = Sine };
        var k2 = new Keyframe<double>(TimeRef.Ms(4000), 0);
        AddKeyframes(e.S, r, k2, k1, k0);

        var list = e.P.Problems;
        Assert.HasCount(4, list);
        Assert.AreEqual(2, e.P.ErrorCount);
        Assert.AreEqual(2, e.P.WarningCount);
        Assert.AreSame(top.Properties.Opacity, list[0].Location.Property, "错误在前; 时间线上靠上的线在前");
        Assert.AreSame(bottom.Properties.Rotation, list[1].Location.Property);
        Assert.AreSame(k0, list[2].Location.Keyframe, "同一属性按时刻");
        Assert.AreSame(k1, list[3].Location.Keyframe);
        Assert.AreEqual("2 个错误, 2 个警告 · 点击查看", e.Vm.Summary);
        Assert.AreEqual("问题 (4)", e.Vm.Header);
        _ = first;
    }

    [TestMethod]
    public void Throttled_ManyChangesMakeOneCheck()
    {
        var sched = new ManualScheduler();
        var e = Create(sched);
        var rot = e.Line.Properties.Rotation;
        int changes = 0;
        e.P.Changed += (_, _) => changes++;

        SetExpression(e.S, rot, "value +");
        SetExpression(e.S, rot, "value *");
        SetExpression(e.S, rot, "value -");
        Assert.HasCount(1, sched.Pending, "一次只安排一次检查");
        Assert.IsTrue(e.P.IsRefreshPending);
        Assert.IsEmpty(e.P.Problems, "还没检查");

        sched.RunAll();
        Assert.IsFalse(e.P.IsRefreshPending);
        Assert.HasCount(1, e.P.Problems);
        Assert.AreEqual(1, changes);

        // 结果没变: 不换列表, 不通知
        var before = e.P.Problems;
        e.S.MarkDirty();
        sched.RunAll();
        Assert.AreSame(before, e.P.Problems);
        Assert.AreEqual(1, changes);
    }

    // ================= 跳过去 =================

    [TestMethod]
    public void Navigate_LineKeyframe_SelectsRevealsAndMovesPlayhead()
    {
        var e = Create();
        var line = e.Line;
        var rot = line.Properties.Rotation;
        var a = new Keyframe<double>(TimeRef.Ms(6000), 0) { Easing = Sine };
        var b = new Keyframe<double>(TimeRef.Ms(7000), 90);
        AddKeyframes(e.S, rot, a, b);
        // 线放进折叠的线组, 时间线滚到别处
        var group = new LineGroup { Name = "G" };
        e.S.Execute(new AddGroupCommand(e.S.Chart.Layout, group, 0));
        e.S.Execute(new MoveTrackNodeCommand(e.S.Chart.Layout.FindTrack(line.Id)!, group, 0));
        group.IsExpanded = false;
        e.S.NotifyViewStateChanged();
        e.T.Playhead.Ms = 0;
        e.T.ScrollTo(ms: 0);
        Assert.IsNull(e.T.PropertyRowOf(rot));

        var problem = e.P.Problems.Single();
        e.Vm.IsOpen = true;
        Assert.IsTrue(e.Vm.NavigateTo(problem));

        Assert.IsFalse(e.Vm.IsOpen, "列表收起");
        Assert.IsTrue(group.IsExpanded, "展开所在的线组");
        Assert.IsTrue(e.T.Selection.IsLineSelected(line));
        CollectionAssert.AreEquivalent(new[] { new KeyframeRef(rot, a) }, e.T.Selection.Keyframes.ToList());
        Assert.AreEqual(6000, e.T.Playhead.Ms);
        double x = e.T.MsToX(6000);
        Assert.IsTrue(x >= 0 && x <= e.T.ViewportWidth, "游标滚进可见区域");
        var row = e.T.PropertyRowOf(rot);
        Assert.IsNotNull(row, "属性行出现");
        Assert.IsTrue(row.Top >= e.T.ScrollY && row.Bottom <= e.T.ScrollY + e.T.ViewportHeight, "属性行在可见区域里");
        Assert.AreEqual(a.Easing, e.Easing.Curve, "缓动载入缓动面板");
        Assert.IsTrue(e.Easing.HasAmplitudeWarning, "缓动面板上显示同样的提示");
        Assert.AreEqual(EasingPanelViewModel.CustomTabIndex, e.Easing.PresetTabIndex);
    }

    [TestMethod]
    public void Navigate_RevealsFilteredPropertyAndScrollsVertically()
    {
        var e = Create();
        // 很多线把目标挤到下面
        for (int i = 0; i < 40; i++) e.S.Execute(new AddLineCommand(e.S.Chart, new JudgeLine { Name = $"L{i}" }));
        var order = e.S.Chart.Layout.Descendants().OfType<LineTrack>().Select(t => e.S.Chart.FindLine(t.LineId)!).ToList();
        var target = order[^1];
        SetExpression(e.S, target.Properties.Speed, "value +");
        // 目标线按 P 只显示位置
        e.T.Selection.SelectLine(target, toggle: false);
        e.T.RevealProperty("position", additive: false);
        Assert.IsNull(e.T.PropertyRowOf(target.Properties.Speed));
        e.T.ScrollTo(y: 0);

        var hostCalls = Fakes.HostOf(e.T).Calls;
        Assert.IsTrue(e.Vm.NavigateTo(e.P.Problems.Single()));
        var row = e.T.PropertyRowOf(target.Properties.Speed)!;
        Assert.IsNotNull(row);
        Assert.IsNotNull(e.T.PropertyRowOf(target.Properties.Position), "筛选里原有的属性保留");
        Assert.IsTrue(row.Top >= e.T.ScrollY && row.Bottom <= e.T.ScrollY + e.T.ViewportHeight);
        Assert.IsEmpty(e.T.Selection.Keyframes, "属性表达式: 不选关键帧");
        CollectionAssert.Contains(hostCalls, nameof(ITimelineHost.EditExpression), "打开表达式编辑框");
    }

    [TestMethod]
    public void Navigate_NoteKeyframeExpression_SelectsNoteAndOpensEditor()
    {
        var e = Create();
        var note = new Note(NoteKind.Tap, TimeRef.Ms(3000));
        e.S.Execute(new AddNotesCommand([(e.Line, note)]));
        var pos = note.Properties.Position;
        var k = new Keyframe<Core.Mathematics.Vec2>(TimeRef.Ms(2500), default);
        k = k.WithExpression(false, "nope(");
        AddKeyframes(e.S, pos, k);
        var problem = e.P.Problems.Single();
        Assert.AreEqual(ProblemSource.KeyframeExpression, problem.Source);

        KeyframeExpressionEdit? edit = null;
        Fakes.HostOf(e.T).OnEditKeyframeExpression = x => edit = x;
        Assert.IsTrue(e.Vm.NavigateTo(problem));
        CollectionAssert.AreEqual(new[] { note }, e.T.Notes.Items.ToList(), "选中 note");
        CollectionAssert.AreEquivalent(new[] { new KeyframeRef(pos, k) }, e.T.Selection.Keyframes.ToList());
        Assert.AreEqual(2500, e.T.Playhead.Ms);
        Assert.IsNotNull(e.T.PropertyRowOf(pos), "note 的属性行显示出来");
        Assert.IsNotNull(edit);
        Assert.AreSame(k, edit.Keyframe);
        Assert.IsFalse(edit.InSlot);
    }

    [TestMethod]
    public void TempoFallback_IsShownNavigableAndClearsWhenRepaired()
    {
        var e = Create();
        var map = e.S.Chart.Tempo;
        var key = new TempoKeyframe(TimeRef.Beat(1), 150) { Easing = Easing.Linear };
        e.S.Execute(new SetTempoCommand(map, 120, [key, new(TimeRef.Beat(5), 0)], "减速"));
        var warning = e.P.Problems.Single(p => p.Source == ProblemSource.Tempo);
        Assert.IsTrue(warning.IsWarning);
        Assert.IsTrue(e.Vm.NavigateTo(warning));
        Assert.AreEqual(500, e.T.Playhead.Ms);
        e.T.BpmRampActions(map.Ramps.Single()).Single(a => a.Header == "按秒缓动").Execute!();
        Assert.IsFalse(e.P.Problems.Any(p => p.Source == ProblemSource.Tempo));
    }

    [TestMethod]
    public void Navigate_BpmEasing_ExpandsAudio()
    {
        var e = Create();
        e.S.Metadata.AudioTrackExpanded = false;
        e.S.NotifyViewStateChanged();
        var tempo = e.S.Chart.TempoProperty;
        var a = new TempoKeyframe(TimeRef.Beat(4), 120) { Easing = new MathEasing("x +", 0, 1) };
        var b = new TempoKeyframe(TimeRef.Beat(8), 180);
        e.S.Execute(new KeyframesCommand("BPM", [new KeyframeChange(tempo, null, a), new KeyframeChange(tempo, null, b)]));
        var problem = e.P.Problems.Single();
        Assert.IsNull(problem.Location.Line);
        StringAssert.StartsWith(problem.LocationText, "BPM · ");

        Assert.IsTrue(e.Vm.NavigateTo(problem));
        Assert.IsTrue(e.T.IsAudioExpanded);
        Assert.IsNotNull(e.T.PropertyRowOf(tempo));
        Assert.AreEqual(e.S.Chart.Rulers.ToMs(TimeRef.Beat(4)), e.T.Playhead.Ms, 1e-9);
        Assert.IsTrue(e.Easing.HasCustomError, "非法的公式载入缓动面板, 面板上显示错误");
    }

    [TestMethod]
    public void Navigate_StaleProblem_StillReachesProperty()
    {
        var e = Create(new ManualScheduler());
        e.P.Refresh();
        var rot = e.Line.Properties.Rotation;
        var a = new Keyframe<double>(TimeRef.Ms(0), 0) { Easing = Sine };
        var b = new Keyframe<double>(TimeRef.Ms(1000), 90);
        AddKeyframes(e.S, rot, a, b);
        e.P.Refresh();
        var problem = e.P.Problems.Single();
        // 关键帧改了 (还没重查): 跳到属性, 不选关键帧
        Replace(e.S, rot, a, a with { Time = TimeRef.Ms(200) });
        Assert.IsTrue(e.Vm.NavigateTo(problem));
        Assert.IsNotNull(e.T.PropertyRowOf(rot));
        Assert.IsEmpty(e.T.Selection.Keyframes);

        // 判定线删掉了: 什么都不做
        var line = e.Line;
        e.S.Execute(new AddLineCommand(e.S.Chart, new JudgeLine { Name = "other" }));
        e.S.Execute(new RemoveLineCommand(e.S.Chart, line));
        Assert.IsFalse(e.Vm.NavigateTo(problem));
    }
}
