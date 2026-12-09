# 参与贡献（Contributing）

感谢你关注并愿意改进「随摘」！提交代码或功能建议前，请花两分钟了解项目的基本原则与开发流程。

## 项目设计底线

在设计和评审 PR 时，请守住以下产品边界：

1. **纯本地优先与数据可携带**：不引入账号体系、云同步后端或强制联网功能；全部用户数据保留在程序旁边的 `data/` 目录。
2. **隐私安全**：诊断日志、错误弹窗与测试快照绝不写入真实摘录正文、URL、窗口标题或 API Key；任何新增联网能力必须默认关闭且由用户显式触发。
3. **无损兼容**：保持纯文本 + 轻 Markdown 子集存储，保证已有数据库平滑升级与旧备份可恢复。
4. **界面克制一致**：视觉与交互规范遵循 [DESIGN.md](DESIGN.md)，浅色与深色色板资源键保持完全一致且通过 WCAG AA 对比度测试。

## 开发环境

- Windows 10 (1809+) / Windows 11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)（版本要求见 `global.json`）

```powershell
# 1. 构建并运行全部单元测试
dotnet test .\Suizhai.sln

# 2. 运行真实窗口交互冒烟测试（可选，会短暂弹出测试窗口）
$env:SUIZHAI_UI_TESTS = '1'
dotnet test .\tests\Suizhai.Tests\Suizhai.Tests.csproj --filter FullyQualifiedName~NarrowReadingAndAddingToMaterialsPreserveSearchAndSelection

# 3. 调试预览（使用独立临时数据目录，不干扰已安装的随摘）
dotnet run --project .\src\Suizhai -- --preview
```

## 提交 Pull Request 清单

- 代码改动聚焦单一问题，尽量补充对应的单元测试（Core 逻辑放 `tests/Suizhai.Core.Tests`，WPF/ViewModel 放 `tests/Suizhai.Tests`）。
- 若修改了主题颜色资源，确保 `Light.xaml` 与 `Dark.xaml` 键名一致且 `PaletteTests` 全部通过。
- 若修改了外部进程启动、剪贴板、文件读写或网络请求，确保遵循 [SECURITY.md](SECURITY.md) 的校验边界。
- 提交前确认 `dotnet test .\Suizhai.sln` 为 0 警告、0 失败，且未误提交 `data/`、`.db` 或临时文件。
