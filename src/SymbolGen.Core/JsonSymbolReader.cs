using System.Text;
using System.Text.Json;

namespace SymbolGen.Core;

/// <summary>
/// 指定 JSON 集合、行字段与目标类型的对应关系
/// </summary>
/// <param name="Namespace">目标命名空间</param>
/// <param name="TypeName">目标类型名称</param>
/// <param name="NameField">成员名字段</param>
/// <param name="ValueField">原始值字段，可与名称共用</param>
/// <param name="Collection">点分隔的对象属性路径，空串表示根数组</param>
/// <param name="DescriptionFields">按顺序组合的说明字段，未配置时由生成器补全说明</param>
/// <param name="ValueKind">目标值类型</param>
/// <param name="Naming">生成时使用的成员命名规则</param>
/// <param name="Output">生成常量类或枚举</param>
public sealed record JsonMapping(
    string Namespace,
    string TypeName,
    string NameField,
    string ValueField,
    string Collection = "",
    ValueList<string>? DescriptionFields = null,
    SymbolValueKind ValueKind = SymbolValueKind.String,
    NamingRule Naming = NamingRule.Preserve,
    OutputKind Output = OutputKind.Constants
);

/// <summary>
/// 从 JSON 文本提取原始成员，名称转换和目标值校验留给生成阶段
/// </summary>
public static class JsonSymbolReader
{
    #region 集合读取
    /// <summary>
    /// 严格解析单个文档，只映射选中数组的直接子项
    /// </summary>
    /// <param name="text">输入文本，允许开头带一个字节顺序标记</param>
    /// <param name="mapping">集合与字段配置</param>
    /// <param name="source">诊断来源，成员位置附加从零开始的数组下标</param>
    /// <returns>未经命名转换的模型或读取诊断，出错时不返回部分模型</returns>
    /// <exception cref="ArgumentNullException">未提供映射配置</exception>
    public static ValidationResult Read(string? text, JsonMapping mapping, string source = "JSON")
    {
        if (mapping is null)
            throw new ArgumentNullException(nameof(mapping));
        var location = new SourceLocation(source);
        if (text?.StartsWith("\uFEFF", StringComparison.Ordinal) == true)
            text = text.Substring(1);
        if (string.IsNullOrWhiteSpace(text))
            return Failure("EmptyJson", "JSON 输入为空", location);
        if (
            string.IsNullOrWhiteSpace(mapping.NameField)
            || string.IsNullOrWhiteSpace(mapping.ValueField)
            || mapping.DescriptionFields?.Any(string.IsNullOrWhiteSpace) == true
        )
            return Failure("InvalidField", "字段名称不能为空", location);

        try
        {
            using var document = JsonDocument.Parse(text!);
            var array = document.RootElement;
            if (FindDuplicate(array) is { } duplicate)
                return Failure("DuplicateProperty", $"JSON 属性“{duplicate}”重复", location);
            if (!string.IsNullOrEmpty(mapping.Collection))
            {
                foreach (var part in mapping.Collection.Split('.'))
                {
                    if (
                        string.IsNullOrWhiteSpace(part)
                        || array.ValueKind != JsonValueKind.Object
                        || !array.TryGetProperty(part, out array)
                    )
                        return Failure(
                            "InvalidCollection",
                            $"找不到集合“{mapping.Collection}”",
                            location
                        );
                }
            }
            if (array.ValueKind != JsonValueKind.Array)
                return Failure("InvalidCollection", "集合必须是数组", location);
            if (array.GetArrayLength() == 0)
                return Failure("MissingMembers", "至少需要一个成员", location);

            var members = new List<SymbolMember>();
            var errors = new List<ValidationError>();
            int index = 0;
            foreach (var row in array.EnumerateArray())
            {
                var at = new SourceLocation($"{source}#{mapping.Collection}[{index++}]");
                if (row.ValueKind != JsonValueKind.Object)
                {
                    errors.Add(new("InvalidRow", "数组成员必须是对象", at));
                    continue;
                }

                var name = ReadField(row, mapping.NameField, at, errors);
                var value =
                    mapping.ValueField == mapping.NameField
                        ? name
                        : ReadField(row, mapping.ValueField, at, errors);
                var description = mapping.DescriptionFields is { Count: > 0 } fields
                    ? string.Join("；", fields.Select(field => ReadField(row, field, at, errors)))
                    : null;
                members.Add(new(name, value, mapping.ValueKind, description, at));
            }
            SymbolModel? model =
                errors.Count == 0
                    ? new(
                        mapping.Namespace,
                        mapping.TypeName,
                        mapping.Output,
                        new(members),
                        mapping.Naming,
                        location
                    )
                    : null;
            return new(model, new(errors));
        }
        catch (JsonException error)
        {
            return Failure("InvalidJson", "JSON 格式错误", new(source, (int?)error.LineNumber + 1));
        }
        catch (Exception error)
            when (error is InvalidOperationException or EncoderFallbackException
                || error.InnerException is EncoderFallbackException
            )
        {
            // 部分无效代理对在解码属性名或字符串值时才会被发现。
            return Failure("InvalidJson", "JSON 字符串编码无效", location);
        }
    }

    /// <summary>
    /// 在按名称查找前检查所有对象，避免同名属性覆盖早先的值
    /// </summary>
    /// <param name="element">当前节点，深度由解析器限制</param>
    /// <returns>首个重复的属性名，无重复时为空引用</returns>
    private static string? FindDuplicate(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!names.Add(property.Name))
                    return property.Name;
                if (FindDuplicate(property.Value) is { } duplicate)
                    return duplicate;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                if (FindDuplicate(item) is { } duplicate)
                    return duplicate;
        }
        return null;
    }
    #endregion


    #region 字段映射
    /// <summary>
    /// 解码字符串，保留数字和布尔值的 JSON 原文
    /// </summary>
    /// <param name="row">当前成员对象</param>
    /// <param name="field">区分大小写的直接属性名</param>
    /// <param name="at">当前成员位置</param>
    /// <param name="errors">接收缺失或非标量字段诊断</param>
    /// <returns>字段文本，无法读取时为空引用</returns>
    private static string? ReadField(
        JsonElement row,
        string field,
        SourceLocation at,
        List<ValidationError> errors
    )
    {
        if (!row.TryGetProperty(field, out var value))
            errors.Add(new("MissingField", $"缺少字段“{field}”", at));
        else if (value.ValueKind == JsonValueKind.String)
            return value.GetString();
        else if (
            value.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False
        )
            return value.GetRawText();
        else
            errors.Add(new("InvalidFieldValue", $"字段“{field}”必须是字符串、数字或布尔值", at));
        return null;
    }
    #endregion


    #region 读取诊断
    /// <summary>
    /// 为阻止继续读取的问题构造无模型结果
    /// </summary>
    /// <param name="code">稳定的问题代码</param>
    /// <param name="message">问题说明</param>
    /// <param name="location">输入或成员位置</param>
    /// <returns>仅包含当前诊断的结果</returns>
    private static ValidationResult Failure(string code, string message, SourceLocation location) =>
        new(null, new([new ValidationError(code, message, location)]));
    #endregion
}
