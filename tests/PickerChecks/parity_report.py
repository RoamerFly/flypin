"""Build the local, offline parity index from the verification ledger."""
from pathlib import Path
import csv
import hashlib
import json
import re

root = Path(__file__).resolve().parents[2]
base = root / "manual/parity"
with (base / "三端复原验收.csv").open(encoding="utf-8-sig", newline="") as stream:
    header, *rows = csv.reader(stream)
assert len(rows) == len({r[0] for r in rows}) == 290
assert all(len(row)==16 and set(row[10:15]) <= {"通过","未测","失败","阻塞"} for row in rows)
notes = (base / "复原进度.md").read_text(encoding="utf-8-sig")
codes = {}
links = {}
for line in notes.splitlines():
    if not line.startswith("| "):
        continue
    name, samples, finding = line.strip("|").strip().split(" | ")
    if name in ("批次","索引"):
        continue
    refs = re.findall(r"\[([^\]]+)\]\(([^)]+)\)",samples)
    for ref, url in refs:
        assert url.startswith("https://github.com/") or not re.match(r"^[a-zA-Z]+:",url)
        if url in links:
            continue
        # Links into this generated page are navigation, not separate test evidence.
        target, _, fragment = url.partition("#")
        if target == "验收看板.html":
            assert not fragment or any(r[0] == fragment for r in rows), url
            continue
        file = base/target
        if url.startswith("https:"):
            run = re.search("/runs/([0-9]+)",url)
            if not run:
                continue
            file = root/"artifacts/verification/restore101"/("run-"+run[1]+".html")
        if not file.is_file():
            links[url] = [name,ref,url,"","未存本机",""]
            continue
        with file.open("rb") as stream:
            sha = hashlib.file_digest(stream,"sha256").hexdigest()
        links[url] = [name,ref,url,file.resolve().relative_to(root).as_posix(),file.stat().st_size,sha]
    for code in name.split(" · ")[0].split("、"):
        codes.setdefault(code,[]).append([name,refs,finding])
with (base/"复原证据摘要.csv").open("w",encoding="utf-8-sig",newline="") as out:
    writer=csv.writer(out)
    writer.writerow(["证据编号","说明","原始链接","本机证据或 Actions 页面快照","字节","文件 SHA-256"])
    writer.writerows(links.values())
for r in rows:
    r[-1] = r[-1].split(" · ")[-1].split("（")[0].split(" / ")
    assert all(k in codes for k in r[-1]), r[0]
data = json.dumps([header,rows,codes],ensure_ascii=False,separators=(',',':')).replace('<',r'\u003c')
page = """<!doctype html><html lang="zh-CN"><meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1"><title>FlyPin · 1.0.1 复原验收</title>
<style>
*{box-sizing:border-box}
body{margin:0;background:#f4f7f5;color:#152f2a;font:14px/1.58 "Microsoft YaHei UI",system-ui,sans-serif}
main{margin:auto;max-width:1460px;padding:26px}
header,.filter,nav{display:flex;align-items:center;justify-content:space-between;gap:10px;flex-wrap:wrap}
h1{font-size:24px;letter-spacing:-.5px;margin:0}
strong,a{color:#14684f}a{text-underline-offset:4px}
h2{font-size:18px;margin:3px 0 6px}
h3{font-size:13px;color:#52746b;margin:15px 0 4px}
p{margin:4px 0 8px}#label{color:#526c64;margin:9px 0 14px}
#total{display:grid;grid-template-columns:repeat(auto-fit,minmax(135px,1fr));gap:10px;margin-bottom:18px}
#total div,.box,aside{background:#fff;border:1px solid #dfe7e4;border-radius:12px}
#total div{padding:12px 16px;font-weight:600}#total b{display:block;font-size:22px;color:#14684f}
#total div:first-child{background:#174e40;color:white}#total div:first-child b{color:#cdfbed}
.filter{justify-content:flex-start;margin:0 0 12px}
select,input,button{font:inherit;border:1px solid #c8d8d2;border-radius:8px;padding:7px 10px;background:white;color:inherit}
button,select,tbody tr,summary{cursor:pointer}
#count{margin-left:auto}
#results{display:grid;grid-template-columns:minmax(0,1.8fr) minmax(345px,1fr);gap:15px}
.box,aside{overflow:auto;height:calc(100vh - 267px);min-height:390px;scrollbar-width:thin}
aside{padding:18px;overflow-wrap:anywhere}
aside a{margin:2px 10px 2px 0;display:inline-block}
table{width:100%;border-collapse:collapse;white-space:nowrap;font-size:13px}
th{background:#e5f0eb;position:sticky;top:0}
th,td{padding:10px 8px;border-bottom:1px solid #edf1ee;text-align:left}
tbody tr:hover,tbody tr.active{background:#eaf6f0}
td:nth-child(n+4),th:nth-child(n+4){text-align:center;font-size:12px}
.通过{color:#106745;font-weight:bold}.未测{color:#6a7a75}.失败{color:#a4271c;font-weight:bold;background:#ffebe5}.阻塞{color:#8b4c09;font-weight:bold;background:#fff4dc}
details{padding:8px 0;border-top:1px solid #e6eeea}
summary{font-weight:bold}footer{padding-top:10px;color:#5b7169}
@media(max-width:920px){#results{grid-template-columns:1fr}main{padding:12px}.box{height:42vh;min-height:230px}aside{height:auto}input{max-width:100%}}
</style>
<main>
<header><h1><strong>FlyPin</strong>　1.0.1 复原验收</h1>
<nav><a href="窗口复原对照.html">窗口对照</a><a href="配置往返.md">配置往返</a><a href="三端复原验收.csv">验收表</a><a href="复原进度.md">工作记录</a><a href="复原证据摘要.csv">证据摘要</a></nav></header>
<p id="label">以 Windows 1.0.1 为准。每格按整项条件判定。未测包含局部通过、尚缺实体设备或视觉对照的情况。</p>
<section id="total"></section>
<div class="filter">
<input id="query" type="search" placeholder="编号、功能、快捷键" aria-label="搜索验收条件">
<select id="group" aria-label="功能组"></select><select id="priority" aria-label="优先级"></select>
<select id="system" aria-label="目标环境"></select><select id="status" aria-label="验收状态"></select>
<button id="reset">重置</button><span id="count"></span>
</div>
<div id="results"><div class="box"><table><thead><tr><th>编号</th><th>操作</th><th>级别</th><th>Win</th><th>Mac ARM</th><th>Mac Intel</th><th>X11</th><th>Wayland</th></tr></thead><tbody id="body"></tbody></table></div><aside id="info"></aside></div>
<footer>选择一行查看旧版行为、通过条件和对应专项。历史或模拟证据只覆盖所列范围。链接指向本机隔离记录或 GitHub Actions。</footer>
</main>
<script>
const [header,rows,notes]=DATA_HERE;
const $=id=>document.getElementById(id);
function add(to,tag,text,cls){
 const node=document.createElement(tag);node.textContent=text;if(cls)node.className=cls;to.append(node);return node
}
const systems=header.slice(10,15),cells=r=>r.slice(10,15),all=r=>cells(r).every(x=>x==="通过");
for(const [label,n] of [["五列全部通过",rows.filter(all).length],...systems.map((s,i)=>[s,rows.filter(r=>r[10+i]==="通过").length])]){
 add(add($("total"),"div",label),"b",n+" / "+rows.length);
}
for(const [id,items] of Object.entries({group:["所有功能",...new Set(rows.map(r=>r[1]))],priority:["全部优先级","P0","P1","P2"],system:["所有平台",...systems],status:["所有状态","未通过","失败","阻塞","未测","通过","五列均通过"]})){
 for(const value of items) add($(id),"option",value)
 $(id).onchange=render;
}
function matches(r){
 const chosen=$("system").selectedIndex;
 const s=chosen?[r[chosen+9]]:cells(r);
 const wanted=$("status").value;
 return (!$("group").selectedIndex||r[1]===$("group").value) &&
 (!$("priority").selectedIndex||r[6]===$("priority").value) &&
 (!$("status").selectedIndex||(wanted==="未通过"?!s.every(v=>v==="通过"):wanted==="五列均通过"?all(r):s.includes(wanted))) &&
 r.slice(0,10).join(" ").toLowerCase().includes($("query").value.trim().toLowerCase());
}
function show(r,tr,link=false){
 if(link&&location.hash.slice(1)!==r[0])location.hash=r[0];
 document.querySelectorAll(".active").forEach(el=>el.classList.remove("active"));tr.className="active";
 const box=$("info");box.replaceChildren();box.scrollTop=0;
 add(box,"strong",r[0]+"  ·  "+r[1]+"  ·  "+r[6]); add(box,"h2",r[2]);
 const open=systems.filter((_,i)=>cells(r)[i]!=="通过");
 add(box,"p",open.length?"尚缺整项验收　"+open.join("、"):"五个环境均已具备此项证据");
 const scenes={"01":"picker","02":"picker","03":"save","05":"history","08":"questions","10":"settings"};
 const scene=scenes[r[0].slice(1,3)];
 if(scene){const a=add(box,"a","查看相应窗口对照");a.href="窗口复原对照.html#"+scene}
 for(const [title,index] of [["1.0.1 的操作",3],["通过条件",8],["重构起点 0.0.15",4],["原对照源码位置",9]]){
 add(box,"h3",title);add(box,"p",r[index])}
 add(box,"h3","相关专项与未验部分");
 for(const code of [...r[15]].reverse())for(const [name,links,text] of notes[code]){
 const detail=add(box,"details","");add(detail,"summary",name+"　"+(links[0]?.[0]||"记录"));add(detail,"p",text);
 for(const [label,href] of links){const a=add(detail,"a",label);a.href=href;a.target="_blank";a.rel="noopener"}
 }
}
const rank=r=>cells(r).includes("失败")?0:cells(r).includes("阻塞")?1:all(r)?3:2;
function render(){
 const chosen=rows.filter(matches).sort((a,b)=>rank(a)-rank(b)||a[6].localeCompare(b[6]));
 $("body").replaceChildren();$("info").replaceChildren();$("count").textContent=chosen.length+" 项";
 const wanted=chosen.find(r=>r[0]===location.hash.slice(1))||chosen[0];
 for(const r of chosen){
  const tr=add($("body"),"tr","");tr.tabIndex=0;
  for(const x of [r[0],r[2],r[6]])add(tr,"td",x);
  for(const x of cells(r))add(tr,"td",x,x);
  tr.onclick=()=>show(r,tr,true);tr.onkeydown=e=>{if(e.key==="Enter")tr.onclick()};
  if(r===wanted)show(r,tr)
 }
 const selected=$("body").querySelector("tr.active");
 const list=$("body").closest(".box");
 list.scrollTop=selected?Math.max(0,selected.offsetTop-list.clientHeight/2):0;
 if(!chosen.length)add($("info"),"p","没有符合条件的记录。调整筛选项后再看。")
}
$("query").oninput=render;
$("reset").onclick=()=>{for(const id of ["status","system","group","priority"])$(id).selectedIndex=0;$("query").value="";location.hash="";render()};
window.addEventListener("hashchange",()=>{
 const first=$("body").querySelector("tr.active td");
 if(first?.textContent!==location.hash.slice(1))render();
});
render();
</script></html>"""
(base/"验收看板.html").write_text(page.replace("DATA_HERE",data), encoding="utf-8")
print("indexed",len(rows),"items",len(links),"evidence links",sum(l[-1]=="" for l in links.values()),"without local file")
