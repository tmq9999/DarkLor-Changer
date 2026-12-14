"""Human-readable inventory index and a sanitized audit of preexisting rows."""
from collections import Counter
from html import escape
import json
import os
from pathlib import Path
import tempfile

from .bundle import _csv, _json, _read, _sha, verify_bundle
from .coverage import GAP_FIELDS
from .props import REQUIRED
from .sources import CATALOG_FIELDS, _read_file


LABELS = {"samsung":"Samsung", "google_pixel":"Google Pixel", "xiaomi":"Xiaomi", "poco":"POCO"}
BRANCH = {"samsung":"Samsung","pixel":"Pixel","xiaomi_mi":"Xiaomi / Mi","redmi":"Redmi","poco":"POCO"}
INDEX = ("Nhóm","Nhánh","Dòng","Thế hệ","Tên thương mại","Mở bán","Mốc bán có nguồn",
         "Biến thể có nguồn","Biến thể đã có bản ổn định","Hàng chờ duyệt","Mã danh mục","Nguồn")
AUDIT = ("source_id","source_row","row_id","group","market_name","declared_channel",
         "missing_fields","review_reason")


def _audit(config, root, inventory):
    # The two imported JSONs are historical leads. They carry no per-field release ledger.
    decisions = {d["row_id"]:d for d in inventory["decisions"]}
    for src in config["sources"]:
        if src["kind"] != "catalog_json":
            continue
        records = json.loads(_read_file(root.resolve(),src))
        for index, row in enumerate(records, 1):
            allowed = {key:row[key] for key in CATALOG_FIELDS}
            rid = _sha(_json([src["id"], allowed]).rstrip(b"\n"))
            if rid not in decisions:
                continue
            decision = decisions[rid]
            channel = {"pixel_beta":"beta", "official_ota":"official_ota"}.get(row.get("provenance"),"unknown")
            missing = [name for name in REQUIRED if not row.get(name)]
            reasons = ["independent_field_and_release_evidence_required"]
            if not decision["variant_ids"]:
                reasons.append("variant_unresolved")
            if channel == "beta":
                reasons.append("beta_not_stable")
            yield dict(zip(AUDIT,(src["id"],index,rid,decision["group"],decision["raw_name"],
                                  channel,missing,reasons)))


def _index(inv, report):
    by_id = {v["variant_id"]:v for v in inv["variants"]}
    pending = Counter(d["phone_id"] for d in inv["decisions"] if d["action"] == "review")
    for phone in inv["phones"]:
        pid = phone["phone_id"]
        variants = [by_id[k] for k in phone["variant_ids"] if by_id[k]["scope"]=="include"]
        windows = phone["sale_windows"] + [w for v in variants for w in v["sale_windows"]]
        sources = set(phone["evidence_ids"])
        periods = set()
        for sale in windows:
            sources.update(sale["evidence_ids"])
            if sale["action"] == "include":
                end = " – "+sale["last"] if sale["first"] != sale["last"] else ""
                periods.add(sale["market"]+" "+sale["first"]+end)
        evidence = sorted({inv["evidence"][ref]["url"] for ref in sources})
        status = {"include":"Có nguồn","review":"Chờ đối chiếu","exclude":"Sau hạn"}[phone["scope"]]
        yield dict(zip(INDEX,(LABELS[phone["group"]],BRANCH[phone["branch"]],phone["family_id"],
                              phone["generation_id"],phone["market_name"],status,
                              " | ".join(sorted(periods)),len(variants),
                              report["phones"].get(pid,{}).get("verified_variants",0),
                              pending[pid],pid," | ".join(evidence))))


def _html(rows, report, summary):
    groups = []
    for key, label in LABELS.items():
        r = report["groups"][key]
        groups.append(f'<tr><th>{label}</th><td>{r["candidate_phones"]}</td><td>{r["phones"]}</td>'
                      f'<td>{r["variants"]}</td><td>{r["verified_variants"]}</td>'
                      f'<td><a href="{key}-gaps.csv">CSV</a></td></tr>')
    body = []
    for row in rows:
        cells = "".join("<td>"+escape(str(row[INDEX[i]]))+"</td>" for i in (1,4,5,6,7,8))
        urls = row[INDEX[-1]].split(" | ")
        links = " · ".join(f'<a href="{escape(u,quote=True)}" rel="noreferrer">{i}</a>'
                            for i,u in enumerate(urls,1) if u.startswith(("https://","http://")))
        body.append(f'<tr>{cells}<td>{links}</td></tr>')
    return """<!doctype html><html lang="vi"><meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>Danh mục điện thoại Android</title>
<style>
:root{font:16px/1.5 system-ui;color:#182f34;background:#f5f7f7}
body{max-width:1150px;margin:36px auto;padding:0 18px}h1,h2{line-height:1.2;letter-spacing:-.025em}
h1{font-size:clamp(26px,4vw,43px);margin:12px 0}h2{margin:34px 0 13px}
small,a{color:#006455}a{font-weight:600}small{letter-spacing:.07em;font-weight:700}
section{overflow:auto;border:1px solid #cfdbda;border-radius:9px;background:white}
table{border-collapse:collapse;width:100%;font-size:14px}th,td{text-align:left;padding:11px 14px;border-bottom:1px solid #e3e9e9}
thead th{background:#123d3b;color:white;white-space:nowrap}tbody tr:hover{background:#edf7f2}
input{background:white;border:1px solid #a3bcba;border-radius:6px;padding:10px;width:min(90%,400px);font:inherit}
nav{display:flex;gap:20px;flex-wrap:wrap;margin:16px 0}p{max-width:890px}output{margin-left:12px}
</style><small>KIỂM KÊ NGOẠI TUYẾN · """+escape(summary["snapshot"])+"""</small>
<h1>Danh mục điện thoại Android</h1><p>"""+ (
        "Đủ theo bộ nguồn đã chốt." if report["complete"] else
        "Chưa đủ dữ liệu để phát hành. Mốc mở bán của một mẫu chỉ xác nhận mẫu đó đã có mặt tại thị trường ghi trong bảng."
    )+f""" Đã ghi nhận {summary['sale_supported']} trong {len(rows)} tên có nguồn mở bán.
    Còn {summary['review_records']} bản ghi nguồn cần đối chiếu.</p>
<section><table><thead><tr><th>Hãng</th><th>Tên ứng viên</th><th>Có nguồn mở bán</th><th>Biến thể</th>
<th>Đủ bản ổn định</th><th>Mục thiếu</th></tr></thead><tbody>"""+''.join(groups)+"""</tbody></table></section>
<nav><a href="phones.csv">Danh sách máy</a><a href="software-review.csv">Rà soát kho cũ</a>
<a href="years.csv">Đối chiếu theo năm</a><a href="markets.csv">Thị trường</a></nav>
<h2>Tra cứu theo tên hoặc thị trường</h2><p>Khoảng ngày thể hiện độ chính xác của tài liệu nguồn.
Cột cuối dẫn đến các tài liệu trực tuyến. Nhánh Redmi nằm trong nhóm Xiaomi.</p>
<p><input type="search" id="q" placeholder="Ví dụ Pixel 4a hoặc Redmi Note" aria-label="Tìm điện thoại">
<output id="total" aria-live="polite"></output></p>
<section><table><thead><tr><th>Nhánh</th><th>Tên máy</th><th>Mở bán</th><th>Thị trường và ngày</th>
<th>Biến thể</th><th>Đủ bản ổn định</th><th>Nguồn</th></tr></thead>
<tbody id="list">"""+''.join(body)+"""</tbody></table></section>
<script>
const q=document.getElementById('q'),total=document.getElementById('total');
const rows=Array.from(document.querySelectorAll('#list tr')).map(r=>[r,r.textContent.toLowerCase()]);
function filter(){let n=0;const s=q.value.trim().toLowerCase();for(const [row,t] of rows){
row.hidden=!t.includes(s);if(!row.hidden)n++;}total.value=n+' tên máy';}
q.addEventListener('input',filter);filter();
</script></html>"""


def write_summary(folder: Path, lock: Path, root: Path, out: Path):
    if os.path.lexists(out):
        raise FileExistsError("output already exists")
    if out.resolve().is_relative_to(root.resolve()) or out.resolve().is_relative_to(folder.resolve()):
        raise ValueError("summary must be separate from inputs and bundle")
    raw = lock.read_bytes()
    if verify_bundle(folder) or _sha(raw) != _read(folder/"manifest.json")["lock_sha256"]:
        raise ValueError("bundle or input lock mismatch")
    inv = _read(folder/"catalog.json")["inventory"]
    report = _read(folder/"coverage.json")
    rows = sorted(_index(inv,report),key=lambda r:(r[INDEX[0]],r[INDEX[1]],r[INDEX[2]],r[INDEX[4]]))
    history = list(_audit(json.loads(raw),root,inv))
    summary = dict(snapshot=inv["snapshot"],phones=len(rows),sale_supported=report["totals"]["phones"],
                   candidate_occurrences=report["sources"]["total"],groups=report["groups"],
                   review_records=sum(d["action"]=="review" for d in inv["decisions"]),
                   imported_records=Counter(r["source_id"] for r in history),
                   channel_labels=Counter(r["declared_channel"] for r in history),
                   audited_labels=Counter(r["declared_channel"] for r in history if r["source_id"]=="audited"))
    out.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=out.parent) as tmp:
        stage = Path(tmp)/"summary"
        stage.mkdir()
        def csv_file(name, fields, records):
            (stage/name).write_bytes(b"\xef\xbb\xbf"+_csv(fields,records))
        csv_file("phones.csv",INDEX,rows)
        csv_file("software-review.csv",AUDIT,history)
        csv_file("markets.csv",tuple(sorted(report["markets"][0])),report["markets"])
        (stage/"years.csv").write_bytes(b"\xef\xbb\xbf"+(folder/"year-coverage.csv").read_bytes())
        for key in [*LABELS, "unassigned"]:
            csv_file(key+"-gaps.csv",GAP_FIELDS,
                     (g for g in report["gaps"] if (g["group"] or "unassigned")==key))
        (stage/"summary.json").write_bytes(_json(summary))
        (stage/"index.html").write_bytes(_html(rows,report,summary).encode("utf-8"))
        if os.path.lexists(out):
            raise FileExistsError("output already exists")
        stage.rename(out)
    return out/"index.html"
