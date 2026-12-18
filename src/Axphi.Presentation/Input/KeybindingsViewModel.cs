using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Axphi.Presentation.Input;

/// <summary>
/// 快捷键设置对话框。在草稿上编辑, 点确定时 <see cref="Apply"/> 一次性写回 <see cref="CommandRegistry"/> (它负责保存),
/// 取消则直接丢弃 —— 与 AE 一致; 也避免编辑途中 (例如把手势从一个命令挪到另一个命令的中间状态) 改动生效的快捷键和配置文件。
/// </summary>
public sealed partial class KeybindingsViewModel : ObservableObject
{
    /// <summary>已知的命令 Id 前缀 → 分类名, 按此顺序显示; 未知前缀排在后面, 直接用前缀作分类名。</summary>
    private static readonly (string Prefix, string Name)[] KnownCategories =
    [
        ("file", "文件"),
        ("edit", "编辑"),
        ("layer", "图层"),
        ("playback", "播放"),
        ("time", "时间导航"),
        ("ruler", "尺子"),
        ("note", "放置 Note"),
        ("view", "视图"),
    ];

    private readonly CommandRegistry _registry;

    public KeybindingsViewModel(CommandRegistry registry)
    {
        _registry = registry;
        Items = registry.Commands
            .Select(c => new KeybindingItemViewModel(this, c.Id, c.DisplayName, CategoryOf(c.Id), c.DefaultGestures, c.Gestures, c.Context))
            .OrderBy(i => CategoryOrder(i.Id))
            .ToArray();
        RefreshConflicts();
        ApplyFilter();
    }

    /// <summary>所有命令 (按分类排序)。</summary>
    public IReadOnlyList<KeybindingItemViewModel> Items { get; }

    /// <summary>按搜索过滤后的分组。</summary>
    [ObservableProperty] private IReadOnlyList<KeybindingGroupViewModel> _groups = [];

    /// <summary>按命令名称、Id、分类或快捷键搜索。</summary>
    [ObservableProperty] private string _searchText = "";

    /// <summary>正在录制快捷键的格子 (同一时间最多一个)。录制期间界面应拦截所有按键。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRecording))]
    private GestureSlotViewModel? _recordingSlot;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConflictSummary), nameof(HasConflicts))]
    private int _conflictCount;

    public bool IsRecording => RecordingSlot is not null;

    public bool HasConflicts => ConflictCount > 0;

    public string ConflictSummary => ConflictCount > 0 ? $"有 {ConflictCount} 个快捷键被多个命令使用" : "";

    /// <summary>
    /// 冲突一览 (对话框顶部的警告), 每个冲突的键一行, 如 "Ctrl+D: 重复图层、重置预览视图"。
    /// 场合互斥的命令共用一个键不算冲突, 只列出会同时生效的那些命令。
    /// </summary>
    [ObservableProperty] private IReadOnlyList<string> _conflictLines = [];

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    public static string CategoryOf(string id)
    {
        int dot = id.IndexOf('.');
        string prefix = dot < 0 ? id : id[..dot];
        foreach (var (p, name) in KnownCategories)
            if (p == prefix) return name;
        return prefix;
    }

    private static int CategoryOrder(string id)
    {
        int dot = id.IndexOf('.');
        string prefix = dot < 0 ? id : id[..dot];
        int i = Array.FindIndex(KnownCategories, c => c.Prefix == prefix);
        return i < 0 ? KnownCategories.Length : i;
    }

    public KeybindingItemViewModel? Find(string id) => Items.FirstOrDefault(i => i.Id == id);

    // ---------------- 录制 ----------------

    /// <summary>开始给某个格子录制快捷键 (先结束其他格子的录制)。</summary>
    public void BeginRecording(GestureSlotViewModel slot)
    {
        if (RecordingSlot is { } current && current != slot) CancelRecording();
        slot.IsRecording = true;
        RecordingSlot = slot;
    }

    /// <summary>录到一个手势: 写入正在录制的格子。与本命令的其他格子重复时去掉这个格子。</summary>
    public void CommitRecording(string gesture)
    {
        if (RecordingSlot is not { } slot) return;
        string g = GestureText.Normalize(gesture);
        if (g.Length == 0)
        {
            CancelRecording();
            return;
        }
        EndRecording(slot);
        var owner = slot.Owner;
        if (owner.Slots.Any(s => s != slot && GestureText.AreEqual(s.Text, g))) owner.Slots.Remove(slot);
        else slot.Text = g;
        OnGesturesEdited();
    }

    /// <summary>放弃录制 (Esc): 保留原来的手势; 新加的空格子直接去掉。</summary>
    public void CancelRecording()
    {
        if (RecordingSlot is not { } slot) return;
        EndRecording(slot);
        if (slot.Text.Length == 0) slot.Owner.Slots.Remove(slot);
        OnGesturesEdited();
    }

    /// <summary>清除正在录制的格子 (Backspace): 删掉这个手势。</summary>
    public void ClearRecording()
    {
        if (RecordingSlot is not { } slot) return;
        EndRecording(slot);
        slot.Owner.Slots.Remove(slot);
        OnGesturesEdited();
    }

    private void EndRecording(GestureSlotViewModel slot)
    {
        slot.IsRecording = false;
        RecordingSlot = null;
    }

    // ---------------- 重置 / 应用 ----------------

    /// <summary>全部恢复默认 (草稿; 确定后才生效)。</summary>
    [RelayCommand]
    private void ResetAll()
    {
        CancelRecording();
        foreach (var item in Items) item.SetGestures(item.DefaultGestures);
        OnGesturesEdited();
    }

    /// <summary>把草稿写回注册表 (只写有变化的命令, 注册表负责保存)。</summary>
    public void Apply()
    {
        CancelRecording();
        var changes = new Dictionary<string, IReadOnlyList<string>>();
        foreach (var item in Items)
        {
            if (_registry.Find(item.Id) is not { } command) continue;
            var draft = item.CurrentGestures();
            if (SameGestures(draft, command.Gestures)) continue;
            changes[item.Id] = SameGestures(draft, command.DefaultGestures) ? command.DefaultGestures : draft;
        }
        if (changes.Count > 0) _registry.SetGestures(changes);
    }

    internal static bool SameGestures(IReadOnlyList<string> a, IReadOnlyList<string> b) =>
        a.Select(GestureText.Key).Where(k => k.Length > 0).SequenceEqual(b.Select(GestureText.Key).Where(k => k.Length > 0));

    // ---------------- 冲突 / 过滤 ----------------

    internal void OnGesturesEdited()
    {
        foreach (var item in Items) item.RefreshModified();
        RefreshConflicts();
    }

    private void RefreshConflicts()
    {
        var owners = new Dictionary<string, List<KeybindingItemViewModel>>();
        foreach (var item in Items)
            foreach (var slot in item.Slots)
            {
                string key = GestureText.Key(slot.Text);
                if (key.Length == 0) continue;
                if (!owners.TryGetValue(key, out var list)) owners[key] = list = [];
                if (!list.Contains(item)) list.Add(item);
            }

        // 场合互斥的命令 (例如 R: 判定线编辑模式里的放置 Flick 和其他时候的显示旋转) 共用手势不算冲突
        foreach (var item in Items)
            foreach (var slot in item.Slots)
            {
                string key = GestureText.Key(slot.Text);
                slot.ConflictsWith = key.Length > 0 && owners.TryGetValue(key, out var list)
                    ? list.Where(i => i != item && ShortcutContext.CanOverlap(i.Context, item.Context)).ToArray()
                    : [];
            }
        var lines = new List<string>();
        foreach (var (key, list) in owners)
        {
            var overlapping = CommandRegistry.Overlapping(list, i => i.Context);
            if (overlapping.Count < 2) continue;
            string gesture = overlapping[0].Slots.First(s => GestureText.Key(s.Text) == key).Text;
            lines.Add($"{GestureText.ToDisplay(gesture)}: {string.Join("、", overlapping.Select(i => i.DisplayName))}");
        }
        foreach (var item in Items) item.RefreshConflict();
        ConflictLines = lines;
        ConflictCount = lines.Count;
    }

    private void ApplyFilter()
    {
        string q = SearchText.Trim();
        Groups = Items
            .Where(i => i.Matches(q))
            .GroupBy(i => i.Category)
            .Select(g => new KeybindingGroupViewModel(g.Key, g.ToArray()))
            .ToArray();
    }
}

/// <summary>对话框里的一个分类。</summary>
public sealed class KeybindingGroupViewModel(string name, IReadOnlyList<KeybindingItemViewModel> items)
{
    public string Name { get; } = name;
    public IReadOnlyList<KeybindingItemViewModel> Items { get; } = items;
}

/// <summary>对话框里的一个命令: 名称 + 若干快捷键格子。</summary>
public sealed partial class KeybindingItemViewModel : ObservableObject
{
    private readonly KeybindingsViewModel _owner;

    internal KeybindingItemViewModel(KeybindingsViewModel owner, string id, string displayName, string category,
        IReadOnlyList<string> defaultGestures, IReadOnlyList<string> gestures, ShortcutContext? context = null)
    {
        _owner = owner;
        Id = id;
        Context = context;
        DisplayName = displayName;
        Category = category;
        DefaultGestures = defaultGestures;
        SetGestures(gestures);
        RefreshModified();
    }

    public KeybindingsViewModel Root => _owner;

    public string Id { get; }
    public string DisplayName { get; }
    public string Category { get; }
    public IReadOnlyList<string> DefaultGestures { get; }

    /// <summary>只在这个场合生效 (null 表示任何时候)。</summary>
    public ShortcutContext? Context { get; }

    /// <summary>场合说明 (显示在命令名下面), 不限场合时为空。</summary>
    public string ContextText => Context is { } c ? "仅在" + c.Name : "";

    public bool HasContext => Context is not null;

    public ObservableCollection<GestureSlotViewModel> Slots { get; } = [];

    /// <summary>与默认值不同 (显示"重置"按钮)。</summary>
    [ObservableProperty] private bool _isModified;

    /// <summary>有快捷键和别的命令冲突 (这一行标成警告色)。</summary>
    [ObservableProperty] private bool _hasConflict;

    internal void RefreshConflict() => HasConflict = Slots.Any(s => s.HasConflict);

    public string DefaultText => DefaultGestures.Count == 0 ? "默认: 无" : "默认: " + string.Join(", ", DefaultGestures);

    /// <summary>草稿中的手势 (去空、去重)。</summary>
    public IReadOnlyList<string> CurrentGestures() =>
        Slots.Select(s => s.Text).Where(t => t.Length > 0).DistinctBy(GestureText.Key).ToArray();

    internal void SetGestures(IReadOnlyList<string> gestures)
    {
        Slots.Clear();
        foreach (var g in gestures.Where(g => GestureText.Normalize(g).Length > 0).DistinctBy(GestureText.Key))
            Slots.Add(new GestureSlotViewModel(this, g));
    }

    internal void RefreshModified() =>
        IsModified = !KeybindingsViewModel.SameGestures(CurrentGestures(), DefaultGestures);

    internal bool Matches(string query)
    {
        if (query.Length == 0) return true;
        if (DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
            || Id.Contains(query, StringComparison.OrdinalIgnoreCase)
            || Category.Contains(query, StringComparison.OrdinalIgnoreCase)) return true;
        string normalizedQuery = GestureText.Normalize(query);
        return Slots.Any(s => s.Text.Contains(query, StringComparison.OrdinalIgnoreCase)
            || (normalizedQuery.Length > 0 && GestureText.AreEqual(s.Text, normalizedQuery)));
    }

    /// <summary>添加一个快捷键: 新建空格子并开始录制。</summary>
    [RelayCommand]
    private void AddGesture()
    {
        var slot = new GestureSlotViewModel(this, "");
        Slots.Add(slot);
        _owner.BeginRecording(slot);
    }

    [RelayCommand]
    private void Reset()
    {
        if (_owner.RecordingSlot?.Owner == this) _owner.CancelRecording();
        SetGestures(DefaultGestures);
        _owner.OnGesturesEdited();
    }

    internal void Remove(GestureSlotViewModel slot)
    {
        if (_owner.RecordingSlot == slot) _owner.CancelRecording();
        Slots.Remove(slot);
        _owner.OnGesturesEdited();
    }

    /// <summary>从本命令去掉某个手势 (解决冲突时由别的命令调用)。</summary>
    internal void RemoveGesture(string gesture)
    {
        foreach (var s in Slots.Where(s => GestureText.AreEqual(s.Text, gesture)).ToArray())
        {
            if (_owner.RecordingSlot == s) _owner.CancelRecording();
            Slots.Remove(s);
        }
    }
}

/// <summary>一个快捷键格子。</summary>
public sealed partial class GestureSlotViewModel : ObservableObject
{
    internal GestureSlotViewModel(KeybindingItemViewModel owner, string text)
    {
        Owner = owner;
        _text = text;
    }

    public KeybindingItemViewModel Owner { get; }

    /// <summary>手势文本 (注册表格式); 新加且尚未录到时为空。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayText))]
    private string _text;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayText))]
    private bool _isRecording;

    /// <summary>同样使用这个手势的其他命令。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasConflict), nameof(ConflictText))]
    private IReadOnlyList<KeybindingItemViewModel> _conflictsWith = [];

    public bool HasConflict => ConflictsWith.Count > 0;

    public string DisplayText => IsRecording ? "按下快捷键…" : GestureText.ToDisplay(Text);

    public string ConflictText => HasConflict
        ? $"“{GestureText.ToDisplay(Text)}” 也分配给了: {string.Join("、", ConflictsWith.Select(i => i.DisplayName))}"
        : "";

    [RelayCommand]
    private void Record() => Owner.Root.BeginRecording(this);

    [RelayCommand]
    private void Remove() => Owner.Remove(this);

    /// <summary>解决冲突: 保留在本命令上, 从其他命令去掉。</summary>
    [RelayCommand]
    private void RemoveFromOthers()
    {
        foreach (var other in ConflictsWith.ToArray()) other.RemoveGesture(Text);
        Owner.Root.OnGesturesEdited();
    }
}
