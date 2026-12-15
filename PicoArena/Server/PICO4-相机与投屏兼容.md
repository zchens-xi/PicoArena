# PICO 4 第一视角：相机与投屏兼容结论

本文回答两个问题，并记录实测依据。适用基线：`codex/dev2-ui-four-point` @ `47d9d9d`，游戏工程使用 PICO Unity Integration SDK 3.4.0。

## 一、结论速查

| 问题 | 结论 |
| --- | --- |
| 普通 PICO 4 能否用 SDK 直接读 RGB 相机？ | **不能**。Integration SDK 3.4.0 原相机接口（`PXR_CameraImage`）官方支持机型只列 PICO 4 Ultra / Project Swan，没有普通 PICO 4；透视由系统合成器处理，Unity 读不到。 |
| PICO 4 企业版（非 Ultra）能否 SDK 调相机？ | **可以，但需要企业相机授权**。SDK 3.4.0 给 4E 单独提供 `OpenVSTCamera` / `AcquireVSTCameraFrame(AntiDistortion)` / `GetCameraParameters` / `CloseVSTCamera`，去畸变最大 2328×1748。 |
| 企业版能否自动投屏？ | 可以。`PICOCastInit` 等接口在 PICO 4 Enterprise 上最低 PICO OS 5.2.8 起支持。 |
| 企业版授权能否沿用到普通 PICO 4？ | **不能**。授权绑定「包名 + 设备 SN」，SDK 内部依赖 `BAuthLib.featureAuthByToken("getCameraInfo")` 取令牌，普通版取不到，且企业 API 在消费版上不返回数据。 |
| 拿到 Alpha/Beta 测试版号能否解除？ | 不能。测试渠道（安装下载权限）与企业相机授权是两套独立权限。 |
| 一个 APK 能否兼容三种设备？ | 可以，按设备能力分流：4 Ultra E → PICOCast + 4U 相机；4E → PICOCast + VST 相机；普通 PICO 4 → 系统投屏。 |

采购建议：如果目标就是「第一视角导播」，优先测试 **PICO 4E 非 Ultra**（有官方企业相机与企业投屏接口）；不要假设企业授权能迁移到消费版而批量采购普通 PICO 4。

## 二、普通 PICO 4 的系统投屏链路

普通 PICO 4（A8110 / PICO OS 5.13.7）系统自带投屏服务：

| 端点 | 用途 |
| --- | --- |
| `http://<头显IP>:3342/cast` | 投屏网页（React，flv.js 播放） |
| `http://<头显IP>:3342/test.flv` | 同一路视频的 **HTTP-FLV** 流（H.264） |
| `POST /api/cast_status` | 探测服务，返回 `device_name` / `sn` / `app_id` |
| `POST /api/cast_initiative` | 请求开始投屏，**阻塞直到佩戴者在头显内点「允许」** |
| `POST /api/cast_track` | 网页上报事件，不能用它判断有无画面 |
| `POST /api/cast_succeeded` | 网页在播放事件触发后上报，裁判服务在首张 JPEG 产生后上报 |
| `POST /api/cast_termination` | 结束自己发起且获得允许的投屏 |

导播台点击「接入头显系统投屏」时，服务端先确认头显可用，按需请求授权。读取到 FLV 头的 HTTP 连接会一直保留，头部和后续字节一起送给 FFmpeg。只要首次连接可读，就无需第二个播放器。面板状态、授权成功、收流、解码和看到实景需要逐项区分。详见 [一键直连](运行与部署.md#pico-4-系统投屏--一键直连普通版推荐)。

### 实测范围

2026-12-14，普通 PICO 4 的一次直连测试从 HTTP-FLV 输入到 MJPEG 接口持续 22.02 秒。接收端读出 249 张不同的 640×360 JPEG，最长间隔 1.64 秒。测试使用本机回环裁判服务，没有用浏览器共享窗口。另一次短测在约 7 秒后读超时。画面变化只能证明视频在更新，透视与游戏特效的实际合成效果需通过预监人工核对。尚未验证整场比赛或多头显并行。

**2026-12-14 17:35 再测**。使用普通 PICO 4、PICO OS 5.13.7、`47d9d9d` APK 和本机独立预览。头显允许后，裁判服务通过 HTTP-FLV 收到 44,358,001 字节，从 FLV 文件头到首张 JPEG 约 0.20 秒。服务端解码 311 帧，本机 MJPEG 客户端读到 306 帧，其中 303 帧内容不同。画面包含真实环境和系统虚拟手柄，随后进入 Unity 启动页，再回到彩色透视。游戏已向裁判台上报 Title。镜头朝向桌面，未拍到游戏内特效和实景同框。摘机休眠后视频停止。以上结果不代表整场比赛的稳定性。

**断流复现**。用 1080p H.264 测试源在同一条 HTTP 连接中暂停发送 3 秒。旧版本沿用 2 秒探测超时，暂停前收到 10 帧，之后 0 帧。修正后暂停前后各收到 10 帧，无需重新授权。另用 720p H.264 模拟头显持续推流 60 秒，期间停发 3 秒，裁判服务解码 568 帧，Chrome 节目输出在停顿后恢复，只有一次授权请求。模拟测试不能替代头显休眠后的重新授权。

已知坑：

- `ffmpeg` 拉 HTTP-FLV **不能带 `-avioflags direct`**（会让 FLV demuxer 误判包头），RTMP/RTSP 才需要。HTTP-FLV 也不使用 `-fflags nobuffer`，避免丢失探测阶段的首个关键帧。输出按源时间戳限帧，避免黑屏时补出重复帧。
- 上一次投屏没有正常结束（例如直接关浏览器页）时，头显会回 `{"code":-2,"message":"somebody playing"}`，新请求被拒。处理：头显内点「结束投屏」，或关掉投屏面板重开（必要时 `adb shell am force-stop com.pvr.picocast`）。
- 头显休眠会中断投屏。测试时保持佩戴。仅设置充电常亮无法保证未充电时头显不休眠。
- `touping.picoxt.com/<code>` 是云中继页，需要外网；局域网内直接用 3342 的本地页即可。

## 三、企业版（非 Ultra）接入时要注意

- `PXR_Enterprise.InitEnterpriseService(false)` 的 `false` 会跳过相机令牌申请；如果拿到 4E 相机授权，需要对 4E 增加初始化、取帧、去畸变与合成逻辑。
- 消费版上 `InitEnterpriseService` 仍可能返回 `True`（插件初始化），但 `BindEnterpriseService` 会一直 `retry bind service` 不成功——这正是普通 PICO 4 无法走 PICOCast 的表现，日志里能看到 `ToBService: retry bind service`。
- 4E 相机与投屏是两个独立能力：即使没有相机授权，也可能直接复用企业投屏（`PICOCast`）拿到含透视的合成画面，值得优先实测。

## 四、参考资料

- SDK 3.4.0 相机接口源码：<https://github.com/Pico-Developer/PICO-Unity-Integration-SDK/blob/release_3.4.0/Enterprise/Scripts/PXR_Enterprise.cs>
- SDK 3.4.0 授权校验：<https://github.com/Pico-Developer/PICO-Unity-Integration-SDK/blob/release_3.4.0/Enterprise/Scripts/Plugin/PXR_EnterprisePlugin.cs>
- 相机取帧授权示例：<https://github.com/picoxr/GetCameraFrame>
- 原相机接口支持机型：<https://developer.picoxr.com/document/unity/camera-image-data-management/>
- 视频透视说明：<https://developer-cn.picoxr.com/document/unity/seethrough/>
- 分发渠道（测试版号）：<https://developer-cn.picoxr.com/document/distribute/channel-types/>
