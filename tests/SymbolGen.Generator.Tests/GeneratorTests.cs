using System.Diagnostics.CodeAnalysis;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace SymbolGen.Generator.Tests;

/// <summary>
/// 通过连续运行同一驱动检查文件级增量行为
/// </summary>
public sealed class GeneratorTests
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
    [InlineData("b/test.xml", "<data/>", "SG0011")]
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
    private sealed class Settings(Options? second = null) : AnalyzerConfigOptionsProvider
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
            : text.Path.StartsWith("b/", StringComparison.Ordinal) ? second ?? new Options()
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
