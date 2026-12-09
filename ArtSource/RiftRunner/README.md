# ARC-03 / 裂环训练体

PHASEBREAK 训练假人外壳，独立于多人选手。断环头冠、大/小两块错层肩甲及胸口三瓣信号窗是原生低多边形模型，不是贴图。白瓷与深蓝区分活动关节；珊瑚红指示对手。既有预警信号使冠片和胸窗张开、逐步转黄，受击时保留原闪白和退让。开合是实际形变，不只靠颜色。击倒沿用原移除时机；没有延时动画拦住下一步。

**可编辑交付。** 此目录的 GLB 可在 Blender 或其他 glTF 2.0 查看器旋转查看。它只含新外壳、顶点色和名为 Signal aperture 的形态键，不含第三方原 FBX、旧角色骨架动画或额外预览脚本。Unity 中实际动画仍使用项目自带的 TrainingOpponent；原 14 段剪辑未改。实际 prefab 是 `Assets/Resources/Practice/RiftRunnerSuit.prefab`，几何源是 `Assets/Scripts/RiftRunnerGeometry.cs`，运行时绑定与显示由 `RiftRunnerSuit.cs` 完成。

**验证方法。** 仅在独立测试工程中，将 `tests/e2e/rift_runner/Replay.cs.fixture` 复制到 `Assets/ArtProof/Proof.cs`，旁边放内容为 `{"reference":"PicoArena"}` 的 QA.asmref。使用项目自带 BuildLinux，Linux 玩家以 `-art-proof <输出目录>` 启动；它进入正常布阵、放置假人、开始训练，读取正常蓄力，再通过既有命中函数验证受击、清除和结算。另有 Unity EditMode 用例验证碰撞器、骨架、剪辑、模型预算和形态键。正常玩家不含这一夹具。

**实测边界。** 同一 Linux Unity 训练场、同机位、3 HP 待机：整只假人（含血条和生命饰件）由 33 个启用 Renderer、38 个材质槽、3,496 个三角形降为 14 / 14 / 3,112。新外壳本身为单一 skinned renderer、1 材质、2,924 三角形。材质槽并非 GPU draw-call 或帧率测量。命中半径 0.48 m、中心高度 1.15 m、核心本地坐标 (0,1.12,0.25)、新增碰撞器 0。没有真头显双目、帧耗或无线测量。
