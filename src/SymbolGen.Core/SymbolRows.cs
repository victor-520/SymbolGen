namespace SymbolGen.Core;

/// <summary>
/// 统一收集不同数据源的成员和诊断，任一行出错时舍弃整个模型
/// </summary>
/// <param name="mapping">当前文件的映射规则</param>
/// <param name="location">输入文件位置</param>
internal sealed class SymbolRows(JsonMapping mapping, SourceLocation location)
{
    #region Field
    /// <summary>
    /// 按文档顺序保存的原始成员
    /// </summary>
    private readonly List<SymbolMember> members = new();
    #endregion


    #region Prop
    /// <summary>
    /// 当前文件的行和字段错误
    /// </summary>
    internal List<ValidationError> Errors { get; } = new();
    #endregion


    #region 成员映射
    /// <summary>
    /// 共用名称和值字段时只取一次，说明按配置顺序拼接
    /// </summary>
    /// <param name="at">当前行的位置</param>
    /// <param name="read">读取当前行的字段并记录错误</param>
    internal void Add(SourceLocation at, Func<string, string?> read)
    {
        var name = read(mapping.NameField);
        var value = mapping.ValueField == mapping.NameField ? name : read(mapping.ValueField);
        var description = mapping.DescriptionFields is { Count: > 0 } fields
            ? string.Join("；", fields.Select(read))
            : null;
        members.Add(new(name, value, mapping.ValueKind, description, at));
    }

    /// <summary>
    /// 汇总当前输入的映射结果
    /// </summary>
    /// <returns>完整模型或全部读取错误</returns>
    internal ValidationResult Finish() =>
        new(
            Errors.Count == 0
                ? new(
                    mapping.Namespace,
                    mapping.TypeName,
                    mapping.Output,
                    new(members),
                    mapping.Naming,
                    location
                )
                : null,
            new(Errors)
        );

    /// <summary>
    /// 为无法继续读取的输入生成单条诊断
    /// </summary>
    /// <param name="code">错误代码</param>
    /// <param name="message">错误说明</param>
    /// <param name="at">错误位置</param>
    /// <returns>不含模型的失败结果</returns>
    internal static ValidationResult Failure(string code, string message, SourceLocation at) =>
        new(null, new([new ValidationError(code, message, at)]));
    #endregion
}
