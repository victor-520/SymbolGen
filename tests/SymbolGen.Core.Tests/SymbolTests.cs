using System.Globalization;
using Xunit;

namespace SymbolGen.Core.Tests;

/// <summary>
/// 验证核心模型、名称转换与诊断的稳定性
/// </summary>
public sealed class SymbolTests
{
    #region 成员命名
    /// <summary>
    /// 检查保留模式和分段转换的拼写边界
    /// </summary>
    /// <param name="raw">输入名称</param>
    /// <param name="rule">命名规则</param>
    /// <param name="expected">目标名称，非法输入为空</param>
    [Theory]
    [InlineData("Text.Primary", NamingRule.PascalCase, "TextPrimary")]
    [InlineData("Table.Header.Background", NamingRule.PascalCase, "TableHeaderBackground")]
    [InlineData("Motor_Start", NamingRule.PascalCase, "MotorStart")]
    [InlineData("motor-stop", NamingRule.PascalCase, "MotorStop")]
    [InlineData(" HTTP__server- id ", NamingRule.PascalCase, "HTTPServerId")]
    [InlineData("电机.启动", NamingRule.PascalCase, "电机启动")]
    [InlineData("Δx_2", NamingRule.Preserve, "Δx_2")]
    [InlineData("e\u0301", NamingRule.Preserve, "e\u0301")]
    [InlineData("3d-view", NamingRule.PascalCase, "_3dView")]
    [InlineData("9Start", NamingRule.Preserve, "_9Start")]
    [InlineData("class", NamingRule.Preserve, "@class")]
    [InlineData("class", NamingRule.PascalCase, "Class")]
    [InlineData("@int", NamingRule.Preserve, "@int")]
    [InlineData("@int", NamingRule.PascalCase, "Int")]
    [InlineData("iD", NamingRule.PascalCase, "ID")]
    [InlineData("状态", NamingRule.Preserve, "状态")]
    [InlineData("a+b", NamingRule.Preserve, null)]
    [InlineData("a.b", NamingRule.Preserve, null)]
    [InlineData("a/b", NamingRule.PascalCase, null)]
    [InlineData("a\u200Db", NamingRule.Preserve, null)]
    [InlineData("a\nb", NamingRule.PascalCase, null)]
    [InlineData("@", NamingRule.Preserve, null)]
    [InlineData("._- ", NamingRule.PascalCase, null)]
    [InlineData("", NamingRule.Preserve, null)]
    [InlineData(null, NamingRule.PascalCase, null)]
    public void ConvertsNames(string? raw, NamingRule rule, string? expected) =>
        Assert.Equal(expected, SymbolNaming.GetMemberName(raw, rule));
    #endregion


    #region 输入快照
    /// <summary>
    /// 检查快照隔离、顺序比较和原始值保留
    /// </summary>
    [Fact]
    public void PreservesInputAndComparesByContent()
    {
        var first = new SymbolMember(
            "motor.start",
            "  开始\n\"\\  ",
            Description: "启动",
            Location: new("data", 1, 2)
        );
        var second = new SymbolMember("motor.end", "+002", SymbolValueKind.Int32);
        var items = new[] { first, second };
        var model = new SymbolModel(
            "Demo.设备",
            "Keys",
            OutputKind.Constants,
            new(items),
            NamingRule.PascalCase
        );
        Array.Reverse(items);
        Assert.NotEqual(model, model with { Members = new(items) });
        var copy = model with { Members = new([first with { }, second with { }]) };
        Assert.Equal(model, copy);
        Assert.Equal(model.GetHashCode(), copy.GetHashCode());
        var result = SymbolValidator.Validate(model);
        Assert.Equal(result, SymbolValidator.Validate(copy));
        Assert.Empty(result.Errors);
        Assert.Equal("motor.start", model.Members[0].Name);
        Assert.Equal(first with { Name = "MotorStart" }, result.Model!.Members[0]);
        Assert.Equal(second with { Name = "MotorEnd" }, result.Model.Members[1]);
    }
    #endregion


    #region 诊断定位
    /// <summary>
    /// 验证保留模式允许仅大小写不同的声明
    /// </summary>
    [Fact]
    public void ComparesNamesOrdinally()
    {
        var model = new SymbolModel(
            "Demo.@class",
            "@enum",
            OutputKind.Constants,
            new([new("Id", "1"), new("id", "2")])
        );
        Assert.Equal(model, SymbolValidator.Validate(model).Model);
    }

    /// <summary>
    /// 检查目标名称缺失、非法分段和受限类型名
    /// </summary>
    /// <param name="ns">目标命名空间</param>
    /// <param name="type">类型名</param>
    /// <param name="code">预期诊断代码</param>
    [Theory]
    [InlineData(null, "Keys", "InvalidNamespace")]
    [InlineData("Demo.class", "Keys", "InvalidNamespace")]
    [InlineData("Demo.9", "Keys", "InvalidNamespace")]
    [InlineData("Demo", null, "InvalidTypeName")]
    [InlineData("Demo", "record", "InvalidTypeName")]
    [InlineData("Demo", "A.B", "InvalidTypeName")]
    public void ChecksTargetNames(string? ns, string? type, string code)
    {
        var result = SymbolValidator.Validate(
            new(ns, type, OutputKind.Constants, new([new("Id", "1")]))
        );
        Assert.Equal(code, Assert.Single(result.Errors).Code);
    }

    /// <summary>
    /// 区分原名重复和转换冲突并保留双方位置
    /// </summary>
    /// <param name="left">首次声明</param>
    /// <param name="right">后续声明</param>
    /// <param name="rule">命名规则</param>
    /// <param name="code">预期错误代码</param>
    [Theory]
    [InlineData("a", "a", NamingRule.Preserve, "DuplicateName")]
    [InlineData("a.b", "a-b", NamingRule.PascalCase, "NameConflict")]
    [InlineData("class", "@class", NamingRule.Preserve, "NameConflict")]
    [InlineData("1", "_1", NamingRule.Preserve, "NameConflict")]
    public void ReportsBothLocations(string left, string right, NamingRule rule, string code)
    {
        var start = new SourceLocation("data", 1, 1);
        var end = new SourceLocation("data", 2, 1);
        var result = SymbolValidator.Validate(
            new(
                "Demo",
                "Keys",
                OutputKind.Constants,
                new([new(left, "1", Location: start), new(right, "2", Location: end)]),
                rule
            )
        );
        Assert.Null(result.Model);
        var error = Assert.Single(result.Errors);
        Assert.Equal(code, error.Code);
        Assert.Equal(start, error.RelatedLocation);
        Assert.Equal(end, error.Location);
    }

    /// <summary>
    /// 检查无效配置的错误顺序和来源回退
    /// </summary>
    [Fact]
    public void CollectsTargetErrors()
    {
        var source = new SourceLocation("config");
        var result = SymbolValidator.Validate(
            new("Demo..X", "class", (OutputKind)99, new([]), (NamingRule)99, source)
        );
        Assert.Null(result.Model);
        Assert.Equal(
            new[]
            {
                "InvalidNamespace",
                "InvalidTypeName",
                "InvalidOutput",
                "InvalidNaming",
                "MissingMembers",
            },
            result.Errors.Select(e => e.Code)
        );
        Assert.All(result.Errors, e => Assert.Equal(source, e.Location));
    }

    /// <summary>
    /// 检查无效成员不能进入生成模型
    /// </summary>
    [Fact]
    public void RejectsInvalidMembers()
    {
        var result = SymbolValidator.Validate(
            new(
                "Demo",
                "Keys",
                OutputKind.Constants,
                new(
                    [
                        new(null, "x"),
                        new("Keys", "x"),
                        new("A", null),
                        new("B", " "),
                        new("C", "2147483648", SymbolValueKind.Int32),
                        new("D", "1", SymbolValueKind.Boolean),
                        new("E", "9223372036854775808", SymbolValueKind.Int64),
                        new("F", "1", (SymbolValueKind)99),
                    ]
                )
            )
        );
        Assert.Null(result.Model);
        Assert.Equal(
            new[]
            {
                "InvalidName",
                "ReservedName",
                "MissingValue",
                "MissingValue",
                "InvalidValue",
                "InvalidValue",
                "InvalidValue",
                "InvalidValue",
            },
            result.Errors.Select(e => e.Code)
        );
    }

    /// <summary>
    /// 校验整数枚举及其保留字段
    /// </summary>
    [Fact]
    public void ChecksEnumMembers()
    {
        var member = new SymbolMember("Off", "-1", SymbolValueKind.Int32);
        var model = new SymbolModel("Demo", "Mode", OutputKind.Enum, new([member]));
        Assert.Equal(model, SymbolValidator.Validate(model).Model);
        var invalid = model with
        {
            Members = new([member with { Name = "value__" }, new("On", "1")]),
        };
        Assert.Equal(
            new[] { "ReservedName", "InvalidEnumType" },
            SymbolValidator.Validate(invalid).Errors.Select(e => e.Code)
        );
    }
    #endregion


    #region 文化环境
    /// <summary>
    /// 对比土耳其语、中文及固定文化下的转换结果和冲突诊断
    /// </summary>
    [Fact]
    public void ProducesStableResultsAcrossCultures()
    {
        var previous = CultureInfo.CurrentCulture;
        var model = new SymbolModel(
            "Demo",
            "Keys",
            OutputKind.Constants,
            new(
                [
                    new("input-id", "-9223372036854775808", SymbolValueKind.Int64),
                    new("isEnabled", "TRUE", SymbolValueKind.Boolean),
                ]
            ),
            NamingRule.PascalCase
        );
        var conflict = model with { Members = new([model.Members[0], new("Input.Id", "2")]) };
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            var expected = SymbolValidator.Validate(model);
            var errors = SymbolValidator.Validate(conflict);
            Assert.Equal("InputId", expected.Model!.Members[0].Name);
            Assert.Equal("NameConflict", Assert.Single(errors.Errors).Code);
            foreach (var culture in new[] { "tr-TR", "zh-CN", "en-US" })
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
                Assert.Equal(expected, SymbolValidator.Validate(model));
                Assert.Equal(errors, SymbolValidator.Validate(conflict));
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }
    #endregion
}
