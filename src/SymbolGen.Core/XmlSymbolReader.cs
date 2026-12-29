using System.Xml;
using System.Xml.Linq;
using static SymbolGen.Core.SymbolRows;

namespace SymbolGen.Core;

/// <summary>
/// 从无命名空间的 XML 文档读取成员，路径仅支持直接子元素和末段属性
/// </summary>
public static class XmlSymbolReader
{
    #region 文档读取
    /// <summary>
    /// 禁止 DTD 和外部解析，按绝对路径选取所有匹配的集合项
    /// </summary>
    /// <param name="text">宿主提供的文本快照</param>
    /// <param name="mapping">沿用现有映射配置，字段路径相对于集合项</param>
    /// <param name="source">用于诊断的文件路径</param>
    /// <returns>原始模型或带位置的读取错误</returns>
    /// <exception cref="ArgumentNullException">缺少映射配置</exception>
    public static ValidationResult Read(string? text, JsonMapping mapping, string source = "XML")
    {
        if (mapping is null)
            throw new ArgumentNullException(nameof(mapping));
        var location = new SourceLocation(source);
        var bom = text?.StartsWith("\uFEFF", StringComparison.Ordinal) == true ? 1 : 0;
        if (bom == 1)
            text = text!.Substring(1);
        if (string.IsNullOrWhiteSpace(text))
            return Failure("EmptyXml", "XML 输入为空", location);
        if (
            mapping.Collection?.StartsWith("/", StringComparison.Ordinal) != true
            || !ValidPath(mapping.Collection.Substring(1), false)
        )
            return Failure("InvalidCollection", "XML 集合必须是从根元素开始的绝对路径", location);
        var fields = new[] { mapping.NameField, mapping.ValueField }.Concat(
            mapping.DescriptionFields ?? Enumerable.Empty<string>()
        );
        foreach (var field in fields)
            if (!ValidPath(field, true))
                return Failure(
                    "InvalidField",
                    $"XML 字段路径“{field}”无效，请使用相对子元素或末段 @属性",
                    location
                );

        SourceLocation At(IXmlLineInfo info) =>
            new(source, info.LineNumber, info.LinePosition + (info.LineNumber == 1 ? bom : 0));
        try
        {
            using var input = new StringReader(text!);
            using var reader = XmlReader.Create(
                input,
                new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }
            );
            var document = XDocument.Load(
                reader,
                LoadOptions.SetLineInfo | LoadOptions.PreserveWhitespace
            );
            foreach (var node in document.Descendants())
            {
                if (node.Name.Namespace != XNamespace.None)
                    return Failure("XmlNamespace", "不支持带命名空间的 XML 元素", At(node));
                foreach (var attr in node.Attributes())
                    if (!attr.IsNamespaceDeclaration && attr.Name.Namespace != XNamespace.None)
                        return Failure("XmlNamespace", "不支持带命名空间的 XML 属性", At(attr));
            }
            var parts = mapping.Collection.Substring(1).Split('/');
            var selected = document.Elements(parts[0]).ToArray();
            foreach (var part in parts.Skip(1))
                selected = selected.Elements(part).ToArray();
            var rows = new SymbolRows(mapping, location);
            foreach (var row in selected)
            {
                var at = At(row);
                rows.Add(
                    at,
                    field => ReadField(row, field, at, rows.Errors, field == mapping.NameField)
                );
            }
            return selected.Length > 0
                ? rows.Finish()
                : Failure(
                    "InvalidCollection",
                    $"找不到集合“{mapping.Collection}”",
                    At(document.Root!)
                );
        }
        catch (XmlException error)
        {
            return Failure(
                "InvalidXml",
                $"XML 格式错误（禁止 DTD 和外部实体）：{error.Message}",
                new(
                    source,
                    error.LineNumber,
                    error.LinePosition + (error.LineNumber == 1 ? bom : 0)
                )
            );
        }
    }
    #endregion


    #region 字段路径
    /// <summary>
    /// 限制路径深度并排除前缀、通配符和 XPath 表达式
    /// </summary>
    /// <param name="path">移除根斜杠后的路径</param>
    /// <param name="attribute">末段是否允许属性</param>
    /// <returns>每一段是否都是合法的无前缀名称</returns>
    private static bool ValidPath(string? path, bool attribute)
    {
        if (string.IsNullOrEmpty(path))
            return false;
        var parts = path!.Split('/');
        if (parts.Length > 64)
            return false;
        try
        {
            for (int i = 0; i < parts.Length; i++)
            {
                var part = parts[i];
                if (
                    attribute
                    && i == parts.Length - 1
                    && part.StartsWith("@", StringComparison.Ordinal)
                )
                    part = part.Substring(1);
                if (part.Length == 0)
                    return false;
                XmlConvert.VerifyNCName(part);
            }
            return true;
        }
        catch (XmlException)
        {
            return false;
        }
    }

    /// <summary>
    /// 拒绝重复节点和含子元素的复合值，避免静默合并文本
    /// </summary>
    /// <param name="row">集合项</param>
    /// <param name="field">字段路径</param>
    /// <param name="at">集合项位置</param>
    /// <param name="errors">当前文件的诊断列表</param>
    /// <param name="isName">是否用作成员名</param>
    /// <returns>解码后的文本，字段异常时为空引用</returns>
    private static string? ReadField(
        XElement row,
        string field,
        SourceLocation at,
        List<ValidationError> errors,
        bool isName
    )
    {
        string Scalar(string value)
        {
            if (isName && string.IsNullOrWhiteSpace(value))
                errors.Add(new("EmptyName", "名称字段为空", at));
            return value;
        }
        XElement? current = row;
        foreach (var part in field.Split('/'))
        {
            if (part[0] == '@')
            {
                if (part == "@xmlns")
                {
                    errors.Add(new("InvalidFieldValue", "不能读取命名空间声明", at));
                    return null;
                }
                if (current.Attribute(part.Substring(1)) is { } attribute)
                    return Scalar(attribute.Value);
                current = null;
                break;
            }
            var matches = current.Elements(part).Take(2).ToArray();
            if (matches.Length > 1)
            {
                errors.Add(new("InvalidFieldValue", $"字段“{field}”匹配多个元素", at));
                return null;
            }
            current = matches.FirstOrDefault();
            if (current is null)
                break;
        }
        if (current is null)
            errors.Add(new("MissingField", $"缺少字段“{field}”", at));
        else if (current.HasElements)
            errors.Add(new("InvalidFieldValue", $"字段“{field}”必须是纯文本", at));
        else
            return Scalar(current.Value);
        return null;
    }
    #endregion
}
