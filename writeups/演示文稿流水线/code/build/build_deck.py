"""Build 'Love and Art in Assassin's Creed Unity' (8 slides + sources).

python -I build_deck.py  ->  build/deck_raw.pptx  (animations + font embedding are added by animate.ps1)

Shape naming used by animate.ps1:
  A<nn>_...      auto entrance (fade), group nn, after the slide transition
  A<nn>_..._r    same, plus a small rise
  C<nn>_...      entrance on click
"""
import os
import sys
from PIL import Image, ImageChops
from pptx import Presentation
from pptx.util import Inches, Pt, Emu
from pptx.dml.color import RGBColor
from pptx.enum.text import PP_ALIGN, MSO_ANCHOR, MSO_AUTO_SIZE
from pptx.enum.shapes import MSO_SHAPE, MSO_CONNECTOR
from pptx.oxml.ns import qn
from lxml import etree

sys.stdout.reconfigure(encoding="utf-8")
HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
SRC = os.path.join(ROOT, "素材")
ASSETS = os.path.join(HERE, "assets")
os.makedirs(ASSETS, exist_ok=True)

# ---------------------------------------------------------------- palette / type
INK = "0E1116"
INK2 = "181C24"
LINE = "343A46"
PARCH = "EDE4D3"
MUTED = "A39B8D"
ROUGE = "D0473E"      # Élise red, readable on INK
ROUGE_DEEP = "9E1F27"
GOLD = "C9A45C"
BLEU = "8FA8D8"       # Arno blue, readable on INK
SERIF = "Bodoni MT"
SANS = "Segoe UI"
SANS_SB = "Segoe UI Semibold"

SW, SH = 13.333, 7.5
LX = 0.6                 # left margin
RX = SW - 0.6            # right edge


def rgb(h):
    return tuple(int(h[i:i + 2], 16) for i in (0, 2, 4))


# ---------------------------------------------------------------- images
def src(*p):
    return os.path.join(SRC, *p)


def prep(path, w_in, h_in, name, focus=(0.5, 0.5), zoom=1.0, box=(0, 0, 1, 1), mode="cover",
         grads=(), dpi=165, maxw=2200):
    """Crop to the box aspect around focus (fractions of the full image), add baked gradients."""
    im = Image.open(path).convert("RGB")
    W, H = im.size
    a = w_in / h_in
    bx0, by0, bx1, by1 = box[0] * W, box[1] * H, box[2] * W, box[3] * H
    rw, rh = bx1 - bx0, by1 - by0
    if mode == "cover":
        if rw / rh > a:
            ch = rh; cw = ch * a
        else:
            cw = rw; ch = cw / a
        cw /= zoom; ch /= zoom
        cx = min(max(focus[0] * W, bx0 + cw / 2), bx1 - cw / 2)
        cy = min(max(focus[1] * H, by0 + ch / 2), by1 - ch / 2)
        im = im.crop((int(cx - cw / 2), int(cy - ch / 2), int(cx + cw / 2), int(cy + ch / 2)))
    else:  # contain on a background sampled from the corners
        im = im.crop((int(bx0), int(by0), int(bx1), int(by1)))
        px = [im.getpixel((2, 2)), im.getpixel((im.width - 3, 2)),
              im.getpixel((2, im.height - 3)), im.getpixel((im.width - 3, im.height - 3))]
        bg = tuple(sum(c[i] for c in px) // 4 for i in range(3))
        if im.width / im.height > a:
            nw = im.width; nh = int(nw / a)
        else:
            nh = im.height; nw = int(nh * a)
        nw, nh = int(nw * 1.06), int(nh * 1.06)
        canvas = Image.new("RGB", (nw, nh), bg)
        canvas.paste(im, ((nw - im.width) // 2, (nh - im.height) // 2))
        im = canvas
    tw = min(maxw, int(w_in * dpi))
    th = int(tw / a)
    im = im.resize((tw, th), Image.LANCZOS)
    if grads:
        mask = Image.new("L", im.size, 0)
        for side, extent, a0, a1, color in grads:
            n = max(2, int((im.width if side in ("left", "right") else im.height) * extent))
            vals = []
            for i in range(n):
                t = i / (n - 1)
                t = t * t * (3 - 2 * t)  # smoothstep
                vals.append(int(255 * (a0 + (a1 - a0) * t)))
            if side in ("left", "right"):
                strip = Image.new("L", (n, 1)); strip.putdata(vals if side == "left" else vals[::-1])
                strip = strip.resize((n, im.height))
                m = Image.new("L", im.size, 0)
                m.paste(strip, (0 if side == "left" else im.width - n, 0))
            else:
                strip = Image.new("L", (1, n)); strip.putdata(vals if side == "top" else vals[::-1])
                strip = strip.resize((im.width, n))
                m = Image.new("L", im.size, 0)
                m.paste(strip, (0, 0 if side == "top" else im.height - n))
            mask = ImageChops.lighter(mask, m)
        im = Image.composite(Image.new("RGB", im.size, rgb(INK)), im, mask)
    out = os.path.join(ASSETS, name + ".jpg")
    im.save(out, "JPEG", quality=88, optimize=True)
    return out


# ---------------------------------------------------------------- pptx helpers
prs = Presentation()
prs.slide_width = Inches(SW)
prs.slide_height = Inches(SH)
BLANK = prs.slide_layouts[6]


def new_slide():
    s = prs.slides.add_slide(BLANK)
    bg = s.background.fill
    bg.solid()
    bg.fore_color.rgb = RGBColor.from_string(INK)
    return s


def shape_rect(s, x, y, w, h, fill=None, alpha=None, line=None, line_w=0.75, kind=MSO_SHAPE.RECTANGLE, name=None):
    sh = s.shapes.add_shape(kind, Inches(x), Inches(y), Inches(w), Inches(h))
    if fill:
        sh.fill.solid()
        sh.fill.fore_color.rgb = RGBColor.from_string(fill)
        if alpha is not None:
            clr = sh.fill._xPr.find(qn("a:solidFill")).find(qn("a:srgbClr"))
            etree.SubElement(clr, qn("a:alpha")).set("val", str(int(alpha * 100000)))
    else:
        sh.fill.background()
    if line:
        sh.line.color.rgb = RGBColor.from_string(line)
        sh.line.width = Pt(line_w)
    else:
        sh.line.fill.background()
    sh.shadow.inherit = False
    if name:
        sh.name = name
    return sh


def text(s, x, y, w, h, paras, name=None, anchor="top", wrap=True):
    """paras: list of (runs, opts); runs: list of (text, style) or a str; style keys:
    font,size,color,bold,italic,spc ; opts keys: align, after, before, line"""
    tb = s.shapes.add_textbox(Inches(x), Inches(y), Inches(w), Inches(h))
    tf = tb.text_frame
    tf.word_wrap = wrap
    tf.auto_size = MSO_AUTO_SIZE.NONE
    tf.margin_left = tf.margin_right = tf.margin_top = tf.margin_bottom = 0
    tf.vertical_anchor = {"top": MSO_ANCHOR.TOP, "middle": MSO_ANCHOR.MIDDLE, "bottom": MSO_ANCHOR.BOTTOM}[anchor]
    for i, (runs, opts) in enumerate(paras):
        p = tf.paragraphs[0] if i == 0 else tf.add_paragraph()
        p.alignment = {"l": PP_ALIGN.LEFT, "c": PP_ALIGN.CENTER, "r": PP_ALIGN.RIGHT}[opts.get("align", "l")]
        if "after" in opts:
            p.space_after = Pt(opts["after"])
        if "before" in opts:
            p.space_before = Pt(opts["before"])
        if "line" in opts:
            p.line_spacing = opts["line"]
        if isinstance(runs, tuple) and len(runs) == 2 and isinstance(runs[0], str):
            runs = [runs]
        for t, st in runs:
            r = p.add_run()
            r.text = t
            f = r.font
            f.name = st.get("font", SANS)
            f.size = Pt(st.get("size", 18))
            f.color.rgb = RGBColor.from_string(st.get("color", PARCH))
            f.bold = st.get("bold", False)
            f.italic = st.get("italic", False)
            rpr = r._r.get_or_add_rPr()
            if st.get("spc"):
                rpr.set("spc", str(int(st["spc"] * 100)))
    if name:
        tb.name = name
    return tb


def pic(s, path, x, y, w, h, name=None, line=None, line_w=1.0):
    p = s.shapes.add_picture(path, Inches(x), Inches(y), Inches(w), Inches(h))
    if line:
        p.line.color.rgb = RGBColor.from_string(line)
        p.line.width = Pt(line_w)
    if name:
        p.name = name
    return p


def S(**kw):
    return kw


def kicker(s, t, color, x=LX, y=0.52, w=8.0, name=None):
    return text(s, x, y, w, 0.3, [((t, S(font=SANS_SB, size=11, color=color, spc=2.6)), {})], name=name)


def title(s, t, x=LX, y=0.8, w=8.5, size=42, name=None):
    return text(s, x, y, w, 0.85, [((t, S(font=SERIF, size=size, color=PARCH)), {"line": 0.95})], name=name)


def chip(s, x, y, label, color, name=None):
    w = 0.2 + 0.088 * len(label)
    g = shape_rect(s, x, y, w, 0.27, fill=INK, alpha=0.78, kind=MSO_SHAPE.ROUNDED_RECTANGLE, name=name)
    g.adjustments[0] = 0.5
    tf = g.text_frame
    tf.margin_left = tf.margin_right = Inches(0.06)
    tf.margin_top = tf.margin_bottom = 0
    tf.vertical_anchor = MSO_ANCHOR.MIDDLE
    tf.word_wrap = False
    p = tf.paragraphs[0]
    p.alignment = PP_ALIGN.CENTER
    r = p.add_run()
    r.text = label
    r.font.name = SANS_SB
    r.font.size = Pt(10)
    r.font.color.rgb = RGBColor.from_string(color)
    r._r.get_or_add_rPr().set("spc", "150")
    return g


def row(s, n, y, t, color, x=LX, w=4.2, size=20, group=None, h=0.6):
    """numbered statement row: italic serif numeral + sans text in its own box, so wrapped lines stay indented.
    Both boxes share the group number, so they build together."""
    nx = 0.62
    text(s, x, y - 0.03, nx, h, [((f"{n:02d}", S(font=SERIF, size=size + 2, italic=True, color=color)), {})],
         name=f"A{group:02d}_rownum{n}_r" if group else None)
    return text(s, x + nx, y, w - nx, h, [((t, S(font=SANS, size=size, color=PARCH)), {"line": 1.0})],
                name=f"A{group:02d}_row{n}_r" if group else None)


TL = [("1776", "Childhood"), ("1789", "The letter"), ("1789–93", "Choices"), ("1794", "The end")]


def timeline(s, active, y=6.98, x0=LX, step=1.72):
    """story progress for the love chapter, so classmates always know where we are."""
    x_last = x0 + step * (len(TL) - 1)
    c = s.shapes.add_connector(MSO_CONNECTOR.STRAIGHT, Inches(x0), Inches(y), Inches(x_last), Inches(y))
    c.line.color.rgb = RGBColor.from_string(LINE)
    c.line.width = Pt(1)
    c.name = "timeline_line"
    for i, (yr, lab) in enumerate(TL):
        on = i == active
        r = 0.085 if on else 0.055
        d = shape_rect(s, x0 + step * i - r, y - r, 2 * r, 2 * r, fill=ROUGE if on else LINE,
                       kind=MSO_SHAPE.OVAL, name=f"timeline_dot{i}")
        # label sits on a small ink plate so the line never runs through the words
        lx = x0 + step * i + 0.14
        text(s, lx, y - 0.08, step - 0.22, 0.27,
             [([(yr + "  ", S(font=SANS_SB, size=10.5, color=ROUGE if on else MUTED)),
                (lab, S(font=SANS, size=10.5, color=PARCH if on else MUTED))], {})],
             name=f"timeline_lab{i}")
    return c


def plate_under_labels(s):
    """put ink rectangles behind timeline labels (z-order just above the line)."""
    sp_tree = s.shapes._spTree
    line = [sh for sh in s.shapes if sh.name == "timeline_line"][0]
    for sh in list(s.shapes):
        if sh.name.startswith("timeline_lab"):
            p = shape_rect(s, Emu(sh.left).inches - 0.06, Emu(sh.top).inches + 0.02, 1.32, 0.23, fill=INK,
                           name="timeline_plate")
            sp_tree.remove(p._element)
            line._element.addnext(p._element)


def notes(s, t):
    s.notes_slide.notes_text_frame.text = t.strip()


# ================================================================ SLIDE 1 — Love and Art
s = new_slide()
bg = prep(src("game_story_1", "ACU - Elise and Arno.jpg"), SW, SH, "s1_bg",
          grads=[("bottom", 0.62, 0.95, 0.0, INK), ("right", 0.55, 0.80, 0.0, INK)])
pic(s, bg, 0, 0, SW, SH, name="bg")
text(s, 6.2, 4.12, 6.53, 0.3, [(("ASSASSIN’S CREED UNITY", S(font=SANS_SB, size=12, color=GOLD, spc=3.2)), {"align": "r"})],
     name="A01_kicker_r")
text(s, 5.2, 4.45, 7.53, 1.35, [(("Love and Art", S(font=SERIF, size=84, color=PARCH)), {"align": "r", "line": 0.9})],
     name="A02_title_r")
text(s, 5.2, 5.85, 7.53, 0.55, [(("A love story during the French Revolution", S(font=SERIF, size=26, italic=True, color=PARCH)),
                                  {"align": "r"})], name="A03_sub_r")
text(s, 5.2, 6.62, 7.53, 0.3, [(("PARIS  ·  1789–1794", S(font=SANS_SB, size=11, color=MUTED, spc=3.0)), {"align": "r"})],
     name="A04_place")
notes(s, """
【第 1 页 · 0:00–0:25】语气：微笑，轻松自信，语速中等偏慢。等大标题出来再开口。

Hello everyone. Today I’ll talk about love and art in the game Assassin’s Creed Unity.
【指左边两人，再指中间教堂】In this picture, Arno and Élise kiss by the river, with Notre-Dame behind them.
【看观众】Their story is not real, but their world comes from French history.
First, their love story. Then, the art of their world.

▶ 翻页：说完 “the art of their world”，停 1 秒，点击。
【发音】Arno /ɑːrˈnoʊ/ 阿尔诺 · Élise /eɪˈliːz/ 艾莉丝 · Germain /ʒɛrˈmæ̃/ 杰曼 · Bastille /bæˈstiːl/ · Notre-Dame /ˌnoʊtrə ˈdɑːm/ · Rococo /rəˈkoʊkoʊ/ · Templars /ˈtɛmplərz/
【词汇】Assassins / Templars 刺客组织／圣殿骑士组织 · revenge 复仇 · guilty 内疚的 · Rococo / Gothic 洛可可／哥特式 · cathedral / fortress 大教堂／堡垒 · moat / tension 护城河／紧张感
""")

# ================================================================ SLIDE 2 — Childhood and Love
s = new_slide()
kicker(s, "PART ONE  ·  LOVE", ROUGE)
title(s, "Childhood and Love", w=5.2)
row(s, 1, 2.35, "Growing up together", ROUGE, group=3, w=4.1)
row(s, 2, 3.1, "Friendship becomes love", ROUGE, group=4, w=4.1)
row(s, 3, 3.85, "A happy moment at the ball", ROUGE, group=5, w=4.1)
big = prep(src("game_story_1", "High Society 9.png"), 6.78, 4.52, "s2_ball", focus=(0.45, 0.42))
pic(s, big, 5.95, 0.6, 6.78, 4.52, name="A01_ball")
text(s, 7.2, 5.24, 5.53, 0.3, [([("1789  ", S(font=SANS_SB, size=12, color=ROUGE)),
                                 ("Arno sneaks into a ball to see Élise", S(size=12.5, color=MUTED))], {"align": "r"})],
     name="A01_ballcap")
inset = prep(src("game_story_1", "Memories of Versailles 6.png"), 2.9, 1.93, "s2_young", focus=(0.3, 0.45), zoom=1.25)
pic(s, inset, 4.95, 4.25, 2.9, 1.93, name="A02_young_r", line=INK, line_w=6)
text(s, 4.95, 6.3, 3.6, 0.3, [([("1776  ", S(font=SANS_SB, size=12, color=ROUGE)),
                               ("They meet as children", S(size=12.5, color=MUTED))], {})], name="A02_youngcap")
timeline(s, 0)
plate_under_labels(s)
notes(s, """
【第 2 页 · 0:25–1:00】语气：温暖、回忆感；最后一句压低、放慢。

【指左下小图】Look at this little girl. This is Élise. In 1776, at the Palace of Versailles, she meets a boy named Arno.
【稍沉】That same day, Arno’s father is killed, and Élise’s father takes him in.
So they grow up together, and their friendship slowly becomes love.
【指右上大图】In 1789, Arno sneaks into a ball at the palace to see her. A happy moment…
【停半秒，压低】But their lives are about to change.

▶ 翻页：说完 “about to change”，停 1 秒，点击。
""")

# ================================================================ SLIDE 3 — A Letter and a Tragedy
s = new_slide()
kicker(s, "PART ONE  ·  LOVE", ROUGE)
title(s, "A Letter and a Tragedy")
panels = [
    ("High Society 3.png", (0.6, 0.5), 1.0, "A warning arrives too late", "Arno leaves the letter under the door."),
    ("High Society 13.png", (0.6, 0.5), 1.0, "Élise loses her father", "Someone murders him that night."),
    ("Imprisoned 1.png", (0.52, 0.5), 1.0, "Arno goes to prison", "The guards find him by the body."),
    ("Imprisoned 14.png", (0.3, 0.5), 1.0, "Arno seeks the truth", "Élise blames him. He joins the Assassins."),
]
PW, PG = 2.82, 0.25
for i, (f, fc, z, cap, sub) in enumerate(panels):
    x = LX + i * (PW + PG)
    g = i + 1
    img = prep(src("game_story_1", f), PW, 3.5, f"s3_p{g}", focus=fc, zoom=z)
    pic(s, img, x, 1.85, PW, 3.5, name=f"A{g:02d}_panel{g}")
    if i == 2:
        chip(s, x + 0.1, 1.95, "THE BASTILLE", PARCH, name=f"A{g:02d}_chip")
    text(s, x, 5.5, PW, 0.95, [
        ([(f"{g}  ", S(font=SERIF, size=22, italic=True, color=ROUGE)),
          (cap, S(font=SANS_SB, size=15, color=PARCH))], {"after": 3}),
        ((sub, S(size=12.5, color=MUTED)), {"line": 1.05}),
    ], name=f"A{g:02d}_cap{g}_r")
timeline(s, 1)
plate_under_labels(s)
notes(s, """
【第 3 页 · 1:00–1:45】语气：讲故事，一格比一格紧张；每格之间停半秒，手移到下一格。

【指第 1 格】Before the ball, Arno gets a letter for Élise’s father. It warns him of danger. But Arno just leaves it under the door.
【指第 2 格，压低声音】That night, Élise’s father is murdered.
【指第 3 格的 THE BASTILLE】The guards find Arno next to the body and send him to the Bastille prison. Please remember this place.
【指第 4 格】When Arno gets out, Élise points a gun at him. She blames him: the warning came too late.
【看观众】Arno feels guilty, so he joins the Assassins to find the real killers.

▶ 翻页：说完 “the real killers”，停 1 秒，点击。
（剧情：艾莉丝一开始没认出是亚诺才举枪，之后怪他没把信送到。）
""")

# ================================================================ SLIDE 4 — Love and Different Choices
s = new_slide()
kicker(s, "PART ONE  ·  LOVE", ROUGE)
title(s, "Love and Different Choices")
CW, CG, CY, CH = 3.85, 0.29, 1.85, 2.75
cards = [
    (src("game_story_2", "ACU The Execution 1.jpg"), (0.73, 0.4), 1.95, "ÉLISE  ·  A TEMPLAR", ROUGE, "Élise wants revenge"),
    (src("game_story_2", "ACU The Temple 3.jpg"), (0.55, 0.42), 1.25, "GERMAIN  ·  THE PLANNER", GOLD, "One shared enemy: Germain"),
    (src("game_story_2", "ACU The Execution 1.jpg"), (0.3, 0.38), 1.95, "ARNO  ·  AN ASSASSIN", BLEU, "Arno wants to protect her"),
]
groups = [2, 1, 2]  # Germain first, then Élise and Arno together
for i, (f, fc, z, lab, col, stmt) in enumerate(cards):
    x = LX + i * (CW + CG)
    g = groups[i]
    img = prep(f, CW, CH, f"s4_c{i}", focus=fc, zoom=z)
    pic(s, img, x, CY, CW, CH, name=f"A{g:02d}_card{i}")
    text(s, x, CY + CH + 0.18, CW, 0.3, [((lab, S(font=SANS_SB, size=11, color=col, spc=2.2)), {})], name=f"A{g:02d}_lab{i}")
    text(s, x, CY + CH + 0.5, CW, 0.9, [((stmt, S(font=SERIF, size=25, color=PARCH)), {"line": 0.95})], name=f"A{g:02d}_stmt{i}_r")
text(s, LX, 6.12, 12.13, 0.45, [(("“They love each other, but their different choices pull them apart.”",
                                   S(font=SERIF, size=21, italic=True, color=GOLD)), {})], name="A03_quote_r")
timeline(s, 2)
plate_under_labels(s)
notes(s, """
【第 4 页 · 1:45–2:35】语气：对比和冲突；revenge / protect 加重，台词抬高声音，引言一个词一个词慢读。

【先指右边蓝字，再指左边红字】But Arno is now an Assassin, and Élise is a Templar. These two groups have been enemies for hundreds of years.
【指中间】Still, they work together, because they share one enemy: Germain, in the middle. He planned her father’s murder.
They fall in love again, but they want different things.
【指左 → 指右】Élise wants REVENGE. Arno wants to PROTECT her.
【加快，台词抬高】At the king’s execution, Arno stays to protect Élise, and Germain gets away. Élise shouts: “It isn’t yours to save!”
【停 1 秒，指金色引言，放慢】They love each other, but their different choices pull them apart.

▶ 翻页：读完引言，停 1–2 秒，点击。
""")

# ================================================================ SLIDE 5 — A Tragic Ending
s = new_slide()
bgimg = prep(src("game_story_2", "ACU The Temple 14.jpg"), SW - 5.0, SH, "s5_rose", focus=(0.44, 0.5),
             grads=[("left", 0.42, 1.0, 0.0, INK), ("bottom", 0.30, 0.85, 0.0, INK)])
pic(s, bgimg, 5.0, 0, SW - 5.0, SH, name="bg_rose")
kicker(s, "PART ONE  ·  LOVE", ROUGE)
title(s, "A Tragic Ending", w=5.6)
row(s, 1, 2.2, "Élise dies in the final battle", ROUGE, group=1, w=4.6)
row(s, 2, 2.92, "Arno faces his loss", ROUGE, group=2, w=4.6)
row(s, 3, 3.64, "Choices have consequences", ROUGE, group=3, w=4.6)
fight = prep(src("game_story_2", "ACU The Temple 6.jpg"), 2.76, 1.55, "s5_fight", focus=(0.6, 0.45), zoom=1.05)
pic(s, fight, LX, 4.38, 2.76, 1.55, name="A04_fight")
text(s, LX + 2.96, 4.38, 1.95, 1.55, [
    (("Élise’s last fight", S(font=SANS_SB, size=12.5, color=PARCH)), {"after": 2}),
    (("Arno defeats Germain, but he cannot save her.", S(size=12, color=MUTED)), {"line": 1.05}),
], anchor="bottom", name="A04_fightcap")
text(s, LX, 6.16, 6.4, 0.42, [([("Next: the art that brings their world to life  ", S(font=SERIF, size=19, italic=True, color=GOLD)),
                                ("→", S(font=SANS, size=17, color=GOLD))], {})], name="A05_next")
timeline(s, 3)
plate_under_labels(s)
notes(s, """
【第 5 页 · 2:35–3:15】语气：全场最慢、最轻；“Élise dies” 后停 2 秒；最后一句抬头，语气转亮。

【指左下小图】Later, they fight together one last time. Here, Élise faces Germain and his glowing sword.
【放慢】Arno defeats Germain, but Élise dies.
【停 2 秒，指右边大图】This is Arno at her grave, with red roses.
【看观众，真诚】For me, this ending shows the cost of revenge. Arno grows up when he learns that every choice has consequences.
【停一下，指金色那行字，语气转亮】We understand their feelings through the story. Now, let’s look at the art that brings their world to life.

▶ 翻页：说完 “to life” 立刻点击，让过渡一气呵成。
""")

# ================================================================ SLIDE 6 — Fashion
s = new_slide()
kicker(s, "PART TWO  ·  ART", GOLD)
title(s, "Fashion in a Changing France")
COLW, COLG = 3.75, 0.44
PWW, PHH = 2.6, 3.35
IW, IH = 1.5, 2.05
cols = [
    dict(art=("art_fashion", "Marie-Antoinette en grand habit de cour - 1778 - Elisabeth Louise Vigée Le Brun.jpg"),
         abox=(0.06, 0.1, 0.94, 0.95), afoc=(0.5, 0.6),
         game=("game_fashion", "ACU Elise Party Dress - Concept Art.jpg"), gfoc=(0.5, 0.42), gz=1.08,
         head="Rococo", stmt="Silk, lace, rich decoration",
         c1="Vigée Le Brun, Marie Antoinette, 1778", c2="Game: Élise’s ball gown (concept art)"),
    dict(art=("art_fashion", "Marie-Antoinette en chemise ou en gaulle - Vers 1783 - Elisabeth Louise Vigée Le Brun.jpg"),
         abox=(0.18, 0.18, 0.86, 0.87), afoc=(0.52, 0.5),
         game=("game_fashion", "ACU Maximilien de Robespierre - Concept Art.jpg"), gfoc=(0.5, 0.42), gz=1.05,
         head="Simpler styles", stmt="Simpler clothes during a time of change",
         c1="Vigée Le Brun, muslin dress, c. 1783", c2="Game: Robespierre’s plain coat"),
    dict(art=("art_fashion", "Louis Léopold Boilly - Portrait du chanteur Simon Chenard (1758-1832), en costume de sans-culotte, portant un drapeau à la - P8 - Musée Carnavalet.jpg"),
         abox=(0.0, 0.0, 1.0, 1.0), afoc=(0.5, 0.45),
         game=("game_action", "ACU Screenshot 28.jpg"), gfoc=(0.83, 0.62), gz=1.0,
         head="Revolution", stmt="Clothing expresses identity and beliefs",
         c1="Boilly, a sans-culotte, 1792", c2="Game: tricolour flags in the crowd"),
]
for i, c in enumerate(cols):
    x = LX + i * (COLW + COLG)
    g = i + 1
    a = prep(src(*c["art"]), PWW, PHH, f"s6_art{g}", box=c["abox"], focus=c["afoc"])
    pic(s, a, x, 1.8, PWW, PHH, name=f"A{g:02d}_art{g}", line=GOLD, line_w=1.0)
    chip(s, x + 0.1, 1.9, "HISTORY", GOLD, name=f"A{g:02d}_hchip{g}")
    gi = prep(src(*c["game"]), IW, IH, f"s6_game{g}", focus=c["gfoc"], zoom=c["gz"])
    pic(s, gi, x + COLW - IW, 1.8 + PHH - IH + 0.2, IW, IH, name=f"A{g:02d}_game{g}_r", line=INK, line_w=5)
    chip(s, x + COLW - IW + 0.1, 1.8 + PHH - IH + 0.3, "GAME", ROUGE, name=f"A{g:02d}_gchip{g}_r")
    text(s, x, 5.5, COLW, 1.45, [
        ((c["head"], S(font=SERIF, size=24, color=PARCH)), {"after": 2}),
        ((c["stmt"], S(size=15, color=PARCH)), {"after": 5, "line": 1.0}),
        ((c["c1"], S(size=10.5, color=MUTED)), {"line": 1.0}),
        ((c["c2"], S(size=10.5, color=MUTED)), {"line": 1.0}),
    ], name=f"A{g:02d}_text{g}_r")
notes(s, """
【第 6 页 · 3:15–4:00】语气：轻快、好奇，像带同学逛博物馆；“shocked” 用惊讶的语气。

【先指一个金框，再指一个小图】Let’s start with clothes. Gold frames are real paintings; small pictures are from the game.
【指左列】On the left, Queen Marie Antoinette in 1778: Rococo silk, lace, and a huge dress — just like Élise’s party dress in the game.
【指中列】In the middle, the same queen five years later, in a simple white dress. Many people were shocked!
【指右列，划过裤子和帽子】On the right, a revolutionary in 1792, with long trousers and a red, white and blue badge. His clothes show his beliefs.
【手从人物移开】Now, let’s look at the city around them.

▶ 翻页：说完 “the city around them” 就点击。
（背景：1783 年白裙画像展出时引起非议；sans-culotte = 不穿贵族及膝短裤、改穿长裤的人；帽子上是三色徽，不是红帽。）
""")

# ================================================================ SLIDE 7 — Notre-Dame and the Bastille
s = new_slide()
kicker(s, "PART TWO  ·  ART", GOLD)
title(s, "Notre-Dame and the Bastille")
HW, MW, MH, SWD, SHD = 5.8, 3.35, 3.85, 2.25, 1.82
halves = [
    dict(x=LX, g=1,
         main=("art_architecture", "Notre-Dame de Paris 2013-07-24.jpg"), mfoc=(0.5, 0.46), mz=1.0, mmode="cover",
         s1=("art_architecture", "North rose window of Notre-Dame de Paris, Aug 2010.jpg"), s1foc=(0.5, 0.38), s1z=1.0, s1mode="cover", s1tag=("HISTORY", GOLD),
         s2=("game_architecture", "ACU Notre-Dame.png"), s2foc=(0.36, 0.42), s2z=1.05, s2tag=("GAME", ROUGE),
         lab="GOTHIC CATHEDRAL  ·  BUILT 1163–1345", line="Pointed arches and rose windows",
         feel="Height and light: it feels hopeful"),
    dict(x=LX + HW + 0.53, g=2,
         main=("art_architecture", "The Bastille in the first days of its demolition, by Hubert Robert.jpg"), mfoc=(0.42, 0.5), mz=1.0, mmode="cover",
         s1=("art_architecture", "La Bastille (oeuvre exécutée dans un bloc de pierre provenant de la Bastille), S503(49).jpg"), s1foc=(0.5, 0.5), s1z=1.0, s1mode="contain", s1tag=("HISTORY", GOLD),
         s2=("game_architecture", "ACU Bastille.jpg"), s2foc=(0.62, 0.55), s2z=1.1, s2tag=("GAME", ROUGE),
         lab="MEDIEVAL FORTRESS  ·  BUILT 1370s", line="Thick walls, eight towers, and a moat",
         feel="Heavy and closed: it feels like power"),
]
for h in halves:
    x, g = h["x"], h["g"]
    m = prep(src(*h["main"]), MW, MH, f"s7_main{g}", focus=h["mfoc"], zoom=h["mz"], mode=h["mmode"])
    pic(s, m, x, 1.8, MW, MH, name=f"A{g:02d}_main{g}", line=GOLD, line_w=1.0)
    chip(s, x + 0.1, 1.9, "HISTORY", GOLD, name=f"A{g:02d}_mchip{g}")
    a1 = prep(src(*h["s1"]), SWD, SHD, f"s7_s1_{g}", focus=h["s1foc"], zoom=h["s1z"], mode=h["s1mode"])
    pic(s, a1, x + HW - SWD, 1.8, SWD, SHD, name=f"A{g:02d}_s1_{g}", line=GOLD, line_w=1.0)
    chip(s, x + HW - SWD + 0.1, 1.9, h["s1tag"][0], h["s1tag"][1], name=f"A{g:02d}_s1chip{g}")
    a2 = prep(src(*h["s2"]), SWD, SHD, f"s7_s2_{g}", focus=h["s2foc"], zoom=h["s2z"])
    pic(s, a2, x + HW - SWD, 1.8 + MH - SHD, SWD, SHD, name=f"A{g:02d}_s2_{g}")
    chip(s, x + HW - SWD + 0.1, 1.8 + MH - SHD + 0.1, h["s2tag"][0], h["s2tag"][1], name=f"A{g:02d}_s2chip{g}")
    text(s, x, 5.85, HW, 1.15, [
        ((h["lab"], S(font=SANS_SB, size=11, color=GOLD, spc=2.2)), {"after": 4}),
        ((h["line"], S(size=17, color=PARCH)), {"after": 3}),
        ((h["feel"], S(font=SERIF, size=17, italic=True, color=MUTED)), {}),
    ], name=f"A{g:02d}_text{g}_r")
# callback to slide 3, placed on the in-game Bastille
bx = halves[1]["x"] + HW - SWD
chip(s, bx + 0.1, 1.8 + MH - 0.4, "ARNO’S PRISON", ROUGE, name="A03_prison_r")
notes(s, """
【第 7 页 · 4:00–4:45】语气：前后对比；圣母院明亮、抬头，巴士底狱压低、放慢；“Remember?” 像在问同学。

【指左边立面照】Notre-Dame is a Gothic cathedral. Look at the pointed arches 【指玫瑰窗】and this rose window of colored glass.
【手向上比划】The space feels tall and full of light. To me, it feels hopeful.
【可选，时间够再说】In 2019, a fire hurt the real Notre-Dame. Then Ubisoft gave this game away for free for a week, so everyone could still explore the church.
【指右边油画，放慢】The Bastille was a medieval fortress: eight towers, thick walls, and a moat, a deep ditch around it.
【指油画 → 指模型】This painting is from 1789, when people tore it down. This model is carved from a real Bastille stone.
【压低】It feels heavy and closed, like power.
【指红色标签 ARNO’S PRISON，看观众】Remember? This is where Arno became a prisoner.

▶ 翻页：说完 “became a prisoner”，笑一下、停 1 秒，点击。
""")

# ================================================================ SLIDE 8 — The Art of Action
s = new_slide()
kicker(s, "PART TWO  ·  ART", GOLD)
title(s, "The Art of Action", w=4.6)
row(s, 1, 2.3, "Smooth movements and tense fights", GOLD, group=2, w=4.45, size=19, h=0.75)
row(s, 2, 3.2, "Love gives actions meaning", GOLD, group=3, w=4.45, size=19, h=0.5)
row(s, 3, 3.78, "Stories can lead us to art", GOLD, group=4, w=4.45, size=19, h=0.5)
MX, MYW = 5.4, RX - 5.4
mimg = prep(src("game_action", "ACU Screenshot 17.jpg"), MYW, MYW * 9 / 16, "s8_main", focus=(0.5, 0.5))
pic(s, mimg, MX, 0.6, MYW, MYW * 9 / 16, name="A01_main")
chip(s, MX + 0.12, 0.72, "IN NOTRE-DAME", PARCH, name="A01_mchip")
FW = (MYW - 2 * 0.2) / 3
FH = FW * 9 / 16
frames = [("ACU-Freerunning.jpg", (0.5, 0.45), "Climb"), ("ACU-Window attack.jpg", (0.55, 0.5), "Leap"),
          (("Assassin's Creed Unity Screenshot 3.jpg"), (0.5, 0.45), "Fight")]
fy = 0.6 + MYW * 9 / 16 + 0.22
for i, (f, fc, lab) in enumerate(frames):
    x = MX + i * (FW + 0.2)
    fi = prep(src("game_action", f), FW, FH, f"s8_f{i}", focus=fc)
    pic(s, fi, x, fy, FW, FH, name=f"A{5 + i:02d}_frame{i}")
    text(s, x, fy + FH + 0.08, FW, 0.3, [((lab.upper(), S(font=SANS_SB, size=10.5, color=MUTED, spc=2.4)), {})],
         name=f"A{5 + i:02d}_flab{i}")
text(s, LX, 5.55, 4.6, 1.0, [(("Thank you", S(font=SERIF, size=54, italic=True, color=PARCH)), {})], name="C01_thanks_r")
notes(s, """
【第 8 页 · 4:45–5:30】语气：前半有节奏，climb / leap / fight 短促；后半放慢、真诚；Thank you 微笑停顿。

【指大图】We can also feel these places through Arno’s movements. Here, he walks on a rope inside Notre-Dame.
【指玫瑰窗，语气上扬】See the rose window again?
【依次指三张小图，短促】He climbs, leaps, and fights, quick and smooth.
【指第一行字】The camera makes every fight tense. The action looks graceful, but it feels dangerous.
【放慢，指第二行字】And because we know his story, his actions mean more: we know who he wants to protect.
【指第三行字，看观众】So games and films can be a starting point. They help us feel love, and they lead us to real art and history.
【点击一次，等 Thank you 出现，微笑】Thank you.

▶ 结束：停 2 秒，点头或鞠躬，等掌声后按 Esc 退出放映。
""")

# ================================================================ SLIDE 9 — Sources (appendix, not presented)
s = new_slide()
kicker(s, "APPENDIX", MUTED)
title(s, "Sources and Image Credits", size=34)
colw = 3.85
blocks = [
    ("STORY", [
        "Prima Games — Assassin’s Creed Unity eGuide, Story Recap & Analysis",
        "Wikipedia — Assassin’s Creed Unity (plot)",
        "Ubisoft News — Discover Assassin’s Creed Unity’s full-scale Paris",
        "Ubisoft News — The evolution of Assassin’s Creed’s parkour",
    ]),
    ("ART AND HISTORY", [
        "The Met — Eighteenth-Century European Dress (Heilbrunn Timeline)",
        "Château de Versailles — Fashion at Versailles",
        "Paris Musées — Paris during the Revolution",
        "Notre-Dame de Paris — Understand: Architecture",
        "Ville de Paris — Petites et grandes histoires de la Bastille",
    ]),
    ("IMAGES", [
        "Game screenshots and concept art © Ubisoft, via Steam and the Assassin’s Creed Wiki (Fandom); used for class discussion",
        "Paintings by Vigée Le Brun, Boilly and Hubert Robert: public domain. Photos of the Vigée Le Brun paintings: Yann Caradec, CC BY-SA 2.0",
        "Notre-Dame façade: Pezi, CC BY-SA 3.0 · North rose window: Julie Anne Workman, CC BY-SA 3.0",
        "Bastille model carved from a Bastille stone: Paris Musées / Musée Carnavalet, CC0",
    ]),
]
for i, (hd, items) in enumerate(blocks):
    x = LX + i * (colw + 0.29)
    paras = [((hd, S(font=SANS_SB, size=11, color=GOLD, spc=2.2)), {"after": 8})]
    for it in items:
        paras.append(((it, S(size=12, color=PARCH)), {"after": 7, "line": 1.05}))
    text(s, x, 1.85, colw, 4.9, paras)
notes(s, "附录：资料与图片来源。本页已设为放映时隐藏，演讲时不会翻到。所有原始素材在“素材”文件夹，来源链接见 素材清单.md。")
s._element.set("show", "0")  # hidden in the slideshow: one click after "Thank you" ends the show

out = os.path.join(HERE, "deck_raw.pptx")
prs.save(out)
print("saved", out)
