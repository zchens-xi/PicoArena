# PicoArena c6e19191 现场版本

本次快照保留与 c6e19191 头显配套使用的裁判台、场地重测修复和现场八点标定页面。八点标定的像素误差超出提示值时仍可保存。使用黄点直接保存时，裁判台会一并记录地面四角，刷新后按保存的坐标显示场地。旧记录如果缺少四角坐标，需要重新摆放地面点并保存一次。

在 Server 目录运行以下命令可配合已安装的 c6e19191 APK 使用。

```sh
python3 -B arena_server.py --http-port 8766 --udp-port 47912 --discovery-port 47911 --no-mediamtx --build-hash-file versions/c6e19191/arena-build-hash.txt
```

裁判台地址为 http://127.0.0.1:8766/ 。Windows 可将 python3 换成 py -3。使用独立场地时请重新标定。若要恢复原现场，请从本地备份取回 courts 目录和 sideline_calibration.json，核对摄像机和地贴。

版本戳仅适用于这套已发布客户端和兼容的服务端修复。重新编译客户端时，应配套使用同次构建的版本戳。
