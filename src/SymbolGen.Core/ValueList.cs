using System.Collections.ObjectModel;

namespace SymbolGen.Core;

/// <summary>
/// 按元素及其顺序比较的只读快照
/// </summary>
/// <typeparam name="T">具有稳定相等语义的元素类型</typeparam>
public sealed class ValueList<T> : ReadOnlyCollection<T>, IEquatable<ValueList<T>>
{
    #region Ctor
    /// <summary>
    /// 复制输入以隔离调用方后续修改
    /// </summary>
    /// <param name="items">按输入顺序排列的元素</param>
    public ValueList(IEnumerable<T> items)
        : base(items.ToArray()) { }
    #endregion


    #region Override IEquatable
    /// <inheritdoc />
    public bool Equals(ValueList<T>? other) =>
        ReferenceEquals(this, other)
        || (other != null && Count == other.Count && this.SequenceEqual(other));
    #endregion


    #region Override Object
    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as ValueList<T>);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        int hash = 17;
        foreach (var item in this)
            hash = unchecked(hash * 31 + (item?.GetHashCode() ?? 0));
        return hash;
    }
    #endregion
}
