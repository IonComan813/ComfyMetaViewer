import sys
from PIL import Image, ImageDraw, ImageFilter

def render(size, detail):
    S = 1024
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    cx, cy, r = 400, 400, 300          # 镜片中心与半径
    ring = 70 if detail else 95        # 镜框粗细（小图标更粗）

    # 手柄：45° 圆角粗线
    hw = 150 if detail else 175
    x0, y0, x1, y1 = cx + r * 0.62, cy + r * 0.62, 930, 930
    d.line([(x0, y0), (x1, y1)], fill=(52, 58, 72, 255), width=hw)
    d.ellipse([x1 - hw / 2, y1 - hw / 2, x1 + hw / 2, y1 + hw / 2], fill=(52, 58, 72, 255))
    # 手柄高光
    d.line([(x0 + 25, y0 - 25), (x1 - 10, y1 - 60)], fill=(98, 108, 128, 255), width=hw // 5)
    # 手柄与镜框的连接环
    d.line([(cx + r * 0.66, cy + r * 0.66), (cx + r * 0.86, cy + r * 0.86)], fill=(196, 150, 60, 255), width=int(hw * 1.15))

    # 镜片：蓝色渐变
    lens = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    ld = ImageDraw.Draw(lens)
    for i in range(r, 0, -2):
        t = i / r
        col = (int(120 + 110 * (1 - t)), int(190 + 50 * (1 - t)), 255, 235)
        ld.ellipse([cx - i, cy - i, cx + i, cy + i], fill=col)
    if detail:
        # 镜片里的小"图片"：山 + 太阳
        ld.polygon([(cx - 210, cy + 150), (cx - 70, cy - 40), (cx + 20, cy + 60), (cx + 90, cy - 10), (cx + 220, cy + 150)],
                   fill=(52, 120, 200, 255))
        ld.ellipse([cx + 60, cy - 170, cx + 150, cy - 80], fill=(255, 196, 70, 255))
    mask = Image.new("L", (S, S), 0)
    ImageDraw.Draw(mask).ellipse([cx - r, cy - r, cx + r, cy + r], fill=255)
    img.paste(lens, (0, 0), Image.composite(lens, Image.new("RGBA", (S, S)), mask).split()[3])

    # 镜片高光
    hl = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    ImageDraw.Draw(hl).arc([cx - r + 60, cy - r + 60, cx + r - 60, cy + r - 60], 200, 260, fill=(255, 255, 255, 200), width=40)
    img.alpha_composite(hl.filter(ImageFilter.GaussianBlur(6)))

    # 镜框
    d.ellipse([cx - r - ring / 2, cy - r - ring / 2, cx + r + ring / 2, cy + r + ring / 2], outline=(52, 58, 72, 255), width=ring)
    d.arc([cx - r - ring / 4, cy - r - ring / 4, cx + r + ring / 4, cy + r + ring / 4], 190, 280, fill=(110, 120, 140, 255), width=ring // 3)

    return img.resize((size, size), Image.LANCZOS)

out = sys.argv[1]
sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
frames = [render(s, s >= 40) for s in sizes]
frames[-1].save(out, format="ICO", sizes=[(s, s) for s in sizes], append_images=frames[:-1])
# 预览图
prev = Image.new("RGBA", (sum(sizes) + 20 * len(sizes), 276), (240, 240, 240, 255))
x = 10
for s, f in zip(sizes, frames):
    prev.alpha_composite(f, (x, 266 - s)); x += s + 20
prev.save(sys.argv[2])
