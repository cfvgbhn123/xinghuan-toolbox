# 星环工具箱 · ORBIT

Windows 桌面托盘助手：统一网络监控、事项提醒、局域网键鼠控制、音乐、看图、压缩解压和家电控制。关闭主窗口后后台模块继续运行；要完全停止，请使用托盘“退出助手”。

当前工程版本为 **1.5.2**，以 `Toolbox/Toolbox.csproj` 为准。技术栈为 C# / WinForms / .NET 10，面向 Windows 10/11 x64。仓库提供当前源码与构建资源，安装包需要自行生成。

许可证：[MIT](LICENSE)（第三方组件按各自许可证分发，详见文末）。

## 阅读导航

- [快速跑起来](#快速跑起来)
- [项目结构](#项目结构)
- [主界面与托盘](#主界面与托盘)
- [功能使用说明](#功能使用说明)
- [数据与备份](#数据与备份)
- [构建发布与安装包](#构建发布与安装包)
- [测试与命令行](#测试与命令行)
- [常见问题](#常见问题)
- [许可证](#许可证)

## 快速跑起来

### 环境要求

| 依赖 | 用途 |
| --- | --- |
| Windows 10/11 x64 | 窗口、托盘、ETW、WASAPI 和键鼠控制 |
| .NET 10 SDK | 还原、编译、运行和发布源码；只有运行时不能编译 |
| 可访问 NuGet 的网络 | 首次还原 TraceEvent / WebView2 依赖 |
| Microsoft Edge WebView2 Runtime | 平台账号网页登录窗口需要，普通主界面仍是 WinForms |
| Inno Setup 编译器 | 仅制作安装包需要 |

普通权限可使用网卡流量、提醒和多数工具。进程归因、QoS 上传限速、管理员迁移任务及可选锁屏输入服务需要相应管理员授权。

### 克隆、编译、启动

以下命令使用 **Windows 命令提示符（cmd）**，以仓库根目录为基准。

~~~cmd
git clone https://github.com/cfvgbhn123/xinghuan-toolbox.git
cd xinghuan-toolbox
dotnet restore Toolbox\Toolbox.csproj
dotnet build Toolbox\Toolbox.csproj -c Release
dotnet Toolbox\bin\Release\net10.0-windows\OrbitToolbox.dll
~~~

也可运行输出目录中的 `OrbitToolbox.exe`。开发构建依赖本机 .NET 10 Windows Desktop 环境；自包含发布版附带运行环境。

**保留完整仓库布局，不要只复制 Toolbox 文件夹。** 主工程还引用父目录的网络监控代码、`DailyMemo/`、`app.manifest` 和 `build/csc-wrapper.cmd`。无需创建解决方案文件，直接构建 `Toolbox.csproj` 即可。

首次启动建议：

1. 在“全部工具”浏览模块，在“事项提醒”创建一条事项。
2. 打开“流量哨兵”，选择网卡查看实时上下行；需要进程榜时再启用管理员进程归因。
3. 按需进入音乐、图片、压缩页面；KVM 和家电先完成设备配置。
4. 在“助手设置”调整登录启动和网速悬浮球。
5. 关闭面板后查看托盘；要停止所有后台模块时选“退出整个助手”。

## 项目结构

~~~text
xinghuan-toolbox/
├─ README.md                      仓库总说明
├─ app.manifest                   Windows 进程清单
├─ build/csc-wrapper.cmd           通过 dotnet host 调用编译器
├─ Dashboard.cs / Models.cs       网络界面及模型
├─ Monitor.cs / FlowAnalysis.cs   流量采集和连接分析
├─ Theme.cs / SettingsDialog.cs   共享界面及网络设置
├─ UploadLimiter.cs / SelfTests.cs QoS 限速及网络检查
├─ DailyMemo/                     事项模型、编辑器、提醒窗口和检查
└─ Toolbox/
   ├─ Toolbox.csproj              主工程、版本和包依赖
   ├─ Entry.cs                    参数、单实例、启动入口
   ├─ Shell.cs / Catalog.cs       控制台、托盘、分类和常用工具
   ├─ MemoModule.cs               事项模块接入
   ├─ Music*.cs / AudioEngine.cs  搜索、账号、播放、缓存和歌单
   ├─ DesktopLyrics.cs            桌面歌词
   ├─ Photo*.cs                   看图、整理、比较和编辑
   ├─ Archive*.cs                 压缩解压和系统入口
   ├─ Kvm*.cs                     配对、传输、键鼠和后台服务
   ├─ KeepAwake.cs                防自动熄屏和待机
   ├─ Home*.cs / Miio*.cs         家电、HA 和局域网接入
   ├─ MiTv*.cs / XiaomiCloud*.cs  电视与小米账号接入
   ├─ assets/                     图标和悬浮球图片
   ├─ tests/archive-fixtures/     格式测试样例
   ├─ tools/7zip/                 引擎、许可证及对应源码
   ├─ BluetoothLab/               独立蓝牙实验工程
   ├─ research/API-调查报告.md     音乐来源调查
   ├─ HomeSetup.md                家电操作细节
   ├─ KvmSetup.md / KvmProtocol.md KVM 操作和协议
   ├─ installer/                  Inno Setup 脚本和说明
   ├─ build.cmd                   编译、指定检查、自包含发布
   └─ build-installer.cmd         打包现有发布目录
~~~

`bin/`、`obj/`、`release/` 为本地生成目录。共享网络和备忘录文件直接参与主工程编译，无需先启动旧版两个程序。

## 主界面与托盘

| 位置 / 操作 | 行为 |
| --- | --- |
| 总览、全部工具、分类 | 浏览模块并进入功能页面 |
| 六个常用位置 | 点击空位添加；右键已有卡片更换或移除 |
| 关闭、最小化、隐藏到托盘 | 保留采样、提醒、启用的 KVM 等后台服务 |
| 托盘双击 / 右键 | 打开控制台，或直达功能、记录和设置 |
| 网速悬浮球 | 显示上下行，可拖动，双击回到面板；设置页可重新开启 |
| 助手设置 → 退出整个助手 | 停止后台模块并退出进程 |

音乐、图片、压缩和家电界面按需创建，但收藏缓存队列可在后台运行。切换页面不会停止音乐或压缩任务。

“聊天通讯”“影音播放器”是**外接 EXE 接入位置**，不是已实现的内置聊天 / 视频播放模块。首次选 EXE 只保存路径，再点击才启动；外接程序的生命周期由自身管理。

## 功能使用说明

### 1. 流量哨兵

入口：**系统与网络 → 流量哨兵**。

1. 选择网卡，查看上下行速率、累计用量和采样曲线。
2. 点击“启用进程归因（管理员）”并确认 Windows 提示，查看实时进程榜和应用累计榜。
3. 按上传 / 下载排序，搜索进程名、PID 或路径。双击进程进入连接 / VPN 分析，查看本次收集的地址、端口和流量。
4. 在预警设置中调整阈值、持续时间、冷却与通知，在流量预警记录中查询历史。
5. 选中程序点击“上传限速”，输入正整数 KB/s 并应用；在规则列表主动取消限速。规则按完整 EXE 路径匹配，同路径多实例一起受限；不限制下载。
6. 使用 CSV 导出保存进程、排名或预警记录。

网卡总量和 ETW 进程量统计口径不同。进程统计排除回环但包含局域网，代理 / VPN 可能改变归属或产生重复观察，不能直接相加。QoS 规则会持久保存，退出程序后仍可能生效；实际节流受系统策略、既有连接和代理路径影响。

### 2. 事项提醒

入口：**效率与提醒 → 事项提醒**。

- 点击“＋ 新增事项”，填写标题和备注，按需启用定时并选择时间。
- 到点后可标记今天完成或延后处理。当天完成后停止重复提醒，次日重新进入每日周期。
- 在列表编辑、启停或删除事项；非定时事项作为清单保留。
- 在“提醒设置”调整重复间隔、声音和弹窗。
- “导出备份”保存 JSON。恢复时先退出程序、备份现有文件，再将导出文件还原为数据目录的 `memo.json`。

首次启动提供 13 项通用示例，涵盖待办整理、日历安排、工作文件、起身活动、喝水、资料备份、阅读学习和每日复盘，可自行编辑或删除。默认定时示例在 09:30 和 10:00 提醒。模板更新保留已保存的自定义事项与完成记录。工具箱退出、电脑关机或休眠期间不会持续提醒。

### 3. 星环音乐

入口：**音乐与音频 → 星环音乐**。

| 要做什么 | 操作 |
| --- | --- |
| 搜索歌曲 | 选择全部或单个平台，输入歌名 / 歌手，点“搜索” |
| 播放 | 双击结果，先检查当前播放权限 |
| 本地歌曲 | 点“导入本地音乐”，选择音频文件 |
| 汽水歌曲 | 点“导入汽水链接”，粘贴官方歌曲分享链接 |
| 收藏 | 点行内收藏，或收藏当前播放歌曲 |
| 管理歌单 | “＋ 新建歌单”，再“加入歌单”；可改名、删除、移出歌曲 |
| 回到之前列表 | 切换搜索结果、我的收藏、最近播放、导入歌曲 |
| 调整播放 | 上一首、下一首、暂停、定位、音量和三种循环模式 |
| 桌面歌词 | 打开歌词区开关，拖动面板，双击唤起音乐页 |
| 平台登录 | “登录 / 重试”打开官方网页，登录后“保存登录并重试” |
| 离线缓存 | 音乐页或托盘打开缓存队列，暂停、继续、重试、打开目录 |
| 自定义歌名 | 收藏页右键已完成缓存或本地文件存在的歌曲，修改显示名称 |
| 停止音频 | 点“停止并释放”；隐藏面板仍会继续播放 |

“我的收藏”为默认歌单，不能改名 / 删除；移出歌单不删除音频。支持列表顺序循环、列表随机、单曲循环。开始播放后的队列不因浏览其他列表而替换。

音源能力以平台返回结果为准：网易云、酷狗检查可用音频并可携带已存会话重试；酷我尝试官网完整音频，不可用时保留官方入口；咪咕账号播放走官方网页；汽水可能只有试听。会员、付费、地区、版权及接口变化都会影响结果，登录不代表所有歌曲都能直接播放。

收藏缓存由后台队列保存来源实际交付的完整未加密音频，完成后优先本地播放。断点和暂停状态会保留，重启后可恢复。取消收藏停止未完成任务，已完成文件保留；本地歌曲不重复复制。

平台账号使用独立 WebView2 目录，会话快照由当前 Windows 用户加密，不读取系统浏览器账号。频谱使用 Windows 扬声器输出，不使用麦克风；其他程序的声音也可能进入频谱。

### 4. 压缩与解压

入口：**文件工具 → 压缩与解压**。

1. 拖入 / 打开压缩包查看目录，可先做完整性检查。
2. 选择目标与冲突策略后解压：默认同名文件夹，支持改名、跳过或明确覆盖。
3. 创建时添加文件 / 文件夹，选择 ZIP、7Z、TAR、BR、TAR.BR，填写目标并开始。
4. 查看进度或取消任务。切换页面后继续，退出助手会取消；取消解压时已完整保存的文件保留。
5. 按需启用“资源管理器入口”。Windows 11 传统菜单可能位于“显示更多选项”。

支持 RAR3 / RAR5 / 分卷 RAR 解压；分卷放同一目录并打开第一卷。RAR 不能创建。BR 只含单文件数据，多文件或目录使用 TAR.BR。ZIP AES-256 密码限 ASCII，中文密码使用 7Z；密码仅供当前操作。

分发时保留 EXE 旁完整 `tools/7zip/`。当前未提供包内编辑、RAR 修复、恢复卷和创建分卷。

### 5. 星环看图

入口：**图片与设计 → 星环看图**。

1. 打开图片 / 文件夹，在目录树、缩略图 / 详细列表、预览三栏浏览，支持搜索、排序、缩略图尺寸调整。
2. 双击缩略图或 Enter 进入查看，Esc 返回；F11 / 双击预览打开全屏。
3. 滚轮缩放、拖动平移，适应窗口 / 实际像素，幻灯片、打印；GIF 可播放和逐帧，多页 TIFF 可翻页。
4. 用评分、标记、文件夹收藏整理；多选后复制、移动、重命名或移到回收站。
5. 选两张后“整理 → 并排比较”；多张可“批量转换格式 / 缩放导出”。
6. 编辑支持旋转、翻转、裁剪、尺寸、亮度 / 对比度 / 饱和度、撤销、恢复原图。点“保存副本”，切图前处理未保存编辑。

| 常用操作 | 快捷键 |
| --- | --- |
| 打开图片 / 文件夹 | Ctrl+O / Ctrl+Shift+O |
| 搜索 / 刷新 | Ctrl+F / F5 |
| 查看 / 返回 / 全屏 | Enter / Esc / F11 |
| 上一张 / 下一张 | Page Up / Page Down；查看模式支持方向键 |
| 适应 / 实际像素 | F / 1 |
| 幻灯片播放暂停 | Space |
| 左转 / 右转 / 撤销 / 保存副本 | Ctrl+L / Ctrl+R / Ctrl+Z / Ctrl+Shift+S |
| 重命名 / 回收站 / 比较 | F2 / Delete / Ctrl+M |
| 评分 / 标记 | Ctrl+0～5 / T |

JPEG、PNG、BMP、GIF、TIFF、ICO 内置读取；WebP、HEIC、HEIF、AVIF 依赖系统 WIC 解码器。副本支持 PNG、JPEG、BMP、单页 TIFF，只保留当前帧像素，不保留动画、其他页及 EXIF / IPTC / ICC 信息。批量导出使用磁盘原图，不包含未保存编辑。

单文件限制 256 MB、6400 万像素、单边 32768 像素；撤销历史最多 10 个版本并受内存限制。当前没有 RAW 显影、图层、ICC 校色或元数据写入；评分存于工具箱记录，不写入原照片。

### 6. KVM 群控

入口：**系统与网络 → KVM 群控设置**。局域网内切换一套键鼠，同一时刻控制一台子端，不传屏幕、声音、文件或剪贴板。

1. 两端运行工具箱并连接可互访的局域网。
2. 子端选择角色、当前 IPv4、端口（默认 18975），启用并“保存并应用”，复制完整配对码。
3. 主端添加子端 IP、端口、配对码，启用并保存；必要时允许专用网络防火墙通信。
4. 已连接后主端小键盘依次按 **753** 切第一台子端，再按返回。普通数字行不触发，每位间隔不超过 1.2 秒。
5. **Ctrl+Tab** 按主端 → 在线子端 1 → 在线子端 2 → 主端轮换。子端可增删排序，主端快捷键可配置。
6. **Ctrl+Alt+Pause** 紧急恢复本机，或用托盘“KVM 立即恢复本机 / 结束受控”。断线释放按键。

普通模式控制用户桌面，管理员窗口需对应权限。给已登录会话的锁屏界面输入密码 / PIN 时，在**子端**主动安装“锁屏输入服务”并确认管理员提示，主端无需服务。服务就绪后子端工具箱仍要运行；首次登录和 Ctrl+Alt+Del 不在接管范围，密码不保存。

锁屏服务安装、更新、移除独立于当前用户安装包。先在自己的双机环境核对连接、恢复和锁屏行为，再作为常用工具。详见 [KVM 使用说明](Toolbox/KvmSetup.md) 和 [协议](Toolbox/KvmProtocol.md)。

### 7. 防电脑休眠

入口：**系统与网络 → 防电脑休眠**。打开开关阻止因空闲自动熄屏和待机，隐藏到托盘后继续，状态会保存。关闭或退出助手释放请求；手动睡眠、合盖、屏幕保护仍由 Windows 设置决定。

### 8. 家电控制台

入口：**家居与设备 → 家电控制台**。

| 页面 | 操作流程与范围 |
| --- | --- |
| 净化器 | 展开设备设置、添加 IP / 型号 / Token，保存刷新；当前直接控制适配 `zhimi.airpurifier.m2`，其他型号不能据此承诺控制 |
| 空调 | “小米账号扫码登录”，用米家账号确认，选择家庭 / 设备；按真实 MIoT 规格显示电源、模式、温度、风速；可连接已存会话 |
| 客厅电视 | 设置 IP / 名称，“重新连接”成功后使用方向、确认、返回、首页、音量和电源键 |
| HA 辅助控制 | 先在 Home Assistant 接入设备，再填写地址和长期令牌，“连接并保存”，选择实体操作 |
| 高级设置 | 可选电脑控制桥，导出供自己 HA 使用的配置；默认关闭 |

首次克隆不含本机连接配置。小米账号当前接入中国大陆服务；电视待机后是否能网络开机取决于机型，设备列出或服务在线不等于所有按键均可用。具体型号功能以页面与设备规格为准。

凭据按当前 Windows 用户加密。电脑控制桥仅提供固定的唤起工具箱、锁屏、音量、静音、播放暂停等动作，不自动修改防火墙或公网映射。手机米家发现电脑、蓝牙接入属于实验。详见 [家电接入说明](Toolbox/HomeSetup.md)。

## 数据与备份

| 目录 | 内容 |
| --- | --- |
| `%LOCALAPPDATA%\NetSentinel` | 流量设置、累计与日志 |
| `%LOCALAPPDATA%\DailyMemo` | `memo.json`、完成日期、提醒和备份 |
| `%LOCALAPPDATA%\OrbitToolbox` | 统一设置、常用 EXE、运行状态、迁移备份及 KVM 加密配置 |
| `OrbitToolbox\music-library.json` | 收藏、歌单、最近播放、搜索记录和显示名 |
| `OrbitToolbox\music-cache` | 音频缓存、分段和检查点 |
| `OrbitToolbox\music-accounts` | 加密平台会话及独立网页目录 |
| `OrbitToolbox\photos\photo-library.json` | 图片评分、标记、文件夹收藏与浏览设置 |
| `OrbitToolbox\home` | 家电、HA、电视和小米配置 |

表中 `OrbitToolbox\...` 均位于 `%LOCALAPPDATA%` 下。“助手设置”可打开三个顶层数据目录。

完整备份时先从托盘退出，再复制以上三个顶层目录。卸载通常保留用户数据，重装也不等于清空。DPAPI 凭据绑定 Windows 用户，换账号 / 电脑后应重新登录、连接和配对，不能承诺复制即可解密。

网络统计和提醒主要保存在本地，在线音乐、账号登录及家电控制会按操作访问相应平台或设备。不要把用户数据、配对信息、账号凭据或导出的明文 HA secrets 提交到公开仓库。

## 构建发布与安装包

### 一键构建

在仓库根目录：

~~~cmd
cd Toolbox
build.cmd
~~~

脚本编译、运行其中列出的回归检查，再发布到 `Toolbox\release\OrbitToolbox`。失败即停止，检查可能打开临时界面；脚本并不包含源码全部可选检查。

只发布而不执行检查时，从仓库根目录运行：

~~~cmd
dotnet publish Toolbox\Toolbox.csproj -c Release -r win-x64 --self-contained true -o Toolbox\release\OrbitToolbox -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false
~~~

手动发布后，把 `Toolbox/README.md`、`KvmSetup.md` 和 `HomeSetup.md` 复制到发布目录；工程会复制 `tools/7zip/`，分发前确认其完整。自包含发布版无需另装 .NET。

### 制作安装器

`build-installer.cmd` 只打包**已准备的发布目录**，不执行 publish、不自动安装 Inno Setup。仓库排除了本机 `build/installer-tools/`，首次需准备编译器并指定实际路径。

在 `Toolbox` 目录，例如：

~~~cmd
build-installer.cmd -PublishDirectory "%CD%\release\OrbitToolbox" -IsccPath "C:\Program Files (x86)\Inno Setup 6\ISCC.exe"
~~~

将编译器路径改为自己电脑的实际位置。脚本默认发布源是 `release\OrbitToolbox-1.5.2-kvm`，与 `build.cmd` 输出不同，建议始终显式传 `-PublishDirectory`。输出 `release\OrbitToolbox-1.5.2-Setup-x64.exe` 及 SHA-256 文件，随版本号变化。

安装器按当前用户安装到 `%LOCALAPPDATA%\Programs\OrbitToolbox`，创建桌面、开始菜单和卸载入口。完成页默认打开 KVM 设置但不启用 KVM；锁屏服务需单独安装和移除。详见 [安装包说明](Toolbox/installer/README.md)。

### 登录启动与旧版迁移

普通“助手设置”的登录启动使用当前用户注册表 Run 项。正式发布程序 `--request-install` / `--install-admin` 的管理员迁移才会备份旧数据和启动配置、正常退出旧哨兵 / 备忘录并注册延迟 15 秒的最高权限任务。已存在管理员任务时，普通设置无法直接修改它，需管理员模式。

登录启动依赖用户已登录，未登录、休眠或关机期间不会采集。普通源码首次试跑无需执行迁移。

## 测试与命令行

编译后，从仓库根目录执行：

~~~cmd
dotnet Toolbox\bin\Release\net10.0-windows\OrbitToolbox.dll --self-test
dotnet Toolbox\bin\Release\net10.0-windows\OrbitToolbox.dll --smoke-test
~~~

`--self-test` 检查统一模块与音乐基础；`--smoke-test` 使用隔离目录检查主壳、采样与提醒生命周期，输出预览和报告。它们不代替真实双机 KVM、真实账号和家电验证。

| 范围 | 主要参数 |
| --- | --- |
| KVM / 快捷键 / 多子端 | `--kvm-checks`、`--kvm-shortcut-checks`、`--kvm-cycle-checks` |
| 鼠标 / 服务客户端 | `--kvm-raw-mouse-checks`、`--kvm-secure-client-checks` |
| 防休眠 / 悬浮球 | `--keep-awake-checks`、`--speed-ball-checks` |
| 音乐 / 歌单 / 播放模式 | `--music-checks`、`--music-playlist-checks`、`--music-playback-mode-checks` |
| 缓存 / 歌词 / 列表 / 账号 | `--music-cache-checks`、`--desktop-lyric-checks`、`--music-view-checks`、`--music-account-checks` |
| WebView2 / 频谱 | `--music-account-web-checks`、`--music-visual-checks` |
| 图片 / 压缩 | `--photo-checks`、`--archive-checks` |
| 家电 / 桥接 | `--miio-lan-checks`、`--mi-tv-lan-checks`、`--xiaomi-cloud-checks`、`--home-client-checks`、`--home-ui-checks`、`--pc-control-checks` |

部分检查会产生临时窗口、音频或本机协议会话。`--music-network-checks` 会访问真实音源，按需单独运行；不要把检查参数和真实设备操作 / 服务安装参数混用。

发布版快捷入口：

~~~cmd
OrbitToolbox.exe --page network
OrbitToolbox.exe --page memo
OrbitToolbox.exe --page music
OrbitToolbox.exe --page archive
OrbitToolbox.exe --page photos
OrbitToolbox.exe --page kvm
OrbitToolbox.exe --page home-control
OrbitToolbox.exe --photo-open "D:\Pictures\sample.png"
OrbitToolbox.exe --archive-open "D:\Downloads\sample.7z"
OrbitToolbox.exe --archive-add "D:\Work\example-folder"
OrbitToolbox.exe --background
OrbitToolbox.exe --exit
~~~

单实例会把请求转交已运行版本。验证新构建前先正常退出旧版，避免实际仍在看旧进程。

## 常见问题

| 现象 | 检查方式 |
| --- | --- |
| 共享源文件缺失 | 保留完整仓库，从根目录构建 `Toolbox/Toolbox.csproj` |
| SDK 不支持 net10.0-windows | 用 `dotnet --list-sdks` 检查 .NET 10 SDK |
| 编译器 CET 错误 | 确认根目录 `build/csc-wrapper.cmd` 存在，SDK 可由脚本定位 |
| 启动后窗口没变化 | 检查托盘 / 旧实例；旧哨兵和备忘录占用时先退出 |
| 进程流量 / QoS 不可用 | 检查管理员权限和 ETW 状态 |
| 平台登录窗口打不开 | 检查 WebView2 Runtime，安装 .NET 不等于有 WebView2 |
| 歌曲只有试听或跳转官网 | 查看平台权限 / 登录结果，不能承诺客户端直接播放 |
| 压缩引擎缺失 | 保留 EXE 旁完整 `tools/7zip/` |
| HEIC 等不能打开 | 检查 Windows 对应 WIC 解码器 |
| KVM 连接失败 | 核对子端当前 IP、端口、配对码、防火墙和客户端隔离 |
| KVM 锁屏不能输入 | 子端服务是否安装就绪；首次登录和 Ctrl+Alt+Del 不支持 |
| 安装器找不到目录 / ISCC | 显式传 `-PublishDirectory` 和实际 `-IsccPath` |
| 关窗口后仍有进程 | 属于托盘常驻行为，使用“退出助手”结束 |

项目依赖见 `Toolbox.csproj`。分发随附 7-Zip 时应一并保留 `tools/7zip/` 下许可与对应源码。

## 许可证

除另有许可声明的第三方文件外，星环工具箱的自有源码采用 [MIT License](LICENSE)，版权所有 © 2026 cfvgbhn123。使用、修改或分发时请保留版权与许可声明。

第三方组件、测试样例和依赖继续遵循各自的许可证，不由本项目的 MIT 许可证重新授权：

- [7-Zip](Toolbox/tools/7zip/License.txt)：保留随附的 [GNU LGPL 文本](Toolbox/tools/7zip/copying.txt)、[unRAR 许可](Toolbox/tools/7zip/unRarLicense.txt)及 [对应源码](Toolbox/tools/7zip/source/)。分发压缩引擎时保留这些文件。
- [压缩格式测试样例](Toolbox/tests/archive-fixtures/LICENSE)：保留原有 ISC 许可和版权声明。
- 安装器语言文件以及 NuGet 等第三方依赖：遵循文件或依赖包随附的许可与版权声明。
