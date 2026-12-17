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
/// </summary>
public static class MathExpressionCompiler
{
    public static bool TryCompile(string? source, [NotNullWhen(true)] out Func<double, double>? function, [NotNullWhen(false)] out string? error)
    {
        function = null;
        if (string.IsNullOrWhiteSpace(source))
        {
            error = "表达式为空。";
            return false;
        }
        try
        {
            var param = Expression.Parameter(typeof(double), "t");
            var body = new Parser(source, param).ParseAll();
            function = Expression.Lambda<Func<double, double>>(body, param).Compile();
            error = null;
            return true;
        }
        catch (MathSyntaxException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static Func<double, double> Compile(string source) =>
        TryCompile(source, out var fn, out var error) ? fn : throw new FormatException(error);

    private sealed class MathSyntaxException(string message) : Exception(message);

    private sealed class Parser(string src, ParameterExpression t)
    {
        private int _pos;

        private static readonly Dictionary<string, double> Constants = new(StringComparer.OrdinalIgnoreCase)
        {
            ["pi"] = Math.PI, ["e"] = Math.E, ["tau"] = Math.Tau,
            ["ln2"] = Math.Log(2), ["ln10"] = Math.Log(10), ["log2e"] = 1 / Math.Log(2), ["log10e"] = 1 / Math.Log(10),
            ["sqrt2"] = Math.Sqrt(2), ["sqrt1_2"] = Math.Sqrt(0.5),
        };

        public Expression ParseAll()
        {
            var e = ParseTernary();
            SkipWs();
            if (_pos < src.Length) throw Error($"多余的字符 '{src[_pos]}'");
            return e;
        }

        private Expression ParseTernary()
        {
            var cond = ParseComparison();
            if (!Accept("?")) return cond;
            var a = ParseTernary();
            Expect(":");
            var b = ParseTernary();
            return Expression.Condition(Expression.NotEqual(cond, Expression.Constant(0.0)), a, b);
        }

        private Expression ParseComparison()
        {
            var left = ParseAdditive();
            while (true)
            {
                Func<Expression, Expression, BinaryExpression>? op =
                    Accept("<=") ? Expression.LessThanOrEqual :
                    Accept(">=") ? Expression.GreaterThanOrEqual :
                    Accept("==") ? Expression.Equal :
                    Accept("!=") ? Expression.NotEqual :
                    Accept("<") ? Expression.LessThan :
                    Accept(">") ? Expression.GreaterThan : null;
                if (op is null) return left;
                var right = ParseAdditive();
                left = Expression.Condition(op(left, right), Expression.Constant(1.0), Expression.Constant(0.0));
            }
        }

        private Expression ParseAdditive()
        {
            var left = ParseMultiplicative();
            while (true)
            {
                if (Accept("+")) left = Expression.Add(left, ParseMultiplicative());
                else if (Accept("-")) left = Expression.Subtract(left, ParseMultiplicative());
                else return left;
            }
        }

        private Expression ParseMultiplicative()
        {
            var left = ParseUnary();
            while (true)
            {
                if (AcceptStar()) left = Expression.Multiply(left, ParseUnary());
                else if (Accept("/")) left = Expression.Divide(left, ParseUnary());
                else if (Accept("%")) left = Expression.Modulo(left, ParseUnary());
                else return left;
            }
        }

        // 一元负号优先级低于乘方: -t^2 = -(t^2)
        private Expression ParseUnary()
        {
            if (Accept("-")) return Expression.Negate(ParseUnary());
            if (Accept("+")) return ParseUnary();
            return ParsePower();
        }

        private Expression ParsePower()
        {
            var b = ParsePrimary();
            if (!Accept("^") && !Accept("**")) return b;
            var exp = ParseUnary(); // 右结合, 允许 2^-t
            return Call(nameof(Math.Pow), b, exp);
        }

        private Expression ParsePrimary()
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
                    var args = new List<Expression>();
                    if (!Accept(")"))
                    {
                        do args.Add(ParseTernary()); while (Accept(","));
                        Expect(")");
                    }
                    return js ? MakeJsFunction(name, args) : MakeFunction(name, args);
                }
                if (js)
                    return Constants.TryGetValue(name, out double jv) ? Expression.Constant(jv) : throw Error($"Math 里没有常量 '{name}'");
                if (name is "t" or "x") return t;
                if (Constants.TryGetValue(name, out double v)) return Expression.Constant(v);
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

        private Expression ParseNumber()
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
            return Expression.Constant(v);
        }

        /// <summary>Math.xxx(...): 与 JS 含义不同的几个单独处理, 其余同普通函数。</summary>
        private static Expression MakeJsFunction(string name, List<Expression> a) => name switch
        {
            "log" when a.Count == 1 => Call(nameof(Math.Log), a[0]),
            "round" when a.Count == 1 => Call(nameof(Math.Floor), Expression.Add(a[0], Expression.Constant(0.5))),
            _ => MakeFunction(name, a),
        };

        private static Expression MakeFunction(string name, List<Expression> a)
        {
            Expression Arity(int n, Func<Expression> make) =>
                a.Count == n ? make() : throw new MathSyntaxException($"函数 {name} 需要 {n} 个参数, 实际 {a.Count} 个");

            var zero = Expression.Constant(0.0);
            var one = Expression.Constant(1.0);
            return name.ToLowerInvariant() switch
            {
                "sin" or "cos" or "tan" or "asin" or "acos" or "atan" or "sinh" or "cosh" or "tanh"
                    or "sqrt" or "cbrt" or "abs" or "exp" or "floor" or "ceiling" or "log2" or "log10"
                    => Arity(1, () => Call(Capitalize(name), a[0])),
                "ceil" => Arity(1, () => Call(nameof(Math.Ceiling), a[0])),
                "trunc" => Arity(1, () => Call(nameof(Math.Truncate), a[0])),
                "log1p" => Arity(1, () => Call(nameof(Math.Log), Expression.Add(Expression.Constant(1.0), a[0]))),
                "expm1" => Arity(1, () => Expression.Subtract(Call(nameof(Math.Exp), a[0]), Expression.Constant(1.0))),
                "hypot" when a.Count >= 1 => Call(nameof(Math.Sqrt), a.Skip(1).Aggregate((Expression)Expression.Multiply(a[0], a[0]),
                    (acc, x) => Expression.Add(acc, Expression.Multiply(x, x)))),
                "round" => Arity(1, () => Expression.Call(typeof(Math).GetMethod(nameof(Math.Round), [typeof(double), typeof(MidpointRounding)])!,
                    a[0], Expression.Constant(MidpointRounding.AwayFromZero))),
                "ln" => Arity(1, () => Call(nameof(Math.Log), a[0])),
                "log" => a.Count == 2 ? Call(nameof(Math.Log), a[0], a[1]) : Arity(1, () => Call(nameof(Math.Log10), a[0])),
                "sign" => Arity(1, () => Expression.Convert(Call(nameof(Math.Sign), a[0]), typeof(double))),
                "frac" => Arity(1, () => Expression.Subtract(a[0], Call(nameof(Math.Floor), a[0]))),
                "atan2" => Arity(2, () => Call(nameof(Math.Atan2), a[0], a[1])),
                "pow" => Arity(2, () => Call(nameof(Math.Pow), a[0], a[1])),
                "min" when a.Count >= 2 => a.Skip(1).Aggregate(a[0], (acc, x) => Call(nameof(Math.Min), acc, x)),
                "max" when a.Count >= 2 => a.Skip(1).Aggregate(a[0], (acc, x) => Call(nameof(Math.Max), acc, x)),
                "clamp" => Arity(3, () => Call(nameof(Math.Min), Call(nameof(Math.Max), a[0], a[1]), a[2])),
                // lerp(a, b, k) = a + (b - a) k
                "lerp" => Arity(3, () => Expression.Add(a[0], Expression.Multiply(Expression.Subtract(a[1], a[0]), a[2]))),
                // step(edge, v) = v < edge ? 0 : 1
                "step" => Arity(2, () => Expression.Condition(Expression.LessThan(a[1], a[0]), zero, one)),
                "smoothstep" => Arity(3, () => Smoothstep(a[0], a[1], a[2])),
                _ => throw new MathSyntaxException($"未知的函数 '{name}' (或参数个数不对)"),
            };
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

        private static string Capitalize(string s) => char.ToUpperInvariant(s[0]) + s[1..].ToLowerInvariant();

        private static Expression Call(string method, params Expression[] args)
        {
            var types = Enumerable.Repeat(typeof(double), args.Length).ToArray();
            var mi = typeof(Math).GetMethod(method, BindingFlags.Public | BindingFlags.Static, types)
                     ?? throw new MathSyntaxException($"未知的函数 '{method}'");
            return Expression.Call(mi, args);
        }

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
