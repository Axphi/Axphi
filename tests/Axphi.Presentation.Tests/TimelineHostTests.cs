using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Input;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

/// <summary>时间线对视图的请求走 <see cref="ITimelineHost"/>: 设了视图就转给它, 没设时忽略; 各种提示走同一个通道。</summary>
[TestClass]
public sealed class TimelineHostTests
{
    private static (DocumentSession S, TimelineViewModel T) Create()
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        t.SetViewport(1000, 400);
        t.ScrollTo(ms: 0, y: 0);
        return (s, t);
    }

    private static double CenterY(TimelineViewModel t, TimelineRow row) => row.Top + row.Height / 2 - t.ScrollY;

    [TestMethod]
    public void WithoutHost_RequestsAreIgnored()
    {
        var (s, t) = Create();
        Assert.IsNull(t.Host);
        var row = t.Rows.OfType<LineRow>().First();
        t.HeaderPointerPressed(t.Layout.NameX(row.Depth) + 5, CenterY(t, row), InputModifiers.None, PointerButton.Left, 2);
        t.HeaderPointerReleased(t.Layout.NameX(row.Depth) + 5, CenterY(t, row), InputModifiers.None);
        t.RequestMeterEdit();
        t.Selection.SelectRuler(RulerId.Beat);
        t.DeleteSelectedRulerCommand.Execute(null);
        Assert.AreEqual("母尺不能删除", t.RulerService.LastNotice, "提示照常记下");
    }

    [TestMethod]
    public void DoubleClickLineName_AsksHostToEditTheName()
    {
        var (_, t) = Create();
        var host = Fakes.HostOf(t);
        var row = t.Rows.OfType<LineRow>().First();
        TimelineRow? edited = null;
        host.OnEditName += r => edited = r;

        t.HeaderPointerPressed(t.Layout.NameX(row.Depth) + 5, CenterY(t, row), InputModifiers.None, PointerButton.Left, 2);

        Assert.AreSame(row, edited);
        CollectionAssert.AreEqual(new[] { nameof(ITimelineHost.EditName) }, host.Calls);
    }

    [TestMethod]
    public void RenameFromContextMenu_GoesToTheSameHostMethod()
    {
        var (_, t) = Create();
        var host = Fakes.HostOf(t);
        var row = t.Rows.OfType<LineRow>().First();
        t.ContextActions(row).Single(a => a.Header == "重命名").Execute!();
        CollectionAssert.AreEqual(new[] { nameof(ITimelineHost.EditName) }, host.Calls);
    }

    [TestMethod]
    public void RulerHintAndParentWarning_ComeThroughOneNoticeChannel()
    {
        var (s, t) = Create();
        var host = Fakes.HostOf(t);

        // 尺子的简短提示
        t.Selection.SelectRuler(RulerId.Beat);
        t.DeleteSelectedRulerCommand.Execute(null);

        // 设置父级时无法完全保持位置: 警告
        var parent = s.Chart.Lines[0];
        parent.Properties.Rotation.InitialValue = 90;
        t.NewLineCommand.Execute(null);
        var child = s.Chart.Lines[1];
        child.Properties.Rotation.ExpressionEnabled = true;
        child.Properties.Rotation.ExpressionText = "time * 10";
        s.MarkDirty();
        t.SetParent(child, parent);

        Assert.HasCount(2, host.Notices, string.Join(" | ", host.Notices));
        Assert.AreEqual(new TimelineNotice("母尺不能删除", NoticeLevel.Hint), host.Notices[0]);
        Assert.AreEqual(NoticeLevel.Warning, host.Notices[1].Level);
        Assert.AreEqual("设置父级", host.Notices[1].Title);
        Assert.AreEqual(t.LastParentWarning, host.Notices[1].Message);
    }

    [TestMethod]
    public void ReplacingTheHost_SendsLaterRequestsToTheNewOne()
    {
        var (_, t) = Create();
        var first = new FakeTimelineHost();
        var second = new FakeTimelineHost();
        t.Host = first;
        t.RequestMeterEdit();
        t.Host = second;
        t.RequestMeterEdit();
        t.Host = null;
        t.RequestMeterEdit();

        CollectionAssert.AreEqual(new[] { nameof(ITimelineHost.ShowPrompt) }, first.Calls);
        CollectionAssert.AreEqual(new[] { nameof(ITimelineHost.ShowPrompt) }, second.Calls);
    }
}
