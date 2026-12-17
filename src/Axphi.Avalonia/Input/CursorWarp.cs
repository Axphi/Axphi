using System.Runtime.InteropServices;
using Avalonia;

namespace Axphi.Input;

/// <summary>
/// 把系统光标瞬移到屏幕上的某一点 (拖动数值时的屏幕边缘回环)。
/// <para>支持 Windows (SetCursorPos / GetCursorPos) 和 macOS (CGWarpMouseCursorPosition); 其他系统 <see cref="IsSupported"/> 为 false,
/// 调用方不回环。</para>
/// <para>Windows DPI: Avalonia 在 Windows 上把进程设为 Per-Monitor V2 DPI 感知, 这时 SetCursorPos / GetCursorPos、
/// <see cref="Visual.PointToScreen"/> 和 <c>Screen.Bounds</c> 用的都是同一套物理像素坐标, 不需要换算;
/// 移动后读回实际落点 (可能被 ClipCursor 等夹住), 而不是假定落在请求的位置。</para>
/// <para>macOS: CoreGraphics 用全局"点"坐标 (主屏左上角为原点, Y 向下)。Avalonia 的屏幕坐标与它同原点、同方向,
/// 但可能是点也可能是乘了缩放的像素, 所以开始拖动时 (<see cref="AreaAt"/>) 用光标的当前位置比一比, 定出换算比例。
/// 移动光标后系统默认会把鼠标输入冻结约 0.25 秒, 用 CGAssociateMouseAndMouseCursorPosition 立即恢复。
/// 移动光标不需要"辅助功能"权限。</para>
/// </summary>
internal static class CursorWarp
{
    public static bool IsSupported => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();

    /// <summary>macOS: Avalonia 屏幕坐标 / CoreGraphics 点 (1 或屏幕缩放)。</summary>
    private static double _macScale = 1;

    /// <summary><paramref name="visual"/> 上屏幕点 <paramref name="screenPoint"/> 所在屏幕的范围 (Avalonia 屏幕坐标); 不能移动光标时返回 null (不回环)。</summary>
    public static Presentation.Input.WrapArea? AreaAt(Visual visual, PixelPoint screenPoint)
    {
        if (!IsSupported) return null;
        if (OperatingSystem.IsWindows() && WindowsMonitorAt(screenPoint) is { } monitor) return monitor;
        if (Avalonia.Controls.TopLevel.GetTopLevel(visual)?.Screens?.ScreenFromPoint(screenPoint) is not { } screen) return null;
        if (OperatingSystem.IsMacOS() && !CalibrateMac(screenPoint, screen.Scaling)) return null;
        var b = screen.Bounds;
        return new Presentation.Input.WrapArea(b.X, b.Y, b.Right, b.Bottom);
    }

    /// <summary>
    /// Windows: 光标所在显示器的范围, 直接问系统 (MonitorFromPoint), 和 SetCursorPos / GetCursorPos 是同一套坐标,
    /// 不经过 Avalonia 的屏幕列表 (多显示器、不同缩放时那边的范围可能和光标坐标对不上, 光标就会在边缘 "撞墙")。
    /// </summary>
    private static Presentation.Input.WrapArea? WindowsMonitorAt(PixelPoint p)
    {
        try
        {
            var monitor = MonitorFromPoint(new POINT { X = p.X, Y = p.Y }, MonitorDefaultToNearest);
            var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
            if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info)) return null;
            var r = info.Monitor;
            return new Presentation.Input.WrapArea(r.Left, r.Top, r.Right, r.Bottom);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    /// <summary>回环诊断日志: 每次回环 / 异常情况一行, 写到临时目录的 Axphi\wrap-log.txt (超过 256 KB 时清空重写)。</summary>
    public static void Log(string message)
    {
        try
        {
            var dir = Path.Combine(Path.GetTempPath(), "Axphi");
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, "wrap-log.txt");
            if (File.Exists(file) && new FileInfo(file).Length > 256 * 1024) File.Delete(file);
            File.AppendAllText(file, $"{DateTime.Now:HH:mm:ss.fff} {message}{Environment.NewLine}");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>把光标移到 <paramref name="target"/> (Avalonia 屏幕坐标), 成功时 <paramref name="landed"/> 为实际落点。</summary>
    public static bool TryMoveTo(PixelPoint target, out PixelPoint landed)
    {
        landed = target;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                if (!SetCursorPos(target.X, target.Y))
                {
                    Log($"SetCursorPos({target.X}, {target.Y}) failed: {Marshal.GetLastWin32Error()}");
                    return false;
                }
                if (GetCursorPos(out var p)) landed = new PixelPoint(p.X, p.Y);
                return true;
            }
            if (OperatingSystem.IsMacOS())
            {
                var cg = new CGPoint { X = target.X / _macScale, Y = target.Y / _macScale };
                if (CGWarpMouseCursorPosition(cg) != 0) return false;
                CGAssociateMouseAndMouseCursorPosition(1);
                if (MacCursorLocation() is { } now)
                    landed = new PixelPoint((int)Math.Round(now.X * _macScale), (int)Math.Round(now.Y * _macScale));
                return true;
            }
            return false;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    /// <summary>
    /// 用光标当前位置定出 Avalonia 屏幕坐标与 CoreGraphics 点的比例: 候选只有 1 (Avalonia 也用点) 和屏幕缩放 (Avalonia 用像素),
    /// 取与实测比值最接近的。光标在原点附近量不准时沿用上次的比例。读不到光标位置时返回 false (不回环)。
    /// </summary>
    private static bool CalibrateMac(PixelPoint avalonia, double screenScaling)
    {
        try
        {
            if (MacCursorLocation() is not { } cg) return false;
            double cgLen = Math.Sqrt(cg.X * cg.X + cg.Y * cg.Y);
            double avLen = Math.Sqrt((double)avalonia.X * avalonia.X + (double)avalonia.Y * avalonia.Y);
            if (cgLen < 20) return true;
            double ratio = avLen / cgLen;
            double scaling = screenScaling > 0 ? screenScaling : 1;
            _macScale = Math.Abs(ratio - 1) <= Math.Abs(ratio - scaling) ? 1 : scaling;
            return true;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    /// <summary>macOS: 光标当前位置 (全局点坐标)。</summary>
    private static CGPoint? MacCursorLocation()
    {
        var ev = CGEventCreate(IntPtr.Zero);
        if (ev == IntPtr.Zero) return null;
        try
        {
            return CGEventGetLocation(ev);
        }
        finally
        {
            CFRelease(ev);
        }
    }

    // ---------- Windows ----------

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT point);

    private const uint MonitorDefaultToNearest = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int Size;
        public RECT Monitor;
        public RECT Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

    // ---------- macOS ----------

    private const string CoreGraphicsLib = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private const string CoreFoundationLib = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    [StructLayout(LayoutKind.Sequential)]
    private struct CGPoint
    {
        public double X;
        public double Y;
    }

    [DllImport(CoreGraphicsLib)]
    private static extern int CGWarpMouseCursorPosition(CGPoint newCursorPosition);

    [DllImport(CoreGraphicsLib)]
    private static extern int CGAssociateMouseAndMouseCursorPosition(int connected);

    [DllImport(CoreGraphicsLib)]
    private static extern IntPtr CGEventCreate(IntPtr source);

    [DllImport(CoreGraphicsLib)]
    private static extern CGPoint CGEventGetLocation(IntPtr evt);

    [DllImport(CoreFoundationLib)]
    private static extern void CFRelease(IntPtr cf);
}
