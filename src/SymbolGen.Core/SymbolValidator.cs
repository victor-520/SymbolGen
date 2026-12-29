using System.Globalization;
using System.Xml;

namespace SymbolGen.Core;

/// <summary>
/// 汇总目标与成员错误，避免将部分有效的输入交给生成阶段
/// </summary>
public static class SymbolValidator
{
    #region 目标与名称校验
    /// <summary>
    /// 按输入顺序检查成员，并追踪首次声明以定位冲突
    /// </summary>
    /// <param name="model">待校验的生成目标</param>
    /// <returns>完整的转换结果或全部校验错误</returns>
    /// <exception cref="ArgumentNullException">未提供模型</exception>
    public static ValidationResult Validate(SymbolModel model)
    {
        if (model is null)
            throw new ArgumentNullException(nameof(model));
        var errors = new List<ValidationError>();
        var members = new List<SymbolMember>();
        var originals = new Dictionary<string, SourceLocation?>(StringComparer.Ordinal);
        var identifiers = new Dictionary<string, SourceLocation?>(StringComparer.Ordinal);
        var location = model.Location;
        ValidateDescription(model.Description, location, errors);
        if (model.Namespace is null || !model.Namespace.Split('.').All(SymbolNaming.IsIdentifier))
            errors.Add(new("InvalidNamespace", "命名空间必须由合法标识符组成", location));
        if (
            !SymbolNaming.IsIdentifier(model.TypeName)
            || model.TypeName
                is "record"
                    or "required"
                    or "file"
                    or "scoped"
                    or "var"
                    or "dynamic"
                    or "nint"
                    or "nuint"
                    or "notnull"
                    or "unmanaged"
        )
            errors.Add(new("InvalidTypeName", "目标类型名无效，请检查拼写或使用 @ 转义", location));
        if (model.Output is not (OutputKind.Constants or OutputKind.Enum))
            errors.Add(new("InvalidOutput", "未知的输出类型", location));
        bool knownRule = model.Naming is NamingRule.Preserve or NamingRule.PascalCase;
        if (!knownRule)
            errors.Add(new("InvalidNaming", "未知的命名规则", location));
        if (model.Members is null || model.Members.Count == 0)
            errors.Add(new("MissingMembers", "至少需要一个成员", location));
        else
            foreach (var member in model.Members)
            {
                if (member is null)
                {
                    errors.Add(new("MissingMember", "成员不能为空", location));
                    continue;
                }
                var at = member.Location ?? location;
                ValidateDescription(member.Description, at, errors);
                ValidateValue(member, model.Output, at, errors);
                if (!knownRule)
                    continue;
                var name = SymbolNaming.GetMemberName(member.Name, model.Naming);
                if (name is null)
                {
                    errors.Add(new("InvalidName", $"成员名称“{member.Name}”无效", at));
                    continue;
                }
                if (originals.TryGetValue(member.Name!, out var first))
                {
                    errors.Add(new("DuplicateName", $"成员“{member.Name}”重复", at, first));
                    continue;
                }
                originals.Add(member.Name!, at);
                var key = name.TrimStart('@');
                if (
                    key == model.TypeName?.TrimStart('@')
                    || (model.Output == OutputKind.Enum && key == "value__")
                )
                    errors.Add(
                        new("ReservedName", $"目标类型中不能声明成员“{name}”", at, location)
                    );
                else if (identifiers.TryGetValue(key, out first))
                    errors.Add(
                        new(
                            "NameConflict",
                            $"成员“{member.Name}”转换为“{name}”后与已有成员冲突",
                            at,
                            first
                        )
                    );
                else
                {
                    identifiers.Add(key, at);
                    members.Add(member with { Name = name });
                }
            }
        return new(errors.Count == 0 ? model with { Members = new(members) } : null, new(errors));
    }
    #endregion


    #region 文档说明校验
    /// <summary>
    /// 拒绝 XML 无法表示的字符，避免生成时丢失说明内容
    /// </summary>
    /// <param name="description">类型或成员说明</param>
    /// <param name="location">说明所在位置</param>
    /// <param name="errors">接收说明错误</param>
    private static void ValidateDescription(
        string? description,
        SourceLocation? location,
        List<ValidationError> errors
    )
    {
        if (description is null)
            return;
        try
        {
            XmlConvert.VerifyXmlChars(description);
        }
        catch (XmlException)
        {
            errors.Add(new("InvalidDescription", "文档说明包含 XML 不支持的字符", location));
        }
    }
    #endregion


    #region 成员值校验
    /// <summary>
    /// 检查值类型和取值范围，保留原始文本
    /// </summary>
    /// <param name="member">输入成员</param>
    /// <param name="output">目标类型种类</param>
    /// <param name="location">成员或目标位置</param>
    /// <param name="errors">接收当前成员的问题</param>
    private static void ValidateValue(
        SymbolMember member,
        OutputKind output,
        SourceLocation? location,
        List<ValidationError> errors
    )
    {
        var value = member.Value;
        if (string.IsNullOrWhiteSpace(value))
        {
            errors.Add(new("MissingValue", $"成员“{member.Name}”缺少值", location));
            return;
        }
        if (output == OutputKind.Enum && member.ValueKind != SymbolValueKind.Int32)
        {
            errors.Add(new("InvalidEnumType", "枚举成员必须使用 Int32", location));
            return;
        }
        bool valid = member.ValueKind switch
        {
            SymbolValueKind.String => true,
            SymbolValueKind.Int32 => int.TryParse(
                value,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out _
            ),
            SymbolValueKind.Int64 => long.TryParse(
                value,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out _
            ),
            SymbolValueKind.Boolean => bool.TryParse(value, out _),
            _ => false,
        };
        if (!valid)
            errors.Add(new("InvalidValue", $"成员“{member.Name}”的值与目标类型不匹配", location));
    }
    #endregion
}
