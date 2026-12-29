# SymbolGen.Cli

使用 .NET 8 在编译前生成独立 C# 文件。每份 JSON 配置对应一个输入和一个输出，不需要加载 Roslyn。

## 快速开始

在包含工具包的工作区根目录使用本地工具目录。示例采用 Windows PowerShell，其他环境使用相应的可执行文件名。

```powershell
dotnet tool install SymbolGen.Cli --version 0.1.0-local.p12.1 --tool-path ./artifacts/tools --add-source ./artifacts/packages
$tool = './artifacts/tools/symbolgen.exe'
& $tool --version
& $tool --help
& $tool validate --config samples/Cli/symbolgen.json
& $tool generate --config samples/Cli/symbolgen.json
& $tool check --config samples/Cli/symbolgen.json
exit $LASTEXITCODE
```

以下配置读取同目录的 Keys.json，例如 `[{"Name":"Start","Value":"start"}]`。

```json
{
  "Input": "Keys.json",
  "Output": "Generated/Keys.g.cs",
  "Namespace": "Example",
  "ClassName": "Keys",
  "NameField": "Name",
  "ValueField": "Value"
}
```

- `--input` 和 `--output` 可覆盖配置路径。两者均相对配置目录，不接受绝对路径、上级路径或目录内的链接和联接。输出须以 .g.cs 结尾。
- 必填映射为 Namespace、ClassName、NameField、ValueField。可选 DescriptionField（多字段用逗号分隔）、NameStyle（Preserve 或 PascalCase）、OutputKind（Constants 或 Enum）、ValueType（string、int、long、bool）。枚举默认 int。配置项使用字符串，HeaderRow 也接受整数。
- JSON 的 Collection 是点分路径，默认根数组。XML 使用绝对元素路径，如 /States/State，属性以 @ 开头。CSV 使用表头，Delimiter 默认逗号，可指定 Semicolon、Tab 或单字符。
- xlsx 需要 SheetName、可选 HeaderRow（默认 1）。命令行另传 `--excel-tool <可信的 SymbolGen.Excel.dll 路径>`，相对当前工作目录解析。使用 SymbolGen.Excel 0.1.0-local.p11.1 包内 tools/net8.0 的完整工具目录，需能调用 dotnet。临时 JSON 在执行后清理。

## CI 与文件保护

validate 验证配置和输入，不写目标。check 仅比较源码字节。generate 在内容变化时写入 UTF-8 无 BOM、LF 换行的源码及同名 .symbolgen 摘要。请一起保存两者，避免版本控制转换换行。若文件缺失一项或被修改，先人工核查并备份，或选择新的输出路径。不要让多个进程同时写同一目标。

| 退出码 | 含义 |
| --- | --- |
| 0 | 成功 |
| 1 | 输入数据、执行、文件归属或读写错误 |
| 2 | 参数、配置或路径规则错误 |
| 3 | check 发现源码缺失或过期 |
