namespace SymbolGen.Core;

/// <summary>
/// 生成的 C# 类型种类
/// </summary>
public enum OutputKind
{
    /// <summary>
    /// 静态常量类
    /// </summary>
    Constants,

    /// <summary>
    /// 以 Int32 为基础类型的枚举
    /// </summary>
    Enum,
}

/// <summary>
/// 原始文本对应的目标值类型
/// </summary>
public enum SymbolValueKind
{
    /// <summary>
    /// 字符串常量
    /// </summary>
    String,

    /// <summary>
    /// 32 位有符号整数
    /// </summary>
    Int32,

    /// <summary>
    /// 64 位有符号整数
    /// </summary>
    Int64,

    /// <summary>
    /// 布尔常量
    /// </summary>
    Boolean,
}

/// <summary>
/// 成员名称转换方式
/// </summary>
public enum NamingRule
{
    /// <summary>
    /// 保留合法标识符的拼写
    /// </summary>
    Preserve,

    /// <summary>
    /// 将分段首字母大写并拼接
    /// </summary>
    PascalCase,
}

/// <summary>
/// 输入数据中的诊断位置
/// </summary>
/// <param name="Source">来源标识</param>
/// <param name="Line">从 1 开始的行号，未知时为空</param>
/// <param name="Column">从 1 开始的列号，未知时为空</param>
public sealed record SourceLocation(string Source, int? Line = null, int? Column = null);

/// <summary>
/// 保存转换前的成员数据
/// </summary>
/// <param name="Name">原始名称</param>
/// <param name="Value">未裁剪、未转义的原始值</param>
/// <param name="ValueKind">目标值类型</param>
/// <param name="Description">成员文档说明</param>
/// <param name="Location">成员在输入中的位置</param>
public sealed record SymbolMember(
    string? Name,
    string? Value,
    SymbolValueKind ValueKind = SymbolValueKind.String,
    string? Description = null,
    SourceLocation? Location = null
);

/// <summary>
/// 单个生成目标及其有序输入
/// </summary>
/// <param name="Namespace">点号分隔的命名空间</param>
/// <param name="TypeName">目标类型标识符</param>
/// <param name="Output">生成类型种类</param>
/// <param name="Members">按声明顺序保存的成员快照</param>
/// <param name="Naming">仅应用于成员的命名规则</param>
/// <param name="Location">目标配置来源，也是成员位置的回退值</param>
public sealed record SymbolModel(
    string? Namespace,
    string? TypeName,
    OutputKind Output,
    ValueList<SymbolMember> Members,
    NamingRule Naming = NamingRule.Preserve,
    SourceLocation? Location = null
)
{
    #region Prop
    /// <summary>
    /// 默认公开生成类型，关闭后仅在当前程序集内可见
    /// </summary>
    public bool IsPublic { get; init; } = true;

    /// <summary>
    /// 生成类型的文档说明，缺省时使用类型名称
    /// </summary>
    public string? Description { get; init; }
    #endregion
}

/// <summary>
/// 核心校验发现的问题
/// </summary>
/// <param name="Code">与展示文字无关的问题代码</param>
/// <param name="Message">问题说明</param>
/// <param name="Location">问题所在位置</param>
/// <param name="RelatedLocation">发生冲突时首次声明的位置</param>
public sealed record ValidationError(
    string Code,
    string Message,
    SourceLocation? Location,
    SourceLocation? RelatedLocation = null
);

/// <summary>
/// 校验成功时保留输入顺序并仅替换成员名称
/// </summary>
/// <param name="Model">可供生成使用的模型，校验失败时为空</param>
/// <param name="Errors">按检查顺序排列的问题</param>
public sealed record ValidationResult(SymbolModel? Model, ValueList<ValidationError> Errors);
