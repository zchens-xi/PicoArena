# 第三视角八点标定：真实网页回归

测试打开实际的导演台与摄像头设置，通过系统 Chrome 的文件模拟摄像头接入一段真实解码的 1280×720 合成画面。输入通过电脑指针和页面控件完成，服务端使用独立回环端口；不会连接头显、物理摄像头或实际比赛服务器。包含四个未参与拟合的三维检查点，并覆盖黄色顶部整体拖动、误差超标提示、重新测量、黄点直接保存和页面重载后恢复地面四角。运行前把 Chrome 安装好，并从本项目的 Server 目录执行：

```sh
python3 -m venv /tmp/pico-eight-test
/tmp/pico-eight-test/bin/pip install playwright Pillow numpy opencv-contrib-python-headless
CHROME=/usr/bin/google-chrome /tmp/pico-eight-test/bin/python tests/eight_point_ui/browser_eight.py --server . --out /tmp/pico-eight-evidence
python3 -m unittest -v test_eight_point_camera
```

也可以直接用 `uv`（无需手动建 venv）：

```sh
CHROME=/usr/bin/google-chrome uv run --with playwright --with pillow --with numpy --with opencv-contrib-python-headless \
  python tests/eight_point_ui/browser_eight.py --server . --out /tmp/pico-eight-evidence
```

输出包括每一项断言、观察到的 Unity 机位误差、拟合点与留出点投影误差，以及实际操作页面的截图。图像和结果均为仿真数据，不能代替相机畸变、裁切、支架稳定性和头显原点对齐的现场验收。
