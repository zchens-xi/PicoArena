"""Generate the four actual-size A4 sheets offline. No CDN or printer-specific scaling."""
from pathlib import Path
import cv2
d=cv2.aruco.getPredefinedDictionary(cv2.aruco.DICT_4X4_50)
html="""<!doctype html><html lang="zh-CN"><meta charset="utf-8"><title>PicoArena · 双用途场地标记</title>
<style>@page{size:A4;margin:0}body{margin:0;background:#243349;font:14px system-ui}svg{display:block;background:white;width:210mm;height:297mm;margin:6mm auto}button{position:fixed;top:12px;left:12px;background:#2cded7;padding:12px;border:none}svg+svg{break-before:page}@media print{button{display:none}svg{margin:0}}</style>
<button onclick="print()">A4 原尺寸打印 · 关闭页眉页脚</button>"""
for i,name in enumerate(['A 蓝左','B 蓝右','C 红右','D 红左'],1):
    bits=cv2.aruco.generateImageMarker(d,i,6)
    path=''.join(f'M{x} {y}h1v1h-1Z' for y in range(6) for x in range(6) if bits[y,x]==0)
    html+=f"""<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 210 297" text-anchor="middle">
    <path d="M105 8l-5 6h10Z"/><text x="105" y="21" font-size="5">全部箭头朝红方 · +Z</text>
    <path shape-rendering="crispEdges" transform="translate(25 39) scale(26.6666666667)" d="{path}"/>
    <text x="105" y="217" font-size="6" font-weight="bold">{name}  /  ID {i:02}   ·   黑框 160 mm</text>
    <g fill="none" stroke="black" stroke-width=".7"><circle cx="105" cy="239" r="8"/><path d="M93 239h24M105 227v24M55 272h100M55 269v6M155 269v6"/></g>
    <text x="105" y="260" font-size="4.5">十字中心为实际场角 · 手柄触点</text><text x="105" y="282" font-size="4">校验线 100 mm   /   PICOARENA   ·   COURT 01</text></svg>"""
Path(__file__).with_name('court-print.html').write_text(html+'</html>',encoding='utf8')
