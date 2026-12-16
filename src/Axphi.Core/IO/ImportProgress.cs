namespace Axphi.Core.IO;

/// <summary>导入 / 导出的进度。<see cref="Fraction"/> 为 0..1, 负数表示不确定。</summary>
public readonly record struct ImportProgress(string Stage, double Fraction = -1);
