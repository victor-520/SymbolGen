# SymbolGen

本地预发布包，供 C# 项目在编译时从 JSON 生成常量或枚举。保留所有权利。

将包所在目录作为本地 NuGet 源，在 SDK 风格项目中添加以下配置。使用集中包版本管理时，将版本移到对应的 PackageVersion。

```xml
<ItemGroup>
  <PackageReference Include="SymbolGen" Version="0.1.0-local.p7.1" PrivateAssets="all" />
  <SymbolGen Include="Keys.json" Namespace="Example" ClassName="Keys"
             NameField="Name" ValueField="Value" />
</ItemGroup>
```

在项目目录创建 `Keys.json`，内容为 `[{"Name":"Start","Value":"start"}]`。还原并构建后，C# 可直接引用 `Example.Keys.Start`，值为 `"start"`。包自动导入构建配置，无需手动引用 DLL。

要生成枚举，请设置 `OutputKind="Enum"` 并提供 Int32 范围内的整数值。
