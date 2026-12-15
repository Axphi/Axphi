using System.Diagnostics;
using System.Reflection;

namespace Axphi.Presentation.Services;

/// <summary>以新进程启动自己。用 apphost (Axphi.exe) 运行时直接启动它; 用 "dotnet Axphi.dll" 运行时带上 dll 路径。</summary>
public sealed class ProcessInstanceLauncher : IInstanceLauncher
{
    public void LaunchNewInstance(string? projectPath = null)
    {
        string exe = Environment.ProcessPath ?? throw new InvalidOperationException("无法确定程序路径。");
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false };

        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            && Assembly.GetEntryAssembly()?.Location is { Length: > 0 } dll)
            psi.ArgumentList.Add(dll);

        if (projectPath is not null) psi.ArgumentList.Add(projectPath);
        Process.Start(psi);
    }
}
