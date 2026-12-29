using System.Text;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using SymbolGen.Core;

namespace SymbolGen.Generator;

/// <summary>
/// 将核心错误转换为可在输入文件中导航的编译诊断
/// </summary>
internal static class GeneratorDiagnostics
{
    #region Field
    /// <summary>
    /// 配置无效或输入重复
    /// </summary>
    private static readonly DiagnosticDescriptor Configuration = new(
        "SG0001",
        "配置无效或输入重复",
        "{0} {1}：{2}",
        "SymbolGen",
        DiagnosticSeverity.Error,
        true
    );

    /// <summary>
    /// 无法读取输入
    /// </summary>
    private static readonly DiagnosticDescriptor Unreadable = new(
        "SG0002",
        "无法读取输入",
        "{0} {1}：{2}",
        "SymbolGen",
        DiagnosticSeverity.Error,
        true
    );

    /// <summary>
    /// 输入格式错误或属性重复
    /// </summary>
    private static readonly DiagnosticDescriptor Syntax = new(
        "SG0003",
        "输入格式错误或属性重复",
        "{0} {1}：{2}",
        "SymbolGen",
        DiagnosticSeverity.Error,
        true
    );

    /// <summary>
    /// 集合缺失、为空或类型错误
    /// </summary>
    private static readonly DiagnosticDescriptor Collection = new(
        "SG0004",
        "集合缺失、为空或类型错误",
        "{0} {1}：{2}",
        "SymbolGen",
        DiagnosticSeverity.Error,
        true
    );

    /// <summary>
    /// 成员或字段缺失、格式无效
    /// </summary>
    private static readonly DiagnosticDescriptor Field = new(
        "SG0005",
        "成员或字段缺失、格式无效",
        "{0} {1}：{2}",
        "SymbolGen",
        DiagnosticSeverity.Error,
        true
    );

    /// <summary>
    /// 成员名称为空
    /// </summary>
    private static readonly DiagnosticDescriptor EmptyName = new(
        "SG0006",
        "成员名称为空",
        "{0} {1}：{2}",
        "SymbolGen",
        DiagnosticSeverity.Error,
        true
    );

    /// <summary>
    /// 成员名称冲突
    /// </summary>
    private static readonly DiagnosticDescriptor Conflict = new(
        "SG0007",
        "成员名称冲突",
        "{0} {1}：{2}",
        "SymbolGen",
        DiagnosticSeverity.Error,
        true
    );

    /// <summary>
    /// 值类型转换失败
    /// </summary>
    private static readonly DiagnosticDescriptor Conversion = new(
        "SG0008",
        "值类型转换失败",
        "{0} {1}：{2}",
        "SymbolGen",
        DiagnosticSeverity.Error,
        true
    );

    /// <summary>
    /// 标识符无效
    /// </summary>
    private static readonly DiagnosticDescriptor Identifier = new(
        "SG0009",
        "标识符无效",
        "{0} {1}：{2}",
        "SymbolGen",
        DiagnosticSeverity.Error,
        true
    );

    /// <summary>
    /// 输出类型冲突
    /// </summary>
    private static readonly DiagnosticDescriptor Target = new(
        "SG0010",
        "输出类型冲突",
        "{0} {1}：{2}",
        "SymbolGen",
        DiagnosticSeverity.Error,
        true
    );

    /// <summary>
    /// 不支持的输入格式
    /// </summary>
    private static readonly DiagnosticDescriptor Format = new(
        "SG0011",
        "不支持的输入格式",
        "{0} {1}：{2}",
        "SymbolGen",
        DiagnosticSeverity.Error,
        true
    );
    #endregion


    #region 诊断报告
    /// <summary>
    /// 消息中仅保留绝对路径的文件名，导航仍使用原路径
    /// </summary>
    /// <param name="path">宿主提供的输入路径</param>
    /// <returns>用于诊断正文的路径</returns>
    internal static string DisplayPath(string path) =>
        Path.IsPathRooted(path) ? Path.GetFileName(path) : path;

    /// <summary>
    /// 在失败时转换 XML、CSV 位置或重新定位 JSON 成员，保留重复声明的首次出现位置
    /// </summary>
    /// <param name="context">当前生成上下文</param>
    /// <param name="path">实际输入路径</param>
    /// <param name="text">可用的输入快照</param>
    /// <param name="mapping">已解析的字段映射</param>
    /// <param name="errors">当前输入的所有错误</param>
    internal static void Report(
        SourceProductionContext context,
        string path,
        SourceText? text,
        JsonMapping? mapping,
        ValueList<ValidationError> errors
    )
    {
        var rows = new Dictionary<string, (int Offset, bool Empty)>(StringComparer.Ordinal);
        int start = 0;
        if (
            text != null
            && mapping != null
            && path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
        )
            start = Locate(
                text.ToString(),
                path,
                mapping,
                rows,
                errors[0].Code,
                context.CancellationToken
            );

        var csv = new Dictionary<string, (int Name, int Value)>(StringComparer.Ordinal);
        if (
            text != null
            && mapping != null
            && path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)
            && errors.Any(e => e.Location?.Source != path)
        )
            CsvSymbolReader.Read(text.ToString(), mapping, path, csv);

        Location At(SourceLocation? source, bool value = false)
        {
            var offset = rows.TryGetValue(source?.Source ?? "", out var row) ? row.Offset : start;
            if (
                text != null
                && !path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                && source?.Line is int line
                && line > 0
                && line <= text.Lines.Count
            )
            {
                var current = text.Lines[line - 1];
                offset =
                    current.Start
                    + Math.Min(current.Span.Length, Math.Max(0, (source.Column ?? 1) - 1));
            }
            if (csv.TryGetValue(source?.Source ?? "", out var cell))
                offset = value ? cell.Value : cell.Name;
            var span = new TextSpan(offset, 0);
            return Location.Create(path, span, text?.Lines.GetLinePositionSpan(span) ?? default);
        }

        foreach (var error in errors)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            var origin = error.Location?.Source ?? path;
            var empty =
                error.Code == "EmptyName" || rows.TryGetValue(origin, out var row) && row.Empty;
            var rule = error.Code switch
            {
                "UnreadableFile" => Unreadable,
                "InvalidJson"
                or "EmptyJson"
                or "InvalidCsv"
                or "InvalidHeader"
                or "EmptyCsv"
                or "InvalidXml"
                or "EmptyXml"
                or "XmlNamespace"
                or "DuplicateProperty" => Syntax,
                "InvalidCollection" or "MissingMembers" or "EmptyCsvData" => Collection,
                "MissingField" or "InvalidFieldValue" or "InvalidRow" or "InvalidDescription" =>
                    Field,
                "InvalidName" or "EmptyName" when empty => EmptyName,
                "DuplicateName" or "NameConflict" or "ReservedName" => Conflict,
                "InvalidValue" or "MissingValue" => Conversion,
                "InvalidNamespace" or "InvalidTypeName" or "InvalidName" => Identifier,
                "TargetConflict" => Target,
                "UnsupportedFormat" => Format,
                _ => Configuration,
            };
            var message = error.Code switch
            {
                "InvalidName" or "EmptyName" when empty => $"请填写名称字段“{mapping!.NameField}”",
                "InvalidName" or "DuplicateName" or "NameConflict" or "ReservedName" =>
                    $"{error.Message}，请修改字段“{mapping!.NameField}”",
                "InvalidValue" or "MissingValue" =>
                    $"{error.Message}，请检查字段“{mapping!.ValueField}”是否符合 {mapping.ValueKind}",
                "InvalidCollection" or "MissingMembers" =>
                    $"{error.Message}，请检查 Collection 集合路径“{mapping!.Collection}”",
                "InvalidDescription" => $"{error.Message}，请检查 DescriptionField",
                _ => error.Message,
            };
            context.ReportDiagnostic(
                Diagnostic.Create(
                    rule,
                    At(error.Location, error.Code is "InvalidValue" or "MissingValue"),
                    error.RelatedLocation == null ? null : new[] { At(error.RelatedLocation) },
                    null,
                    DisplayPath(path)
                        + (
                            origin.StartsWith(path, StringComparison.Ordinal)
                                ? origin.Substring(path.Length)
                                : ""
                        ),
                    error.Code,
                    message
                )
            );
        }
    }
    #endregion


    #region 输入定位
    /// <summary>
    /// 顺序换算 UTF-8 字节位置与 Roslyn 字符偏移，跳过未选中的同名子集合
    /// </summary>
    /// <param name="text">宿主提供的原始文本</param>
    /// <param name="path">输入文件路径</param>
    /// <param name="mapping">集合路径与名称字段</param>
    /// <param name="rows">按核心成员来源索引对象起点和空名称标记</param>
    /// <param name="code">首个错误的核心代码</param>
    /// <param name="token">宿主取消信号</param>
    /// <returns>语法错误位置或文件起点</returns>
    private static int Locate(
        string text,
        string path,
        JsonMapping mapping,
        Dictionary<string, (int Offset, bool Empty)> rows,
        string code,
        CancellationToken token
    )
    {
        var chars = text.StartsWith("\uFEFF", StringComparison.Ordinal) ? 1 : 0;
        var bytes = Encoding.UTF8.GetBytes(text.Substring(chars));
        var reader = new Utf8JsonReader(bytes);
        int previous = 0;
        try
        {
            if (code is "InvalidJson" or "DuplicateProperty")
            {
                var objects = new Stack<HashSet<string>>();
                while (reader.Read())
                {
                    token.ThrowIfCancellationRequested();
                    if (reader.TokenType == JsonTokenType.StartObject)
                        objects.Push(new HashSet<string>(StringComparer.Ordinal));
                    else if (reader.TokenType == JsonTokenType.EndObject)
                        objects.Pop();
                    else if (
                        reader.TokenType == JsonTokenType.PropertyName
                        && !objects.Peek().Add(reader.GetString()!)
                    )
                        return chars
                            + Encoding.UTF8.GetCharCount(bytes, 0, (int)reader.TokenStartIndex);
                }
                return 0;
            }
            if (!reader.Read())
                return 0;
            if (mapping.Collection.Length != 0)
                foreach (var part in mapping.Collection.Split('.'))
                {
                    if (reader.TokenType != JsonTokenType.StartObject)
                        return 0;
                    while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
                    {
                        if (reader.GetString() == part)
                        {
                            reader.Read();
                            break;
                        }
                        reader.Skip();
                    }
                }
            if (reader.TokenType != JsonTokenType.StartArray)
                return 0;
            int index = 0;
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            {
                token.ThrowIfCancellationRequested();
                int offset = (int)reader.TokenStartIndex;
                chars += Encoding.UTF8.GetCharCount(bytes, previous, offset - previous);
                previous = offset;
                using var row = JsonDocument.ParseValue(ref reader);
                var element = row.RootElement;
                bool empty =
                    element.ValueKind == JsonValueKind.Object
                    && element.TryGetProperty(mapping.NameField, out var name)
                    && name.ValueKind == JsonValueKind.String
                    && string.IsNullOrWhiteSpace(name.GetString());
                rows[$"{path}#{mapping.Collection}[{index++}]"] = (chars, empty);
            }
        }
        catch (JsonException error)
        {
            int lineStart = 0;
            for (long line = 0; line < error.LineNumber; line++)
            {
                int end = Array.IndexOf(bytes, (byte)'\n', lineStart);
                if (end < 0)
                    return 0;
                lineStart = end + 1;
            }
            int position = Math.Min(bytes.Length, lineStart + (int)(error.BytePositionInLine ?? 0));
            return text.Length
                - Encoding.UTF8.GetCharCount(bytes, position, bytes.Length - position);
        }
        catch (InvalidOperationException)
        {
            // 无效代理对可能在字符串解码时才触发异常。
        }
        return 0;
    }
    #endregion
}
