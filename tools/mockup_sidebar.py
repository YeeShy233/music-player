# -*- coding: utf-8 -*-
"""画一版「左侧栏 + 主区」的界面效果图，只为看布局，不是真程序截图。"""
from PIL import Image, ImageDraw, ImageFont

W, H = 1060, 648
BG      = (22, 22, 22)
BAR     = (30, 30, 30)
BORDER  = (58, 58, 58)
TEXT    = (212, 212, 212)
SUB     = (138, 138, 138)
DIM     = (106, 106, 106)
SIDE    = (19, 19, 19)
SIDEHL  = (32, 38, 44)
CYAN    = (79, 195, 217)

FONT = "C:/Windows/Fonts/msyh.ttc"
MONO = "C:/Windows/Fonts/consola.ttf"


def f(size, mono=False):
    try:
        return ImageFont.truetype(MONO if mono else FONT, size)
    except Exception:
        return ImageFont.truetype("C:/Windows/Fonts/simhei.ttf", size)


def heart(d, cx, cy, s, color):
    d.ellipse([cx - s, cy - s * 0.9, cx, cy + s * 0.3], fill=color)
    d.ellipse([cx, cy - s * 0.9, cx + s, cy + s * 0.3], fill=color)
    d.polygon([(cx - s * 0.98, cy - s * 0.05), (cx + s * 0.98, cy - s * 0.05), (cx, cy + s)], fill=color)


def tri(d, cx, cy, size, color, direction="right"):
    s = size
    if direction == "right":
        d.polygon([(cx - s * 0.45, cy - s), (cx - s * 0.45, cy + s), (cx + s * 0.75, cy)], fill=color)
    elif direction == "down":
        d.polygon([(cx - s, cy - s * 0.45), (cx + s, cy - s * 0.45), (cx, cy + s * 0.75)], fill=color)
    elif direction == "left":
        d.polygon([(cx + s * 0.45, cy - s), (cx + s * 0.45, cy + s), (cx - s * 0.75, cy)], fill=color)


def skip_icon(d, cx, cy, size, color, forward=True):
    """上一首 / 下一首：三角 + 一条竖线"""
    s = size
    if forward:
        d.polygon([(cx - s, cy - s), (cx - s, cy + s), (cx + s * 0.25, cy)], fill=color)
        d.rectangle([cx + s * 0.4, cy - s, cx + s * 0.62, cy + s], fill=color)
    else:
        d.polygon([(cx + s, cy - s), (cx + s, cy + s), (cx - s * 0.25, cy)], fill=color)
        d.rectangle([cx - s * 0.62, cy - s, cx - s * 0.4, cy + s], fill=color)


img = Image.new("RGB", (W, H), BG)
d = ImageDraw.Draw(img)

SIDE_W = 236
TOP_H = 44
BAR_H = 58
PROG_H = 30
LYRIC_W = 240

# ---------- 左栏 ----------
d.rectangle([0, 0, SIDE_W - 1, H], fill=SIDE)
d.line([SIDE_W - 1, 0, SIDE_W - 1, H], fill=(38, 38, 38))

d.rounded_rectangle([18, 18, 46, 46], radius=9, fill=(30, 58, 74))
d.ellipse([26, 28, 36, 38], fill=CYAN)
d.polygon([(36, 33), (42, 29), (42, 37)], fill=CYAN)
d.text((56, 24), "WhalePlayer", font=f(15), fill=TEXT)
d.text((56, 43), "v1.0 · 本地播放器", font=f(10), fill=DIM)


def item(y, label, count=None, active=False):
    h = 32
    if active:
        d.rounded_rectangle([10, y, SIDE_W - 12, y + h], radius=5, fill=SIDEHL)
        d.rounded_rectangle([10, y + 7, 13, y + h - 7], radius=2, fill=CYAN)
    d.text((30, y + h // 2), label, font=f(12), fill=TEXT if active else (168, 168, 168), anchor="lm")
    if count:
        d.text((SIDE_W - 22, y + h // 2), count, font=f(10), fill=DIM, anchor="rm")


y = 74
d.text((20, y), "音乐库", font=f(10), fill=DIM)
y += 20
item(y, "歌曲", "52", True); y += 34
item(y, "专辑", "14"); y += 34
item(y, "歌手", "6"); y += 34
item(y, "我喜欢", "8"); y += 34
item(y, "最近", ""); y += 44

d.text((20, y), "文件夹", font=f(10), fill=DIM)
y += 20
for name, n in (("CloudMusic", "52"), ("testmusic", "4")):
    tri(d, 30, y + 10, 4, (120, 120, 120), "down")
    d.text((44, y + 10), name, font=f(11), fill=(190, 190, 190), anchor="lm")
    d.text((SIDE_W - 22, y + 10), n, font=f(10), fill=DIM, anchor="rm")
    y += 30
d.text((30, y + 6), "＋ 添加文件夹", font=f(11), fill=(110, 110, 110))

d.line([16, H - 74, SIDE_W - 16, H - 74], fill=(34, 34, 34))
d.text((30, H - 54), "快捷键  F1", font=f(11), fill=(150, 150, 150))
d.text((30, H - 32), "设置", font=f(11), fill=(150, 150, 150))

# ---------- 右区顶栏 ----------
RX = SIDE_W
d.rectangle([RX, 0, W, TOP_H], fill=BAR)
d.line([RX, TOP_H - 1, W, TOP_H - 1], fill=BORDER)


def btn(x, y, w, h, label):
    d.rounded_rectangle([x, y, x + w, y + h], radius=4, fill=(44, 44, 44), outline=BORDER)
    d.text((x + w // 2, y + h // 2), label, font=f(11), fill=TEXT, anchor="mm")


btn(RX + 16, 8, 96, 28, "搜全部封面")
btn(RX + 118, 8, 96, 28, "搜所有歌词")

sx, sw = W - 16 - 260, 260
d.rounded_rectangle([sx, 8, sx + sw, 36], radius=4, fill=(38, 38, 38), outline=BORDER)
d.ellipse([sx + 12, 18, sx + 20, 26], outline=(110, 110, 110))
d.line([sx + 20, 26, sx + 25, 31], fill=(110, 110, 110))
d.text((sx + 32, 22), "搜索标题 / 歌手 / 专辑", font=f(11), fill=(100, 100, 100), anchor="lm")

# ---------- 列表 ----------
LX, LY = RX, TOP_H
LW = W - RX - LYRIC_W
d.rectangle([LX, LY, LX + LW, H - BAR_H - PROG_H], fill=BG)

d.rectangle([LX, LY, LX + LW, LY + 34], fill=BAR)
cols = [("标题", 18), ("歌手", 236), ("专辑", 352), ("时长", 478)]
for name, cx in cols:
    d.text((LX + cx, LY + 17), name, font=f(11), fill=SUB, anchor="lm")
heart(d, LX + 548, LY + 17, 4, SUB)
d.line([LX, LY + 34, LX + LW, LY + 34], fill=(44, 44, 44))

rows = [
    ("爱的飞行日记", "周杰伦", "跨时代", "04:15", ""),
    ("爱你没差", "周杰伦", "十二新作", "04:40", "♥"),
    ("爱在西元前", "周杰伦", "范特西", "03:54", ""),
    ("安静", "周杰伦", "范特西", "05:34", ""),
    ("暗号", "周杰伦", "八度空间", "04:31", ""),
    ("白色风车", "周杰伦", "依然范特西", "04:32", ""),
    ("半岛铁盒", "周杰伦", "八度空间", "05:19", ""),
    ("不爱我就拉倒", "周杰伦", "不爱我就拉倒", "04:05", ""),
    ("彩虹", "周杰伦", "我很忙", "04:23", ""),
    ("大笨钟", "周杰伦", "十二新作", "04:02", ""),
]
ry = LY + 34
for i, (t, a, al, dur, fav) in enumerate(rows):
    rh = 30
    playing = (i == 3)
    if playing:
        d.rectangle([LX, ry, LX + LW, ry + rh], fill=(38, 46, 52))
        d.rectangle([LX, ry + 5, LX + 3, ry + rh - 5], fill=CYAN)
    d.text((LX + 18, ry + rh // 2), t, font=f(12), fill=(246, 246, 246) if playing else TEXT, anchor="lm")
    d.text((LX + 236, ry + rh // 2), a, font=f(11), fill=(176, 176, 176), anchor="lm")
    alb = al if len(al) <= 6 else al[:6] + "…"
    d.text((LX + 352, ry + rh // 2), alb, font=f(11), fill=(140, 140, 140), anchor="lm")
    d.text((LX + 478, ry + rh // 2), dur, font=f(11, True), fill=(150, 150, 150), anchor="lm")
    if fav:
        heart(d, LX + 548, ry + rh // 2, 5, (224, 122, 122))
    ry += rh

# ---------- 歌词面板 ----------
LX2 = W - LYRIC_W
d.rectangle([LX2, LY, W, H - BAR_H - PROG_H], fill=(24, 24, 24))
d.line([LX2, LY, LX2, H - BAR_H - PROG_H], fill=BORDER)
d.text((LX2 + 18, LY + 18), "歌词", font=f(11), fill=SUB, anchor="lm")

lines = ["故事的小黃花", "从出生那年就飘着", "童年的荡秋千", "随记忆一直晃到现在",
         "Re So So Si Do Si La", "吹着前奏望着天空"]
ly = LY + 56
for i, s in enumerate(lines):
    if i == 2:
        d.text((LX2 + 18, ly), s, font=f(12), fill=(250, 250, 250), anchor="lm")
        d.text((LX2 + 18, ly + 17), "童年的荡秋千", font=f(10), fill=(120, 120, 120), anchor="lm")
        ly += 40
    else:
        d.text((LX2 + 18, ly), s, font=f(12), fill=(128, 128, 128), anchor="lm")
        ly += 34

# ---------- 进度条 ----------
py = H - BAR_H - PROG_H
d.text((LX + 16, py + 15), "01:23", font=f(10, True), fill=(150, 150, 150), anchor="lm")
tx0, tx1 = LX + 62, W - 62
d.rectangle([tx0, py + 13, tx1, py + 17], fill=(52, 52, 52))
px = int(tx0 + (tx1 - tx0) * 0.38)
d.rectangle([tx0, py + 13, px, py + 17], fill=CYAN)
d.ellipse([px - 5, py + 10, px + 5, py + 20], fill=(240, 240, 240))
d.text((W - 16, py + 15), "03:36", font=f(10, True), fill=(150, 150, 150), anchor="rm")

# ---------- 播放条 ----------
by = H - BAR_H
d.rectangle([LX, by, W, H], fill=BAR)
d.line([LX, by, W, by], fill=BORDER)

tri(d, LX + 20, by + BAR_H // 2, 5, SUB, "down")

d.rounded_rectangle([LX + 40, by + 5, LX + 88, by + 53], radius=3, fill=(52, 74, 90))
d.ellipse([LX + 58, by + 20, LX + 66, by + 28], fill=CYAN)
d.polygon([(LX + 66, by + 24), (LX + 72, by + 20), (LX + 72, by + 28)], fill=CYAN)
d.text((LX + 100, by + 18), "安静", font=f(12), fill=TEXT, anchor="lm")
d.text((LX + 100, by + 38), "周杰伦 · 范特西", font=f(10), fill=SUB, anchor="lm")

cx = LX + LW // 2 - 10
skip_icon(d, cx - 54, by + BAR_H // 2, 6, (190, 190, 190), False)
d.ellipse([cx - 20, by + 13, cx + 20, by + 53], fill=(48, 48, 48), outline=(74, 74, 74))
tri(d, cx + 2, by + 33, 7, (238, 238, 238), "right")
skip_icon(d, cx + 58, by + BAR_H // 2, 6, (190, 190, 190), True)
d.text((cx + 92, by + 33), "顺序播放", font=f(11), fill=SUB, anchor="lm")

rx = W - 306
d.text((rx, by + 33), "1.0×", font=f(11), fill=(180, 180, 180), anchor="lm")
d.text((rx + 52, by + 33), "定时", font=f(11), fill=(180, 180, 180), anchor="lm")
d.text((rx + 100, by + 33), "音量", font=f(10), fill=SUB, anchor="lm")
sx0 = rx + 132
d.rectangle([sx0, by + 31, sx0 + 118, by + 35], fill=(52, 52, 52))
d.rectangle([sx0, by + 31, sx0 + 76, by + 35], fill=(140, 140, 140))
d.ellipse([sx0 + 71, by + 28, sx0 + 81, by + 38], fill=(222, 222, 222))
d.text((sx0 + 130, by + 33), "65", font=f(10), fill=SUB, anchor="lm")

img.save("shot-mockup.png")
print("ok", img.size)
