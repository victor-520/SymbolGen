using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace SymbolGen.Generator.Tests;

/// <summary>
/// 通过连续运行同一驱动检查文件级增量行为
/// </summary>
/// <param name="output">记录驱动测量结果的测试输出</param>
public sealed class GeneratorTests(Xunit.Abstractions.ITestOutputHelper output)
{
    #region Field
    /// <summary>
    /// 包含未映射字段的有效输入
    /// </summary>
    private const string Data = """[{"key":"red","value":1,"extra":0}]""";

    /// <summary>
    /// 提供生成源码编译所需的基础类型
    /// </summary>
    private static readonly CSharpCompilation Host = CSharpCompilation.Create(
        "Probe",
        references: [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
        options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
    );
    #endregion


    #region 生成与诊断
    /// <summary>
    /// 验证宿主取消时驱动中止生成
    /// </summary>
    [Fact]
    public void HonorsCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        var driver = Create(new Settings(), new Input("a/data.json"));
        cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            driver.RunGenerators(Host, cancellation.Token)
        );
    }

    /// <summary>
    /// 验证同名输入可独立生成常量与枚举并通过编译
    /// </summary>
    [Fact]
    public void CompilesIndependentFiles()
    {
        var first = new Input("a/data.json");
        var second = new Input(
            "b/data.json",
            """{"rows":[{"key":"blue","value":2,"title":"蓝","note":"说明"}]}"""
        );
        var options = new Options(
            ("ClassName", "Colors"),
            ("Output", "Enum"),
            ("NameStyle", "PascalCase"),
            ("Collection", "rows"),
            ("DescriptionField", "title,note")
        );
        var driver = Create(
                new Settings(options),
                first,
                second,
                new Input("other.json", "invalid")
            )
            .RunGeneratorsAndUpdateCompilation(Host, out var compilation, out var errors);
        Assert.Empty(errors);
        var sources = Result(driver).GeneratedSources;
        Assert.Equal(2, sources.Length);
        Assert.NotEqual(sources[0].HintName, sources[1].HintName);
        Assert.Contains("蓝；说明", sources[1].SourceText.ToString());
        Assert.Contains("Blue = 2", sources[1].SourceText.ToString());
        Assert.Contains("const string red = \"1\"", sources[0].SourceText.ToString());
        Assert.True(compilation.Emit(Stream.Null).Success);
    }

    /// <summary>
    /// 验证错误只阻止当前文件输出并保留文件来源
    /// </summary>
    /// <param name="key">配置项</param>
    /// <param name="value">覆盖值</param>
    /// <param name="data">输入文本</param>
    /// <param name="code">预期错误代码</param>
    [Theory]
    [InlineData("ClassName", "", Data, "InvalidConfiguration")]
    [InlineData("Output", "unknown", Data, "InvalidConfiguration")]
    [InlineData("NameStyle", "unknown", Data, "InvalidConfiguration")]
    [InlineData("ValueType", "unknown", Data, "InvalidConfiguration")]
    [InlineData("Namespace", "bad-name", Data, "InvalidNamespace")]
    [InlineData("Enabled", "maybe", Data, "InvalidConfiguration")]
    [InlineData("Enabled", "true", "[", "InvalidJson")]
    [InlineData("Enabled", "true", null, "UnreadableFile")]
    public void IsolatesErrors(string key, string value, string? data, string code)
    {
        var driver = Create(
                new Settings(new Options((key, value))),
                new Input("a/data.json"),
                new Input("b/data.json", data)
            )
            .RunGenerators(Host);
        var result = Assert.Single(driver.GetRunResult().Results);
        var error = Assert.Single(result.Diagnostics);
        Assert.Equal(
            code switch
            {
                "InvalidNamespace" => "SG0009",
                "InvalidJson" => "SG0003",
                "UnreadableFile" => "SG0002",
                _ => "SG0001",
            },
            error.Id
        );
        Assert.Contains("b/data.json", error.GetMessage());
        Assert.Contains(code, error.GetMessage());
        Assert.Single(result.GeneratedSources);
    }

    /// <summary>
    /// 检查集合、成员、类型和格式错误的诊断分配
    /// </summary>
    /// <param name="path">输入来源</param>
    /// <param name="data">待校验的文本</param>
    /// <param name="id">稳定诊断编号</param>
    [Theory]
    [InlineData("b/test.json", "{}", "SG0004")]
    [InlineData("b/test.json", """[{"key":"X"}]""", "SG0005")]
    [InlineData("b/test.json", """[{"key":" ","value":1}]""", "SG0006")]
    [InlineData("b/test.json", """[{"key":"X","value":1},{"key":"X","value":2}]""", "SG0007")]
    [InlineData("b/test.json", """[{"key":"X","value":"x"}]""", "SG0008")]
    [InlineData("b/test.json", """[{"key":"x-y","value":1}]""", "SG0009")]
    [InlineData("b/test.txt", "<data/>", "SG0011")]
    public void ReportsInputErrors(string path, string data, string id)
    {
        var run = Create(new Settings(new Options(("ValueType", "int"))), new Input(path, data))
            .RunGenerators(Host)
            .GetRunResult();
        var error = Assert.Single(run.Diagnostics);
        Assert.Equal(id, error.Id);
        Assert.Equal(path, error.Location.GetLineSpan().Path);
        Assert.Empty(run.GeneratedTrees);
        if (id == "SG0007")
            Assert.True(
                Assert.Single(error.AdditionalLocations).SourceSpan.Start
                    < error.Location.SourceSpan.Start
            );
    }

    /// <summary>
    /// 验证多字节字符和未选中数组不会导致定位偏移
    /// </summary>
    /// <param name="data">带中文的输入</param>
    /// <param name="marker">应定位到的文本</param>
    [Theory]
    [InlineData(
        "{\"旧\":[],\"d\":{\"rows\":[\n{\"key\":\"红\",\"value\":1}, {\"key\":\"蓝\"}]}}",
        "{\"key\":\"蓝\""
    )]
    [InlineData("{\n\"颜色\": !}", "!")]
    [InlineData("{\"颜色\":1,\n  \"颜色\":2}", "\"颜色\":2")]
    public void MapsOffsets(string data, string marker)
    {
        var run = Create(
                new Settings(new Options(("Collection", "d.rows"))),
                new Input("b/data.json", data)
            )
            .RunGenerators(Host)
            .GetRunResult();
        var error = Assert.Single(run.Diagnostics);
        int position = data.IndexOf(marker, StringComparison.Ordinal);
        Assert.Equal(position, error.Location.SourceSpan.Start);
        Assert.Equal(
            SourceText.From(data).Lines.GetLinePosition(position),
            error.Location.GetLineSpan().StartLinePosition
        );
    }

    /// <summary>
    /// 重复路径与转义后的同名类型都不得进入源码输出
    /// </summary>
    [Fact]
    public void RejectsConflicts()
    {
        var first = new Input("a/data.json");
        var duplicate = Create(new Settings(), first, new Input(first.Path))
            .RunGenerators(Host)
            .GetRunResult();
        Assert.Equal("SG0001", Assert.Single(duplicate.Diagnostics).Id);
        Assert.Empty(duplicate.GeneratedTrees);
        var conflict = Create(
                new Settings(new Options(("ClassName", "@Keys"))),
                first,
                new Input("b/other.json")
            )
            .RunGenerators(Host)
            .GetRunResult();
        Assert.Equal(2, conflict.Diagnostics.Length);
        Assert.All(conflict.Diagnostics, error => Assert.Equal("SG0010", error.Id));
        Assert.Empty(conflict.GeneratedTrees);
    }

    /// <summary>
    /// 检查枚举与字符串值配置冲突时给出具体修正提示
    /// </summary>
    [Fact]
    public void RejectsStringEnum()
    {
        var settings = new Settings(new Options(("Output", "Enum"), ("ValueType", "string")));
        var run = Create(settings, new Input("b/data.json")).RunGenerators(Host).GetRunResult();
        var error = Assert.Single(run.Diagnostics);
        Assert.Equal("SG0001", error.Id);
        Assert.Contains("ValueType", error.GetMessage());
        Assert.Empty(run.GeneratedTrees);
    }
    #endregion


    #region XML 映射
    /// <summary>
    /// 验证跨父节点选择、混合字段、特殊字符和枚举输出
    /// </summary>
    [Fact]
    public void GeneratesXmlEnum()
    {
        var data =
            """<根><组><项 key="甲"><详情 code="1">中文 &amp; &lt;</详情></项></组><组><项 key="乙"><详情 code="2">结束</详情></项></组></根>""";
        var settings = new Settings(
            new Options(
                ("Collection", "/根/组/项"),
                ("NameField", "@key"),
                ("ValueField", "详情/@code"),
                ("DescriptionField", "详情,@key"),
                ("Output", "Enum")
            )
        );
        var driver = Create(settings, new Input("b/items.XML", data))
            .RunGeneratorsAndUpdateCompilation(Host, out var compilation, out var errors);
        Assert.Empty(errors);
        Assert.Empty(
            compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)
        );
        var code = Assert.Single(Result(driver).GeneratedSources).SourceText.ToString();
        Assert.Contains("enum Other", code);
        Assert.Contains("甲 = 1", code);
        Assert.Contains("乙 = 2", code);
        Assert.Contains("中文 &amp; &lt;；甲", code);
    }

    /// <summary>
    /// 校验错误编号、行定位及失败文件隔离
    /// </summary>
    /// <param name="row">第二行的 XML 片段</param>
    /// <param name="id">预期诊断编号</param>
    [Theory]
    [InlineData("<i>", "SG0003")]
    [InlineData("<i xmlns='urn:test'/>", "SG0003")]
    [InlineData("<i xmlns:p='urn:test' p:key='k'/>", "SG0003")]
    [InlineData("<i><key>X</key></i>", "SG0005")]
    [InlineData("<i><key>X</key><value/><value/></i>", "SG0005")]
    [InlineData("<i><key>X</key><value><v/></value></i>", "SG0005")]
    [InlineData("<i><key> </key><value>1</value></i>", "SG0006")]
    [InlineData("<i><key>X</key><value>1</value></i><i><key>X</key><value>2</value></i>", "SG0007")]
    [InlineData("<i><key>X</key><value>abc</value></i>", "SG0008")]
    public void ReportsXmlErrors(string row, string id)
    {
        var settings = new Settings(new Options(("Collection", "/r/i"), ("ValueType", "int")));
        var run = Create(
                settings,
                new Input("a/data.json"),
                new Input("b/data.xml", "<r>\n" + row + "</r>")
            )
            .RunGenerators(Host)
            .GetRunResult();
        var error = Assert.Single(run.Diagnostics);
        Assert.Equal(id, error.Id);
        Assert.Equal(1, error.Location.GetLineSpan().StartLinePosition.Line);
        Assert.Single(run.GeneratedTrees);
        if (id == "SG0007")
            Assert.True(
                Assert.Single(error.AdditionalLocations).SourceSpan.Start
                    < error.Location.SourceSpan.Start
            );
    }

    /// <summary>
    /// 拒绝空文档、实体声明及无效路径
    /// </summary>
    /// <param name="data">输入文本</param>
    /// <param name="collection">绝对集合路径</param>
    /// <param name="field">名称字段</param>
    /// <param name="id">预期诊断编号</param>
    [Theory]
    [InlineData("", "/r", "key", "SG0003")]
    [InlineData(
        "<!DOCTYPE r [<!ENTITY e SYSTEM 'file:///missing'>]><r>&e;</r>",
        "/r",
        "key",
        "SG0003"
    )]
    [InlineData("<!DOCTYPE r [<!ENTITY e 'ok'>]><r>&e;</r>", "/r", "key", "SG0003")]
    [InlineData("<r/>", "/r/i", "key", "SG0004")]
    [InlineData("<r/>", "//i", "key", "SG0004")]
    [InlineData("<r/>", "/r", "@x/y", "SG0001")]
    [InlineData("<r/>", "/r", "p:x", "SG0001")]
    public void RejectsXmlInput(string data, string collection, string field, string id)
    {
        var settings = new Settings(new Options(("Collection", collection), ("NameField", field)));
        var run = Create(settings, new Input("b/data.xml", data))
            .RunGenerators(Host)
            .GetRunResult();
        Assert.Equal(id, Assert.Single(run.Diagnostics).Id);
        Assert.Empty(run.GeneratedTrees);
    }

    /// <summary>
    /// 同一目标类型不能同时由 JSON 与 XML 声明
    /// </summary>
    [Fact]
    public void RejectsMixedTargets()
    {
        var run = Create(
                new Settings(new Options(("ClassName", "Keys"))),
                new Input("a/data.json"),
                new Input("b/data.xml", "<r/>")
            )
            .RunGenerators(Host)
            .GetRunResult();
        Assert.Equal(2, run.Diagnostics.Length);
        Assert.All(run.Diagnostics, d => Assert.Equal("SG0010", d.Id));
        Assert.Empty(run.GeneratedTrees);
    }
    #endregion


    #region CSV 映射
    /// <summary>
    /// 校验 BOM、跨行转义、说明和空字段编译后的值
    /// </summary>
    [Fact]
    public void CompilesQuotedCsv()
    {
        var input = new Input(
            "b/data.CSV",
            "\uFEFF\r\nvalue,key,note\r\n\"中,\"\"文\"\"\r\n行\",A,\"注,释\"\r\n\n保留,B,"
        );
        var driver = Create(new Settings(new Options(("DescriptionField", "note"))), input)
            .RunGeneratorsAndUpdateCompilation(Host, out var compilation, out var errors);
        Assert.Empty(errors);
        Assert.Contains(
            "注,释",
            Assert.Single(Result(driver).GeneratedSources).SourceText.ToString()
        );
        var type = compilation.GetTypeByMetadataName("Example.Other")!;
        Assert.Equal(
            "中,\"文\"\r\n行",
            ((IFieldSymbol)Assert.Single(type.GetMembers("A"))).ConstantValue
        );
        Assert.Equal("保留", ((IFieldSymbol)Assert.Single(type.GetMembers("B"))).ConstantValue);
    }

    /// <summary>
    /// 验证自定义分隔符及枚举输出
    /// </summary>
    /// <param name="delimiter">配置值</param>
    /// <param name="separator">分隔字符</param>
    [Theory]
    [InlineData(";", ";")]
    [InlineData("Semicolon", ";")]
    [InlineData("|", "|")]
    [InlineData(@"\t", "\t")]
    public void GeneratesCsvEnum(string delimiter, string separator)
    {
        var input = new Input("b/data.csv", $"key{separator}value\rReady{separator}-1");
        var run = Create(
                new Settings(new Options(("Delimiter", delimiter), ("Output", "Enum"))),
                input
            )
            .RunGenerators(Host);
        var code = Assert.Single(Result(run).GeneratedSources).SourceText.ToString();
        Assert.Contains("enum Other", code);
        Assert.Contains("Ready = -1", code);
    }

    /// <summary>
    /// 校验表头、列数、引号、空名称及溢出的诊断位置
    /// </summary>
    /// <param name="data">输入文本</param>
    /// <param name="id">诊断编号</param>
    /// <param name="offset">错误字符偏移</param>
    [Theory]
    [InlineData("", "SG0003", 0)]
    [InlineData("key,value", "SG0004", 0)]
    [InlineData("key,key", "SG0003", 4)]
    [InlineData("key,", "SG0003", 4)]
    [InlineData("key,Value", "SG0005", 0)]
    [InlineData("key,value\nX", "SG0005", 11)]
    [InlineData("key,value\nX,1,2", "SG0005", 14)]
    [InlineData("key,value\n,1", "SG0006", 10)]
    [InlineData("key,value\nX,", "SG0008", 12)]
    [InlineData("key,value\nX,\"1,000\"", "SG0008", 12)]
    [InlineData("key,value\nX,\"oops", "SG0003", 12)]
    [InlineData("key,value\nX,a\"b", "SG0003", 13)]
    [InlineData("key,value\nX,\"1\"x", "SG0003", 15)]
    [InlineData("key,value\nX,1\nX,2", "SG0007", 14)]
    [InlineData("key,value,extra\r\nA,1,\"多\r\n行\"\r\nB,2147483648,c", "SG0008", 31)]
    public void ReportsCsvCells(string data, string id, int offset)
    {
        var run = Create(
                new Settings(new Options(("ValueType", "int"))),
                new Input("b/data.csv", data)
            )
            .RunGenerators(Host)
            .GetRunResult();
        Assert.Empty(run.GeneratedTrees);
        var error = Assert.Single(run.Diagnostics);
        Assert.Equal(id, error.Id);
        Assert.Equal(offset, error.Location.SourceSpan.Start);
        if (id == "SG0007")
            Assert.Equal(10, Assert.Single(error.AdditionalLocations).SourceSpan.Start);
    }

    /// <summary>
    /// 名称和值沿用核心非空约束，空说明不影响生成
    /// </summary>
    /// <param name="field">空值的不同写法</param>
    [Theory]
    [InlineData("")]
    [InlineData("\"\"")]
    [InlineData("   ")]
    public void RejectsBlankCsvString(string field)
    {
        var run = Create(new Settings(), new Input("b/data.csv", "key,value\nA," + field))
            .RunGenerators(Host)
            .GetRunResult();
        Assert.Equal("SG0008", Assert.Single(run.Diagnostics).Id);
        Assert.Empty(run.GeneratedTrees);
    }

    /// <summary>
    /// 拒绝多字符分隔符
    /// </summary>
    [Fact]
    public void RejectsCsvDelimiter()
    {
        var run = Create(
                new Settings(new Options(("Delimiter", "||"))),
                new Input("b/data.csv", "key,value\nA,1")
            )
            .RunGenerators(Host)
            .GetRunResult();
        Assert.Equal("SG0001", Assert.Single(run.Diagnostics).Id);
    }

    /// <summary>
    /// 无关列跨行时复用缓存，值变化时重新生成
    /// </summary>
    [Fact]
    public void ReusesCsvOutput()
    {
        var first = new Input("b/data.csv", "other,key,value\nx,A,1");
        var second = new Input(first.Path, "other,key,value\n\"x\ny\",A,1");
        var driver = Create(new Settings(), first)
            .RunGenerators(Host)
            .ReplaceAdditionalText(first, second)
            .RunGenerators(Host);
        Assert.Equal([IncrementalStepRunReason.Cached], Reasons(driver, "Emit"));
        driver = driver
            .ReplaceAdditionalText(second, new Input(first.Path, "other,key,value\nx,A,2"))
            .RunGenerators(Host);
        Assert.Equal([IncrementalStepRunReason.Modified], Reasons(driver, "Emit"));
    }
    #endregion


    #region 增量缓存
    /// <summary>
    /// 比较全新驱动的确定性和重复执行的缓存
    /// </summary>
    [Fact]
    public void ReusesUnchangedSources()
    {
        var driver = Create(new Settings(), new Input("a/data.json")).RunGenerators(Host);
        var repeated = driver.RunGenerators(Host);
        Assert.Equal([IncrementalStepRunReason.Cached], Reasons(repeated, "Emit"));
        var fresh = Create(new Settings(), new Input("a/data.json")).RunGenerators(Host);
        var expected = Assert.Single(Result(driver).GeneratedSources);
        var actual = Assert.Single(Result(fresh).GeneratedSources);
        Assert.Equal(expected.HintName, actual.HintName);
        Assert.True(expected.SourceText.ContentEquals(actual.SourceText));
    }

    /// <summary>
    /// 区分无关字段变更与有效值变更的缓存边界
    /// </summary>
    [Fact]
    public void RecomputesOnlyChangedModels()
    {
        var file = new Input("a/data.json");
        var driver = Create(new Settings(), file, new Input("b/data.json")).RunGenerators(Host);
        var extra = new Input(file.Path, Data.Replace("0", "9"));
        driver = driver.ReplaceAdditionalText(file, extra).RunGenerators(Host);
        Assert.Equal(
            [IncrementalStepRunReason.Unchanged, IncrementalStepRunReason.Cached],
            Reasons(driver, "Parse")
        );
        Assert.All(
            Reasons(driver, "Emit"),
            reason => Assert.Equal(IncrementalStepRunReason.Cached, reason)
        );
        var changed = new Input(file.Path, Data.Replace("1", "2"));
        driver = driver.ReplaceAdditionalText(extra, changed).RunGenerators(Host);
        Assert.Equal(
            [IncrementalStepRunReason.Modified, IncrementalStepRunReason.Cached],
            Reasons(driver, "Emit")
        );
        Assert.Contains("\"2\"", Result(driver).GeneratedSources[0].SourceText.ToString());
    }

    /// <summary>
    /// 验证替换配置提供程序时其他文件无需重新解析
    /// </summary>
    [Fact]
    public void UpdatesOnlyConfiguredFile()
    {
        var driver = Create(new Settings(), new Input("a/data.json"), new Input("b/data.json"))
            .RunGenerators(Host);
        driver = driver
            .WithUpdatedAnalyzerConfigOptions(new Settings(new Options(("ClassName", "Updated"))))
            .RunGenerators(Host);
        Assert.Equal(
            [IncrementalStepRunReason.Cached, IncrementalStepRunReason.Modified],
            Reasons(driver, "Parse")
        );
        Assert.Contains("class Updated", Result(driver).GeneratedSources[1].SourceText.ToString());
    }

    /// <summary>
    /// 验证文件新增、重命名和删除后不残留旧源码
    /// </summary>
    [Fact]
    public void TracksFileLifetime()
    {
        var file = new Input("b/data.json");
        var driver = Create(new Settings()).RunGenerators(Host);
        Assert.Empty(Result(driver).GeneratedSources);
        driver = driver.AddAdditionalTexts([file]).RunGenerators(Host);
        var old = Assert.Single(Result(driver).GeneratedSources);
        var renamed = new Input("b/new.json");
        driver = driver.ReplaceAdditionalText(file, renamed).RunGenerators(Host);
        Assert.NotEqual(old.HintName, Assert.Single(Result(driver).GeneratedSources).HintName);
        driver = driver.RemoveAdditionalTexts([renamed]).RunGenerators(Host);
        Assert.Empty(Result(driver).GeneratedSources);
    }
    #endregion


    #region 稳定性与性能
    /// <summary>
    /// 错误定位期间文件不可读时保留原诊断，并回退到文件开头
    /// </summary>
    [Fact]
    public void PreservesDiagnosticWhenRereadFails()
    {
        var file = new FaultingInput("b/bad.json", false, true);
        var run = Create(new Settings(), file).RunGenerators(Host).GetRunResult();
        Assert.Equal("SG0003", Assert.Single(run.Diagnostics).Id);
        Assert.Empty(run.GeneratedTrees);
    }

    /// <summary>
    /// 类型冲突时两条消息都不附加机器目录
    /// </summary>
    [Fact]
    public void RedactsConflictPaths()
    {
        var path = Path.GetFullPath("private-dir/other.json");
        var run = Create(
                new Settings(new Options(("ClassName", "Keys")), path),
                new Input("a/input.json"),
                new Input(path)
            )
            .RunGenerators(Host)
            .GetRunResult();
        Assert.Equal(2, run.Diagnostics.Length);
        Assert.All(
            run.Diagnostics,
            e =>
            {
                Assert.Equal("SG0010", e.Id);
                Assert.DoesNotContain("private-dir", e.GetMessage());
            }
        );
    }

    /// <summary>
    /// 兄弟对象可复用字段名，嵌套对象不能清空父对象的重复检测状态
    /// </summary>
    /// <param name="json">包含重复属性的嵌套输入</param>
    [Theory]
    [InlineData("""[{"key":"A","value":1},{"key":"B","inner":{"key":1},"key":"C","value":2}]""")]
    [InlineData("""[{"key":"A","value":1,"items":[{"key":1},{"key":2,"key":3}]}]""")]
    public void RejectsNestedDuplicates(string json)
    {
        var run = Create(new Settings(), new Input("a/invalid.json", json))
            .RunGenerators(Host)
            .GetRunResult();
        Assert.Equal("SG0003", Assert.Single(run.Diagnostics).Id);
        Assert.Empty(run.GeneratedTrees);
    }

    /// <summary>
    /// 不读取未声明输入，单个文件发生读取异常时仍应生成其他文件
    /// </summary>
    /// <param name="denied">是否模拟拒绝访问</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IsolatesReadFailure(bool denied)
    {
        var ignored = new FaultingInput("ignored.json", denied);
        var bad = new FaultingInput("b/locked.json", denied);
        var run = Create(new Settings(), ignored, bad, new Input("a/ok.json"))
            .RunGenerators(Host)
            .GetRunResult();
        Assert.Equal(0, ignored.Reads);
        Assert.Equal(1, bad.Reads);
        var error = Assert.Single(run.Diagnostics);
        Assert.Equal("SG0002", error.Id);
        Assert.DoesNotContain("private-detail", error.GetMessage());
        Assert.Single(run.GeneratedTrees);
    }

    /// <summary>
    /// 验证连续替换、错误恢复和删除后不会沿用上一版成员
    /// </summary>
    [Fact]
    public void TracksRapidChanges()
    {
        var file = new Input("a/fast.json");
        var driver = Create(new Settings(), file).RunGenerators(Host);
        for (int i = 0; i < 100; i++)
        {
            var next = new Input(file.Path, i % 10 == 0 ? "[" : Data.Replace("red", "Key" + i));
            driver = driver.ReplaceAdditionalText(file, next).RunGenerators(Host);
            file = next;
            if (i % 10 == 0)
            {
                Assert.Equal("SG0003", Assert.Single(driver.GetRunResult().Diagnostics).Id);
                Assert.Empty(driver.GetRunResult().GeneratedTrees);
            }
            else
            {
                var code = Assert.Single(Result(driver).GeneratedSources).SourceText.ToString();
                Assert.Contains($"string Key{i} =", code);
                Assert.DoesNotContain($"string Key{i - 1} =", code);
            }
        }
        Assert.Empty(
            Result(driver.RemoveAdditionalTexts([file]).RunGenerators(Host)).GeneratedSources
        );
    }

    /// <summary>
    /// 诊断正文保留文件名和逻辑行，导航位置仍指向原文件
    /// </summary>
    [Fact]
    public void KeepsAbsolutePathsOutOfMessage()
    {
        var path = System.IO.Path.GetFullPath("private-dir/sample.json");
        var run = Create(new Settings(new Options(), path), new Input(path, "[{}]"))
            .RunGenerators(Host)
            .GetRunResult();
        Assert.NotEmpty(run.Diagnostics);
        Assert.All(
            run.Diagnostics,
            error =>
            {
                Assert.Equal(path, error.Location.GetLineSpan().Path);
                Assert.Contains("sample.json", error.GetMessage());
                Assert.DoesNotContain("private-dir", error.GetMessage());
            }
        );
    }

    /// <summary>
    /// 对相同输入分别测量新驱动、命中缓存、无关字段和有效字段变化
    /// </summary>
    /// <param name="count">每份 JSON 的成员数</param>
    /// <param name="multiple">是否保留另一份不变的同规模输入</param>
    [Theory]
    [InlineData(10, false)]
    [InlineData(100, false)]
    [InlineData(1000, false)]
    [InlineData(10000, false)]
    [InlineData(1000, true)]
    public void MeasureDriver(int count, bool multiple)
    {
        var json =
            "["
            + string.Join(
                ",",
                Enumerable.Range(0, count).Select(i => Data[1..^1].Replace("red", "Key" + i))
            )
            + "]";
        var file = new Input("a/keys.json", json);
        var extra = new Input(file.Path, json.Replace("\"extra\":0", "\"extra\":9"));
        var changed = new Input(file.Path, json.Replace("Key0\"", "Updated\""));
        AdditionalText[] inputs = multiple ? [file, new Input("b/keys.json", json)] : [file];
        var first = Create(new Settings(), inputs);
        var initial = first.RunGenerators(Host);
        var sources = Result(initial).GeneratedSources;
        Assert.Equal(inputs.Length, sources.Length);
        var size = sources.Sum(s => Encoding.UTF8.GetByteCount(s.SourceText.ToString()));
        Measure("fresh", first, IncrementalStepRunReason.New);
        Measure("same", initial, IncrementalStepRunReason.Cached);
        Measure(
            "unused",
            initial.ReplaceAdditionalText(file, extra),
            IncrementalStepRunReason.Cached
        );
        Measure(
            "edit",
            initial.ReplaceAdditionalText(file, changed),
            IncrementalStepRunReason.Modified
        );

        void Measure(string mode, GeneratorDriver driver, IncrementalStepRunReason expected)
        {
            var runs = Environment.GetEnvironmentVariable("SYMBOLGEN_PROFILE") == "1" ? 7 : 1;
            var elapsed = new List<double>();
            var allocated = new List<long>();
            var current = driver.RunGenerators(Host);
            for (int i = 0; i < runs; i++)
            {
                var memory = GC.GetAllocatedBytesForCurrentThread();
                var start = Stopwatch.GetTimestamp();
                current = driver.RunGenerators(Host);
                var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                var bytes = GC.GetAllocatedBytesForCurrentThread() - memory;
                elapsed.Add(ms);
                allocated.Add(bytes);
            }
            var emit = Reasons(current, "Emit");
            Assert.Equal(expected, emit[0]);
            if (multiple && mode != "fresh")
                Assert.Equal(IncrementalStepRunReason.Cached, emit[1]);
            if (mode == "edit")
                Assert.Contains(
                    "string Updated =",
                    Result(current).GeneratedSources[0].SourceText.ToString()
                );
            else
                Assert.True(
                    sources[0]
                        .SourceText.ContentEquals(Result(current).GeneratedSources[0].SourceText)
                );
            output.WriteLine(
                $"PROFILE {count}x{inputs.Length} {mode} {elapsed.Order().ElementAt(runs / 2):F3} {allocated.Order().ElementAt(runs / 2)} {size} {string.Join(",", Reasons(current, "Parse"))} {string.Join(",", emit)}"
            );
        }
    }
    #endregion


    #region 驱动与跟踪
    /// <summary>
    /// 为当前输入启用 Roslyn 增量跟踪
    /// </summary>
    /// <param name="settings">文件配置</param>
    /// <param name="files">附加文件</param>
    /// <returns>尚未执行的驱动</returns>
    private static GeneratorDriver Create(Settings settings, params AdditionalText[] files) =>
        CSharpGeneratorDriver.Create(
            [new SymbolGenerator().AsSourceGenerator()],
            files,
            optionsProvider: settings,
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, true)
        );

    /// <summary>
    /// 检查成功运行的生成结果
    /// </summary>
    /// <param name="driver">已执行的驱动</param>
    /// <returns>唯一生成器的输出</returns>
    private static GeneratorRunResult Result(GeneratorDriver driver)
    {
        var run = driver.GetRunResult();
        Assert.Empty(run.Diagnostics);
        return Assert.Single(run.Results);
    }

    /// <summary>
    /// 按文件顺序读取指定步骤的执行原因
    /// </summary>
    /// <param name="driver">已执行的驱动</param>
    /// <param name="step">跟踪步骤后缀</param>
    /// <returns>各输出的增量状态</returns>
    private static IncrementalStepRunReason[] Reasons(GeneratorDriver driver, string step) =>
        Result(driver)
            .TrackedSteps["SymbolGen." + step]
            .SelectMany(s => s.Outputs)
            .Select(o => o.Reason)
            .ToArray();
    #endregion


    #region 嵌套类型
    /// <summary>
    /// 记录读取次数并模拟宿主文件错误
    /// </summary>
    /// <param name="path">逻辑路径</param>
    /// <param name="denied">是否模拟权限不足</param>
    /// <param name="failOnReread">首次返回无效快照，定位时再抛出异常</param>
    private sealed class FaultingInput(string path, bool denied, bool failOnReread = false)
        : AdditionalText
    {
        #region Prop
        /// <summary>
        /// 宿主实际请求快照的次数
        /// </summary>
        internal int Reads { get; private set; }
        #endregion


        #region Override AdditionalText
        /// <inheritdoc />
        public override string Path => path;

        /// <inheritdoc />
        public override SourceText? GetText(CancellationToken cancellationToken = default)
        {
            Reads++;
            if (failOnReread && Reads == 1)
                return SourceText.From("[");
            if (denied)
                throw new UnauthorizedAccessException("private-detail");
            throw new IOException("private-detail");
        }
        #endregion
    }

    /// <summary>
    /// 模拟宿主提供的文本和读取失败
    /// </summary>
    /// <param name="path">文件标识</param>
    /// <param name="data">文件内容，空引用表示不可读</param>
    private sealed class Input(string path, string? data = Data) : AdditionalText
    {
        #region Override AdditionalText
        /// <inheritdoc />
        public override string Path => path;

        /// <inheritdoc />
        public override SourceText? GetText(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return data is null ? null : SourceText.From(data);
        }
        #endregion
    }

    /// <summary>
    /// 按路径分配测试配置，未声明的文件不提供元数据
    /// </summary>
    /// <param name="second">第二组输入的覆盖配置</param>
    /// <param name="additionalPath">按第二组配置启用的附加路径</param>
    private sealed class Settings(Options? second = null, string? additionalPath = null)
        : AnalyzerConfigOptionsProvider
    {
        #region Override AnalyzerConfigOptionsProvider
        /// <inheritdoc />
        public override AnalyzerConfigOptions GlobalOptions { get; } = new Options(("Enabled", ""));

        /// <inheritdoc />
        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => GlobalOptions;

        /// <inheritdoc />
        public override AnalyzerConfigOptions GetOptions(AdditionalText text) =>
            text.Path.StartsWith("a/", StringComparison.Ordinal)
                ? new Options(("ClassName", "Keys"))
            : text.Path == additionalPath || text.Path.StartsWith("b/", StringComparison.Ordinal)
                ? second ?? new Options()
            : GlobalOptions;
        #endregion
    }

    /// <summary>
    /// 提供默认映射并允许测试覆盖指定元数据
    /// </summary>
    private sealed class Options : AnalyzerConfigOptions
    {
        #region Field
        /// <summary>
        /// 测试宿主使用的完整元数据键前缀
        /// </summary>
        private const string Prefix = "build_metadata.AdditionalFiles.SymbolGen";

        /// <summary>
        /// 当前文件的配置快照
        /// </summary>
        private readonly Dictionary<string, string> values = new(StringComparer.OrdinalIgnoreCase)
        {
            [Prefix + "Enabled"] = "true",
            [Prefix + "Namespace"] = "Example",
            [Prefix + "ClassName"] = "Other",
            [Prefix + "NameField"] = "key",
            [Prefix + "ValueField"] = "value",
        };
        #endregion


        #region Ctor
        /// <summary>
        /// 覆盖测试场景涉及的文件设置
        /// </summary>
        /// <param name="changes">短键名和配置值</param>
        public Options(params (string Key, string Value)[] changes)
        {
            foreach (var (key, value) in changes)
                values[Prefix + key] = value;
        }
        #endregion


        #region Override AnalyzerConfigOptions
        /// <inheritdoc />
        public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value) =>
            values.TryGetValue(key, out value);
        #endregion
    }
    #endregion
}
