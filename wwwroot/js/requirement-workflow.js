(function () {
    const PID = window.REQUIREMENTS_PROJECT_ID;
    // Mỗi panel nay gom NHIỀU run liền kề (data-run-ids) thành một timeline thống nhất. Run "lead"
    // (data-lead-run-id, mới nhất trong nhóm) quyết định badge/banner/activity; các run còn lại chỉ
    // góp event vào feed chung.
    const panels = Array.from(document.querySelectorAll('.workflow-progress[data-run-ids]'));

    if (!panels.length) return;

    // Cổng "Duyệt & tiếp tục"/Retry đã chuyển sang Agent Dashboard. Trang này chỉ hiển thị tiến độ;
    // chỉ người có quyền DeliveryAdvance (TeamDev/Admin) mới được dẫn sang dashboard để thao tác.
    const CAN_ADVANCE = window.REQUIREMENTS_CAN_ADVANCE === true || window.REQUIREMENTS_CAN_ADVANCE === 'true';
    const DASHBOARD_URL = appUrl(`/AgentDashboard/Index?projectId=${PID}`);

    // escapeHtml dùng chung ở site.js (nạp qua _Layout trước file này).

    // Icon feed dùng eventIconHtml() (Bootstrap Icons) khai báo ở site.js.

    function runIdsOf(panel) {
        return (panel.dataset.runIds || '')
            .split(',')
            .map(s => s.trim())
            .filter(Boolean);
    }

    function leadRunId(panel) {
        return panel.dataset.leadRunId || runIdsOf(panel).slice(-1)[0];
    }

    // Trạng thái theo từng run (seq đã thấy, con trỏ poll, kết nối SSE) — seq là TOÀN CỤC giữa các run,
    // nên chống trùng phải tính riêng từng run để event run này không "nuốt" event run kia.
    function runState(panel, runId) {
        panel._runs = panel._runs || {};
        return panel._runs[runId] || (panel._runs[runId] = { maxSeq: 0, afterSeq: 0, es: null, polling: false });
    }

    function maybeScrollPanel(panel, data) {
        if (panel.dataset.autoscroll !== 'true') return;

        panel.scrollIntoView({ block: 'nearest' });

        if (data.isTerminal) {
            panel.dataset.autoscroll = 'false';
        }
    }

    // Feed dùng chung cho cả nhóm; mỗi run có một "segment" (display:contents) giữ đúng thứ tự
    // run → seq, nhưng hiển thị liền mạch như một dòng thời gian duy nhất.
    function ensureSkeleton(panel) {
        const bodyEl = panel.querySelector('.wf-body');
        if (bodyEl.querySelector('.wf-feed')) return;

        const segments = runIdsOf(panel)
            .map(id => `<div class="wf-seg" data-run-id="${id}"></div>`)
            .join('');

        bodyEl.innerHTML =
            `<div class="wf-feed">${segments}</div>` +
            '<div class="wf-activity" style="display:none;">' +
                '<span class="wf-typing"><span></span><span></span><span></span></span>' +
                '<span class="wf-activity-text"></span>' +
            '</div>' +
            // Khu "đang gõ": hiển thị token model sinh ra theo thời gian thực (giống xem agent làm việc).
            '<div class="wf-stream" style="display:none;"></div>' +
            '<div class="wf-banner-slot"></div>';
    }

    function segOf(panel, runId) {
        return panel.querySelector(`.wf-seg[data-run-id="${runId}"]`);
    }

    // Nối token vào khu stream, giữ phần đuôi để DOM không phình theo cả lần sinh dài.
    function renderToken(panel, text) {
        const stream = panel.querySelector('.wf-stream');
        if (!stream) return;

        let buffer = (panel._stream || '') + text;
        if (buffer.length > 4000) buffer = buffer.slice(buffer.length - 4000);
        panel._stream = buffer;

        stream.textContent = buffer;
        stream.style.display = 'block';
        stream.scrollTop = stream.scrollHeight;

        const activity = panel.querySelector('.wf-activity');
        if (activity && activity.style.display === 'none') {
            const textEl = panel.querySelector('.wf-activity-text');
            if (textEl && !textEl.textContent) textEl.textContent = 'Agent đang soạn nội dung…';
            activity.style.display = 'flex';
        }
    }

    // Một milestone mới = đoạn sinh trước đã chốt (đã ghi vào feed) → xóa preview để chờ đoạn kế.
    function resetStream(panel) {
        panel._stream = '';
        const stream = panel.querySelector('.wf-stream');
        if (stream) {
            stream.textContent = '';
            stream.style.display = 'none';
        }
    }

    function appendEvents(panel, runId, events) {
        if (!events.length) return;

        const seg = segOf(panel, runId);
        const feed = panel.querySelector('.wf-feed');
        if (!seg || !feed) return;

        for (const ev of events) {
            const icon = eventIconHtml(ev.kind);
            const time = new Date(ev.at).toLocaleTimeString();
            const item = document.createElement('div');
            item.className = `wf-event wf-event-${escapeHtml(ev.kind)}`;

            let html =
                `<span class="wf-event-icon">${icon}</span>` +
                `<div class="wf-event-main">` +
                    `<div class="wf-event-msg">${escapeHtml(ev.message)}` +
                        `<span class="wf-event-time">${escapeHtml(time)}</span></div>`;

            if (ev.detail) {
                html += `<details class="wf-event-detail"><summary>chi tiết</summary><pre>${escapeHtml(ev.detail)}</pre></details>`;
            }

            html += '</div>';
            item.innerHTML = html;
            seg.appendChild(item);
        }

        feed.scrollTop = feed.scrollHeight;
    }

    const IDLE_ACTIVITY_TEXT = 'Agent đang xử lý…';

    function isActiveStatus(status) {
        return status === 'Running' || status === 'Queued';
    }

    function updateActivity(panel, data) {
        const activity = panel.querySelector('.wf-activity');
        const textEl = panel.querySelector('.wf-activity-text');

        if (!isActiveStatus(data.runStatus)) {
            activity.style.display = 'none';
            return;
        }

        const lastMsg = panel.dataset.lastMsg ||
            (data.runStatus === 'Queued' ? 'Đang chờ agent nhận task…' : IDLE_ACTIVITY_TEXT);

        textEl.textContent = lastMsg;
        activity.style.display = 'flex';
    }

    // Mốc KẾT THÚC một lượt (final/completed/error) đã nằm trong feed kèm giờ → không được trở thành nội
    // dung dòng "đang làm": để nguyên thì thanh ba chấm đứng mãi ở "Agent đã hoàn tất công việc." như thể
    // agent vẫn đang gõ. Xoá lastMsg để nếu run còn chạy tiếp, activity rơi về câu chung; nếu run đã dừng
    // (cổng duyệt/hoàn tất/lỗi) thì refreshStatus ẩn hẳn thanh này.
    function clearActivityMessage(panel) {
        panel.dataset.lastMsg = '';

        const textEl = panel.querySelector('.wf-activity-text');
        if (textEl) textEl.textContent = IDLE_ACTIVITY_TEXT;
    }

    // "Thử lại" ngay tại trang Requirements: re-queue đúng bước đã hỏng của lead run rồi reload để thấy
    // tiến độ chạy lại. Token antiforgery lấy từ form chat có sẵn trên trang (mọi POST khác cũng dùng nó).
    // restart = true: bỏ checkpoint của bước hỏng và chạy lại cả bước (mặc định là chạy tiếp từ checkpoint).
    async function retryWorkflow(panel, btn, restart) {
        const runId = leadRunId(panel);
        const tokenEl = document.querySelector('input[name="__RequestVerificationToken"]');

        const oldLabel = btn.textContent;
        btn.disabled = true;
        btn.textContent = 'Đang khởi động lại…';

        const fd = new FormData();
        fd.append('projectId', PID);
        if (runId) fd.append('runId', runId);
        if (restart) fd.append('restart', 'true');
        if (tokenEl) fd.append('__RequestVerificationToken', tokenEl.value);

        try {
            const resp = await fetch(appUrl('/Requirements/RetryWorkflow'), { method: 'POST', body: fd });
            const data = await resp.json();
            if (data.ok) {
                location.reload();
                return;
            }
            alert(data.error || 'Không chạy lại được. Hãy tải lại trang rồi thử lại.');
        } catch (e) {
            alert('Không kết nối được máy chủ để chạy lại. Kiểm tra mạng rồi thử lại.');
        }

        btn.disabled = false;
        btn.textContent = oldLabel;
    }

    // Link "Xem Product Brief" trong banner hoàn tất: mở thẳng popup brief thay vì bắt người dùng đi tìm
    // nút View ở sidebar. Nếu trang CHƯA reload sau khi tài liệu vừa sinh xong thì bản draft mới chưa có
    // trong DOM → reload kèm cờ một lần để popup bật lên ngay sau khi tải lại.
    function openBriefFromBanner(panel) {
        if (!panel._pendingReload
            && typeof window.openLatestProductBrief === 'function'
            && window.openLatestProductBrief()) {
            return;
        }

        // Cờ mang timestamp: bên nhận chỉ mở popup nếu cú bấm còn "tươi" (xem requirements.js). Bấm đúng
        // lúc reload tự động đang chạy có thể làm cờ lỡ nhịp — cờ cũ hết hạn thay vì bật popup bất ngờ ở
        // lần vào trang sau. Hủy luôn timer reload tự động để không có hai lượt điều hướng chồng nhau.
        clearTimeout(panel._reloadTimer);
        sessionStorage.setItem('req-open-brief-after-reload', String(Date.now()));
        location.reload();
    }

    function wireBriefLink(panel, slot) {
        const link = slot.querySelector('.wf-brief-link');
        if (!link) return;

        link.addEventListener('click', function (e) {
            e.preventDefault();
            openBriefFromBanner(panel);
        });
    }

    function updateBanner(panel, data) {
        const slot = panel.querySelector('.wf-banner-slot');

        // Chỉ reset "gate" key khi KHÔNG còn ở trạng thái chờ duyệt.
        if (data.runStatus !== 'WaitingForHuman') slot.dataset.gate = '';

        if (data.isCompleted) {
            if (data.runKind === 'Requirement') {
                // Run sinh AI Design Spec (sau Approve) cũng là "Requirement" kind nhưng báo khác: nó dẫn
                // sang delivery (POC). Reload bên dưới sẽ hiện run delivery mà worker vừa tạo, gộp chung panel.
                const isSpec = (data.tasks || []).some(t => t.type === 'AiDesignSpec');
                // Nhánh needsMoreInfo phải nói cả BƯỚC THỨ HAI (bấm lại nút), không chỉ "xem câu hỏi":
                // vòng soạn đã kết thúc và không có gì tự chạy tiếp khi người dùng trả lời xong — xem
                // AgentTaskWorker.RunRequirementDraftAsync.
                slot.innerHTML = data.needsMoreInfo
                    ? `<div class="wf-banner wf-wait">❓ Chưa đủ thông tin để viết — trả lời câu hỏi BA trong khung chat, rồi bấm lại nút tạo tài liệu khi nó hiện lên.</div>`
                    : isSpec
                        ? `<div class="wf-banner wf-ok">✓ Đã tạo AI Design Spec — đang khởi động quy trình dựng POC…</div>`
                        // Banner là dải trạng thái cuối, nằm ngay dưới feed đã có mốc "final" + mốc chuyển
                        // trạng thái ⇒ chỉ giữ phần CTA, không kể lại lần thứ ba việc vừa xong.
                        : `<div class="wf-banner wf-ok">✓ Tài liệu đã sẵn sàng.` +
                          ` <a href="#" class="wf-brief-link">Xem Product Brief</a></div>`;

                wireBriefLink(panel, slot);

                // Reload đúng 1 lần để hiển thị tài liệu draft + tin nhắn BA mới (và gộp run delivery vừa tạo
                // vào cùng panel). Key theo lead run để mỗi hành trình chỉ reload một lần.
                const reloadKey = 'wf-reloaded-' + leadRunId(panel);
                if (!sessionStorage.getItem(reloadKey)) {
                    sessionStorage.setItem(reloadKey, '1');
                    panel._pendingReload = true;
                    panel._reloadTimer = setTimeout(() => location.reload(), 1200);
                }
            } else {
                slot.innerHTML = `<div class="wf-banner wf-ok">✓ Hoàn tất tất cả các bước. <a href="${appUrl('/Projects/PocReview')}?projectId=${PID}" target="_blank">Xem demo POC</a> · <a href="${appUrl('/Projects/DownloadSource')}?projectId=${PID}">⬇ Tải source code</a></div>`;
            }
        } else if (data.runStatus === 'WaitingForHuman') {
            // Tránh dựng lại banner mỗi nhịp poll: chỉ render lại khi sang cổng mới.
            if (slot.dataset.gate === data.currentStage) return;
            slot.dataset.gate = data.currentStage;

            // Dẫn sang trang review (xem POC + ghim ghi chú lên phần tử) thay vì trang Mockup trần —
            // ghi chú ghim ở đây sẽ được gom vào "Yêu cầu chỉnh sửa" tại cổng POC.
            const pocLink = data.pocReady
                ? ` <a href="${appUrl('/Projects/PocReview')}?projectId=${PID}" target="_blank">Xem POC</a>`
                : '';

            if (data.currentStage === 'PocPreview') {
                // Cổng POC là điểm dừng của trang Requirements: chỉ báo POC đã tạo xong + link Xem POC cho
                // MỌI vai trò. KHÔNG nêu bước kế (tài liệu kỹ thuật…) hay dẫn sang duyệt — việc tạo tiếp
                // hay không do đội Dev xử lý ở Agent Dashboard, không đẩy sang quy trình delivery ở đây.
                slot.innerHTML =
                    `<div class="wf-banner wf-ok">✓ POC đã tạo xong.${pocLink}</div>`;
            } else if (CAN_ADVANCE) {
                // TeamDev/Admin: cổng duyệt sống ở Agent Dashboard → dẫn sang đó để bấm "Duyệt & tiếp tục".
                const nextHint = data.nextStageTitle
                    ? ` Bước kế: <b>${escapeHtml(data.nextStageTitle)}</b>.`
                    : '';
                slot.innerHTML =
                    `<div class="wf-banner wf-wait">⏸️ Bước hiện tại đã xong — chờ duyệt.${nextHint}` +
                    ` <a href="${DASHBOARD_URL}">Mở Agent Dashboard để duyệt</a>${pocLink}</div>`;
            } else {
                // User thường ở các cổng sau POC (hiếm — flow của họ dừng ở POC): báo bàn giao cho đội Dev.
                slot.innerHTML =
                    `<div class="wf-banner wf-ok">✓ Bước hiện tại đã xong. Đội ngũ Dev sẽ tiếp nhận các bước tiếp theo.${pocLink}</div>`;
            }
        } else if (data.runStatus === 'Canceled') {
            slot.innerHTML = `<div class="wf-banner wf-fail">✗ Đã hủy. Hãy bổ sung requirement với BA, bấm “Write Requirement” rồi “Approve” để chạy lại.</div>`;
        } else if (data.runStatus === 'Failed') {
            const err = (data.tasks || []).map(t => t.error).filter(Boolean).join('\n');
            const errBlock = err ? `<pre class="wf-err">${escapeHtml(err)}</pre>` : '';

            // Lỗi thường là tạm thời (LLM rớt kết nối) → cho MỌI vai trò bấm "Thử lại" chạy lại đúng bước
            // đã hỏng ngay tại đây (user thường chạy "Write Requirement" không có quyền vào Agent Dashboard).
            //
            // Bước hỏng còn checkpoint (agent đã xong vài bước trước khi lỗi) ⇒ nút chính CHẠY TIẾP đúng bước
            // bị hỏng, phần đã làm được giữ; gọi đúng tên để người bấm không tưởng mình sắp trả lại cả lượt.
            // Khi đó mới có thêm "Chạy lại từ đầu" — lối thoát nếu chạy tiếp cứ hỏng ở cùng một chỗ.
            const kept = data.resumableSteps || 0;
            const retryLabel = kept > 0 ? `↻ Chạy tiếp từ bước ${kept + 1}` : '↻ Thử lại';
            const restartBtnHtml = kept > 0
                ? ` <button type="button" class="btn outline wf-restart-btn" title="Bỏ các bước agent đã làm ở lần thử trước và chạy lại bước này từ đầu">Chạy lại từ đầu</button>`
                : '';
            const keptNote = kept > 0
                ? `<div class="wf-fail-note">Đã giữ lại ${kept} bước agent làm xong trước khi lỗi.</div>`
                : '';
            slot.innerHTML =
                `<div class="wf-banner wf-fail">✗ Workflow thất bại.${errBlock}${keptNote}` +
                `<div class="wf-fail-actions">` +
                    `<button type="button" class="btn wf-retry-btn">${retryLabel}</button>` +
                    restartBtnHtml +
                `</div></div>`;

            const retryBtn = slot.querySelector('.wf-retry-btn');
            if (retryBtn) retryBtn.addEventListener('click', () => retryWorkflow(panel, retryBtn, false));
            const restartBtn = slot.querySelector('.wf-restart-btn');
            if (restartBtn) restartBtn.addEventListener('click', () => {
                if (confirm('Bỏ các bước agent đã làm ở lần thử trước và chạy lại bước này từ đầu? Số token đã tiêu cho các bước đó sẽ phải trả lại.'))
                    retryWorkflow(panel, restartBtn, true);
            });
        } else {
            slot.innerHTML = '';
        }
    }

    // Cập nhật badge/banner/activity từ trạng thái tổng thể của LEAD run. KHÔNG nạp event ở đây
    // (SSE đã lo feed); afterSeq cực lớn để status trả về mảng event rỗng, tránh đụng feed.
    async function refreshStatus(panel) {
        const runId = leadRunId(panel);
        const sub = panel.querySelector('.wf-sub');
        let data;

        try {
            const response = await fetch(appUrl(`/Requirements/WorkflowStatus?projectId=${PID}&runId=${runId}&afterSeq=999999999`));
            data = await response.json();
        } catch (e) {
            return null;
        }

        if (!data.hasWorkflow) return null;

        // Chỉ tên bước, KHÔNG badge trạng thái: mọi trạng thái đáng nói đều đã có tiếng nói riêng ngay
        // dưới — feed event kể việc đang làm, banner kể lúc chờ duyệt/hỏng/xong. Badge "Completed" chỉ
        // lặp lại dòng "✓ …" của banner bằng một cái nhãn màu, trong khi các bong bóng chat khác không có.
        if (sub) sub.textContent = data.runName || '';

        ensureSkeleton(panel);

        const running = data.runStatus === 'Running' || data.runStatus === 'Queued';
        if (!running) resetStream(panel);

        updateActivity(panel, data);
        updateBanner(panel, data);
        maybeScrollPanel(panel, data);

        return data;
    }

    // Đọc lại trạng thái sau một mốc kết thúc bước, và đọc lại vài lần thưa dần nếu vẫn thấy run "đang
    // chạy". Worker nay lưu trạng thái mới TRƯỚC khi phát mốc, nên lần đọc đầu thường đã đúng; các lần
    // sau là lưới an toàn cho những nhịp còn lệch (bước kế vừa được enqueue, hoặc DB trả bản đọc cũ).
    // Không có nó, một lần đọc lỡ nhịp là panel đứng im tới khi người dùng F5: badge sai, banner cổng
    // không hiện, thanh "đang gõ" không bao giờ tắt vì ở cổng duyệt không còn event nào tới nữa.
    function refreshUntilSettled(panel) {
        const token = (panel._settleToken || 0) + 1;
        panel._settleToken = token;

        (async function attempt(round) {
            if (panel._settleToken !== token) return; // đã có mốc mới hơn → nhường chuỗi đó

            const data = await refreshStatus(panel);
            if (panel._settleToken !== token) return;

            if (!data || !isActiveStatus(data.runStatus) || round >= 3) return;

            setTimeout(() => attempt(round + 1), 1000 * (round + 1));
        })(0);
    }

    // Xử lý một sự kiện SSE của một run cụ thể: token thì gõ live (chỉ lead run), milestone thì ghi vào
    // segment của run đó; lead run còn làm tươi badge/banner/activity của cả panel.
    function handleEvent(panel, runId, ev) {
        const isLead = runId === leadRunId(panel);

        if (ev.kind === 'token') {
            if (isLead) renderToken(panel, ev.message);
            return;
        }

        // Chống trùng khi EventSource tự reconnect (nó phát lại backlog có seq); token có seq 0 luôn qua.
        const st = runState(panel, runId);
        if (ev.seq && ev.seq <= st.maxSeq) return;

        if (isLead) resetStream(panel);
        appendEvents(panel, runId, [ev]);

        if (ev.seq) {
            st.maxSeq = ev.seq;
            st.afterSeq = ev.seq;
        }

        if (!isLead) return;

        // Mốc 'final'/'completed'/'error' đã được ghi vào FEED (dòng ✓/✗ kèm giờ) → KHÔNG cho nó ghi đè
        // dòng "đang làm" (activity) hay lastMsg. Nếu ghi đè, thanh loading 3 chấm sẽ lặp lại y hệt mốc
        // vừa chốt — trông như agent vẫn đang treo ở việc đã xong ("Agent đã hoàn tất công việc." kèm ba
        // chấm). Chỉ event đang-diễn-ra mới cập nhật activity; refreshStatus lo việc ẩn thanh này khi run
        // không còn chạy.
        if (ev.kind === 'final' || ev.kind === 'completed' || ev.kind === 'error') {
            clearActivityMessage(panel);
        } else {
            panel.dataset.lastMsg = ev.message;

            const textEl = panel.querySelector('.wf-activity-text');
            const activity = panel.querySelector('.wf-activity');
            if (textEl) textEl.textContent = ev.message;
            if (activity) activity.style.display = 'flex';
        }

        // Các mốc này đổi trạng thái run (bắt đầu / chờ duyệt / xong / lỗi) → đồng bộ lại banner. Với mốc
        // kết thúc bước, đọc lại tới khi trạng thái hội tụ để panel không kẹt ở "Running".
        if (ev.kind === 'completed' || ev.kind === 'error') {
            refreshUntilSettled(panel);
        } else if (ev.kind === 'start' || ev.kind === 'setup') {
            refreshStatus(panel);
        }
    }

    function connectStream(panel) {
        if (panel._connected) return;
        panel._connected = true;

        ensureSkeleton(panel);
        refreshStatus(panel);

        runIdsOf(panel).forEach(runId => connectRunStream(panel, runId));
    }

    function connectRunStream(panel, runId) {
        // Không có EventSource (trình duyệt cũ) → dùng polling như trước.
        if (typeof EventSource === 'undefined') {
            pollRun(panel, runId);
            return;
        }

        let es;
        try {
            es = new EventSource(appUrl(`/Requirements/WorkflowStream?projectId=${PID}&runId=${runId}&afterSeq=0`));
        } catch (e) {
            pollRun(panel, runId);
            return;
        }
        runState(panel, runId).es = es;

        es.onmessage = function (e) {
            let ev;
            try { ev = JSON.parse(e.data); } catch (err) { return; }
            handleEvent(panel, runId, ev);
        };

        // Server báo đã hết (run kết thúc): tự đóng để EventSource không reconnect vô ích.
        // Nhưng `end` không phải lúc nào cũng trùng với lúc run thật sự xong (stream đóng khi run còn
        // Queued/vừa chuyển bước): đọc lại mà thấy run vẫn chạy thì chuyển sang polling — đọc một lần rồi
        // thôi là panel kẹt ở "Agent đang xử lý…" tới khi người dùng F5.
        es.addEventListener('end', async function () {
            es.close();
            if (runId !== leadRunId(panel)) return;
            const data = await refreshStatus(panel);
            if (data && isActiveStatus(data.runStatus)) pollRun(panel, runId);
        });

        es.onerror = function () {
            // CONNECTING (0) = đang tự thử lại, cứ để yên. CLOSED (2) = hỏng hẳn → quay về polling.
            if (es.readyState === EventSource.CLOSED) {
                pollRun(panel, runId);
            }
        };
    }

    // Dự phòng khi SSE không dùng được: poll trạng thái + event của một run theo nhịp (hành vi cũ).
    function pollRun(panel, runId) {
        const st = runState(panel, runId);
        if (st.polling) return;
        st.polling = true;
        if (st.es) { try { st.es.close(); } catch (e) { } }

        const isLead = runId === leadRunId(panel);

        async function load() {
            const afterSeq = st.afterSeq || 0;
            let data;

            try {
                const response = await fetch(appUrl(`/Requirements/WorkflowStatus?projectId=${PID}&runId=${runId}&afterSeq=${afterSeq}`));
                data = await response.json();
            } catch (e) {
                setTimeout(load, 3000);
                return;
            }

            if (!data.hasWorkflow) return;

            ensureSkeleton(panel);

            const events = data.events || [];
            appendEvents(panel, runId, events);

            if (events.length) {
                st.afterSeq = data.lastEventSeq;
                st.maxSeq = data.lastEventSeq;

                // Cùng quy tắc với nhánh SSE: mốc kết thúc lượt không được thành dòng "đang làm".
                if (isLead) {
                    const last = events[events.length - 1];
                    if (last.kind === 'final' || last.kind === 'completed' || last.kind === 'error') {
                        clearActivityMessage(panel);
                    } else {
                        panel.dataset.lastMsg = last.message;
                    }
                }
            }

            if (isLead) {
                const sub = panel.querySelector('.wf-sub');
                if (sub) sub.textContent = data.runName || '';

                updateActivity(panel, data);
                updateBanner(panel, data);
                maybeScrollPanel(panel, data);
            }

            if (!data.isTerminal) setTimeout(load, 1500);
        }

        load();
    }

    panels.forEach(connectStream);
})();
