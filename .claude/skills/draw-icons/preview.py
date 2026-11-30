"""Render candidate Phosphor glyphs as a review page, then optionally screenshot it.

Usage:
  python3 -I .claude/skills/draw-icons/preview.py ASSETS OUT.html [name ...]
  python3 -I .claude/skills/draw-icons/preview.py ASSETS OUT.html --shot OUT.png [name ...]

ASSETS is the unpacked package's assets folder (package/assets). Names are Phosphor's kebab-case names. Each glyph
appears in its duotone weight at 96, 48, 24 and 16 pixels, in its fill weight at 22 pixels on a filled node as the
relations map draws it, and in its regular weight at 24 pixels, in a light and a dark theme.
"""
import base64, pathlib, re, subprocess, sys


def svg(assets, name, weight, size):
    file = assets / weight / (f"{name}.svg" if weight == "regular" else f"{name}-{weight}.svg")
    if not file.exists():
        sys.exit(f"Not in Phosphor's {weight} weight: {name}")
    inner = re.sub(r"^<svg[^>]*>|</svg>$", "", file.read_text().strip())
    return f'<svg viewBox="0 0 256 256" style="width:{size}px;height:{size}px" fill="currentColor">{inner}</svg>'


def card(assets, name):
    sizes = "".join(svg(assets, name, "duotone", s) for s in (96, 48, 24, 16))
    node = f'<span class="node">{svg(assets, name, "fill", 22)}</span>'
    line = svg(assets, name, "regular", 24)
    return f'<figure><div class="row">{sizes}{node}{line}</div><figcaption>{name}</figcaption></figure>'


def page(assets, names):
    cards = "".join(card(assets, n) for n in names)
    themes = "".join(f'<section class="{t}">{cards}</section>' for t in ("light", "dark"))
    return f"""<!doctype html><meta charset="utf-8"><title>Phosphor candidates</title><style>
body{{margin:0;font:12px system-ui,sans-serif}}
section{{display:flex;flex-wrap:wrap;gap:8px;padding:12px}}
.light{{background:#fafafa;color:#512BD4}} .dark{{background:#141414;color:#A592EA}}
figure{{margin:0;padding:8px;border:1px solid #8884;border-radius:8px}}
.row{{display:flex;gap:10px;align-items:center}}
.node{{display:inline-flex;padding:3px;border-radius:6px;background:currentColor}}
.light .node svg{{color:#fff}} .dark .node svg{{color:#141414}}
figcaption{{margin-top:4px;color:#888}}
</style>{themes}"""


def shoot(html, png):
    # playwright-cli refuses file: URLs, so the page goes in as a data URL. Its own browser session, opened and
    # closed here: a session left from an earlier run may be gone.
    data = "data:text/html;base64," + base64.b64encode(html.read_bytes()).decode()
    subprocess.run(["playwright-cli", "-s=glyphs", "open"], capture_output=True)
    try:
        for args in (["resize", "1400", "900"], ["goto", data], ["screenshot", "--full-page", f"--filename={png.resolve()}"]):
            subprocess.run(["playwright-cli", "-s=glyphs", *args], check=True, capture_output=True)
    finally:
        subprocess.run(["playwright-cli", "-s=glyphs", "close"], capture_output=True)


if __name__ == "__main__":
    args = sys.argv[1:]
    if len(args) < 2:
        sys.exit(__doc__)
    assets, out = pathlib.Path(args.pop(0)), pathlib.Path(args.pop(0))
    png = None
    if args[:1] == ["--shot"]:
        png = pathlib.Path(args[1])
        args = args[2:]
    if not args:
        sys.exit("Name at least one glyph.")
    out.write_text(page(assets, args))
    if png:
        shoot(out, png)
        print(png)
    else:
        print(out)
