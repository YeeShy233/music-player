# -*- coding: utf-8 -*-
"""WhalePlayer 图标生成：圆胖鲸鱼 + 播放三角。4x 超采样后缩到 1024。"""
import sys
from PIL import Image, ImageDraw

S = 4
W = 1024 * S
BG = (27, 58, 75, 255)      # #1B3A4B
BODY = (79, 195, 217, 255)  # #4FC3D9
WHITE = (255, 255, 255, 255)
DARK = (27, 58, 75, 255)


def px(v):
    return int(W * v)


def rounded_bg(d, radius_ratio=0.215):
    d.rounded_rectangle([0, 0, W - 1, W - 1], radius=px(radius_ratio), fill=BG)


def whale_body(d, color=BODY):
    # 身体：圆胖椭圆，头在右
    d.ellipse([px(0.185), px(0.340), px(0.870), px(0.680)], fill=color)
    # 尾部两瓣：横向椭圆，形成鲸鱼尾鳍
    d.ellipse([px(0.035), px(0.290), px(0.235), px(0.445)], fill=color)
    d.ellipse([px(0.035), px(0.575), px(0.235), px(0.730)], fill=color)
    # 尾部与身体连接：粗尾柄，别做成细腰
    d.ellipse([px(0.130), px(0.370), px(0.320), px(0.650)], fill=color)
    d.polygon([
        (px(0.150), px(0.330)),
        (px(0.300), px(0.510)),
        (px(0.150), px(0.690)),
    ], fill=color)


def play_triangle(d, color=WHITE, cx=0.500, cy=0.510, hw=0.072, hh=0.098):
    x, y = px(cx), px(cy)
    w, h = px(hw), px(hh)
    d.polygon([(x - w, y - h), (x - w, y + h), (x + w * 1.55, y)], fill=color)


def face(d, color=DARK):
    # 眼睛
    r = px(0.0205)
    d.ellipse([px(0.735) - r, px(0.452) - r, px(0.735) + r, px(0.452) + r], fill=color)
    # 嘴：嘴角上翘的一条弧
    d.arc([px(0.720), px(0.470), px(0.838), px(0.600)], start=40, end=120, fill=color, width=int(W * 0.011))


def main():
    out = sys.argv[1] if len(sys.argv) > 1 else "icon-b.png"
    img = Image.new("RGBA", (W, W), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    rounded_bg(d)

    layer = Image.new("RGBA", (W, W), (0, 0, 0, 0))
    dl = ImageDraw.Draw(layer)
    whale_body(dl)
    play_triangle(dl)
    face(dl)

    # 视觉重心往右挪一点，鲸鱼在画布里居中
    shifted = Image.new("RGBA", (W, W), (0, 0, 0, 0))
    shifted.paste(layer, (int(W * 0.045), int(W * -0.010)), layer)
    img.alpha_composite(shifted)

    img = img.resize((1024, 1024), Image.LANCZOS)
    img.save(out)
    print("saved", out)


if __name__ == "__main__":
    main()
