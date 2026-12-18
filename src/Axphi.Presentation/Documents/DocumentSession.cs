using Axphi.Core.History;
using Axphi.Core.IO;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using Axphi.Expressions;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Axphi.Presentation.Documents;

/// <summary>
/// 当前打开的工程: 工程数据 + 文件路径 + 撤销栈 + 是否有未保存的修改。
/// 一个进程只有一个会话 (多开靠多进程)。
/// <para>所有对谱面的修改都应通过 <see cref="Execute"/> 走撤销栈, 这样才能被撤销、才会标记为已修改、界面才会刷新。</para>
/// </summary>
public sealed partial class DocumentSession : ObservableObject
{
    private IUndoableCommand? _savedTop;

    /// <summary>导入的工程: 从未保存过, 撤销回到起点也算有修改。</summary>
    private bool _neverSaved;

    /// <summary>有不经撤销栈的修改 (<see cref="MarkDirty"/>、<see cref="MarkViewStateDirty"/>) 还没保存: 撤销回到保存点也仍算有修改。</summary>
    private bool _dirtyOutsideHistory;

    /// <summary>没有文件路径时显示的名称 (导入的谱面用源文件名)。</summary>
    private string? _untitledName;

    public DocumentSession()
    {
        _project = CreateDefaultProject();
        History = NewHistory();
        Expressions.Bind(_project.Chart);
    }

    /// <summary>属性表达式引擎。谱面每次变化后 (在 <see cref="ModelChanged"/> 之前) 重新挂接表达式。</summary>
    public ExpressionRuntime Expressions { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Chart))]
    private Project _project;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayName))]
    private string? _filePath;

    [ObservableProperty]
    private bool _isDirty;

    public UndoStack History { get; private set; }

    public Chart Chart => Project.Chart;

    public ProjectMetadata Metadata => Project.Metadata;

    public string DisplayName => FilePath is null ? _untitledName ?? "未命名" : Path.GetFileNameWithoutExtension(FilePath);

    /// <summary>换了一个工程 (新建、打开)。依赖旧工程的界面状态需要整体重建。</summary>
    public event EventHandler? DocumentReplaced;

    /// <summary>谱面内容被修改 (包括撤销、重做、拖拽中的每一步)。纯界面状态的变化见 <see cref="ViewStateChanged"/>。</summary>
    public event EventHandler? ChartChanged;

    /// <summary>
    /// 不经撤销栈、也不算修改的界面状态 (例如音频行的锁定和音量) 变了 (<see cref="NotifyViewStateChanged"/>)。谱面没变:
    /// 选择、依赖谱面的缓存等不用管, 显示这些状态的界面重绘即可。不会同时触发 <see cref="ChartChanged"/>。
    /// </summary>
    public event EventHandler? ViewStateChanged;

    /// <summary>
    /// 谱面数据真的变了 (执行/撤销/重做、<see cref="MarkDirty"/>、换工程), 不含纯界面状态的变化。
    /// 依赖谱面计算结果的缓存 (例如预览的帧缓存) 据此失效。先于 <see cref="ChartChanged"/> 触发。
    /// </summary>
    public event EventHandler? ModelChanged;

    /// <summary>撤销/重做可用性变化。</summary>
    public event EventHandler? HistoryChanged;

    /// <summary>
    /// 撤销栈里的一条命令刚生效 (执行、撤销、重做、事务回滚, 包括事务进行中的每一步), 参数说明是哪个命令、哪个方向。
    /// 先于 <see cref="ModelChanged"/> 和 <see cref="ChartChanged"/> 触发: 指向被换掉的对象的引用 (例如选中的关键帧) 在这里跟着换。
    /// </summary>
    public event EventHandler<HistoryAppliedEventArgs>? CommandApplied;

    public void Execute(IUndoableCommand command) => History.Execute(command);

    public Transaction BeginTransaction(string description) => History.BeginTransaction(description);

    /// <summary>
    /// 用户开始一次交互式编辑 (拖动关键帧、图层条、note, 拖动数值, 在预览 / 判定线编辑区里拖动, 拖动缓动曲线等)。
    /// 播放据此暂停: 边播边拖时游标在走, 改动会落到不断变化的时刻上。程序里一次性执行的命令不触发它。
    /// </summary>
    public event EventHandler? InteractiveEditStarted;

    /// <summary>
    /// 开始一次交互式编辑 (拖动) 的事务: 先发出 <see cref="InteractiveEditStarted"/> (暂停播放), 再开事务。
    /// 一次性的批量修改 (删除、编组等) 用 <see cref="BeginTransaction"/>, 不影响播放。
    /// </summary>
    public Transaction BeginInteractiveEdit(string description)
    {
        NotifyInteractiveEditStarted();
        return BeginTransaction(description);
    }

    /// <summary>不经事务的交互式编辑开始时调用 (例如缓动曲线的拖动), 见 <see cref="InteractiveEditStarted"/>。</summary>
    public void NotifyInteractiveEditStarted() => InteractiveEditStarted?.Invoke(this, EventArgs.Empty);

    /// <summary>不经撤销栈、不算修改的界面状态变了之后调用 (触发 <see cref="ViewStateChanged"/>), 让显示它的界面刷新。</summary>
    public void NotifyViewStateChanged() => ViewStateChanged?.Invoke(this, EventArgs.Empty);

    /// <summary>不经撤销栈、但需要保存的修改 (例如工程设置里的一些开关) 之后调用。</summary>
    public void MarkDirty()
    {
        _dirtyOutsideHistory = true;
        IsDirty = true;
        RaiseModelChanged();
        ChartChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 不经撤销栈、只影响编辑器界面但随工程保存的状态 (例如 note 行高度) 变了之后调用:
    /// 标记为未保存, 但不触发 <see cref="ModelChanged"/> (谱面没变, 不清空各种缓存)。
    /// </summary>
    public void MarkViewStateDirty()
    {
        _dirtyOutsideHistory = true;
        IsDirty = true;
    }

    public void New()
    {
        Replace(CreateDefaultProject(), null);
    }

    /// <summary>
    /// 把导入的谱面 (例如 RPE) 作为新工程打开: 没有文件路径, 标记为未保存。
    /// 时间线的音频行展开 (BPM、拍号在里面, 一打开就看得到), 同新建; 打开保存过的工程则保持保存时的展开 / 折叠。
    /// </summary>
    public void OpenImported(Project project, string? name)
    {
        project.Metadata.AudioTrackExpanded = true;
        Replace(project, null, name);
        _neverSaved = true;
        IsDirty = true;
    }

    public void Open(string path)
    {
        var project = AxpFile.Load(path);
        Replace(project, path);
    }

    public void Save(string path)
    {
        AxpFile.Save(Project, path);
        FilePath = path;
        _savedTop = History.Top;
        _neverSaved = false;
        _dirtyOutsideHistory = false;
        IsDirty = false;
    }

    private void Replace(Project project, string? path, string? untitledName = null)
    {
        _untitledName = untitledName;
        _neverSaved = false;
        _dirtyOutsideHistory = false;
        OnPropertyChanged(nameof(DisplayName));
        History.Changed -= OnHistoryChanged;
        History.Applied -= OnHistoryApplied;
        Expressions.Unbind(Project.Chart);
        Expressions.Bind(project.Chart);
        Project = project;
        FilePath = path;
        History = NewHistory();
        _savedTop = null;
        IsDirty = false;
        DocumentReplaced?.Invoke(this, EventArgs.Empty);
        HistoryChanged?.Invoke(this, EventArgs.Empty);
        RaiseModelChanged();
        ChartChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>先重新挂接表达式 (它们可能引用刚改过的任何属性), 再通知依赖谱面计算结果的各方。</summary>
    private void RaiseModelChanged()
    {
        Expressions.Bind(Chart);
        ModelChanged?.Invoke(this, EventArgs.Empty);
    }

    private UndoStack NewHistory()
    {
        var h = new UndoStack();
        h.Changed += OnHistoryChanged;
        h.Applied += OnHistoryApplied;
        return h;
    }

    private void OnHistoryChanged(object? sender, EventArgs e)
    {
        IsDirty = _neverSaved || _dirtyOutsideHistory || !ReferenceEquals(History.Top, _savedTop);
        HistoryChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnHistoryApplied(object? sender, HistoryAppliedEventArgs e)
    {
        CommandApplied?.Invoke(this, e);
        if (e.AffectsModel) RaiseModelChanged();
        ChartChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>新工程: 一条居中的判定线, 120 BPM, 2 分钟。</summary>
    public static Project CreateDefaultProject()
    {
        var chart = new Chart(120) { Duration = TimeRef.Ms(120_000) };
        chart.AddLine(new JudgeLine { Name = "1" });
        return new Project { Chart = chart };
    }
}
