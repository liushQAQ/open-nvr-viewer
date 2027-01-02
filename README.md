# OpenNVR 查看器（OpenNVR Viewer）

一个**开源、免费、默认本地运行**的 Windows NVR 客户端：像 *GDZ NVR Viewer* 一样实时查看多路摄像头（**只看实时画面，不录像、不存盘**）；
1.1 起支持**网段扫描发现 NVR / 摄像头、海康 ISAPI 与大华 CGI 等 NVR（刻录机）协议、只勾选 NVR 内某几个通道、多画面轮询播放**；
1.2 起支持**自定义目录、多套轮询方案、可调同播上限、画面铺满自适应**；1.3.0 起界面去掉录制相关入口（不本机录制、不存盘）；
1.4.0 起支持 **NVR 端录像回放（摄像头回放）**：直接播放刻录机硬盘上的录像，支持海康 ISAPI 录像清单 + 时间轴、宇视 NVR、大华 NVR；
1.4.7 起支持**应用内检测更新 / 启动自动检查 / 自动下载校验 / 一键覆盖安装并重启**。

> 原版 [GDZ Software NVR Viewer](https://gdzsoft.com/nv/) 只做实时预览（不录像、不存储、不能回放），
> 且不是开源软件。本项目按同样的使用习惯重新实现，并开源（MIT）。

![实时预览](docs/live.png)

![扫描网段设备](docs/scan.png)

![轮询播放](docs/polling.png)

---

## 功能对照

| 能力 | GDZ NVR Viewer（原版） | OpenNVR 查看器（本项目） |
| --- | --- | --- |
| ONVIF / 海康 ISAPI / 手动 RTSP | ✅ | ✅（含 ISAPI 自动回退、HTTPS 证书指纹固定） |
| 局域网设备发现（WS-Discovery） | ✅ | ✅ |
| **网段 IP 扫描（CIDR / 区间 / 单 IP / 多段）** | ❌ | ✅ 支持 `192.168.1.0/24`、`192.168.1.1-254`、`192.168.1.10-192.168.1.80`，最多 2048 个地址；扫描结果**复选多选，一键批量添加** |
| **扫描自动识别 NVR / 摄像头** | ❌ | ✅ ONVIF、海康 ISAPI、大华 CGI、RTSP 指纹；填用户名密码可验证登录并读出型号、通道数，自动标注 NVR（刻录机）/ 摄像头 |
| **NVR（刻录机）协议** | 仅 ONVIF | ✅ ONVIF + 海康 ISAPI + **大华 CGI**（`magicBox.cgi` / `ChannelTitle`），自动回退，也能手动指定 |
| **只看 NVR 内某个摄像头** | 部分 | ✅ 添加/编辑设备时**通道复选框多选**（全选 / 全不选，已选 x/y），只保留勾选的通道 |
| **轮询方案（自定义多套）** | ❌ | ✅ 「轮询…」里新建/复制/删除多套方案（如 A 方案、B 方案）：每套方案自定义名称、摄像头（可整台 NVR 或单路勾选）、间隔 5–3600 秒、每屏 1/4/6/9/16 路、轮询画质（自动：1/4 路高清主码流、6/9/16 路子码流；高清：全主码流；省流：全子码流）；选中方案点「开始轮询」按组自动切换，可手动「下一组」/「停止轮询」 |
| **实时预览目录（自定义分组）** | ❌ | ✅ 工具栏「目录」下拉过滤实时预览（拼接与单画面都生效）；「管理目录…」里每个目录可只勾某几台 NVR（整台）或某一路摄像头，也可点「按 NVR 生成」一键每台 NVR 一个目录 |
| **同时播放上限随时调** | ❌ | ✅ 工具栏「同播」1–25 路随时改（默认 9 路），超出上限的窗格保持暂停、点「播」可单路开播 |
| 拼接 / 单画面 / 列数（2–5 列） | ✅ | ✅ |
| 主 / 辅码流切换 | ✅ | ✅ |
| 悬浮窗口置顶、全屏 | ✅ | ✅ |
| 数字缩放（最高 8×） | ✅ | ✅（单画面/全屏可用鼠标滚轮 1×–8× 缩放，双击复位；复用现有数字缩放，不额外拉流） |
| JPEG 抓拍 | ✅ | ✅（实时 + 回放都可抓拍） |
| **NVR 端录像回放（摄像头回放）** | ❌ | ✅ 选摄像头 → 选日期 → 查/点时间轴回放刻录机硬盘上的录像，可暂停/倍速/抓拍/按任意起止时间下载（超过 1 小时建议去 NVR 下载）；回放进度与画面 OSD 时间自动对齐；海康 ISAPI 列出当天录像片段（绿色时间轴），宇视/大华按时间点直接回放；本机不录制 |
| 自动重连、托盘、全局热键 `Ctrl+Alt+K` | ✅ | ✅ |
| 中文 / English 界面 | ✅ | ✅（更多语言欢迎 PR） |
| 密码加密保存（DPAPI） | ✅ | ✅ |
| 开源 | ❌ 闭源免费软件 | ✅ MIT |

> 1.3.0 起界面不再提供**本机录制**、自动录制、导出与 FFmpeg 相关设置（抓拍保留）；**1.4.0 起的「录像回放」是 NVR 端回放**——
> 播放的是 NVR/摄像头自己硬盘里的录像（RTSP 回放通道），本机不录制、不存录像文件（回放页的「下载」是按所选时段另存一份）。
> 核心库里仍保留 `Recording/` 本机录制引擎源码供二次开发，但界面已无任何本机录制入口。

## 快速开始（普通用户）

1. 下载发布包 `OpenNvrViewer-1.4.18-win-x64.zip`，解压到任意目录（不要直接在压缩包里双击运行）。
2. 双击 `OpenNvrViewer.exe`。发布包**已自带 .NET 8 运行时与 LibVLC**，无需另装。
3. 进入 **设备管理**：
   - **扫描网段设备…**（推荐）：填 IP 范围（如 `192.168.1.0/24` 或 `192.168.1.1-254`，可多个用逗号/空格分隔），
     点「开始扫描」自动找出网段内的 NVR 与摄像头；填用户名/密码可进一步验证登录、识别型号与通道数。
     结果列表勾选多台后点「添加所选（N）」批量添加；已存在的设备会直接补全，不会重复。默认网段自动取物理网卡（跳过 Clash Meta/Tailscale 等虚拟网卡）；只认真正有 HTTP/RTSP 应答的设备，代理 TUN 造成的假开放端口不会误报。
   - **添加设备**：也可手动指定连接方式——
     - **ONVIF**（默认）：填 IP、HTTP 端口（默认 80）、用户名、密码，点「测试并获取摄像头」。
     - **海康 ISAPI**：同上，端口默认 80，可自动枚举通道（`/ISAPI/ContentMgmt/InputProxy/channels`）。
     - **大华 NVR（CGI）**：大华刻录机/DVR/NVR，自动列出各通道名称（`ChannelTitle`），RTSP 走 `/cam/realmonitor?channel=N&subtype=0|1`。
     - **手动 RTSP**：任意支持 RTSP 的摄像头/NVR，直接填主码流地址（可再填辅码流）。
   - 无论哪种方式，探测出的摄像头/通道都以**复选框列表**呈现，可只勾选你关心的通道（支持全选/全不选），保存后设备下只保留选中的摄像头；
     编辑已有设备时同样可以重新勾选。
4. 回到 **实时预览**，摄像头会自动上线；每个画面头部默认按钮为
   `播/停` ｜ `主/辅` 切换码流 ｜ `抓` 抓拍 ｜ `全` 全屏 ｜ `⋯` 更多（悬浮小窗 / 从拼接隐藏或恢复 / 重新连接 / 收藏并置顶）。
   在画面头部或实时画面上按住鼠标左键不动约 0.6 秒后再移动即可调整拼接顺序（按住达到时间后显示跟随鼠标的轻量摄像头悬浮卡片）；仅仅划过或快速点击不会触发拖动，光标全程保持普通箭头，不显示十字/四向箭头。每个目录会分别记住自己的列数、每页路数、拼接/单画面模式、页码和选中的摄像头，重启后仍按上次布局恢复。
   - **单画面 / 全屏**：单画面工具行可按摄像头名或 NVR 名搜索筛选；画面支持鼠标滚轮 1×–8× 缩放（复用数字缩放，不额外拉流，标题栏显示倍率），双击切换全屏或复位缩放。点「全」或双击进入全屏时，只保留当前这一路并自动切到主码流（最高画质）；退出全屏后本次会话自动停掉主码流切回辅码流，恢复原来的拼接/单画面布局。
   - **大屏值守**：工具栏「大屏值守」隐藏侧栏、顶栏、状态栏和工具栏并最大化，不新增连接与码流；按 `Esc` 或点右上角「退出大屏」恢复。
   - **单画面自动切主码流**：设置页可选开关（只影响「视图=单画面」，默认关闭）；打开后单画面视图把当前这一路切到主码流，回到拼接自动切回辅码流（会增加单画面这一路的带宽）。全屏不受该开关限制，始终使用主码流。
   - **窗口按钮**：右上角依次为「窗口置顶」「托盘」「─ 最小化」「□ 最大化 / ❐ 还原」「✕ 关闭」；窗口启动时自动收进屏幕工作区（高 DPI 屏幕也不会把标题栏或按钮挤出屏幕），拖动任意一条边即可拉伸窗口。
   - **目录（分组过滤）**：工具栏「目录」下拉只显示所选目录内的摄像头；点「管理目录…」新建目录，每个目录可整台勾选某几台 NVR，也可只勾 NVR 内某几路摄像头，还可一键「按 NVR 生成」每台 NVR 一个目录；实时预览的单画面下拉也随目录过滤。
   - **轮询方案**：点工具栏「轮询…」打开方案管理：可新建 / 复制 / 删除多套方案（如 A 方案、B 方案），每套方案自定义名称、参与轮询的摄像头（同样是整台 NVR + 单路复选）、间隔（5–3600 秒）与每屏路数（1/4/6/9/16）；轮询画质（默认「自动」每屏 1/4 路用高清主码流、6/9/16 路用子码流；「高清」全部主码流带宽约 1.5 MB/s；「省流」全部子码流约 0.2 MB/s）；选中方案点「开始轮询」，画面顶部出现轮询状态条（方案名 / 第几组 / 共几组 / 间隔 / 当前组名称），可点「下一组」手动翻组或「停止轮询」回到普通拼接；所有方案与上次所用方案都会记住。
   - **同播上限**：工具栏「同播」下拉可随时调 1–25 路（默认 9 路），超出的窗格显示「已暂停：同时播放上限 N 路」，点该格「播」仍可单独开播；设置页的「同时预览上限」与之同步。
   - 工具栏右侧为「已隐藏 N」（有隐藏时出现）、「大屏值守」、「全部重连」，与左侧筛选控件分列排布（窄窗口时左侧自动折行，不再重叠）。

### 录像回放（NVR 端回放）

左侧导航「**录像回放**」：

1. 左列选 **摄像头**（`设备名 · 摄像头名`，覆盖全部已添加的摄像头）、选 **日期**（◀ / ▶ / 今天），点「查询录像」。
2. **海康 ISAPI（NVR 或海康摄像头）**：自动列出当天录像清单（左侧「录像片段」，时间轴绿色块为有录像时段）。点任一片段，或点时间轴任意位置开始回放；点到没录像的时间会跳到最近一段并提示。
3. **宇视 NVR / 大华 NVR**：NVR 不提供录像清单，点时间轴或「播放」按所选时间直接回放，每次请求 10 分钟，到点自动续播到最新录像。
4. 播放控制：`播放 / 暂停 / 继续`、`停止`、`抓拍`（存到抓拍目录，文件名带 `_PB_`）、`下载`（可选起止年月日时分秒，默认取当前画面时间）、倍速 `0.5× / 1× / 1.5× / 2× / 4× / 8×`；右侧显示回放位置。
   - **回放位置与画面 OSD 时间一致**：起播后从实际回放帧读取画面上的摄像头时间水印（本机离线 OCR），自动校准「回放位置」与时间轴游标；暂停保留冻结画面与对应时间，继续后重新校准；画面无可读时间水印时退回首帧时钟。
   - **下载**：海康走 NVR 原生 ISAPI 下载，宇视/大华走 RTSP 回放转存；下载超过 1 小时会提示建议直接去 NVR 本地下载/导出。
   - **录像日历**：打开回放页 / 切换摄像头或月份时预先查询本月有录像的日期并高亮，无录像日期变暗，无需先点播放。
5. 回放地址由本机按厂商 RTSP 回放格式直连 NVR（海康 `/Streaming/tracks/<通道*100+1>/?starttime=…Z&endtime=…Z`、宇视 `/c<通道>/b<开始Unix>/e<结束Unix>/replay/`、大华 `/cam/playback?channel=…&starttime=…`），强制 TCP，只走子码流时自动回退查询子码流录像。
6. 不支持的手动 RTSP / 普通 ONVIF 摄像头会提示「该摄像头不支持回放」。切到回放页时实时预览的流会自动停止，省带宽。

### 抓拍存到哪里？

抓拍默认存到 `%USERPROFILE%\Pictures\OpenNvrViewer\Snapshots\`，可在「设置 → 抓拍保存目录」修改。
实时预览与回放**都不需要** FFmpeg。

### 其他

- 全局热键 `Ctrl + Alt + K`：无论窗口在托盘还是被挡住，都能把它带到前台。
- 关闭窗口默认**最小化到托盘**（可在设置里关掉）；托盘图标右键 → 显示 / 退出。
- 开机自动启动（可选）：写入当前用户注册表 `HKCU\...\Run`，不装服务、不需要管理员权限。
- 命令行参数：
  - `--data-dir <目录>`：把 `config.json` 存到指定目录（绿色便携用法）。
  - `--minimized`：启动后直接收进托盘（开机自启用）。
- **软件更新**：设置页「软件更新」有「检测更新」按钮、当前版本、启动自动检查与自动下载开关；启动时若发现新版本会弹窗显示更新内容，点「立即更新并重启」后自动下载、校验 SHA-256、覆盖安装并重启，配置保留，无需手动下载解压覆盖。更新源为公开 GitHub `version.json`（jsDelivr + raw 双地址取最高版本）。

## 隐私与安全

- **默认本地运行、无遥测**：程序只访问你添加的摄像头/NVR（ONVIF、ISAPI、大华 CGI、RTSP）和本机磁盘；没有遥测、没有统计、没有账号、没有云端。
- **软件更新（可选，默认开启）**：启动或点击「检测更新」时只访问公开的 GitHub `version.json` 与发布包，校验 SHA-256；不上传任何设备、配置或使用数据；可在设置里关闭自动检查或自动下载。
- **网段扫描**：只向你在扫描框里填写的 IP 范围发送 TCP 端口探测与标准 ONVIF/ISAPI/大华/RTSP 探测请求，
  不扫描其他网段；扫描时填写的用户名/密码仅用于当次探测，不落盘。
- **密码**：用 Windows DPAPI（CurrentUser）加密后才写入 `config.json`，配置文件里不存明文。
- **HTTPS 证书**：首次连接时记录服务器证书的 SHA-256 指纹（TOFU），之后指纹变化会拒绝连接，防止中间人。
- 详细说明见 [PRIVACY.md](PRIVACY.md) 与 [SECURITY.md](SECURITY.md)。

## 从源码构建

环境：Windows 10/11 x64，[.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)。

```powershell
# 1. 编译
dotnet build OpenNvrViewer.sln -c Release

# 2. 运行（需系统已装 .NET 8 桌面运行时，或设置 DOTNET_ROOT）
src\OpenNvrViewer.App\bin\Release\net8.0-windows\OpenNvrViewer.exe

# 3. 自测（21 组单元/协议模拟测试）
dotnet run --project src\OpenNvrViewer.Tests -c Release

# 4. 自测（含真实 RTSP 联调，共 22 组全通过：需要 mediamtx 与 ffmpeg 在 PATH 或显式指定）
dotnet run --project src\OpenNvrViewer.Tests -c Release -- --integration --mediamtx <path\to\mediamtx.exe>

# 5. 打自包含发布包 + SHA256SUMS（产物在 dist\）
powershell -ExecutionPolicy Bypass -File tools\build-release.ps1 -Version 1.4.18
```

### 自测覆盖内容

| 测试 | 说明 |
| --- | --- |
| `RtspUrl` | RTSP 地址拼接/剥离/拆分凭据、特殊字符转义 |
| `CredentialProtector` | DPAPI 加解密往返、异常输入兜底 |
| `OnvifXml` | ONVIF 设备信息 / Profiles / StreamUri / Capabilities / Fault 解析 |
| `WsDiscoveryXml` | WS-Discovery Probe 构造、ProbeMatches 解析、名称提取 |
| `SettingsMerge` | 重新探测设备时保留摄像头 ID/名称/开关/录像目录；配置读写与字段钳位 |
| `CatalogAndRetention` | 录像文件名解析、排序、按时长/容量清理、写入中文件保护 |
| `MockOnvifAndIsapi` | 本地假 ONVIF/ISAPI 服务：WS-Security 摘要、主辅流分组、ISAPI 枚举、ONVIF 失败自动回退 ISAPI、手动 RTSP；网段扫描器对 ONVIF 指纹的匿名/带凭据/关闭端口识别 |
| `FakeOpen` | 只接受 TCP 却不回任何 HTTP/RTSP 的假「开放端口」（Clash TUN 等代理网卡会本地接受任意连接）不会误报为设备，且快速放弃；虚拟网卡/假 IP 段不参与默认网段建议 |
| `DiscoveryRange` | 扫描范围解析：CIDR、`a.b.c.d-x`、完整区间、单 IP、逗号/分号/空格多段；非法输入报错；上限 2048 地址；本机网卡 CIDR 建议 |
| `InferKind` | 按厂商/型号/设备类型/通道数判断 NVR 还是摄像头（含海康 `DS-76xx`、`iDS-86xx` 等前缀） |
| `DahuaParsing` | 大华 CGI 应答解析：`getDeviceType` 键值表、`ChannelTitle` 通道名表（含 URL 转义）、RTSP 地址模板 |
| `PollingPlanner` | 轮询分页：按期数/每屏路数切组、1/4/6/9/16 路对应网格、非法每屏路数回退 |
| `PollingQuality` | 轮询画质策略：自动（1/4 路主码流，6/9/16 路子码流）、高清（全主码流）、省流（全子码流），非法值收敛为自动 |
| `GroupsAndPlans` | 目录（整台 NVR + 单路）解析、轮询多方案持久化与校验、旧 PollCameraIds 迁移、同播上限默认 9 与越界收敛 |
| `PlaybackUrls` | 回放协议识别与通道号（海康/宇视/大华/不支持）、海康 UTC 回放地址与主辅轨、宇视 Unix 秒回放地址、大华本地时间回放地址、ISAPI 录像检索请求 XML 与结果解析/合并/MORE/NO MATCHES |
| `UpdateManifest` | 更新清单解析、SHA-256 必填与 HTTPS 限制、版本号数值比较、v 前缀兼容、本地回环 HTTP 白名单 |
| `UpdateDownloadExtract` | 模拟 HTTP 下载并校验 SHA-256、错误哈希拒绝且不残留文件、zip 解压与路径穿越拦截 |
| `MockDahua` | 本地假大华 NVR（3 通道）：直连 CGI 列通道、ONVIF→ISAPI→大华自动回退、扫描器匿名/带凭据识别 NVR 与通道数 |
| `Integration`（可选） | 用 mediamtx + ffmpeg 推真实 RTSP 流：分段录像 → 目录扫描 → ffprobe 时长 → 剪辑导出 MP4 → 整段复制 → 过期清理 |

> 本项目在 Windows 10 x64 上实际跑通了以上全部 **19 组测试**（18 组单元/协议模拟 + 1 组真实 RTSP 联调），并用真实窗口
> 验证了实时预览、网段扫描批量添加、NVR 通道勾选（只看某一个通道）、目录过滤、轮询自动切组与手动下一组/停止、
> 窗口按钮（最小化/最大化/还原）与拉伸铺满、页面切换、设置保存、NVR 端录像回放（海康录像清单 + 时间轴、宇视时间轴点播、暂停/倍速/抓拍）、正常退出。

### 项目结构

```
open-nvr-viewer/
├─ src/
│  ├─ OpenNvrViewer.Core/          # 与界面无关的核心库（net8.0）
│  │  ├─ Models.cs                 # 配置模型（设置 / 设备 / 摄像头）
│  │  ├─ SettingsStore.cs          # config.json 原子读写、摄像头合并
│  │  ├─ UpdateChecker.cs          # 更新清单解析、版本比较、下载与 SHA-256 校验、解压
│  │  ├─ CredentialProtector.cs    # DPAPI 密码保护
│  │  ├─ RtspUrl.cs                # RTSP 凭据编码
│  │  ├─ DeviceConnector.cs        # ONVIF / 海康 ISAPI / 大华 CGI / 手动模式探测与回退、设备类型判断
│  │  ├─ SubnetScanner.cs          # 网段范围解析、并发端口探测、ONVIF/ISAPI/大华/RTSP 指纹
│  │  ├─ PollingPlanner.cs         # 轮询分页与网格规划
│  │  ├─ PollingQuality.cs         # 轮询画质（主/子码流）策略
│  │  ├─ Onvif/                    # 手写 ONVIF SOAP 客户端 + WS-Discovery
│  │  ├─ Isapi/                    # 海康 ISAPI 客户端（设备/通道/录像检索 HikRecordSearch）
│  │  ├─ Playback/                 # NVR 端回放：协议识别、通道号、海康/宇视/大华回放 RTSP 地址
│  │  ├─ Dahua/                    # 大华 CGI 客户端（magicBox / ChannelTitle）
│  │  ├─ Recording/                # 本机录制引擎源码（核心库保留，界面不使用）
│  │  └─ Util/                     # ffmpeg 定位、ffprobe、进程工具
│  ├─ OpenNvrViewer.App/           # WPF 桌面端（net8.0-windows）
│  │  ├─ MainWindow.cs             # 侧边导航、托盘、热键、窗口按钮（最小化/最大化/还原/关闭）与屏幕内定位
│  │  ├─ Views/                    # LivePage / PlaybackPage（NVR 端录像回放）/ DevicesPage / SettingsPage 及 ScanDialog、GroupsDialog、PollingDialog、UpdateDialog 等对话框
│  │  ├─ Services/LiveSession.cs   # 单路实时会话（重连、主辅流、抓拍、缩放）
│  │  ├─ Services/AppUpdater.cs    # 更新状态机（检查 / 自动下载 / 安装）
│  │  ├─ Services/UpdateInstaller.cs # 更新包暂存与 PowerShell 覆盖安装助手
│  │  ├─ VlcEngine.cs              # LibVLC 初始化（实时 / 回放媒体）
│  │  ├─ Strings.cs                # 中/英文字符串表
│  │  └─ Theme.xaml / Ui.cs        # 暗色主题
│  └─ OpenNvrViewer.Tests/         # 控制台测试程序（含模拟 ONVIF / ISAPI / 大华服务）
├─ tools/build-release.ps1         # 发布打包脚本
├─ docs/                           # 截图
├─ LICENSE  README.md  README.en.md  CHANGELOG.md  PRIVACY.md  SECURITY.md  THIRD-PARTY-NOTICES.md
```

### 技术栈

- .NET 8 + WPF（界面全代码构建，无 XAML 页面）
- [LibVLCSharp.WPF](https://github.com/videolan/libvlcsharp) + LibVLC 3（实时预览、抓拍）
- 手写 ONVIF（SOAP 1.2 + WS-Security PasswordDigest）与 WS-Discovery（UDP 组播）
- 海康 ISAPI（HTTP Digest，`ISAPI/System/deviceInfo`、`ISAPI/ContentMgmt/InputProxy/channels`、`ISAPI/Streaming/channels`）
- 大华 CGI（`magicBox.cgi` 设备信息、`configManager.cgi?action=getConfig&name=ChannelTitle` 通道列表，HTTP Digest 认证）
- TCP 并发端口探测与协议指纹（ONVIF / 海康 ISAPI / 大华 CGI / RTSP OPTIONS）

## 已知限制

- 仅支持 **Windows 10/11 x64**（WPF + LibVLC + DPAPI）。
- 只做 **实时预览 / 抓拍 / 轮询 / NVR 端回放**：界面无**本机录制**（回放的是 NVR 硬盘上的录像，不回放到本机磁盘）；没有云台控制、没有移动端 App、没有多机集中管理。
- 回放依赖 NVR 的 RTSP 回放协议：支持海康 ISAPI、宇视 NVR、大华 NVR；手动 RTSP 与普通 ONVIF 摄像头不支持回放。
- 录像清单（时间轴绿色片段）只有海康 ISAPI 提供；宇视/大华 NVR 不返回录像清单，按时间点播（每段 10 分钟），该时段没录像会在约 9 秒后提示。
- 回放进度由画面 OSD 时间校准（部分 NVR 的 RTSP 回放不回报时长/位置）；画面没有可读 OSD 时退回本机首帧时钟推算；拖动/暂停/倍速通过重开或冻结回放流实现；只放画面，不带声音。
- 单画面/全屏支持鼠标滚轮缩放（1×–8×）与双击复位；暂未实现拖动平移、1 大+N 小画中画与副屏第二窗口。
- 只支持 RTSP 拉流；ONVIF 走 Profile S 媒体服务（不支持 Profile T 回放的网络拉取）。
- 大华协议走官方 CGI 接口，设备需开启 CGI/HTTP 访问；型号过老或关闭 CGI 的大华设备请改用 ONVIF 或手动 RTSP。
- 网段扫描一次最多 2048 个地址；识别「NVR/摄像头、型号、通道数」需要正确凭据，无凭据时只能按端口和协议指纹粗略判断。
- 轮询是**按组切换整屏**（不是画中画），当前屏结束才切到下一组，不会为未显示的摄像头保持拉流。
- 语言目前为简体中文 / English 两种。

## 第三方组件与许可证

| 组件 | 许可证 | 说明 |
| --- | --- | --- |
| 本项目源码 | MIT | 见 [LICENSE](LICENSE) |
| .NET 8 / WPF | MIT | 发布包自包含运行时 |
| [LibVLCSharp](https://github.com/videolan/libvlcsharp) | LGPL-2.1 | 视频播放绑定 |
| [LibVLC](https://www.videolan.org/vlc/libvlc.html)（VideoLAN.LibVLC.Windows） | LGPL-2.1+ | 随发布包分发 |
| FFmpeg | 依构建而定（LGPL/GPL） | 界面不使用；核心库录制引擎源码可选用，**不随包分发** |

完整第三方组件声明见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。

## 许可

[MIT](LICENSE) © 2026 liushQAQ · <https://github.com/liushQAQ>
