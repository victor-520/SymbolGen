using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using SymbolGen.Core;

namespace SymbolGen.Generator;

/// <summary>
/// 按文件映射 JSON、XML 或 CSV 数据并向当前编译添加常量类或枚举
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
                        .Where(item => item.Config.Mapping != null && Supports(item.File.Path))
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
                            if (!Supports(input.File.Path))
                                return (
                                    input.File,
                                    null,
                                    "UnsupportedFormat",
                                    "当前仅支持 .json、.xml 和 .csv，请转换输入格式或安装相应扩展"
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
                                    $"与 {GeneratorDiagnostics.DisplayPath(other)} 同时生成 {target}，请修改 Namespace 或 ClassName"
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
                    var text = ReadSnapshot(file, token);
                    token.ThrowIfCancellationRequested();
                    return (
                        file.Path,
                        Result: text is null
                            ? Failure(
                                file.Path,
                                "UnreadableFile",
                                "无法读取输入，请检查路径和访问权限"
                            )
                        : file.Path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)
                            ? XmlSymbolReader.Read(text.ToString(), mapping, file.Path)
                        : file.Path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)
                            ? CsvSymbolReader.Read(text.ToString(), mapping, file.Path)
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
                        : ReadSnapshot(file, output.CancellationToken);
                GeneratorDiagnostics.Report(output, file.Path, text, mapping, errors);
            }
        );
    }
    #endregion


    #region 输入读取
    /// <summary>
    /// 隔离单个文件的读取失败，保留宿主取消和其他异常的原始语义
    /// </summary>
    /// <param name="file">已启用的附加文件</param>
    /// <param name="token">宿主取消信号</param>
    /// <returns>宿主快照，文件不可读时为空</returns>
    private static SourceText? ReadSnapshot(AdditionalText file, CancellationToken token)
    {
        try
        {
            return file.GetText(token);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            token.ThrowIfCancellationRequested();
            return null;
        }
    }
    #endregion


    #region 文件配置
    /// <summary>
    /// 限定参与目标冲突检查和解析的输入格式
    /// </summary>
    /// <param name="path">附加文件路径</param>
    /// <returns>当前生成器是否支持该文件</returns>
    private static bool Supports(string path) =>
        path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase);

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
        return JsonMapping.Parse(Read);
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
