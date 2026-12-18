using Axphi.Core.Editing;
using Axphi.Core.History;
using Axphi.Core.IO;
using Axphi.Core.IO.Legacy;
using Axphi.Core.IO.Official;
using Axphi.Core.IO.Rpe;
using Axphi.Core.Model;
using Axphi.Presentation.Audio;
using Axphi.Presentation.Documents;
using Axphi.Presentation.Easings;
using Axphi.Presentation.Editing;
using Axphi.Presentation.Input;
using Axphi.Presentation.Inspector;
using Axphi.Presentation.LineEditor;
using Axphi.Presentation.Preview;
using Axphi.Presentation.Problems;
using Axphi.Presentation.Services;
using Axphi.Presentation.Timeline;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Axphi.Presentation.ViewModels;

/// <summary>主窗口: 菜单命令、标题、文件操作。</summary>
public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly IDialogService _dialogs;
    private readonly IInstanceLauncher _launcher;

    public MainWindowViewModel(
        DocumentSession session, IDialogService dialogs, IInstanceLauncher launcher, CommandRegistry registry,
        ProjectInfoViewModel projectInfo, SelectionService selection, TimelineViewModel timeline, PreviewViewModel preview,
        LineEditorViewModel lineEditor, NoteInspectorViewModel inspector, ClipboardController clipboard, EasingPanelViewModel easing,
        ProblemsViewModel? problems = null)
    {
        Problems = problems;
        Selection = selection;
        Inspector = inspector;
        Clipboard = clipboard;
        Easing = easing;
        Preview = preview;
        LineEditor = lineEditor;
        Session = session;
        ProjectInfo = projectInfo;
        Timeline = timeline;
        Playback = timeline.Playback;
        _dialogs = dialogs;
        _launcher = launcher;
        Registry = registry;

        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(DocumentSession.IsDirty) or nameof(DocumentSession.DisplayName))
                OnPropertyChanged(nameof(Title));
        };
        session.HistoryChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(UndoHeader));
            OnPropertyChanged(nameof(RedoHeader));
            UndoCommand.NotifyCanExecuteChanged();
            RedoCommand.NotifyCanExecuteChanged();
        };
        DisplayOptions = new DisplayOptionsViewModel(preview, Playback);
        Settings = new SettingsViewModel(session, preview, () => EditKeybindingsCommand.ExecuteAsync(null), lineEditor.Preferences, registry);

        // 选中 note 时右侧面板切到 Note 页 (从没有选中变成有选中时)
        int lastNoteCount = timeline.Notes.Count;
        timeline.Notes.Changed += (_, _) =>
        {
            int count = timeline.Notes.Count;
            if (lastNoteCount == 0 && count > 0) RightPanelTab = RightPanelTabNote;
            lastNoteCount = count;
        };

        timeline.AnalyzeBpmRequested += (_, _) => AnalyzeBpmCommand.Execute(null);

        RegisterCommands();
    }

    public DocumentSession Session { get; }

    public ProjectInfoViewModel ProjectInfo { get; }

    /// <summary>选择 (快捷键场合看尺子道里有没有选中尺子)。</summary>
    public SelectionService Selection { get; }

    public TimelineViewModel Timeline { get; }

    public PlaybackController Playback { get; }

    public PreviewViewModel Preview { get; }

    public LineEditorViewModel LineEditor { get; }

    /// <summary>属性面板 (选中 note 的属性)。</summary>
    public NoteInspectorViewModel Inspector { get; }

    /// <summary>复制、剪切、粘贴、重复图层。</summary>
    public ClipboardController Clipboard { get; }

    /// <summary>缓动面板 (选中关键帧的缓动)。</summary>
    public EasingPanelViewModel Easing { get; }

    /// <summary>右上角的问题栏 (谱面里的错误和警告)。</summary>
    public ProblemsViewModel? Problems { get; }

    public CommandRegistry Registry { get; }

    public string Title => $"{(Session.IsDirty ? "● " : "")}{Session.DisplayName} - Axphi";

    public string UndoHeader => Session.History.UndoDescription is { } d ? $"撤销 {d}" : "撤销";

    public string RedoHeader => Session.History.RedoDescription is { } d ? $"重做 {d}" : "重做";

    /// <summary>右侧"显示"面板 (播放速度、显示开关、背景暗度等)。</summary>
    public DisplayOptionsViewModel DisplayOptions { get; }

    /// <summary>设置对话框 (非法模式、缓动方向、帧缓存、快捷键)。</summary>
    public SettingsViewModel Settings { get; }

    public const int RightPanelTabDisplay = 0;
    public const int RightPanelTabNote = 1;

    /// <summary>右侧面板当前的页: 0 显示, 1 Note, 2 尺子。</summary>
    [ObservableProperty] private int _rightPanelTab = RightPanelTabDisplay;

    /// <summary>快捷键场合: 判定线编辑模式 (判定线编辑区打开着, 叠加或并排)。</summary>
    public ShortcutContext EditingLine => _editingLine ??= new("中间区域", "判定线编辑模式", () => LineEditor.Layout != CenterLayout.Preview);

    /// <summary>快捷键场合: 不在判定线编辑模式 (中间只有预览)。与 <see cref="EditingLine"/> 互斥。</summary>
    public ShortcutContext NotEditingLine => _notEditingLine ??= new("中间区域", "非判定线编辑模式", () => LineEditor.Layout == CenterLayout.Preview);

    /// <summary>
    /// 快捷键场合: 判定线编辑模式, 且鼠标在判定线编辑区里。R 在这时放置 Flick。
    /// 与 <see cref="RevealRotationKey"/> 互斥。
    /// </summary>
    public ShortcutContext FlickKey => _flickKey ??= new("R 键", "判定线编辑模式 (鼠标在编辑区里)",
        () => LineEditor.IsPointerInside, parent: EditingLine);

    /// <summary>
    /// 快捷键场合: 不在判定线编辑模式, 或者鼠标不在判定线编辑区里 (与 <see cref="FlickKey"/> 互斥)。R 在这时显示旋转。
    /// </summary>
    public ShortcutContext RevealRotationKey => _revealRotationKey ??= new("R 键", "非判定线编辑模式, 或鼠标不在编辑区里",
        () => !FlickKey.IsActive);

    /// <summary>快捷键场合: 尺子道里选中了一把尺子 (Delete / X 删除它)。与 <see cref="NoRulerSelected"/> 互斥。</summary>
    public ShortcutContext RulerSelected => _rulerSelected ??= new("尺子", "尺子道里选中了尺子", () => Selection.Ruler is not null);

    /// <summary>快捷键场合: 尺子道里没有选中尺子 (平时的删除)。</summary>
    public ShortcutContext NoRulerSelected => _noRulerSelected ??= new("尺子", "尺子道里没有选中尺子", () => Selection.Ruler is null);

    private ShortcutContext? _editingLine, _notEditingLine, _flickKey, _revealRotationKey, _rulerSelected, _noRulerSelected;

    private void RegisterCommands()
    {
        Registry.Register("file.new", "新建", NewCommand, "Ctrl+N");
        Registry.Register("file.open", "打开", OpenCommand, "Ctrl+O");
        Registry.Register("file.save", "保存", SaveCommand, "Ctrl+S");
        Registry.Register("file.saveAs", "另存为", SaveAsCommand, "Ctrl+Shift+S");
        Registry.Register("file.newWindow", "新建窗口", NewWindowCommand, "Ctrl+Shift+N");
        Registry.Register("file.importAudio", "导入音频", ImportAudioCommand, "Ctrl+I");
        Registry.Register("audio.analyzeBpm", "分析 BPM", AnalyzeBpmCommand);
        Registry.Register("file.importOfficial", "导入官谱", ImportOfficialCommand);
        Registry.Register("file.importRpe", "导入 RPE 谱面", ImportRpeCommand);
        Registry.Register("file.exportRpe", "导出 RPE 谱面", ExportRpeCommand);
        Registry.Register("edit.undo", "撤销", UndoCommand, "Ctrl+Z");
        Registry.Register("edit.redo", "重做", RedoCommand, "Ctrl+Shift+Z");
        // 文本框获得焦点时让给文本框 (它自己的复制粘贴, 以及不该在打字时触发的 Ctrl+D)
        Registry.Register("edit.copy", "复制", Clipboard.CopyCommand, "Ctrl+C").WorksInTextInput = false;
        Registry.Register("edit.cut", "剪切", Clipboard.CutCommand, "Ctrl+X").WorksInTextInput = false;
        Registry.Register("edit.paste", "粘贴", Clipboard.PasteCommand, "Ctrl+V").WorksInTextInput = false;
        Registry.Register("edit.duplicate", "重复图层", Clipboard.DuplicateCommand, "Ctrl+D").WorksInTextInput = false;

        var t = Timeline;
        // 尺子道里选中了尺子时 Delete / X 删的是这把尺子 (场合互斥, 不算冲突)
        Registry.Register("edit.delete", "删除", DeleteCommand, "Delete", "X").Context = NoRulerSelected;
        Registry.Register("ruler.deleteSelected", "删除选中的尺子", t.DeleteSelectedRulerCommand, "Delete", "X").Context = RulerSelected;
        Registry.Register("edit.selectAll", "全选图层", t.SelectAllLayersCommand, "Ctrl+A");
        Registry.Register("layer.new", "新建判定线", t.NewLineCommand, "Ctrl+Y");
        Registry.Register("layer.newGroup", "新建线组", t.NewGroupCommand, "Ctrl+Shift+Y");
        Registry.Register("layer.group", "编组", t.GroupSelectionCommand, "Ctrl+G");
        Registry.Register("layer.ungroup", "解散线组", t.UngroupCommand, "Ctrl+Shift+G");
        Registry.Register("layer.rename", "重命名", t.RenameSelectionCommand, "Enter", "F2");
        Registry.Register("layer.trimIn", "入点修剪到游标", t.TrimInToPlayheadCommand, "Alt+OemOpenBrackets");
        Registry.Register("layer.trimOut", "出点修剪到游标", t.TrimOutToPlayheadCommand, "Alt+OemCloseBrackets");
        Registry.Register("layer.moveIn", "移动图层: 入点到游标", t.MoveInToPlayheadCommand, "OemOpenBrackets");
        Registry.Register("layer.moveOut", "移动图层: 出点到游标", t.MoveOutToPlayheadCommand, "OemCloseBrackets");
        Registry.Register("playback.toggle", "播放/暂停", Playback.TogglePlayCommand, "Space");
        Registry.Register("time.start", "跳到开头", t.GoToStartCommand, "Home");
        Registry.Register("time.end", "跳到结尾", t.GoToEndCommand, "End");
        // ← → 同 PageUp / PageDown (AE 是 Ctrl+← →); Shift 一次多个 (对应 AE 的 Shift+PageUp / PageDown = 10 帧;
        // 个数在 设置 → 编辑器 里改, 默认 16)。单键, 打字时不响应
        Registry.Register("time.prevTick", "上一个刻度", t.PreviousTickCommand, "PageUp", "Left");
        Registry.Register("time.nextTick", "下一个刻度", t.NextTickCommand, "PageDown", "Right");
        Registry.Register("time.jumpBackTicks", "往前多个刻度 (个数见 设置 → 编辑器)", t.JumpBackTicksCommand, "Shift+PageUp", "Shift+Left");
        Registry.Register("time.jumpForwardTicks", "往后多个刻度 (个数见 设置 → 编辑器)", t.JumpForwardTicksCommand, "Shift+PageDown", "Shift+Right");
        Registry.Register("time.prevKeyframe", "上一个关键帧", t.PreviousKeyframeCommand, "J");
        Registry.Register("time.nextKeyframe", "下一个关键帧", t.NextKeyframeCommand, "K");
        Registry.Register("time.workStart", "设置工作区开头", t.SetWorkAreaStartCommand, "B");
        // N: 不在判定线编辑模式时同 AE 设置工作区结尾; 判定线编辑模式里是只显示 note 行 (见下面的 view.revealNotes)
        Registry.Register("time.workEnd", "设置工作区结尾", t.SetWorkAreaEndCommand, "N").Context = NotEditingLine;
        Registry.Register("playback.loopWorkArea", "在工作区内循环", Playback.ToggleLoopWorkAreaCommand);
        // 创建尺子: 按一次进入创建状态 (游标处的小节 / 尺子), 再按一次确定 (Esc 取消)
        Registry.Register("ruler.create", "创建尺子 / 确定尺子", t.CreateOrCommitRulerCommand, "Ctrl+R");
        Registry.Register("view.zoomIn", "放大时间线", t.ZoomInCommand, "OemPlus", "Add");
        Registry.Register("view.zoomOut", "缩小时间线", t.ZoomOutCommand, "OemMinus", "Subtract");
        Registry.Register("view.zoomFit", "时间线适合窗口", t.ZoomToFitCommand, "OemSemicolon");
        Registry.Register("view.revealAnimated", "显示有动画的属性 (UU: 改过的属性)", t.RevealAnimatedPropertiesCommand, "U");
        // A P S R T (同 AE): 只显示某个属性, 再按一次折叠; Shift+键 把它加入 / 移出当前显示的属性。速度 AE 里没有, 用 V (velocity)
        // R 在判定线编辑模式里 (鼠标在编辑区里时) 是放置 Flick (见下面), 其他时候是显示旋转
        foreach (var (id, name, key) in new[]
                 {
                     ("anchor", "锚点", "A"), ("position", "位置", "P"), ("scale", "缩放", "S"), ("rotation", "旋转", "R"),
                     ("opacity", "不透明度", "T"), ("speed", "速度", "V"),
                 })
        {
            string suffix = char.ToUpperInvariant(id[0]) + id[1..];
            var solo = Registry.Register("view.reveal" + suffix, $"只显示{name}", new RelayCommand(() => t.RevealProperty(id, additive: false)), key);
            var add = Registry.Register("view.reveal" + suffix + "Add", $"显示/隐藏{name} (加入当前显示的属性)",
                new RelayCommand(() => t.RevealProperty(id, additive: true)), "Shift+" + key);
            if (id == "rotation") solo.Context = add.Context = RevealRotationKey;
        }
        // N: note 行 (同 P 之于位置)。N 不在判定线编辑模式时是设置工作区结尾 (同 AE), 所以只显示 note 行只在判定线编辑模式里;
        // Shift+N 没有别的用处, 任何时候都能用
        Registry.Register("view.revealNotes", "只显示 note 行",
            new RelayCommand(() => t.RevealProperty(TimelineViewModel.NotesRevealId, additive: false)), "N").Context = EditingLine;
        Registry.Register("view.revealNotesAdd", "显示/隐藏 note 行 (加入当前显示的属性)",
            new RelayCommand(() => t.RevealProperty(TimelineViewModel.NotesRevealId, additive: true)), "Shift+N");
        Registry.Register("view.resetPreview", "重置预览视图", Preview.ResetViewCommand, "Ctrl+D0");
        Registry.Register("view.clearCache", "清除帧缓存", Preview.ClearCacheCommand);
        Registry.Register("playback.hitsounds", "打击音", Playback.ToggleHitsoundsCommand);
        var le = LineEditor;
        Registry.Register("view.editorOverlay", "叠加判定线编辑区", le.ToggleOverlayCommand, "Ctrl+E");
        Registry.Register("view.editorSplit", "并排判定线编辑区", le.ToggleSplitCommand, "Ctrl+Shift+E");
        Registry.Register("view.editorWaveform", "判定线编辑区显示波形", le.ToggleWaveformCommand, "Ctrl+Shift+W");
        // 放置 note 的键只在判定线编辑模式里有用; R 和显示旋转共用, 按当前模式和图层选择分开 (快捷键设置里不算冲突):
        // 判定线编辑模式里鼠标不在编辑区时 R 仍是显示旋转, 在编辑区里才是放置 Flick
        Registry.Register("note.tap", "放置 Tap", le.PlaceTapCommand, "Q").Context = EditingLine;
        Registry.Register("note.hold", "放置 Hold", le.PlaceHoldCommand, "W").Context = EditingLine;
        Registry.Register("note.drag", "放置 Drag", le.PlaceDragCommand, "E").Context = EditingLine;
        Registry.Register("note.flick", "放置 Flick", le.PlaceFlickCommand, "R").Context = FlickKey;
        // 判定线编辑模式里 ↑ / ↓ 移动一个刻度 (同 ← / → 的刻度), 方向同滚轮 (默认向上 = 往后, 设置里可反转)。单键, 打字时不响应
        Registry.Register("time.editorTickUp", "判定线编辑区: 向上一个刻度 (方向同滚轮向上)", le.TickUpCommand, "Up").Context = EditingLine;
        Registry.Register("time.editorTickDown", "判定线编辑区: 向下一个刻度 (方向同滚轮向下)", le.TickDownCommand, "Down").Context = EditingLine;
        Registry.Register("playback.stop", "停止 (回到开始播放处)", Playback.StopCommand, "Shift+Space");
        Registry.Register("playback.metronome", "节拍器", Playback.ToggleMetronomeCommand);
        Registry.Register("view.auxUi", "显示辅助 UI", Preview.ToggleAuxiliaryUiCommand);
        Registry.Register("view.lineNames", "显示判定线名称", Preview.ToggleLineNamesCommand);
        Registry.Register("view.noteCenters", "显示 note 中心", Preview.ToggleNoteCentersCommand);
        Registry.Register("view.gameHud", "显示游戏界面", Preview.ToggleGameHudCommand);
        Registry.Register("edit.keybindings", "快捷键设置", EditKeybindingsCommand, "Ctrl+Shift+Alt+K");
        Registry.Register("edit.settings", "设置", OpenSettingsCommand, "Ctrl+Alt+OemSemicolon");
    }

    // ---------------- 文件 ----------------

    [RelayCommand]
    private async Task New()
    {
        if (!await ConfirmDiscardChangesAsync()) return;
        Session.New();
    }

    [RelayCommand]
    private async Task Open()
    {
        if (!await ConfirmDiscardChangesAsync()) return;
        var path = await _dialogs.PickProjectToOpenAsync();
        if (path is not null) await OpenPathAsync(path);
    }

    /// <summary>打开指定工程 (启动参数、拖放文件等)。失败时提示并保留当前工程。</summary>
    public async Task OpenPathAsync(string path)
    {
        try
        {
            Session.Open(path);
        }
        catch (LegacyAxpFormatException)
        {
            await OpenLegacyPathAsync(path);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            await _dialogs.ShowErrorAsync("无法打开工程", $"{path}\n\n{ex.Message}");
        }
    }

    /// <summary>
    /// 旧版 Axphi (WPF) 的工程: 转换成新工程, 作为未保存的导入工程打开 (没有文件路径)。
    /// 这样"保存"会先问保存位置, 存成新格式, 不会悄悄把旧文件覆盖成旧版打不开的格式。
    /// </summary>
    private async Task OpenLegacyPathAsync(string path)
    {
        LegacyImportResult result;
        try
        {
            result = await Task.Run(() => LegacyAxpImporter.ImportFile(path));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                                       or System.Text.Json.JsonException or InvalidOperationException or ArgumentException)
        {
            await _dialogs.ShowErrorAsync("无法转换旧版工程", $"{path}\n\n{ex.Message}");
            return;
        }
        Session.OpenImported(result.Project, Path.GetFileNameWithoutExtension(path));
        await _dialogs.ShowMessageAsync("已转换旧版工程", DescribeLegacyImport(result));
    }

    /// <summary>旧版工程转换结果的说明 (打开后显示)。</summary>
    internal static string DescribeLegacyImport(LegacyImportResult result)
    {
        var chart = result.Project.Chart;
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("这是旧版 Axphi 的工程文件, 已转换成新格式打开。");
        sb.AppendLine("保存时会询问保存位置并存成新格式; 原文件不会被改动 (除非保存时选择覆盖它, 覆盖后旧版 Axphi 将无法打开)。");
        sb.AppendLine().AppendLine($"判定线 {chart.Lines.Count} 条, note {chart.Lines.Sum(l => l.Notes.Count)} 个");
        if (result.Warnings.Count > 0)
        {
            sb.AppendLine().AppendLine("提示:");
            foreach (var w in result.Warnings) sb.AppendLine("· " + w);
        }
        return sb.ToString().TrimEnd();
    }

    [RelayCommand]
    private async Task<bool> Save()
    {
        if (Session.FilePath is null) return await SaveAsCore();
        return await SaveTo(Session.FilePath);
    }

    [RelayCommand]
    private Task<bool> SaveAs() => SaveAsCore();

    private async Task<bool> SaveAsCore()
    {
        var path = await _dialogs.PickProjectSavePathAsync(Session.DisplayName + AxpFile.Extension);
        return path is not null && await SaveTo(path);
    }

    private async Task<bool> SaveTo(string path)
    {
        try
        {
            Session.Save(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await _dialogs.ShowErrorAsync("保存失败", $"{path}\n\n{ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// 分析 BPM: 在后台分析导入的音频 (进度条, 可取消), 在对话框里给出建议 (BPM、第一拍、可信度、一半 / 两倍等其他可能),
    /// 点 "应用" 才修改工程 (BPM、BPM 关键帧、音频偏移, 一步撤销)。
    /// </summary>
    [RelayCommand]
    private async Task AnalyzeBpm()
    {
        var audio = Timeline.Audio;
        if (audio.State == AudioTrackState.Loading) await audio.LoadTask;
        if (audio.Clip is not { } clip)
        {
            await _dialogs.ShowMessageAsync("分析 BPM", audio.State == AudioTrackState.Failed
                ? $"音频无法解码, 不能分析。\n\n{audio.Error}"
                : "还没有音频。先用 文件 → 导入音频 导入歌曲。");
            return;
        }
        BpmAnalysisResult? result;
        using (var progress = _dialogs.ShowProgress("分析 BPM"))
        {
            try
            {
                result = await Task.Run(() => BpmAnalyzer.Analyze(clip, progress, progress.CancellationToken), progress.CancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
        if (result is null)
        {
            await _dialogs.ShowMessageAsync("分析 BPM", "没有找到稳定的节拍 (音频太短、几乎静音或没有明显的节奏)。");
            return;
        }
        var vm = new BpmAnalysisViewModel(result, Session.Chart, Session.Metadata.AudioOffsetMs, audio.FileName);
        if (!await _dialogs.ShowBpmAnalysisAsync(vm) || vm.Plan is not { } plan) return;
        plan.Apply(Session);
    }

    [RelayCommand]
    private void NewWindow() => _launcher.LaunchNewInstance();

    /// <summary>导入官谱的选项 (同一次运行里记住上次的选择)。</summary>
    public OfficialImportOptionsViewModel ImportOptions { get; } = new();

    /// <summary>
    /// 导入官谱, 作为新工程打开: 选文件 → 导入选项 (误差、父子关系、合并斜坡) → 导入 (进度条) → 导入结果。
    /// 可选 .zip / .pez 谱面包 (谱面 + 音频 + 曲绘 + info 一起读), 或单独的 .json (同目录的 info、音频、曲绘也会读入)。
    /// </summary>
    [RelayCommand]
    private async Task ImportOfficial()
    {
        if (!await ConfirmDiscardChangesAsync()) return;
        var path = await _dialogs.PickImportFileAsync("导入官谱", "官谱 / 谱面包", ["*.zip", "*.pez", "*.json"]);
        if (path is null) return;
        ImportOptions.FileName = Path.GetFileName(path);
        if (!await _dialogs.ShowOfficialImportOptionsAsync(ImportOptions)) return;
        await ImportOfficialPathAsync(path, ImportOptions.ToOptions());
    }

    /// <summary>导入指定的官谱, 完成后显示导入结果。失败或取消时保留当前工程。</summary>
    public async Task ImportOfficialPathAsync(string path, OfficialImportOptions? options = null)
    {
        OfficialImportResult result;
        using (var progress = _dialogs.ShowProgress("导入官谱"))
        {
            try
            {
                var o = (options ?? OfficialImportOptions.Default) with { Progress = progress, CancellationToken = progress.CancellationToken };
                result = await Task.Run(() => OfficialChartImporter.ImportFile(path, o), progress.CancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                                           or System.Text.Json.JsonException or InvalidOperationException or ArgumentException)
            {
                progress.Dispose();
                await _dialogs.ShowErrorAsync("无法导入官谱", $"{path}\n\n{ex.Message}");
                return;
            }
            progress.Report(new ImportProgress("打开工程"));
            Session.OpenImported(result.Project, Path.GetFileNameWithoutExtension(path));
        }
        await _dialogs.ShowMessageAsync("导入成功", DescribeImport(result, options ?? OfficialImportOptions.Default));
    }

    /// <summary>导入结果的摘要 (导入成功后显示)。</summary>
    internal static string DescribeImport(OfficialImportResult result, OfficialImportOptions options)
    {
        var chart = result.Project.Chart;
        var report = result.Report;
        var sb = new System.Text.StringBuilder();
        if (!string.IsNullOrEmpty(chart.Info.SongName)) sb.AppendLine(chart.Info.SongName).AppendLine();
        int nulls = report.ParentGroups.Count;
        sb.Append($"判定线 {chart.Lines.Count - nulls} 条");
        if (nulls > 0) sb.Append($" + 空对象线 {nulls} 条");
        sb.AppendLine($", note {report.NoteCount} 个");
        int keys = chart.Lines.Sum(l => l.Properties.Position.Keyframes.Count + l.Properties.Rotation.Keyframes.Count + l.Properties.Opacity.Keyframes.Count);
        sb.AppendLine($"官谱事件 {report.TotalEvents.EventsIn} 个 → 关键帧 {keys} 个 (位置、旋转、不透明度)");
        if (options.AnalyzeParents)
        {
            if (nulls == 0) sb.AppendLine("父子关系: 没有找到一起运动的判定线组");
            else
            {
                int rotation = report.ParentGroups.Count(g => g.Kind == RigidGroupKind.Rotation);
                string kinds = rotation == 0 ? "平移" : rotation == nulls ? "旋转" : $"{nulls - rotation} 组平移, {rotation} 组旋转";
                sb.AppendLine($"父子关系: {nulls} 组 ({kinds}), 省下 {report.ParentGroups.Sum(g => g.SavedKeyframes)} 个关键帧");
            }
        }
        if (options.MergeUnitRamps) sb.AppendLine($"1 T 斜坡合并为定格: {report.MergedRamps} 处");
        if (report.LoadedFiles.Count > 0) sb.AppendLine($"一并读入: {string.Join(", ", report.LoadedFiles)}");
        if (report.Warnings.Count > 0)
        {
            sb.AppendLine().AppendLine("提示:");
            foreach (var w in report.Warnings) sb.AppendLine("· " + w);
        }
        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// 导出官谱。在谱面的副本上 (重新挂接表达式) 后台烘焙, 不阻塞界面, 也不和预览抢同一份谱面的缓存。
    /// 有无法精确表达的内容时在导出后列出。
    /// </summary>
    [RelayCommand]
    private async Task ExportOfficial()
    {
        var path = await _dialogs.PickOfficialChartSavePathAsync(Session.DisplayName + ".json");
        if (path is null) return;
        try
        {
            var chart = AxpFile.CloneChart(Session.Chart);
            new Axphi.Expressions.ExpressionRuntime().Bind(chart);
            var options = new OfficialExportOptions { AudioOffsetMs = Session.Metadata.AudioOffsetMs };
            var result = await Task.Run(() =>
            {
                var r = OfficialChartExporter.Export(chart, options);
                using var stream = File.Create(path);
                OfficialChartExporter.Write(r.Chart, stream);
                return r;
            });
            if (result.Warnings.Count > 0)
                await _dialogs.ShowErrorAsync("官谱已导出", "以下内容无法在官谱中精确表达:\n\n" + string.Join("\n", result.Warnings));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            await _dialogs.ShowErrorAsync("导出官谱失败", $"{path}\n\n{ex.Message}");
        }
    }

    [RelayCommand]
    private async Task ImportAudio()
    {
        var path = await _dialogs.PickAudioAsync();
        if (path is null) return;
        await ImportAsset(path, "导入音频", p => p.Audio, (p, a) => p.Audio = a);
    }

    [RelayCommand]
    private async Task ImportIllustration()
    {
        var path = await _dialogs.PickImageAsync();
        if (path is null) return;
        await ImportAsset(path, "导入曲绘", p => p.Illustration, (p, a) => p.Illustration = a);
    }

    private async Task ImportAsset(string path, string description, Func<Project, ProjectAsset?> get, Action<Project, ProjectAsset?> set)
    {
        byte[] data;
        try
        {
            data = await File.ReadAllBytesAsync(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await _dialogs.ShowErrorAsync(description + "失败", ex.Message);
            return;
        }
        var project = Session.Project;
        var asset = new ProjectAsset(Path.GetFileName(path), data);
        Session.Execute(new SetValueCommand<ProjectAsset?>(description, project, description, a => set(project, a), get(project), asset));
        AssetImported?.Invoke(this, EventArgs.Empty);
    }

    // ---------------- RPE ----------------

    /// <summary>导入 RPE 谱面 (.pez / .zip 谱面包或 .json), 作为新工程打开 (有音乐、曲绘一并导入)。</summary>
    [RelayCommand]
    private async Task ImportRpe()
    {
        if (!await ConfirmDiscardChangesAsync()) return;
        var path = await _dialogs.PickImportFileAsync("导入 RPE 谱面", "RPE 谱面", ["*.pez", "*.zip", "*.json"]);
        if (path is null) return;
        await ImportRpePathAsync(path);
    }

    /// <summary>导入指定的 RPE 谱面。失败时提示并保留当前工程。</summary>
    public async Task ImportRpePathAsync(string path)
    {
        RpeImportResult result;
        using (var progress = _dialogs.ShowProgress("导入 RPE 谱面"))
        {
            try
            {
                progress.Report(new ImportProgress("读取并转换谱面"));
                // 解析和转换只产生新对象, 放到后台线程 (RPE 导入不能中途取消: 取消时丢弃结果)
                result = await Task.Run(() => RpeChartImporter.ImportFile(path));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                                           or System.Text.Json.JsonException or InvalidOperationException or ArgumentException)
            {
                progress.Dispose();
                await _dialogs.ShowErrorAsync("无法导入 RPE 谱面", $"{path}\n\n{ex.Message}");
                return;
            }
            if (progress.CancellationToken.IsCancellationRequested) return;
            Session.OpenImported(result.Project, Path.GetFileNameWithoutExtension(path));
        }
        if (result.Warnings.Count > 0)
            await _dialogs.ShowErrorAsync("RPE 导入提示", string.Join("\n", result.Warnings));
    }

    /// <summary>导出 RPE 谱面包 (.pez, 含音乐和曲绘) 或只导出谱面 (.json)。</summary>
    [RelayCommand]
    private async Task ExportRpe()
    {
        var path = await _dialogs.PickExportPathAsync("导出 RPE 谱面", Session.DisplayName + ".pez", "RPE 谱面", ["*.pez", "*.json"]);
        if (path is null) return;
        await ExportRpePathAsync(path);
    }

    public async Task ExportRpePathAsync(string path)
    {
        IReadOnlyList<string> warnings;
        try
        {
            // 在界面线程上做: 求值会用到表达式引擎和属性的排序缓存
            warnings = RpeChartExporter.ExportFile(Session.Project, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await _dialogs.ShowErrorAsync("导出失败", $"{path}\n\n{ex.Message}");
            return;
        }
        if (warnings.Count > 0)
            await _dialogs.ShowErrorAsync("RPE 导出提示", string.Join("\n", warnings));
    }

    /// <summary>音频或曲绘被导入 (界面据此重新加载)。</summary>
    public event EventHandler? AssetImported;

    /// <summary>
    /// 如有未保存的修改, 询问是否保存。返回 true 表示可以继续 (已保存或选择不保存)。
    /// 关闭窗口前也调用它。
    /// </summary>
    public async Task<bool> ConfirmDiscardChangesAsync()
    {
        if (!Session.IsDirty) return true;
        return await _dialogs.AskSaveChangesAsync(Session.DisplayName) switch
        {
            UnsavedChangesChoice.Save => await Save(),
            UnsavedChangesChoice.Discard => true,
            _ => false,
        };
    }

    // ---------------- 编辑 ----------------

    /// <summary>
    /// 删除: 选中的关键帧和 note 一起删 (一步撤销), 都没选时删时间线上选中的拍号点或图层 (与复制一致, 见 <see cref="ClipboardController"/>)。
    /// 选中的关键帧在某个选中的 note 自己的属性上时, 那个 note 不删 (见 <see cref="SelectionService.ItemNotes"/>)。
    /// </summary>
    [RelayCommand]
    private void Delete()
    {
        if (Timeline.DeleteSelectedItems()) return;
        if (Timeline.DeleteSelectionCommand.CanExecute(null)) Timeline.DeleteSelectionCommand.Execute(null);
    }

    // ---------------- 撤销 ----------------

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo() => Session.History.Undo();

    private bool CanUndo() => Session.History.CanUndo;

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo() => Session.History.Redo();

    private bool CanRedo() => Session.History.CanRedo;

    /// <summary>设置对话框: 修改即时生效 (工程设置走撤销栈), 只有"关闭"。</summary>
    [RelayCommand]
    private Task OpenSettings() => _dialogs.ShowSettingsAsync(Settings);

    /// <summary>快捷键设置: 在草稿上编辑, 点确定才写回注册表。</summary>
    [RelayCommand]
    private async Task EditKeybindings()
    {
        var vm = new KeybindingsViewModel(Registry);
        if (await _dialogs.ShowKeybindingsAsync(vm)) vm.Apply();
    }
}
