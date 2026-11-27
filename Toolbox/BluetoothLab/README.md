# 星环 BLE 协议实验（独立程序）

这是旧床头灯 BLE 格式的最小 GATT 实验样机。**尚未证实当前 iOS 米家能发现、接受或完成绑定。** 编译与协议模拟检查通过，不等于手机接入成功。

## 已实现

- Windows GATT peripheral 服务及已观察到的 Write Request、Notify 特征；CCCD 由 Windows 自动生成。
- 固定 18 字节实验帧：客户端配对、内部状态查询、安全开关映射、醒目的测试序列 ORBIT-LAB-01。
- 本机按钮开放一次 60 秒配对窗口；按钮本身即本地确认。只接纳窗口内第一个新客户端，先通知请求状态再通知成功状态，之后关闭窗口；只保存一个客户端标识。
- 客户端标识使用当前 Windows 账号的 DPAPI 整体加密保存。默认不接受新配对；已有登记客户端可恢复会话。此旧协议使用客户端标识而非现代强认证，因此实验动作仅限显示窗口。
- 实验“开灯”只向正在运行的星环工具箱写入 home 显示请求；“关灯”只显示本实验窗。不锁屏、不关机、不修改音量、不打开软件、不操作真实家电。
- 运行日志只记广播/连接状态、命令操作码及支持结果，不记录 UUID、MAC、原始请求或密钥。

## Windows 广播名称的实际限制

WinRT 的 GattServiceProviderAdvertisingParameters 没有自定义 LocalName 属性；可发现服务使用 Windows 管理的 friendly name。BluetoothLEAdvertisementPublisher 明确禁止自定义 LocalName/0x08/0x09 和系统保留服务 UUID 广告段，因此本程序不尝试叠加一个伪名称广告。

**本程序没有把广播名设成 XMCTD_PC，也没有重命名电脑、蓝牙适配器或修改注册表。** 旧客户端代码曾按 XMCTD_ 名称前缀筛选，因此当前 iOS 米家也可能直接忽略本实验服务；其实际过滤行为仍未知。可在米家里尝试手动选择旧款 Yeelight 床头灯并扫描。若列表没有出现本电脑，不能据此判定服务未广播，也不能声称已绕过米家过滤。需要手机端发现与连接日志作为后续证据。

--probe 分别记录电脑名称、适配器显示名与无线电显示名；它们不被当作已抓取的空中 GAP 广播名称。

## 运行参数

- 无参数：打开实验窗，不广播、不开放新配对。
- --start：窗体显示后请求可连接 GATT 广播，新配对窗口保持关闭。
- --start --pair-window：仅在系统报告广播 Started 后开放一次 60 秒窗口，与点击本机窗口按钮等价；过期不自动续期。
- 单独 --pair-window：不开始广播，也不开放窗口。
- --self-test：只运行模拟协议和 DPAPI 检查，写出 ble-lab-self-test.txt；不调用蓝牙 API、不广播。
- --probe：读取适配器能力，创建未发布的本地 GATT 服务来检查 API 可用性，写出 ble-lab-probe.txt；不调用 StartAdvertising。

每个 Windows 账号仅运行一个实验窗口；重复启动会激活已有窗。退出窗口会停止广播并撤销实验会话。Windows API 不保证仅停止广告就断开所有系统级 BLE 连接；停止后本程序也会拒绝控制帧。

## 数据与日志

当前账号的 %LOCALAPPDATA%\OrbitToolbox\BluetoothLab\：

- paired-client.dpapi：唯一登记客户端的 DPAPI 密文。
- ble-lab.log：经过限制的事件日志，最多保留当前约 2 MiB 与一份 previous 文件。

“清除本机实验配对”只删除此实验程序的登记，不影响手机、Windows 蓝牙或任何原有家电绑定。

## 明确未实现的字段

名称查询、固件/硬件版本、颜色写入与其它命令会明确记录 unsupported。没有凭空返回小米原厂版本、产品标识、设备密钥或现有家电序列。状态中的白光模式、50% 亮度和 4000 色温是固定内部测试值，程序不是物理灯。缺少原厂字段时当前米家可能中止绑定，这是待手机实测的结果，不会用编造身份掩盖。

## 一手协议与 Windows API 依据

- iOS 旧灯逆向记录（服务、Write/Notify、配对和电源命令）：https://github.com/Marcocanc/mi-lamp-re
- 客户端协议字段结构（状态、通知、序列等）：https://github.com/rytilahti/python-yeelightbt/blob/master/yeelightbt/structures.py
- Windows GATT Server API、系统 CCCD 与发布方式：https://learn.microsoft.com/en-us/windows/apps/develop/devices-sensors/gatt-server
- Windows GATT 广播参数：https://learn.microsoft.com/en-us/uwp/api/windows.devices.bluetooth.genericattributeprofile.gattserviceprovideradvertisingparameters
- Windows 广告 LocalName 限制：https://learn.microsoft.com/en-us/uwp/api/windows.devices.bluetooth.advertisement.bluetoothleadvertisementpublisher

代码依据公开观察到的协议事实独立实现，没有复制上述项目的实现代码。

## 构建

.NET 10 SDK，目标 net10.0-windows10.0.19041.0，Windows x64。项目引用 SDK 自动恢复的 Windows SDK .NET 引用。CETCompat=false，UseSharedCompilation=false，编译器使用工作区根目录 build/csc-wrapper.cmd 调用 dotnet csc.dll。

发布目录：release/OrbitBleLab/；自包含 Windows x64 单文件可执行程序。主工具箱集成时可复制此目录内容至它的 tools/ble-lab/。
