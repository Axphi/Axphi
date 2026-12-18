using Axphi.Core.Animation;
using Axphi.Core.Editing;
using Axphi.Core.Mathematics;
using Axphi.Core.Timing;

namespace Axphi.Presentation.Tests;

/// <summary>
/// 预览显示的帧: 停着时是游标的准确时刻 (关键帧不在 60 fps 帧的整点上也看得到它的效果), 播放时不显示游标已经越过的关键帧之前的样子。
/// </summary>
[TestClass]
public sealed class PreviewExactFrameTests
{
    /// <summary>不在帧整点上的时刻 (60 fps 的帧从 29850 开始)。</summary>
    private const double KeyMs = 29854;

    private static (Documents.DocumentSession S, Preview.PreviewViewModel P, AnimatedProperty<Vec2> Position) Create()
    {
        var s = new Documents.DocumentSession();
        var p = Fakes.CreatePreview(s);
        var pos = s.Chart.Lines[0].Properties.Position;
        // 定格: 关键帧之前一直是 0, 到关键帧跳到 3
        s.Execute(new KeyframesCommand("加关键帧",
        [
            new KeyframeChange(pos, null, new Keyframe<Vec2>(TimeRef.Ms(0), Vec2.Zero, Easing.Hold)),
            new KeyframeChange(pos, null, new Keyframe<Vec2>(TimeRef.Ms(KeyMs), new Vec2(3, 0), Easing.Hold)),
        ]));
        return (s, p, pos);
    }

    private static double LineX(Preview.PreviewViewModel p) => p.Frame.Lines[0].World.M31;

    [TestMethod]
    public void Stopped_OnKeyframeBetweenFrames_ShowsKeyframeValue_WithoutCachingIt()
    {
        var (_, p, _) = Create();
        p.Playhead.Ms = KeyMs;
        Assert.IsFalse(p.Timeline.Playback.IsPlaying);
        Assert.AreEqual(3, LineX(p), 1e-6);
        Assert.AreEqual(KeyMs, p.Frame.TimeMs);
        Assert.AreEqual(0, p.Cache.Count, "准确时刻的帧不进帧缓存 (绿条不变)");

        // 关键帧之前一点点 (同一帧里) 还是旧值
        p.Playhead.Ms = KeyMs - 1;
        Assert.AreEqual(0, LineX(p), 1e-6);
    }

    [TestMethod]
    public void Stopped_EditingKeyframeValue_UpdatesPreviewImmediately()
    {
        var (s, p, pos) = Create();
        p.Playhead.Ms = KeyMs;
        Assert.AreEqual(3, LineX(p), 1e-6);

        var old = pos.Keyframes[1];
        s.Execute(new KeyframesCommand("改值", [new KeyframeChange(pos, old, old with { Value = new Vec2(5, 0) })]));
        Assert.AreEqual(5, LineX(p), 1e-6);

        s.History.Undo();
        Assert.AreEqual(3, LineX(p), 1e-6);
    }

    [TestMethod]
    public void Playing_NeverShowsFrameBeforePassedKeyframe_AndFillsCache()
    {
        var (_, p, _) = Create();
        p.Playhead.Ms = KeyMs + 1;
        p.Timeline.Playback.Play();
        Assert.IsTrue(p.Timeline.Playback.IsPlaying);
        var frame = p.Frame;
        Assert.IsGreaterThanOrEqualTo(KeyMs + 1, frame.TimeMs);
        Assert.AreEqual(3, frame.Lines[0].World.M31, 1e-6);
        Assert.AreEqual(1, p.Cache.Count, "播放时的帧进缓存 (绿条)");
        Assert.IsTrue(p.Cache.IsCached(frame.TimeMs));
    }
}
