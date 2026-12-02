# -*- coding: utf-8 -*-
"""WhalePlayer 图标（角色版 v3）：Q 版蓝发女孩头像 + 播放键。4x 超采样。"""
import sys
from PIL import Image, ImageDraw

S = 4
W = 1024 * S


def px(v):
    return int(W * v)


BG = (27, 58, 75, 255)
HAIR = (126, 148, 222, 255)
HAIR_D = (104, 124, 198, 255)
HAIR_L = (152, 172, 236, 255)
FACE = (252, 233, 220, 255)
EYE = (46, 60, 116, 255)
BLUSH = (246, 162, 162, 255)
WHITE = (246, 248, 252, 255)
RIBBON = (64, 96, 176, 255)
RIBBON_L = (94, 126, 212, 255)
LID = (76, 88, 140, 255)


def rounded_bg(d, radius=0.215):
    d.rounded_rectangle([0, 0, W - 1, W - 1], radius=px(radius), fill=BG)


def hair_back(d):
    # 后发：圆润的头顶 + 下摆
    d.ellipse([px(0.222), px(0.170), px(0.778), px(0.780)], fill=HAIR)
    # 两侧垂发：上宽下窄的椭圆
    d.ellipse([px(0.152), px(0.330), px(0.335), px(0.920)], fill=HAIR_D)
    d.ellipse([px(0.665), px(0.330), px(0.848), px(0.920)], fill=HAIR_D)


def face(d):
    d.ellipse([px(0.298), px(0.318), px(0.702), px(0.752)], fill=FACE)


def bangs(d):
    # 主刘海：盖住额头到眉毛
    d.ellipse([px(0.232), px(0.192), px(0.768), px(0.505)], fill=HAIR)
    # 两侧碎发
    d.ellipse([px(0.238), px(0.390), px(0.330), px(0.585)], fill=HAIR_L)
    d.ellipse([px(0.670), px(0.390), px(0.762), px(0.585)], fill=HAIR_L)


def headband(d):
    d.arc([px(0.262), px(0.205), px(0.738), px(0.575)], start=202, end=338,
          fill=WHITE, width=px(0.024))
    # 荷叶边：贴着弧带内侧的小半圆
    for i in range(7):
        t = 0.10 + i * 0.133
        cx = 0.300 + t * 0.400
        cy = 0.272 + 0.026 * (1 - abs(2 * t - 1) ** 2)
        r = px(0.015)
        d.ellipse([px(cx) - r, px(cy) - r, px(cx) + r, px(cy) + r],
                   fill=WHITE)


def ahoge(d):
    d.arc([px(0.448), px(0.135), px(0.592), px(0.300)], start=190, end=312,
          fill=HAIR, width=px(0.013))


def eyes(d):
    for cx in (0.400, 0.600):
        hw, hh = px(0.050), px(0.026)   # 扁眼，半睁感
        cy = px(0.560)
        d.ellipse([px(cx) - hw, cy - hh, px(cx) + hw, cy + hh], fill=EYE)
        # 高光
        r = px(0.012)
        d.ellipse([px(cx) - px(0.014) - r, cy - px(0.008) - r,
                   px(cx) - px(0.014) + r, cy - px(0.008) + r], fill=WHITE)
        # 上眼睑：细弧压在眼睛上沿
        d.arc([px(cx) - hw - px(0.004), cy - hh - px(0.020),
               px(cx) + hw + px(0.004), cy + hh], start=200, end=340,
              fill=LID, width=px(0.011))


def blush(d):
    for cx in (0.345, 0.655):
        d.ellipse([px(cx) - px(0.031), px(0.628), px(cx) + px(0.031), px(0.660)], fill=BLUSH)


def mouth(d):
    cx, cy = px(0.500), px(0.672)
    d.arc([cx - px(0.020), cy - px(0.014), cx + px(0.020), cy + px(0.020)],
          start=20, end=160, fill=(198, 118, 118, 255), width=px(0.007))


def ribbon(d):
    cx, cy = 0.812, 0.372
    d.ellipse([px(cx) - px(0.024), px(cy) - px(0.024), px(cx) + px(0.024), px(cy) + px(0.024)], fill=RIBBON)
    d.polygon([(px(cx), px(cy)), (px(cx + 0.078), px(cy - 0.032)), (px(cx + 0.078), px(cy + 0.032))], fill=RIBBON_L)
    d.polygon([(px(cx), px(cy)), (px(cx - 0.076), px(cy - 0.036)), (px(cx - 0.076), px(cy + 0.036))], fill=RIBBON_L)


def play_badge(d):
    cx, cy, r = px(0.822), px(0.822), px(0.108)
    d.ellipse([cx - r, cy - r, cx + r, cy + r], fill=WHITE)
    inner = r - px(0.013)
    d.ellipse([cx - inner, cy - inner, cx + inner, cy + inner], fill=BG)
    h = inner * 0.55
    d.polygon([(cx - h * 0.60, cy - h), (cx - h * 0.60, cy + h), (cx + h * 1.02, cy)], fill=WHITE)


def main():
    out = sys.argv[1] if len(sys.argv) > 1 else "icon-ch.png"
    img = Image.new("RGBA", (W, W), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    rounded_bg(d)
    hair_back(d)
    face(d)
    bangs(d)
    headband(d)
    ahoge(d)
    eyes(d)
    blush(d)
    mouth(d)
    ribbon(d)
    play_badge(d)
    img = img.resize((1024, 1024), Image.LANCZOS)
    img.save(out)
    print("saved", out)


if __name__ == "__main__":
    main()

