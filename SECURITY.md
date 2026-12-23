# 安全与隐私说明（Security Policy）

随摘是一款面向日常文字、文档与网页摘录的桌面工具，因为涉及剪贴板、UI Automation、全局鼠标/键盘钩子以及可选的外部翻译接口，我们在此公开说明所有敏感边界与防御措施，便于开源社区独立审计。

## 1. 隐私与网络边界

- **默认零联网**：默认不发起任何后台网络请求，不含遥测、统计或静默更新检查；仅在用户主动开启并使用「划词翻译」，或在「设置 → 关于」手动点击「检查更新」时发起按需请求。
- **可选翻译的严格约束**（见 `src/Suizhai/Translation/TranslationClient.cs`）：
  - 仅在用户主动点击「翻译」「生成译文」或「测试连接」时发送请求；
  - 远程地址强制 HTTPS，仅本机回环地址（`localhost` / `127.0.0.1`）允许 HTTP，禁用自动重定向与 Cookie；
  - API Key 使用 Windows DPAPI（`ProtectedData`，`CurrentUser` 作用域）并与规范化接口地址绑定加密保存；修改接口地址后无法解密旧 Key；
  - 错误提示与诊断日志绝不输出 Key、请求正文或服务端原始响应体；单次响应读取严格限流 2 MB。
- **诊断日志脱敏**（见 `src/Suizhai.Core/DiagnosticLog.cs` 与 `src/Suizhai/App.xaml.cs`）：只记录事件类别、异常类型、栈帧方法名和耗时，不写入摘录正文、剪贴板内容、窗口标题、URL 或异常消息正文。
- **可选手动版本更新的安全边界**（见 `src/Suizhai.Core/Update/UpdatePackage.cs` 与 `src/Suizhai/Update/UpdateService.cs`）：
  - 仅在用户于「设置 → 关于」手动点击「检查更新 / 下载并更新」时请求 GitHub Releases；
  - 强制标准 HTTPS（443 端口）且锁定 GitHub 官方发布域名白名单（`api.github.com`、`github.com`、`objects.githubusercontent.com`、`release-assets.githubusercontent.com`），禁用自动重定向并逐跳校验目标地址与目标仓库前缀；
  - 强制校验 `SHA256SUMS.txt` 中的更新包 ZIP 哈希与解压后 `Suizhai.exe` 哈希，并验证 Windows x64 PE 头部；
  - 解压实施流式字节上限（防 Zip Bomb）、拒绝路径穿越与重复条目、只放行白名单顶层文件，绝不写入 `data/` 目录；替换前自动备份数据库，先同盘落盘 `.new` 再原子切换，失败自动回滚。

## 2. 全局钩子与剪贴板安全审计

- **低级输入钩子**（见 `src/Suizhai/Selection/InputHook.cs`）：
  - 仅在「划词工具条」启用时挂载 `WH_MOUSE_LL` 与 `WH_KEYBOARD_LL`；在设置或托盘关闭工具条后立即卸载；
  - 所有钩子回调均无条件透传 `CallNextHookEx`，绝不拦截或修改任何按键；
  - **键盘钩子绝不是键盘记录器**：`KeyboardCallback` 不读取虚拟键码、扫描码或字符内容，仅在工具条可见或划词手势进行中时检测非注入物理按键并发送无参信号以自动收起浮条。
- **剪贴板保护**（见 `src/Suizhai/Capture/ClipboardAccess.cs`）：
  - 弹出划词工具条本身不碰剪贴板，仅点击按钮后才尝试抓取；
  - UIA 读取失败降级为模拟复制时，先备份原剪贴板并通过 `GetClipboardSequenceNumber()` 验证选区确实更新，还原前在持有剪贴板锁状态下再次核对序列号，避免覆盖用户期间新复制的内容；
  - 还原写入时附加 `ExcludeClipboardContentFromMonitorProcessing` / `CanIncludeInClipboardHistory` 标记，避免污染 Win+V 历史。

## 3. 文件、剪贴板富文本与外部进程防护

- **禁止不安全反序列化**：`src/Suizhai/Ui/Editor/MarkupEditor.Input.cs` 拒绝反序列化外部剪贴板的 `DataFormats.Xaml`，仅解析内部 Markdown、受限白名单 HTML 与 RTF。
- **防路径穿越与 Zip Slip**：`AttachmentStore` 强制要求附件文件名严格匹配「64 位小写 SHA-256 + 受支持图片扩展名」；`BackupService` 恢复前先校验 ZIP 清单并限制在目标目录内解压。
- **外部打开白名单**（见 `src/Suizhai/Ui/ShellLaunch.cs`）：打开外部链接仅放行 `http`、`https`、`mailto` 并拒绝控制字符；打开本地文件夹与文件统一经路径规范化与字符校验。

## 4. 报告安全漏洞

如发现潜在安全隐患（如路径穿越、命令/链接注入、剪贴板或凭据泄露等），**请勿直接公开提交包含利用细节的 Issue**：

- 请通过 GitHub 仓库的 **Security → Advisories → Report a vulnerability**（Private Vulnerability Reporting）私下提交；
- 若尚未开启该功能，可先提交简短标题不含细节的 Issue 请求私下联系渠道。

我们会在收到报告后尽快确认影响范围并发布修复版本。
