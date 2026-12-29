using System.Globalization;
using System.Text;

namespace SymbolGen.Core;

/// <summary>
/// 单个目标的源码生成结果
/// </summary>
/// <param name="Source">完整源码，校验失败时为空</param>
/// <param name="Errors">按检查顺序排列的诊断</param>
public sealed record GenerationResult(string? Source, ValueList<ValidationError> Errors);

/// <summary>
/// 将有序符号模型转换为独立的 C# 源码
/// </summary>
public static class CSharpEmitter
{
    #region Field
    /// <summary>
    /// 生成文件首行的 XML 标记名称
    /// </summary>
    private const string Marker = "auto-generated";
    #endregion


    #region 源码生成
    /// <summary>
    /// 校验原始输入并按声明顺序生成常量或枚举，保留同值枚举别名
    /// </summary>
    /// <param name="model">尚未应用命名规则的目标模型</param>
    /// <returns>完整源码或校验错误</returns>
    /// <exception cref="ArgumentNullException">未提供模型</exception>
    public static GenerationResult Generate(SymbolModel model)
    {
        var result = SymbolValidator.Validate(model);
        if (result.Model is not { } target)
            return new(null, result.Errors);

        bool isEnum = target.Output == OutputKind.Enum;
        var source = new StringBuilder($"// <{Marker} />\n");
        source.Append("namespace ").Append(target.Namespace).Append("\n{\n");
        AppendSummary(source, "    ", target.Description ?? target.TypeName!);
        source
            .Append(target.IsPublic ? "    public " : "    internal ")
            .Append(isEnum ? "enum " : "static class ")
            .Append(target.TypeName)
            .Append("\n    {\n");
        foreach (var member in target.Members)
        {
            AppendSummary(source, "        ", member.Description ?? member.Name!);
            var (type, literal) = FormatValue(member.ValueKind, member.Value!);
            source.Append("        ");
            if (!isEnum)
                source.Append("public const ").Append(type).Append(' ');
            source.Append(member.Name).Append(" = ").Append(literal).Append(isEnum ? ",\n" : ";\n");
        }
        return new(source.Append("    }\n}\n").ToString(), result.Errors);
    }
    #endregion


    #region 字面量生成
    /// <summary>
    /// 将通过校验的值转换为固定文化的 C# 字面量
    /// </summary>
    /// <param name="kind">目标值类型</param>
    /// <param name="value">原始值文本</param>
    /// <returns>类型关键字和对应的字面量</returns>
    private static (string Type, string Literal) FormatValue(SymbolValueKind kind, string value)
    {
        var culture = CultureInfo.InvariantCulture;
        return kind switch
        {
            SymbolValueKind.String => ("string", Quote(value)),
            SymbolValueKind.Int32 => ("int", int.Parse(value, culture).ToString(culture)),
            SymbolValueKind.Int64 => ("long", long.Parse(value, culture).ToString(culture) + "L"),
            SymbolValueKind.Boolean => ("bool", bool.Parse(value) ? "true" : "false"),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
    }

    /// <summary>
    /// 转义字符串边界、控制字符和代理码元，使编译后的 UTF-16 内容保持不变
    /// </summary>
    /// <param name="value">原始字符串</param>
    /// <returns>包含双引号的普通字符串字面量</returns>
    private static string Quote(string value)
    {
        var text = new StringBuilder("\"");
        foreach (char c in value)
        {
            switch (c)
            {
                case '"':
                    text.Append("\\\"");
                    break;
                case '\\':
                    text.Append("\\\\");
                    break;
                case '\n':
                    text.Append("\\n");
                    break;
                case '\r':
                    text.Append("\\r");
                    break;
                case '\t':
                    text.Append("\\t");
                    break;
                default:
                    if (
                        char.IsControl(c)
                        || char.IsSurrogate(c)
                        || c is '\u2028' or '\u2029' or '\uFFFE' or '\uFFFF'
                    )
                        text.Append("\\u")
                            .Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                    else
                        text.Append(c);
                    break;
            }
        }
        return text.Append('"').ToString();
    }
    #endregion


    #region 文档注释生成
    /// <summary>
    /// 将说明作为 XML 文本写入，编码所有 C# 行终止符以保持注释边界
    /// </summary>
    /// <param name="source">接收源码的缓冲区</param>
    /// <param name="indent">声明所在层级的缩进</param>
    /// <param name="description">已校验的说明或名称</param>
    private static void AppendSummary(StringBuilder source, string indent, string description)
    {
        var text = description
            .Replace("&", "&amp;")
            .Replace("<", "&lt;")
            .Replace(">", "&gt;")
            .Replace("\"", "&quot;")
            .Replace("'", "&apos;")
            .Replace("\r", "&#13;")
            .Replace("\n", "&#10;")
            .Replace("\u0085", "&#133;")
            .Replace("\u2028", "&#8232;")
            .Replace("\u2029", "&#8233;");
        source
            .Append(indent)
            .Append("/// <summary>\n")
            .Append(indent)
            .Append("/// ")
            .Append(text)
            .Append('\n')
            .Append(indent)
            .Append("/// </summary>\n");
    }
    #endregion
}
