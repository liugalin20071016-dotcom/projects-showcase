"""Speaker handout: one slide still per A4 page + the matching script.
python -I make_handout.py  ->  handout.html (print it with headless Chrome --print-to-pdf)

Each line: (click, cue, english). click=True marks a click in the HTML deck's step mode;
the clicks per slide match each slide's data-beats in index.html.
"""
import html, os

HERE = os.path.dirname(os.path.abspath(__file__))

SLIDES = [
    dict(n=1, part="OPENING", title="Love and Art", time="0:00–0:25",
         tone="微笑，轻松自信，语速中等偏慢。等大标题出来再开口。",
         lines=[
             (False, "看观众", "Hello everyone. Today I’ll talk about love and art in the game <i>Assassin’s Creed Unity</i>."),
             (True, "手掌指左边两人", "In this picture, Arno and Élise kiss by the river,"),
             (True, "指中间教堂", "with Notre-Dame behind them."),
             (False, "转回来看观众", "Their story is not real, but their world comes from French history."),
             (True, "伸一根手指，再伸两根", "First, their love story. Then, the art of their world."),
         ],
         turn="说完 “the art of their world”，停 1 秒，翻页。"),
    dict(n=2, part="PART ONE · LOVE", title="Childhood and Love", time="0:25–1:00",
         tone="温暖、带回忆感；“Look at this little girl” 轻快一些；最后一句压低、放慢，给下一页留悬念。",
         lines=[
             (True, "指左下小图", "Look at this little girl. This is Élise. In 1776, at the Palace of Versailles, she meets a boy named Arno."),
             (False, "语气稍沉", "That same day, Arno’s father is killed, and Élise’s father takes him in."),
             (True, "指左边前两行字", "So they grow up together, and their friendship slowly becomes love."),
             (True, "指右上大图", "In 1789, Arno sneaks into a ball at the palace to see her. A happy moment…"),
             (True, "停半秒，压低声音", "But their lives are about to change."),
         ],
         turn="说完 “about to change”，停 1 秒，翻页。"),
    dict(n=3, part="PART ONE · LOVE", title="A Letter and a Tragedy", time="1:00–1:45",
         tone="讲故事，一格比一格紧张；每格之间停半秒，手移到下一格；“Please remember this place” 放慢，像在提醒。",
         lines=[
             (True, "指第 1 格", "Before the ball, Arno gets a letter for Élise’s father. It warns him of danger. But Arno just leaves it under the door."),
             (True, "指第 2 格，压低声音", "That night, Élise’s father is murdered."),
             (True, "指第 3 格的 THE BASTILLE", "The guards find Arno next to the body and send him to the Bastille prison. Please remember this place."),
             (True, "指第 4 格", "When Arno gets out, Élise points a gun at him. She blames him: the warning came too late."),
             (False, "转回来看观众", "Arno feels guilty, so he joins the Assassins to find the real killers."),
         ],
         turn="说完 “the real killers”，停 1 秒，翻页。"),
    dict(n=4, part="PART ONE · LOVE", title="Love and Different Choices", time="1:45–2:35",
         tone="对比和冲突；revenge / protect 两个词加重；艾莉丝的台词抬高声音、带怒气；最后一句一个词一个词慢读。",
         lines=[
             (True, "先指右蓝字，再指左红字", "But Arno is now an Assassin, and Élise is a Templar. These two groups have been enemies for hundreds of years."),
             (True, "指中间卡片", "Still, they work together, because they share one enemy: Germain, in the middle. He planned her father’s murder."),
             (True, "双手合拢一下再分开", "They fall in love again, but they want different things."),
             (True, "指左 → 指右", "Élise wants <b>revenge</b>. Arno wants to <b>protect</b> her."),
             (True, "语速加快，台词抬高声音", "At the king’s execution, Arno stays to protect Élise, and Germain gets away. Élise shouts: “It isn’t yours to save!”"),
             (True, "停 1 秒，指金色引言，放慢", "They love each other, but their different choices pull them apart."),
         ],
         turn="读完引言，停 1–2 秒让大家消化，再翻页。"),
    dict(n=5, part="PART ONE · LOVE", title="A Tragic Ending", time="2:35–3:15",
         tone="全场最慢、最轻；“Élise dies” 后停 2 秒；说自己的看法时真诚、平静；最后一句抬头，语气转亮。",
         lines=[
             (True, "指左下小图", "Later, they fight together one last time. Here, Élise faces Germain and his glowing sword."),
             (True, "放慢", "Arno defeats Germain, but Élise dies."),
             (True, "停 2 秒，指右边大图", "This is Arno at her grave, with red roses."),
             (True, "看观众，真诚", "For me, this ending shows the cost of revenge. Arno grows up when he learns that every choice has consequences."),
             (True, "停一下，指金色那行字，语气转亮", "We understand their feelings through the story. Now, let’s look at the art that brings their world to life."),
         ],
         turn="说完 “to life” 立刻翻页，让爱情到艺术的过渡一气呵成。"),
    dict(n=6, part="PART TWO · ART", title="Fashion in a Changing France", time="3:15–4:00",
         tone="由上一页的低沉转为轻快、好奇，像带同学逛博物馆；“Many people were shocked!” 用惊讶的语气。",
         lines=[
             (True, "先指一个金框，再指一个小图", "Let’s start with clothes. Gold frames are real paintings; small pictures are from the game."),
             (True, "指左列", "On the left, Queen Marie Antoinette in 1778: Rococo silk, lace, and a huge dress — just like Élise’s party dress in the game."),
             (True, "指中间列", "In the middle, the same queen five years later, in a simple white dress. Many people were shocked!"),
             (True, "指右列，划过裤子和帽子", "On the right, a revolutionary in 1792, with long trousers and a red, white and blue badge. His clothes show his beliefs."),
             (False, "手从人物移开", "Now, let’s look at the city around them."),
         ],
         turn="说完 “the city around them” 就翻页。"),
    dict(n=7, part="PART TWO · ART", title="Notre-Dame and the Bastille", time="4:00–4:45",
         tone="前后对比：讲圣母院时抬头、声音明亮；讲巴士底狱时压低、放慢，把 heavy 和 closed 说重；“Remember?” 像在问同学。",
         lines=[
             (True, "指左边立面照", "Notre-Dame is a Gothic cathedral. Look at the pointed arches"),
             (True, "指玫瑰窗", "and this rose window of colored glass."),
             (True, "手向上比划", "The space feels tall and full of light. To me, it feels hopeful."),
             (False, "可选：时间够再说", "<span class='opt'>In 2019, a fire hurt the real Notre-Dame. Then Ubisoft gave this game away for free for a week, so everyone could still explore the church.</span>"),
             (True, "指右边油画，放慢", "The Bastille was a medieval fortress: eight towers, thick walls, and a moat, a deep ditch around it."),
             (True, "指油画 → 指模型", "This painting is from 1789, when people tore it down. This model is carved from a real Bastille stone."),
             (True, "压低声音", "It feels heavy and closed, like power."),
             (True, "指红色标签 ARNO’S PRISON，看观众", "Remember? This is where Arno became a prisoner."),
         ],
         turn="说完 “became a prisoner”，笑一下、停 1 秒，翻页。"),
    dict(n=8, part="PART TWO · ART", title="The Art of Action", time="4:45–5:30",
         tone="前半有节奏：climb / leap / fight 短促有力；后半放慢、真诚；Thank you 微笑、停顿。",
         lines=[
             (True, "指大图", "We can also feel these places through Arno’s movements. Here, he walks on a rope inside Notre-Dame."),
             (True, "指玫瑰窗，语气上扬", "See the rose window again?"),
             (True, "依次指三张小图，短促", "He climbs, leaps, and fights, quick and smooth."),
             (True, "指第一行字", "The camera makes every fight tense. The action looks graceful, but it feels dangerous."),
             (True, "放慢，指第二行字", "And because we know his story, his actions mean more: we know who he wants to protect."),
             (True, "指第三行字，看观众", "So games and films can be a starting point. They help us feel love, and they lead us to real art and history."),
             (True, "等 Thank you 出现，微笑", "Thank you."),
         ],
         turn="停 2 秒，点头或鞠躬，等掌声后按 Esc 退出放映。", end=True),
]

CSS = """
@font-face{font-family:"Bodoni Moda";src:url(../fonts/BodoniModa.woff2) format("woff2");font-weight:400 900;font-style:normal}
@font-face{font-family:"Bodoni Moda";src:url(../fonts/BodoniModa-Italic.woff2) format("woff2");font-weight:400 900;font-style:italic}
@page{size:A4;margin:13mm 14mm 12mm}
*{box-sizing:border-box;margin:0;padding:0;font-optical-sizing:none!important;font-variation-settings:"opsz" 24!important}
:root{--ink:#1B1E24;--muted:#737067;--rule:#E3DED4;--rouge:#A3262E;--gold:#8E6A28}
body{font-family:"Segoe UI",Arial,"Microsoft YaHei",sans-serif;color:var(--ink);-webkit-print-color-adjust:exact;print-color-adjust:exact}
.page{break-after:page;height:271mm;display:flex;flex-direction:column}
.page:last-child{break-after:auto}
.doc{display:flex;justify-content:space-between;align-items:flex-end;padding-bottom:3mm;margin-bottom:5mm;border-bottom:.3mm solid var(--rule)}
.doc h1{font:400 21pt/1 "Bodoni Moda",serif}
.doc h1 span{font-family:"Microsoft YaHei",sans-serif;font-size:13pt;font-weight:600;margin-left:3mm;letter-spacing:.05em}
.doc p{font:8.5pt/1.45 "Segoe UI","Microsoft YaHei",sans-serif;color:var(--muted);text-align:right}
.doc p b{color:var(--rouge)}
.head{display:flex;align-items:baseline;gap:4mm;margin-bottom:2.2mm}
.head .no{font:400 22pt/1 "Bodoni Moda",serif;color:var(--rouge)}
.head .part{font:600 7.5pt/1 "Segoe UI",sans-serif;letter-spacing:.24em;color:var(--gold)}
.head h2{font:400 19pt/1.1 "Bodoni Moda",serif;flex:1}
.head .time{font:600 9pt/1 "Segoe UI",sans-serif;color:var(--muted);letter-spacing:.05em}
.shot{width:100%;aspect-ratio:16/9;display:block;border-radius:1.2mm;box-shadow:0 0 0 .25mm #cfc8bb}
.tone{margin:4mm 0 3mm;font:9.5pt/1.5 "Segoe UI","Microsoft YaHei",sans-serif;color:#4c4a45}
.tone b{color:var(--gold);margin-right:2mm}
table{width:100%;border-collapse:collapse}
td{vertical-align:top;padding:2.1mm 0;border-top:.25mm solid var(--rule)}
tr:first-child td{border-top:none}
td.k{width:5mm;padding-top:3.1mm}
td.k i{display:block;width:2.6mm;height:2.6mm;border-radius:50%;background:var(--rouge)}
td.c{width:41mm;padding-right:4mm;font:8.6pt/1.45 "Segoe UI","Microsoft YaHei",sans-serif;color:var(--muted)}
td.e{font:11.6pt/1.42 "Segoe UI",Arial,sans-serif}
td.e b{color:var(--rouge);font-weight:600}
.opt{color:var(--muted);font-style:italic}
.turn{margin-top:3mm;padding-top:2.6mm;border-top:.5mm solid var(--ink);font:9.5pt/1.5 "Segoe UI","Microsoft YaHei",sans-serif}
.turn b{color:var(--rouge);margin-right:2mm}
.foot{margin-top:auto;display:flex;justify-content:space-between;font:7.5pt/1 "Segoe UI",sans-serif;color:#a29d93;letter-spacing:.08em}
"""


def page(s, first=False):
    rows = "".join(
        f"<tr><td class='k'>{'<i></i>' if click else ''}</td><td class='c'>{html.escape(cue)}</td><td class='e'>{text}</td></tr>"
        for click, cue, text in s["lines"])
    doc = ""
    if first:
        doc = ("<div class='doc'><h1>Love and Art<span>讲稿对照</span></h1>"
               "<p><b>●</b> 网页版逐拍模式：说这一句之前点击一次，画面会高亮对应内容<br>"
               "简化模式（按 B）不用逐拍点，每页讲完翻页即可 · 全程约 5 分 30 秒</p></div>")
    label = "结束" if s.get("end") else "翻页"
    return (f"<section class='page'>{doc}"
            f"<div class='head'><span class='no'>{s['n']}</span><span class='part'>{s['part']}</span>"
            f"<h2>{html.escape(s['title'])}</h2><span class='time'>{s['time']}</span></div>"
            f"<img class='shot' src='shots/slide-{s['n']}.jpg' alt=''>"
            f"<p class='tone'><b>语气</b>{html.escape(s['tone'])}</p>"
            f"<table>{rows}</table>"
            f"<p class='turn'><b>{label}</b>{html.escape(s['turn'])}</p>"
            f"<div class='foot'><span>LOVE AND ART · ASSASSIN’S CREED UNITY</span><span>{s['n']} / 8</span></div>"
            f"</section>")


out = ("<!doctype html><html lang='zh-CN'><head><meta charset='utf-8'><title>Love and Art 讲稿对照</title>"
       f"<style>{CSS}</style></head><body>"
       + "".join(page(s, i == 0) for i, s in enumerate(SLIDES)) + "</body></html>")
open(os.path.join(HERE, "handout.html"), "w", encoding="utf-8").write(out)
print("written", os.path.join(HERE, "handout.html"))

# ---------------------------------------------------------------- two-up: A4 landscape = two A5 halves
# Sizes are chosen for reading at A5: script 10.5pt, cues/notes >= 8.5pt.
CSS_A5 = CSS.split("@page")[0] + """
@page{size:A4 landscape;margin:0}
*{box-sizing:border-box;margin:0;padding:0;font-optical-sizing:none!important;font-variation-settings:"opsz" 24!important}
:root{--ink:#1B1E24;--muted:#6E6B63;--rule:#E3DED4;--rouge:#A3262E;--gold:#8E6A28}
body{font-family:"Segoe UI",Arial,"Microsoft YaHei",sans-serif;color:var(--ink);-webkit-print-color-adjust:exact;print-color-adjust:exact}
.sheet{width:297mm;height:210mm;display:flex;position:relative;break-after:page;overflow:hidden}
.sheet:last-child{break-after:auto}
.sheet::after{content:"";position:absolute;left:148.5mm;top:9mm;bottom:9mm;border-left:.25mm dashed #D2CBBE}
.half{width:148.5mm;height:210mm;padding:9mm 10mm 6.5mm;display:flex;flex-direction:column}
.doc{display:flex;align-items:baseline;justify-content:space-between;gap:4mm;padding-bottom:2mm;margin-bottom:3.2mm;border-bottom:.3mm solid var(--rule)}
.doc h1{font:400 15pt/1 "Bodoni Moda",serif;white-space:nowrap}
.doc h1 span{font:600 10pt/1 "Microsoft YaHei",sans-serif;margin-left:2mm}
.doc p{font:8.3pt/1.4 "Segoe UI","Microsoft YaHei",sans-serif;color:var(--muted);text-align:right}
.doc p b{color:var(--rouge)}
.head{display:flex;align-items:baseline;gap:2.6mm;margin-bottom:2mm}
.head .no{font:400 16pt/1 "Bodoni Moda",serif;color:var(--rouge)}
.head .part{font:600 6.8pt/1 "Segoe UI",sans-serif;letter-spacing:.2em;color:var(--gold);white-space:nowrap}
.head h2{font:400 13.5pt/1.1 "Bodoni Moda",serif;flex:1;white-space:nowrap;overflow:hidden}
.head .time{font:600 8pt/1 "Segoe UI",sans-serif;color:var(--muted)}
.shot{width:100%;aspect-ratio:16/9;display:block;border-radius:1mm;box-shadow:0 0 0 .25mm #cfc8bb}
.tone{margin:2.6mm 0 1.4mm;font:8.6pt/1.45 "Segoe UI","Microsoft YaHei",sans-serif;color:#45433e}
.tone b{color:var(--gold);margin-right:1.6mm}
table{width:100%;border-collapse:collapse}
td{vertical-align:top;padding:1.45mm 0;border-top:.25mm solid var(--rule)}
tr:first-child td{border-top:none}
td.k{width:4mm;padding-top:2.75mm}
td.k i{display:block;width:2.1mm;height:2.1mm;border-radius:50%;background:var(--rouge)}
td.e{font:10.5pt/1.36 "Segoe UI",Arial,sans-serif}
td.e .cue{font:8.6pt/1 "Segoe UI","Microsoft YaHei",sans-serif;color:var(--muted);margin-right:1.8mm}
td.e b{color:var(--rouge);font-weight:600}
.opt{color:var(--muted);font-style:italic}
.turn{margin-top:1.6mm;padding-top:1.8mm;border-top:.4mm solid var(--ink);font:8.6pt/1.45 "Segoe UI","Microsoft YaHei",sans-serif}
.turn b{color:var(--rouge);margin-right:1.6mm}
.foot{margin-top:auto;padding-top:1.5mm;display:flex;justify-content:space-between;font:6.8pt/1 "Segoe UI",sans-serif;color:#a29d93;letter-spacing:.08em}
.tone,.turn,td.e{text-wrap:pretty}
"""


def half(s, first=False):
    rows = "".join(
        f"<tr><td class='k'>{'<i></i>' if click else ''}</td>"
        f"<td class='e'><span class='cue'>{html.escape(cue)}</span>{text}</td></tr>"
        for click, cue, text in s["lines"])
    doc = ""
    if first:
        doc = ("<div class='doc'><h1>Love and Art<span>讲稿对照</span></h1>"
               "<p><b>●</b> 逐拍模式：说这句前点一次<br>按 B 简化模式：每页讲完翻页 · 约 5 分 30 秒</p></div>")
    label = "结束" if s.get("end") else "翻页"
    return (f"<div class='half' id='h{s['n']}'>{doc}"
            f"<div class='head'><span class='no'>{s['n']}</span><span class='part'>{s['part']}</span>"
            f"<h2>{html.escape(s['title'])}</h2><span class='time'>{s['time']}</span></div>"
            f"<img class='shot' src='shots/slide-{s['n']}.jpg' alt=''>"
            f"<p class='tone'><b>语气</b>{html.escape(s['tone'])}</p>"
            f"<table>{rows}</table>"
            f"<p class='turn'><b>{label}</b>{html.escape(s['turn'])}</p>"
            f"<div class='foot'><span>LOVE AND ART · ASSASSIN’S CREED UNITY</span><span>{s['n']} / 8</span></div>"
            f"</div>")


sheets = "".join(f"<section class='sheet'>{half(SLIDES[i], i == 0)}{half(SLIDES[i + 1])}</section>"
                 for i in range(0, len(SLIDES), 2))
out = ("<!doctype html><html lang='zh-CN'><head><meta charset='utf-8'><title>Love and Art 讲稿对照（横版）</title>"
       f"<style>{CSS_A5}</style></head><body>{sheets}</body></html>")
open(os.path.join(HERE, "handout_a5.html"), "w", encoding="utf-8").write(out)
print("written", os.path.join(HERE, "handout_a5.html"))
