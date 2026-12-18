using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Input;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

/// <summary>
/// 时间线面板: 拍号点的删除与右键菜单、拍号行的 ◇、音频行默认展开、滚轮、滚动/缩放范围、吸附目标、刻度步进、A P S R T、Alt+单击双向关键帧
/// (视口 1000 宽, 0.1 px/ms, 从 0 开始: x = ms / 10, 120 BPM: 1 拍 = 500ms = 50px)。
/// </summary>
[TestClass]
public sealed class TimelinePanelTests
{
    private static (DocumentSession S, TimelineViewModel T) Create()
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s, new FakeAudioEngine(), new ManualTime());
        t.SetViewport(1000, 400);
        t.PxPerMs = 0.1;
        t.ScrollTo(ms: 0, y: 0);
        return (s, t);
    }

    private static double CenterY(TimelineViewModel t, TimelineRow row) => row.Top + row.Height / 2 - t.ScrollY;

    private static MeterRow MeterRowOf(TimelineViewModel t) => t.Rows.OfType<MeterRow>().Single();

    private static JudgeLine AddLine(DocumentSession s, string name)
    {
        var line = new JudgeLine { Name = name };
        s.Chart.AddLine(line);
        s.NotifyViewStateChanged();
        return line;
    }

    /// <summary>判定线 <paramref name="line"/> 显示的属性行 Id。</summary>
    private static string[] Shown(TimelineViewModel t, JudgeLine line) =>
        t.Rows.OfType<PropertyRow>().Where(r => ReferenceEquals(r.Owner, line) && r.NoteOwner is null).Select(r => r.Id).ToArray();

    private static readonly string[] AllLineProps = ["anchor", "position", "scale", "rotation", "opacity", "speed"];

    // ================= 1. 第 0 拍的拍号点不能删, 也不会删掉选中的图层 =================

    [TestMethod]
    public void FirstMeterPoint_RightClickDelete_DisabledAndDoesNotDeleteSelectedLayer()
    {
        var (s, t) = Create();
        var line = s.Chart.Lines[0];
        t.Selection.SelectLine(line, toggle: false);
        double y = CenterY(t, MeterRowOf(t));

        var actions = t.MeterPointContextActions(0, y)!; // 第 0 拍的拍号点
        CollectionAssert.AreEqual(new[] { 0.0 }, t.SelectedMeterBeats.ToArray());
        var delete = actions.First(a => a.Header.StartsWith("删除拍号点", StringComparison.Ordinal));
        Assert.IsFalse(delete.IsEnabled, "第 0 拍的拍号点不能删除");
        Assert.IsFalse(t.DeleteSelectionCommand.CanExecute(null), "选中的是拍号点: Delete 不会转而删图层");

        // 即使强行执行也什么都不删
        delete.Execute!();
        t.DeleteSelectionCommand.Execute(null);
        Assert.HasCount(1, s.Chart.Lines);
        Assert.HasCount(1, s.Chart.Meters.Points);
        Assert.IsTrue(t.Selection.IsLineSelected(line));

        // 不选拍号点时, Delete 照常删图层
        t.Selection.ClearKeyframes();
        Assert.IsTrue(t.DeleteSelectionCommand.CanExecute(null));
    }

    [TestMethod]
    public void MeterPointSelectedWithLayer_DeleteRemovesOnlyThePoint()
    {
        var (s, t) = Create();
        Assert.IsTrue(t.SetMeterAtBar(2, new TimeSignature(3, 4))); // 第 8 拍 = 4000ms
        t.Selection.SelectLine(s.Chart.Lines[0], toggle: false);
        var actions = t.MeterPointContextActions(400, CenterY(t, MeterRowOf(t)))!;
        actions.First(a => a.Header == "删除拍号点").Execute!();
        Assert.HasCount(1, s.Chart.Meters.Points);
        Assert.HasCount(1, s.Chart.Lines, "图层还在");
        s.History.Undo();
        Assert.HasCount(2, s.Chart.Meters.Points);
    }

    // ================= 2. 拍号的右键菜单只有拍号相关的项 =================

    [TestMethod]
    public void MeterMenus_HaveOnlyMeterItems_LayerMenuUnchanged()
    {
        var (s, t) = Create();
        string[] layerItems = ["新建判定线", "新建线组", "重命名", "删除", "编组", "解散线组"];
        var point = t.MeterPointContextActions(0, CenterY(t, MeterRowOf(t)))!.Select(a => a.Header).ToList();
        Assert.IsFalse(point.Intersect(layerItems).Any(), string.Join(", ", point));
        Assert.IsTrue(point.Any(h => h.Contains("起的拍号")), "拍号子菜单");
        Assert.IsTrue(point.Any(h => h.Contains("变成连音")), "连音");

        // 轨道头的拍号行
        var header = t.HeaderContextActions(60, CenterY(t, MeterRowOf(t))).Select(a => a.Header).ToList();
        Assert.IsFalse(header.Intersect(layerItems).Any(), string.Join(", ", header));
        Assert.IsTrue(header.Any(h => h.Contains("起的拍号")));

        // 判定线行照旧是图层菜单
        var lineRow = t.Rows.OfType<LineRow>().First();
        var layer = t.HeaderContextActions(60, CenterY(t, lineRow)).Select(a => a.Header).ToList();
        CollectionAssert.IsSubsetOf(layerItems, layer);
    }

    // ================= 3. 拍号行的 ◇ =================

    [TestMethod]
    public void MeterDiamond_AtStart_AddsPointAtNextBar_ClickAgainRemoves()
    {
        var (s, t) = Create();
        var row = MeterRowOf(t);
        double diamondX = t.Layout.NavX + HeaderLayout.NavButtonWidth * 1.5;
        Assert.AreEqual(HeaderZone.KeyframeToggle, t.HitTestHeader(diamondX, CenterY(t, row)).Zone);
        t.Playhead.Ms = 500; // 第 1 拍: 就加在游标处 (不再取到小节线), 第 1 小节被截短成 1 拍

        t.HeaderPointerPressed(diamondX, CenterY(t, row), InputModifiers.None, PointerButton.Left, 1);
        t.HeaderPointerReleased(diamondX, CenterY(t, row), InputModifiers.None);
        CollectionAssert.AreEqual(new[] { 0.0, 1 }, s.Chart.Meters.PointBeats.ToArray());
        Assert.AreEqual(TimeSignature.Common, s.Chart.Meters.Points[1].Signature, "沿用生效的拍号");
        Assert.AreEqual(500, t.Playhead.Ms, 1e-9, "游标就在新拍号点上");
        Assert.AreEqual(1, t.MeterPointAtPlayhead());
        Assert.AreEqual(1, s.Chart.Meters.Bar(0).Length);

        // 再按一次: 删掉 (同关键帧的 ◇)
        t.HeaderPointerPressed(diamondX, CenterY(t, row), InputModifiers.None, PointerButton.Left, 1);
        t.HeaderPointerReleased(diamondX, CenterY(t, row), InputModifiers.None);
        Assert.HasCount(1, s.Chart.Meters.Points);

        // 游标在第 0 拍的拍号点上 (新工程的默认情况): 基础拍号不能删, 加在下一小节
        t.Playhead.Ms = 0;
        Assert.AreEqual(0, t.MeterPointAtPlayhead());
        Assert.IsTrue(t.HeaderContextActions(60, CenterY(t, row)).Any(a => a.Header == "在下一小节添加拍号点"));
        t.ToggleMeterAtPlayhead();
        CollectionAssert.AreEqual(new[] { 0.0, 4 }, s.Chart.Meters.PointBeats.ToArray());
        Assert.AreEqual(2000, t.Playhead.Ms, 1e-9);
    }

    [TestMethod]
    public void MeterDiamond_ThenTypeSignature_ChangesTheNewPoint()
    {
        var (s, t) = Create();
        t.Playhead.Ms = 5625; // 第 11.25 拍: 就加在这里 (第 3 小节被截短成 3.25 拍)
        t.ToggleMeterAtPlayhead();
        Assert.AreEqual(5625, t.Playhead.Ms, 1e-9);
        Assert.IsTrue(t.TrySetMeterFromText("6/8"));
        CollectionAssert.AreEqual(new[] { new MeterPoint(0, TimeSignature.Common), new MeterPoint(11.25, new TimeSignature(6, 8)) },
            s.Chart.Meters.Points.ToArray());
    }

    // ================= 4. 音频行默认展开 =================

    [TestMethod]
    public void AudioRow_ExpandedForNewAndImported_SavedProjectKeepsItsState()
    {
        var (s, t) = Create();
        Assert.IsTrue(t.IsAudioExpanded);
        Assert.IsNotNull(t.Rows.OfType<MeterRow>().SingleOrDefault());
        Assert.IsTrue(t.Rows.OfType<PropertyRow>().Any(r => r.Id == TimelineViewModel.BpmRowId));

        t.ToggleExpand(t.Rows.OfType<AudioRow>().Single());
        Assert.IsFalse(t.IsAudioExpanded);
        s.New();
        Assert.IsTrue(t.IsAudioExpanded, "新建");

        // 导入 (官谱、RPE、旧版工程) 的工程里记着折叠也展开
        s.OpenImported(new Project { Metadata = { AudioTrackExpanded = false } }, "x");
        Assert.IsTrue(t.IsAudioExpanded, "导入");
        Assert.IsInstanceOfType<MeterRow>(t.Rows[3]);

        // 保存过的工程: 打开时保持保存时的展开 / 折叠
        string dir = Path.Combine(Path.GetTempPath(), "axphi-audiorow-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string collapsed = Path.Combine(dir, "collapsed.axp"), expanded = Path.Combine(dir, "expanded.axp");
            t.ToggleExpand(t.Rows.OfType<AudioRow>().Single());
            s.Save(collapsed);
            t.ToggleExpand(t.Rows.OfType<AudioRow>().Single());
            s.Save(expanded);

            s.Open(collapsed);
            Assert.IsFalse(t.IsAudioExpanded, "保存时折叠着: 打开后仍折叠");
            Assert.IsFalse(t.Rows.OfType<MeterRow>().Any(), "拍号行藏在折叠的音频行里");
            s.Open(expanded);
            Assert.IsTrue(t.IsAudioExpanded, "保存时展开着: 打开后展开");
            Assert.IsInstanceOfType<MeterRow>(t.Rows[3]);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // ================= 5. 滚轮 =================

    [TestMethod]
    public void Wheel_CtrlIgnored_AltZooms_ShiftScrolls_PlainScrollsVertically()
    {
        var (s, t) = Create();
        for (int i = 0; i < 20; i++) AddLine(s, "L" + i); // 能纵向滚动
        // Ctrl (macOS 上 ⌘) 没有特殊作用: 当作没按, 在关键帧区域、时间尺、轨道头上都一样, 和别的修饰键一起按也一样
        foreach (var mods in new[] { InputModifiers.None, InputModifiers.Shift, InputModifiers.Alt })
            foreach (bool ruler in new[] { false, true })
                foreach (var (dx, dy) in new[] { (0.0, -1.0), (-1.0, 0.0), (0.0, 2.0) })
                {
                    (double PxPerMs, double Ms, double Y) After(InputModifiers m)
                    {
                        t.PxPerMs = 0.1;
                        t.ScrollTo(ms: 3000, y: 50);
                        t.Wheel(500, dx, dy, m, overRuler: ruler);
                        return (t.PxPerMs, t.ScrollMs, t.ScrollY);
                    }
                    var plain = After(mods);
                    var ctrl = After(mods | InputModifiers.Ctrl);
                    Assert.AreEqual(plain, ctrl, $"Ctrl+{mods} = {mods} (时间尺上: {ruler}, 滚动 {dx}, {dy})");
                }
        t.PxPerMs = 0.1;
        t.ScrollTo(ms: 3000, y: 50);
        t.Wheel(500, 0, -1, InputModifiers.Ctrl, overRuler: false);
        Assert.IsGreaterThan(50, t.ScrollY, "Ctrl+滚轮: 和不按一样纵向滚动");
        Assert.AreEqual(0.1, t.PxPerMs, 1e-12, "Ctrl+滚轮不缩放");
        t.ScrollTo(ms: 3000, y: 50);
        t.Wheel(500, 0, -1, InputModifiers.None, overRuler: false);
        Assert.IsGreaterThan(50, t.ScrollY, "不按修饰键: 纵向滚动");
        t.ScrollTo(ms: 0, y: 0);

        t.Wheel(500, 0, -1, InputModifiers.Shift, overRuler: false);
        Assert.AreEqual(600, t.ScrollMs, 1e-9, "Shift+向下滚 = 往后");
        t.Wheel(500, 0, 1, InputModifiers.Shift, overRuler: false);
        Assert.AreEqual(0, t.ScrollMs, 1e-9);

        double anchor = t.XToMs(500);
        t.Wheel(500, 0, 1, InputModifiers.Alt, overRuler: false);
        Assert.AreEqual(0.12, t.PxPerMs, 1e-12, "Alt 以指针处为中心缩放");
        Assert.AreEqual(anchor, t.XToMs(500), 1e-6);

        // 时间尺上不按修饰键也缩放; Shift 在时间尺上横向滚动 (同 AE)
        t.Wheel(500, 0, -1, InputModifiers.None, overRuler: true);
        Assert.AreEqual(0.1, t.PxPerMs, 1e-9);
        double before = t.ScrollMs;
        t.Wheel(500, 0, -1, InputModifiers.Shift, overRuler: true);
        Assert.AreEqual(0.1, t.PxPerMs, 1e-9);
        Assert.IsGreaterThan(before, t.ScrollMs);

        // macOS 把 Shift+滚轮变成横向滚动 (只有 deltaX)
        before = t.ScrollMs;
        t.Wheel(500, -1, 0, InputModifiers.Shift, overRuler: false);
        Assert.AreEqual(before + 600, t.ScrollMs, 1e-9);
    }

    // ================= 6. 横向滚动 / 缩放范围 =================

    [TestMethod]
    public void ScrollRange_UntilCompositionEndReachesLeftEdge_ZoomOutClamped()
    {
        var (s, t) = Create();
        s.Chart.Duration = TimeRef.Ms(8000);
        s.MarkDirty();

        // 横向能滚到合成结尾停在左边缘附近 (留 40 像素)
        t.ScrollTo(ms: 1e9);
        Assert.AreEqual(8000 - TimelineViewModel.EndScrollMarginPx / 0.1, t.ScrollMs, 1e-9);
        Assert.AreEqual(t.MaxScrollMs, t.ScrollMs, 1e-9);
        Assert.AreEqual(TimelineViewModel.EndScrollMarginPx, t.MsToX(8000), 1e-9);
        // 滚轮、自动滚动走同一个范围
        t.ScrollTo(ms: 0);
        for (int i = 0; i < 50; i++) t.Wheel(500, 0, -5, InputModifiers.Shift, overRuler: false);
        Assert.AreEqual(t.MaxScrollMs, t.ScrollMs, 1e-9);

        // 缩小最多到整个合成 (连同开头前 2 秒空白) 占可见区域的 1/1.25
        for (int i = 0; i < 50; i++) t.Wheel(500, 0, -3, InputModifiers.Alt, overRuler: false);
        double min = 1000 / ((8000 + 2000) * TimelineViewModel.ZoomOutSlack);
        Assert.AreEqual(min, t.PxPerMs, 1e-12);
        Assert.AreEqual(min, t.MinZoomPxPerMs, 1e-12);
        Assert.IsLessThanOrEqualTo(t.MaxScrollMs + 1e-9, t.ScrollMs);
        t.ZoomOutCommand.Execute(null);
        Assert.AreEqual(min, t.PxPerMs, 1e-12, "菜单 / 快捷键缩小也一样");

        // 已经比下限小 (例如合成变长了, 或打开的工程记着更小的缩放): 缩小不动, 也不会反过来放大
        t.PxPerMs = min / 2;
        t.ZoomAt(1 / 1.2, 500);
        Assert.AreEqual(min / 2, t.PxPerMs, 1e-12);
        t.ZoomAt(1.2, 500);
        Assert.AreEqual(min / 2 * 1.2, t.PxPerMs, 1e-12);
    }

    // ================= 7. 吸附: 工作区、合成结尾、所有关键帧 =================

    [TestMethod]
    public void WorkAreaEnd_SnapsToCompositionEnd()
    {
        var (s, t) = Create();
        s.Chart.Duration = TimeRef.Ms(7930); // 不在网格上 (网格 1/4 拍 = 125ms: 7875、8000)
        s.Metadata.WorkAreaEnd = TimeRef.Ms(6000);
        s.MarkDirty();
        // Fakes 里"一直吸附"打开着: 不按 Shift = 吸附
        t.RulerPointerPressed(600, InputModifiers.None, onWorkAreaBar: true);
        t.RulerPointerMoved(791, InputModifiers.None); // 7910ms: 网格 7875 差 3.5px, 合成结尾差 2px
        t.RulerPointerReleased();
        Assert.AreEqual(TimeRef.Ms(7930), s.Metadata.WorkAreaEnd);
    }

    [TestMethod]
    public void CompositionEnd_SnapsToWorkAreaEnd_AndPlayheadSnapsToBoth()
    {
        var (s, t) = Create();
        s.Chart.Duration = TimeRef.Ms(7930);
        s.Metadata.WorkAreaStart = TimeRef.Ms(1030);
        s.Metadata.WorkAreaEnd = TimeRef.Ms(6060);
        s.MarkDirty();

        // 游标 Shift 拖动: 吸附工作区两端和合成结尾
        t.RulerPointerPressed(105, InputModifiers.Shift);
        Assert.AreEqual(1030, t.Playhead.Ms, 1e-9);
        t.RulerPointerMoved(604, InputModifiers.Shift);
        Assert.AreEqual(6060, t.Playhead.Ms, 1e-9);
        t.RulerPointerMoved(790, InputModifiers.Shift);
        Assert.AreEqual(7930, t.Playhead.Ms, 1e-9);
        t.RulerPointerReleased();

        // 拖合成结尾: 吸附工作区终点
        const double y = 300;
        Assert.IsTrue(t.HitTestDurationEnd(793, y));
        t.GraphPointerPressed(793, y, InputModifiers.None, PointerButton.Left, 1);
        t.GraphPointerMoved(700, y, InputModifiers.None);
        t.GraphPointerMoved(608, y, InputModifiers.None); // 6080ms: 网格 6125 差 4.5px, 工作区终点差 2px
        t.GraphPointerReleased(608, y, InputModifiers.None);
        Assert.AreEqual(6060, t.DurationMs, 1e-9);
    }

    [TestMethod]
    public void SnapTargets_IncludeKeyframesOfCollapsedLinesAndGroups()
    {
        var (s, t) = Create();
        var a = s.Chart.Lines[0];
        var b = AddLine(s, "B");
        // b 放进折叠的线组里, a 展开但只显示位置 (P): 旋转、不透明度的关键帧都看不见
        var group = new LineGroup { Name = "G" };
        s.Execute(new AddGroupCommand(s.Chart.Layout, group, 0));
        s.Execute(new MoveTrackNodeCommand(s.Chart.Layout.FindTrack(b.Id)!, group, 0));
        group.IsExpanded = false;
        a.Properties.Rotation.Add(new Keyframe<double>(TimeRef.Ms(2900), 1));
        b.Properties.Opacity.Add(new Keyframe<double>(TimeRef.Ms(4410), 0.5));
        s.MarkDirty();
        t.Selection.ClearLayers();
        t.RevealProperty("position", additive: false);
        Assert.IsFalse(t.Rows.OfType<LineRow>().Any(r => ReferenceEquals(r.Line, b)), "b 在折叠的线组里");
        Assert.IsFalse(t.Rows.OfType<PropertyRow>().Any(r => r.Id is "rotation" or "opacity"));

        var targets = t.CollectSnapTargets();
        CollectionAssert.Contains(targets, TimeRef.Ms(2900));
        CollectionAssert.Contains(targets, TimeRef.Ms(4410));
        Assert.AreEqual(targets.Count, targets.Distinct().Count(), "去重");

        t.RulerPointerPressed(288.5, InputModifiers.Shift);
        Assert.AreEqual(2900, t.Playhead.Ms, 1e-9);
        t.RulerPointerMoved(443, InputModifiers.Shift);
        Assert.AreEqual(4410, t.Playhead.Ms, 1e-9);
        t.RulerPointerReleased();
    }

    // ================= 8. 刻度步进 =================

    [TestMethod]
    public void JumpTicks_MovesPreferenceCountOfGridUnits_Default16_ClampedToComposition()
    {
        var (_, t) = Create(); // 吸附细分 1/4 拍 = 125ms
        Assert.AreEqual(16, t.ShiftStepTicks, "默认 16 个刻度");
        Assert.AreEqual("往前 16 个刻度", t.JumpBackTicksHeader);
        t.JumpForwardTicksCommand.Execute(null);
        Assert.AreEqual(2000, t.Playhead.Ms, 1e-9);
        t.Playhead.Ms = 2050; // 不在刻度上: 第一步先落到 2000
        t.JumpBackTicksCommand.Execute(null);
        Assert.AreEqual(125, t.Playhead.Ms, 1e-9);
        t.JumpBackTicksCommand.Execute(null);
        Assert.AreEqual(0, t.Playhead.Ms, 1e-9, "不超出开头");
        t.PreviousTickCommand.Execute(null);
        Assert.AreEqual(0, t.Playhead.Ms, 1e-9);
        t.Playhead.Ms = t.DurationMs;
        t.JumpForwardTicksCommand.Execute(null);
        Assert.AreEqual(t.DurationMs, t.Playhead.Ms, 1e-9, "不超出合成结尾");

        // 改设置: 立即生效, 菜单文字跟着变; 超出 2~256 夹住
        var changed = new List<string?>();
        t.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        t.Preferences.ShiftStepTicks = 4;
        CollectionAssert.Contains(changed, nameof(TimelineViewModel.JumpForwardTicksHeader));
        Assert.AreEqual("往后 4 个刻度", t.JumpForwardTicksHeader);
        t.Playhead.Ms = 0;
        t.JumpForwardTicksCommand.Execute(null);
        Assert.AreEqual(500, t.Playhead.Ms, 1e-9);
        t.Preferences.ShiftStepTicks = 1;
        Assert.AreEqual(2, t.ShiftStepTicks);
        t.Preferences.ShiftStepTicks = 100000;
        Assert.AreEqual(256, t.ShiftStepTicks);
    }

    // ================= 9. A P S R T =================

    [TestMethod]
    public void RevealProperty_SoloThenAgainCollapses_NoSelectionAllLayers()
    {
        var (s, t) = Create();
        var a = s.Chart.Lines[0];
        var b = AddLine(s, "B");
        t.Selection.ClearLayers();

        t.RevealProperty("position", additive: false);
        CollectionAssert.AreEqual(new[] { "position" }, Shown(t, a));
        CollectionAssert.AreEqual(new[] { "position" }, Shown(t, b), "没选图层时作用于所有判定线 (同 AE)");
        Assert.IsFalse(t.Rows.OfType<NoteRow>().Any(), "只显示属性");

        // 换一个: 只显示它
        t.RevealProperty("rotation", additive: false);
        CollectionAssert.AreEqual(new[] { "rotation" }, Shown(t, a));

        // 同一个再按一次: 折叠
        t.RevealProperty("rotation", additive: false);
        Assert.IsFalse(t.IsLineExpanded(a));
        Assert.IsFalse(t.IsLineExpanded(b));
        Assert.IsFalse(t.IsRevealFiltered(a));
    }

    [TestMethod]
    public void RevealProperty_ShiftAddsAndRemoves_SelectedLayersOnly()
    {
        var (s, t) = Create();
        var a = s.Chart.Lines[0];
        var b = AddLine(s, "B");
        t.Selection.SelectLine(a, toggle: false);

        t.RevealProperty("scale", additive: true); // 折叠着的线: 加入 = 只显示它
        CollectionAssert.AreEqual(new[] { "scale" }, Shown(t, a));
        Assert.IsFalse(t.IsLineExpanded(b), "只作用于选中的图层");

        t.RevealProperty("rotation", additive: true);
        CollectionAssert.AreEqual(new[] { "scale", "rotation" }, Shown(t, a), "按属性的固定顺序显示");
        t.RevealProperty("scale", additive: true);
        CollectionAssert.AreEqual(new[] { "rotation" }, Shown(t, a));
        t.RevealProperty("rotation", additive: true);
        Assert.IsFalse(t.IsLineExpanded(a), "一个都不剩: 折叠");

        // 展开着、没筛选 (显示全部): Shift+P 把位置移出
        t.ToggleExpand(t.Rows.OfType<LineRow>().First(r => ReferenceEquals(r.Line, a)));
        CollectionAssert.AreEqual(AllLineProps, Shown(t, a));
        t.RevealProperty("position", additive: true);
        CollectionAssert.AreEqual(AllLineProps.Where(p => p != "position").ToArray(), Shown(t, a));

        // 点小三角清除筛选 (同 U)
        t.ToggleExpand(t.Rows.OfType<LineRow>().First(r => ReferenceEquals(r.Line, a)));
        Assert.IsFalse(t.IsRevealFiltered(a));
    }

    // ================= 10. Alt+单击关键帧: 双向 ↔ 普通 =================

    [TestMethod]
    public void AltClickKeyframe_TogglesSplit_SelectsOnlyIt_Undoable()
    {
        var (s, t) = Create();
        var rot = s.Chart.Lines[0].Properties.Rotation;
        rot.Add(new Keyframe<double>(TimeRef.Ms(1000), 10));
        rot.Add(new Keyframe<double>(TimeRef.Ms(3000), 20));
        s.MarkDirty();
        t.RevealProperty("rotation", additive: false);
        var row = t.Rows.OfType<PropertyRow>().Single(r => r.Id == "rotation");
        double y = CenterY(t, row);

        t.GraphPointerPressed(300, y, InputModifiers.None, PointerButton.Left, 1); // 先选中另一个
        t.GraphPointerReleased(300, y, InputModifiers.None);

        t.GraphPointerPressed(100, y, InputModifiers.Alt, PointerButton.Left, 1);
        t.GraphPointerMoved(140, y, InputModifiers.Alt); // 不会拖动
        t.GraphPointerReleased(140, y, InputModifiers.Alt);
        var k = rot.Keyframes[0];
        Assert.IsTrue(k.IsSplit);
        Assert.AreEqual(10.0, k.InValue, "进入值取它现在的值");
        Assert.AreEqual(1000, s.Chart.Rulers.ToMs(k.Time), 1e-9, "没有被拖走");
        Assert.HasCount(1, t.Selection.Keyframes);
        Assert.AreSame(k, t.Selection.Keyframes.Single().Keyframe);
        Assert.IsFalse(rot.Keyframes[1].IsSplit);

        t.GraphPointerPressed(100, y, InputModifiers.Alt, PointerButton.Left, 1);
        t.GraphPointerReleased(100, y, InputModifiers.Alt);
        Assert.IsFalse(rot.Keyframes[0].IsSplit, "再 Alt+单击: 转回普通");

        s.History.Undo();
        Assert.IsTrue(rot.Keyframes[0].IsSplit);
        s.History.Undo();
        Assert.IsFalse(rot.Keyframes[0].IsSplit);

        // Ctrl / Shift 照旧是选择, 不改关键帧
        t.GraphPointerPressed(300, y, InputModifiers.Ctrl, PointerButton.Left, 1);
        t.GraphPointerReleased(300, y, InputModifiers.Ctrl);
        Assert.IsFalse(rot.Keyframes[1].IsSplit);
    }

    [TestMethod]
    public void AltClickSelectedKeyframe_ConvertsAllSelected_ToClickedOnesTarget_OneUndo_SelectionKept()
    {
        var (s, t) = Create();
        var line = s.Chart.Lines[0];
        var rot = line.Properties.Rotation;
        var pos = line.Properties.Position;
        rot.Add(new Keyframe<double>(TimeRef.Ms(1000), 10));
        rot.Add(new Keyframe<double>(TimeRef.Ms(3000), 20) { InValue = 5 }); // 已经是双向的
        rot.Add(new Keyframe<double>(TimeRef.Ms(5000), 30));             // 不选
        pos.Add(new Keyframe<Core.Mathematics.Vec2>(TimeRef.Ms(2000), new Core.Mathematics.Vec2(1, 2)));
        s.MarkDirty();
        t.RevealProperty("rotation", additive: false);
        t.RevealProperty("position", additive: true);
        double yRot = CenterY(t, t.Rows.OfType<PropertyRow>().Single(r => r.Id == "rotation"));
        double yPos = CenterY(t, t.Rows.OfType<PropertyRow>().Single(r => r.Id == "position"));

        void Click(double x, double y, InputModifiers mods)
        {
            t.GraphPointerPressed(x, y, mods, PointerButton.Left, 1);
            t.GraphPointerReleased(x, y, mods);
        }

        Click(100, yRot, InputModifiers.None);
        Click(300, yRot, InputModifiers.Shift);
        Click(200, yPos, InputModifiers.Shift);
        Assert.HasCount(3, t.Selection.Keyframes);

        // 点的 (1000ms) 是普通的 → 选中的都转成双向 (已经是双向的不动, 没选中的不动), 一步撤销, 选择不变
        Click(100, yRot, InputModifiers.Alt);
        Assert.IsTrue(rot.Keyframes[0].IsSplit);
        Assert.IsTrue(rot.Keyframes[1].IsSplit);
        Assert.AreEqual(5.0, rot.Keyframes[1].InValue, "已经是双向的: 进入值不变");
        Assert.IsTrue(pos.Keyframes[0].IsSplit, "别的属性上选中的也一起转");
        Assert.IsFalse(rot.Keyframes[2].IsSplit, "没选中的不动");
        Assert.HasCount(3, t.Selection.Keyframes, "选择不变");
        Assert.AreEqual("转为双向关键帧", s.History.UndoDescription);

        // 点的 (3000ms) 是双向的 → 选中的都转回普通
        Click(300, yRot, InputModifiers.Alt);
        Assert.IsFalse(rot.Keyframes[0].IsSplit);
        Assert.IsFalse(rot.Keyframes[1].IsSplit);
        Assert.IsFalse(pos.Keyframes[0].IsSplit);
        Assert.HasCount(3, t.Selection.Keyframes);
        Assert.AreEqual("转为普通关键帧", s.History.UndoDescription);

        s.History.Undo(); // 一步撤销回到全是双向
        Assert.IsTrue(rot.Keyframes[0].IsSplit && rot.Keyframes[1].IsSplit && pos.Keyframes[0].IsSplit);
        s.History.Undo();
        Assert.IsFalse(rot.Keyframes[0].IsSplit);
        Assert.IsTrue(rot.Keyframes[1].IsSplit);
        Assert.IsFalse(pos.Keyframes[0].IsSplit);

        // 点没选中的关键帧: 只选中它, 只转它 (原来的做法)
        Click(100, yRot, InputModifiers.None);
        Click(300, yRot, InputModifiers.Shift);
        Click(500, yRot, InputModifiers.Alt);
        Assert.IsTrue(rot.Keyframes[2].IsSplit);
        Assert.IsFalse(rot.Keyframes[0].IsSplit);
        Assert.AreSame(rot.Keyframes[2], t.Selection.Keyframes.Single().Keyframe);
    }
}
