using Xunit;

namespace SymbolGen.Core.Tests;

/// <summary>
/// 验证 JSON 到原始模型的映射及与生成器的衔接
/// </summary>
public sealed class JsonSymbolReaderTests
{
    #region Field
    /// <summary>
    /// 根数组中名称和值分别来自两个字段
    /// </summary>
    private static readonly JsonMapping Mapping = new("Demo.Data", "Items", "id", "data");
    #endregion


    #region 集合与字段
    /// <summary>
    /// 验证嵌套路径、组合说明、字符串保真和无关数组隔离
    /// </summary>
    [Fact]
    public void MapsOnlySelectedArray()
    {
        const string json = """
            {"other":[{}],"meta":{"items":[
              {"id":"first.item","data":" \"\\\n雪 ","label":"示例<&","note":"用途"},
              {"id":"last","data":-1.20e+3,"label":"数字","note":false}
            ]}}
            """;
        var mapping = Mapping with
        {
            Collection = "meta.items",
            Naming = NamingRule.PascalCase,
            DescriptionFields = new(["label", "note"]),
        };
        var result = JsonSymbolReader.Read(json, mapping);
        Assert.Empty(result.Errors);
        var model = Assert.IsType<SymbolModel>(result.Model);
        Assert.Equal("first.item", model.Members[0].Name);
        Assert.Equal(" \"\\\n雪 ", model.Members[0].Value);
        Assert.Equal("-1.20e+3", model.Members[1].Value);
        Assert.Equal("数字；false", model.Members[1].Description);
        var source = CSharpEmitter.Generate(model).Source;
        Assert.Contains("namespace Demo.Data", source);
        Assert.Contains("class Items", source);
        Assert.Contains("示例&lt;&amp;；用途", source);
        Assert.Contains("FirstItem =", source);
        Assert.Equal(result, JsonSymbolReader.Read(json, mapping));
    }

    /// <summary>
    /// 验证根数组标量按配置输出，并允许开头带字节顺序标记
    /// </summary>
    /// <param name="raw">JSON 值</param>
    /// <param name="kind">目标值类型</param>
    /// <param name="expected">预期常量声明</param>
    [Theory]
    [InlineData("true", SymbolValueKind.Boolean, "bool A = true;")]
    [InlineData("-12", SymbolValueKind.Int32, "int A = -12;")]
    [InlineData("\"9007199254740993\"", SymbolValueKind.Int64, "long A = 9007199254740993L;")]
    [InlineData("false", SymbolValueKind.String, "string A = \"false\";")]
    public void ConvertsScalars(string raw, SymbolValueKind kind, string expected)
    {
        var result = JsonSymbolReader.Read(
            "\uFEFF[{\"id\":\"A\",\"data\":" + raw + "}]",
            Mapping with
            {
                ValueKind = kind,
            }
        );
        Assert.Contains(
            expected,
            CSharpEmitter.Generate(Assert.IsType<SymbolModel>(result.Model)).Source
        );
    }

    /// <summary>
    /// 共用字段时保留原值并由核心报告转换后的名称冲突
    /// </summary>
    [Fact]
    public void ReportsBothRowsAfterNaming()
    {
        var mapping = Mapping with
        {
            Collection = "list",
            ValueField = "id",
            Naming = NamingRule.PascalCase,
        };
        var result = JsonSymbolReader.Read(
            """{"list":[{"id":"a.b"},{"id":"a-b"}]}""",
            mapping,
            "sample"
        );
        var model = Assert.IsType<SymbolModel>(result.Model);
        Assert.Equal("a.b", model.Members[0].Value);
        var error = Assert.Single(CSharpEmitter.Generate(model).Errors);
        Assert.Equal("NameConflict", error.Code);
        Assert.Equal("sample#list[0]", error.RelatedLocation?.Source);
        Assert.Equal("sample#list[1]", error.Location?.Source);
    }
    #endregion


    #region 输入诊断
    /// <summary>
    /// 验证无效文档、集合和行不会返回部分模型
    /// </summary>
    /// <param name="json">输入文本</param>
    /// <param name="path">目标集合路径</param>
    /// <param name="code">预期诊断代码</param>
    [Theory]
    [InlineData("", "", "EmptyJson")]
    [InlineData(" \n", "", "EmptyJson")]
    [InlineData("[}", "", "InvalidJson")]
    [InlineData("[1,]", "", "InvalidJson")]
    [InlineData("""[{"id":"a","data":"\uD800"}]""", "", "InvalidJson")]
    [InlineData("""[{"id":"a","\u0069d":"b"}]""", "", "DuplicateProperty")]
    [InlineData("""{"a":[],"a":[]}""", "a", "DuplicateProperty")]
    [InlineData("{}", "missing", "InvalidCollection")]
    [InlineData("""{"a":{}}""", "a..b", "InvalidCollection")]
    [InlineData("""{"a":false}""", "a", "InvalidCollection")]
    [InlineData("[]", "", "MissingMembers")]
    [InlineData("[null]", "", "InvalidRow")]
    [InlineData("""[{"id":"a","data":1},{"id":"b"}]""", "", "MissingField")]
    [InlineData("""[{"ID":"a","data":1}]""", "", "MissingField")]
    [InlineData("""[{"id":"a","data":null}]""", "", "InvalidFieldValue")]
    [InlineData("""[{"id":"a","data":{}}]""", "", "InvalidFieldValue")]
    [InlineData("""[{"id":"a","data":[]}]""", "", "InvalidFieldValue")]
    public void RejectsInvalidInput(string json, string path, string code)
    {
        var result = JsonSymbolReader.Read(json, Mapping with { Collection = path });
        Assert.Null(result.Model);
        Assert.Equal(code, Assert.Single(result.Errors).Code);
    }

    /// <summary>
    /// 必填说明缺失时报告字段问题，整数溢出由统一校验处理
    /// </summary>
    [Fact]
    public void SeparatesMappingFromTargetValidation()
    {
        const string json = """[{"id":"A","data":2147483648}]""";
        var mapping = Mapping with { ValueKind = SymbolValueKind.Int32, Output = OutputKind.Enum };
        var missing = JsonSymbolReader.Read(
            json,
            mapping with
            {
                DescriptionFields = new(["note"]),
            }
        );
        Assert.Equal("MissingField", Assert.Single(missing.Errors).Code);
        var model = Assert.IsType<SymbolModel>(JsonSymbolReader.Read(json, mapping).Model);
        var result = CSharpEmitter.Generate(model);
        Assert.Null(result.Source);
        Assert.Equal("InvalidValue", Assert.Single(result.Errors).Code);
    }
    #endregion
}
