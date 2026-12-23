#!/usr/bin/env python3
"""
Lái hành trình người dùng của ICOGenerator từ "tạo project" tới "Approve POC" bằng Playwright headless —
output GỌN để agent điều khiển tốn ít token. Xem SKILL.md cùng thư mục.

Mọi lệnh đọc/ghi trạng thái ở <run>/state.json (project id, link chia sẻ, mốc thời gian) và cookie đăng nhập ở
<run>/auth.json, nên các lệnh rời nhau vẫn nối thành một phiên. Chi tiết dài (Product Brief, nội dung màn POC,
transcript) ghi ra file trong <run>/ thay vì in ra.
"""
import argparse
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import time
from pathlib import Path

try:
    sys.stdout.reconfigure(encoding="utf-8", line_buffering=True)
except Exception:
    pass

from playwright.sync_api import sync_playwright, TimeoutError as PwTimeout

REPO = Path(__file__).resolve().parents[3]
BASE = os.environ.get("E2E_BASE", "http://127.0.0.1:5099").rstrip("/")
RUN = Path(os.environ.get("E2E_RUN_DIR") or (Path(tempfile.gettempdir()) / "ico-e2e" / "default"))
MSG_CHARS = int(os.environ.get("E2E_MSG_CHARS", "700"))


# ---------------------------------------------------------------- state & output

def state():
    p = RUN / "state.json"
    return json.loads(p.read_text(encoding="utf-8")) if p.exists() else {}


def save_state(st):
    RUN.mkdir(parents=True, exist_ok=True)
    (RUN / "state.json").write_text(json.dumps(st, ensure_ascii=False, indent=1), encoding="utf-8")


def mark(step, **extra):
    """Ghi mốc thời gian của một bước — báo cáo cuối dựng timeline từ đây."""
    st = state()
    st.setdefault("timeline", []).append({"step": step, "at": time.time(), **extra})
    save_state(st)


def log(line):
    print(line, flush=True)
    RUN.mkdir(parents=True, exist_ok=True)
    with open(RUN / "progress.log", "a", encoding="utf-8") as f:
        f.write(time.strftime("%H:%M:%S ") + line + "\n")


def clip(text, n=MSG_CHARS):
    text = re.sub(r"\n{3,}", "\n\n", (text or "").strip())
    return text if len(text) <= n else text[:n] + f"… [+{len(text) - n} chars]"


def finding(kind, text):
    """Điểm bất thường máy tự phát hiện — gom vào báo cáo cuối."""
    st = state()
    items = st.setdefault("findings", [])
    if not any(i["text"] == text for i in items):
        items.append({"kind": kind, "text": text})
        save_state(st)


def pid_():
    pid = state().get("projectId")
    if not pid:
        sys.exit("No project in state — run `new` first (or `use <projectId>`).")
    return pid


# ---------------------------------------------------------------- browser

class Ui:
    """Một Chromium headless cho một lệnh; cookie đăng nhập giữ ở <run>/auth.json."""

    def __init__(self, width=1440, height=900, guest=False):
        self.width, self.height, self.guest = width, height, guest
        self.errors = []

    def __enter__(self):
        self.pw = sync_playwright().start()
        self.browser = self.pw.chromium.launch()
        auth = RUN / "auth.json"
        kw = {"viewport": {"width": self.width, "height": self.height}}
        if auth.exists() and not self.guest:
            kw["storage_state"] = str(auth)
        self.ctx = self.browser.new_context(**kw)
        self.page = self.ctx.new_page()
        self.page.on("pageerror", lambda e: self.errors.append(str(e).split("\n")[0][:200]))
        self.page.on("dialog", lambda d: d.accept())
        if not self.guest and not auth.exists():
            # LocalRole: vào "/" là có cookie (ReturnUrl có query string bị rơi — vào "/" trước).
            self.page.goto(BASE + "/")
            self.page.wait_for_load_state("networkidle")
        return self

    def __exit__(self, *exc):
        try:
            if not self.guest:
                RUN.mkdir(parents=True, exist_ok=True)
                self.ctx.storage_state(path=str(RUN / "auth.json"))
        finally:
            self.browser.close()
            self.pw.stop()

    def goto(self, path):
        self.page.goto(BASE + path)
        try:
            self.page.wait_for_load_state("networkidle", timeout=8000)
        except PwTimeout:
            pass  # trang có poll/SSE thì không bao giờ "networkidle" — đã load xong là đủ
        time.sleep(1)

    def shot(self, name):
        RUN.mkdir(parents=True, exist_ok=True)
        path = RUN / f"{name}.jpg"
        self.page.screenshot(path=str(path), type="jpeg", quality=60)
        return path


# ---------------------------------------------------------------- app instance

def cmd_up(a):
    """Chạy một instance app riêng (LocalRole=HCP_IDEAAPP_API.ITA.ADMIN, Development) cho test. Cùng DB với appsettings trừ khi --sqlite."""
    if _http_ok():
        log(f"app already answering at {BASE}")
        return
    dll = REPO / "bin" / "Debug" / "net8.0" / "ICOGenerator.dll"
    if a.dll:
        dll = Path(a.dll)
    if not dll.exists():
        sys.exit(f"{dll} not found — run `dotnet build` first (or pass --dll).")
    env = dict(os.environ)
    env.update({
        "ASPNETCORE_ENVIRONMENT": "Development",
        "IdentityServer__LocalRole": "HCP_IDEAAPP_API.ITA.ADMIN",
        "EmployeeApi__SyncCron": "",
        "ASPNETCORE_URLS": BASE,
    })
    if a.sqlite:
        env["ConnectionStrings__DefaultConnection"] = ""
        env.setdefault("Encryption__ApiKeyKey", "verify-key")
    RUN.mkdir(parents=True, exist_ok=True)
    out = open(RUN / "app.log", "w", encoding="utf-8")
    flags = subprocess.CREATE_NEW_PROCESS_GROUP if os.name == "nt" else 0
    proc = subprocess.Popen(["dotnet", str(dll)], cwd=str(REPO), env=env, stdout=out, stderr=subprocess.STDOUT,
                            creationflags=flags)
    st = state(); st["appPid"] = proc.pid; save_state(st)
    for _ in range(90):
        if _http_ok():
            log(f"app up at {BASE} (pid {proc.pid}, log {RUN / 'app.log'})")
            return
        if proc.poll() is not None:
            sys.exit(f"app exited ({proc.returncode}) — see {RUN / 'app.log'}")
        time.sleep(2)
    sys.exit("app did not answer within 180s")


def cmd_down(a):
    pid = state().get("appPid")
    if not pid:
        log("no app started by this run")
        return
    if os.name == "nt":
        subprocess.run(["taskkill", "/PID", str(pid), "/T", "/F"], capture_output=True)
    else:
        os.kill(pid, 15)
    log(f"stopped app pid {pid}")


def _http_ok():
    import urllib.request
    try:
        urllib.request.urlopen(BASE + "/", timeout=3)
        return True
    except Exception as e:
        return getattr(e, "code", None) in (302, 401, 403)


# ---------------------------------------------------------------- project

def cmd_new(a):
    with Ui() as ui:
        ui.goto("/")
        ui.page.get_by_role("button", name="New", exact=True).first.click()
        m = ui.page.locator("#newProject")
        m.locator("input[name=Name]").fill(a.name)
        m.locator("input[name=Description]").fill(a.desc or a.name)
        if a.org:
            m.locator("select[name=OrgUnitCode]").select_option(label=a.org)
        ui.page.get_by_role("button", name="Create Project").click()
        ui.page.wait_for_load_state("networkidle")
        href = ui.page.locator("tr", has_text=a.name).first.locator("a[href*='Requirements?projectId=']").first.get_attribute("href")
        pid = href.split("projectId=")[1]
    st = state(); st["projectId"] = pid; st["projectName"] = a.name; save_state(st)
    mark("project-created")
    log(f"project {a.name} → {pid}")


def cmd_use(a):
    st = state(); st["projectId"] = a.project_id; save_state(st)
    log(f"using project {a.project_id}")


# ---------------------------------------------------------------- chat

CHAT_TEXT = "() => (document.querySelector('#chatMessages')||document.body).innerText"
BUSY = """() => { const i = document.querySelector('#messageInput');
  const t = document.querySelector('#thinkingBox');
  return !i || i.disabled || !!(t && !t.hidden && t.offsetParent !== null); }"""


def open_chat(ui):
    ui.goto(f"/Requirements?projectId={pid_()}")


def wait_reply(ui, timeout=900):
    t0, last, since = time.time(), None, time.time()
    while time.time() - t0 < timeout:
        time.sleep(2)
        cur = ui.page.evaluate(CHAT_TEXT)
        if cur != last:
            last, since = cur, time.time()
        elif not ui.page.evaluate(BUSY) and time.time() - since > 6:
            return time.time() - t0
    return time.time() - t0


def widget(ui):
    """Thứ đang chờ người dùng ở cuối khung chat — một dict nhỏ cho agent / người trả lời giả lập."""
    p = ui.page
    data = p.evaluate(r"""() => {
      const vis = e => e && !e.hidden && e.getAttribute('hidden') === null && e.offsetParent !== null;
      const txt = e => (e ? e.innerText : '').trim();
      const bq = document.querySelector('#batchQuestions');
      if (bq && bq.querySelectorAll('li.batchq-item').length && !bq.hidden) {
        return { kind: 'batch', lead: txt(bq.querySelector('.batchq-lead')),
          questions: [...bq.querySelectorAll('li.batchq-item')].map(li => ({
            q: li.dataset.question, multi: li.dataset.multi === 'true',
            options: [...li.querySelectorAll('button.batchq-choice')].map(b => b.dataset.value) })) };
      }
      const sl = document.querySelector('#suggestionList');
      if (sl && sl.querySelectorAll('button.suggestion-option').length) {
        return { kind: 'choice', multi: sl.dataset.multi === 'true',
          options: [...sl.querySelectorAll('button.suggestion-option')].map(b => b.dataset.suggestion) };
      }
      const write = [...document.querySelectorAll('button')].find(b => /Write Requirement/.test(b.innerText) && vis(b) && !b.disabled);
      if (write) return { kind: 'write' };
      return { kind: 'free' };
    }""")
    bubbles = p.locator("#chatMessages .req-msg.ba:visible")
    data["ba"] = bubbles.last.inner_text() if bubbles.count() else ""
    cov = p.locator("#coverageProgressText")
    data["coverage"] = cov.inner_text() if cov.count() else ""
    if "**" in data["ba"]:
        finding("ui", "Tin BA hiển thị markdown thô (`**`).")
    return data


def show(w):
    lines = [f"[{w['kind']}] coverage: {w.get('coverage', '')}", "BA: " + clip(w.get("ba", ""))]
    if w["kind"] == "choice":
        lines.append("options" + (" (multi)" if w["multi"] else "") + ":")
        lines += [f"  {i + 1}. {o}" for i, o in enumerate(w["options"])]
    elif w["kind"] == "batch":
        for qi, q in enumerate(w["questions"]):
            lines.append(f"Q{qi + 1}{' (multi)' if q['multi'] else ''}: {q['q']}")
            lines += [f"    {i + 1}. {o}" for i, o in enumerate(q["options"])]
    log("\n".join(lines))
    with open(RUN / "transcript.md", "a", encoding="utf-8") as f:
        f.write("\n\n### BA\n" + w.get("ba", "") + "\n" + json.dumps({k: v for k, v in w.items() if k != "ba"}, ensure_ascii=False) + "\n")


def _user(text):
    with open(RUN / "transcript.md", "a", encoding="utf-8") as f:
        f.write("\n\n### USER\n" + text + "\n")


def do_say(ui, text, attach=None):
    if attach:
        ui.page.set_input_files("#attachImageInput", attach)
        time.sleep(2)
    ui.page.fill("#messageInput", text)
    ui.page.click("button[type=submit]:has-text('➤')")
    _user(text + (f"\n(attached: {', '.join(Path(x).name for x in attach)})" if attach else ""))


def do_pick(ui, choices, other=None):
    sl = ui.page.locator("#suggestionList")
    multi = sl.get_attribute("data-multi") == "true"
    if not multi and other and choices:
        # Chọn MỘT: bấm chip là gửi ngay, ô "Ý khác" biến mất — gộp nhãn chip vào câu tự nhập rồi gửi một lần.
        # data-suggestion, không phải inner_text — chip có badge số thứ tự, lọt vào câu gửi thành "Nhãn⏎1. …".
        chip = sl.locator("button.suggestion-option").nth(int(choices[0]) - 1)
        label = (chip.get_attribute("data-suggestion") or chip.inner_text()).strip()
        other, choices = f"{label}. {other}", []
    for c in choices:
        sl.locator("button.suggestion-option").nth(int(c) - 1).click()
        time.sleep(0.3)
    if other:
        sl.locator("textarea.suggestion-other-input").fill(other)
    if multi or other or not choices:
        sl.get_by_role("button", name=re.compile("Gửi")).last.click()
    _user(f"pick {choices} other={other!r}")


def _ints(x):
    return [v for v in (x if isinstance(x, list) else [x]) for v in (_ints(v) if isinstance(v, list) else [v])
            if isinstance(v, int) and not isinstance(v, bool)]


def _flat(x):
    """Một câu trả lời → danh sách phẳng số/chữ (model nhỏ hay lồng mảng: [0, 1, [6, "chữ"]])."""
    return [v for v in (x if isinstance(x, list) else [x]) for v in (_flat(v) if isinstance(v, list) else [v])]


def do_batch(ui, answers):
    items = ui.page.locator("#batchQuestions li.batchq-item")
    # Model nhỏ hay đếm từ 0 — nth(0 - 1) là nth(-1) = bấm nhầm lựa chọn CUỐI. Thấy số 0 thì coi cả lượt là đếm từ 0.
    shift = 1 if 0 in _ints(answers) else 0
    answers = [None if a is None else [v + shift if isinstance(v, int) else v for v in _flat(a)] for a in answers]
    for i, ans in enumerate(answers):
        if ans is None:
            continue
        it = items.nth(i)
        for part in (ans if isinstance(ans, list) else [ans]):
            if isinstance(part, int):
                it.locator("button.batchq-choice").nth(part - 1).click()
            elif isinstance(part, str) and part.strip():
                it.locator("textarea.batchq-answer").fill(part)
    ui.page.click("#batchQuestionsSendBtn")
    _user(f"batch {json.dumps(answers, ensure_ascii=False)}")


def _turn(ui, action):
    action()
    t = wait_reply(ui)
    w = widget(ui)
    # BA hứa hỏi ("…nhé:") mà widget chưa kịp hiện — chờ thêm, đừng để người trả lời giả lập trả lời vào khoảng trống.
    for _ in range(10):
        if w["kind"] != "free" or not w.get("ba", "").rstrip().endswith(":"):
            break
        time.sleep(2)
        w = widget(ui)
    w["secs"] = round(t)
    log(f"(reply in {round(t)}s)")
    show(w)
    return w


def cmd_say(a):
    with Ui() as ui:
        open_chat(ui)
        attach = [str(Path(x).resolve()) for x in a.attach.split(";")] if a.attach else None
        _turn(ui, lambda: do_say(ui, a.text if a.text != "-" else sys.stdin.read(), attach))


def cmd_pick(a):
    with Ui() as ui:
        open_chat(ui)
        choices = [int(x) for x in a.choices.split(",") if x.strip()] if a.choices else []
        _turn(ui, lambda: do_pick(ui, choices, a.other))


def cmd_batch(a):
    with Ui() as ui:
        open_chat(ui)
        _turn(ui, lambda: do_batch(ui, json.loads(a.answers)))


def cmd_state(a):
    with Ui() as ui:
        open_chat(ui)
        show(widget(ui))


# ---------------------------------------------------------------- Write Requirement / Brief

def _wr_count(ui):
    # Đếm dấu "xong", không đếm chữ "Write Requirement": panel kết quả nuốt bong bóng lời mời nên số chữ đó
    # không tăng sau một lượt viết thành công.
    return ui.page.evaluate(CHAT_TEXT).count("Tài liệu đã sẵn sàng")


def wait_write(ui, before, timeout=1800, ba_before=None):
    """Chờ panel Write Requirement MỚI xong. Tải lại trang định kỳ (panel live có thể kẹt).

    ba_before (tin BA cuối lúc bắt đầu chờ): khi có, BA HỎI LẠI trong khung chat (câu hỏi gộp / lựa chọn / cổng Write,
    hoặc một tin mới kết thúc bằng "?") thì trả (False, "asked") ngay — vòng ghi chú Brief cho BA trả lời lượt ghi chú
    TRƯỚC, còn chỗ hở thì nó hỏi chứ không soạn (docs/requirement-flow.md). Ca gốc: E2E "Bosch Connect", ghi chú
    "thiếu Messenger/Profile" chờ 30 phút ra timeout rồi duyệt Brief cũ.

    Không dựa riêng vào "tin BA có MỚI không": ba_before đọc sau khi bấm thì có thể đã là chính câu BA vừa hỏi. Khung
    chat đứng yên 4 nhịp liền (~1 phút), không lượt soạn nào đang chạy, nghĩa là đang chờ người dùng."""
    t0, idle = time.time(), 0
    while time.time() - t0 < timeout:
        time.sleep(15)
        open_chat(ui)
        txt = ui.page.evaluate(CHAT_TEXT)
        tail = txt[txt.rfind("Write Requirement"):]
        if txt.count("Tài liệu đã sẵn sàng") > before:
            if "Vòng sửa không chạy được" in tail:
                finding("brief", "Tự soát Brief phát hiện vấn đề nhưng vòng sửa không chạy được — bản nháp đưa ra còn lỗi đã biết.")
            return True, round(time.time() - t0)
        if ("thất bại" in tail or "Thử lại" in tail) and "Agent đang xử lý" not in tail:
            return False, clip(tail, 400)
        busy = ui.page.evaluate(BUSY) or "Agent đang xử lý" in tail
        idle = 0 if busy else idle + 1
        if ba_before is not None and idle >= 4:
            return False, "asked"
        if ba_before is not None and not busy:
            w = widget(ui)
            fresh = w.get("ba", "") != ba_before
            if w["kind"] in ("batch", "choice") or (w["kind"] == "write" and fresh) or (w["kind"] == "free" and fresh and w.get("ba", "").rstrip().endswith("?")):
                return False, "asked"
    return False, "timeout"


def cmd_write(a):
    with Ui() as ui:
        open_chat(ui)
        before = _wr_count(ui)
        ui.page.get_by_role("button", name="Write Requirement").last.click()
        mark("write-requirement-start")
        ok, info = wait_write(ui, before)
        mark("write-requirement-end", ok=ok)
        log(f"write requirement: {'OK in ' + str(info) + 's' if ok else 'FAILED: ' + str(info)}")
        if ok:
            _dump_brief(ui)


def _open_brief(ui):
    ui.page.locator(".brief-card").first.click()
    time.sleep(2.5)
    return ui.page.locator("#requirementModal")


def _dump_brief(ui):
    m = _open_brief(ui)
    text = m.inner_text()
    n = len(list(RUN.glob("brief_v*.txt"))) + 1
    path = RUN / f"brief_v{n}.txt"
    path.write_text(text, encoding="utf-8")
    heads = [l for l in text.splitlines() if l.strip() and len(l) < 60 and not l.strip().endswith(".")][:30]
    log(f"brief saved → {path} ({len(text)} chars). Sections: " + " / ".join(heads[8:24]))
    return path


def cmd_brief(a):
    with Ui() as ui:
        open_chat(ui)
        _dump_brief(ui)


SELECT_JS = r"""(a) => {
  const root = document.querySelector('#requirementModal');
  const w = document.createTreeWalker(root, NodeFilter.SHOW_TEXT);
  let n; while ((n = w.nextNode())) { const i = n.data.indexOf(a); if (i >= 0) {
    n.parentElement.scrollIntoView({block:'center'});
    const r = document.createRange(); r.setStart(n, i); r.setEnd(n, i + a.length);
    const s = getSelection(); s.removeAllRanges(); s.addRange(r);
    const b = r.getBoundingClientRect();
    n.parentElement.dispatchEvent(new MouseEvent('mouseup', {bubbles:true, clientX:b.right, clientY:b.bottom}));
    document.dispatchEvent(new Event('selectionchange')); return true; } }
  return false; }"""


def add_brief_note(ui, text, anchor=None):
    """Ghi chú gắn đoạn (anchor phải nằm trong MỘT node chữ) hoặc ghi chú chung. Trả về kiểu đã ghi."""
    kind = "general"
    if anchor and ui.page.evaluate(SELECT_JS, anchor):
        time.sleep(0.8)
        btn = ui.page.get_by_role("button", name="＋ Ghi chú")
        if btn.count():
            btn.first.click()
            kind = "anchored"
    if kind == "general":
        ui.page.click("#briefAddNoteBtn")
        if anchor:
            text = f"Ở đoạn “{anchor}”: {text}"
    time.sleep(0.8)
    ui.page.locator("textarea:visible").last.fill(text)
    ui.page.get_by_role("button", name="Lưu ghi chú").click()
    time.sleep(1)
    return kind


def cmd_brief_note(a):
    with Ui() as ui:
        open_chat(ui)
        _open_brief(ui)
        kind = add_brief_note(ui, a.text, a.anchor)
        log(f"note saved ({kind}); total notes: {ui.page.inner_text('#briefNotesCount')}")


def send_brief_notes(ui, persona=None, model=None, max_answers=6):
    """Gửi ghi chú Brief rồi chờ bản mới. Có persona (autopilot) thì BA hỏi lại bao nhiêu lượt cũng được persona trả
    lời (tối đa max_answers), cổng Write hiện ra thì bấm — như người dùng thật, không ngồi chờ tới timeout."""
    before = _wr_count(ui)
    ba0 = widget(ui).get("ba", "")
    ui.page.get_by_role("button", name="✎ Gửi ghi chú cho BA sửa").click()
    mark("brief-notes-sent")
    ok, info = wait_write(ui, before, ba_before=ba0 if persona else None)
    answers = 0
    while info == "asked" and answers < max_answers:
        open_chat(ui)
        w = widget(ui)
        answers += 1
        log(f"BA asked after the brief notes ({answers}): {clip(w.get('ba', ''), 160)}")
        if w["kind"] == "write":
            ui.page.get_by_role("button", name="Write Requirement").last.click()
        else:
            # Trả lời xong BA thường mời bấm Write ngay trong CHÍNH tin trả lời — bấm luôn, đừng chờ một tin "mới"
            # (ca E2E "Bosch Connect" v2: cổng Write hiện ra sau câu trả lời, vòng chờ đợi đủ 30 phút rồi timeout).
            after = _turn(ui, answer_turn(ui, w, persona, model))
            if after["kind"] == "write":
                ui.page.get_by_role("button", name="Write Requirement").last.click()
        ba0 = widget(ui).get("ba", "")
        ok, info = wait_write(ui, before, ba_before=ba0)
    if answers:
        mark("brief-notes-answered", answers=answers)
    if not ok:
        finding("brief", f"Ghi chú Brief không ra bản mới ({clip(str(info), 120)}) — bước sau đang làm việc trên Brief CŨ.")
    mark("brief-revised", ok=ok)
    log(f"brief revision: {'OK in ' + str(info) + 's' if ok else 'FAILED: ' + str(info)}")
    return ok


def cmd_brief_send(a):
    with Ui() as ui:
        open_chat(ui)
        _open_brief(ui)
        if send_brief_notes(ui):
            _dump_brief(ui)


def cmd_approve_brief(a):
    with Ui() as ui:
        open_chat(ui)
        _open_brief(ui)
        # App hỏi lại bằng confirm() khi ghi chú chưa vào bản nháp, mà Ui tự bấm OK mọi hộp thoại ⇒ phải tự dừng ở đây.
        if ui.page.locator(".brief-stale-note").count() and not getattr(a, "accept_stale", False):
            finding("brief", "Ghi chú đã gửi CHƯA vào bản nháp — dừng, không duyệt Brief cũ.")
            sys.exit("approve-brief: Brief is stale (BA still asking). Answer the BA, or pass --accept-stale.")
        ui.page.get_by_role("button", name="Approve this requirement").click()
        time.sleep(3)
        mark("brief-approved")
        log("brief approved")


# ---------------------------------------------------------------- permission matrix

def cmd_perm(a):
    """Tóm tắt bảng phân quyền: vai, số dòng, các dòng không vai nào có quyền."""
    with Ui() as ui:
        open_chat(ui)
        ui.page.click("#permissionMatrixOpen")
        time.sleep(2)
        rows = ui.page.locator("#permissionMatrix").evaluate(r"""e => [...e.querySelectorAll('tr')].filter(tr => tr.querySelector('select')).map(tr => ({
            name: (tr.querySelector('td,th').innerText || '').trim().split(String.fromCharCode(10))[0].slice(0, 90),
            cells: [...tr.querySelectorAll('select')].map(s => (s.options[s.selectedIndex] || {}).text || '?') }))""")
        roles = [x.strip() for x in ui.page.locator("#permissionModal input.permrole-name").evaluate_all("e => e.map(x => x.value)")]
    empty = [r["name"] for r in rows if all(c.strip() in ("—", "-", "") for c in r["cells"])]
    (RUN / "permissions.json").write_text(json.dumps({"roles": roles, "rows": rows}, ensure_ascii=False, indent=1), encoding="utf-8")
    log(f"roles ({len(roles)}): {', '.join(roles)}")
    log(f"rows: {len(rows)}, rows with NO role: {len(empty)}")
    for n in empty[:15]:
        log("  - " + n)
    if empty:
        finding("permissions", f"{len(empty)}/{len(rows)} dòng bảng phân quyền không vai nào có quyền (có thể là tác vụ tự động của hệ thống): " + "; ".join(empty[:6]))


# ---------------------------------------------------------------- pipeline (spec + POC)

def _status(ui):
    r = ui.page.request.get(BASE + f"/AgentDashboard/WorkflowStatus?projectId={pid_()}")
    try:
        return r.json()
    except Exception:
        return {}


def _requirements_failure(ui):
    open_chat(ui)
    txt = ui.page.evaluate(CHAT_TEXT)
    tail = txt[-1500:]
    if "Workflow thất bại" in tail or "↻ Thử lại" in tail:
        return clip(tail[tail.rfind("thất bại") - 200:], 500)
    return None


def wait_poc_gate(ui, timeout, require_running=False):
    """Chờ tới cổng POC (WaitingForHuman @ PocPreview). require_running: phải thấy run chạy lại trước (vòng sửa)."""
    t0, seen_running, last, polls = time.time(), not require_running, None, 0
    while time.time() - t0 < timeout:
        polls += 1
        s = _status(ui)
        sig = (s.get("runStatus"), s.get("currentStage"))
        if sig != last:
            log(f"  [{round(time.time() - t0)}s] run={sig[0]} stage={sig[1]}")
            last = sig
        if s.get("runStatus") in ("Running", "Queued"):
            seen_running = True
        if seen_running and s.get("runStatus") == "WaitingForHuman" and s.get("currentStage") == "PocPreview":
            return True, round(time.time() - t0)
        if s.get("runStatus") == "Failed":
            return False, clip(s.get("error") or s.get("errorMessage") or json.dumps(s, ensure_ascii=False), 500)
        # Chưa có run delivery: bước AI Design Spec (run phía Requirements) có thể đã hỏng — soát mỗi ~2 phút.
        if not s.get("hasWorkflow") and polls % 6 == 0:
            fail = _requirements_failure(ui)
            if fail:
                return False, "AI Design Spec failed: " + fail
        time.sleep(20)
    return False, "timeout"


def cmd_wait_poc(a):
    with Ui() as ui:
        ok, info = wait_poc_gate(ui, a.timeout, require_running=a.revision)
        mark("poc-gate" if ok else "poc-failed", ok=ok)
        log(f"POC gate: {'reached in ' + str(info) + 's' if ok else 'FAILED: ' + str(info)}")
        if not ok:
            sys.exit(2)


def cmd_retry(a):
    with Ui() as ui:
        s = _status(ui)
        if s.get("hasWorkflow") and s.get("runKind") == "Requirement":
            # Run Write Requirement hỏng: nút thử lại nằm trong panel ở khung chat, Agent Dashboard không có.
            open_chat(ui)
            ui.page.locator("#chatMessages .wf-retry-btn").last.click()
            log("clicked ↻ Thử lại on the Write Requirement panel")
        elif s.get("hasWorkflow"):
            ui.goto(f"/AgentDashboard?projectId={pid_()}")
            btn = "#dg-restart-btn" if a.scratch else "#dg-retry-btn"
            ui.page.click(btn)
            log(f"clicked {btn} on Agent Dashboard")
        else:
            open_chat(ui)
            ui.page.locator("#chatMessages button", has_text="Thử lại").last.click()
            log("clicked ↻ Thử lại on Requirements")
        mark("retry")


# ---------------------------------------------------------------- POC review

def cmd_poc_check(a):
    """Duyệt mọi vai × mọi mục menu của bản demo; gom lỗi JS và nội dung chữ của từng màn (ghi file)."""
    report, screens_txt = [], []
    with Ui() as ui:
        ui.goto(f"/Projects/Mockup?projectId={pid_()}")
        load_errors = list(ui.errors)
        roles = ui.page.locator("#viewAsList .view-as-item").all_inner_texts()
        seen = set()
        for ri, role in enumerate(roles):
            ui.page.locator("#viewAsList .view-as-item").nth(ri).click()
            time.sleep(0.5)
            items = ui.page.locator(".sidebar-nav .nav-item:visible")
            names = [n.strip() for n in items.all_inner_texts()]
            report.append(f"- {role}: {', '.join(names) or '(no menu)'}")
            for i, name in enumerate(names):
                e0 = len(ui.errors)
                try:
                    items.nth(i).click(timeout=3000)
                    time.sleep(0.6)
                except PwTimeout:
                    continue
                if name in seen:
                    continue
                seen.add(name)
                view = ui.page.locator(".page-view.active, section.page-view:visible").first
                body = view.inner_text() if view.count() else ""
                screens_txt.append(f"\n## {name} (as {role})\n{clip(body, 2500)}")
                if ui.errors[e0:]:
                    report.append(f"    JS error on {name}: {ui.errors[e0]}")
                if a.shots:
                    ui.shot(f"poc_{re.sub(r'[^A-Za-z0-9]+', '_', name)}")
        ui.goto(f"/Projects/PocReview?projectId={pid_()}")
        badge = ui.page.locator("#pocTechOpen").inner_text().replace("\n", " ")
        ui.page.click("#pocTechOpen")
        time.sleep(2)
        tech = ui.page.locator(".modal:visible").last.inner_text()
    (RUN / "poc-screens.md").write_text("\n".join(screens_txt), encoding="utf-8")
    (RUN / "poc-tech.txt").write_text(tech, encoding="utf-8")
    summary = [l for l in tech.splitlines() if re.search(r"PASS|coverage|scenario|click-through|warning", l, re.I)][:6]
    st = state(); st["pocCheck"] = {"badge": badge, "summary": summary, "loadErrors": load_errors, "screens": len(seen)}; save_state(st)
    log(f"{badge} · screens: {len(seen)} · page-load JS errors: {len(load_errors)}")
    for l in summary:
        log("  " + l.strip())
    for e in load_errors[:3]:
        log("  load error: " + e)
    log("menus per role:\n" + "\n".join(report))
    log(f"screen texts → {RUN / 'poc-screens.md'}; tech details → {RUN / 'poc-tech.txt'}")
    if load_errors:
        finding("poc", f"Bản demo có {len(load_errors)} lỗi JS ngay lúc tải trang: {load_errors[0]}")


def _review(ui):
    ui.goto(f"/Projects/PocReview?projectId={pid_()}")
    return ui.page


def _pin(ui, on):
    active = ui.page.locator("#pinModeBtn").evaluate("b => b.classList.contains('active') || b.getAttribute('aria-pressed') === 'true'")
    if active != on:
        ui.page.click("#pinModeBtn")
        time.sleep(0.5)


def cmd_poc_note(a):
    """Ghim ghi chú lên một phần tử của demo (vai → màn → phần tử chứa chữ/CSS), hoặc ghi chú theo màn (--general)."""
    with Ui() as ui:
        _review(ui)
        if a.general:
            ui.page.get_by_role("button", name="Add Note").click()
            dlg = ui.page.locator(".modal:visible").last
            if a.screen:
                # poc-screens.md đặt tiêu đề "Tên màn (as Vai)" — người trả lời hay chép cả đuôi.
                screen = re.sub(r"\s*\(as [^)]*\)\s*$", "", a.screen).strip()
                labels = dlg.locator("#pocNoteScreen option").all_inner_texts()
                match = next((l for l in labels if l.strip().lower() == screen.lower()), None)
                if match:
                    dlg.locator("#pocNoteScreen").select_option(label=match)
                else:
                    log(f"screen «{screen}» not in the list — note saved without a screen")
            dlg.locator("#pocCommentText").fill(a.text)
            dlg.get_by_role("button", name="Save note").click()
        else:
            fr = ui.page.frame_locator("iframe").first
            _pin(ui, False)
            if a.role:
                fr.locator("#viewAsList .view-as-item", has_text=a.role).first.click()
                time.sleep(0.4)
            if a.screen:
                fr.locator(".sidebar-nav .nav-item:visible", has_text=a.screen).first.click()
                time.sleep(0.6)
            _pin(ui, True)
            target = fr.locator(a.target[4:]) if a.target.startswith("css:") else fr.get_by_text(a.target)
            target.first.click()
            time.sleep(0.8)
            dlg = ui.page.locator(".modal:visible", has_text="Note for element").last
            dlg.locator("textarea").fill(a.text)
            dlg.get_by_role("button", name="Save note").click()
            _pin(ui, False)
        time.sleep(1)
        log(ui.page.get_by_text("Notes on the POC").first.inner_text())
    mark("poc-note")


def cmd_share(a):
    with Ui() as ui:
        _review(ui)
        ui.page.click("#pocShareOpen")
        dlg = ui.page.locator(".modal:visible").last
        dlg.locator("#pocShareLabel").type(a.to, delay=60)
        time.sleep(2.5)
        sugg = ui.page.locator(".modal:visible [role=option]:visible")
        if sugg.count():
            sugg.first.click()
        dlg.locator("#pocShareCreate").click()
        time.sleep(2)
        link = dlg.locator("a[href*='/poc-share/'], input[readonly]").evaluate_all("e => e.map(x => x.href || x.value)")
    link = [l for l in link if "/poc-share/" in l][-1]
    st = state(); st["shareLink"] = link; save_state(st)
    mark("shared")
    log(f"share link → {link}")


def cmd_guest_note(a):
    link = a.link or state().get("shareLink")
    if not link:
        sys.exit("No share link — run `share` first.")
    with Ui(guest=True) as ui:
        ui.page.goto(link)
        ui.page.wait_for_load_state("networkidle")
        time.sleep(2)
        ui.page.get_by_role("button", name="Add Note").click()
        dlg = ui.page.locator(".modal:visible").last
        if a.screen:
            dlg.locator("select").first.select_option(label=a.screen)
        dlg.locator("textarea").fill(a.text)
        dlg.get_by_role("button", name="Save note").click()
        time.sleep(1.2)
        ui.page.get_by_role("button", name=re.compile("Send Note")).first.click()   # confirm() tự accept
        time.sleep(2)
    mark("guest-note")
    log("guest note sent")


def cmd_send_notes(a):
    """Gửi ghi chú POC đi xử lý. --all-fix: dồn mọi ghi chú vào nhóm 'Fix POC' (vá demo, không sửa tài liệu)."""
    with Ui() as ui:
        _review(ui)
        ui.page.get_by_role("button", name=re.compile("Send note", re.I)).click()
        dlg = ui.page.locator(".modal:visible").last
        # Bảng phân nhóm chỉ hiện sau khi model triage xong; bấm sớm hơn là không thấy nút nào để chuyển.
        dlg.locator(".poc-dispatch-item").first.wait_for(timeout=180000)
        if a.all_fix:
            btn = dlg.locator("button.poc-dispatch-move[data-group=fix]")
            for _ in range(60):
                if not btn.count():
                    break
                btn.first.click()
                time.sleep(0.4)
            if btn.count():
                finding("poc", f"{btn.count()} ghi chú không chuyển được sang nhóm sửa POC — có thể kéo theo soạn lại Brief.")
        groups = [l for l in dlg.inner_text().splitlines() if re.match(r"^\s*(🛠|🧭|↩)", l)]
        log("triage: " + " | ".join(g.strip() for g in groups))
        dlg.locator("button.btn-primary:visible, button.btn.primary:visible").last.click()
        time.sleep(3)
    mark("poc-notes-sent", allFix=a.all_fix)


def cmd_approve_poc(a):
    with Ui() as ui:
        _review(ui)
        ui.page.click("#pocAcceptBtn")
        time.sleep(1.5)
        m = ui.page.locator(".modal:visible").last
        msg = m.inner_text()
        if "Warning" in msg:
            finding("poc", "Approve POC khi máy kiểm còn đỏ: " + clip(msg, 300))
        m.get_by_role("button", name="Approve POC").click()
        time.sleep(3)
        ok = ui.page.locator("#pocWithdrawApproveBtn, button:has-text('Withdraw Approve')").count() > 0
    mark("poc-approved", ok=ok)
    log("POC approved" if ok else "POC approve FAILED")


# ---------------------------------------------------------------- report

PHASE_SQL = """SELECT CASE
 WHEN Purpose IN ('BAUxInventory','UiUxBlueprint','UiUxBlueprintRevision','BAPermissionMatrixDraft','BAPermissionMatrixPatch','BAProductBrief','BAProductBriefReview','BAProductBriefRevision') THEN '2-write-requirement'
 WHEN Purpose LIKE 'BAAiDesignSpec%' OR Purpose = 'BAUatScenarios' THEN '3-spec'
 WHEN AgentName = 'Developer' OR Purpose LIKE 'Poc%' OR Purpose LIKE 'UiUxPoc%' THEN '4-poc'
 WHEN Purpose LIKE 'BAPocFeedback%' THEN '4-poc'
 ELSE '1-interview' END AS phase,
 COUNT(*) AS calls, SUM(1 - CAST(IsSuccess AS int)) AS failed, SUM(DurationMs) / 1000 AS secs,
 MAX(DurationMs) / 1000 AS max_secs, SUM(PromptTokens) AS prompt, SUM(CompletionTokens) AS completion,
 SUM(CachedPromptTokens) AS cached
 FROM AgentModelCallLogs WHERE ProjectId = '{pid}' GROUP BY CASE
 WHEN Purpose IN ('BAUxInventory','UiUxBlueprint','UiUxBlueprintRevision','BAPermissionMatrixDraft','BAPermissionMatrixPatch','BAProductBrief','BAProductBriefReview','BAProductBriefRevision') THEN '2-write-requirement'
 WHEN Purpose LIKE 'BAAiDesignSpec%' OR Purpose = 'BAUatScenarios' THEN '3-spec'
 WHEN AgentName = 'Developer' OR Purpose LIKE 'Poc%' OR Purpose LIKE 'UiUxPoc%' THEN '4-poc'
 WHEN Purpose LIKE 'BAPocFeedback%' THEN '4-poc'
 ELSE '1-interview' END ORDER BY 1"""

FAIL_SQL = """SELECT Purpose, HttpStatusCode, DurationMs / 1000 AS secs FROM AgentModelCallLogs
 WHERE ProjectId = '{pid}' AND IsSuccess = 0 ORDER BY CreatedAt"""


# ---------------------------------------------------------------- delivery pipeline (sau Approve POC)

def cmd_delivery(a):
    """Agent Dashboard: status | approve | mode-techlead | retry | wait <stage[,stage]> — các bước sau cổng POC."""
    with Ui() as ui:
        s, p = _status(ui), ui.page
        if a.action == "status":
            log(f"run={s.get('runStatus')} stage={s.get('currentStage')} next={s.get('nextStageTitle')}")
            for n in s.get("gateNotices") or []:
                log(f"  ! {n['title']}" + "".join(f"\n    - {clip(i, 300)}" for i in n["items"]))
            for t in s.get("tasks", []):
                log(f"  {t['type']}: {t['status']}" + (f" — {clip(t['error'], 300)}" if t.get("error") else ""))
            return
        if a.action == "wait":
            want, t0, last = (a.stages or "").split(","), time.time(), None
            while time.time() - t0 < a.timeout:
                s = _status(ui)
                sig = (s.get("runStatus"), s.get("currentStage"))
                if sig != last:
                    log(f"  [{round(time.time() - t0)}s] run={sig[0]} stage={sig[1]}")
                    last = sig
                if sig[0] in ("Failed", "Completed", "Canceled") or (sig[0] == "WaitingForHuman" and sig[1] in want):
                    mark("gate-" + str(sig[1]), status=sig[0])
                    if sig[0] == "Failed":
                        err = " | ".join(t["error"] for t in s.get("tasks", []) if t.get("error"))
                        finding("delivery", f"{sig[1]} thất bại: {clip(err, 400)}")
                        sys.exit(2)
                    return
                time.sleep(15)
            sys.exit(f"delivery wait: timeout at {last}")

        ui.goto(f"/AgentDashboard?projectId={pid_()}")
        time.sleep(3)  # nút cổng do lượt poll đầu bật
        if a.action == "approve":
            p.locator("#dg-approve-form button").click()
        elif a.action == "retry":
            p.locator("#dg-retry-btn").click()
        elif a.action == "mode-techlead":
            p.click("button[aria-label='Edit delivery configuration']")
            p.check("#generation-mode-techlead")
            p.locator("#delivery-config-modal button[type=submit]").click()
        time.sleep(3)
        for m in p.locator(".alert:visible, .toast:visible, .flash:visible").all_inner_texts():
            log("  " + clip(m, 300))
        s = _status(ui)
        mark(f"delivery-{a.action}", stage=s.get("currentStage"))
        log(f"{a.action}: run={s.get('runStatus')} stage={s.get('currentStage')}")


def db_query(sql):
    """SQL Server (sqlcmd, theo appsettings) hoặc Sqlite (connection string rỗng). Trả list[dict] hoặc None."""
    conn = os.environ.get("E2E_DB")
    if conn is None:
        try:
            # .NET chấp nhận chú thích // và dấu phẩy thừa trong appsettings.json, json của Python thì không.
            raw = (REPO / "appsettings.json").read_text(encoding="utf-8-sig")
            raw = re.sub(r"^\s*//.*$", "", raw, flags=re.M)
            cfg = json.loads(re.sub(r",(\s*[}\]])", r"\1", raw))
            conn = cfg.get("ConnectionStrings", {}).get("DefaultConnection", "")
        except Exception:
            conn = ""
    if not conn.strip():
        import sqlite3
        db = REPO / "ICOGenerator.db"
        if not db.exists():
            return None
        c = sqlite3.connect(str(db)); c.row_factory = sqlite3.Row
        return [dict(r) for r in c.execute(sql.replace("CAST(IsSuccess AS int)", "IsSuccess"))]
    parts = dict(p.split("=", 1) for p in conn.split(";") if "=" in p)
    low = {k.strip().lower(): v.strip() for k, v in parts.items()}
    server = low.get("server") or low.get("data source")
    database = low.get("database") or low.get("initial catalog")
    args = ["sqlcmd", "-S", server, "-d", database, "-W", "-s", "\t", "-Q", "SET NOCOUNT ON; " + sql.replace("\n", " ")]
    if low.get("trusted_connection", "").lower() in ("true", "yes") or low.get("integrated security", "").lower() in ("true", "sspi"):
        args.insert(1, "-E")
    else:
        args[1:1] = ["-U", low.get("user id", ""), "-P", low.get("password", "")]
    if not shutil.which("sqlcmd"):
        return None
    out = subprocess.run(args, capture_output=True).stdout.decode("utf-8", "replace").splitlines()
    out = [l for l in out if l.strip() and not set(l.strip()) <= set("-\t")]
    if not out:
        return []
    head = out[0].split("\t")
    return [dict(zip(head, l.split("\t"))) for l in out[1:]]


def cmd_report(a):
    st = state()
    pid = pid_().upper()
    lines = [f"# E2E report — {st.get('projectName', '')} ({pid})", ""]
    tl = st.get("timeline", [])
    if tl:
        lines.append("## Timeline")
        t0 = tl[0]["at"]
        for e in tl:
            extra = {k: v for k, v in e.items() if k not in ("step", "at")}
            lines.append(f"- +{round((e['at'] - t0) / 60, 1)} min · {e['step']}" + (f" {extra}" if extra else ""))
        lines.append("")
    rows = db_query(PHASE_SQL.format(pid=pid))
    if rows:
        lines.append("## LLM calls by phase (USD ≈ Sonnet: in 2, cache-read 0.1, out 10 per 1M)")
        lines.append("| phase | calls | failed | minutes | max call s | prompt k | cached k | out k | ≈USD |")
        lines.append("|---|---|---|---|---|---|---|---|---|")
        total = 0.0
        for r in rows:
            p, c, o = int(r["prompt"] or 0), int(r["cached"] or 0), int(r["completion"] or 0)
            usd = ((p - c) * 2 + c * 0.1 + o * 10) / 1e6
            total += usd
            lines.append(f"| {r['phase']} | {r['calls']} | {r['failed']} | {round(int(r['secs'] or 0) / 60, 1)} | {r['max_secs']} | {p // 1000} | {c // 1000} | {o // 1000} | {usd:.2f} |")
        lines.append(f"\nTotal ≈ {total:.2f} USD")
        fails = db_query(FAIL_SQL.format(pid=pid)) or []
        if fails:
            lines.append("\nFailed calls: " + "; ".join(f"{f['Purpose']}({f['HttpStatusCode'] or 'cut'}, {f['secs']}s)" for f in fails))
        lines.append("")
    pc = st.get("pocCheck")
    if pc:
        lines.append("## POC self-check")
        lines.append(f"- {pc['badge']}, screens visited: {pc['screens']}, page-load JS errors: {len(pc['loadErrors'])}")
        lines += [f"- {s.strip()}" for s in pc["summary"]]
        lines.append("")
    fs = st.get("findings", [])
    if fs:
        lines.append("## Machine-detected findings")
        lines += [f"- [{f['kind']}] {f['text']}" for f in fs]
    text = "\n".join(lines)
    (RUN / "report.md").write_text(text, encoding="utf-8")
    print(text)


# ---------------------------------------------------------------- autopilot

def claude_bin():
    env = os.environ.get("E2E_CLAUDE_BIN")
    if env:
        return env
    for name in ("claude.exe", "claude"):
        p = shutil.which(name)
        if p:
            return p
    home = Path.home()
    hits = sorted(home.glob(".vscode/extensions/anthropic.claude-code*/resources/native-binary/claude*"))
    return str(hits[-1]) if hits else None


ANSWERER_SYSTEM = """Bạn ĐÓNG VAI người dùng nghiệp vụ trong một buổi phỏng vấn yêu cầu phần mềm với một BA (AI).
Mọi điều bạn biết nằm trong HỒ SƠ NGƯỜI DÙNG. Trả lời nhất quán với hồ sơ, ngắn gọn như người thật, bằng tiếng Việt.
Câu hỏi có lựa chọn: chọn lựa chọn đúng với hồ sơ (số thứ tự ĐẾM TỪ 1, như danh sách đánh số); hồ sơ có thêm chi tiết đáng nói thì thêm vào "other".
Hồ sơ không nói tới: chọn phương án hợp lý nhất với bối cảnh và đừng bịa số liệu mới.
CHỈ trả về MỘT đối tượng JSON đúng dạng được yêu cầu, không chữ nào khác."""


def ask_answerer(persona, prompt, model):
    cl = claude_bin()
    if not cl:
        sys.exit("claude CLI not found — set E2E_CLAUDE_BIN, or drive the interview manually (say/pick/batch).")
    sysfile = RUN / "answerer-system.txt"
    sysfile.write_text(ANSWERER_SYSTEM + "\n\n## HỒ SƠ NGƯỜI DÙNG\n" + persona, encoding="utf-8")
    env = {k: v for k, v in os.environ.items() if not k.startswith("CLAUDE_CODE") and k not in ("CLAUDECODE", "CLAUDE_PID")}
    args = [cl, "-p", prompt, "--model", model, "--output-format", "json", "--tools", "", "--setting-sources", "",
            "--strict-mcp-config", "--disable-slash-commands", "--no-session-persistence",
            "--system-prompt-file", str(sysfile)]
    out = subprocess.run(args, capture_output=True, env=env, timeout=240)
    try:
        res = json.loads(out.stdout.decode("utf-8", "replace"))
        text = res.get("result", "")
        st = state(); st["answererUsd"] = round(st.get("answererUsd", 0) + res.get("total_cost_usd", 0), 4); save_state(st)
    except Exception:
        text = out.stdout.decode("utf-8", "replace")
    m = re.search(r"\{.*\}", text, re.S)
    # strict=False: model nhỏ hay để xuống dòng thô trong chuỗi JSON
    return json.loads(m.group(0), strict=False) if m else {}


def _tail():
    p = RUN / "transcript.md"
    return p.read_text(encoding="utf-8")[-5000:] if p.exists() else ""


def answer_turn(ui, w, persona, model):
    tail = _tail()
    if w["kind"] == "choice":
        q = (f"Đoạn hội thoại gần nhất:\n{tail}\n\nBA vừa hỏi (lựa chọn {'NHIỀU' if w['multi'] else 'MỘT'}):\n{w['ba']}\n"
             + "\n".join(f"{i + 1}. {o}" for i, o in enumerate(w["options"]))
             + '\n\nTrả về {"choices":[số thứ tự...], "other":"<chữ thêm, hoặc rỗng>"}.')
        r = ask_answerer(persona, q, model)
        raw = [int(c) for c in r.get("choices", []) if str(c).isdigit()]
        shift = 1 if 0 in raw else 0   # model nhỏ hay đếm từ 0
        choices = [c + shift for c in raw if 1 <= c + shift <= len(w["options"])]
        if not w["multi"]:
            choices = choices[:1]
        other = (r.get("other") or "").strip() or None
        if not choices and not other:
            choices = [1]   # answerer trả JSON rỗng — bấm Gửi khi chưa chọn gì thì nút bị disable, kẹt cả hành trình
        return lambda: do_pick(ui, choices, other)
    if w["kind"] == "batch":
        q = (f"Đoạn hội thoại gần nhất:\n{tail}\n\nBA hỏi gộp:\n" + json.dumps(w["questions"], ensure_ascii=False)
             + '\n\nTrả về {"answers":[ <cho MỖI câu theo thứ tự: số thứ tự lựa chọn, hoặc chuỗi tự nhập, hoặc [số, "chữ thêm"]> ]}.')
        r = ask_answerer(persona, q, model)
        return lambda: do_batch(ui, r.get("answers", []))
    q = (f"Đoạn hội thoại gần nhất:\n{tail}\n\nBA vừa nói:\n{w['ba']}\n\n"
         'Trả về {"say":"<câu trả lời của bạn>"}.')
    r = ask_answerer(persona, q, model)
    return lambda: do_say(ui, r.get("say") or "Mình chưa rõ ý, bạn hỏi lại giúp mình.")


def autopilot(a):
    sc = json.loads(Path(a.scenario).read_text(encoding="utf-8"))
    base_dir = Path(a.scenario).parent
    persona = (base_dir / sc["persona"]).read_text(encoding="utf-8")
    model = a.model
    stop = a.stop_after

    if not state().get("projectId"):
        pr = sc["project"]
        cmd_new(argparse.Namespace(name=pr["name"], org=pr.get("org"), desc=pr.get("desc")))
    log("== interview")
    mark("interview-start")
    with Ui() as ui:
        open_chat(ui)
        w = widget(ui)
        if w["kind"] == "free" and "Write Requirement" not in ui.page.evaluate(CHAT_TEXT):
            attach = [str((base_dir / f).resolve()) for f in sc.get("attachments", [])]
            first_attach = attach if sc.get("attachWithOpening") else None
            w = _turn(ui, lambda: do_say(ui, sc["opening"], first_attach))
            if attach and not first_attach:
                w = _turn(ui, lambda: do_say(ui, sc.get("attachMessage", "Mình gửi các file liên quan."), attach))
        for turn in range(sc.get("maxTurns", 30)):
            st = state()
            pending = st.pop("pendingSay", None)
            if pending:
                save_state(st)
                w = _turn(ui, lambda: do_say(ui, pending))
                continue
            if w["kind"] == "write":
                break
            w = _turn(ui, answer_turn(ui, w, persona, model))
        else:
            finding("interview", f"Hết {sc.get('maxTurns', 30)} lượt mà cổng Write Requirement chưa mở.")
    mark("interview-end")
    if stop == "interview":
        return

    log("== write requirement")
    cmd_write(argparse.Namespace())
    if sc.get("checkPermissions", True):
        cmd_perm(argparse.Namespace())
    brief = sorted(RUN.glob("brief_v*.txt"))[-1].read_text(encoding="utf-8")
    notes = sc.get("briefNotes")
    if notes == "auto":
        r = ask_answerer(persona, "Đây là Product Brief BA vừa soạn:\n" + brief[:30000]
                         + '\n\nĐối chiếu với hồ sơ của bạn. Trả về {"notes":[{"anchor":"<một cụm chữ NGẮN chép NGUYÊN VĂN từ Brief, nằm trong một câu>","text":"<cần sửa gì>"}]} — tối đa 5 điểm sai/thiếu QUAN TRỌNG; không có thì mảng rỗng.', model)
        notes = r.get("notes", [])
    if notes:
        with Ui() as ui:
            open_chat(ui)
            _open_brief(ui)
            for n in notes:
                kind = add_brief_note(ui, n["text"], n.get("anchor"))
                log(f"brief note ({kind}): {clip(n['text'], 120)}")
            send_brief_notes(ui, persona, model)
            _dump_brief(ui)
    if stop == "brief":
        return
    cmd_approve_brief(argparse.Namespace())

    log("== spec + POC")
    with Ui() as ui:
        ok, info = wait_poc_gate(ui, sc.get("pocTimeout", 7200))
    mark("poc-gate" if ok else "poc-failed", ok=ok)
    log(f"POC gate: {'reached in ' + str(info) + 's' if ok else 'FAILED: ' + str(info)}")
    if not ok:
        cmd_report(argparse.Namespace())
        sys.exit(2)
    cmd_poc_check(argparse.Namespace(shots=False))

    poc = sc.get("poc", {})
    pnotes = poc.get("notes", [])
    if pnotes == "auto":
        screens = (RUN / "poc-screens.md").read_text(encoding="utf-8")[:25000]
        r = ask_answerer(persona, "Đây là nội dung chữ từng màn của bản demo (POC):\n" + screens
                         + '\n\nĐối chiếu với nghiệp vụ trong hồ sơ. Trả về {"notes":[{"screen":"<tên màn đúng như tiêu đề ##>","text":"<cần sửa gì>"}]} — tối đa 4 điểm quan trọng nhất.', model)
        pnotes = [{"general": True, **n} for n in r.get("notes", [])]
    for n in pnotes:
        cmd_poc_note(argparse.Namespace(general=n.get("general", not n.get("target")), role=n.get("role"),
                                        screen=n.get("screen"), target=n.get("target", ""), text=n["text"]))
    if poc.get("shareTo"):
        cmd_share(argparse.Namespace(to=poc["shareTo"]))
        if poc.get("guestNote"):
            g = poc["guestNote"]
            cmd_guest_note(argparse.Namespace(link=None, screen=g.get("screen"), text=g["text"]))
    if pnotes or poc.get("guestNote"):
        cmd_send_notes(argparse.Namespace(all_fix=poc.get("allFix", True)))
        with Ui() as ui:
            ok, info = wait_poc_gate(ui, sc.get("pocTimeout", 7200), require_running=True)
        mark("poc-revised" if ok else "poc-revision-failed", ok=ok)
        log(f"POC revision: {'done in ' + str(info) + 's' if ok else 'FAILED: ' + str(info)}")
        if ok:
            cmd_poc_check(argparse.Namespace(shots=False))
    if sc.get("approvePoc", True):
        cmd_approve_poc(argparse.Namespace())
    cmd_report(argparse.Namespace())


# ---------------------------------------------------------------- CLI

def main():
    global RUN
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--run", help="run directory (state, transcript, report) — default %%TEMP%%/ico-e2e/default")
    sub = ap.add_subparsers(dest="cmd", required=True)

    s = sub.add_parser("up"); s.add_argument("--dll"); s.add_argument("--sqlite", action="store_true"); s.set_defaults(f=cmd_up)
    sub.add_parser("down").set_defaults(f=cmd_down)
    s = sub.add_parser("new"); s.add_argument("--name", required=True); s.add_argument("--org"); s.add_argument("--desc"); s.set_defaults(f=cmd_new)
    s = sub.add_parser("use"); s.add_argument("project_id"); s.set_defaults(f=cmd_use)
    s = sub.add_parser("say"); s.add_argument("text", help="'-' = read stdin"); s.add_argument("--attach", help="files separated by ;"); s.set_defaults(f=cmd_say)
    s = sub.add_parser("pick"); s.add_argument("choices", nargs="?", default=""); s.add_argument("--other"); s.set_defaults(f=cmd_pick)
    s = sub.add_parser("batch"); s.add_argument("answers", help='JSON: [1, "text", [2, "more"], null]'); s.set_defaults(f=cmd_batch)
    sub.add_parser("state").set_defaults(f=cmd_state)
    sub.add_parser("write").set_defaults(f=cmd_write)
    sub.add_parser("brief").set_defaults(f=cmd_brief)
    s = sub.add_parser("brief-note"); s.add_argument("--anchor"); s.add_argument("--text", required=True); s.set_defaults(f=cmd_brief_note)
    sub.add_parser("brief-send").set_defaults(f=cmd_brief_send)
    s = sub.add_parser("approve-brief"); s.add_argument("--accept-stale", action="store_true"); s.set_defaults(f=cmd_approve_brief)
    sub.add_parser("perm").set_defaults(f=cmd_perm)
    s = sub.add_parser("wait-poc"); s.add_argument("--timeout", type=int, default=7200); s.add_argument("--revision", action="store_true"); s.set_defaults(f=cmd_wait_poc)
    s = sub.add_parser("retry"); s.add_argument("--scratch", action="store_true"); s.set_defaults(f=cmd_retry)
    s = sub.add_parser("poc-check"); s.add_argument("--shots", action="store_true"); s.set_defaults(f=cmd_poc_check)
    s = sub.add_parser("poc-note"); s.add_argument("--role"); s.add_argument("--screen"); s.add_argument("--target", default="", help="text in the demo, or css:<selector>")
    s.add_argument("--general", action="store_true"); s.add_argument("--text", required=True); s.set_defaults(f=cmd_poc_note)
    s = sub.add_parser("share"); s.add_argument("--to", required=True); s.set_defaults(f=cmd_share)
    s = sub.add_parser("guest-note"); s.add_argument("--link"); s.add_argument("--screen"); s.add_argument("--text", required=True); s.set_defaults(f=cmd_guest_note)
    s = sub.add_parser("send-notes"); s.add_argument("--all-fix", action="store_true"); s.set_defaults(f=cmd_send_notes)
    sub.add_parser("approve-poc").set_defaults(f=cmd_approve_poc)
    s = sub.add_parser("delivery"); s.add_argument("action", choices=["status", "approve", "mode-techlead", "retry", "wait"])
    s.add_argument("stages", nargs="?", help="wait: ArchitectureDesign, Implementation, CodeReview, Testing…"); s.add_argument("--timeout", type=int, default=7200)
    s.set_defaults(f=cmd_delivery)
    sub.add_parser("report").set_defaults(f=cmd_report)
    s = sub.add_parser("autopilot"); s.add_argument("scenario")
    s.add_argument("--model", default=os.environ.get("E2E_ANSWER_MODEL", "claude-haiku-4-5"))
    s.add_argument("--stop-after", choices=["interview", "brief"], help="dừng sớm sau giai đoạn này")
    s.set_defaults(f=autopilot)

    a = ap.parse_args()
    if a.run:
        RUN = Path(a.run)
    RUN.mkdir(parents=True, exist_ok=True)
    a.f(a)


if __name__ == "__main__":
    main()
