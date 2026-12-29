using System.Globalization;
using System.Reflection;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace SymbolGen.Core.Tests;

/// <summary>
/// 通过独立编译和程序集回读验证生成结果
/// </summary>
public sealed class CSharpEmitterTests
{
    #region 常量与文档
    /// <summary>
    /// 验证特殊字符无法越过字面量或文档边界，并检查数值和可见性
    /// </summary>
    /// <param name="isPublic">是否公开生成类型</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ConstantsRoundTrip(bool isPublic)
    {
        const string value = "  中文😀\"; }\\u0041\\\r\n\t\0\u0085\u2028\u2029\ud800 ";
        const string doc = "说明😀<&>\"'\r\n\u0085\u2028\u2029#error injected";
        var model = new SymbolModel(
            "Demo.@namespace",
            "Values",
            OutputKind.Constants,
            new(
                [
                    new("class", value, Description: doc),
                    new("Min", "-2147483648", SymbolValueKind.Int32),
                    new("Max", " +02147483647 ", SymbolValueKind.Int32),
                    new("低", "-9223372036854775808", SymbolValueKind.Int64),
                    new("高", "9223372036854775807", SymbolValueKind.Int64),
                    new("Flag", " TRUE ", SymbolValueKind.Boolean),
                    new("flag", "False", SymbolValueKind.Boolean),
                ]
            )
        )
        {
            IsPublic = isPublic,
            Description = doc,
        };
        var source = Generate(model);
        Assert.Equal(new XElement("auto-generated").ToString(), source.Split('\n')[0].Substring(3));
        Assert.Contains("\nnamespace Demo.@namespace\n{\n", source);
        Assert.DoesNotContain('\r', source);
        Assert.Contains("        public const int Max = 2147483647;", source);
        var type = Compile(source, "Demo.namespace.Values", out var xml);
        Assert.Equal(isPublic, type.IsPublic);
        Assert.True(type.IsAbstract && type.IsSealed);
        Assert.Equal(7, type.GetFields().Length);
        Assert.Equal(value, type.GetField("class")!.GetRawConstantValue());
        Assert.Equal(int.MinValue, type.GetField("Min")!.GetRawConstantValue());
        Assert.Equal(int.MaxValue, type.GetField("Max")!.GetRawConstantValue());
        Assert.Equal(long.MinValue, type.GetField("低")!.GetRawConstantValue());
        Assert.Equal(long.MaxValue, type.GetField("高")!.GetRawConstantValue());
        Assert.Equal(true, type.GetField("Flag")!.GetRawConstantValue());
        Assert.Equal(false, type.GetField("flag")!.GetRawConstantValue());
        Assert.Equal(2, xml.Descendants("summary").Count(x => x.Value.Trim() == doc));
    }
    #endregion


    #region 枚举与确定性
    /// <summary>
    /// 验证跨文化生成保持顺序、转换后的拼写和同值别名
    /// </summary>
    [Fact]
    public void EnumPreservesAliasesAndOrder()
    {
        var model = new SymbolModel(
            "Demo",
            "State",
            OutputKind.Enum,
            new(
                [
                    new("idle-mode", "-01", SymbolValueKind.Int32),
                    new("alias", "-1", SymbolValueKind.Int32),
                    new("ready", "0", SymbolValueKind.Int32),
                ]
            ),
            NamingRule.PascalCase
        );
        var source = Generate(model);
        var previous = CultureInfo.CurrentCulture;
        try
        {
            var culture = new CultureInfo("tr-TR");
            culture.NumberFormat.NegativeSign = "~";
            CultureInfo.CurrentCulture = culture;
            Assert.Equal(source, Generate(model));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
        Assert.Equal(source, Generate(model));
        Assert.True(
            source.IndexOf("IdleMode =", StringComparison.Ordinal)
                < source.IndexOf("Alias =", StringComparison.Ordinal)
        );
        var type = Compile(source, "Demo.State", out _);
        Assert.Equal(typeof(int), Enum.GetUnderlyingType(type));
        Assert.Equal(-1, type.GetField("IdleMode")!.GetRawConstantValue());
        Assert.Equal(-1, type.GetField("Alias")!.GetRawConstantValue());
        Assert.Equal(0, type.GetField("Ready")!.GetRawConstantValue());
    }
    #endregion


    #region 输入诊断
    /// <summary>
    /// 任一输入非法时拒绝输出部分源码，并保留每项错误的位置
    /// </summary>
    [Fact]
    public void InvalidInputReturnsOnlyDiagnostics()
    {
        var root = new SourceLocation("demo", 1);
        var at = new SourceLocation("demo", 3, 5);
        var model = new SymbolModel(
            "Demo",
            "Values",
            OutputKind.Constants,
            new(
                [
                    new("Valid", "ok"),
                    new("X; }", "1; }", SymbolValueKind.Int32, "\0", at),
                    new("Overflow", "9223372036854775808", SymbolValueKind.Int64),
                ]
            ),
            Location: root
        )
        {
            Description = "\ud800",
        };
        var result = CSharpEmitter.Generate(model);
        Assert.Null(result.Source);
        Assert.Equal(
            new[]
            {
                "InvalidDescription",
                "InvalidDescription",
                "InvalidValue",
                "InvalidName",
                "InvalidValue",
            },
            result.Errors.Select(x => x.Code)
        );
        Assert.Equal(new[] { root, at, at, at, root }, result.Errors.Select(x => x.Location));
    }
    #endregion


    #region 编译验证
    /// <summary>
    /// 要求合法模型无诊断并返回完整源码
    /// </summary>
    /// <param name="model">待生成的目标</param>
    /// <returns>可供编译的源码</returns>
    private static string Generate(SymbolModel model)
    {
        var result = CSharpEmitter.Generate(model);
        Assert.Empty(result.Errors);
        return Assert.IsType<string>(result.Source);
    }

    /// <summary>
    /// 仅引用基础运行库，按 C# 5 编译并读取程序集和 XML 文档
    /// </summary>
    /// <param name="source">生成源码</param>
    /// <param name="name">目标类型全名</param>
    /// <param name="xml">编译器输出的文档</param>
    /// <returns>加载后的目标类型</returns>
    private static Type Compile(string source, string name, out XDocument xml)
    {
        var tree = CSharpSyntaxTree.ParseText(
            source,
            new CSharpParseOptions(LanguageVersion.CSharp5, DocumentationMode.Diagnose)
        );
        var compilation = CSharpCompilation.Create(
            "Sample",
            [tree],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary)
        );
        using var dll = new MemoryStream();
        using var docs = new MemoryStream();
        var result = compilation.Emit(dll, xmlDocumentationStream: docs);
        Assert.Empty(result.Diagnostics);
        docs.Position = 0;
        xml = XDocument.Load(docs);
        return Assembly.Load(dll.ToArray()).GetType(name, true)!;
    }
    #endregion
}
