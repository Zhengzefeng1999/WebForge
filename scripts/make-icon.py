# -*- coding: utf-8 -*-
"""
WebForge 图标生成器 — 扁平矢量风：深钢蓝圆角方砖 + 白色 Arial Black "HTML" +
琥珀色尖括号 < > 环抱 + 底部锻火条。无锤子无卡通。

输出:
  assets/icons/webforge-icon-256.png   主预览(琥珀)
  assets/icons/webforge-icon-cyan-256.png  备选(青蓝)
  assets/icons/webforge-icon.svg       SVG 矢量源文件
  src/WebForge.App/app.ico             多尺寸 ICO (16~256)
  extension/icons/icon-16/48/128.png   扩展图标
"""
import os
from PIL import Image, ImageDraw, ImageFont

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
ARIAL_BLACK = r"C:\Windows\Fonts\ariblk.ttf"

# ── 配色 ──
BG_TOP = (74, 87, 160)        # 蔗蓝 上（默认）
BG_BOTTOM = (36, 43, 82)      # 蔗蓝 下（默认）
FG_TEXT = (247, 249, 252)    # 近白
ACCENT = (242, 169, 59)      # 锻火琥珀
ACCENT_DARK = (224, 138, 46)
ACCENT_CYAN = (79, 184, 201)  # 备选青蓝
ACCENT_CYAN_DARK = (51, 145, 163)

# 候选底色（更舒适的变体）
BG_VARIANTS = {
    "charcoal": ((71, 77, 86), (34, 38, 43)),     # 暖炭灰：中性、护眼，琥珀最像炉火
    "morandi":  ((77, 92, 116), (42, 50, 64)),    # 莫兰迪灰蓝：低饱和，契合 App 莫兰迪系
    "teal":     ((61, 107, 111), (27, 52, 56)),   # 深青墨绿：冷静，琥珀对比强
    "indigo":   ((74, 87, 160), (36, 43, 82)),    # 蔗蓝：更饱满的蓝
    "brown":    ((85, 70, 58), (43, 32, 24)),     # 深棕皮革：锻造坊暖色调
}

S = 1024  # 超采样画布


def font(size):
    return ImageFont.truetype(ARIAL_BLACK, size)


def lerp(c1, c2, t):
    return tuple(int(a + (b - a) * t) for a, b in zip(c1, c2))


def make_tile(size, accent, accent_dark, text_fg=FG_TEXT, with_brackets=True,
              bg=(BG_TOP, BG_BOTTOM)):
    """按目标尺寸渲染一整块图标（内部 4x 超采样）。"""
    ss = 4
    canvas = Image.new("RGBA", (size * ss, size * ss), (0, 0, 0, 0))
    d = ImageDraw.Draw(canvas)

    # 圆角方砖 + 竖向渐变
    r = int(230 * canvas.width / S)
    grad = Image.new("RGBA", canvas.size, (0, 0, 0, 0))
    gd = ImageDraw.Draw(grad)
    for y in range(canvas.height):
        t = y / canvas.height
        gd.line([(0, y), (canvas.width, y)], fill=lerp(bg[0], bg[1], t) + (255,))
    mask = Image.new("L", canvas.size, 0)
    ImageDraw.Draw(mask).rounded_rectangle([0, 0, canvas.width - 1, canvas.height - 1],
                                           radius=r, fill=255)
    canvas.paste(grad, (0, 0), mask)

    # ── 自适应字号：HTML + 括号的总宽必须塞进画布的 86% ──
    def total_width(ls, brackets):
        lf = font(int(ls))
        lw = sum(d.textbbox((0, 0), ch, font=lf)[2] for ch in "HTML") + 3 * int(ls * 0.05)
        if not brackets:
            return lw
        bf = font(int(ls * 0.88))
        bw = (d.textbbox((0, 0), "<", font=bf)[2] + d.textbbox((0, 0), ">", font=bf)[2]
              + 2 * int(ls * 0.14))
        return lw + bw

    target = 0.86 * canvas.width
    ls = 200.0
    measured = total_width(ls, with_brackets)
    ls = int(ls * target / measured)
    measured = total_width(ls, with_brackets)
    if measured > target:
        ls = int(ls * target / measured)

    lf = font(ls)
    widths = [d.textbbox((0, 0), ch, font=lf)[2] for ch in "HTML"]
    gap = int(ls * 0.05)
    lw = sum(widths) + gap * 3
    x0 = (canvas.width - lw) / 2
    # 大写字母光学中心略低于几何中心，下移 2% 字号
    yc = canvas.height / 2 + ls * 0.02

    if with_brackets:
        bf = font(int(ls * 0.88))
        bw_l = d.textbbox((0, 0), "<", font=bf)[2]
        bw_r = d.textbbox((0, 0), ">", font=bf)[2]
        gap_b = int(ls * 0.14)
        d.text((x0 - bw_l / 2 - gap_b, yc), "<", font=bf, fill=accent + (255,), anchor="mm")
        d.text((x0 + lw + bw_r / 2 + gap_b, yc), ">", font=bf, fill=accent + (255,), anchor="mm")

    cx = x0
    for ch, w in zip("HTML", widths):
        d.text((cx + w / 2, yc), ch, font=lf, fill=text_fg + (255,), anchor="mm")
        cx += w + gap

    # 底部锻火条（渐变横条，圆角）
    bar_w = int(canvas.width * 0.24)
    bar_h = max(int(canvas.width * 0.022), 8)
    bx0 = (canvas.width - bar_w) // 2
    by0 = int(yc + ls * 0.62)
    bar_grad = Image.new("RGBA", (bar_w, bar_h), (0, 0, 0, 0))
    bd = ImageDraw.Draw(bar_grad)
    for x in range(bar_w):
        t = x / bar_w
        bd.line([(x, 0), (x, bar_h)], fill=lerp(accent, accent_dark, t) + (255,))
    bar_mask = Image.new("L", (bar_w, bar_h), 0)
    ImageDraw.Draw(bar_mask).rounded_rectangle([0, 0, bar_w - 1, bar_h - 1],
                                               radius=max(bar_h // 2, 1), fill=255)
    canvas.paste(bar_grad, (bx0, by0), bar_mask)

    return canvas.resize((size, size), Image.LANCZOS)


def make_small(size, accent, accent_dark, bg=(BG_TOP, BG_BOTTOM)):
    """小尺寸简化版：只留 HTML 字母 + 锻火条（无括号）。"""
    ss = 4
    canvas = Image.new("RGBA", (size * ss, size * ss), (0, 0, 0, 0))
    d = ImageDraw.Draw(canvas)
    r = int(230 * canvas.width / S)
    grad = Image.new("RGBA", canvas.size, (0, 0, 0, 0))
    gd = ImageDraw.Draw(grad)
    for y in range(canvas.height):
        t = y / canvas.height
        gd.line([(0, y), (canvas.width, y)], fill=lerp(bg[0], bg[1], t) + (255,))
    mask = Image.new("L", canvas.size, 0)
    ImageDraw.Draw(mask).rounded_rectangle([0, 0, canvas.width - 1, canvas.height - 1],
                                           radius=r, fill=255)
    canvas.paste(grad, (0, 0), mask)

    target = 0.62 * canvas.width
    ls = 200.0
    lf = font(int(ls))
    lw = sum(d.textbbox((0, 0), ch, font=lf)[2] for ch in "HTML") + 3 * int(ls * 0.05)
    ls = int(ls * target / lw)
    lf = font(ls)
    widths = [d.textbbox((0, 0), ch, font=lf)[2] for ch in "HTML"]
    gap = int(ls * 0.05)
    lw = sum(widths) + gap * 3
    x0 = (canvas.width - lw) / 2
    yc = canvas.height / 2 + ls * 0.02
    cx = x0
    for ch, w in zip("HTML", widths):
        d.text((cx + w / 2, yc), ch, font=lf, fill=FG_TEXT + (255,), anchor="mm")
        cx += w + gap

    bar_w = int(canvas.width * 0.28)
    bar_h = max(int(canvas.width * 0.026), 8)
    bx0 = (canvas.width - bar_w) // 2
    by0 = int(yc + ls * 0.66)
    bar_grad = Image.new("RGBA", (bar_w, bar_h), (0, 0, 0, 0))
    bd = ImageDraw.Draw(bar_grad)
    for x in range(bar_w):
        t = x / bar_w
        bd.line([(x, 0), (x, bar_h)], fill=lerp(accent, accent_dark, t) + (255,))
    bar_mask = Image.new("L", (bar_w, bar_h), 0)
    ImageDraw.Draw(bar_mask).rounded_rectangle([0, 0, bar_w - 1, bar_h - 1],
                                               radius=max(bar_h // 2, 1), fill=255)
    canvas.paste(bar_grad, (bx0, by0), bar_mask)
    return canvas.resize((size, size), Image.LANCZOS)


def svg_source(accent_hex, accent_dark_hex, path):
    svg = f'''<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1024 1024" width="256" height="256">
  <defs>
    <linearGradient id="bg" x1="0" y1="0" x2="0" y2="1">
      <stop offset="0" stop-color="#4A57A0"/>
      <stop offset="1" stop-color="#242B52"/>
    </linearGradient>
    <linearGradient id="bar" x1="0" y1="0" x2="1" y2="0">
      <stop offset="0" stop-color="{accent_hex}"/>
      <stop offset="1" stop-color="{accent_dark_hex}"/>
    </linearGradient>
  </defs>
  <rect width="1024" height="1024" rx="230" fill="url(#bg)"/>
  <text x="196" y="508" font-family="'Arial Black', Arial, 'Segoe UI', sans-serif"
        font-size="300" font-weight="900" fill="{accent_hex}">&lt;</text>
  <text x="764" y="508" font-family="'Arial Black', Arial, 'Segoe UI', sans-serif"
        font-size="300" font-weight="900" fill="{accent_hex}">&gt;</text>
  <text x="512" y="512" font-family="'Arial Black', Arial, 'Segoe UI', sans-serif"
        font-size="330" font-weight="900" fill="#F7F9FC" text-anchor="middle"
        letter-spacing="14">HTML</text>
  <rect x="402" y="676" width="220" height="20" rx="10" fill="url(#bar)"/>
</svg>
'''
    with open(path, "w", encoding="utf-8") as fp:
        fp.write(svg)


def main():
    out_dir = os.path.join(ROOT, "assets", "icons")
    ext_dir = os.path.join(ROOT, "extension", "icons")
    ico_path = os.path.join(ROOT, "src", "WebForge.App", "app.ico")
    os.makedirs(out_dir, exist_ok=True)
    os.makedirs(ext_dir, exist_ok=True)

    # 底色变体预览（供对比挑选，不覆盖主图标）
    for name, (top, bot) in BG_VARIANTS.items():
        make_tile(256, ACCENT, ACCENT_DARK, bg=(top, bot)).save(
            os.path.join(out_dir, f"webforge-icon-bg-{name}-256.png"))
    _make_bg_comparison(out_dir)
    print("bg variants done")

    # 预览图（琥珀主方案 + 青蓝备选）
    make_tile(256, ACCENT, ACCENT_DARK).save(os.path.join(out_dir, "webforge-icon-amber-256.png"))
    make_tile(256, ACCENT_CYAN, ACCENT_CYAN_DARK).save(
        os.path.join(out_dir, "webforge-icon-cyan-256.png"))
    make_tile(1024, ACCENT, ACCENT_DARK).save(os.path.join(out_dir, "webforge-icon-1024.png"))
    svg_source("#F2A93B", "#E08A2E", os.path.join(out_dir, "webforge-icon.svg"))

    # ICO：小尺寸用简化版（括号在小尺寸下糊成一团）
    icons = []
    for size in (16, 24, 32, 48):
        icons.append(make_small(size, ACCENT, ACCENT_DARK))
    for size in (64, 128, 256):
        icons.append(make_tile(size, ACCENT, ACCENT_DARK, with_brackets=(size >= 64)))
    _write_ico(ico_path, icons)
    print(f"ICO -> {ico_path} ({len(icons)} sizes)")
    main_ext_icons(ext_dir)


def _make_bg_comparison(out_dir):
    """拼一张底色对比图（旧钢蓝作参照 + 5 变体），带中文标签。"""
    labels = ["旧钢蓝", "暖炭灰", "莫兰迪灰蓝", "深青墨绿", "蔗蓝(当前)", "深棕皮革"]
    tops = [(51, 63, 84)] + [v[0] for v in BG_VARIANTS.values()]
    bots = [(21, 28, 40)] + [v[1] for v in BG_VARIANTS.values()]
    cell, pad, label_h = 256, 20, 44
    w = cell * len(labels) + pad * (len(labels) + 1)
    h = cell + label_h + pad * 2
    sheet = Image.new("RGBA", (w, h), (30, 32, 38, 255))
    d = ImageDraw.Draw(sheet)
    label_font = ImageFont.truetype(r"C:\Windows\Fonts\msyh.ttc", 20)
    for i, (lab, top, bot) in enumerate(zip(labels, tops, bots)):
        x = pad + i * (cell + pad)
        img = make_tile(256, ACCENT, ACCENT_DARK, bg=(top, bot))
        sheet.paste(img, (x, pad), img)
        tw = d.textbbox((0, 0), lab, font=label_font)[2]
        d.text((x + (cell - tw) / 2, pad + cell + 12), lab, font=label_font, fill=(220, 222, 228, 255))
    sheet.save(os.path.join(out_dir, "bg-comparison.png"))


def _write_ico(path, images):
    """手工组装 ICO（PNG 压缩条目，Vista+ 全兼容，含 256px）。"""
    import struct
    import io
    pngs = []
    for im in images:
        buf = io.BytesIO()
        im.save(buf, format="PNG")
        pngs.append(buf.getvalue())
    header = struct.pack("<HHH", 0, 1, len(pngs))
    offset = 6 + 16 * len(pngs)
    entries = b""
    for im, data in zip(images, pngs):
        w, h = im.size
        entries += struct.pack(
            "<BBBBHHII",
            w % 256, h % 256, 0, 0, 1, 32, len(data), offset)
        offset += len(data)
    with open(path, "wb") as fp:
        fp.write(header + entries + b"".join(pngs))


def main_ext_icons(ext_dir):
    make_small(16, ACCENT, ACCENT_DARK).save(os.path.join(ext_dir, "icon-16.png"))
    make_small(48, ACCENT, ACCENT_DARK).save(os.path.join(ext_dir, "icon-48.png"))
    make_tile(128, ACCENT, ACCENT_DARK).save(os.path.join(ext_dir, "icon-128.png"))
    print("extension icons done")


if __name__ == "__main__":
    main()
