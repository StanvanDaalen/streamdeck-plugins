"""Draws the icons of the Chrome extensions and the logo of VPN Control.

    python docs/icons/make-icons.py            writes the SVG sources next to this file, the PNG files
                                               of the extensions in this repository and out/ (all PNGs)
    python docs/icons/make-icons.py --sheet    also a contact sheet, out/sheet.png

Needs Pillow and Microsoft Edge (which turns the SVG into PNG). Every extension icon is one white
glyph on transparent, like the plugin logos: icon*.png with the small S for the extensions page,
toolbar*.png without it for the toolbar. The S is at the top right there: at the bottom right Chrome puts its own
badge on an unpacked extension. All have a thin dark edge that keeps them
visible on a light background and disappears on a dark one. 128 and 48 px share one drawing; 32 and
16 px have drawings of their own, with fewer details and edges on whole pixels.
"""
import math, pathlib, shutil, subprocess, sys, tempfile
from PIL import Image, ImageDraw

HERE = pathlib.Path(__file__).resolve().parent
ROOT = HERE.parent.parent
OUT = HERE / "out"
EDGE = r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"

# The S of all plugin logos (the same path as in F1/sdPlugin/images/plugin.svg).
S = "M28 5H96V17H85V28H28C24 28 22 30 22 33S24 38 28 38H72C89 38 99 50 99 66S88 95 71 95H4V72H71C75 72 77 70 77 66S75 60 71 60H28C11 60 1 50 1 33S12 5 28 5Z"

W = 'fill="none" stroke="#fff" stroke-linecap="round" stroke-linejoin="round"'


def with_s(size, glyph, x, y, scale):
    """The glyph with the S in front of it and a gap around the S."""
    at = f'transform="translate({x} {y}) scale({scale})"'
    return (f'<mask id="cut" maskUnits="userSpaceOnUse" x="0" y="0" width="{size}" height="{size}"><rect width="{size}" height="{size}" fill="#fff"/>'
            f'<path d="{S}" {at} fill="#000" stroke="#000" stroke-width="24" stroke-linejoin="round"/></mask>\n'
            f'<g mask="url(#cut)">{glyph}</g>\n<path d="{S}" {at} fill="#fff"/>')


def svg(size, body):
    return f'<svg xmlns="http://www.w3.org/2000/svg" width="{size}" height="{size}" viewBox="0 0 {size} {size}">\n{body}\n</svg>\n'


def edged(size, body, width):
    """The drawing with a thin dark edge around everything white."""
    return (f'<filter id="edge" filterUnits="userSpaceOnUse" x="0" y="0" width="{size}" height="{size}" color-interpolation-filters="sRGB">'
            f'<feMorphology in="SourceAlpha" operator="dilate" radius="{width}"/><feGaussianBlur stdDeviation="{width*.3:.2f}" result="wide"/>'
            '<feFlood flood-color="#202020"/><feComposite in2="wide" operator="in" result="dark"/>'
            '<feMerge><feMergeNode in="dark"/><feMergeNode in="SourceGraphic"/></feMerge></filter>\n'
            f'<g filter="url(#edge)">{body}</g>')


# At 16 px the S is five by five pixels, with one empty pixel around it.
def with_small_s(glyph):
    return (f'<mask id="cut" maskUnits="userSpaceOnUse" x="0" y="0" width="16" height="16"><path d="M0 0H9V7H16V16H0Z" fill="#fff"/></mask>\n'
            f'<g mask="url(#cut)">{glyph}</g>\n<path d="M10 1H15V2H11V3H15V6H10V5H14V4H10Z" fill="#fff"/>')


def arc(cx, cy, r, deg=46):
    a = math.radians(deg)
    dx, dy = r * math.cos(a), r * math.sin(a)
    return f"M{cx+dx:.2f} {cy-dy:.2f}A{r} {r} 0 0 1 {cx+dx:.2f} {cy+dy:.2f}"


def triangle(x, y, w, h, r):
    """A play triangle with rounded corners, x..x+w wide, y..y+h high."""
    return f'<path d="M{x+r} {y+r*1.5}V{y+h-r*1.5}L{x+w-r*1.6} {y+h/2}Z" fill="#fff" stroke="#fff" stroke-width="{2*r}" stroke-linejoin="round"/>'


def speaker(x, cy, w, h, r):
    """Box and cone, x..x+w wide, h high."""
    x0, x1, x2, t, b = x + r, x + w * .46, x + w - r, h / 2 - r * 1.4, h * .22
    return (f'<path d="M{x0} {cy-b}H{x1}L{x2} {cy-t}V{cy+t}L{x1} {cy+b}H{x0}Z" fill="#fff" stroke="#fff" stroke-width="{2*r}" stroke-linejoin="round"/>')


def shield(x, y, u, pen, check=True):
    """The shield of Art.Shield in VPN/src/Art.cs: a 20 x 20 drawing."""
    c = '<path d="M7 10L9.2 12.2L13.2 7.8"/>' if check else ""
    return (f'<g transform="translate({x} {y}) scale({u})" {W} stroke-width="{pen}"><path d="M10 2L16.5 4.5C17 11 15 15.5 10 18C5 15.5 3 11 3.5 4.5Z"/>{c}</g>')


def screens(x, y, u, pen):
    """Setup: two screens with windows, a 20 x 20 drawing (Art.Logo in Setup/src/Art.cs)."""
    return (f'<g transform="translate({x} {y}) scale({u})"><g {W} stroke-width="{pen}"><rect x="1.5" y="4" width="11" height="12" rx="1.5"/><rect x="14.5" y="4" width="4" height="12" rx="1.5"/></g>'
            '<path d="M3.7 6.2h3v7.6h-3ZM7.6 6.2h2.8v3.4H7.6ZM7.6 10.4h2.8v3.4H7.6Z" fill="#fff"/></g>')


def gauge(x, y, u, pen):
    """PC Stats: a gauge, a 20 x 20 drawing (Art.Logo in PcStats/src/Art.cs)."""
    a, b = math.radians(145), math.radians(35)
    p = [f"{10+7.5*math.cos(t):.2f} {11+7.5*math.sin(t):.2f}" for t in (a, b)]
    return (f'<g transform="translate({x} {y}) scale({u})"><path d="M{p[0]}A7.5 7.5 0 1 1 {p[1]}M10 11.5L13.4 7.4" {W} stroke-width="{pen}"/><circle cx="10" cy="11.5" r="1.8" fill="#fff"/></g>')


def film(x, y, scale, width=6):
    """A film frame with a clock that turns back, as on the Clip key (144 x 144)."""
    return (f'<g transform="translate({x} {y}) scale({scale})"><g {W} stroke-width="{width}"><path d="M62 98H46a11 11 0 0 1-11-11V44a11 11 0 0 1 11-11h40a11 11 0 0 1 11 11v14"/>'
            f'<path d="M47 47v.5M47 65.5v.5M47 84v.5M85 47v.5" stroke-width="{width + 1.5}"/><path d="M75 78a19 19 0 1 1-3 14M72 68l2 11 11-2"/><path d="M91 79v10l7 4" stroke-width="{width - 1}"/></g></g>')


def snapped(x, y, u, pen):
    """The keys of Video Snap: a screen with the video on its left part, as on the icon of the extension (32 x 32)."""
    return (f'<g transform="translate({x} {y}) scale({u})"><rect x="3" y="5" width="26" height="20" rx="3" {W} stroke-width="{pen}"/>'
            f'<path fill-rule="evenodd" d="M3 5H17V25H3ZM7 11V19L13 15Z" fill="#fff"/></g>')


def webcam(x, y, u, pen):
    """Camera Control: a webcam on its foot, a 20 x 20 drawing (Art.Icon in Camera/src/Art.cs)."""
    return (f'<g transform="translate({x} {y}) scale({u})"><path d="M10 14.4V18.2M5.6 18.2H12" {W} stroke-width="{pen}"/>'
            f'<circle cx="10" cy="8" r="6.4" {W} stroke-width="{pen}"/><circle cx="10" cy="8" r="2.6" fill="#fff"/></g>')


def broadcast(x, y, u, pen):
    """OBS Control: a dot with waves on both sides, a 24 x 24 drawing (live in Obs/src/Art.cs)."""
    return (f'<g transform="translate({x} {y}) scale({u})"><circle cx="12" cy="12" r="2.4" fill="#fff"/>'
            f'<path d="M8.2 15.8a5.4 5.4 0 0 1 0-7.6M15.8 8.2a5.4 5.4 0 0 1 0 7.6M5 19a10 10 0 0 1 0-14M19 5a10 10 0 0 1 0 14" {W} stroke-width="{pen}"/></g>')


def calendar(x, y, u, pen):
    """Calendar: a page with clock hands, a 20 x 20 drawing (Art.Logo in Calendar/src/Art.cs)."""
    return (f'<g transform="translate({x} {y}) scale({u})" {W} stroke-width="{pen}"><rect x="2.5" y="4" width="15" height="13.5" rx="2.4"/>'
            '<path d="M6.5 2.2V5.4M13.5 2.2V5.4M2.8 8H17.2M10 10.2V12.9L12.4 14.3"/></g>')


def pull(x, y, u, pen):
    """Pull Requests: two branches and the request as a filled dot, a 20 x 20 drawing (Art.Logo in PullRequests/src/Art.cs)."""
    return (f'<g transform="translate({x} {y}) scale({u})"><g {W} stroke-width="{pen}"><circle cx="5" cy="4.3" r="2.4"/><circle cx="5" cy="15.7" r="2.4"/>'
            '<path d="M5 6.7V13.3M15 12V7.3A3 3 0 0 0 12 4.3H10M12.4 1.7L9.8 4.3L12.4 6.9"/></g><circle cx="15" cy="14.1" r="3.1" fill="#fff"/></g>')


def tray(x, y, u, pen):
    """Plugin Updates: an arrow into a tray, a 20 x 20 drawing (KeyArt in Updates/src/Key.cs)."""
    return f'<g transform="translate({x} {y}) scale({u})" {W} stroke-width="{pen}"><path d="M10 2.5V11.5M6 8L10 12L14 8M3 12.5V16.5H17V12.5"/></g>'


def pages(x, y, u, pen):
    """Pages: one page in front of another, a 24 x 24 drawing."""
    return f'<g transform="translate({x} {y}) scale({u})" {W} stroke-width="{pen}"><path d="M8 4h10a2 2 0 0 1 2 2v10"/><rect x="4" y="8" width="12" height="12" rx="2"/></g>'


def flag(x, y, w, h, cols, rows, wave, line, pole, pole_h):
    """A waving chequered flag on a pole."""
    def p(c, r):
        t = c / cols
        return f"{x+w*t:.2f} {y+h*r/rows-wave*math.sin(t*2*math.pi):.2f}"
    n = 8
    def edge(c0, c1, r):
        return [p(c0 + (c1 - c0) * i / n, r) for i in range(n + 1)]
    cells = "".join("M" + "L".join(edge(c, c + 1, r) + edge(c + 1, c, r + 1)) + "Z" for r in range(rows) for c in range(cols) if (r + c) % 2 == 0)
    rim = "M" + "L".join(edge(0, cols, 0) + edge(cols, 0, rows)) + "Z"
    return (f'<path d="{cells}" fill="#fff"/><path d="{rim}" {W} stroke-width="{line}"/>'
            f'<path d="M{x} {y}V{y+pole_h}" {W} stroke-width="{pole}"/>')


def icons():
    """name -> {pixel size: (drawing size, svg)}"""
    big = {
        "now-playing": triangle(8, 14, 60, 80, 6) + f'<path d="{arc(56,54,35)}{arc(56,54,59)}" {W} stroke-width="11.5"/>',
        "vpn": shield(-9, -1, 6.4, 1.75),
        "video-snap": f'<rect x="12" y="18" width="104" height="82" rx="12" {W} stroke-width="10.5"/>'
                      '<path fill-rule="evenodd" d="M14 20H68V98H14ZM30 42V76L55 59Z" fill="#fff"/>',
        "f1tv-auto-feed": flag(14, 19, 102, 62, 4, 3, 6, 6, 11, 94),
        "volume-booster": speaker(7, 54, 52, 76, 4) + f'<path d="{arc(50,54,32,43)}{arc(50,54,56,40)}" {W} stroke-width="11.5"/>'
                          f'<path d="M15 113H100" {W} stroke-width="14"/>',
    }
    mid = {
        "now-playing": triangle(2, 3, 15, 20, 1.4) + f'<path d="{arc(14,13,9,42)}{arc(14,13,15,42)}" {W} stroke-width="2.8"/>',
        "vpn": shield(-2.4, -.4, 1.62, 1.8),
        "video-snap": f'<rect x="3" y="5" width="26" height="20" rx="3" {W} stroke-width="2"/>'
                      '<path fill-rule="evenodd" d="M3 5H17V25H3ZM7 11V19L13 15Z" fill="#fff"/>',
        "f1tv-auto-feed": flag(3.5, 5, 25, 15, 4, 3, 1.4, 1.4, 2.8, 24.5),
        "volume-booster": speaker(2, 11, 13, 19, 1) + f'<path d="{arc(12.5,11,8,42)}{arc(12.5,11,14,38)}" {W} stroke-width="2.8"/>'
                          f'<path d="M4 27.5H25" {W} stroke-width="3"/>',
    }
    small = {
        "now-playing": triangle(1, 2, 8, 11, .5) + f'<path d="{arc(4.5,7.5,8.6,42)}" {W} stroke-width="1.8"/>',
        "vpn": '<path fill-rule="evenodd" d="M7 1L13 3C13.5 8.5 11.4 12.6 7 15C2.6 12.6 .5 8.5 1 3ZM3.4 7L6.4 10L11 4.8L9.9 3.8L6.3 7.8L4.5 6Z" fill="#fff"/>',
        "video-snap": '<path fill-rule="evenodd" d="M2 2H14L15 3V11L14 12H2L1 11V3ZM9 3V11H14V3ZM3 4.5V9.5L7 7Z" fill="#fff"/>',
        "f1tv-auto-feed": '<path d="M1 1H2V15H1ZM2 2H5V5H2ZM8 2H11V5H8ZM5 5H8V8H5ZM11 5H14V8H11ZM2 8H5V11H2Z" fill="#fff"/>',
        "volume-booster": '<path d="M1 4H3.5L7 1V11L3.5 8H1Z" fill="#fff"/>' + f'<path d="{arc(4.5,6,6,42)}" {W} stroke-width="1.7"/>'
                          '<path d="M1 13H9V15H1Z" fill="#fff"/>',
    }
    # The toolbar: the same glyphs without the S, in the middle and complete.
    bar = {
        "now-playing": triangle(1, 2, 8, 12, .5) + f'<path d="{arc(4.5,8,8.8,42)}" {W} stroke-width="1.8"/>',
        "vpn": f'<g transform="translate(1 0)">{small["vpn"]}</g>',
        # Taller than a real screen: a wide, low shape looks smaller than its neighbours.
        "video-snap": '<path fill-rule="evenodd" d="M2 1H14L15 2V14L14 15H2L1 14V2ZM9 3V13H13V3ZM3 5V11L7.5 8Z" fill="#fff"/>',
        "f1tv-auto-feed": '<path d="M1 1H2V15H1ZM2 2H5V5H2ZM8 2H11V5H8ZM5 5H8V8H5ZM11 5H14V8H11ZM2 8H5V11H2ZM8 8H11V11H8Z" fill="#fff"/>',
        "volume-booster": '<path d="M1 4H3.5L7 1V11L3.5 8H1Z" fill="#fff"/>' + f'<path d="{arc(4.5,6,7,42)}" {W} stroke-width="1.8"/>'
                          '<path d="M1 13H15V15H1Z" fill="#fff"/>',
    }
    shift = {"now-playing": (0, 3), "vpn": (1.9, 0)}
    bar32 = {**mid, "video-snap": f'<rect x="2.5" y="3.5" width="27" height="25" rx="3.5" {W} stroke-width="3"/>'
                                  '<path fill-rule="evenodd" d="M3 4H17V28H3ZM6 10V22L14 16Z" fill="#fff"/>'}
    # Below the S: how far each glyph moves down at 128, 32 and 16 px.
    down = {"now-playing": (18, 5, 2), "vpn": (0, 0, 0), "video-snap": (12, 3, 2), "f1tv-auto-feed": (6, 0, 0), "volume-booster": (0, 0, 0)}
    small["f1tv-auto-feed"] = '<path d="M1 1H2V15H1ZM2 3H5V6H2ZM8 3H11V6H8ZM5 6H8V9H5ZM11 6H14V9H11ZM2 9H5V12H2ZM8 9H11V12H8Z" fill="#fff"/>'

    def moved(name, glyph, i):
        return f'<g transform="translate(0 {down[name][i]})">{glyph}</g>'

    result = {}
    for name in big:
        master = svg(128, edged(128, with_s(128, moved(name, big[name], 0), 87, 4, .35), 3))
        result[name] = {128: (128, master), 48: (128, master),
                        32: (32, svg(32, edged(32, with_s(32, moved(name, mid[name], 1), 21, .5, .1), .8))),
                        16: (16, svg(16, edged(16, with_small_s(moved(name, small[name], 2)), .8))),
                        "toolbar32": (32, svg(32, edged(32, '<g transform="translate({} {})">'.format(*shift.get(name, (0, 0))) + bar32[name] + "</g>", .8))),
                        "toolbar16": (16, svg(16, edged(16, bar[name], .8)))}
    return result


def logos():
    """The plugin and category logos of VPN Control, Setup, PC Stats and Camera Control: the S where the other plugins have it."""
    plugin = svg(256, with_s(256, shield(30, 21, 9.6, 1.9), 180, 181, .6))
    category = svg(56, with_s(56, shield(-1.5, -1.5, 2.8, 1.8), 40, 40, .152))
    return {"vpn-plugin": plugin, "vpn-category": category,
            "setup-plugin": svg(256, with_s(256, screens(8, 3, 11.8, 1.5), 180, 181, .6)), "setup-category": svg(56, with_s(56, screens(-2, -3.5, 2.95, 1.6), 40, 40, .152)),
            "pc-stats-plugin": svg(256, with_s(256, gauge(6, -6, 11.8, 1.9), 180, 181, .6)), "pc-stats-category": svg(56, with_s(56, gauge(-2.5, -6, 2.95, 1.9), 40, 40, .152)),
            "camera-plugin": svg(256, with_s(256, webcam(6, 4, 11.8, 1.8), 180, 181, .6)), "camera-category": svg(56, with_s(56, webcam(-2.5, -3, 2.95, 1.9), 40, 40, .152)),
            "clipper-plugin": svg(256, with_s(256, film(-14, -8, 1.72), 180, 181, .6)), "clipper-category": svg(56, with_s(56, film(-7.5, -6, .43, 6.6), 40, 40, .152)),
            "video-snap-plugin": svg(256, with_s(256, snapped(-6, 5, 7.6, 2), 180, 181, .6)), "video-snap-category": svg(56, with_s(56, snapped(-3.5, -1, 1.85, 2.1), 40, 40, .152)),
            "obs-plugin": svg(256, with_s(256, broadcast(8, 0, 9.6, 1.9), 180, 181, .6)), "obs-category": svg(56, with_s(56, broadcast(-2.4, -3, 2.45, 2), 40, 40, .152)),
            "calendar-plugin": svg(256, with_s(256, calendar(6, 0, 11.8, 1.7), 180, 181, .6)), "calendar-category": svg(56, with_s(56, calendar(-2.5, -4, 2.95, 1.8), 40, 40, .152)),
            "pull-requests-plugin": svg(256, with_s(256, pull(6, -6, 11, 1.9), 180, 181, .6)), "pull-requests-category": svg(56, with_s(56, pull(-2, -3, 2.6, 2), 40, 40, .152)),
            "updates-plugin": svg(256, with_s(256, tray(4, -6, 11.8, 1.9), 180, 181, .6)), "updates-category": svg(56, with_s(56, tray(-2.5, -4, 2.95, 1.9), 40, 40, .152)),
            "pages-plugin": svg(256, with_s(256, pages(-22, -22, 11.5, 1.9), 180, 181, .6)),
            # The extension of Setup has no button in the toolbar, only an icon on the extensions page.
            "setup": svg(128, edged(128, with_s(128, screens(-7, 7, 6.6, 1.6), 87, 4, .35), 3))}


def render(jobs):
    """[(svg, drawing size, pixel size)] -> images, all in one page of Edge. Drawn 8x too large, then
    averaged: whole pixels stay whole and it does not depend on the scale of the screen."""
    width, html, boxes, x, y, row = 4096, [], [], 0, 0, 0
    for i, (text, size, px) in enumerate(jobs):
        side = px * (8 if px <= 128 else 2)
        if x + side > width:
            x, y, row = 0, y + row, 0
        text = text.replace(f'width="{size}" height="{size}" viewBox', f'style="position:absolute;left:{x}px;top:{y}px" width="{side}" height="{side}" viewBox', 1)
        for name in ("cut", "edge"):   # ids are shared by the whole page
            text = text.replace(f'id="{name}"', f'id="{name}{i}"').replace(f"url(#{name})", f"url(#{name}{i})")
        html.append(text)
        boxes.append((x, y, x + side, y + side))
        x, row = x + side, max(row, side)
    with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as tmp:
        tmp = pathlib.Path(tmp)
        (tmp / "p.html").write_text('<body style="margin:0;overflow:hidden">' + "".join(html), encoding="utf-8")
        subprocess.run([EDGE, "--headless", "--disable-gpu", "--hide-scrollbars", "--force-device-scale-factor=1", "--default-background-color=00000000",
                        f"--user-data-dir={tmp/'profile'}", f"--window-size={width},{y+row}", f"--screenshot={tmp/'p.png'}", (tmp / "p.html").as_uri()],
                       check=True, capture_output=True, timeout=60)
        page = Image.open(tmp / "p.png").convert("RGBA")
    assert page.size == (width, y + row), page.size
    return [page.crop(box).convert("RGBa").resize((px, px), Image.BOX).convert("RGBA") for box, (_, _, px) in zip(boxes, jobs)]


def sheet(all_icons):
    pad, rows = 24, []
    names = list(all_icons)
    refs = ["VolumeLauncher", "Scarlett", "Monitor", "Discord", "ConsoleAudioDial", "Hue", "DialStack", "VPN"]
    width, block = 1130, 5 * 144 + 190
    img = Image.new("RGB", (width, block * 2), "white")
    d = ImageDraw.Draw(img)
    for half, (bg, fg) in enumerate([("#dfe3e8", "#202020"), ("#2b2c2f", "#e8e8e8")]):
        top = half * block
        d.rectangle((0, top, width, top + block), fill=bg)
        for i, n in enumerate(names):
            y = top + 12 + i * 144
            d.text((12, y + 56), n, fill=fg)
            x = 130
            for px in (128, 48, 32, 16):
                im = all_icons[n][px]
                img.paste(im, (x, y + (128 - px) // 2), im)
                x += px + pad
            for px in ("toolbar32", "toolbar16"):   # the toolbar: real size, and enlarged to check the pixels
                im = all_icons[n][px]
                img.paste(im, (x, y + (128 - im.width) // 2), im); x += im.width + 12
                im = im.resize((128 * 1, 128 * 1), Image.NEAREST)
                img.paste(im, (x, y), im); x += 128 + pad
            im = all_icons[n]["toolbar32"].resize((24, 24), Image.LANCZOS)   # the toolbar on a screen at 150%
            img.paste(im, (x, y + 52), im)
        for i, r in enumerate(refs):
            for name, x, y, px in (("plugin@2x", 12, 734, 128), ("category@2x", 100, 866, 28)):
                im = Image.open(ROOT / r / "sdPlugin/images" / f"{name}.png").convert("RGBA").resize((px, px), Image.LANCZOS)
                box = Image.new("RGB", (px, px), "#1c1c1e"); box.paste(im, (0, 0), im)
                img.paste(box, (12 + i * 138 + (x - 12 if px == 28 else 0), top + y))
    img.save(OUT / "sheet.png")


def main():
    OUT.mkdir(exist_ok=True)
    drawn = icons()
    jobs, keys = [], []
    for name, sizes in drawn.items():
        for px, (size, text) in sizes.items():
            jobs.append((text, size, size if isinstance(px, str) else px)); keys.append((name, px))
            if px != 48:
                (HERE / (f"{name}.svg" if px == 128 else f"{name}-{px}.svg")).write_text(text, encoding="utf-8", newline="\n")
    for name, text in logos().items():
        (HERE / f"{name}.svg").write_text(text, encoding="utf-8", newline="\n")
        size = 256 if name.endswith("-plugin") else 56 if name.endswith("-category") else 128
        for px in {56: (28, 56), 256: (256, 512), 128: (16, 32, 48, 128)}[size]:
            jobs.append((text, size, px)); keys.append((name, px))
    done = {n: {} for n, _ in keys}
    for (name, px), image in zip(keys, render(jobs)):
        done[name][px] = image
    for name in drawn:
        (OUT / name).mkdir(exist_ok=True)
        for px in (16, 32, 48, 128):
            done[name][px].save(OUT / name / f"icon{px}.png", optimize=True)
        for px in ("toolbar16", "toolbar32"):
            done[name][px].save(OUT / name / f"{px}.png", optimize=True)
    for name, folder in (("now-playing", "VolumeLauncher/sdPlugin/chrome-extension/icons"), ("vpn", "VPN/sdPlugin/chrome-extension/icons"), ("video-snap", "VideoSnap/extension")):
        (ROOT / folder).mkdir(exist_ok=True)
        for file in ("icon16", "icon32", "icon48", "icon128", "toolbar16", "toolbar32"):
            shutil.copy(OUT / name / f"{file}.png", ROOT / folder)
    for logo, project in (("vpn", "VPN"), ("setup", "Setup"), ("pc-stats", "PcStats"), ("camera", "Camera"), ("clipper", "Clipper"), ("video-snap", "VideoSnapKeys"), ("obs", "Obs"), ("calendar", "Calendar"), ("pull-requests", "PullRequests"), ("updates", "Updates")):
        images = ROOT / project / "sdPlugin/images"
        for name, small, large in (("plugin", 256, 512), ("category", 28, 56)):
            done[f"{logo}-{name}"][small].save(images / f"{name}.png", optimize=True)
            done[f"{logo}-{name}"][large].save(images / f"{name}@2x.png", optimize=True)
    done["pages-plugin"][256].save(ROOT / "Pages/sdPlugin/images/plugin.png", optimize=True)
    # Beside the other files: Chrome.Sync of Setup copies no folders.
    for px in (16, 32, 48, 128):
        done["setup"][px].save(ROOT / f"Setup/sdPlugin/chrome-extension/icon{px}.png", optimize=True)
    if "--sheet" in sys.argv:
        sheet({n: done[n] for n in drawn})


if __name__ == "__main__":
    main()
