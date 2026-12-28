"""Print at physical size, black target 80 mm. Marker ID and size match Markers.java."""
from pathlib import Path
import cv2
d=cv2.aruco.getPredefinedDictionary(cv2.aruco.DICT_4X4_50)
bits=cv2.aruco.generateImageMarker(d,17,6)
path=''.join(f'M{x} {y}h1v1h-1Z' for y in range(6) for x in range(6) if bits[y,x]==0)
html=f"""<!doctype html><html lang="zh-CN"><meta charset="utf-8"><title>PicoArena · 盒子 17</title>
<style>@page{{size:A4;margin:0}}body{{margin:0;background:#18232e;font:14px system-ui}}svg{{display:block;background:white;width:210mm;height:297mm;margin:4mm auto}}button{{position:fixed;top:8px;left:8px;padding:12px}}@media print{{button{{display:none}}svg{{margin:0}}}}</style>
<button onclick="print()">打印 A4 · 原尺寸</button>
<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 210 297" fill="#122635">
<text x="22" y="21" font-size="4" font-weight="bold" letter-spacing=".7">PICOARENA   /   BOX 17</text>
<text x="22" y="35" font-size="8" font-weight="bold">双手柄共用底座</text>
<text x="22" y="45" font-size="4">按 100% 打印。先用直尺核对黑框和校验线，再沿虚线裁下。</text>
<rect x="53" y="58" width="104" height="104" fill="none" stroke="#7a868d" stroke-width=".2" stroke-dasharray="1.5 1.5"/>
<path d="M105 59l-4 4h8Z"/>
<path fill="black" shape-rendering="crispEdges" transform="translate(65 70) scale(13.3333333333333)" d="{path}"/>
<text x="105" y="159" text-anchor="middle" font-size="3.1">PICOARENA   /   17   ·   80 mm</text>
<path d="M51 110h-5m113 0h5M105 56v-4m0 112v4" stroke="#667880" stroke-width=".35"/>
<g font-size="4.2">
<text x="22" y="183" font-size="5.2" font-weight="bold">只贴一张，箭头方向决定红蓝朝向</text>
<text x="22" y="195">盒背竖贴　从蓝方看得到黑框，箭头竖直向上。</text>
<text x="22" y="205">盒盖平贴　黑框朝天，箭头指向红方。两种方式任选一种。</text>
<text x="22" y="220">黑框外边长 80 mm。保留四周白边，不折叠，不覆盖反光膜。</text>
<text x="22" y="230">从蓝方看，左柄在左、右柄在右。合盖时固定底座，不翻转盒子。</text>
<text x="22" y="240">录入码中心离地高度及相对双柄中点的偏移。手机锁定后再移盒。</text>
</g><path d="M55 266h100M55 263v6M105 264v4M155 263v6" stroke="#122635" stroke-width=".4"/>
<text x="105" y="277" text-anchor="middle" font-size="4">100 mm　打印校验线</text></svg></html>"""
Path(__file__).with_name("box-print.html").write_text(html,encoding='utf8')
