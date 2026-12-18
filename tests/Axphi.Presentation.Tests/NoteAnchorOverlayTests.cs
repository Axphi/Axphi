using System.Numerics;
using Axphi.Core.Editing;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Editing;

namespace Axphi.Presentation.Tests;

/// <summary>预览的 "显示锚点位置": 锚点来自场景帧, 改了锚点模式马上换到新位置。</summary>
[TestClass]
public sealed class NoteAnchorOverlayTests
{
    [TestMethod]
    public void ChangingAnchorMode_MovesTheAnchorInTheNextPreviewFrame()
    {
        var s = new DocumentSession();
        var preview = Fakes.CreatePreview(s);
        var line = s.Chart.Lines[0];
        var note = new Note(NoteKind.Tap, TimeRef.Ms(1000));
        note.Properties.Position.InitialValue = new Vec2(2, 0);
        s.Execute(new AddNotesCommand([(line, note)]));
        preview.Playhead.Ms = 0;

        Vector2 Anchor()
        {
            var f = preview.Frame;
            var v = f.Notes.Single();
            return Vector2.Transform(v.Anchor, f.Lines[v.LineIndex].World);
        }
        Vector2 Center()
        {
            var f = preview.Frame;
            return Vector2.Transform(Vector2.Zero, f.NoteWorld(f.Notes.Single()));
        }

        // 自身: 锚点就在 note 中心
        Assert.AreEqual(0, Vector2.Distance(Anchor(), Center()), 1e-4);
        // 落点: 在判定线上 (y = 0), x 同 note
        Assert.IsTrue(NoteAnchorModes.Apply(s, [note], NoteAnchorMode.LandingPoint));
        Assert.AreEqual(2, Anchor().X, 1e-4);
        Assert.AreEqual(0, Anchor().Y, 1e-4);
        Assert.AreNotEqual(0, Vector2.Distance(Anchor(), Center()), 1e-3);
        // 判定线中心
        NoteAnchorModes.Apply(s, [note], NoteAnchorMode.LineCenter);
        Assert.AreEqual(0, Anchor().Length(), 1e-4);
        // 撤销也马上回去
        s.History.Undo();
        Assert.AreEqual(2, Anchor().X, 1e-4);
    }
}
