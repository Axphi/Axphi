using Axphi.Core.Model;
using Axphi.Core.Scene;
using Axphi.Core.Timing;

namespace Axphi.Core.Tests;

[TestClass]
public sealed class GameHudTests
{
    // ================= 进度条 =================

    [TestMethod]
    public void Progress_IsTimeOverDuration_Clamped()
    {
        Assert.AreEqual(0.25, GameHud.Progress(30_000, 120_000), 1e-12);
        Assert.AreEqual(0, GameHud.Progress(-500, 120_000));
        Assert.AreEqual(1, GameHud.Progress(130_000, 120_000));
        Assert.AreEqual(0, GameHud.Progress(1000, 0));
        Assert.AreEqual(0, GameHud.Progress(double.NaN, 1000));
    }

    [TestMethod]
    public void ProgressHead_MatchesOldFormula_At1080p()
    {
        // 旧版: 头的右边缘 = 进度像素 × 1923 / 1920, 头宽 = 画面高 / 360, 条高 = 画面高 / 90
        var l = GameHudLayout.For(0, 0, 1920, 1080);
        Assert.AreEqual(12, l.ProgressHeight, 1e-9);
        Assert.AreEqual(3, l.ProgressHeadWidth, 1e-9);
        foreach (double p in new[] { 0, 0.1, 0.5, 0.987, 1 })
        {
            double oldPixel = 1920 * p;
            var fill = l.ProgressFill(p);
            var head = l.ProgressHead(p);
            Assert.AreEqual(0, fill.X, 1e-9);
            Assert.AreEqual(oldPixel, fill.Width, 1e-9);
            Assert.AreEqual(oldPixel * (1923.0 / 1920.0), head.Right, 1e-9);
            Assert.AreEqual(3, head.Width, 1e-9);
            Assert.AreEqual(12, head.Height, 1e-9);
        }
    }

    [TestMethod]
    public void ProgressHead_HiddenAtBothEnds_FollowsFrameOffset()
    {
        var l = GameHudLayout.For(100, 50, 800, 450);
        Assert.AreEqual(100, l.ProgressHead(0).Right, 1e-9);           // 进度 0: 刚好藏在左边外
        Assert.AreEqual(900, l.ProgressHead(1).X, 1e-9);               // 进度 1: 刚好移出右边
        Assert.AreEqual(50, l.ProgressFill(0.5).Y, 1e-9);
        Assert.AreEqual(400, l.ProgressFill(0.5).Width, 1e-9);
        Assert.AreEqual(800, l.ProgressFill(2).Width, 1e-9);           // 超出范围按 1 算
    }

    // ================= 分数 / 连击 =================

    [TestMethod]
    public void Score_PhigrosFormula()
    {
        Assert.AreEqual(1_000_000, GameHud.Score(100, 0, 100, 100));
        // 900000 × (90 + 0.65 × 10) / 100 + 100000 × 50 / 100 = 868500 + 50000
        Assert.AreEqual(918_500, GameHud.Score(90, 10, 50, 100));
        Assert.AreEqual(0, GameHud.Score(0, 0, 0, 0));
        // 四舍五入: 1e6 / 3 = 333333.33
        Assert.AreEqual(333_333, GameHud.Score(1, 0, 1, 3));
        Assert.AreEqual(666_667, GameHud.Score(2, 0, 2, 3));
    }

    [TestMethod]
    public void AllPerfectScore_IsJudgedShareOfMillion()
    {
        Assert.AreEqual(0, GameHud.AllPerfectScore(0, 105));
        Assert.AreEqual(447_619, GameHud.AllPerfectScore(47, 105));
        Assert.AreEqual(1_000_000, GameHud.AllPerfectScore(105, 105));
        Assert.AreEqual(1_000_000, GameHud.AllPerfectScore(200, 105));
        Assert.AreEqual(0, GameHud.AllPerfectScore(5, 0));
    }

    [TestMethod]
    public void FormatScore_SevenDigitsZeroPadded()
    {
        Assert.AreEqual("0000000", GameHud.FormatScore(0));
        Assert.AreEqual("0447619", GameHud.FormatScore(447_619));
        Assert.AreEqual("1000000", GameHud.FormatScore(1_000_000));
    }

    [TestMethod]
    public void Combo_ShownFromThree()
    {
        Assert.IsFalse(GameHud.ShowsCombo(0));
        Assert.IsFalse(GameHud.ShowsCombo(2));
        Assert.IsTrue(GameHud.ShowsCombo(3));
    }

    [TestMethod]
    public void LevelText_DifficultyAndIntegerLevel()
    {
        Assert.AreEqual("IN Lv.15", GameHud.LevelText("IN", 15.7));
        Assert.AreEqual("AT Lv.16", GameHud.LevelText("AT", 16));
        Assert.AreEqual("SP Lv.?", GameHud.LevelText("SP", 0));
        Assert.AreEqual("Lv.12", GameHud.LevelText("  ", 12.3));
    }

    [TestMethod]
    public void Evaluator_CountsJudgedNotes_HoldAtTail_FakeExcluded()
    {
        var chart = new Chart(120);
        var line = new JudgeLine { Name = "L" };
        chart.AddLine(line);
        line.AddNote(new Note(NoteKind.Tap, TimeRef.Ms(1000)));
        line.AddNote(new Note(NoteKind.Drag, TimeRef.Ms(2000)));
        line.AddNote(new Note(NoteKind.Hold, TimeRef.Ms(1500)) { HoldEnd = TimeRef.Ms(3000) });
        var fake = new Note(NoteKind.Tap, TimeRef.Ms(500));
        fake.Properties.IsFake.InitialValue = true;
        line.AddNote(fake);
        var eval = new SceneEvaluator(chart);

        Assert.AreEqual(3, eval.TotalNoteCount);
        Assert.AreEqual(0, eval.JudgedCount(999));
        Assert.AreEqual(1, eval.JudgedCount(1000));   // 打击时刻算已判定
        Assert.AreEqual(1, eval.JudgedCount(1800));   // Hold 头过了也还没结算
        Assert.AreEqual(2, eval.JudgedCount(2500));
        Assert.AreEqual(3, eval.JudgedCount(3000));

        var f = eval.Evaluate(2500);
        Assert.AreEqual(2, f.JudgedNotes);
        Assert.AreEqual(3, f.TotalNotes);
    }

    // ================= 布局 =================

    [TestMethod]
    public void Layout_ScalesWithFrame_AnchoredToFrameEdges()
    {
        var big = GameHudLayout.For(0, 0, 1920, 1080);
        var small = GameHudLayout.For(200, 100, 960, 540);

        // 字号按画面高度等比
        Assert.AreEqual(big.Score.Size / 2, small.Score.Size, 1e-9);
        Assert.AreEqual(big.Combo.Size / 2, small.Combo.Size, 1e-9);
        Assert.AreEqual(big.SongName.Size / 2, small.SongName.Size, 1e-9);

        // 分数、难度贴右边, 曲名贴左边, 连击居中
        Assert.AreEqual(1920 - GameHudLayout.MarginRef, big.Score.X, 1e-9);
        Assert.AreEqual(200 + 960 - GameHudLayout.MarginRef / 2, small.Score.X, 1e-9);
        Assert.AreEqual(200 + GameHudLayout.MarginRef / 2, small.SongName.X, 1e-9);
        Assert.AreEqual(small.Score.X, small.Level.X, 1e-9);
        Assert.AreEqual(200 + 480, small.Combo.X, 1e-9);
        Assert.AreEqual(small.Combo.X, small.ComboLabel.X, 1e-9);

        // 上方的元素在上, 下方的贴底
        Assert.AreEqual(100 + GameHudLayout.ScoreBaselineRef / 2, small.Score.Baseline, 1e-9);
        Assert.IsGreaterThan(small.Combo.Baseline, small.ComboLabel.Baseline);
        Assert.AreEqual(100 + 540 - GameHudLayout.InfoBaselineFromBottomRef / 2, small.SongName.Baseline, 1e-9);
        Assert.AreEqual(small.SongName.Baseline, small.Level.Baseline, 1e-9);

        // 曲名、难度各不超过半边
        Assert.IsLessThan(480, small.SongName.MaxWidth);
        Assert.IsLessThan(small.Level.X - small.SongName.X, small.SongName.MaxWidth + small.Level.MaxWidth);
    }

    [TestMethod]
    public void Layout_PauseBars_SideBySideAtTopLeft()
    {
        var l = GameHudLayout.For(10, 20, 1920, 1080);
        Assert.AreEqual(10 + GameHudLayout.PauseLeftRef, l.PauseLeftBar.X, 1e-9);
        Assert.AreEqual(20 + GameHudLayout.PauseTopRef, l.PauseLeftBar.Y, 1e-9);
        Assert.AreEqual(l.PauseLeftBar.Y, l.PauseRightBar.Y, 1e-9);
        Assert.AreEqual(l.PauseLeftBar.Right + GameHudLayout.PauseGapRef, l.PauseRightBar.X, 1e-9);
        Assert.AreEqual(l.PauseLeftBar.Width, l.PauseRightBar.Width, 1e-9);
        Assert.IsGreaterThan(l.PauseLeftBar.Width, l.PauseLeftBar.Height);
    }
}
