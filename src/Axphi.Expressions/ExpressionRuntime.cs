using Axphi.Core.Animation;
using Axphi.Core.Mathematics;
using Axphi.Core.Model;
using Axphi.Core.Timing;
using System.Runtime.CompilerServices;
using Jint;
using Jint.Constraints;
using Jint.Native;

namespace Axphi.Expressions;

/// <summary>
/// 表达式出错的位置与信息 (给界面显示)。关键帧表达式的错误带上关键帧和值槽 (<see cref="Keyframe"/> 不为 null)。
/// </summary>
public sealed record ExpressionError(IAnimatedProperty Property, string Owner, string PropertyId, string Message)
{
    /// <summary>出错的关键帧 (关键帧表达式); 属性表达式为 null。</summary>
    public IKeyframe? Keyframe { get; init; }

    /// <summary>出错的是关键帧的进入值槽。</summary>
    public bool InSlot { get; init; }
}

/// <summary>
/// 属性表达式引擎 (JavaScript, 基于 Jint)。
/// <para><see cref="Bind"/> 遍历谱面里所有判定线和 note 的属性, 给启用了表达式的属性挂上编译好的 <see cref="IExpressionBinding"/>;
/// 谱面每次修改后都要重新调用 (表达式可能引用别的属性, 所以同时递增 <see cref="Generation"/> 让缓存失效)。</para>
/// <para>表达式写法: 一个表达式 (例如 <c>value + Math.sin(sec * 2) * 30</c>), 或者带 return 的语句块。可用的量:
/// <list type="bullet">
/// <item><c>value</c> 关键帧插值得到的原值; <c>time</c> 毫秒; <c>sec</c> 秒; <c>beat</c> 拍 (B0); <c>bpm</c>。</item>
/// <item><c>self</c> 属性所属的判定线 / note; <c>thisLine</c> 所属判定线; <c>parent</c> 父线 (没有为 null);
/// <c>line("名字或 Id")</c> 找判定线。它们都有 anchor position scale rotation opacity speed (note 还有 kind fake) 和 name,
/// 取的是当前时刻的值; <c>at("position", 毫秒)</c> 取任意时刻的值。</item>
/// <item>二维值是 <c>{x, y}</c>, 用 <c>vec(x, y)</c> 构造; 返回 <c>[x, y]</c> 数组也可以。
/// 辅助函数: add sub mul div lerp clamp len rotate。种类用 "tap" "drag" "hold" "flick"。</item>
/// </list></para>
/// <para>关键帧表达式 (关键帧的值槽是表达式, 见 <see cref="Keyframe{T}.ValueExpression"/>) 也在这里求值:
/// 可用的量相同, 只是 <c>value</c> 是这个值槽存的常量。属性的关键帧里有表达式时挂上 <see cref="IKeyframeExpressionBinding"/>。</para>
/// 线程: 所有求值串行 (一把锁); 同一线程里的嵌套求值 (表达式引用别的表达式) 允许, 深度超过限制视为循环引用。
/// <para>死循环保护: 一次求值 (连同它引用的别的表达式) 最多 <see cref="TimeLimitMs"/> 毫秒 (跑过 <see cref="StatementsBeforeClock"/> 条语句后才计时)、
/// <see cref="MaxStatements"/> 条语句; 每个编译出来的表达式第一次运行 (冷启动) 时间上限放宽到 <see cref="FirstRunTimeLimitMs"/>。
/// 超出的表达式 (嵌套时是正在运行的最里面那个) 被停用: 之后不再运行, 直接取它的退路值 (属性表达式是关键帧插值的原值,
/// 关键帧表达式是值槽存的常量), 错误是 <see cref="TimeoutError"/>。停用按 (属性, 表达式文本) 记住, 重新挂接
/// (谱面的其他修改) 不会解除; 只有改了表达式的文本才重新运行。</para>
/// </summary>
public sealed class ExpressionRuntime
{
    private const int MaxDepth = 24;
    private const int MaxCompiledCache = 512;
    private const string CycleError = "表达式循环引用或嵌套过深。";

    /// <summary>一次求值 (含嵌套) 的时间上限 (毫秒)。正常的表达式远在 1 毫秒以内; 50 毫秒足以分辨死循环, 卡顿也只是几帧。</summary>
    public const int TimeLimitMs = 50;

    /// <summary>
    /// 一个编译出来的表达式第一次运行时的时间上限 (毫秒): 第一次运行要准备解释器的结构, 加上 .NET 的 JIT 编译, 机器忙时可以超过
    /// <see cref="TimeLimitMs"/>, 正常但计算量大的表达式不能因此被当成死循环停用。死循环第一次运行也照样停下: 语句数上限
    /// (<see cref="MaxStatements"/>) 通常先到, 否则最多跑这么久。
    /// </summary>
    public const int FirstRunTimeLimitMs = 1000;

    /// <summary>一次求值 (含嵌套) 的语句数上限。</summary>
    public const int MaxStatements = 200_000;

    /// <summary>
    /// 跑过这么多条语句之后才看钟: 正常的表达式只有几条到几百条语句, 不会因为第一次运行时 JIT 编译慢 (冷启动可达上百毫秒) 被误停;
    /// 死循环不到一毫秒就跑过这个数, 之后按 <see cref="TimeLimitMs"/> 判断。
    /// </summary>
    public const int StatementsBeforeClock = 10_000;

    /// <summary>超时或语句太多而停用的表达式的错误。</summary>
    public const string TimeoutError = "表达式执行超时 (可能是死循环), 已停用, 修改后重新启用";

    /// <summary>引用的别的表达式超时 (那个表达式已停用, 这一次取退路值; 下一次照常运行)。</summary>
    private const string NestedTimeoutError = "引用的表达式执行超时, 已停用";

    private const string Prelude = """
        function vec(x, y) { return { x: x, y: y }; }
        function __v(a) { return a !== null && typeof a === 'object'; }
        function __op(a, b, f) {
          if (__v(a) || __v(b)) {
            var ax = __v(a) ? a.x : a, ay = __v(a) ? a.y : a, bx = __v(b) ? b.x : b, by = __v(b) ? b.y : b;
            return vec(f(ax, bx), f(ay, by));
          }
          return f(a, b);
        }
        function add(a, b) { return __op(a, b, function (p, q) { return p + q; }); }
        function sub(a, b) { return __op(a, b, function (p, q) { return p - q; }); }
        function mul(a, b) { return __op(a, b, function (p, q) { return p * q; }); }
        function div(a, b) { return __op(a, b, function (p, q) { return p / q; }); }
        function lerp(a, b, t) { return add(a, mul(sub(b, a), t)); }
        function clamp(v, lo, hi) { return __op(__op(v, lo, Math.max), hi, Math.min); }
        function len(v) { return __v(v) ? Math.sqrt(v.x * v.x + v.y * v.y) : Math.abs(v); }
        function rotate(v, deg) {
          var r = deg * Math.PI / 180, c = Math.cos(r), s = Math.sin(r);
          return vec(v.x * c - v.y * s, v.x * s + v.y * c);
        }
        var __props = ['anchor', 'position', 'scale', 'rotation', 'opacity', 'speed', 'kind', 'fake'];
        function __ent(k, i, j) {
          var o = { at: function (p, ms) { return __prop(k, i, j, String(p), ms); } };
          __props.forEach(function (p) {
            Object.defineProperty(o, p, { get: function () { return __prop(k, i, j, p, __now()); }, enumerable: true });
          });
          Object.defineProperty(o, 'name', { get: function () { return __name(k, i, j); }, enumerable: true });
          return o;
        }
        function line(q) { var i = __find(String(q)); return i < 0 ? null : __ent(0, i, -1); }
        """;

    private const string Params = "value, time, sec, beat, bpm, self, thisLine, parent";

    private readonly object _gate = new();
    private readonly Engine _engine;
    private readonly JsValue _vec, _ent;
    private readonly Dictionary<string, (JsValue? Function, string? Error)> _compiled = [];
    private readonly Stack<double> _now = new();
    private readonly List<ExpressionError> _compileErrors = [];
    private int _depth;
    private int _cycleHits;
    private Chart? _chart;
    private readonly Budget _budget;
    /// <summary>运行过 (不再是冷启动) 的已编译表达式, 见 <see cref="FirstRunTimeLimitMs"/>。弱引用: 编译缓存清掉后随之释放。</summary>
    private readonly ConditionalWeakTable<JsValue, object?> _warm = new();
    /// <summary>正在运行的表达式 (最里面的在顶上), 超时时停用顶上那个。</summary>
    private readonly Stack<ExpressionKey> _running = new();
    private ExpressionKey? _culprit;
    /// <summary>停用的表达式: 按属性 (弱引用, 属性随谱面释放) 记表达式文本 (属性表达式与关键帧表达式分开)。</summary>
    private readonly ConditionalWeakTable<IAnimatedProperty, HashSet<string>> _disabled = new();

    public ExpressionRuntime() : this(TimeProvider.System) { }

    /// <param name="time">死循环保护计时用的钟 (测试可以换成假的钟)。</param>
    public ExpressionRuntime(TimeProvider time)
    {
        _budget = new Budget(time);
        // 语句数与时间由 Budget 按一次求值 (含嵌套) 计; Jint 自带的限制每次 Invoke 都重新计数, 嵌套调用会把它清零
        _engine = new Engine(o => o.LimitRecursion(256).Constraint(_budget).Strict(false));
        _engine.SetValue("__prop", new Func<double, double, double, string, double, JsValue>(HostProperty));
        _engine.SetValue("__now", new Func<double>(() => _now.Count > 0 ? _now.Peek() : 0));
        _engine.SetValue("__find", new Func<string, double>(FindLine));
        _engine.SetValue("__name", new Func<double, double, double, string>(HostName));
        _engine.Execute(Prelude);
        _vec = _engine.GetValue("vec");
        _ent = _engine.GetValue("__ent");
    }

    /// <summary>每次 <see cref="Bind"/> 递增 (表达式结果可能变化)。</summary>
    public long Generation { get; private set; }

    /// <summary>当前谱面里有多少个属性挂上了表达式。</summary>
    public int BoundCount { get; private set; }

    /// <summary>编译错误 (最近一次 <see cref="Bind"/>) 与运行错误。</summary>
    public IReadOnlyList<ExpressionError> Errors
    {
        get
        {
            lock (_gate)
            {
                var list = new List<ExpressionError>(_compileErrors);
                if (_chart is not null)
                    foreach (var (line, note, id, prop) in Properties(_chart))
                    {
                        // 所属对象的名字只在有错误时才拼
                        if (prop is IExpressionTarget { ExpressionBinding: Binding { Error: { } e } }) list.Add(new(prop, OwnerName(line, note), id, e));
                        if (prop is IKeyframeExpressionTarget { KeyframeExpressionBinding: KeyframeBinding kb })
                            foreach (var (k, inSlot, message) in kb.AllErrors())
                                list.Add(new(prop, OwnerName(line, note), id, message) { Keyframe = k, InSlot = inSlot });
                    }
                return list;
            }
        }
    }

    /// <summary>某个属性的表达式错误 (编译或运行), 没有错误返回 null。</summary>
    public string? ErrorOf(IAnimatedProperty property)
    {
        lock (_gate)
        {
            if (property is IExpressionTarget { ExpressionBinding: Binding b }) return b.Error;
            return _compileErrors.FirstOrDefault(e => ReferenceEquals(e.Property, property))?.Message;
        }
    }

    /// <summary>
    /// 关键帧某个值槽的表达式错误 (编译或最近一次求值的运行错误), 没有错误返回 null。
    /// 运行错误只在求值时才知道, 需要先求一次值 (<see cref="IAnimatedProperty.EvaluateSlotBoxed"/>)。
    /// </summary>
    public string? KeyframeErrorOf(IAnimatedProperty property, IKeyframe keyframe, bool inSlot)
    {
        lock (_gate)
        {
            if (property is IKeyframeExpressionTarget { KeyframeExpressionBinding: KeyframeBinding b }) return b.ErrorOf(keyframe, inSlot);
            return null;
        }
    }

    /// <summary>当前谱面里带表达式的关键帧值槽数 (最近一次 <see cref="Bind"/>)。</summary>
    public int KeyframeExpressionCount { get; private set; }

    /// <summary>只检查语法 (界面输入时提示用)。</summary>
    public bool TryCompile(string source, out string? error)
    {
        lock (_gate)
        {
            var (fn, err) = Compile(source);
            error = err;
            return fn is not null;
        }
    }

    /// <summary>
    /// 给谱面里所有启用了表达式的属性挂上 (或摘掉) 已编译的表达式。谱面任何修改后调用。
    /// <para>拖动时每一步都会调用, 所以尽量便宜: 一条线自上次检查以来没换位置、note 列表没变 (<see cref="JudgeLine.NotesRevision"/>)、
    /// 也没有任何属性的表达式变过 (<see cref="ExpressionEpoch"/>) 时, 带表达式的属性还是上次那些 (其余的上次已经摘掉),
    /// 只重新挂接它们; 否则逐个属性检查, 没有表达式的只是摘掉旧的挂接, 不分配内存 (所属对象的名字只在出错时才拼)。
    /// 两种做法的结果相同。</para>
    /// </summary>
    public void Bind(Chart chart)
    {
        lock (_gate)
        {
            long epoch = ExpressionEpoch.Current;
            bool reuse = ReferenceEquals(_scanChart, chart) && _scanEpoch == epoch;
            _chart = chart;
            Generation++;
            _compileErrors.Clear();
            int count = 0;
            KeyframeExpressionCount = 0;
            var lines = chart.Lines;
            Dictionary<string, int>? lineIndex = null;
            var lineProps = PropertyCatalog.Line;
            var noteProps = PropertyCatalog.Note;
            var scan = reuse ? _scan : [];
            if (scan.Length != lines.Count) Array.Resize(ref scan, lines.Count);
            List<int>? found = null;

            for (int i = 0; i < lines.Count; i++)
            {
                var line = lines[i];
                int parent = -2; // 用到时才找 (只有挂接表达式时需要)
                if (reuse && ReferenceEquals(scan[i].Line, line) && scan[i].NotesRevision == line.NotesRevision)
                {
                    foreach (int code in scan[i].Bound) BindAt(line, i, code / PropertySlots - 1, code % PropertySlots, ref parent);
                    continue;
                }
                found?.Clear();
                for (int d = 0; d < lineProps.Count; d++)
                {
                    var prop = lineProps[d].Get(line);
                    if (!NeedsBinding(prop))
                    {
                        Detach(prop);
                        continue;
                    }
                    (found ??= []).Add(d);
                    BindAt(line, i, -1, d, ref parent);
                }
                var notes = line.Notes;
                for (int j = 0; j < notes.Count; j++)
                {
                    var note = notes[j];
                    for (int d = 0; d < noteProps.Count; d++)
                    {
                        var prop = noteProps[d].Get(note);
                        if (!NeedsBinding(prop))
                        {
                            Detach(prop);
                            continue;
                        }
                        (found ??= []).Add((j + 1) * PropertySlots + d);
                        BindAt(line, i, j, d, ref parent);
                    }
                }
                scan[i] = new LineScan(line, line.NotesRevision, found is { Count: > 0 } ? [.. found] : []);
            }
            BoundCount = count;
            _scan = scan;
            _scanChart = chart;
            _scanEpoch = epoch;

            // 挂接判定线 (note 为 -1) 或它的第 note 个 note 的第 d 个属性
            void BindAt(JudgeLine line, int i, int note, int d, ref int parent)
            {
                var owner = new Owner(note < 0 ? 0 : 1, i, note, i, ParentOf(line, ref parent));
                var (id, prop) = note < 0
                    ? (lineProps[d].Id, lineProps[d].Get(line))
                    : (noteProps[d].Id, noteProps[d].Get(line.Notes[note]));
                count += BindOne(prop, id, line, note, owner);
                BindKeyframes(prop, owner);
            }

            int ParentOf(JudgeLine line, ref int parent)
            {
                if (parent != -2) return parent;
                if (lineIndex is null)
                {
                    lineIndex = new Dictionary<string, int>(lines.Count);
                    for (int k = 0; k < lines.Count; k++) lineIndex[lines[k].Id] = k;
                }
                return parent = line.ParentId is { } pid && lineIndex.TryGetValue(pid, out var pi) ? pi : -1;
            }
        }
    }

    /// <summary>每个对象的属性个数上限 (把 "第几个 note 的第几个属性" 编成一个整数)。</summary>
    private const int PropertySlots = 16;

    /// <summary>
    /// 上次 <see cref="Bind"/> 检查一条线的结果: 哪条线、当时的 note 列表版本、需要挂接的属性
    /// (编码为 (note 序号 + 1) × <see cref="PropertySlots"/> + 属性序号, 判定线自己的属性 note 序号为 -1)。
    /// </summary>
    private readonly record struct LineScan(JudgeLine? Line, long NotesRevision, int[] Bound);

    private LineScan[] _scan = [];
    private Chart? _scanChart;
    private long _scanEpoch = -1;

    /// <summary>属性有启用的表达式, 或者关键帧里有表达式 (需要挂接)。</summary>
    private static bool NeedsBinding(IAnimatedProperty prop) =>
        prop is IExpressionTarget { ExpressionEnabled: true } t && !string.IsNullOrWhiteSpace(t.ExpressionText)
        || prop is IKeyframeExpressionTarget { SupportsKeyframeExpressions: true, HasKeyframeExpressions: true };

    /// <summary>摘掉属性上的挂接 (没有表达式的属性)。</summary>
    private static void Detach(IAnimatedProperty prop)
    {
        if (prop is IExpressionTarget { ExpressionBinding: not null } t) t.ExpressionBinding = null;
        if (prop is IKeyframeExpressionTarget { KeyframeExpressionBinding: not null } k) k.KeyframeExpressionBinding = null;
    }

    /// <summary>摘掉谱面上所有表达式 (换文档时)。</summary>
    public void Unbind(Chart chart)
    {
        lock (_gate)
        {
            foreach (var (_, _, _, prop) in Properties(chart))
            {
                if (prop is IExpressionTarget t) t.ExpressionBinding = null;
                if (prop is IKeyframeExpressionTarget k) k.KeyframeExpressionBinding = null;
            }
            if (ReferenceEquals(_chart, chart)) _chart = null;
            if (ReferenceEquals(_scanChart, chart)) _scanChart = null;
        }
    }

    private int BindOne(IAnimatedProperty prop, string id, JudgeLine line, int note, Owner owner)
    {
        if (prop is not IExpressionTarget target) return 0;
        if (!target.ExpressionEnabled || string.IsNullOrWhiteSpace(target.ExpressionText))
        {
            target.ExpressionBinding = null;
            return 0;
        }
        var (fn, error) = Compile(target.ExpressionText);
        if (fn is null)
        {
            target.ExpressionBinding = null;
            _compileErrors.Add(new(prop, OwnerName(line, note), id, error!));
            return 0;
        }
        target.ExpressionBinding = new Binding(this, fn, owner, prop.ValueType, ExpressionKey.Property(prop, target.ExpressionText));
        return 1;
    }

    /// <summary>错误里显示的所属对象: 判定线名, 或者 "线名 的 note #序号" (<paramref name="note"/> 从 0 起, &lt; 0 表示判定线本身)。</summary>
    private static string OwnerName(JudgeLine line, int note) => note < 0 ? line.Name : $"{line.Name} 的 note #{note + 1}";

    /// <summary>属性的关键帧里有表达式时挂上关键帧表达式求值器 (先编译好, 编译错误记在上面), 否则摘掉。</summary>
    private void BindKeyframes(IAnimatedProperty prop, Owner owner)
    {
        if (prop is not IKeyframeExpressionTarget target) return;
        if (!target.SupportsKeyframeExpressions || !target.HasKeyframeExpressions)
        {
            target.KeyframeExpressionBinding = null;
            return;
        }
        var binding = new KeyframeBinding(this, owner, prop.ValueType, prop);
        foreach (var k in prop.KeyframeList)
            foreach (bool inSlot in (ReadOnlySpan<bool>)[false, true])
            {
                if (k.ExpressionOf(inSlot) is not { } source) continue;
                KeyframeExpressionCount++;
                if (IsDisabled(ExpressionKey.Keyframe(prop, source))) binding.SetError(k, inSlot, TimeoutError);
                else if (Compile(source).Error is { } error) binding.SetError(k, inSlot, error);
            }
        target.KeyframeExpressionBinding = binding;
    }

    /// <summary>谱面里所有属性: 所属判定线、note 序号 (判定线本身为 -1)、属性标识、属性。</summary>
    private static IEnumerable<(JudgeLine Line, int Note, string Id, IAnimatedProperty Property)> Properties(Chart chart)
    {
        foreach (var line in chart.Lines)
        {
            foreach (var d in PropertyCatalog.Line) yield return (line, -1, d.Id, d.Get(line));
            for (int j = 0; j < line.Notes.Count; j++)
                foreach (var d in PropertyCatalog.Note) yield return (line, j, d.Id, d.Get(line.Notes[j]));
        }
    }

    // ================= 编译 =================

    private (JsValue? Function, string? Error) Compile(string source)
    {
        if (_compiled.TryGetValue(source, out var hit)) return hit;
        if (_compiled.Count > MaxCompiledCache) _compiled.Clear();

        (JsValue?, string?) result;
        // 先当作一个表达式; 不行再当作带 return 的语句块
        if (TryEval($"(function ({Params}) {{ return (\n{source}\n); }})", out var fn, out var exprError))
            result = (fn, null);
        else if (TryEval($"(function ({Params}) {{\n{source}\n}})", out fn, out var blockError))
            result = (fn, null);
        else
            result = (null, source.Contains("return", StringComparison.Ordinal) ? blockError : exprError);
        _compiled[source] = result;
        return result;
    }

    private bool TryEval(string code, out JsValue? fn, out string? error)
    {
        try
        {
            fn = _engine.Evaluate(code);
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            fn = null;
            error = "语法错误: " + ex.Message;
            return false;
        }
    }

    // ================= 求值 =================

    private readonly record struct Owner(int Kind, int Line, int Note, int ThisLine, int Parent);

    /// <summary>所属对象 (self / thisLine / parent) 的 JS 代理, 每个挂接对象懒建一次。</summary>
    private sealed class OwnerScope(Owner owner)
    {
        public Owner Owner { get; } = owner;
        public JsValue? Self, ThisLine, Parent;
    }

    /// <summary>
    /// 运行一个已编译的表达式 (调用方已持有锁)。<paramref name="value"/> 是表达式里的 value; 出错时返回它, 错误写进 <paramref name="error"/>。
    /// </summary>
    private object Run(JsValue function, OwnerScope scope, Type valueType, double ms, object value, ExpressionKey key, out string? error)
    {
        if (_chart is not { } chart)
        {
            error = null;
            return value;
        }
        if (IsDisabled(key))
        {
            error = TimeoutError;
            return value;
        }
        if (_depth >= MaxDepth)
        {
            _cycleHits++;
            error = CycleError;
            return value;
        }
        int cyclesBefore = _cycleHits;
        if (_depth == 0)
        {
            _budget.Start();
            _culprit = null;
        }
        // 第一次运行 (冷启动): 这一次求值 (含嵌套) 的时间上限放宽
        bool cold = !_warm.TryGetValue(function, out _);
        if (cold) _budget.AllowColdRun();
        _depth++;
        _now.Push(ms);
        _running.Push(key);
        try
        {
            var e = _engine;
            var owner = scope.Owner;
            scope.Self ??= e.Invoke(_ent, owner.Kind, owner.Line, owner.Note);
            scope.ThisLine ??= owner.Kind == 0 ? scope.Self : e.Invoke(_ent, 0, owner.ThisLine, -1);
            scope.Parent ??= owner.Parent >= 0 ? e.Invoke(_ent, 0, owner.Parent, -1) : JsValue.Null;
            double beat = chart.Rulers.ToLocal(RulerId.Beat, ms);
            var result = e.Invoke(function, ToJs(value), ms, ms / 1000.0, beat, chart.Tempo.BpmAtMs(ms), scope.Self, scope.ThisLine, scope.Parent);
            var converted = FromJs(result, valueType);
            // 求值过程中 (经由别的表达式) 撞到了深度限制: 结果不可信, 报循环引用
            error = _cycleHits != cyclesBefore ? CycleError : null;
            return converted;
        }
        catch (Exception) when (_budget.Exceeded)
        {
            // 超时: 停用正在运行的最里面那个; 嵌套时一直抛到最外层 (外层的表达式这一次也算不出来)
            _culprit ??= key;
            if (_depth > 1) throw;
            Disable(_culprit.Value);
            error = _culprit.Value == key ? TimeoutError : NestedTimeoutError;
            return value;
        }
        catch (Exception ex)
        {
            error = ex is ExpressionValueException ? ex.Message : "运行错误: " + ex.Message;
            return value;
        }
        finally
        {
            if (cold) _warm.AddOrUpdate(function, null);
            _running.Pop();
            _now.Pop();
            _depth--;
            if (_depth == 0) _budget.Stop();
        }
    }

    // ================= 死循环保护 =================

    /// <summary>停用的键: 所属属性 + 表达式文本 (属性表达式和关键帧表达式分开记)。</summary>
    private readonly record struct ExpressionKey(IAnimatedProperty Owner, string Source)
    {
        public static ExpressionKey Property(IAnimatedProperty owner, string source) => new(owner, "P:" + source);
        public static ExpressionKey Keyframe(IAnimatedProperty owner, string source) => new(owner, "K:" + source);

        public bool Equals(ExpressionKey other) => ReferenceEquals(Owner, other.Owner) && Source == other.Source;
        public override int GetHashCode() => HashCode.Combine(RuntimeHelpers.GetHashCode(Owner), Source);
    }

    private bool IsDisabled(ExpressionKey key) => _disabled.TryGetValue(key.Owner, out var set) && set.Contains(key.Source);

    private void Disable(ExpressionKey key) => _disabled.GetOrCreateValue(key.Owner).Add(key.Source);

    /// <summary>
    /// 一次求值 (含嵌套) 的预算: 语句数和时间。Jint 每条语句前调用 <see cref="Check"/>; 只在 <see cref="Start"/> 与 <see cref="Stop"/> 之间生效
    /// (编译等其他调用不计)。超出后每条语句都抛出, JS 里的 try/catch 也拦不住。<see cref="Reset"/> (Jint 每次 Invoke 调用) 不清零。
    /// </summary>
    private sealed class Budget(TimeProvider time) : Constraint
    {
        private bool _active;
        private long _start;
        private long _deadline;
        private int _statements;

        public bool Exceeded { get; private set; }

        public void Start()
        {
            _active = true;
            Exceeded = false;
            _statements = 0;
            _start = time.GetTimestamp();
            _deadline = DeadlineAfter(TimeLimitMs);
        }

        /// <summary>这一次求值里有表达式第一次运行: 时间上限放宽到从开始算起 <see cref="FirstRunTimeLimitMs"/> (语句数上限不变)。</summary>
        public void AllowColdRun() => _deadline = Math.Max(_deadline, DeadlineAfter(FirstRunTimeLimitMs));

        private long DeadlineAfter(int ms) => _start + time.TimestampFrequency * ms / 1000;

        public void Stop()
        {
            _active = false;
            Exceeded = false;
        }

        public override void Check()
        {
            if (!_active) return;
            if (!Exceeded)
            {
                _statements++;
                // 跑过一定条数后, 每 64 条语句看一次钟
                if (_statements > MaxStatements
                    || (_statements > StatementsBeforeClock && (_statements & 63) == 0 && time.GetTimestamp() > _deadline))
                    Exceeded = true;
                else return;
            }
            throw new TimeoutException(TimeoutError);
        }

        public override void Reset() { }
    }

    private sealed class Binding(ExpressionRuntime runtime, JsValue function, Owner owner, Type valueType, ExpressionKey key) : IExpressionBinding
    {
        private readonly OwnerScope _scope = new(owner);

        public long Generation => runtime.Generation;

        /// <summary>最近一次运行错误 (成功求值后清除); 已停用的表达式挂接时就带着停用的错误。</summary>
        public string? Error { get; private set; } = runtime.IsDisabled(key) ? TimeoutError : null;

        public object Apply(double ms, ITimeResolver time, object value)
        {
            lock (runtime._gate)
            {
                var result = runtime.Run(function, _scope, valueType, ms, value, key, out var error);
                Error = error;
                return result;
            }
        }
    }

    /// <summary>
    /// 一个属性上所有关键帧表达式的求值器。表达式按文本编译 (共用编译缓存); 错误按 (关键帧, 值槽) 记录:
    /// 编译错误在挂接时写入, 运行错误在每次求值后更新 (成功则清除)。关键帧是不可变的, 改动后是新的对象, 旧的记录自然作废。
    /// </summary>
    private sealed class KeyframeBinding(ExpressionRuntime runtime, Owner owner, Type valueType, IAnimatedProperty property) : IKeyframeExpressionBinding
    {
        private readonly OwnerScope _scope = new(owner);
        private readonly Dictionary<(IKeyframe Keyframe, bool InSlot), string> _errors = new(SlotComparer.Instance);

        public long Generation => runtime.Generation;

        public object Evaluate(IKeyframe keyframe, bool inSlot, string expression, double ms, ITimeResolver time, object value)
        {
            lock (runtime._gate)
            {
                var (fn, compileError) = runtime.Compile(expression);
                string? error = compileError;
                object result = value;
                if (fn is not null) result = runtime.Run(fn, _scope, valueType, ms, value, ExpressionKey.Keyframe(property, expression), out error);
                if (error is null) _errors.Remove((keyframe, inSlot));
                else _errors[(keyframe, inSlot)] = error;
                return result;
            }
        }

        public void SetError(IKeyframe keyframe, bool inSlot, string error) => _errors[(keyframe, inSlot)] = error;

        public string? ErrorOf(IKeyframe keyframe, bool inSlot) => _errors.GetValueOrDefault((keyframe, inSlot));

        public IEnumerable<(IKeyframe Keyframe, bool InSlot, string Message)> AllErrors() =>
            _errors.Select(e => (e.Key.Keyframe, e.Key.InSlot, e.Value)).ToList();

        /// <summary>关键帧按引用区分 (内容相同的两个关键帧是不同的关键帧)。</summary>
        private sealed class SlotComparer : IEqualityComparer<(IKeyframe Keyframe, bool InSlot)>
        {
            public static readonly SlotComparer Instance = new();

            public bool Equals((IKeyframe Keyframe, bool InSlot) a, (IKeyframe Keyframe, bool InSlot) b) =>
                ReferenceEquals(a.Keyframe, b.Keyframe) && a.InSlot == b.InSlot;

            public int GetHashCode((IKeyframe Keyframe, bool InSlot) x) =>
                HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(x.Keyframe), x.InSlot);
        }
    }

    private JsValue HostProperty(double kind, double lineIndex, double noteIndex, string id, double ms)
    {
        if (_chart is not { } chart) return JsValue.Undefined;
        int li = (int)lineIndex;
        if (li < 0 || li >= chart.Lines.Count) return JsValue.Undefined;
        var line = chart.Lines[li];
        IAnimatedProperty? prop;
        if (kind == 0)
        {
            prop = PropertyCatalog.Line.FirstOrDefault(d => d.Id == id)?.Get(line);
        }
        else
        {
            int ni = (int)noteIndex;
            if (ni < 0 || ni >= line.Notes.Count) return JsValue.Undefined;
            prop = PropertyCatalog.Note.FirstOrDefault(d => d.Id == id)?.Get(line.Notes[ni]);
        }
        if (prop is null) return JsValue.Undefined;
        return ToJs(prop.EvaluateBoxed(ms, chart.Rulers));
    }

    private double FindLine(string query)
    {
        if (_chart is not { } chart) return -1;
        var lines = chart.Lines;
        for (int i = 0; i < lines.Count; i++)
            if (lines[i].Id == query) return i;
        for (int i = 0; i < lines.Count; i++)
            if (lines[i].Name == query) return i;
        return -1;
    }

    private string HostName(double kind, double lineIndex, double noteIndex)
    {
        if (_chart is not { } chart || lineIndex < 0 || lineIndex >= chart.Lines.Count) return "";
        var line = chart.Lines[(int)lineIndex];
        return OwnerName(line, kind == 0 ? -1 : (int)noteIndex);
    }

    // ================= 值转换 =================

    private JsValue ToJs(object value) => value switch
    {
        double d => d,
        Vec2 v => _engine.Invoke(_vec, v.X, v.Y),
        bool b => b,
        NoteKind k => KindName(k),
        _ => JsValue.FromObject(_engine, value),
    };

    private static string KindName(NoteKind k) => k switch
    {
        NoteKind.Tap => "tap",
        NoteKind.Drag => "drag",
        NoteKind.Hold => "hold",
        NoteKind.Flick => "flick",
        _ => k.ToString().ToLowerInvariant(),
    };

    private sealed class ExpressionValueException(string message) : Exception(message);

    internal static object FromJs(JsValue v, Type type)
    {
        if (type == typeof(double))
        {
            double d = v.IsNumber() ? v.AsNumber() : v.IsBoolean() ? (v.AsBoolean() ? 1 : 0)
                : throw new ExpressionValueException($"表达式应返回数字, 实际是 {Describe(v)}。");
            return double.IsFinite(d) ? d : throw new ExpressionValueException("表达式返回了 NaN 或无穷大。");
        }
        if (type == typeof(Vec2))
        {
            if (v.IsArray())
            {
                var a = v.AsArray();
                if (a.Length >= 2 && a[0].IsNumber() && a[1].IsNumber()) return Finite(new Vec2(a[0].AsNumber(), a[1].AsNumber()));
            }
            else if (v.IsObject())
            {
                var o = v.AsObject();
                JsValue x = o.Get("x"), y = o.Get("y");
                if (x.IsNumber() && y.IsNumber()) return Finite(new Vec2(x.AsNumber(), y.AsNumber()));
            }
            else if (v.IsNumber())
            {
                return Finite(new Vec2(v.AsNumber(), v.AsNumber()));
            }
            throw new ExpressionValueException($"表达式应返回二维值 vec(x, y), 实际是 {Describe(v)}。");
        }
        if (type == typeof(bool))
        {
            if (v.IsBoolean()) return v.AsBoolean();
            if (v.IsNumber()) return v.AsNumber() != 0;
            throw new ExpressionValueException($"表达式应返回 true / false, 实际是 {Describe(v)}。");
        }
        if (type == typeof(NoteKind))
        {
            if (v.IsString())
            {
                string s = v.AsString().Trim();
                foreach (var k in Enum.GetValues<NoteKind>())
                    if (string.Equals(KindName(k), s, StringComparison.OrdinalIgnoreCase)) return k;
            }
            else if (v.IsNumber() && Enum.IsDefined(typeof(NoteKind), (int)v.AsNumber()))
            {
                return (NoteKind)(int)v.AsNumber();
            }
            throw new ExpressionValueException($"表达式应返回 \"tap\" \"drag\" \"hold\" \"flick\" 之一, 实际是 {Describe(v)}。");
        }
        throw new ExpressionValueException($"不支持的属性类型 {type.Name}。");
    }

    private static Vec2 Finite(Vec2 v) =>
        double.IsFinite(v.X) && double.IsFinite(v.Y) ? v : throw new ExpressionValueException("表达式返回了 NaN 或无穷大。");

    private static string Describe(JsValue v) => v.IsUndefined() ? "undefined" : v.IsNull() ? "null" : v.ToString();
}
