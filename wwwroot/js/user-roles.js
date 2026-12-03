// Trang User Roles: gán / thu hồi role cho user trên Bosch IdentityServer.
// - Vào trang => nạp danh sách role (RolesByAPIName) thành bảng "Role name | Action".
// - Bấm một hàng (hoặc icon Action) => popup liệt kê user đang có role đó (IdentityServerUser).
// - Trong popup: ô autocomplete tìm user LDAP + nút Assign (RoleForUser); mỗi hàng user có icon xóa
//   (WithdrawalRole). Gán/thu hồi xong thì nạp lại danh sách user của role đang mở.
// Fail-open: mọi lời gọi lỗi chỉ hiện thông báo, không phá trang.

// Popup "Roles & Permissions" (nút Permissions trên command bar): link cũ /Roles chuyển về đây kèm
// #permissions ⇒ mở sẵn popup.
// Tách khỏi IIFE bên dưới vì popup có thể tồn tại cả khi người dùng không có quyền xem bảng user.
(function () {
    "use strict";

    var modal = document.getElementById("permissionsModal");
    if (!modal) return;

    if (window.location.hash === "#permissions") {
        openModal("permissionsModal");
        history.replaceState(null, "", window.location.pathname + window.location.search);
    }
})();

(function () {
    "use strict";

    var roleRows = document.getElementById("urRoleRows");
    var modal = document.getElementById("roleUsersModal");
    if (!roleRows || !modal) return; // Không có quyền / không phải trang này.

    var canManage = modal.getAttribute("data-can-manage") === "true";
    var userColumnCount = canManage ? 4 : 3;

    var userRows = document.getElementById("urUserRows");
    var roleNameEl = document.getElementById("urUsersRoleName");
    var countEl = document.getElementById("urUsersCount");

    // Các phần tử gán role chỉ tồn tại khi có quyền quản lý.
    var userSearch = document.getElementById("urUserSearch");
    var selectedUser = document.getElementById("urSelectedUser");
    var suggestBox = document.getElementById("urSuggest");
    var assignBtn = document.getElementById("urAssignBtn");

    // Role đang mở trong popup — đích của Assign/Withdraw và của lần nạp lại danh sách user.
    var currentRole = "";
    // Bộ đếm lượt nạp: đóng popup rồi mở role khác nhanh thì kết quả của role cũ về muộn bị bỏ qua.
    var loadSeq = 0;

    function antiForgeryToken() {
        var el = document.querySelector('input[name="__RequestVerificationToken"]');
        return el ? el.value : "";
    }

    function showFlash(message, kind) {
        if (window.toast) { window.toast(message, kind || "info"); }
    }

    var reauthTriggered = false;

    // Phiên SSO hết hạn giữa chừng: server trả { authExpired:true, loginUrl }. Đá người dùng sang endpoint
    // ReAuth để challenge lại OIDC (thường im lặng). Trả về Promise không bao giờ resolve để callback phía
    // sau (hiển thị lỗi / bật lại nút) không chạy — trang sắp điều hướng đi.
    function handleAuthExpired(data) {
        if (!reauthTriggered) {
            reauthTriggered = true;
            showFlash(data.message || "Your session has expired. Signing in again…", "info");
            window.location.assign(data.loginUrl || appUrl("/Account/Login"));
        }
        return new Promise(function () { });
    }

    // Đọc JSON kể cả khi status lỗi để không nuốt mất tín hiệu authExpired/loginUrl; authExpired ⇒ điều hướng.
    function readJson(r) {
        return r.json()
            .catch(function () { return { ok: false, message: "The server returned an error." }; })
            .then(function (data) { return data && data.authExpired ? handleAuthExpired(data) : data; });
    }

    function getJson(url) {
        return fetch(url, { headers: { "Accept": "application/json" }, credentials: "same-origin" })
            .then(readJson)
            .catch(function () { return { ok: false, message: "Network error while calling the server." }; });
    }

    function postForm(url, data) {
        var body = Object.keys(data)
            .map(function (k) { return encodeURIComponent(k) + "=" + encodeURIComponent(data[k]); })
            .join("&");
        return fetch(url, {
            method: "POST",
            headers: {
                "Content-Type": "application/x-www-form-urlencoded",
                "RequestVerificationToken": antiForgeryToken(),
                "Accept": "application/json"
            },
            credentials: "same-origin",
            body: body
        })
            .then(readJson)
            .catch(function () { return { ok: false, message: "Network error while calling the server." }; });
    }

    // ----- Bảng role -----
    // Hàng thông báo gắn data-cbar-skip để ô tìm kiếm của command bar không ẩn/đếm nó.
    function renderRoleMessage(message) {
        roleRows.innerHTML = '<tr data-cbar-skip><td colspan="2" class="ur-empty">' + escapeHtml(message) + "</td></tr>";
    }

    function renderRoles(roles) {
        if (!roles || roles.length === 0) {
            roleRows.innerHTML = emptyTableRow(2);
            return;
        }
        roleRows.innerHTML = roles.map(function (r) {
            var name = escapeHtml(r.name);
            return '<tr class="ur-role-row" data-role="' + name + '">' +
                "<td>" + name + "</td>" +
                '<td class="actions-col"><div class="row-actions">' +
                '<button type="button" class="icon-btn icon-btn--accent ur-open-role" data-role="' + name + '"' +
                ' data-tip="Users of role" aria-label="Users of role ' + name + '"' +
                ' aria-haspopup="dialog"><i class="bi bi-person-gear" aria-hidden="true"></i></button>' +
                "</div></td></tr>";
        }).join("");
    }

    function loadRoles() {
        getJson(appUrl("/UserRoles/Roles")).then(function (data) {
            if (!data.ok) { renderRoleMessage(data.message || "Could not load the role list."); return; }
            renderRoles(data.items || []);
        });
    }

    // Cả hàng đều bấm được (như ảnh mẫu); nút icon là control thật cho bàn phím/trình đọc màn hình.
    roleRows.addEventListener("click", function (e) {
        var row = e.target.closest(".ur-role-row");
        if (row) openRole(row.getAttribute("data-role"));
    });

    // ----- Popup người dùng của role -----
    function renderUserMessage(message) {
        userRows.innerHTML = '<tr><td colspan="' + userColumnCount + '" class="ur-empty">' + escapeHtml(message) + "</td></tr>";
    }

    function renderUsers(users) {
        countEl.textContent = users.length;
        if (users.length === 0) {
            userRows.innerHTML = emptyTableRow(userColumnCount);
            return;
        }
        userRows.innerHTML = users.map(function (u) {
            var action = "";
            if (canManage) {
                action = '<td class="actions-col"><div class="row-actions">' +
                    '<button class="icon-btn danger ur-row-withdraw" type="button"' +
                    ' data-user="' + escapeHtml(u.userName) + '"' +
                    ' data-tip="Remove from role" aria-label="Remove ' + escapeHtml(u.userName) + ' from role">' +
                    '<i class="bi bi-trash" aria-hidden="true"></i></button></div></td>';
            }
            return "<tr>" +
                "<td><b>" + escapeHtml(u.displayName) + "</b><br><small class=\"ur-muted\">" + escapeHtml(u.userName) + "</small></td>" +
                "<td>" + escapeHtml(u.email || "–") + "</td>" +
                "<td>" + escapeHtml(u.department || "–") + "</td>" +
                action +
                "</tr>";
        }).join("");
    }

    function loadUsers() {
        var seq = ++loadSeq;
        var role = currentRole;
        renderUserMessage("Loading…");
        getJson(appUrl("/UserRoles/UsersByRole?roleName=") + encodeURIComponent(role)).then(function (data) {
            if (seq !== loadSeq) return;
            if (!data.ok) { renderUserMessage(data.message || "Could not load the user list."); return; }
            renderUsers(data.items || []);
        });
    }

    function openRole(roleName) {
        if (!roleName) return;
        currentRole = roleName;
        roleNameEl.textContent = roleName;
        countEl.textContent = "…";
        if (canManage) resetAssign();
        openModal("roleUsersModal");
        loadUsers();
        if (userSearch) userSearch.focus();
    }

    // ----- Hộp xác nhận gỡ user (#urRemoveConfirmModal) thay cho confirm() của trình duyệt -----
    var confirmModal = document.getElementById("urRemoveConfirmModal");
    var confirmOk = document.getElementById("urRemoveConfirmOk");
    var pendingWithdraw = null; // { btn, user, role } của hàng đang chờ xác nhận

    function openRemoveConfirm(btn, user, role) {
        pendingWithdraw = { btn: btn, user: user, role: role };
        document.getElementById("urRemoveConfirmUser").textContent = user;
        document.getElementById("urRemoveConfirmRole").textContent = role;
        confirmOk.disabled = false;
        confirmModal.classList.remove("hidden");
        confirmOk.focus();
    }

    function closeRemoveConfirm() {
        confirmModal.classList.add("hidden");
        var p = pendingWithdraw;
        pendingWithdraw = null;
        if (p && document.body.contains(p.btn)) p.btn.focus();
    }

    if (confirmModal) {
        confirmOk.addEventListener("click", function () {
            var p = pendingWithdraw;
            if (!p) return;
            confirmOk.disabled = true; // chống bấm đúp gửi hai lần Withdraw
            pendingWithdraw = null;
            confirmModal.classList.add("hidden");
            p.btn.disabled = true;
            postForm(appUrl("/UserRoles/Withdraw"), { roleName: p.role, userName: p.user }).then(function (data) {
                showFlash(data.message, data.ok ? "success" : "error");
                if (data.ok) { if (p.role === currentRole) loadUsers(); } else p.btn.disabled = false;
            });
        });
        document.getElementById("urRemoveConfirmCancel").addEventListener("click", closeRemoveConfirm);
        document.getElementById("urRemoveConfirmClose").addEventListener("click", closeRemoveConfirm);
        confirmModal.addEventListener("click", function (e) { if (e.target === confirmModal) closeRemoveConfirm(); });
        document.addEventListener("keydown", function (e) {
            if (e.key === "Escape" && !confirmModal.classList.contains("hidden")) closeRemoveConfirm();
        });
    }

    // Icon xóa trên từng hàng (event delegation vì hàng được render động).
    userRows.addEventListener("click", function (e) {
        var btn = e.target.closest(".ur-row-withdraw");
        if (!btn || !confirmModal) return;
        openRemoveConfirm(btn, btn.getAttribute("data-user"), currentRole);
    });

    // ----- Autocomplete + Assign (chỉ khi có quyền quản lý) -----
    var searchTimer = null;

    function hideSuggest() {
        if (!suggestBox) return;
        suggestBox.classList.add("hidden");
        suggestBox.innerHTML = "";
        userSearch.setAttribute("aria-expanded", "false");
    }

    function resetAssign() {
        if (searchTimer) clearTimeout(searchTimer);
        userSearch.value = "";
        selectedUser.value = "";
        hideSuggest();
    }

    if (canManage && userSearch) {
        function pickUser(user) {
            selectedUser.value = user.userName;
            userSearch.value = user.displayName + " (" + user.userName + ")";
            hideSuggest();
        }

        function renderSuggest(users) {
            if (!users || users.length === 0) {
                suggestBox.innerHTML = '<div class="ur-suggest-empty">No matching users found.</div>';
            } else {
                suggestBox.innerHTML = users.map(function (u, i) {
                    return '<div class="ur-suggest-item" role="option" data-idx="' + i + '">' +
                        "<span class=\"ur-suggest-name\">" + escapeHtml(u.displayName) + "</span>" +
                        "<span class=\"ur-suggest-meta\">" + escapeHtml(u.userName) +
                        (u.department ? " · " + escapeHtml(u.department) : "") + "</span></div>";
                }).join("");
                // Gắn dữ liệu user vào từng item để chọn không phải parse lại.
                Array.prototype.forEach.call(suggestBox.children, function (el, i) {
                    el.addEventListener("mousedown", function (ev) {
                        ev.preventDefault(); // giữ focus, tránh blur đóng danh sách trước khi chọn.
                        pickUser(users[i]);
                    });
                });
            }
            suggestBox.classList.remove("hidden");
            userSearch.setAttribute("aria-expanded", "true");
        }

        userSearch.addEventListener("input", function () {
            selectedUser.value = ""; // gõ lại => bỏ lựa chọn cũ, buộc chọn từ gợi ý.
            var key = userSearch.value.trim();
            if (searchTimer) clearTimeout(searchTimer);
            if (key.length < 2) { hideSuggest(); return; }
            searchTimer = setTimeout(function () {
                getJson(appUrl("/UserRoles/SearchUsers?searchKey=") + encodeURIComponent(key)).then(function (data) {
                    if (!data.ok) { hideSuggest(); showFlash(data.message || "Could not look up users.", "error"); return; }
                    renderSuggest(data.items || []);
                });
            }, 300);
        });

        userSearch.addEventListener("blur", function () { setTimeout(hideSuggest, 150); });

        assignBtn.addEventListener("click", function () {
            var role = currentRole;
            var user = selectedUser.value;
            if (!user) { showFlash("Please select a user from the suggestions.", "error"); return; }

            assignBtn.disabled = true;
            postForm(appUrl("/UserRoles/Assign"), { roleName: role, userName: user }).then(function (data) {
                assignBtn.disabled = false;
                showFlash(data.message, data.ok ? "success" : "error");
                if (data.ok) {
                    resetAssign();
                    if (role === currentRole) loadUsers();
                }
            });
        });
    }

    // Nạp role khi vào trang.
    loadRoles();
})();
