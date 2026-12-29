using System.Reflection;
using System.Runtime.Versioning;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace SymbolGen.Generator.Tests;

/// <summary>
/// 检查生成器程序集和测试宿主的基础环境
/// </summary>
public sealed class HostTests
{
    #region 生成器宿主兼容性
    /// <summary>
    /// 验证生成器程序集面向 .NET Standard 2.0
    /// </summary>
    [Fact]
    public void GeneratorTargetsNetStandard()
    {
        var generator = Assembly.Load("SymbolGen.Generator");

        Assert.Equal(
            ".NETStandard,Version=v2.0",
            generator.GetCustomAttribute<TargetFrameworkAttribute>()?.FrameworkName
        );
    }

    /// <summary>
    /// 验证 Roslyn 可以在没有注册生成器时运行驱动
    /// </summary>
    [Fact]
    public void EmptyDriverRunsWithoutDiagnostics()
    {
        var compilation = CSharpCompilation.Create("HostProbe");
        var driver = CSharpGeneratorDriver.Create(System.Array.Empty<ISourceGenerator>());

        var result = driver.RunGenerators(compilation).GetRunResult();

        Assert.Empty(result.Diagnostics);
        Assert.Empty(result.GeneratedTrees);
    }
    #endregion
}
