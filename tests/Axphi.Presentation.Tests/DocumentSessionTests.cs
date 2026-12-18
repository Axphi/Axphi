using Axphi.Core.History;
using Axphi.Core.Model;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Timeline;

namespace Axphi.Presentation.Tests;

[TestClass]
public sealed class DocumentSessionTests
{
    private static SetValueCommand<string> Rename(DocumentSession s, string name) =>
        new("改名", s.Chart.Info, "name", v => s.Chart.Info.SongName = v, s.Chart.Info.SongName, name);

    [TestMethod]
    public void NewSession_HasOneLineAndIsClean()
    {
        var s = new DocumentSession();
        Assert.HasCount(1, s.Chart.Lines);
        Assert.IsFalse(s.IsDirty);
        Assert.AreEqual("未命名", s.DisplayName);
    }

    [TestMethod]
    public void Dirty_FollowsUndoBackToSavePoint()
    {
        var dir = Path.Combine(Path.GetTempPath(), "axphi-pt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var s = new DocumentSession();
            s.Execute(Rename(s, "a"));
            Assert.IsTrue(s.IsDirty);

            s.Save(Path.Combine(dir, "x.axp"));
            Assert.IsFalse(s.IsDirty);
            Assert.AreEqual("x", s.DisplayName);

            s.Execute(Rename(s, "b"));
            Assert.IsTrue(s.IsDirty);
            s.History.Undo();
            Assert.IsFalse(s.IsDirty); // 回到保存点
            s.History.Undo();
            Assert.IsTrue(s.IsDirty);  // 越过保存点
            s.History.Redo();
            Assert.IsFalse(s.IsDirty);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [TestMethod]
    public void UndoAfterNewEdit_StaysDirty()
    {
        // 保存 → 撤销 → 新的修改: 栈顶虽然换了, 但内容已和保存时不同
        var s = new DocumentSession();
        s.Execute(Rename(s, "a"));
        var dir = Path.Combine(Path.GetTempPath(), "axphi-pt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            s.Save(Path.Combine(dir, "x.axp"));
            s.History.Undo();
            s.Execute(Rename(s, "c"));
            Assert.IsTrue(s.IsDirty);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [TestMethod]
    public void ChartChanged_FiresDuringTransactions()
    {
        var s = new DocumentSession();
        int n = 0;
        s.ChartChanged += (_, _) => n++;
        var tx = s.BeginTransaction("拖动");
        s.Execute(Rename(s, "a"));
        s.Execute(Rename(s, "b"));
        tx.Commit();
        Assert.AreEqual(2, n);
    }

    [TestMethod]
    public void ViewStateChanges_DoNotRaiseChartChanged()
    {
        var s = new DocumentSession();
        var t = Fakes.CreateTimeline(s);
        int chart = 0, model = 0, view = 0, redraws = 0;
        s.ChartChanged += (_, _) => chart++;
        s.ModelChanged += (_, _) => model++;
        s.ViewStateChanged += (_, _) => view++;
        t.Invalidated += (_, _) => redraws++;

        // 时间线自己的展开 / 折叠: 直接重画, 不经过会话
        t.ToggleExpand(t.Rows.OfType<LineRow>().First());
        t.ExpandAudio();
        Assert.AreEqual(0, view);
        Assert.IsGreaterThan(0, redraws);

        // 音频行的锁定、音量 (别处改的界面状态): 时间线重画
        redraws = 0;
        t.Audio.ToggleLock();
        t.Audio.SetVolume(0.5);
        Assert.AreEqual(2, view);
        Assert.IsGreaterThanOrEqualTo(2, redraws);

        Assert.AreEqual(0, chart, "界面状态不算谱面修改");
        Assert.AreEqual(0, model);
        Assert.IsFalse(s.IsDirty);
    }

    [TestMethod]
    public void OpenReplacesProjectAndResetsHistory()
    {
        var dir = Path.Combine(Path.GetTempPath(), "axphi-pt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var s = new DocumentSession();
            s.Execute(Rename(s, "saved"));
            string path = Path.Combine(dir, "y.axp");
            s.Save(path);

            var t = new DocumentSession();
            bool replaced = false;
            t.DocumentReplaced += (_, _) => replaced = true;
            t.Execute(Rename(t, "temp"));
            t.Open(path);
            Assert.IsTrue(replaced);
            Assert.AreEqual("saved", t.Chart.Info.SongName);
            Assert.IsFalse(t.History.CanUndo);
            Assert.IsFalse(t.IsDirty);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
