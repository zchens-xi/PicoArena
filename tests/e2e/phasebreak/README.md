# PHASEBREAK / 多人联机验证

这是 PicoArena 多人模式的联机验收说明。保留 3v3、裁判开赛、服务端计分/重连以及原标定和安全提示。客户端不会把点击选队当作已经换队。

- 蓝方折翼与红方裂环是原创的程序化图形，轮廓、文字、槽位编号与颜色一起标识队伍。虚拟端墙没有碰撞，只在桌面场馆中显示；MR 不引入假墙。
- F 或左摇杆按下用于呼叫、回应已收到的队友请求。只有同队实际玩家能接收，服务器确认才显示。没有目标位置、任意文字、自动瞄向、伤害或者积分奖励。4 秒过期；重复点击不等于回应。
- 比分由房间快照驱动，固定蓝左红右；短时得分条和队内回执不抢占中心。终场从自己队伍的角度说明结果，不虚构 MVP，队报只取服务端聚合数据。
- 本轮不改房间搜索、标题流程、单人模式、裁判/标定或版本标签；未上头显/双目、无线丢包环境或完整六真人负载。不能把回环或桌面清晰度当作这些验收。

## 复测
1. 临时复制 Unity 工程（同仓库版本和已有的 Pico SDK），在副本的 Assets/PhaseProof 加入 MatchProof.cs.fixture 和 QA.asmref.fixture，去掉 .fixture 后缀；不把它们放入正常发布源。
2. Unity 2022.3.62f1 的 PicoArena.Editor.PicoArenaSetup.BuildLinux 生成 Linux 程序与同版 hash。使用只属于自己的图形显示会话，无需头显。回环跑：
   `python3 tests/e2e/phasebreak/verify.py /path/to/disposable/UnityProject /path/to/new-output`
3. 两个蓝方和一个红方都是独立 Unity 进程；另有一个红方 UDP 观察端。测试基于真正的加入/裁判/广播流程，合成接触调用原服务端计分函数触发一次 1:0；不是人类对局。截图由客户端场景相机生成，不是导出的设计图。
4. 移出临时摄像/驱动代码，再用同一版本编译正常 Linux 玩家。服务端测试 `cd Server && python3 -m unittest test_crew_calls test_server.TestMatchSpawn`，客户端运行 Unity EditMode。服务器与游戏必须使用匹配的 build stamp。

设计参照（借的是信息层级，不使用第三方素材）：[Apex 小队介绍与去除误导性冠军队](https://www.ea.com/games/apex-legends/apex-legends/news/overclocked-midseason-patch-notes)、[VCT 常规 HUD 与关键事件](https://valorantesports.com/en-GB/news/vct-2025-season-wrap-up)、[Rocket League 的赛后聚光](https://www.rocketleague.com/news/celebrate-with-post-game-spotlights-in-june)、[Blaston 官方画廊的场地与上方血条](https://www.resolutiongames.com/blaston)。
