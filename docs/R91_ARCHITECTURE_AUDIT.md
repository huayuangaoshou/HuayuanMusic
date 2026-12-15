# R91 播放器扩展性审计

审计对象为 R90 的 2246a72。下文路径相对于 app-m223。此次只增加离线诊断和文档，不修改运行时。

## 结论

保留统一播放核心，优先修复登录实例变化时的队列登记问题。后续按操作抽取复用逻辑。现有代码不支持把所有平台无差别地接入同一个整表播放或歌单读取方法。也没有证据要求重写 QQ 模块。

## 一、已复现的队列保存风险

QQ 和网易云都能在同一保存范围内复用曲目。若原登记仍被队列持有，保存范围从 A 变为 B 后再次登记同一歌曲，会返回旧 ID，对应引用仍属于 A。新范围的保存检查会排除这个引用。作为对照，在 B 下首次登记的另一首歌曲通过检查。

| 合成用例 | QQ | 网易云 |
|---|---|---|
| A 内同曲复用 | 是 | 是 |
| B 下同曲仍复用 A 的 ID | 是 | 是 |
| 复用的引用满足 B 的保存条件 | 否 | 否 |
| B 下新曲满足 B 的保存条件 | 是 | 是 |

证据链如下。

1. src/DesktopQueueSnapshot.cs 第 34–59 行根据加密后的保存登录数据计算范围。范围标识一次保存实例，同一用户再次保存也可能产生新值。访客有独立规则。
2. src/QqDesktopBridge.cs 第 70–84、142–170 行和 src/NeteaseDesktopBridge.cs 第 56–72、106–149 行在保存登录时更新范围，登记时只按歌曲键查重。QQ 在命中时直接返回，网易云只在新 ID 分支创建引用。
3. src/DesktopQueueMemory.cs 第 230–250 行在生成快照时要求引用匹配且有效，过滤空结果。第 60–66 行在恢复时再次检查。src/KugouCoreBridge.cs 第 37–52 行会保留仍在队列或当前播放的句柄。
4. tools/R91Audit 使用 R90 的实际登记方法、Valid 和 Matches。仅在内存中更换合成范围，未实测登录、注销、写盘、重启或真实播放。未证明发生跨账号读取，也不能解释云端红心失败。该条件只对仍持有旧登记的情况成立。

**建议下一批先修这一项。** 将平台、曲目标识及保存范围共同用于判断登记是否可复用。只对当前会话明确重新选中的歌曲建立新登记，避免直接改写旧引用的范围。旧条目继续遵守原有失效规则，清理时保留其他来源。检查 src/DesktopQueue.cs 第 12–34 行按歌曲键复用整表的捷径，避免它跳过范围检查。旧队列项与新队列项应保留独立 QueueEntryId。不可放宽 Matches、Valid 和权益检查。

验收应覆盖同会话重复入队、重新登录同一账号、换账号、退出到访客、停用再启用、旧曲仍在播放、混排中仅一个平台失效、快照写入后重新载入及句柄回收。访客可恢复策略须保持兼容。用真实快照序列化做回归，不能只更改诊断输出。

## 二、已确认的结构差异

| 功能 | 代码依据 | 扩展建议 |
|---|---|---|
| 播放 | src/Program.cs 190 创建适配器。core/src/Apps/KugouAvaloniaPlayer/Services/PlaybackCoordinator.cs 29、71–74、156–162 通过统一播放器和 ProviderStreamRegistry 打开音源 | 继续让核心处理播放、停止和设备释放。新平台只负责自身音源授权和提供流 |
| 歌单 | Contracts/ProviderContracts.cs 32–45 定义读取契约。Qq/QqProvider.cs 35、270–274 只声明媒体解析，通用读取明确拒绝。Netease/NeteaseProvider.cs 327–337 的通用读取逐歌单获取曲目。Kugou/KugouProvider.cs 29–33、147 实现读取 | 保留按需加载。QQ 的 WorkspaceQqCatalog.cs 212 传 offset，网易云 WorkspaceNetease.cs 164 使用批次回调。不要把通用读取当作等价替换，也不要仅改能力标志 |
| 单曲和整表 | src/R2UI/CorePresentation.cs 328–334、378–380、393–426 处理不同来源。src/DesktopQueue.cs 26–35 遇到未登记在线项时只调用 M223AdmitAsync，src/M223Playback.cs 52–56 只转入酷狗 | 当前 QQ、网易云列表点歌走单曲分支，Workspaces.cs 308–315 使用酷狗快照。此处是未来扩展风险，未确认当前按钮发生误调用。增加整表功能前先让单曲、插播和整表共享按来源分派的登记入口 |
| 收藏 | src/R2UI/CorePresentation.cs 198–215、476–495，FavoriteSync.cs 21–118，WorkspaceQqFavorites.cs 173 起，WorkspaceNeteaseFavorites.cs 84 起 | 已具备共享状态同步机制。保留各平台独立的写入资格、结果确认和拒绝处理。云端成功需要单独的权威回读证据 |
| 停用和清理 | src/NeteaseDesktopBridge.cs 185–211 实现跨平台移除，src/KugouCoreBridge.cs 37 起处理多个平台的清理，src/QqDesktopBridge.cs 118–139 执行停用与退出 | 这些方法同属一个 partial 类型。先将共用方法移动到中立文件并补充按平台清理的测试，避免新增生命周期管理器 |
| 本地曲库 | src/R2UI/LocalFolders.cs 76–95，src/R2UI/LocalFolderMaintenance.cs 5–34，core/src/Apps/KugouAvaloniaPlayer/Services/LocalFileRelocation.cs 70 起 | 保留本地文件身份、歌单成员和队列条目的区别。平台停用不能触发本地库删除 |

## 三、复验

使用 Windows 和 .NET 10，以下命令在仓库根目录执行。Runtime 指向可信 R90 候选，探针通过反射调用私有实现，后续代码改名需同步调整。只运行测试程序，不启动播放器。

~~~powershell
$runtime = (Resolve-Path .p1-work/m223-desktop-r90-library/output/app).Path
$dotnet = 'D:/AI/Tools/dotnet10/dotnet.exe'
$out = Join-Path $env:TEMP ("r91-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory $out | Out-Null
& $dotnet build app-m223/tools/R91Audit/R91Audit.csproj -c Release "-p:Candidate=$runtime" "-p:RestoreSources=$out" "-p:ArtifactsPath=$out/artifacts" -p:RestorePackagesWithLockFile=false -p:NuGetAudit=false -o "$out/check"
if ($LASTEXITCODE) { throw "Build failed" }
& $dotnet "$out/check/R91Audit.dll" $runtime
~~~

R90 实测输出如下。退出码 0 只代表诊断完成，eligibleUnderNewScope=False 代表复现风险。

~~~text
Qq sameReuse=True changedReuse=True eligibleUnderNewScope=False freshMatches=True
Netease sameReuse=True changedReuse=True eligibleUnderNewScope=False freshMatches=True
remainingHandles=0
~~~

独立复跑 R90 队列 65/65、曲库重扫 40/40。旧测试未覆盖本次发现的跨范围重新登记场景。未登录真实平台，未执行云端写入，未改变启动入口。
