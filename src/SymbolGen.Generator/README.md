# SymbolGen

本地预发布包，供 C# 项目在编译时从 JSON、XML 或 CSV 生成常量或枚举。保留所有权利。

将包所在目录作为本地 NuGet 源，在 SDK 风格项目中添加以下配置。使用集中包版本管理时，将版本移到对应的 PackageVersion。

```xml
<ItemGroup>
  <PackageReference Include="SymbolGen" Version="0.1.0-local.p10.1" PrivateAssets="all" />
  <SymbolGen Include="Keys.json" Namespace="Example" ClassName="Keys"
             NameField="Name" ValueField="Value" />
</ItemGroup>
```

在项目目录创建 `Keys.json`，内容为 `[{"Name":"Start","Value":"start"}]`。还原并构建后，C# 可直接引用 `Example.Keys.Start`，值为 `"start"`。包自动导入构建配置，无需手动引用 DLL。

要生成枚举，请设置 `OutputKind="Enum"` 并提供 Int32 范围内的整数值。

## XML 数据源

将以下项加入项目的 ItemGroup。输入文件扩展名为 .xml，Namespace 也可通过项目属性 SymbolGenNamespace 统一指定。

```xml
<SymbolGen Include="Variables.xml" Namespace="Example" ClassName="VariableKeys"
           Collection="/Variables/Variable" NameField="@Name"
           ValueField="@Address" DescriptionField="@Description" />
```

```xml
<Variables>
  <Variable Name="Start" Address="D100" Description="启动地址" />
</Variables>
```

生成的 `Example.VariableKeys.Start` 值为 `"D100"`。设置 `ValueType="int"` 或 `OutputKind="Enum"` 时请改用整数地址。

- Collection 从根元素开始，按文档顺序选择所有匹配项。字段使用相对路径，如 `Name`、`Info/Address` 或 `Info/@Code`。说明可用逗号分隔多个字段。
- 路径区分大小写，最多 64 段，不支持 XPath 表达式。每个字段逐段唯一，末段为属性或纯文本元素。缺失、重复或复合值会阻止该文件生成。
- 整个文档仅支持无命名空间的元素和属性，允许未使用的命名空间声明。禁止 DTD 和外部实体。

## CSV 数据源

在 ItemGroup 中加入以下配置。将 ErrorCodes.csv 保存为 UTF-8，可带 BOM。

```xml
<SymbolGen Include="ErrorCodes.csv" Namespace="Example" ClassName="ErrorCodes"
           NameField="Name" ValueField="Code" DescriptionField="Message" ValueType="int" />
```

```csv
Name,Code,Message
MotorTimeout,1001,"电机超时,请检查"
CylinderTimeout,1002,气缸超时
```

生成 `Example.ErrorCodes.MotorTimeout`，值为 1001。省略 ValueType 可生成字符串，设置 `OutputKind="Enum"` 可生成 Int32 枚举。

- Collection 留空。Delimiter 默认英文逗号，可填单个字符如 `|`，分号和制表符建议使用 `Semicolon` 和 `Tab`。项目默认值用 SymbolGenDelimiter 设置。
- 首条非空记录是表头，按大小写精确匹配，不修剪字段。表头不能为空或重复。每行列数必须与表头一致，未选中列也计入。完全空行跳过，空白行按数据处理。
- 双引号只能从字段开头出现。引号内允许分隔符和换行，连续两个双引号表示一个双引号。结束引号后只能接分隔符、换行或文件结尾。
- 名称和值不能是空串或纯空白，空说明允许。整数使用 InvariantCulture 和 NumberStyles.Integer，允许正负号和首尾空白，不接受千位分隔符、小数或溢出。
