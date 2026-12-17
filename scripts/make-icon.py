# -*- coding: utf-8 -*-
"""
WebForge 图标构建脚本 — 瓷白朱印（Porcelain & Vermilion）
以 1024px 透明底主稿 assets/icons/webforge-icon-1024.png 为源，
输出多尺寸 Windows ICO、浏览器扩展图标、README/预览 PNG 与配套 SVG 徽标。

输出:
  assets/icons/webforge-icon-1024.png  主源稿（透明圆角瓷白朱印）
  assets/icons/webforge-icon-256.png   256px 预览
  assets/icons/webforge-icon-128.png   128px README 图标
  assets/icons/webforge-icon.svg       标题栏/矢量简版 SVG
  src/WebForge.App/app.ico             多尺寸 ICO (16/24/32/48/64/128/256)
  extension/icons/icon-16/48/128.png   浏览器扩展图标
"""
import io
import os
import struct
from PIL import Image, ImageFilter

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))

SVG_MARK = """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64" width="64" height="64" fill="none">
  <defs>
    <linearGradient id="wf-tile" x1="6" y1="4" x2="58" y2="60" gradientUnits="userSpaceOnUse">
      <stop offset="0%" stop-color="#FCF9F2"/>
      <stop offset="100%" stop-color="#EAE1D2"/>
    </linearGradient>
    <linearGradient id="wf-ribbon" x1="37" y1="14" x2="47" y2="38" gradientUnits="userSpaceOnUse">
      <stop offset="0%" stop-color="#EC5236"/>
      <stop offset="100%" stop-color="#B92718"/>
    </linearGradient>
  </defs>
  <rect x="2" y="2" width="60" height="60" rx="14" fill="url(#wf-tile)" stroke="#D9CEBC" stroke-width="1.5"/>
  <path d="M13 21.5C13 19.6 14.5 18.2 16.4 18.5L29.5 21C30.9 21.3 32 22.4 32 23.8V45.5C32 45.5 24.5 42.6 15.8 43.4C14.2 43.6 13 42.3 13 40.7V21.5Z"
        fill="#FFFFFF" stroke="#D2C7B5" stroke-width="1.4" stroke-linejoin="round"/>
  <path d="M51 21.5C51 19.6 49.5 18.2 47.6 18.5L34.5 21C33.1 21.3 32 22.4 32 23.8V45.5C32 45.5 39.5 42.6 48.2 43.4C49.8 43.6 51 42.3 51 40.7V21.5Z"
        fill="#FBF8F1" stroke="#D2C7B5" stroke-width="1.4" stroke-linejoin="round"/>
  <path d="M37.5 15.5H45C46.1 15.5 47 16.4 47 17.5V35.2C47 36.1 45.9 36.6 45.2 36L41.25 32.7L37.3 36C36.6 36.6 35.5 36.1 35.5 35.2V17.5C35.5 16.4 36.4 15.5 37.5 15.5Z"
        fill="url(#wf-ribbon)"/>
</svg>
"""


def resize_crisp(master: Image.Image, size: int) -> Image.Image:
    """高质量缩放到目标尺寸；小尺寸（<=48px）轻微锐化保持任务栏边缘利落。"""
    img = master.resize((size, size), Image.LANCZOS)
    if size <= 48:
        r, g, b, a = img.split()
        rgb = Image.merge("RGB", (r, g, b))
        amount = 65 if size <= 24 else 40
        rgb = rgb.filter(ImageFilter.UnsharpMask(radius=0.8, percent=amount, threshold=2))
        r2, g2, b2 = rgb.split()
        img = Image.merge("RGBA", (r2, g2, b2, a))
    return img


def write_ico(path: str, images: list[Image.Image]):
    """组装多尺寸 PNG 压缩条目 ICO（Vista+ 全兼容，含 256px）。"""
    pngs = []
    for im in images:
        buf = io.BytesIO()
        im.save(buf, format="PNG", optimize=True)
        pngs.append(buf.getvalue())
    header = struct.pack("<HHH", 0, 1, len(pngs))
    offset = 6 + 16 * len(pngs)
    entries = b""
    for im, data in zip(images, pngs):
        w, h = im.size
        entries += struct.pack(
            "<BBBBHHII",
            w % 256, h % 256, 0, 0, 1, 32, len(data), offset
        )
        offset += len(data)
    with open(path, "wb") as fp:
        fp.write(header + entries + b"".join(pngs))


def main():
    out_dir = os.path.join(ROOT, "assets", "icons")
    ext_dir = os.path.join(ROOT, "extension", "icons")
    ico_path = os.path.join(ROOT, "src", "WebForge.App", "app.ico")
    master_path = os.path.join(out_dir, "webforge-icon-1024.png")

    os.makedirs(out_dir, exist_ok=True)
    os.makedirs(ext_dir, exist_ok=True)

    master = Image.open(master_path).convert("RGBA")

    # 预览 & README PNG
    resize_crisp(master, 256).save(os.path.join(out_dir, "webforge-icon-256.png"), optimize=True)
    resize_crisp(master, 128).save(os.path.join(out_dir, "webforge-icon-128.png"), optimize=True)

    # 配套矢量简版 SVG
    with open(os.path.join(out_dir, "webforge-icon.svg"), "w", encoding="utf-8") as fp:
        fp.write(SVG_MARK)

    # 多尺寸 Windows ICO
    sizes = (16, 24, 32, 48, 64, 128, 256)
    icons = [resize_crisp(master, s) for s in sizes]
    write_ico(ico_path, icons)
    print(f"ICO -> {ico_path} ({len(icons)} sizes: {sizes})")

    # 浏览器扩展图标
    for s in (16, 48, 128):
        resize_crisp(master, s).save(os.path.join(ext_dir, f"icon-{s}.png"), optimize=True)
    print("extension icons done")


if __name__ == "__main__":
    main()
