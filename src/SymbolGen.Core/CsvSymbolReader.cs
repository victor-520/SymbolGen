using System.Text;
using static SymbolGen.Core.SymbolRows;

namespace SymbolGen.Core;

/// <summary>
/// 按表头映射 CSV 逻辑记录，保留引号内的换行和字段空白
/// </summary>
public static class CsvSymbolReader
{
    #region 表头与成员映射
    /// <summary>
    /// 以逻辑行号标识成员，使未选中列的长度和换行变化不影响生成缓存
    /// </summary>
    /// <param name="text">宿主解码后的 CSV 文本</param>
    /// <param name="mapping">字段和分隔符配置</param>
    /// <param name="source">输入文件路径</param>
    /// <param name="offsets">诊断时按成员来源收集名称和值的零基字符偏移</param>
    /// <returns>完整模型或读取诊断</returns>
    /// <exception cref="ArgumentNullException">未提供映射配置</exception>
    public static ValidationResult Read(
        string? text,
        JsonMapping mapping,
        string source = "CSV",
        IDictionary<string, (int Name, int Value)>? offsets = null
    )
    {
        if (mapping is null)
            throw new ArgumentNullException(nameof(mapping));
        var location = new SourceLocation(source);
        var delimiter = mapping.Delimiter switch
        {
            "" or null => ",",
            @"\t" or "Tab" => "\t",
            "Semicolon" => ";",
            var value => value,
        };
        if (
            delimiter.Length != 1
            || delimiter[0] is '"' or '\r' or '\n' or '\0'
            || char.IsSurrogate(delimiter[0])
        )
            return Failure("InvalidDelimiter", "Delimiter 必须是单个非引号、非换行字符", location);
        if (!string.IsNullOrEmpty(mapping.Collection))
            return Failure("InvalidCollectionPath", "CSV 不支持 Collection，请留空", location);
        if (string.IsNullOrEmpty(text))
            return Failure("EmptyCsv", "CSV 缺少表头", location);
        var rows = new SymbolRows(mapping, location);
        var columns = new Dictionary<string, int>(StringComparer.Ordinal);
        var fields = new List<(string Text, int Offset)>();
        int position = text![0] == '\uFEFF' ? 1 : 0;
        int index = 0;
        ValidationResult Error(string code, string message, int offset)
        {
            int line = 1,
                start = 0;
            for (int i = 0; i < offset; i++)
            {
                if (text[i] is not ('\n' or '\r'))
                    continue;
                if (text[i] == '\r' && i + 1 < offset && text[i + 1] == '\n')
                    i++;
                line++;
                start = i + 1;
            }
            return Failure(code, message, new(source, line, offset - start + 1));
        }
        while (position < text.Length)
        {
            if (text[position] is '\r' or '\n')
            {
                position++;
                continue;
            }
            fields.Clear();
            while (true)
            {
                var offset = position;
                var field = ReadField(text, delimiter[0], ref position, out var problem);
                if (problem != null)
                    return Error(
                        "InvalidCsv",
                        $"第 {fields.Count + 1} 列{problem}",
                        position == text.Length ? offset : position
                    );
                fields.Add((field, offset));
                if (position == text.Length || text[position] != delimiter[0])
                    break;
                position++;
            }
            if (columns.Count == 0)
            {
                for (int i = 0; i < fields.Count; i++)
                {
                    var (name, offset) = fields[i];
                    if (string.IsNullOrWhiteSpace(name))
                        return Error("InvalidHeader", $"第 {i + 1} 列表头为空", offset);
                    if (columns.ContainsKey(name))
                        return Error("InvalidHeader", $"表头“{name}”重复", offset);
                    columns.Add(name, i);
                }
                foreach (
                    var key in new[] { mapping.NameField, mapping.ValueField }.Concat(
                        mapping.DescriptionFields ?? Enumerable.Empty<string>()
                    )
                )
                    if (string.IsNullOrWhiteSpace(key) || !columns.ContainsKey(key))
                        return Error("MissingField", $"表头缺少列“{key}”", fields[0].Offset);
                continue;
            }
            if (fields.Count != columns.Count)
                return Error(
                    "InvalidRow",
                    $"应有 {columns.Count} 列，实际 {fields.Count} 列，请检查第 {Math.Min(fields.Count, columns.Count) + 1} 列",
                    fields.Count > columns.Count ? fields[columns.Count].Offset : position
                );
            var nameField = fields[columns[mapping.NameField]];
            if (string.IsNullOrWhiteSpace(nameField.Text))
                return Error("EmptyName", "名称字段为空", nameField.Offset);
            var origin = $"{source}#csv[{index++}]";
            if (offsets != null)
                offsets[origin] = (nameField.Offset, fields[columns[mapping.ValueField]].Offset);
            rows.Add(new(origin), key => fields[columns[key]].Text);
        }
        if (columns.Count == 0)
            return Failure("EmptyCsv", "CSV 缺少表头", location);
        if (index == 0)
            return Failure("EmptyCsvData", "CSV 表头后至少需要一条记录", location);
        return rows.Finish();
    }
    #endregion


    #region 引号与分隔符
    /// <summary>
    /// 读取一个字段，结束时停在分隔符、记录结束符或首个非法字符处
    /// </summary>
    /// <param name="text">完整输入</param>
    /// <param name="delimiter">列分隔符</param>
    /// <param name="position">当前字符偏移</param>
    /// <param name="problem">引号错误说明</param>
    /// <returns>去除外层引号并还原成对双引号后的字段</returns>
    private static string ReadField(
        string text,
        char delimiter,
        ref int position,
        out string? problem
    )
    {
        problem = null;
        var start = position;
        if (position == text.Length || text[position] != '"')
        {
            while (
                position < text.Length
                && text[position] != delimiter
                && text[position] is not ('\r' or '\n')
            )
            {
                if (text[position] == '"')
                {
                    problem = "的未加引号字段含双引号";
                    break;
                }
                position++;
            }
            return text.Substring(start, position - start);
        }
        position++;
        var value = new StringBuilder();
        while (position < text.Length)
        {
            var ch = text[position++];
            if (ch != '"')
            {
                value.Append(ch);
                continue;
            }
            if (position < text.Length && text[position] == '"')
            {
                value.Append('"');
                position++;
                continue;
            }
            if (
                position < text.Length
                && text[position] != delimiter
                && text[position] is not ('\r' or '\n')
            )
                problem = "的结束引号后存在多余字符";
            return value.ToString();
        }
        problem = "的双引号未闭合";
        return "";
    }
    #endregion
}
