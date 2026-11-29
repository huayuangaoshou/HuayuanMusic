# R30 桌面歌词行为对齐

参考提交：[floating-lyrics-wam 553a734](https://github.com/BeteixZ/floating-lyrics-wam/tree/553a73404cad3dc2320d11bc400336cf08e93363)，MIT，Copyright (c) 2026 Izaiah Zhang。移植范围为展示与操作，保留 HuayuanMusic 的播放、歌词来源与合成器。

| 核对项 | 上游源码与行为 | Avalonia 对应 |
| --- | --- | --- |
| 窗口样式 | MainWindow.xaml：无边框、置顶、隐藏任务栏。ApplyAppearanceSettings：Pure 隐去标题与辅助区，按内容重算窗口。 | 原生置顶无边框窗。启用纯净模式时使用透明底、穿透并保留内容测量。原实底偏好单独保存。 |
| 行布局 | MainWindow.ApplyAppearanceSettings：单行只显示当前句；双行显示当前与后句；上下文还显示前句。 | 复用逐字当前句与译文，按模式加入前后文。 |
| 穿透 | WindowInteropService.SetClickThrough 切整窗扩展样式；README 指向托盘开关。PureMode 与 ClickThrough 在上游为独立设置。 | 打开纯净模式时同时开启穿透；可从系统托盘或播放器右键解锁。锁定后隐藏浮动工具条。 |
| 拖动 | MainWindow 中关闭穿透后直接 DragMove，纯净模式拖动时暂缓调整窗口。 | 保留歌词区直接拖动、指针捕获与工作区限位。 |
| Glow | MainWindow.xaml 使用半径 22、零偏移的 DropShadowEffect。ApplyAppearanceSettings 应用颜色与强度。 | 在现有静态绘制与合成位图中应用相同半径，保留细阴影可读性。 |
| 字体和排版 | SettingsWindow 中包含字体、字号、发光颜色、发光强度；ApplyAppearanceSettings 依模式切间距。 | 设置页支持设备字体、字号、行距、当前文字及发光颜色与强度；沿用内置字体回退。 |
| 位置 | WindowPlacementCoordinator保存位置；Pure 单独存锚点。 | 保持原歌词位置字段与保存时机；内容宽度变化保留水平中心与顶部，复用 R29 限位。 |
| DPI | app.manifest 声明 PerMonitorV2；MonitorService 和窗口 DPI 消息按显示器定位。 | 现有 PerMonitorV2 清单，保留屏幕像素和 DIP 换算，缩放变更触发行位图重新布局。 |
