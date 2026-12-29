using System.Reflection;
using System.Runtime.Versioning;
using Xunit;

namespace SymbolGen.Core.Tests;

/// <summary>
/// 检查核心库的框架和依赖边界
/// </summary>
public sealed class AssemblyTests
{
    #region 核心库兼容性
    /// <summary>
    /// 验证核心库面向 .NET Standard 2.0 且不直接引用 Roslyn
    /// </summary>
    [Fact]
    public void CoreTargetsNetStandardWithoutRoslyn()
    {
        var core = Assembly.Load("SymbolGen.Core");

        Assert.Equal(
            ".NETStandard,Version=v2.0",
            core.GetCustomAttribute<TargetFrameworkAttribute>()?.FrameworkName
        );
        Assert.DoesNotContain(
            core.GetReferencedAssemblies(),
            reference =>
                reference.Name?.StartsWith(
                    "Microsoft.CodeAnalysis",
                    System.StringComparison.Ordinal
                ) == true
        );
    }
    #endregion
}
