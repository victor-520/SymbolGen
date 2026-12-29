using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using SymbolGen.Core;

namespace SymbolGen.Cli;

/// <summary>
/// 解析单个生成任务，复用 Core 的读取、校验和源码输出
/// </summary>
internal static class Program
{
    #region Field
    /// <summary>
    /// 配置白名单，拒绝拼写错误导致的隐式默认值
    /// </summary>
    private static readonly HashSet<string> Keys = new(StringComparer.OrdinalIgnoreCase)
    {
        "Input",
        "Output",
        "Namespace",
        "ClassName",
        "NameField",
        "ValueField",
        "DescriptionField",
        "Collection",
        "Delimiter",
        "NameStyle",
        "ValueType",
        "OutputKind",
        "SheetName",
        "HeaderRow",
    };
    #endregion


    #region 命令执行
    /// <summary>
    /// 区分配置错误、输入输出错误和需要重新生成的文件
    /// </summary>
    /// <param name="args">命令、配置路径和可选的文件覆盖参数</param>
    /// <returns>成功为零，配置错误为二，过期为三，其他失败为一</returns>
    private static int Main(string[] args)
    {
        try
        {
            if (args is ["--help"] or ["-h"])
            {
                Console.WriteLine(
                    "symbolgen generate|validate|check --config <配置.json> [--input <输入>] [--output <输出.g.cs>] [--excel-tool <SymbolGen.Excel.dll>]"
                );
                Console.WriteLine(
                    "generate 写入，validate 仅校验，check 只检查是否过期。文件路径相对配置目录。"
                );
                Console.WriteLine(
                    "--help 显示帮助，--version 显示版本。退出码 0 成功，1 读取、校验或写入失败，2 配置错误，3 文件缺失或过期。"
                );
                return 0;
            }
            if (args is ["--version"])
            {
                Console.WriteLine(
                    typeof(Program)
                        .Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
                        .InformationalVersion
                );
                return 0;
            }
            if (args.Length == 0 || args[0] is not ("generate" or "check" or "validate"))
                throw new ArgumentException(
                    "请指定 generate、validate 或 check，使用 --help 查看参数"
                );
            var options = new Dictionary<string, string>();
            for (int i = 1; i < args.Length; i += 2)
            {
                if (
                    args[i] is not ("--config" or "--input" or "--output" or "--excel-tool")
                    || i + 1 >= args.Length
                    || string.IsNullOrWhiteSpace(args[i + 1])
                    || args[i + 1].StartsWith("--", StringComparison.Ordinal)
                    || !options.TryAdd(args[i], args[i + 1])
                )
                    throw new ArgumentException($"参数无效、重复或缺少值：{args[i]}");
            }
            if (!options.TryGetValue("--config", out var file))
                throw new ArgumentException("缺少 --config");
            var config = Path.GetFullPath(file);
            var root = Path.GetDirectoryName(config)!;
            var settings = Load(config);
            string Read(string key) => settings.GetValueOrDefault(key, "").Trim();
            var (mapping, error) = JsonMapping.Parse(key =>
                Read(key == "Output" ? "OutputKind" : key)
            );
            if (mapping is null)
                throw new ArgumentException(error);
            var input = ManagedOutput.Resolve(
                root,
                options.GetValueOrDefault("--input", Read("Input"))
            );
            var output = ManagedOutput.Resolve(
                root,
                options.GetValueOrDefault("--output", Read("Output"))
            );
            ManagedOutput.VerifyPaths(config, input, output);
            var result = Path.GetExtension(input).ToLowerInvariant() switch
            {
                ".json" => JsonSymbolReader.Read(ReadText(input), mapping, input),
                ".xml" => XmlSymbolReader.Read(ReadText(input), mapping, input),
                ".csv" => CsvSymbolReader.Read(ReadText(input), mapping, input),
                ".xlsx" => JsonSymbolReader.Read(
                    ConvertWorkbook(
                        input,
                        Read("SheetName"),
                        Read("HeaderRow"),
                        options.GetValueOrDefault("--excel-tool")
                    ),
                    mapping,
                    input
                ),
                _ => throw new ArgumentException("输入仅支持 .json、.xml、.csv 和 .xlsx"),
            };
            var generated = result.Model is { } model
                ? CSharpEmitter.Generate(model)
                : new GenerationResult(null, result.Errors);
            if (generated.Source is null)
            {
                foreach (var issue in generated.Errors)
                {
                    var at = issue.Location;
                    var position = at?.Line is { } line ? $"({line},{at.Column ?? 1})" : "";
                    Console.Error.WriteLine(
                        $"{at?.Source ?? input}{position}: {issue.Code} {issue.Message}"
                    );
                }
                return 1;
            }
            if (args[0] == "validate")
            {
                Console.WriteLine($"校验通过 {input}");
                return 0;
            }
            return ManagedOutput.Apply(output, generated.Source, args[0] == "check");
        }
        catch (Exception e) when (e is ArgumentException or JsonException)
        {
            Console.Error.WriteLine($"参数或配置错误：{e.Message}");
            return 2;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"执行失败：{e.Message}");
            return 1;
        }
    }
    #endregion


    #region 配置与输入
    /// <summary>
    /// 只接受声明过的标量配置，禁止同一选项重复定义
    /// </summary>
    /// <param name="path">配置文件完整路径</param>
    /// <returns>大小写不敏感的配置字典</returns>
    private static Dictionary<string, string> Load(string path)
    {
        using var document = JsonDocument.Parse(ReadText(path));
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("配置必须是 JSON 对象");
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in document.RootElement.EnumerateObject())
        {
            if (
                !Keys.Contains(item.Name)
                || !(
                    item.Value.ValueKind == JsonValueKind.String
                    || (
                        item.Name.Equals("HeaderRow", StringComparison.OrdinalIgnoreCase)
                        && item.Value.ValueKind == JsonValueKind.Number
                    )
                )
                || !values.TryAdd(item.Name, item.Value.ToString())
            )
                throw new ArgumentException($"未知、重复或类型错误的配置项：{item.Name}");
        }
        return values;
    }

    /// <summary>
    /// 拒绝无效编码，避免将损坏的文本写入生成文件
    /// </summary>
    /// <param name="path">输入路径</param>
    /// <returns>解码后的文本</returns>
    private static string ReadText(string path) =>
        File.ReadAllText(path, new UTF8Encoding(false, true));

    /// <summary>
    /// 仅调用命令行显式指定的 Excel 扩展，在独立临时目录交换数据
    /// </summary>
    /// <param name="input">工作簿路径</param>
    /// <param name="sheet">工作表名</param>
    /// <param name="header">表头行</param>
    /// <param name="tool">可信的扩展入口路径</param>
    /// <returns>转换后的 JSON 数组</returns>
    private static string ConvertWorkbook(string input, string sheet, string header, string? tool)
    {
        if (tool is null || Path.GetFileName(tool) != "SymbolGen.Excel.dll" || !File.Exists(tool))
            throw new ArgumentException("xlsx 需要 --excel-tool 指向 SymbolGen.Excel.dll");
        if (
            sheet.Length == 0
            || (header.Length > 0 && !int.TryParse(header, out _))
            || (input + sheet + header).IndexOfAny(['\r', '\n', '|']) >= 0
        )
            throw new ArgumentException("请检查 SheetName、HeaderRow 和工作簿路径");
        var folder = Directory.CreateTempSubdirectory("SymbolGen-");
        var manifest = Path.Combine(folder.FullName, "inputs.txt");
        var json = Path.Combine(folder.FullName, "1.json");
        try
        {
            File.WriteAllText(manifest, $"1|{input}|{header}|{sheet}");
            var info = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = folder.FullName,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            info.ArgumentList.Add(Path.GetFullPath(tool));
            using var process = Process.Start(info) ?? throw new IOException("Excel 扩展未启动");
            var message = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0)
                throw new IOException($"Excel 转换失败：{message}");
            return ReadText(json);
        }
        finally
        {
            File.Delete(json);
            File.Delete(manifest);
            folder.Delete();
        }
    }
    #endregion
}
