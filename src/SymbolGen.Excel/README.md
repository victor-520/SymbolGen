# SymbolGen.Excel

本地预发布扩展。消费项目需直接引用 SymbolGen 和 SymbolGen.Excel，均使用 PrivateAssets="all"。构建机需可从 PATH 调用 dotnet 并安装 .NET 8 运行时。无需 Office。

```xml
<ItemGroup>
  <PackageReference Include="SymbolGen" Version="0.1.0-local.p10.1" PrivateAssets="all" />
  <PackageReference Include="SymbolGen.Excel" Version="0.1.0-local.p11.1" PrivateAssets="all" />
  <SymbolGen Include="ErrorCodes.xlsx" Namespace="Example" ClassName="ErrorCodes"
             SheetName="故障码" HeaderRow="2" NameField="Name" ValueField="Code"
             DescriptionField="Description" ValueType="int" />
</ItemGroup>
```

仅支持 xlsx，每个文件选一张表。SheetName 必填，HeaderRow 从 1 开始，默认 1。表头区分大小写且不可重复。忽略全空行和全空列，名称和值不可为空。数字读取底层值，需保留前导零时请用文本。公式只读缓存，不重算。合并区域不填充，请使用普通数据表。

普通和设计时构建均转换，失败时阻止编译。工作簿快照受 32 MiB 文件、128 MiB 解压及全工作簿 100 万格预算限制。中间 JSON 含完整数据行，请勿分发 obj。
