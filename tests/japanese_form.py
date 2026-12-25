"""Makes a page on which somebody who reads Japanese can check src/panel/ja.txt.

    python tests/japanese_form.py release/japanese-check.html

It is one file that needs no internet. What is typed stays in that browser until they
copy the corrections and send them back.
"""
import html, sys

rows, part = [], ""
for line in open("src/panel/ja.txt", encoding="utf-8").read().split("\n"):
    if line.startswith("# "):
        part = line[2:]
        continue
    if "\t" not in line:
        continue
    en, ja = line.lstrip("=").split("\t")
    if part:
        if rows or "say" not in part and "{0}" not in part and "tab" not in part:
            rows.append(f'<tr class="part"><th colspan="3">{html.escape(part)}</th></tr>')
        part = ""
    rows.append(f'<tr><td>{html.escape(en)}</td><td lang="ja">{html.escape(ja)}</td>'
                f'<td><textarea lang="ja" rows="1" aria-label="修正 {html.escape(en, True)}"></textarea></td></tr>')

page = """<!DOCTYPE html><html lang="ja"><meta charset="utf-8"><meta name="viewport" content="width=device-width">
<title>Mega Jockey Panel 日本語チェック</title><style>
body{font:15px/1.6 "Yu Gothic UI","Hiragino Sans",Meiryo,sans-serif;background:#0b1118;color:#dce8ed;margin:0;padding:24px}
main{max-width:1200px;margin:auto}h1{font-size:22px}p{max-width:46em}table{border-collapse:collapse;width:100%}
td,th{padding:7px 10px;border-bottom:1px solid #243442;vertical-align:top;text-align:left;width:33%}
td:first-child{color:#93a8b3}.part th{background:#111a23;color:#8adceb;padding-top:18px}thead th{position:sticky;top:0;background:#0b1118}
textarea{width:100%;box-sizing:border-box;background:#1a2631;color:inherit;border:1px solid #4a6271;border-radius:4px;font:inherit;padding:4px 8px;resize:vertical;field-sizing:content}
textarea:focus{outline:2px solid #8adceb}tr.set td:nth-child(2){opacity:.45;text-decoration:line-through}
.bar{position:sticky;bottom:0;background:#111a23;border-top:1px solid #243442;padding:12px;display:flex;gap:12px;align-items:center}
button{font:inherit;background:#8adceb;color:#06202b;border:0;border-radius:4px;padding:7px 16px;font-weight:600;cursor:pointer}
</style><main><h1>Mega Jockey Panel 日本語チェック</h1>
<p>鉄騎コントローラーを Windows で使うための無料ソフトの日本語です。機械翻訳に近いので、不自然なところを直していただけると助かります。
直したい行だけ、右の欄に正しい文を書いてください。そのままでよい行は空欄で構いません。</p>
<p><b>{0}</b> や <b>{#0}</b> には名前や数字が入ります。消さずに残してください。Main Weapon などコントローラーに印刷されている名前は英語のままにしています。
入力内容はこのブラウザーに保存され、どこにも送信されません。終わったら下のボタンでコピーして送ってください。</p>
<table><thead><tr><th>英語</th><th>今の日本語</th><th>修正</th></tr></thead><tbody>
ROWS
</tbody></table><div class="bar"><button id="copy">修正をコピー</button><span id="note" role="status"></span></div></main><script>
const all=[...document.querySelectorAll("textarea")],key="mj-ja",note=document.getElementById("note");
let kept={};try{kept=JSON.parse(localStorage.getItem(key))||{}}catch(e){}
const row=t=>t.closest("tr").cells,list=()=>all.filter(t=>t.value.trim());
function show(){all.forEach(t=>t.closest("tr").classList.toggle("set",!!t.value.trim()));note.textContent=list().length+" 件の修正"}
all.forEach(t=>{const en=row(t)[0].textContent;t.value=kept[en]||"";t.addEventListener("input",()=>{kept[en]=t.value;try{localStorage.setItem(key,JSON.stringify(kept))}catch(e){}show()})});
document.getElementById("copy").addEventListener("click",async()=>{const text=list().map(t=>row(t)[0].textContent+"\\t"+t.value.trim().replace(/\\s+/g," ")).join("\\n");
try{await navigator.clipboard.writeText(text)}catch(e){const a=document.createElement("textarea");a.value=text;document.body.append(a);a.select();document.execCommand("copy");a.remove()}
note.textContent="コピーしました（"+list().length+" 件）。メッセージに貼り付けて送ってください。"});show();
</script></html>"""
out = sys.argv[1]
open(out, "w", encoding="utf-8", newline="\n").write(page.replace("ROWS", "\n".join(rows)))
print(len([r for r in rows if "textarea" in r]), "texts in", out)
