# SymbolGen

SymbolGen 计划从结构化数据生成带中文文档注释的 C# 常量和枚举。当前处于 P1，已建立工程和基础测试，尚无可使用的生成器或 NuGet 包。

## 本地验证

在解决方案根目录运行以下命令。本次验证使用 .NET SDK 10.0.402 和 .NET 8 测试运行时，首次还原需要访问 NuGet 源或已有完整缓存。

```powershell
dotnet restore SymbolGen.sln
dotnet build SymbolGen.sln -c Debug --no-restore
dotnet test SymbolGen.sln -c Debug --no-build
dotnet build SymbolGen.sln -c Release --no-restore
dotnet test SymbolGen.sln -c Release --no-build
```

每种配置应通过 3 项基础测试。测试范围包括两个程序集的目标框架、Core 的直接程序集引用和 Roslyn 空驱动。

## 开发入口

- [解决方案](SymbolGen.sln) 包含两个类库和两个测试工程。
- [架构概览](docs/Architecture/项目架构概览.md) 说明依赖方向和宿主版本选择。
- [阶段记录](docs/阶段记录.md) 记录验证结果和下一步。

项目保持私有，保留所有权利。
