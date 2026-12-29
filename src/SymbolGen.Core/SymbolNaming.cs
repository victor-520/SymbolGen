using System.Globalization;

namespace SymbolGen.Core;

/// <summary>
/// 按 C# 标识符规则检查名称并转换成员拼写
/// </summary>
public static class SymbolNaming
{
    #region Field
    /// <summary>
    /// 需要逐字标识符前缀的保留字和编译器内部关键字
    /// </summary>
    private static readonly HashSet<string> Keywords = new(
        (
            "abstract as base bool break byte case catch char checked class const continue decimal default delegate do double else enum event explicit extern false finally fixed float for foreach goto if implicit in int interface internal is lock long namespace new null object operator out override params private protected public readonly ref return sbyte sealed short sizeof stackalloc static string struct switch this throw true try typeof uint ulong unchecked unsafe ushort using virtual void volatile while __arglist __makeref __reftype __refvalue"
        ).Split(' '),
        StringComparer.Ordinal
    );
    #endregion


    #region 成员命名
    /// <summary>
    /// 转换成员名称，数字开头补下划线，保留字补逐字前缀
    /// </summary>
    /// <param name="name">原始成员名称</param>
    /// <param name="rule">成员命名规则</param>
    /// <returns>可写入源码的拼写，无法转换时为空</returns>
    public static string? GetMemberName(string? name, NamingRule rule)
    {
        if (name is null || name.Length == 0)
            return null;
        if (rule == NamingRule.PascalCase)
        {
            if (name[0] == '@')
            {
                if (!IsIdentifier(name))
                    return null;
                name = name.Substring(1);
            }
            var parts = name.Split(
                new[] { '.', '_', '-', ' ' },
                StringSplitOptions.RemoveEmptyEntries
            );
            if (parts.Length == 0)
                return null;
            name = string.Concat(
                parts.Select(part => char.ToUpperInvariant(part[0]) + part.Substring(1))
            );
        }
        else if (rule != NamingRule.Preserve)
            return null;

        if (char.IsDigit(name[0]))
            name = "_" + name;
        if (Keywords.Contains(name))
            name = "@" + name;
        return IsIdentifier(name) ? name : null;
    }
    #endregion


    #region 标识符校验
    /// <summary>
    /// 检查完整标识符，允许显式转义，拒绝不可见格式控制符
    /// </summary>
    /// <param name="name">待检查的源码拼写</param>
    /// <returns>是否可直接作为标识符</returns>
    internal static bool IsIdentifier(string? name)
    {
        if (name is null || name.Length == 0 || Keywords.Contains(name))
            return false;
        int start = name[0] == '@' ? 1 : 0;
        if (start == name.Length)
            return false;
        for (int i = start; i < name.Length; i++)
        {
            char c = name[i];
            var category = char.GetUnicodeCategory(c);
            if (c == '_' || char.IsLetter(c) || category == UnicodeCategory.LetterNumber)
                continue;
            if (
                i > start
                && category
                    is UnicodeCategory.DecimalDigitNumber
                        or UnicodeCategory.ConnectorPunctuation
                        or UnicodeCategory.NonSpacingMark
                        or UnicodeCategory.SpacingCombiningMark
            )
                continue;
            return false;
        }
        return true;
    }
    #endregion
}
