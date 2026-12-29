using System.Globalization;
using System.Text;
using System.Text.Json;
using DataKit.Excel;

namespace SymbolGen.Excel;

/// <summary>
/// 在独立进程中将工作表转换为生成器可读取的 JSON 数组
/// </summary>
internal static class Program
{
    #region 构建转换
    /// <summary>
    /// 从当前中间目录读取构建清单，任一输入失败时阻止后续编译
    /// </summary>
    /// <returns>全部转换成功返回零</returns>
    private static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        var path = "inputs.txt";
        var keys = new HashSet<string>();
        try
        {
            foreach (var line in File.ReadLines("inputs.txt"))
            {
                var parts = line.Split('|', 4);
                if (
                    parts.Length != 4
                    || !int.TryParse(parts[0], CultureInfo.InvariantCulture, out var key)
                    || !keys.Add(parts[0])
                )
                    throw new InvalidDataException("输入清单无效或工作簿标识冲突");
                path = parts[1];
                if (string.IsNullOrWhiteSpace(parts[3]))
                    throw new InvalidDataException("必须指定 SheetName");
                if (
                    !int.TryParse(
                        parts[2] == "" ? "1" : parts[2],
                        NumberStyles.None,
                        CultureInfo.InvariantCulture,
                        out var header
                    ) || header is < 1 or > 1048576
                )
                    throw new InvalidDataException("HeaderRow 必须为 1 到 1048576 的整数");
                var output = key.ToString(CultureInfo.InvariantCulture) + ".json";
                var bytes = ConvertSheet(path, parts[3], header);
                if (File.Exists(output) && File.ReadAllBytes(output).AsSpan().SequenceEqual(bytes))
                    continue;
                var temp = Path.GetRandomFileName();
                try
                {
                    File.WriteAllBytes(temp, bytes);
                    File.Move(temp, output, true);
                }
                finally
                {
                    File.Delete(temp);
                }
            }
            return 0;
        }
        catch (Exception error)
        {
            // 保留 MSBuild 导航位置，避免系统异常在正文重复暴露路径。
            var message = error switch
            {
                FileNotFoundException or DirectoryNotFoundException => "找不到工作簿或中间目录",
                UnauthorizedAccessException => "工作簿或中间目录访问被拒绝",
                IOException => "读写失败，请检查文件占用和中间目录",
                _ => error.Message,
            };
            Console.WriteLine($"{path} : error SGX002: {message}");
            return 1;
        }
    }

    /// <summary>
    /// 按表头生成对象，保留空说明并跳过全空行
    /// </summary>
    /// <param name="path">工作簿绝对路径</param>
    /// <param name="sheet">工作表名称</param>
    /// <param name="header">从一开始的表头行号</param>
    /// <returns>UTF-8 编码的 JSON 数组</returns>
    private static byte[] ConvertSheet(string path, string sheet, int header)
    {
        var (lastRow, lastColumn, cell) = OpenSheet(path, sheet);
        if (header > lastRow)
            throw new InvalidDataException($"工作表“{sheet}”缺少第 {header} 行表头");
        var names = new HashSet<string>(StringComparer.Ordinal);
        var columns = new List<(int Column, string Name)>();
        for (int column = 1; column <= lastColumn; column++)
        {
            var name = cell(header, column);
            if (string.IsNullOrWhiteSpace(name))
            {
                if (
                    Enumerable
                        .Range(header + 1, lastRow - header)
                        .Any(row => cell(row, column).Length != 0)
                )
                    throw new InvalidDataException(
                        $"工作表“{sheet}”第 {header} 行第 {column} 列缺少表头"
                    );
                continue;
            }
            if (!names.Add(name))
                throw new InvalidDataException(
                    $"工作表“{sheet}”第 {header} 行第 {column} 列表头“{name}”重复"
                );
            columns.Add((column, name));
        }
        if (columns.Count == 0)
            throw new InvalidDataException($"工作表“{sheet}”表头为空");
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartArray();
            for (int row = header + 1; row <= lastRow; row++)
            {
                if (columns.All(c => cell(row, c.Column).Length == 0))
                    continue;
                writer.WriteStartObject();
                foreach (var column in columns)
                    writer.WriteString(column.Name, cell(row, column.Column));
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }
        return buffer.ToArray();
    }
    #endregion


    #region 工作表读取
    /// <summary>
    /// 隔离 DataKit 快照类型，读取期间拒绝并发写入，按固定文化转换底层值
    /// </summary>
    /// <param name="path">工作簿路径</param>
    /// <param name="name">要读取的工作表</param>
    /// <returns>末行、末列及从一开始的单元格取值委托</returns>
    private static (int LastRow, int LastColumn, Func<int, int, string> Cell) OpenSheet(
        string path,
        string name
    )
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var sheet = ExcelData.Open(stream).GetSheet(name);
        var range = sheet.UsedRange ?? throw new InvalidDataException($"工作表“{name}”为空");
        return (
            range.LastRow,
            range.LastColumn,
            (row, column) =>
                Convert.ToString(sheet.GetValue(row, column), CultureInfo.InvariantCulture) ?? ""
        );
    }
    #endregion
}
