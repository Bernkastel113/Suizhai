# 随摘界面规范

## 工作区

随摘以摘录的原文为阅读起点。（用户确认）

主工作区采用「空气感工作台骨架 + 暖纸淡墨松青配色」。（用户确认）顶栏集中抽屉开关、品牌、分段工作区切换（概览 / 摘录 / 清单）、居中搜索框（内置一键清空 × 按钮与外置 `Ctrl+K` 命令面板胶囊按钮）与快捷操作；左侧分类/标签/来源/回收站抽屉默认收起为 0 宽，按需展开（`Ctrl+B`）。

## 品牌和外观

- 保留「随摘」与应用图标。浅色以极净暖白纸面（`PageBrush`）承托阅读区，以温润米灰（`CanvasBrush`）与纯白浮卡（`SurfaceBrush`）区分队列与概览层级，提纯松青（`BrandBrush`）为单一品牌强调色，柔琥珀（`MarkerBrush`）专用于划重点与搜索命中；深色使用温润炭墨夜读底面与提亮松青。（用户确认）
- 主题色板在 [Light.xaml](src/Suizhai/Themes/Light.xaml) 和 [Dark.xaml](src/Suizhai/Themes/Dark.xaml) 一一对应，共享完全一致的资源键并通过 `PaletteTests` 的 WCAG AA（4.5:1）自动校验。（Agent 推断）
- 单屏右上区域最多保留一个高饱和松青主按钮（`PrimaryButton`），次主动作与顶栏「+ 新建备忘」采用柔和浅松青胶囊（`SoftAccentButton`）。（Agent 推断）
- 界面使用 `UiFont`（`Segoe UI Variable, Microsoft YaHei UI`），数字与计数统一等宽对齐；正文和译文遵循用户设置的 `ReadingFont`、字号与行距，标题与正文严格共用同一垂直左锚线。（Agent 推断）
- 共享控件语法（分段胶囊 `SegmentedTrack` / `WorkspaceTab`、轻筛选胶囊 `QuickFilterPill`、浮卡队列项 `ExcerptQueueItem`、发丝进度轨 `HairlineReadingSlider`、悬停行内微按钮 `InlineActionButton`）集中在 [Controls.xaml](src/Suizhai/Themes/Controls.xaml)。（Agent 推断）

## 操作与状态

- **摘录队列**：顶部 48px 轻工具栏提供「全部 / 星标 / 回顾 / 来源」快捷切换，并与右侧阅读工具栏底边线平齐。纯文字条目去掉重复文档占位方块，仅含图片附件显示缩略图；选中态为柔边纯白浮卡与细左松青指示条，悬停浮现行内快捷操作（星标 / 复制 / 加入清单）。（Agent 推断）
- **阅读画布**：顶部 48px 工具栏提供分段切换（阅读 / 双栏对照或译文 / 备注）、内联轻量保存状态、琥珀命中胶囊、生成译文、星标与加入清单入口；错误提示独立贴顶展示，避免窄窗底边遮挡。宽屏（≥ 760 DIP）启用「双栏对照」时原文与译文首行水平基线齐平，译文支持直接编辑自动保存与一键补译/重译，窄于 760 DIP 自动切换为单栏「译文」视图并同步顶部激活态；长文滚动时顶部发丝进度轨紧贴正文视口上沿，标出高辨识度琥珀搜索命中刻度并自动精简标题头（单击可回到顶部）。标题下常驻轻量分类/颜色/标签/关联信息条，底部「归类与关联」折叠栏上方设 1px 淡分隔线并始终保留表头可展开，内含 5 色圆点快速标色。（Agent 推断）
- **窄窗响应**：窄于 1060 DIP 时队列与详情共用内容区，「返回列表」保留当前搜索与选中状态。（Agent 推断）
- **概览工作台**：4 联轻 KPI（含 7 日折线/柱状迷你趋势图 [MiniSparkline.cs](src/Suizhai/Ui/MiniSparkline.cs)）、间隔回顾进度环（[ReviewRingControl.cs](src/Suizhai/Ui/ReviewRingControl.cs)）与主入口闭环、交互热力图（[HeatmapCalendar.cs](src/Suizhai/Ui/HeatmapCalendar.cs)，悬停实时显示当日记录）及按对应统计口径比例呈现的 3px 底部细轨来源/标签分布条。（Agent 推断）
- **素材清单**：独立工作区，左侧清单抽屉 + 右侧可鼠标拖拽排序卡片流（同时支持悬停行内操作与 `Alt+↑`、`Alt+↓` 键盘排序），支持 2 行摘录预览与一键复制为 Markdown。（Agent 推断）
- **辅助窗口与设置页**：快速保存（[QuickCaptureWindow.xaml](src/Suizhai/Ui/QuickCaptureWindow.xaml)，支持 `Ctrl+D` 快速标星、连续收集锁定目标清单与正文左对齐）、划词工具条（[SelectionToolbar.xaml](src/Suizhai/Ui/SelectionToolbar.xaml)）、双栏翻译窗（[TranslationWindow.xaml](src/Suizhai/Ui/TranslationWindow.xaml)）、多选素材选择器（[MaterialPickerWindow.xaml](src/Suizhai/Ui/Library/MaterialPickerWindow.xaml)）、快速搜索（[SearchPopup.xaml](src/Suizhai/Ui/SearchPopup.xaml)，带星标/双语轻筛选与译文预览）、批量整理（[BatchPanel.xaml](src/Suizhai/Ui/Library/BatchPanel.xaml)）、双语回顾卡片（[ReviewSessionView.xaml](src/Suizhai/Ui/Library/ReviewSessionView.xaml)）与设置页（[SettingsWindow.xaml](src/Suizhai/Ui/SettingsWindow.xaml)，含翻译连接测试与底部滚动提示）已全部统一为暖纸松青与纯白浮卡分区语法，单屏仅保留 1 个高饱和主按钮。（Agent 推断）

## 样板

| 界面 | 样板 |
| --- | --- |
| 主窗口与抽屉 | [LibraryWindow.xaml](src/Suizhai/Ui/LibraryWindow.xaml)、[LibrarySidebar.xaml](src/Suizhai/Ui/Library/LibrarySidebar.xaml) |
| 队列与阅读画布 | [ExcerptListPane.xaml](src/Suizhai/Ui/Library/ExcerptListPane.xaml)、[ExcerptDetailView.xaml](src/Suizhai/Ui/Library/ExcerptDetailView.xaml) |
| 概览可视化 | [OverviewPage.xaml](src/Suizhai/Ui/Library/OverviewPage.xaml)、[ReviewRingControl.cs](src/Suizhai/Ui/ReviewRingControl.cs)、[MiniSparkline.cs](src/Suizhai/Ui/MiniSparkline.cs) |
| 素材清单与选择 | [MaterialListsView.xaml](src/Suizhai/Ui/Library/MaterialListsView.xaml)、[MaterialPickerWindow.xaml](src/Suizhai/Ui/Library/MaterialPickerWindow.xaml) |
| 辅助小窗与设置 | [QuickCaptureWindow.xaml](src/Suizhai/Ui/QuickCaptureWindow.xaml)、[SelectionToolbar.xaml](src/Suizhai/Ui/SelectionToolbar.xaml)、[TranslationWindow.xaml](src/Suizhai/Ui/TranslationWindow.xaml)、[SettingsWindow.xaml](src/Suizhai/Ui/SettingsWindow.xaml) |
