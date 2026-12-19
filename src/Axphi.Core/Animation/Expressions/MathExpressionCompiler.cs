using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;

namespace Axphi.Core.Animation.Expressions;

/// <summary>
/// 把单变量数学表达式编译成 <see cref="Func{Double, Double}"/>。
/// <para>变量: t (别名 x)。常量 (不分大小写): pi, e, tau, ln2, ln10, log2e, log10e, sqrt2, sqrt1_2。</para>
/// <para>运算符 (优先级从低到高): ?: , 比较 (&lt; &lt;= &gt; &gt;= == !=, 结果为 1/0), + -, * / %, 一元 + -, ^ 或 ** (右结合)。</para>
/// <para>函数: sin cos tan asin acos atan atan2 sinh cosh tanh sqrt cbrt abs sign exp ln log log2 log10 log1p expm1
/// pow hypot min max floor ceil round trunc frac clamp lerp step smoothstep。</para>
/// <para>也接受 JS 写法 (属性表达式是 JS, 用户习惯这么写): <c>x**2</c>、<c>Math.sin(x)</c>、<c>Math.PI</c>。
/// 带 <c>Math.</c> 前缀时按 JS 的含义: <c>Math.log</c> 是自然对数, <c>Math.round</c> 是 .5 向上取整。</para>
/// <para>先解析成语法树 (<see cref="Node"/>), 再编译成委托 (<see cref="TryCompile"/>), 或写成等价的 JavaScript 表达式
/// (<see cref="TryToJavaScript"/>, 缓动"转成表达式"用: 属性表达式是 JS)。</para>
/// </summary>
public static class MathExpressionCompiler
{
    /// <summary>数值框中的常量算式。复用缓动公式的运算符和函数，不接受时间变量。</summary>
    public static bool TryNumber(string? text, out double value)
    {
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            return double.IsFinite(value);
        if (!TryParse(text, out var tree, out _, allowVariable: false)) return false;
        try
        {
            value = Expression.Lambda<Func<double>>(ToLinq(tree, Expression.Parameter(typeof(double)))).Compile(preferInterpretation: true)();
            return double.IsFinite(value);
        }
        catch (ArithmeticException) { return false; }
    }

    public static bool TryCompile(string? source, [NotNullWhen(true)] out Func<double, double>? function, [NotNullWhen(false)] out string? error)
    {
        function = null;
        if (!TryParse(source, out var tree, out error)) return false;
        var param = Expression.Parameter(typeof(double), "t");
        function = Expression.Lambda<Func<double, double>>(ToLinq(tree, param), param).Compile();
        return true;
    }

    public static Func<double, double> Compile(string source) =>
        TryCompile(source, out var fn, out var error) ? fn : throw new FormatException(error);

    /// <summary>
    /// 写成 JavaScript 表达式 (变量换成 <paramref name="variable"/>), 求值结果与 <see cref="TryCompile"/> 的委托相同
    /// (同样的运算顺序; JS 的 Math 函数与 .NET 的相同或只差末位舍入)。
    /// </summary>
    public static bool TryToJavaScript(string? source, string variable, [NotNullWhen(true)] out string? javaScript, [NotNullWhen(false)] out string? error)
    {
        javaScript = null;
        if (!TryParse(source, out var tree, out error)) return false;
        javaScript = ToJs(tree, variable);
        return true;
    }

    private static bool TryParse(string? source, [NotNullWhen(true)] out Node? tree, [NotNullWhen(false)] out string? error, bool allowVariable = true)
    {
        tree = null;
        if (string.IsNullOrWhiteSpace(source))
        {
            error = "表达式为空。";
            return false;
        }
        try
        {
            tree = new Parser(source, allowVariable).ParseAll();
            error = null;
            return true;
        }
        catch (MathSyntaxException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private sealed class MathSyntaxException(string message) : Exception(message);

    // ================= 语法树 =================

    private abstract record Node;
    private sealed record Num(double Value) : Node;
    private sealed record Var : Node { public static readonly Var Instance = new(); }
    private sealed record Neg(Node Operand) : Node;
    /// <summary>+ - * / % 和乘方 ^。</summary>
    private sealed record Bin(char Op, Node Left, Node Right) : Node;
    /// <summary>比较, 结果为 1 / 0。</summary>
    private sealed record Cmp(string Op, Node Left, Node Right) : Node;
    /// <summary>条件 (条件不为 0 时取 <see cref="A"/>)。</summary>
    private sealed record Cond(Node Test, Node A, Node B) : Node;
    /// <summary>函数 (名字已规范化, 参数个数已检查)。</summary>
    private sealed record Fn(string Name, IReadOnlyList<Node> Args) : Node;

    // ================= 编译成委托 =================

    private static Expression ToLinq(Node n, ParameterExpression t)
    {
        Expression L(Node x) => ToLinq(x, t);
        var zero = Expression.Constant(0.0);
        var one = Expression.Constant(1.0);
        switch (n)
        {
            case Num v: return Expression.Constant(v.Value);
            case Var: return t;
            case Neg g: return Expression.Negate(L(g.Operand));
            case Bin b:
                return b.Op switch
                {
                    '+' => Expression.Add(L(b.Left), L(b.Right)),
                    '-' => Expression.Subtract(L(b.Left), L(b.Right)),
                    '*' => Expression.Multiply(L(b.Left), L(b.Right)),
                    '/' => Expression.Divide(L(b.Left), L(b.Right)),
                    '%' => Expression.Modulo(L(b.Left), L(b.Right)),
                    _ => Call(nameof(Math.Pow), L(b.Left), L(b.Right)),
                };
            case Cmp c:
                Func<Expression, Expression, BinaryExpression> op = c.Op switch
                {
                    "<=" => Expression.LessThanOrEqual,
                    ">=" => Expression.GreaterThanOrEqual,
                    "==" => Expression.Equal,
                    "!=" => Expression.NotEqual,
                    "<" => Expression.LessThan,
                    _ => Expression.GreaterThan,
                };
                return Expression.Condition(op(L(c.Left), L(c.Right)), one, zero);
            case Cond c:
                return Expression.Condition(Expression.NotEqual(L(c.Test), zero), L(c.A), L(c.B));
            case Fn f:
                var a = f.Args.Select(L).ToList();
                return f.Name switch
                {
                    "Sin" or "Cos" or "Tan" or "Asin" or "Acos" or "Atan" or "Sinh" or "Cosh" or "Tanh" or "Sqrt" or "Cbrt"
                        or "Abs" or "Exp" or "Floor" or "Ceiling" or "Log2" or "Log10" or "Truncate" or "Atan2" or "Pow"
                        => Call(f.Name, [.. a]),
                    "ln" => Call(nameof(Math.Log), a[0]),
                    "logb" => Call(nameof(Math.Log), a[0], a[1]),
                    "log1p" => Call(nameof(Math.Log), Expression.Add(one, a[0])),
                    "expm1" => Expression.Subtract(Call(nameof(Math.Exp), a[0]), one),
                    "hypot" => Call(nameof(Math.Sqrt), a.Skip(1).Aggregate((Expression)Expression.Multiply(a[0], a[0]),
                        (acc, x) => Expression.Add(acc, Expression.Multiply(x, x)))),
                    "round" => Expression.Call(typeof(Math).GetMethod(nameof(Math.Round), [typeof(double), typeof(MidpointRounding)])!,
                        a[0], Expression.Constant(MidpointRounding.AwayFromZero)),
                    "jsround" => Call(nameof(Math.Floor), Expression.Add(a[0], Expression.Constant(0.5))),
                    "sign" => Expression.Convert(Call(nameof(Math.Sign), a[0]), typeof(double)),
                    "frac" => Expression.Subtract(a[0], Call(nameof(Math.Floor), a[0])),
                    "min" => a.Skip(1).Aggregate(a[0], (acc, x) => Call(nameof(Math.Min), acc, x)),
                    "max" => a.Skip(1).Aggregate(a[0], (acc, x) => Call(nameof(Math.Max), acc, x)),
                    "clamp" => Call(nameof(Math.Min), Call(nameof(Math.Max), a[0], a[1]), a[2]),
                    // lerp(a, b, k) = a + (b - a) k
                    "lerp" => Expression.Add(a[0], Expression.Multiply(Expression.Subtract(a[1], a[0]), a[2])),
                    // step(edge, v) = v < edge ? 0 : 1
                    "step" => Expression.Condition(Expression.LessThan(a[1], a[0]), zero, one),
                    "smoothstep" => Smoothstep(a[0], a[1], a[2]),
                    _ => throw new InvalidOperationException(f.Name),
                };
            default:
                throw new InvalidOperationException(n.GetType().Name);
        }
    }

    private static Expression Smoothstep(Expression e0, Expression e1, Expression v)
    {
        // k = clamp((v - e0) / (e1 - e0), 0, 1); k*k*(3 - 2k)
        var k = Expression.Variable(typeof(double), "k");
        var raw = Expression.Divide(Expression.Subtract(v, e0), Expression.Subtract(e1, e0));
        var clamped = Call(nameof(Math.Min), Call(nameof(Math.Max), raw, Expression.Constant(0.0)), Expression.Constant(1.0));
        return Expression.Block([k],
            Expression.Assign(k, clamped),
            Expression.Multiply(Expression.Multiply(k, k),
                Expression.Subtract(Expression.Constant(3.0), Expression.Multiply(Expression.Constant(2.0), k))));
    }

    private static Expression Call(string method, params Expression[] args)
    {
        var types = Enumerable.Repeat(typeof(double), args.Length).ToArray();
        var mi = typeof(Math).GetMethod(method, BindingFlags.Public | BindingFlags.Static, types)
                 ?? throw new MathSyntaxException($"未知的函数 '{method}'");
        return Expression.Call(mi, args);
    }

    // ================= 写成 JavaScript =================

    /// <summary>数的精确写法 (可原样读回); 非有限数写成 JS 的 Infinity / NaN。</summary>
    public static string JsNumber(double v) =>
        double.IsNaN(v) ? "NaN" : double.IsPositiveInfinity(v) ? "Infinity" : double.IsNegativeInfinity(v) ? "(-Infinity)"
        : v < 0 || (v == 0 && double.IsNegative(v)) ? "(" + v.ToString("R", CultureInfo.InvariantCulture) + ")"
        : v.ToString("R", CultureInfo.InvariantCulture);

    private static string ToJs(Node n, string x)
    {
        string J(Node y) => ToJs(y, x);
        string Args(IEnumerable<Node> args) => string.Join(", ", args.Select(J));
        switch (n)
        {
            case Num v: return JsNumber(v.Value);
            case Var: return x;
            case Neg g: return $"(-{J(g.Operand)})";
            case Bin b: return b.Op == '^' ? $"Math.pow({J(b.Left)}, {J(b.Right)})" : $"({J(b.Left)} {b.Op} {J(b.Right)})";
            case Cmp c: return $"({J(c.Left)} {c.Op} {J(c.Right)} ? 1 : 0)";
            case Cond c: return $"({J(c.Test)} !== 0 ? {J(c.A)} : {J(c.B)})";
            case Fn f:
                var a = f.Args;
                return f.Name switch
                {
                    "Ceiling" => $"Math.ceil({J(a[0])})",
                    "Truncate" => $"Math.trunc({J(a[0])})",
                    "Sin" or "Cos" or "Tan" or "Asin" or "Acos" or "Atan" or "Sinh" or "Cosh" or "Tanh" or "Sqrt" or "Cbrt"
                        or "Abs" or "Exp" or "Floor" or "Log2" or "Log10" or "Atan2" or "Pow"
                        => $"Math.{char.ToLowerInvariant(f.Name[0])}{f.Name[1..]}({Args(a)})",
                    "ln" => $"Math.log({J(a[0])})",
                    "logb" => $"(Math.log({J(a[0])}) / Math.log({J(a[1])}))",
                    "log1p" => $"Math.log(1 + {J(a[0])})",
                    "expm1" => $"(Math.exp({J(a[0])}) - 1)",
                    "hypot" => $"(function ({string.Join(", ", a.Select((_, i) => "a" + i))}) {{ return Math.sqrt({string.Join(" + ", a.Select((_, i) => $"a{i} * a{i}"))}); }})({Args(a)})",
                    // .NET 的 MidpointRounding.AwayFromZero: 整数部分 + (小数部分绝对值 ≥ 0.5 时进一位)
                    "round" => $"(function (v) {{ var i = Math.trunc(v), f = v - i; return Math.abs(f) >= 0.5 ? i + Math.sign(f) : i; }})({J(a[0])})",
                    "jsround" => $"Math.floor({J(a[0])} + 0.5)",
                    "sign" => $"Math.sign({J(a[0])})",
                    "frac" => $"(function (v) {{ return v - Math.floor(v); }})({J(a[0])})",
                    "min" => a.Skip(1).Aggregate(J(a[0]), (acc, y) => $"Math.min({acc}, {J(y)})"),
                    "max" => a.Skip(1).Aggregate(J(a[0]), (acc, y) => $"Math.max({acc}, {J(y)})"),
                    "clamp" => $"Math.min(Math.max({J(a[0])}, {J(a[1])}), {J(a[2])})",
                    "lerp" => $"(function (p, q, k) {{ return p + (q - p) * k; }})({Args(a)})",
                    "step" => $"({J(a[1])} < {J(a[0])} ? 0 : 1)",
                    "smoothstep" => $"(function (e0, e1, v) {{ var k = Math.min(Math.max((v - e0) / (e1 - e0), 0), 1); return k * k * (3 - 2 * k); }})({Args(a)})",
                    _ => throw new InvalidOperationException(f.Name),
                };
            default:
                throw new InvalidOperationException(n.GetType().Name);
        }
    }

    // ================= 解析 =================

    private sealed class Parser(string src, bool allowVariable)
    {
        private int _pos;

        private static readonly Dictionary<string, double> Constants = new(StringComparer.OrdinalIgnoreCase)
        {
            ["pi"] = Math.PI, ["e"] = Math.E, ["tau"] = Math.Tau,
            ["ln2"] = Math.Log(2), ["ln10"] = Math.Log(10), ["log2e"] = 1 / Math.Log(2), ["log10e"] = 1 / Math.Log(10),
            ["sqrt2"] = Math.Sqrt(2), ["sqrt1_2"] = Math.Sqrt(0.5),
        };

        public Node ParseAll()
        {
            var e = ParseTernary();
            SkipWs();
            if (_pos < src.Length) throw Error($"多余的字符 '{src[_pos]}'");
            return e;
        }

        private Node ParseTernary()
        {
            var cond = ParseComparison();
            if (!Accept("?")) return cond;
            var a = ParseTernary();
            Expect(":");
            var b = ParseTernary();
            return new Cond(cond, a, b);
        }

        private Node ParseComparison()
        {
            var left = ParseAdditive();
            while (true)
            {
                string? op = Accept("<=") ? "<=" : Accept(">=") ? ">=" : Accept("==") ? "==" : Accept("!=") ? "!="
                    : Accept("<") ? "<" : Accept(">") ? ">" : null;
                if (op is null) return left;
                left = new Cmp(op, left, ParseAdditive());
            }
        }

        private Node ParseAdditive()
        {
            var left = ParseMultiplicative();
            while (true)
            {
                if (Accept("+")) left = new Bin('+', left, ParseMultiplicative());
                else if (Accept("-")) left = new Bin('-', left, ParseMultiplicative());
                else return left;
            }
        }

        private Node ParseMultiplicative()
        {
            var left = ParseUnary();
            while (true)
            {
                if (AcceptStar()) left = new Bin('*', left, ParseUnary());
                else if (Accept("/")) left = new Bin('/', left, ParseUnary());
                else if (Accept("%")) left = new Bin('%', left, ParseUnary());
                else return left;
            }
        }

        // 一元负号优先级低于乘方: -t^2 = -(t^2)
        private Node ParseUnary()
        {
            if (Accept("-")) return new Neg(ParseUnary());
            if (Accept("+")) return ParseUnary();
            return ParsePower();
        }

        private Node ParsePower()
        {
            var b = ParsePrimary();
            if (!Accept("^") && !Accept("**")) return b;
            var exp = ParseUnary(); // 右结合, 允许 2^-t
            return new Bin('^', b, exp);
        }

        private Node ParsePrimary()
        {
            SkipWs();
            if (_pos >= src.Length) throw Error("表达式意外结束");

            if (Accept("("))
            {
                var e = ParseTernary();
                Expect(")");
                return e;
            }

            char c = src[_pos];
            if (char.IsAsciiDigit(c) || c == '.') return ParseNumber();
            if (char.IsAsciiLetter(c) || c == '_')
            {
                string name = ReadIdentifier();
                // JS 写法: Math.sin(x)、Math.PI
                bool js = false;
                if (name.Equals("Math", StringComparison.OrdinalIgnoreCase) && _pos < src.Length && src[_pos] == '.')
                {
                    _pos++;
                    if (_pos >= src.Length || !(char.IsAsciiLetter(src[_pos]) || src[_pos] == '_')) throw Error("Math. 后面缺少函数名或常量");
                    name = ReadIdentifier();
                    js = true;
                }

                if (Accept("("))
                {
                    var args = new List<Node>();
                    if (!Accept(")"))
                    {
                        do args.Add(ParseTernary()); while (Accept(","));
                        Expect(")");
                    }
                    return js ? MakeJsFunction(name, args) : MakeFunction(name, args);
                }
                if (js)
                    return Constants.TryGetValue(name, out double jv) ? new Num(jv) : throw Error($"Math 里没有常量 '{name}'");
                if (allowVariable && name is ("t" or "x")) return Var.Instance;
                if (Constants.TryGetValue(name, out double v)) return new Num(v);
                throw Error($"未知的标识符 '{name}'");
            }
            throw Error($"意外的字符 '{c}'");
        }

        private string ReadIdentifier()
        {
            int start = _pos;
            while (_pos < src.Length && (char.IsAsciiLetterOrDigit(src[_pos]) || src[_pos] == '_')) _pos++;
            return src[start.._pos];
        }

        private Node ParseNumber()
        {
            int start = _pos;
            while (_pos < src.Length && (char.IsAsciiDigit(src[_pos]) || src[_pos] == '.')) _pos++;
            if (_pos < src.Length && (src[_pos] is 'e' or 'E'))
            {
                int save = _pos++;
                if (_pos < src.Length && (src[_pos] is '+' or '-')) _pos++;
                if (_pos < src.Length && char.IsAsciiDigit(src[_pos]))
                    while (_pos < src.Length && char.IsAsciiDigit(src[_pos])) _pos++;
                else _pos = save; // 不是科学计数法, 回退 (例如 "2e" 里的 e 常量会报错, 而不是误吞)
            }
            var text = src[start.._pos];
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                throw Error($"无法识别的数字 '{text}'");
            return new Num(v);
        }

        /// <summary>Math.xxx(...): 与 JS 含义不同的几个单独处理, 其余同普通函数。</summary>
        private static Node MakeJsFunction(string name, List<Node> a) => name switch
        {
            "log" when a.Count == 1 => new Fn("ln", a),
            "round" when a.Count == 1 => new Fn("jsround", a),
            _ => MakeFunction(name, a),
        };

        private static Node MakeFunction(string name, List<Node> a)
        {
            Node Arity(int n, string canonical) =>
                a.Count == n ? new Fn(canonical, a) : throw new MathSyntaxException($"函数 {name} 需要 {n} 个参数, 实际 {a.Count} 个");

            return name.ToLowerInvariant() switch
            {
                "sin" or "cos" or "tan" or "asin" or "acos" or "atan" or "sinh" or "cosh" or "tanh"
                    or "sqrt" or "cbrt" or "abs" or "exp" or "floor" or "ceiling" or "log2" or "log10"
                    => Arity(1, Capitalize(name)),
                "ceil" => Arity(1, nameof(Math.Ceiling)),
                "trunc" => Arity(1, nameof(Math.Truncate)),
                "log1p" => Arity(1, "log1p"),
                "expm1" => Arity(1, "expm1"),
                "hypot" when a.Count >= 1 => new Fn("hypot", a),
                "round" => Arity(1, "round"),
                "ln" => Arity(1, "ln"),
                "log" => a.Count == 2 ? new Fn("logb", a) : Arity(1, nameof(Math.Log10)),
                "sign" => Arity(1, "sign"),
                "frac" => Arity(1, "frac"),
                "atan2" => Arity(2, nameof(Math.Atan2)),
                "pow" => Arity(2, nameof(Math.Pow)),
                "min" when a.Count >= 2 => new Fn("min", a),
                "max" when a.Count >= 2 => new Fn("max", a),
                "clamp" => Arity(3, "clamp"),
                "lerp" => Arity(3, "lerp"),
                "step" => Arity(2, "step"),
                "smoothstep" => Arity(3, "smoothstep"),
                _ => throw new MathSyntaxException($"未知的函数 '{name}' (或参数个数不对)"),
            };
        }

        private static string Capitalize(string s) => char.ToUpperInvariant(s[0]) + s[1..].ToLowerInvariant();

        private bool Accept(string token)
        {
            SkipWs();
            if (string.CompareOrdinal(src, _pos, token, 0, token.Length) != 0) return false;
            _pos += token.Length;
            return true;
        }

        /// <summary>乘号 *, 但不是乘方 ** 的前半。</summary>
        private bool AcceptStar()
        {
            SkipWs();
            if (_pos >= src.Length || src[_pos] != '*' || (_pos + 1 < src.Length && src[_pos + 1] == '*')) return false;
            _pos++;
            return true;
        }

        private void Expect(string token)
        {
            if (!Accept(token)) throw Error($"缺少 '{token}'");
        }

        private void SkipWs()
        {
            while (_pos < src.Length && char.IsWhiteSpace(src[_pos])) _pos++;
        }

        private MathSyntaxException Error(string message) => new($"{message} (位置 {_pos + 1})");
    }
}
