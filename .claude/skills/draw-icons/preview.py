"""Render the glyphs in LembosGlyphs.cs as a review page, then optionally screenshot it.

Usage:
  python3 -I .claude/skills/draw-icons/preview.py OUT.html [Name ...]
  python3 -I .claude/skills/draw-icons/preview.py OUT.html --shot OUT.png [Name ...]

With names, only those glyphs (and nothing else) are drawn, large, beside their neighbours. Without names, every glyph
is drawn. Each glyph appears at 96, 48, 24 and 16 pixels in its duotone weight, at 22 pixels in its bold weight on a
filled node, and as a silhouette at full strength and at the 10% the module panel uses, in a light and a dark theme.

The weights below mirror the Glyph record at the end of LembosGlyphs.cs. Change them together.
"""
import base64, pathlib, re, subprocess, sys

ROOT = pathlib.Path(__file__).resolve().parents[3]
SOURCE = ROOT / "src/Shared/Lembos.Components/Icons/LembosGlyphs.cs"
PEN = 'fill="none" stroke="currentColor" stroke-linecap="round" stroke-linejoin="round"'

def duotone(shape, lines): return f'<g fill="currentColor" opacity="0.2">{shape}</g><g {PEN} stroke-width="1.5">{lines}</g>'
def bold(shape, lines): return f'<g fill="currentColor" opacity="0.45">{shape}</g><g {PEN} stroke-width="2">{lines}</g>'
def silhouette(shape, lines): return f'<g fill="currentColor" opacity="0.4">{shape}</g><g {PEN} stroke-width="1.8">{lines}</g>'

def glyphs():
    text = SOURCE.read_text()
    pattern = re.compile(r'public static readonly Glyph (\w+) = new\(\s*"""(.*?)""",\s*"""(.*?)"""\);', re.S)
    return {name: (shape, lines) for name, shape, lines in pattern.findall(text)}

def svg(markup, size, extra=""):
    return f'<svg viewBox="0 0 24 24" style="width:{size}px;height:{size}px;{extra}">{markup}</svg>'

def card(name, shape, lines):
    sizes = "".join(svg(duotone(shape, lines), s) for s in (96, 48, 24, 16))
    node = f'<span class="node">{svg(bold(shape, lines), 22)}</span>'
    marks = svg(silhouette(shape, lines), 64) + svg(silhouette(shape, lines), 64, "opacity:.1")
    return f'<figure><div class="row">{sizes}{node}{marks}</div><figcaption>{name}</figcaption></figure>'

def page(selected):
    every = glyphs()
    missing = [n for n in selected if n not in every]
    if missing:
        sys.exit(f"Not in LembosGlyphs.cs: {', '.join(missing)}")
    chosen = {n: every[n] for n in (selected or every)}
    cards = "".join(card(n, *g) for n, g in chosen.items())
    themes = "".join(f'<section class="{t}">{cards}</section>' for t in ("light", "dark"))
    return f"""<!doctype html><meta charset="utf-8"><title>Lembos glyphs</title><style>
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
    # playwright-cli refuses file: URLs, so the page goes in as a data URL.
    data = "data:text/html;base64," + base64.b64encode(html.read_bytes()).decode()
    for args in (["resize", "1400", "900"], ["goto", data], ["screenshot", "--full-page", f"--filename={png.resolve()}"]):
        subprocess.run(["playwright-cli", "-s=glyphs", *args], check=True, capture_output=True)

if __name__ == "__main__":
    args = sys.argv[1:]
    if not args:
        sys.exit(__doc__)
    out = pathlib.Path(args.pop(0))
    png = None
    if args[:1] == ["--shot"]:
        png = pathlib.Path(args[1])
        args = args[2:]
    out.write_text(page(args))
    if png:
        shoot(out, png)
        print(png)
    else:
        print(out)
