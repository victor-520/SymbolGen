using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using SymbolGen.Core;
using OutputKind = SymbolGen.Core.OutputKind;

namespace SymbolGen.Generator;

/// <summary>
/// 按文件映射 JSON 数据并向当前编译添加常量类或枚举
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class SymbolGenerator : IIncrementalGenerator
{
    #region Field
    /// <summary>
    /// 文件级生成配置的 Roslyn 元数据前缀
    /// </summary>
    private const string Prefix = "build_metadata.AdditionalFiles.SymbolGen";
    #endregion


    #region Override IIncrementalGenerator
    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var inputs = context
            .AdditionalTextsProvider.Combine(context.AnalyzerConfigOptionsProvider)
            .Select(
                static (pair, _) =>
                    (File: pair.Left, Config: Configure(pair.Right.GetOptions(pair.Left)))
            )
            .Where(static input => input.Config != default)
            .WithTrackingName("SymbolGen.Configure");

        var distinct = inputs
            .Collect()
            .SelectMany(
                static (items, token) =>
                {
                    var groups = items.GroupBy(item => item.File.Path, StringComparer.Ordinal);
                    var targets = items
                        .Where(item =>
                            item.Config.Mapping != null
                            && item.File.Path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                        )
                        .ToLookup(
                            item => Target(item.Config.Mapping!),
                            item => item.File.Path,
                            StringComparer.Ordinal
                        );
                    return groups
                        .Select(group =>
                        {
                            token.ThrowIfCancellationRequested();
                            var input = group.First();
                            var mapping = input.Config.Mapping;
                            if (group.Skip(1).Any())
                                return (
                                    input.File,
                                    (JsonMapping?)null,
                                    "InvalidConfiguration",
                                    "同一文件只能配置一次 SymbolGen"
                                );
                            if (
                                !input.File.Path.EndsWith(
                                    ".json",
                                    StringComparison.OrdinalIgnoreCase
                                )
                            )
                                return (
                                    input.File,
                                    null,
                                    "UnsupportedFormat",
                                    "当前仅支持 .json，请转换输入格式或安装相应扩展"
                                );
                            if (input.Config.Error is { } error)
                                return (input.File, null, "InvalidConfiguration", error);
                            var target = Target(mapping!);
                            var other = targets[target].FirstOrDefault(path => path != group.Key);
                            if (other != null)
                                return (
                                    input.File,
                                    null,
                                    "TargetConflict",
                                    $"与 {other} 同时生成 {target}，请修改 Namespace 或 ClassName"
                                );
                            return (input.File, mapping, "", "");
                        })
                        .ToArray();
                }
            );

        var models = distinct
            .Select(
                static (input, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    var (file, mapping, code, message) = input;
                    if (mapping is null)
                        return (file.Path, Result: Failure(file.Path, code, message));
                    var text = file.GetText(token);
                    token.ThrowIfCancellationRequested();
                    return (
                        file.Path,
                        Result: text is null
                            ? Failure(
                                file.Path,
                                "UnreadableFile",
                                "无法读取输入，请检查路径和访问权限"
                            )
                            : JsonSymbolReader.Read(text.ToString(), mapping, file.Path)
                    );
                }
            )
            .WithTrackingName("SymbolGen.Parse");

        var outputs = models
            .Select(
                static (item, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    return (
                        item.Path,
                        Result: item.Result.Model is { } model
                            ? CSharpEmitter.Generate(model)
                            : new GenerationResult(null, item.Result.Errors)
                    );
                }
            )
            .WithTrackingName("SymbolGen.Emit");

        context.RegisterSourceOutput(
            outputs.Where(static item => item.Result.Source != null),
            static (output, item) =>
                output.AddSource(
                    HintName(item.Path),
                    SourceText.From(item.Result.Source!, Encoding.UTF8)
                )
        );

        var files = distinct
            .Collect()
            .Select(static (items, _) => items.ToDictionary(item => item.File.Path));
        context.RegisterSourceOutput(
            outputs.Where(static item => item.Result.Errors.Count != 0).Combine(files),
            static (output, pair) =>
            {
                var (file, mapping, _, _) = pair.Right[pair.Left.Path];
                var errors = pair.Left.Result.Errors;
                var text =
                    mapping == null || errors[0].Code == "UnreadableFile"
                        ? null
                        : file.GetText(output.CancellationToken);
                GeneratorDiagnostics.Report(output, file.Path, text, mapping, errors);
            }
        );
    }
    #endregion


    #region 文件配置
    /// <summary>
    /// 去除逐字标识符前缀，按编译后的类型名判重
    /// </summary>
    /// <param name="mapping">文件映射</param>
    /// <returns>完整类型名</returns>
    private static string Target(JsonMapping mapping) =>
        (mapping.Namespace + "." + mapping.TypeName).Replace("@", "");

    /// <summary>
    /// 仅解析显式启用的输入，隔离其他生成器的附加文件
    /// </summary>
    /// <param name="options">当前文件的分析器配置</param>
    /// <returns>映射或配置错误，均为空时跳过文件</returns>
    private static (JsonMapping? Mapping, string? Error) Configure(AnalyzerConfigOptions options)
    {
        string Read(string key) =>
            options.TryGetValue(Prefix + key, out var value) ? value.Trim() : "";
        var enabled = Read("Enabled");
        if (enabled.Length == 0 || enabled.Equals("false", StringComparison.OrdinalIgnoreCase))
            return default;
        if (!enabled.Equals("true", StringComparison.OrdinalIgnoreCase))
            return (null, "Enabled 必须为 true 或 false");
        var ns = Read("Namespace");
        var type = Read("ClassName");
        var name = Read("NameField");
        var value = Read("ValueField");
        if (ns.Length == 0 || type.Length == 0 || name.Length == 0 || value.Length == 0)
            return (null, "必须指定 Namespace、ClassName、NameField 和 ValueField");

        var output = Read("Output").ToLowerInvariant() switch
        {
            "" or "constants" => OutputKind.Constants,
            "enum" => OutputKind.Enum,
            _ => (OutputKind?)null,
        };
        var kind = Read("ValueType").ToLowerInvariant() switch
        {
            "" => output == OutputKind.Enum ? SymbolValueKind.Int32 : SymbolValueKind.String,
            "string" => SymbolValueKind.String,
            "int" or "int32" => SymbolValueKind.Int32,
            "long" or "int64" => SymbolValueKind.Int64,
            "bool" or "boolean" => SymbolValueKind.Boolean,
            _ => (SymbolValueKind?)null,
        };
        var style = Read("NameStyle").ToLowerInvariant() switch
        {
            "" or "preserve" => NamingRule.Preserve,
            "pascalcase" => NamingRule.PascalCase,
            _ => (NamingRule?)null,
        };
        if (output is null)
            return (null, "OutputKind 必须为 Constants 或 Enum");
        if (kind is null)
            return (null, "ValueType 必须为 string、int、long 或 bool");
        if (style is null)
            return (null, "NameStyle 必须为 Preserve 或 PascalCase");
        if (output == OutputKind.Enum && kind != SymbolValueKind.Int32)
            return (null, "OutputKind 为 Enum 时请将 ValueType 设为 int 或留空");
        var description = Read("DescriptionField");
        return (
            new JsonMapping(
                ns,
                type,
                name,
                value,
                Read("Collection"),
                description.Length == 0
                    ? null
                    : new ValueList<string>(
                        description.Split(',').Select(static field => field.Trim())
                    ),
                kind.Value,
                style.Value,
                output.Value
            ),
            null
        );
    }

    /// <summary>
    /// 将宿主输入错误与核心校验错误交给同一输出步骤
    /// </summary>
    /// <param name="path">输入文件标识</param>
    /// <param name="code">错误代码</param>
    /// <param name="message">错误说明</param>
    /// <returns>不含模型的失败结果</returns>
    private static ValidationResult Failure(string path, string code, string message) =>
        new(
            null,
            new ValueList<ValidationError>(
                new[] { new ValidationError(code, message, new SourceLocation(path)) }
            )
        );
    #endregion


    #region 源文件标识
    /// <summary>
    /// 使用完整输入路径的摘要区分同名文件，避免泄露路径或引入非法字符
    /// </summary>
    /// <param name="path">宿主提供的文件路径</param>
    /// <returns>与文件内容无关的生成文件名</returns>
    private static string HintName(string path)
    {
        using var hash = SHA256.Create();
        return "SymbolGen."
            + BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(path))).Replace("-", "")
            + ".g.cs";
    }
    #endregion
}
