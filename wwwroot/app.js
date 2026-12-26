// ============================================================
// app.js：前端邏輯（原生 JavaScript，不用框架）
// ------------------------------------------------------------
// 流程：登入（或首次設定密碼）→ 瀏覽 D/E 碟開啟檔案 → 輸入指令
//       → AI 提案 →（兩處以上先跳提醒）→ 逐處接受/拒絕
//       （重複目標選候選；新內容可在面板直接手動修改）
//       → 確認寫回（一鍵：內部自動預覽取得 previewHash 再套用，
//         後端 HMAC 綁定含修改後文字；也可先手動預覽 diff）
//       指令在提案待確認期間保留在輸入框、送出鈕停用，
//       取消提案文字還在可改了重送，寫回成功才清空。
// 版面：提案/diff 是可拖移浮動面板，蓋在本文上；本文不縮小、
//       不捲動，提案出現時也不自動切換閱讀/原始碼模式，
//       只有按「跳到變更處」才切原始碼模式並捲到標記。
//       面板位置與左側欄狀態記 localStorage。
// 自動換行：閱讀/原始碼兩模式各自記住（localStorage 分開存），
// 工具列勾選框顯示目前模式的狀態；編輯區跟隨原始碼設定。
// 閱讀模式摺疊段落：點標題或左側箭頭摺疊該標題底下內容
// （到下一個同級或更高級標題為止），巢狀標題各自摺疊；
// 摺疊狀態不跨檔案記住，同檔案切換模式/重新載入盡量保留。
// 原始碼模式可直接編輯全文：儲存走與 AI 寫回相同的安全路徑
// （備份/外部修改偵測/編碼與換行保留）；AI 提案待確認時不可編輯，
// 未儲存修改切換檔案/模式/登出會跳確認提醒。
// 文件重新載入：工具列按鈕重讀目前檔案最新內容
// （保留模式/捲動/摺疊）；提案待確認時停用，
// 避免提案定位對到舊內容；讀取失敗保留目前畫面不清空。
// 多檔案頁籤：最多 4 個、一次編輯一個；每頁籤快取檔案資料與
// 模式/捲動/摺疊狀態，切換不重讀（外部變更用重新載入）。
// 編輯未儲存切換/關閉頁籤先自動儲存，失敗停在原頁籤；
// AI 提案待確認期間鎖定切換/開新檔/關目前頁籤。
// 頁籤清單（rootId+相對路徑）記 localStorage，重開還原並重讀，
// 讀不到的跳過提示；不還原未儲存編輯與提案。
// 檔案資訊（編碼/換行）平常不顯示、不壓縮文件高度；
// 有問題（編碼不確定/混合換行等不可寫）才在文件區上方出
// 緊湊警告列，狀態列同步顯示一次，問題解決後消失。
// ============================================================

"use strict";

const state = {
  rootId: null,
  browsePath: "",        // 目前瀏覽的相對目錄
  fileRootId: null,      // 目前開啟檔案的根目錄編號
  filePath: null,        // 目前開啟檔案的相對路徑
  content: "",
  fileHash: null,        // 開啟檔案當下的雜湊，直接編輯儲存時偵測外部修改
  writable: false,       // 後端判定可否寫入（混合換行等會擋）
  writeBlockReason: null,
  newline: "LF",
  encodingCertain: true,
  encodingConfirmed: true, // 編碼不確定時，使用者動過確認選單才算確認
  fileWarning: "",       // 目前檔案警告文字（空字串＝無問題，警告列隱藏）
  mode: "render",        // "render" 閱讀 / "source" 原始碼
  wrap: { render: true, source: true }, // 自動換行，兩模式各自記住
  editing: false,        // 原始碼直接編輯中
  proposalSetId: null,
  changes: [],
  accepted: new Set(),
  selections: {},        // multiple 提案的候選選擇 {changeId: ordinal}
  editedTexts: {},       // 面板手動修改後的新內容 {changeId: 文字}，與原提案不同才記
  previewHash: null,     // 預覽綁定值，勾選/編輯變更後失效
  tabs: [],              // 開啟的檔案頁籤（上限 4），元素見 makeTab
  activeTabKey: null,    // 目前頁籤的 key（rootId + 換行 + 相對路徑）
};

const $ = (id) => document.getElementById(id);

// ---------- 版面狀態：側欄整體隱藏/開啟（localStorage 記住） ----------
// 左側四個區塊（檔案瀏覽、最近開啟、AI 設定、修改密碼）一起收合，
// 不做各區塊獨立收合。手機寬度第一次使用時側欄預設收起，
// 讓文件區先佔滿畫面；使用者切換過之後以記住的狀態為準。

function loadLayoutState() {
  const storedSidebar = localStorage.getItem("kiteDocEditor.sidebarHidden");
  const sidebarHidden = storedSidebar !== null
    ? storedSidebar === "1"
    : window.matchMedia("(max-width: 800px)").matches;
  applySidebarHidden(sidebarHidden);
  loadWrapState();
}

function applySidebarHidden(hidden) {
  $("appView").classList.toggle("sidebar-hidden", hidden);
  $("sidebarToggleBtn").setAttribute("aria-expanded", String(!hidden));
}

$("sidebarToggleBtn").addEventListener("click", () => {
  const hidden = !$("appView").classList.contains("sidebar-hidden");
  // 開側欄時清掉舊的狀態鏡像，避免看到上一個操作的訊息。
  if (!hidden) $("sidebarStatus").textContent = "";
  applySidebarHidden(hidden);
  localStorage.setItem("kiteDocEditor.sidebarHidden", hidden ? "1" : "0");
});

// ---------- 自動換行：閱讀/原始碼各自記住 ----------
// 預設兩模式都開啟（維持原本折行顯示）。原始碼關閉時長行不折、
// 水平捲動，編輯區 textarea 跟著原始碼設定（wrap 屬性 on/off）；
// 閱讀模式主要影響 code 區塊與表格（CSS class 切換，見 style.css）。
const WRAP_KEYS = {
  render: "kiteDocEditor.wrapRender",
  source: "kiteDocEditor.wrapSource",
};

function loadWrapState() {
  for (const mode of ["render", "source"]) {
    const stored = localStorage.getItem(WRAP_KEYS[mode]);
    state.wrap[mode] = stored === null ? true : stored === "1";
  }
  applyWrapState();
}

// 把目前兩模式的換行設定套到畫面，勾選框顯示目前模式的狀態。
function applyWrapState() {
  $("docView").classList.toggle("wrap-on", state.wrap.render);
  $("docView").classList.toggle("nowrap", !state.wrap.render);
  $("sourceView").classList.toggle("nowrap", !state.wrap.source);
  const editor = $("sourceEditor");
  editor.classList.toggle("nowrap", !state.wrap.source);
  editor.wrap = state.wrap.source ? "soft" : "off";
  $("wrapToggle").checked = state.wrap[state.mode];
}

$("wrapToggle").addEventListener("change", (event) => {
  state.wrap[state.mode] = event.target.checked;
  localStorage.setItem(WRAP_KEYS[state.mode],
    event.target.checked ? "1" : "0");
  applyWrapState();
});

// ---------- 閱讀模式摺疊段落 ----------
// 渲染後把每個標題底下的內容（到下一個同級或更高級標題為止）
// 包進 .fold-body，標題左側加箭頭；點標題或箭頭切換摺疊。
// 巢狀標題在父層 body 內再遞迴處理，各自摺疊、互不影響：
// 父摺疊時整段隱藏，展開後子維持原摺疊狀態（只是 hidden 切換）。
// 只處理文件最上層的標題；引用/清單裡的標題不摺疊。
// 沒有標題（或標題底下沒內容）就不加控制，版面不變。

function headingLevel(el) {
  return /^H[1-6]$/.test(el.tagName) ? Number(el.tagName[1]) : 0;
}

// 摺疊中標題的識別鍵（層級＋文字＋同名序號），同檔案重新載入時還原用。
function captureFoldedKeys() {
  const keys = new Set();
  for (const h of $("docView").querySelectorAll(".fold-heading.folded"))
    keys.add(h.dataset.foldKey);
  return keys;
}

function setFolded(heading, folded) {
  const body = heading.nextElementSibling;
  if (!body || !body.classList.contains("fold-body")) return;
  heading.classList.toggle("folded", folded);
  body.hidden = folded;
  const btn = heading.querySelector(".fold-toggle");
  btn.textContent = folded ? "▸" : "▾";
  btn.setAttribute("aria-expanded", String(!folded));
  heading.querySelector(".fold-hint").hidden = !folded;
  updateFoldButtons(); // 手動逐段摺疊/展開後，合併按鈕標籤即時同步
}

function setupFoldSections(restoreKeys = new Set()) {
  const keyCounts = new Map();

  const decorate = (heading, body) => {
    const text = heading.textContent.trim();
    const base = `${headingLevel(heading)}:${text}`;
    const occurrence = (keyCounts.get(base) || 0) + 1;
    keyCounts.set(base, occurrence);
    heading.dataset.foldKey = `${base}#${occurrence}`;
    heading.classList.add("fold-heading");
    heading.title = "點此摺疊/展開這一段";

    const btn = document.createElement("button");
    btn.type = "button";
    btn.className = "fold-toggle";
    btn.textContent = "▾";
    btn.setAttribute("aria-expanded", "true");
    btn.setAttribute("aria-label", `摺疊/展開「${text}」`);
    heading.prepend(btn);

    // 摺疊時在標題後提示藏了多少內容，展開時隱藏。
    const chars = body.textContent.replace(/\s+/g, "").length;
    const hint = document.createElement("span");
    hint.className = "fold-hint";
    hint.textContent = ` …（已摺疊，約 ${chars} 字）`;
    hint.hidden = true;
    heading.append(hint);

    heading.addEventListener("click", (event) => {
      if (event.target.closest("a")) return; // 標題內的連結照常點
      setFolded(heading, !heading.classList.contains("folded"));
    });
    if (restoreKeys.has(heading.dataset.foldKey)) setFolded(heading, true);
  };

  const process = (container) => {
    let node = container.firstElementChild;
    while (node) {
      const level = headingLevel(node);
      if (!level) { node = node.nextElementSibling; continue; }
      // 收集此標題底下的兄弟元素，直到同級或更高級標題。
      const moved = [];
      let sib = node.nextElementSibling;
      while (sib && !(headingLevel(sib) && headingLevel(sib) <= level)) {
        moved.push(sib);
        sib = sib.nextElementSibling;
      }
      const hasContent = moved.some((n) =>
        n.textContent.trim() !== "" || n.querySelector("img, table, pre, hr"));
      if (!hasContent) { node = sib; continue; } // 空段落不加摺疊控制
      const body = document.createElement("div");
      body.className = "fold-body";
      node.after(body);
      for (const n of moved) body.appendChild(n);
      decorate(node, body);
      process(body); // 巢狀標題各自摺疊
      node = sib;
    }
  };

  process($("docView"));
  updateFoldButtons();
}

// 全部摺疊/展開合併成一顆，只在閱讀模式且文件有可摺疊標題時顯示。
// 狀態邏輯：全部段落都已摺疊 → 按鈕顯示「全部展開」；
// 否則（全部展開或只有部分摺疊）→ 顯示「全部摺疊」，
// 因為此時使用者多半想一次收起。點擊就做按鈕上寫的動作。
function updateFoldButtons() {
  const headings = $("docView").querySelectorAll(".fold-heading");
  const show = state.mode === "render" && headings.length > 0;
  const btn = $("foldToggleBtn");
  btn.hidden = !show;
  if (!show) return;
  const allFolded =
    [...headings].every((h) => h.classList.contains("folded"));
  // 注意：SVG 元素設 .hidden 屬性無效，要用 toggleAttribute 切換。
  $("foldAllIcon").toggleAttribute("hidden", allFolded);
  $("expandAllIcon").toggleAttribute("hidden", !allFolded);
  $("foldToggleText").textContent = allFolded ? "全部展開" : "全部摺疊";
  btn.setAttribute("aria-label", allFolded ? "全部展開" : "全部摺疊");
}

$("foldToggleBtn").addEventListener("click", () => {
  const headings = $("docView").querySelectorAll(".fold-heading");
  const allFolded =
    [...headings].every((h) => h.classList.contains("folded"));
  for (const h of headings) setFolded(h, !allFolded);
  updateFoldButtons();
});

function setStatus(message, kind = "") {
  const el = $("status");
  el.textContent = message;
  el.className = "status " + kind;
  // 手機側欄全屏時文件區連同狀態列隱藏，鏡像一份到側欄內才看得到錯誤；
  // 桌機由 CSS 隱藏鏡像，不會重複顯示。
  const side = $("sidebarStatus");
  side.textContent = message;
  side.className = "status " + kind;
}

function escapeHtml(text) {
  return text
    .replaceAll("&", "&amp;")
    .replaceAll("<", "&lt;")
    .replaceAll(">", "&gt;")
    .replaceAll('"', "&quot;");
}

// 統一 API 呼叫；401 時切回登入畫面。
async function api(path, options = {}) {
  const response = await fetch(path, {
    headers: { "Content-Type": "application/json" },
    ...options,
  });
  const data = await response.json().catch(() => ({}));
  if (response.status === 401 && !path.startsWith("/api/auth/")) {
    showAuth(false);
    throw new Error("登入已過期，請重新登入。");
  }
  if (!response.ok) {
    throw new Error(data.error || `請求失敗（HTTP ${response.status}）`);
  }
  return data;
}

// ---------- 登入 / 首次設定 ----------

let authMode = "login"; // "login" 或 "setup"

function showAuth(needsSetup) {
  authMode = needsSetup ? "setup" : "login";
  $("authView").hidden = false;
  $("appView").hidden = true;
  $("authHint").textContent = needsSetup
    ? "第一次使用：請設定工具自己的存取密碼（與 Windows 密碼無關，至少 8 字元）。"
    : "請輸入存取密碼。";
  $("authConfirmRow").hidden = !needsSetup;
  $("authSubmit").textContent = needsSetup ? "設定密碼並登入" : "登入";
  $("authError").textContent = "";
}

async function initAuth() {
  const status = await api("/api/auth/status");
  if (status.authenticated) {
    await enterApp();
  } else {
    showAuth(!status.passwordSet);
  }
}

$("authForm").addEventListener("submit", async (event) => {
  event.preventDefault();
  const password = $("authPassword").value;
  try {
    if (authMode === "setup") {
      if (password !== $("authPassword2").value)
        throw new Error("兩次輸入的密碼不一致。");
      await api("/api/auth/setup", {
        method: "POST",
        body: JSON.stringify({ password }),
      });
    } else {
      await api("/api/auth/login", {
        method: "POST",
        body: JSON.stringify({ password }),
      });
    }
    $("authPassword").value = "";
    $("authPassword2").value = "";
    await enterApp();
  } catch (err) {
    $("authError").textContent = err.message;
  }
});

$("logoutBtn").addEventListener("click", async () => {
  // 未儲存修改先確認，避免登出就遺失編輯內容。
  if (!confirmDiscardEdit("登出")) return;
  exitEditMode();
  await api("/api/auth/logout", { method: "POST", body: "{}" }).catch(() => {});
  showAuth(false);
});

async function enterApp() {
  $("authView").hidden = true;
  $("appView").hidden = false;
  await loadRoots();
  await loadRecent();
  await loadSettings();
  // 登入後才還原頁籤清單（登出不清清單，個人裝置下次登入接續）；
  // 同一頁面登出再登入時頁籤還在記憶體，不重複還原。
  if (state.tabs.length === 0) await restoreTabs();
  else renderTabs();
}

// ---------- 檔案瀏覽 ----------

async function loadRoots() {
  const { roots } = await api("/api/roots");
  const select = $("rootSelect");
  select.innerHTML = "";
  for (const root of roots) {
    const option = document.createElement("option");
    option.value = root.id;
    option.textContent = root.name;
    select.appendChild(option);
  }
  if (roots.length > 0) {
    state.rootId = roots[0].id;
    select.value = state.rootId;
    await browse("");
  }
}

async function browse(path) {
  try {
    const data = await api(
      `/api/browse?rootId=${encodeURIComponent(state.rootId)}&path=${encodeURIComponent(path)}`);
    state.browsePath = path;
    $("browsePath").textContent = path ? `/${path}` : "（根目錄）";
    // 路徑列過長會被截斷，tooltip 顯示完整路徑（工具列不加，僅檔案瀏覽區）。
    $("browsePath").title = path ? `/${path}` : "（根目錄）";
    const list = $("browseList");
    list.innerHTML = "";
    if (data.entries.length === 0) {
      list.innerHTML = "<li class='meta'>（沒有子資料夾或文字檔）</li>";
    }
    for (const entry of data.entries) {
      const li = document.createElement("li");
      const btn = document.createElement("button");
      btn.type = "button";
      btn.className = "browse-item";
      btn.textContent = entry.isDirectory
        ? `📁 ${entry.name}`
        : `📄 ${entry.name}`;
      // 名稱過長被省略號截斷時，tooltip 顯示完整名稱；一律設定，做法簡單一致。
      btn.title = entry.name;
      btn.addEventListener("click", () => {
        if (entry.isDirectory) browse(entry.relativePath);
        else openFile(state.rootId, entry.relativePath, { fromSidebar: true });
      });
      li.appendChild(btn);
      list.appendChild(li);
    }
  } catch (err) {
    setStatus(err.message, "error");
  }
}

$("rootSelect").addEventListener("change", (e) => {
  state.rootId = e.target.value;
  browse("");
});

$("upBtn").addEventListener("click", () => {
  if (!state.browsePath) return;
  const parts = state.browsePath.split("/");
  parts.pop();
  browse(parts.join("/"));
});

async function loadRecent() {
  const { recent } = await api("/api/recent");
  const list = $("recentList");
  list.innerHTML = "";
  if (recent.length === 0) {
    list.innerHTML = "<li class='meta'>（尚無）</li>";
    return;
  }
  for (const item of recent) {
    const li = document.createElement("li");
    const btn = document.createElement("button");
    btn.type = "button";
    btn.className = "browse-item recent-item";
    // 檔名為主、上一層資料夾小字輔助，同名檔案分辨得出；
    // tooltip 顯示完整路徑，過長名稱看得到全貌。
    btn.title = item.relativePath;
    const nameSpan = document.createElement("span");
    nameSpan.className = "recent-name";
    nameSpan.textContent = item.name;
    btn.appendChild(nameSpan);
    const parts = item.relativePath.split(/[\\/]/);
    if (parts.length > 1) {
      const dirSpan = document.createElement("span");
      dirSpan.className = "recent-dir";
      dirSpan.textContent = parts[parts.length - 2];
      btn.appendChild(dirSpan);
    }
    btn.addEventListener("click", () =>
      openFile(item.rootId, item.relativePath, { fromSidebar: true }));
    li.appendChild(btn);
    list.appendChild(li);
  }
}

// ---------- 開啟檔案 ----------

// 重新載入鈕可用條件：已開啟檔案、沒有 AI 提案待確認。
// 提案待確認時停用，避免重讀後提案定位對到舊內容；
// 請先確認寫回或取消提案再重新載入。
function updateReloadButton() {
  const btn = $("reloadBtn");
  let reason = "";
  if (!state.filePath) reason = "請先開啟檔案";
  else if (state.proposalSetId)
    reason = "AI 提案待確認，請先確認或取消提案再重新載入";
  btn.disabled = reason !== ""; // 不顯示 tooltip，停用原因不另提示
}

// 重新載入目前檔案：外部修改後重讀最新內容。
// 保留目前模式、捲動位置與摺疊狀態；編輯中有未儲存修改時
// loadFile 會先跳確認（同檔案重讀不自動儲存），取消則不重讀。
async function reloadCurrentFile() {
  if (!state.filePath || state.proposalSetId) return;
  const ok = await loadFile(state.fileRootId, state.filePath);
  // 重讀後有檔案警告時，狀態列留給警告提示，不被成功訊息蓋掉。
  if (ok && !state.fileWarning)
    setStatus("已重新載入檔案最新內容。", "ok");
}

// ---------- 多檔案頁籤 ----------
// 每個頁籤快取檔案資料（內容/HTML/雜湊/編碼等）與檢視狀態
// （模式、閱讀/原始碼捲動、摺疊、編碼確認），切換直接套用快取不重讀；
// 外部變更要看最新內容按重新載入。後端不需改：讀檔/儲存/提案
// 本來就以 rootId+相對路徑為單位，頁籤只是前端狀態。
const MAX_TABS = 4;
const TABS_KEY = "kiteDocEditor.tabs";

function tabKey(rootId, path) { return `${rootId}\n${path}`; }
function activeTab() {
  return state.tabs.find((t) => t.key === state.activeTabKey) || null;
}

function makeTab(rootId, path, file) {
  return {
    key: tabKey(rootId, path),
    rootId, path, file,
    mode: "render",
    docScroll: 0,
    sourceScroll: 0,
    foldKeys: [],
    encodingConfirmed: file.encodingCertain,
    encodingChoice: "utf-8",
  };
}

// 頁籤清單存 localStorage（只存 rootId+相對路徑與目前頁籤，不存內容）。
function persistTabs() {
  const active = activeTab();
  localStorage.setItem(TABS_KEY, JSON.stringify({
    tabs: state.tabs.map((t) => ({ rootId: t.rootId, path: t.path })),
    active: active ? { rootId: active.rootId, path: active.path } : null,
  }));
}

function renderTabs() {
  const bar = $("tabBar");
  bar.innerHTML = "";
  bar.hidden = state.tabs.length === 0;
  for (const tab of state.tabs) {
    const name = tab.path.split(/[\\/]/).pop();
    const el = document.createElement("div");
    el.className = "file-tab" + (tab.key === state.activeTabKey ? " active" : "");
    const nameBtn = document.createElement("button");
    nameBtn.type = "button";
    nameBtn.className = "tab-name";
    nameBtn.textContent = name;
    nameBtn.title = tab.path; // 超長檔名省略號，title 顯示完整路徑
    nameBtn.setAttribute("aria-label", `切換到 ${name}`);
    if (tab.key === state.activeTabKey)
      nameBtn.setAttribute("aria-current", "true");
    nameBtn.addEventListener("click", () => switchTab(tab.key));
    const closeBtn = document.createElement("button");
    closeBtn.type = "button";
    closeBtn.className = "tab-close";
    closeBtn.textContent = "×";
    closeBtn.title = `關閉 ${name}`;
    closeBtn.setAttribute("aria-label", `關閉 ${name}`);
    closeBtn.addEventListener("click", () => closeTab(tab.key));
    el.append(nameBtn, closeBtn);
    bar.appendChild(el);
  }
  // 目前頁籤捲進可見範圍（手機頁籤列左右捲動時不藏起來）。
  bar.querySelector(".file-tab.active")
    ?.scrollIntoView({ block: "nearest", inline: "nearest" });
}

// AI 提案待確認期間鎖定頁籤操作：先確認寫回或取消提案，
// 避免提案對象與畫面檔案不一致。回傳 true 表示被鎖定（已提示）。
function proposalLocked(action) {
  if (!state.proposalSetId) return false;
  setStatus(
    `AI 提案待確認，請先確認寫回或取消提案，再${action}。`, "error");
  return true;
}

// 把目前畫面狀態（模式/捲動/摺疊/編碼確認）存回目前頁籤。
function captureTabState() {
  const tab = activeTab();
  if (!tab) return;
  tab.mode = state.mode;
  tab.docScroll = $("docView").scrollTop;
  tab.sourceScroll = state.editing
    ? $("sourceEditor").scrollTop
    : $("sourceView").scrollTop;
  tab.foldKeys = [...captureFoldedKeys()];
  tab.encodingConfirmed = state.encodingConfirmed;
  tab.encodingChoice = $("encodingSelect").value;
}

// 檔案警告列：編碼/換行正常時完全隱藏，不佔文件高度；
// 有問題才在文件區上方出現緊湊警告，只講問題本身，
// 狀態列同步顯示一次（彈出感），警告列常駐到問題解決。
// 編碼不確定附確認選單，確認後（state.encodingConfirmed）消失；
// 混合換行等不可寫原因顯示到換檔案/重新載入解決為止。
function renderFileWarning(file) {
  const encodingProblem = !file.encodingCertain && !state.encodingConfirmed;
  const parts = [];
  if (encodingProblem)
    parts.push("編碼不確定（UTF-8 與 Big5 皆可解讀）");
  if (file.newline === "mixed")
    parts.push("混合換行（CRLF 與 LF 混雜），無法寫入，請先統一換行");
  else if (!file.writable && file.encodingCertain)
    parts.push(file.writeBlockReason || "此檔案不可寫入");
  // 編碼已確認時後端 writable 仍為 false（原因就是編碼未確認），
  // 那不是問題，不顯示警告。
  $("encodingRow").hidden = !encodingProblem;
  $("fileWarning").hidden = parts.length === 0;
  $("fileWarningText").textContent = parts.length === 0 ? "" :
    `⚠ ${parts.join("；")}${encodingProblem ? "，" : "。"}`;
  state.fileWarning = parts.length === 0 ? "" :
    parts.join("；") +
    (encodingProblem ? "，請在文件區上方確認編碼後才能寫入。" : "。");
  if (state.fileWarning) setStatus(state.fileWarning, "error");
}

// 把某頁籤套到畫面：狀態、內容、模式、捲動、摺疊一起還原。
function activateTab(tab) {
  state.activeTabKey = tab.key;
  state.fileRootId = tab.rootId;
  state.filePath = tab.path;
  state.content = tab.file.content;
  state.fileHash = tab.file.hash;
  state.writable = tab.file.writable;
  state.writeBlockReason = tab.file.writeBlockReason;
  state.newline = tab.file.newline;
  state.encodingCertain = tab.file.encodingCertain;
  state.encodingConfirmed = tab.encodingConfirmed;
  $("encodingSelect").value = tab.encodingChoice;
  // 頂欄只顯示檔名本體，不顯示整條路徑（長路徑會撐開工具列）；
  // 過長時 CSS 單行省略號截斷。完整路徑在頁籤 title 看得到。
  $("currentFile").textContent = tab.path.split(/[\\/]/).pop();
  $("docView").innerHTML = tab.file.html;
  setupFoldSections(new Set(tab.foldKeys));
  renderSource();
  state.mode = tab.mode;
  applyModeUI(); // 含捲動還原（顯示後才設 scrollTop）
  renderFileWarning(tab.file);
  updateEditButton();
  updateReloadButton();
  renderTabs();
  persistTabs();
}

// 關到剩 0 個頁籤：回到未開啟狀態。
function clearCurrentFile() {
  state.activeTabKey = null;
  state.fileRootId = null;
  state.filePath = null;
  state.content = "";
  state.fileHash = null;
  state.writable = false;
  state.writeBlockReason = null;
  state.mode = "render";
  $("currentFile").textContent = "尚未開啟檔案";
  $("docView").innerHTML = "";
  $("sourceView").textContent = "";
  state.fileWarning = "";
  $("fileWarning").hidden = true;
  $("fileWarningText").textContent = "";
  $("encodingRow").hidden = true;
  applyModeUI();
  updateEditButton();
  updateReloadButton();
  renderTabs();
  persistTabs();
}

async function fetchFile(rootId, path) {
  return api(
    `/api/file?rootId=${encodeURIComponent(rootId)}&path=${encodeURIComponent(path)}`);
}

// 編輯未儲存時自動儲存（切換/關閉頁籤、開新檔案前）。
// 走既有 /api/file/save 安全路徑（含備份）；成功離開編輯並更新快取，
// 失敗回 false 停在原頁籤，內容不遺失。沒在編輯或沒改過直接回 true。
async function autoSaveEdit(action) {
  if (!state.editing) return true;
  if (!isEditDirty()) { exitEditMode(); return true; }
  const editor = $("sourceEditor");
  try {
    const data = await api("/api/file/save", {
      method: "POST",
      body: JSON.stringify({
        rootId: state.fileRootId,
        path: state.filePath,
        content: editor.value,
        expectedHash: state.fileHash,
        confirmedEncoding: state.encodingCertain
          ? null
          : $("encodingSelect").value,
      }),
    });
    const keepScroll = editor.scrollTop;
    exitEditMode();
    $("sourceView").scrollTop = keepScroll;
    state.content = editor.value;
    state.fileHash = data.newHash;
    // 重讀一次更新頁籤快取（HTML/雜湊/編碼資訊），切回來是最新內容；
    // 重讀失敗不擋切換，快取內容已更新、HTML 下次重新載入會同步。
    const tab = activeTab();
    if (tab) {
      try { tab.file = await fetchFile(tab.rootId, tab.path); }
      catch { tab.file = { ...tab.file, content: state.content, hash: data.newHash }; }
    }
    setStatus(`已自動儲存，備份：${data.backupName}`, "ok");
    return true;
  } catch (err) {
    setStatus(
      `自動儲存失敗，未${action}：${err.message}`, "error");
    return false;
  }
}

// 切換頁籤：提案鎖定擋下；編輯未儲存先自動儲存，失敗不切。
async function switchTab(key) {
  if (key === state.activeTabKey) return true;
  if (proposalLocked("切換頁籤")) return false;
  const target = state.tabs.find((t) => t.key === key);
  if (!target) return false;
  if (!await autoSaveEdit("切換頁籤")) return false;
  captureTabState();
  clearProposals();
  activateTab(target);
  if (!state.fileWarning) setStatus(""); // 有警告時保留狀態列提示
  return true;
}

// 關閉頁籤：關目前頁籤受提案鎖定與自動儲存規則約束，
// 關其他頁籤直接關。關目前的切到相鄰頁籤（右邊優先，沒有就左邊）。
async function closeTab(key) {
  const index = state.tabs.findIndex((t) => t.key === key);
  if (index < 0) return false;
  if (key !== state.activeTabKey) {
    state.tabs.splice(index, 1);
    renderTabs();
    persistTabs();
    return true;
  }
  if (proposalLocked("關閉目前頁籤")) return false;
  if (!await autoSaveEdit("關閉頁籤")) return false;
  captureTabState();
  state.tabs.splice(index, 1);
  clearProposals();
  const next = state.tabs[index] || state.tabs[index - 1];
  if (next) activateTab(next);
  else clearCurrentFile();
  if (!state.fileWarning) setStatus("");
  return true;
}

// 開啟檔案（檔案瀏覽/最近開啟）：已開啟就切到該頁籤不重複開；
// 上限 4 個，開第 5 個提示先關掉一個，不自動擠掉。
// options.fromSidebar：手機從側欄選檔成功後自動收起全屏側欄。
async function openFile(rootId, path, options = {}) {
  const key = tabKey(rootId, path);
  const existing = state.tabs.find((t) => t.key === key);
  let ok = false;
  if (existing) {
    ok = key === state.activeTabKey ? true : await switchTab(key);
  } else {
    if (proposalLocked("開啟新檔案")) return false;
    if (state.tabs.length >= MAX_TABS) {
      setStatus(
        `頁籤已達上限 ${MAX_TABS} 個，請先關閉一個頁籤再開啟新檔案。`,
        "error");
      return false;
    }
    try {
      // 先讀取成功才動目前畫面：檔案不存在時顯示錯誤，
      // 目前文件與編輯中未儲存文字都保留，不先自動儲存。
      const file = await fetchFile(rootId, path);
      if (!await autoSaveEdit("開啟新檔案")) return false;
      captureTabState();
      const tab = makeTab(rootId, path, file);
      state.tabs.push(tab);
      clearProposals();
      activateTab(tab);
      if (!state.fileWarning) setStatus("");
      loadRecent().catch(() => {});
      ok = true;
    } catch (err) {
      setStatus(err.message, "error");
      return false;
    }
  }
  if (ok && options.fromSidebar &&
      window.matchMedia("(max-width: 800px)").matches) {
    applySidebarHidden(true);
    localStorage.setItem("kiteDocEditor.sidebarHidden", "1");
  }
  return ok;
}

// 重開/重新整理還原頁籤清單：逐一重新讀取最新內容，
// 被刪/讀不到的跳過並提示；還原當時記住的目前頁籤。
async function restoreTabs() {
  let stored = null;
  try { stored = JSON.parse(localStorage.getItem(TABS_KEY)); }
  catch { /* 存壞了就當沒有 */ }
  if (!stored || !Array.isArray(stored.tabs) || stored.tabs.length === 0)
    return;
  const skipped = [];
  const seen = new Set();
  for (const item of stored.tabs.slice(0, MAX_TABS)) {
    if (!item || typeof item.path !== "string") continue;
    const key = tabKey(item.rootId, item.path);
    if (seen.has(key)) continue;
    seen.add(key);
    try {
      const file = await fetchFile(item.rootId, item.path);
      state.tabs.push(makeTab(item.rootId, item.path, file));
    } catch {
      skipped.push(item.path.split(/[\\/]/).pop());
    }
  }
  if (state.tabs.length === 0) {
    persistTabs(); // 全部讀不到就清掉清單，下次不再試
    if (skipped.length > 0)
      setStatus(`上次的頁籤檔案已不存在，略過：${skipped.join("、")}`, "error");
    return;
  }
  const wanted = stored.active
    ? tabKey(stored.active.rootId, stored.active.path) : null;
  const target =
    state.tabs.find((t) => t.key === wanted) || state.tabs[0];
  activateTab(target);
  if (skipped.length > 0)
    setStatus(
      `已還原 ${state.tabs.length} 個頁籤；讀不到已略過：${skipped.join("、")}` +
      (state.fileWarning ? ` ${state.fileWarning}` : ""),
      "error");
}

// 重新載入目前頁籤檔案（重新載入鈕/寫回後/手動儲存後共用）：
// 重讀最新內容，保留模式、捲動與摺疊；編輯未儲存先跳確認
// （同檔案重讀不自動儲存，避免把半成品寫回去）；
// 讀取失敗保留目前畫面不清空。
async function loadFile(rootId, path) {
  try {
    const file = await fetchFile(rootId, path);
    if (!confirmDiscardEdit("重新載入")) return false;
    exitEditMode();
    const tab = activeTab();
    const keepDocScroll = $("docView").scrollTop;
    const keepSourceScroll = $("sourceView").scrollTop;
    const restoreFoldKeys = captureFoldedKeys();
    if (tab && tab.key === tabKey(rootId, path)) {
      tab.file = file;
      tab.docScroll = keepDocScroll;
      tab.sourceScroll = keepSourceScroll;
      tab.foldKeys = [...restoreFoldKeys];
      tab.encodingConfirmed = file.encodingCertain;
      activateTab(tab);
    } else {
      // 理論上不會走到（loadFile 只重讀目前頁籤）；保險起見直接套用。
      state.fileRootId = rootId;
      state.filePath = path;
      state.content = file.content;
      state.fileHash = file.hash;
      state.writable = file.writable;
      state.writeBlockReason = file.writeBlockReason;
      state.newline = file.newline;
      state.encodingCertain = file.encodingCertain;
      state.encodingConfirmed = file.encodingCertain;
      $("currentFile").textContent = path.split(/[\\/]/).pop();
      $("docView").innerHTML = file.html;
      setupFoldSections(restoreFoldKeys);
      renderSource();
      $("docView").scrollTop = keepDocScroll;
      $("sourceView").scrollTop = keepSourceScroll;
      renderFileWarning(file);
      updateEditButton();
      updateReloadButton();
    }
    clearProposals();
    if (!state.fileWarning) setStatus("");
    loadRecent().catch(() => {});
    return true;
  } catch (err) {
    setStatus(err.message, "error");
    return false;
  }
}

// 原始碼模式顏色標記。位置以後端定位為準的概念在前端簡化為搜尋顯示；
// multiple 提案依使用者選的候選序號標記。
function renderSource() {
  const view = $("sourceView");
  if (state.changes.length === 0) {
    view.textContent = state.content;
    return;
  }

  const marks = [];
  for (const change of state.changes) {
    if (change.status === "not-found") continue;
    if (change.status === "multiple") {
      const pick = state.selections[change.id];
      if (pick === undefined) continue; // 還沒選候選就不標記
      // 前端沒有候選的絕對位置，用第 pick 次出現來對應（僅供顯示）。
      // pick = -1 是「全部套用」約定值：全部候選處都標記。
      const ordinals = pick === -1
        ? change.candidates.map((c) => c.ordinal)
        : [pick];
      for (const ordinal of ordinals) {
        const index = nthIndexOf(state.content, change.targetText, ordinal);
        if (index >= 0) marks.push({ change, index });
      }
    } else {
      const index = state.content.indexOf(change.targetText);
      if (index >= 0) marks.push({ change, index });
    }
  }
  marks.sort((a, b) => a.index - b.index);

  let html = "";
  let cursor = 0;
  for (const { change, index } of marks) {
    if (index < cursor) continue;
    html += escapeHtml(state.content.slice(cursor, index));
    const rejected = !state.accepted.has(change.id);
    const cls = change.category === "typo" ? "typo" : change.type;
    // 每處變更包一層錨點 span（data-change-id），「跳到變更處」靠它定位；
    // 就算該處被拒絕、沒有顏色標記，錨點還在，一樣跳得到。
    let inner;
    if (change.type === "add") {
      inner = escapeHtml(change.targetText);
      if (!rejected) inner += `<mark class="add">${escapeHtml(effectiveNewText(change))}</mark>`;
    } else if (change.type === "delete") {
      inner = rejected
        ? escapeHtml(change.targetText)
        : `<mark class="delete">${escapeHtml(change.targetText)}</mark>`;
    } else {
      inner = rejected
        ? escapeHtml(change.targetText)
        : `<mark class="${cls}">${escapeHtml(effectiveNewText(change))}</mark>`;
    }
    html += `<span class="mark-anchor" data-change-id="${escapeHtml(change.id)}">${inner}</span>`;
    cursor = index + change.targetText.length;
  }
  html += escapeHtml(state.content.slice(cursor));
  view.innerHTML = html;
}

function nthIndexOf(text, needle, n) {
  let from = 0;
  for (let i = 0; i <= n; i++) {
    const idx = text.indexOf(needle, from);
    if (idx < 0) return -1;
    if (i === n) return idx;
    from = idx + 1;
  }
  return -1;
}

// ---------- AI 設定 ----------

async function loadSettings() {
  const settings = await api("/api/settings");
  $("keyStatus").textContent = settings.hasApiKey
    ? `金鑰已設定（${settings.baseUrl}）`
    : "⚠ 尚未設定 LLM share 金鑰，下方填入後儲存。";
  const select = $("modelSelect");
  select.innerHTML = "";
  const option = document.createElement("option");
  option.value = settings.model;
  option.textContent = settings.model;
  select.appendChild(option);
  select.value = settings.model;
}

$("refreshModelsBtn").addEventListener("click", async () => {
  try {
    const data = await api("/api/models");
    const select = $("modelSelect");
    select.innerHTML = "";
    for (const model of data.models) {
      const option = document.createElement("option");
      option.value = model;
      option.textContent = model;
      select.appendChild(option);
    }
    select.value = data.current;
    setStatus(`模型清單已載入（${data.models.length} 個）。`, "ok");
  } catch (err) {
    setStatus(err.message, "error");
  }
});

$("modelSelect").addEventListener("change", async (e) => {
  try {
    await api("/api/settings/model", {
      method: "POST",
      body: JSON.stringify({ model: e.target.value }),
    });
    setStatus(`模型已切換為 ${e.target.value}。`, "ok");
  } catch (err) {
    setStatus(err.message, "error");
  }
});

$("saveKeyBtn").addEventListener("click", async () => {
  try {
    await api("/api/settings/apikey", {
      method: "POST",
      body: JSON.stringify({ apiKey: $("apiKeyInput").value }),
    });
    $("apiKeyInput").value = "";
    await loadSettings();
    setStatus("金鑰已儲存到本機設定。", "ok");
  } catch (err) {
    setStatus(err.message, "error");
  }
});

// ---------- 提案流程 ----------

function clearProposals() {
  state.proposalSetId = null;
  state.changes = [];
  state.accepted.clear();
  state.selections = {};
  state.editedTexts = {};
  state.previewHash = null;
  // 提案結束（取消/寫回/換檔案）：送出鈕恢復可用。
  // 輸入框文字不在這裡動——取消時保留、寫回成功才由 applyChanges 清空。
  $("sendBtn").disabled = false;
  $("proposalPanel").hidden = true;
  showPanelView("proposals");
  updateApplyButton();
  updateEditButton(); // 提案結束後編輯鈕恢復（若檔案可寫）
  updateReloadButton(); // 提案結束後重新載入鈕恢復
}

function invalidatePreview() {
  state.previewHash = null;
  updateApplyButton();
}

// 一鍵確認：不用先手動預覽，按下後內部自動預覽再寫回。
// 沒有接受任何變更（或沒有提案）時才停用。
function updateApplyButton() {
  const btn = $("applyBtn");
  btn.disabled = !state.proposalSetId || state.accepted.size === 0;
  btn.textContent = "確認寫回檔案";
}

// 某處提案目前有效的新內容：手動修改過就用修改後文字，否則用 AI 提案原文。
function effectiveNewText(change) {
  return state.editedTexts[change.id] ?? change.newText;
}

async function sendInstruction() {
  if (state.editing) {
    setStatus("編輯中，請先儲存或取消編輯，再下 AI 指令。", "error");
    return;
  }
  if (!state.filePath) {
    setStatus("請先從左側瀏覽開啟一個檔案。", "error");
    return;
  }
  const instruction = $("instruction").value.trim();
  if (!instruction) {
    setStatus("請輸入修改指令。", "error");
    return;
  }
  setStatus("AI 產生提案中…");
  $("sendBtn").disabled = true;
  try {
    const data = await api("/api/proposals", {
      method: "POST",
      body: JSON.stringify({
        rootId: state.fileRootId,
        path: state.filePath,
        instruction,
        confirmedEncoding: state.encodingCertain
          ? null
          : $("encodingSelect").value,
      }),
    });
    // 指令保留在輸入框：提案待確認期間不清空、送出鈕停用，
    // 取消提案後文字還在、改幾個字就能重送；寫回成功才清空。
    // 送出失敗走 catch，文字同樣保留。
    state.proposalSetId = data.proposalSetId;
    state.changes = data.changes;
    state.selections = {};
    state.editedTexts = {};
    state.previewHash = null;
    state.accepted = new Set(
      data.changes.filter((c) => c.status !== "not-found").map((c) => c.id));
    updateEditButton(); // 提案待確認期間不可直接編輯（避免定位衝突）
    updateReloadButton(); // 提案待確認期間不可重新載入（同上）
    $("proposalNote").textContent = data.note ? `AI 說明：${data.note}` : "";

    if (data.changes.length === 0) {
      clearProposals();
      renderSource();
      setStatus(data.note || "AI 沒有提出任何變更。", "ok");
      return;
    }
    setStatus("");
    renderSource();
    if (data.changeCount >= 2) {
      showMultiDialog(data);
    } else {
      showProposalPanel();
    }
    updateApplyButton();
  } catch (err) {
    setStatus(err.message, "error");
    $("sendBtn").disabled = false;
  }
  // 成功且有提案待確認：送出鈕維持停用（避免重複送出同一指令），
  // 取消或寫回時由 clearProposals 恢復。無變更時上面已 clearProposals 恢復。
}

function showMultiDialog(data) {
  const ok = data.changes.filter((c) => c.status !== "not-found");
  $("multiSummary").textContent =
    `這次指令共牽動 ${ok.length} 處變更，其中連帶影響 ` +
    `${ok.filter((c) => c.isCollateral).length} 處。`;

  const fill = (ulId, items) => {
    const ul = $(ulId);
    ul.innerHTML = "";
    if (items.length === 0) {
      ul.innerHTML = "<li>（無）</li>";
      return;
    }
    for (const c of items) {
      const li = document.createElement("li");
      // 對話框內直接給 checkbox 逐處勾選（與提案面板同一份 accepted 集合），
      // 不必等進面板才能選；取消勾選的進面板後也維持未勾選。
      const label = document.createElement("label");
      label.className = "multi-item";
      const checkbox = document.createElement("input");
      checkbox.type = "checkbox";
      checkbox.checked = state.accepted.has(c.id);
      checkbox.addEventListener("change", () => {
        if (checkbox.checked) state.accepted.add(c.id);
        else state.accepted.delete(c.id);
        li.classList.toggle("rejected", !checkbox.checked);
        updateSummary();
        renderSource();
      });
      li.classList.toggle("rejected", !checkbox.checked);
      label.appendChild(checkbox);
      label.appendChild(document.createTextNode(
        ` ${c.title}${c.category === "typo" ? "（錯字修正）" : ""}`));
      li.appendChild(label);
      ul.appendChild(li);
    }
  };
  fill("multiDesignated", ok.filter((c) => !c.isCollateral));
  fill("multiCollateral", ok.filter((c) => c.isCollateral));
  $("multiDialog").showModal();
}

function showProposalPanel() {
  // 每次提案出現預設展開、回到提案清單；本文完全不動：
  // 不切換模式、不捲動文件區（任何模式都一樣）。
  setPanelCollapsed(false);
  showPanelView("proposals");
  $("proposalPanel").hidden = false;
  renderChangeList();
  positionFloatingPanel();
}

// 面板內切換：提案清單 / diff 預覽，寫回按鈕列兩邊共用。
function showPanelView(view) {
  const diff = view === "diff";
  $("proposalView").hidden = diff;
  $("diffPanel").hidden = !diff;
  $("backToProposalsBtn").hidden = !diff;
}

// ---------- 浮動面板：定位、拖移、收合 ----------
// 位置存 localStorage（kiteDocEditor.panelPos），下次提案出現維持；
// 沒有存過就放在畫面下半部置中、輸入框上方。

const PANEL_POS_KEY = "kiteDocEditor.panelPos";

function clampPanelPosition(x, y) {
  const panel = $("proposalPanel");
  const width = panel.offsetWidth;
  const headerHeight = Math.ceil(
    $("proposalDragBar").getBoundingClientRect().height) || 44;
  // 面板寬度放得下視窗時整體夾在畫面內（存的位置換到小螢幕也不會跑出去）；
  // 放不下時至少留 120px 寬的標題列可見，隨時拖得回來。
  const minX = width <= window.innerWidth ? 0 : -width + 120;
  const maxX = width <= window.innerWidth
    ? window.innerWidth - width
    : window.innerWidth - 120;
  // 多留 2px 緩衝（面板邊框與次像素進位），標題列完整留在畫面內。
  const maxY = window.innerHeight - headerHeight - 2;
  return {
    x: Math.min(Math.max(x, minX), Math.max(maxX, minX)),
    y: Math.min(Math.max(y, 0), Math.max(maxY, 0)),
  };
}

function applyPanelPosition(x, y) {
  const pos = clampPanelPosition(x, y);
  const panel = $("proposalPanel");
  panel.style.left = `${pos.x}px`;
  panel.style.top = `${pos.y}px`;
  return pos;
}

function positionFloatingPanel() {
  let stored = null;
  try {
    stored = JSON.parse(localStorage.getItem(PANEL_POS_KEY));
  } catch { /* 存壞了就用預設位置 */ }
  if (stored && Number.isFinite(stored.x) && Number.isFinite(stored.y)) {
    applyPanelPosition(stored.x, stored.y);
    return;
  }
  // 預設：水平置中，底部貼在輸入框上方留一點間距。
  const panel = $("proposalPanel");
  const footerHeight = document.querySelector("footer").offsetHeight;
  applyPanelPosition(
    (window.innerWidth - panel.offsetWidth) / 2,
    window.innerHeight - footerHeight - panel.offsetHeight - 12);
}

// 拖移：Pointer Events 同時支援滑鼠與觸控；按鈕不觸發拖移。
let panelDrag = null;
$("proposalDragBar").addEventListener("pointerdown", (event) => {
  if (event.target.closest("button")) return;
  const panel = $("proposalPanel");
  const rect = panel.getBoundingClientRect();
  panelDrag = {
    pointerId: event.pointerId,
    offsetX: event.clientX - rect.left,
    offsetY: event.clientY - rect.top,
  };
  $("proposalDragBar").setPointerCapture(event.pointerId);
  event.preventDefault();
});
$("proposalDragBar").addEventListener("pointermove", (event) => {
  if (!panelDrag || event.pointerId !== panelDrag.pointerId) return;
  applyPanelPosition(
    event.clientX - panelDrag.offsetX,
    event.clientY - panelDrag.offsetY);
});
function endPanelDrag(event) {
  if (!panelDrag || event.pointerId !== panelDrag.pointerId) return;
  panelDrag = null;
  const rect = $("proposalPanel").getBoundingClientRect();
  localStorage.setItem(PANEL_POS_KEY,
    JSON.stringify({ x: rect.left, y: rect.top }));
}
$("proposalDragBar").addEventListener("pointerup", endPanelDrag);
$("proposalDragBar").addEventListener("pointercancel", endPanelDrag);

// 視窗尺寸改變（旋轉、縮放）時把面板拉回可見範圍。
window.addEventListener("resize", () => {
  const panel = $("proposalPanel");
  if (panel.hidden) return;
  const rect = panel.getBoundingClientRect();
  applyPanelPosition(rect.left, rect.top);
});

function setPanelCollapsed(collapsed) {
  $("proposalPanel").classList.toggle("collapsed", collapsed);
  const btn = $("panelCollapseBtn");
  btn.textContent = collapsed ? "展開" : "收合";
  btn.setAttribute("aria-expanded", String(!collapsed));
}
$("panelCollapseBtn").addEventListener("click", () => {
  setPanelCollapsed(!$("proposalPanel").classList.contains("collapsed"));
  // 展開後高度變大，若底部超出視窗就往上拉回。
  const rect = $("proposalPanel").getBoundingClientRect();
  applyPanelPosition(rect.left, rect.top);
});
$("backToProposalsBtn").addEventListener("click", () =>
  showPanelView("proposals"));

// 把文件區捲到某處變更的錨點（顏色標記只在原始碼模式，必要時切過去）。
function jumpToChange(changeId) {
  if ($("sourceView").hidden) setMode("source");
  const view = $("sourceView");
  const anchor = view.querySelector(
    `.mark-anchor[data-change-id="${CSS.escape(changeId)}"]`);
  if (!anchor) {
    setStatus("這處變更尚未定位（可能要先選擇候選位置）。", "error");
    return;
  }
  // 錨點放到文件區約三分之一高，上下文都看得到。
  const anchorRect = anchor.getBoundingClientRect();
  const viewRect = view.getBoundingClientRect();
  const top = anchorRect.top - viewRect.top + view.scrollTop;
  view.scrollTop = Math.max(0, top - view.clientHeight / 3);
  // 關閉自動換行時錨點可能在水平捲動範圍外，一併捲過去看得到標記。
  const left = anchorRect.left - viewRect.left + view.scrollLeft;
  if (left < view.scrollLeft || left > view.scrollLeft + view.clientWidth - 80)
    view.scrollLeft = Math.max(0, left - 40);
  anchor.classList.add("flash");
  setTimeout(() => anchor.classList.remove("flash"), 1500);
}

function renderChangeList() {
  const list = $("changeList");
  list.innerHTML = "";
  const typeLabel = { add: "新增", delete: "刪除", replace: "修改" };

  for (const change of state.changes) {
    const li = document.createElement("li");
    li.className = change.category === "typo" ? "typo" : change.type;
    const isAccepted = state.accepted.has(change.id);
    if (!isAccepted) li.classList.add("rejected");

    // contextMismatch：AI 附的上下文與原文對不上，已退回用目標原文定位，
    // 要提醒使用者確認位置（多處時仍由使用者選，程式不猜）。
    const statusNote = change.status === "not-found"
      ? "（定位失敗：找不到目標原文，無法套用）"
      : change.contextMismatch
        ? change.status === "multiple"
          ? "（AI 附的上下文與原文對不上，目標原文出現多次，請確認並選擇要改哪一處，或選「全部套用」）"
          : "（AI 附的上下文與原文對不上，已用目標原文定位，請確認位置）"
        : change.status === "multiple"
          ? "（目標原文出現多次，請選擇要改哪一處，或選「全部套用」）"
          : "";

    li.innerHTML = `
      <label>
        <input type="checkbox" ${isAccepted ? "checked" : ""}
               ${change.status === "not-found" ? "disabled" : ""}>
        <strong>${escapeHtml(change.title)}</strong>
      </label>
      <span class="tag">${typeLabel[change.type] || change.type}</span>
      ${change.isCollateral ? '<span class="tag">連帶影響</span>' : ""}
      ${change.category === "typo" ? '<span class="tag">錯字修正</span>' : ""}
      <span class="tag edited-tag" ${change.id in state.editedTexts ? "" : "hidden"}>已手動修改</span>
      <button type="button" class="jump-btn"
              ${change.status === "not-found" ? "disabled" : ""}>跳到變更處</button>
      <div class="reason">${escapeHtml(change.reason)}${statusNote}</div>
      <div class="snippet">${escapeHtml(snippet(change))}</div>`;

    // 新內容可直接在面板修改（add/replace）。刪除型沒有新內容可改，
    // 不提供編輯框（要改請取消勾選後重新下指令，後端也會拒絕）；
    // 定位失敗的提案無法套用，同樣停用編輯。
    // multiple 還沒選候選也可以先改文字，選好位置後一起寫回。
    if (change.type !== "delete") {
      const editLabel = document.createElement("label");
      editLabel.className = "edit-label";
      editLabel.textContent = "新內容（可直接修改）";
      const textarea = document.createElement("textarea");
      textarea.className = "edit-new-text";
      textarea.rows = Math.min(6,
        Math.max(2, effectiveNewText(change).split("\n").length));
      textarea.value = effectiveNewText(change);
      textarea.disabled = change.status === "not-found";
      textarea.setAttribute("aria-label", `修改提案「${change.title}」的新內容`);
      textarea.addEventListener("input", () => {
        // 與 AI 原提案相同就移除紀錄（改回原樣＝未修改）；
        // 不同才記入 editedTexts，預覽/寫回時送後端驗證。
        if (textarea.value === change.newText) {
          delete state.editedTexts[change.id];
        } else {
          state.editedTexts[change.id] = textarea.value;
        }
        li.querySelector(".edited-tag").hidden =
          !(change.id in state.editedTexts);
        invalidatePreview(); // 編輯使舊 diff 預覽失效，確認時內部重新預覽
        renderSource();
      });
      editLabel.appendChild(textarea);
      li.appendChild(editLabel);
    }

    // multiple：候選位置單選清單（P1-04 使用者選擇，伺服器不猜）。
    // 第一項是「全部 N 處都套用」（selection 約定值 -1，後端展開全部候選），
    // 同一文字多處全部要改時選它，不必逐處處理。
    if (change.status === "multiple") {
      const box = document.createElement("div");
      box.className = "candidates";
      const allLabel = document.createElement("label");
      allLabel.className = "candidate candidate-all";
      const allRadio = document.createElement("input");
      allRadio.type = "radio";
      allRadio.name = `candidate-${change.id}`;
      allRadio.checked = state.selections[change.id] === -1;
      allRadio.addEventListener("change", () => {
        state.selections[change.id] = -1;
        invalidatePreview();
        renderSource();
      });
      allLabel.appendChild(allRadio);
      allLabel.appendChild(document.createTextNode(
        ` 全部 ${change.candidates.length} 處都套用`));
      box.appendChild(allLabel);
      change.candidates.forEach((candidate) => {
        const label = document.createElement("label");
        label.className = "candidate";
        const radio = document.createElement("input");
        radio.type = "radio";
        radio.name = `candidate-${change.id}`;
        radio.checked = state.selections[change.id] === candidate.ordinal;
        radio.addEventListener("change", () => {
          state.selections[change.id] = candidate.ordinal;
          invalidatePreview();
          renderSource();
        });
        label.appendChild(radio);
        label.appendChild(document.createTextNode(
          ` 第 ${candidate.ordinal + 1} 處：${candidate.snippet}`));
        box.appendChild(label);
      });
      li.appendChild(box);
    }

    li.querySelector(".jump-btn").addEventListener("click", () =>
      jumpToChange(change.id));
    li.querySelector("input[type=checkbox]").addEventListener("change", (event) => {
      if (event.target.checked) state.accepted.add(change.id);
      else state.accepted.delete(change.id);
      li.classList.toggle("rejected", !event.target.checked);
      invalidatePreview();
      renderSource();
      updateSummary();
    });
    list.appendChild(li);
  }
  updateSummary();
}

// 摘要只顯示原文（新內容在下方編輯框，可直接修改，不重複顯示）。
function snippet(change) {
  if (change.type === "add") return `＋ 新增於「${change.targetText.trim()}」之後`;
  return `－ ${change.targetText}`;
}

function updateSummary() {
  $("proposalSummary").textContent =
    `（共 ${state.changes.length} 處，已接受 ${state.accepted.size} 處）`;
  updateApplyButton();
}

// 取得 diff 預覽與 previewHash。showView=true 切到 diff 畫面（手動預覽）；
// 一鍵確認時 showView=false，只拿綁定值不切畫面。成功回 true。
async function previewDiff(showView = true) {
  try {
    const data = await api("/api/preview", {
      method: "POST",
      body: JSON.stringify({
        proposalSetId: state.proposalSetId,
        acceptedIds: [...state.accepted],
        selections: state.selections,
        editedTexts: state.editedTexts,
      }),
    });
    const prefix = { add: "+ ", delete: "- ", context: "  " };
    $("diffView").innerHTML = data.diff
      .map((line) =>
        `<span class="line ${line.type}">${prefix[line.type]}${escapeHtml(line.text)}</span>`)
      .join("");
    if (showView) showPanelView("diff");
    state.previewHash = data.previewHash;
    updateApplyButton();
    if (showView) setStatus("預覽完成，確認 diff 無誤後可寫回。", "ok");
    return true;
  } catch (err) {
    state.previewHash = null;
    setStatus(err.message, "error");
    return false;
  }
}

// 一鍵確認寫回：還沒有有效預覽（未預覽、或勾選/編輯後失效）時，
// 內部先自動預覽取得 previewHash 再套用，一次完成；預覽失敗不寫入。
async function applyChanges() {
  if (state.accepted.size === 0) {
    setStatus("沒有接受任何變更，不寫入。", "error");
    return;
  }
  $("applyBtn").disabled = true;
  $("previewBtn").disabled = true;
  try {
    if (!state.previewHash) {
      const previewed = await previewDiff(false);
      if (!previewed) return; // 錯誤訊息已顯示，未寫入
    }
    const data = await api("/api/apply", {
      method: "POST",
      body: JSON.stringify({
        proposalSetId: state.proposalSetId,
        acceptedIds: [...state.accepted],
        selections: state.selections,
        editedTexts: state.editedTexts,
        previewHash: state.previewHash,
      }),
    });
    // 寫回成功才清空輸入框（指令已完成）；取消提案則保留文字。
    $("instruction").value = "";
    const rootId = state.fileRootId;
    const path = state.filePath;
    await loadFile(rootId, path);
    setStatus(
      `已寫回 ${data.appliedCount} 處變更，備份：${data.backupName}`, "ok");
  } catch (err) {
    setStatus(err.message, "error");
  } finally {
    $("previewBtn").disabled = false;
    updateApplyButton();
  }
}

// 取消提案：指令文字本來就保留在輸入框，不需還原；
// clearProposals 會恢復送出鈕，改幾個字就能重送。
function cancelProposals() {
  clearProposals();
  renderSource();
  setStatus("已取消提案，未寫入任何變更。指令保留在輸入框，可修改後重送。");
  $("instruction").focus();
}

// ---------- 事件綁定 ----------

$("sendBtn").addEventListener("click", sendInstruction);
$("previewBtn").addEventListener("click", () => previewDiff(true));
$("applyBtn").addEventListener("click", applyChanges);
$("cancelBtn").addEventListener("click", cancelProposals);
$("rejectTyposBtn").addEventListener("click", () => {
  for (const change of state.changes) {
    if (change.category === "typo") state.accepted.delete(change.id);
  }
  invalidatePreview();
  renderChangeList();
  renderSource();
});
$("multiConfirmBtn").addEventListener("click", () => {
  $("multiDialog").close();
  showProposalPanel();
});
$("multiCancelBtn").addEventListener("click", () => {
  $("multiDialog").close();
  cancelProposals();
});

// 模式切換合併成一顆按鈕：顯示目前模式，點擊切到另一模式。
$("modeToggleBtn").addEventListener("click", () =>
  setMode(state.mode === "render" ? "source" : "render"));

// 同步模式按鈕外觀：圖示＋文字顯示「目前模式」，
// aria-label 寫明點擊後切到哪個模式，避免把狀態誤認成動作（不顯示 tooltip）。
function updateModeButton() {
  const isRender = state.mode === "render";
  $("modeRenderIcon").toggleAttribute("hidden", !isRender);
  $("modeSourceIcon").toggleAttribute("hidden", isRender);
  $("modeToggleText").textContent = isRender ? "閱讀模式" : "原始碼模式";
  const label = isRender
    ? "目前是閱讀模式，點擊切換為原始碼模式"
    : "目前是原始碼模式，點擊切換為閱讀模式";
  $("modeToggleBtn").setAttribute("aria-label", label);
}
updateModeButton(); // 初始外觀與 state.mode 同步
$("reloadBtn").addEventListener("click", reloadCurrentFile);
// 依 state.mode 同步畫面（頁籤切換還原模式時直接套用，不跳確認）。
function applyModeUI() {
  $("docView").hidden = state.mode !== "render";
  $("sourceView").hidden = state.mode !== "source" || state.editing;
  $("sourceEditor").hidden = !state.editing;
  updateModeButton(); // 合併按鈕改顯示目前模式（active 底色常駐）
  applyWrapState(); // 勾選框改顯示這個模式記住的換行狀態
  updateFoldButtons(); // 全部摺疊/展開只在閱讀模式顯示
  const tab = activeTab();
  if (tab) {
    if (state.mode === "render") $("docView").scrollTop = tab.docScroll;
    else if (!state.editing) $("sourceView").scrollTop = tab.sourceScroll;
  }
}

function setMode(mode) {
  // 編輯中切換模式：有未儲存修改先確認捨棄；沒改過就直接離開編輯。
  if (state.editing && mode !== "source") {
    if (!confirmDiscardEdit("切換模式")) return;
    exitEditMode();
  }
  const tab = activeTab();
  if (tab) {
    tab.docScroll = $("docView").scrollTop;
    tab.sourceScroll = state.editing
      ? $("sourceEditor").scrollTop : $("sourceView").scrollTop;
    tab.mode = mode; // 模式是頁籤自己的狀態，切回來還原
  }
  state.mode = mode;
  applyModeUI();
  updateEditButton();
}

// ---------- 原始碼模式直接編輯 ----------
// 儲存走 /api/file/save，後端與 AI 寫回共用安全路徑（備份、外部修改
// 偵測、原子替換、編碼/換行保留）。前端只負責狀態與提醒，不信任前端：
// 路徑、雜湊、編碼、換行、長度後端都會再驗證。

function isEditDirty() {
  return state.editing && $("sourceEditor").value !== state.content;
}

// 有未儲存修改時跳確認；回傳 true 表示可以繼續（捨棄或本來就沒改）。
function confirmDiscardEdit(action) {
  if (!isEditDirty()) return true;
  return window.confirm(
    `文件有未儲存的修改，${action}將捨棄這些修改。確定要繼續嗎？`);
}

// 編輯鈕可用條件：原始碼模式、已開檔案、檔案可寫（混合換行等擋下）、
// 編碼已確認、沒有 AI 提案待確認。不可用原因存 dataset 供狀態訊息用。
function updateEditButton() {
  const btn = $("editBtn");
  btn.hidden = state.mode !== "source" || state.editing;
  $("saveEditBtn").hidden = !state.editing;
  $("cancelEditBtn").hidden = !state.editing;
  $("editDirty").hidden = !isEditDirty();
  let reason = "";
  if (!state.filePath) reason = "請先開啟檔案";
  else if (state.proposalSetId)
    reason = "AI 提案待確認，請先確認或取消提案再編輯";
  else if (state.newline === "mixed")
    reason = "檔案為混合換行，請先統一換行再編輯";
  else if (!state.encodingCertain && !state.encodingConfirmed)
    reason = "編碼不確定，請先在上方確認編碼再編輯";
  else if (!state.writable && state.encodingCertain)
    reason = state.writeBlockReason || "此檔案不可寫入";
  btn.disabled = reason !== "";
  btn.dataset.reason = reason; // 停用原因存 dataset 供狀態訊息用，不顯示 tooltip
  // 編輯中停用 AI 送出，避免提案定位與未儲存內容衝突。
  if (state.editing) $("sendBtn").disabled = true;
}

function enterEditMode() {
  if ($("editBtn").disabled) {
    setStatus($("editBtn").dataset.reason || "目前不可編輯", "error");
    return;
  }
  state.editing = true;
  const editor = $("sourceEditor");
  editor.value = state.content;
  $("sourceView").hidden = true;
  editor.hidden = false;
  // 閱讀位置盡量保留：編輯區捲到原始碼檢視原本的位置。
  editor.scrollTop = $("sourceView").scrollTop;
  updateEditButton();
  editor.focus();
}

function exitEditMode() {
  if (!state.editing) return;
  state.editing = false;
  $("sourceEditor").hidden = true;
  if (state.mode === "source") $("sourceView").hidden = false;
  if (!state.proposalSetId) $("sendBtn").disabled = false;
  updateEditButton();
}

async function saveEdit() {
  if (!state.editing) return;
  const editor = $("sourceEditor");
  const keepScroll = editor.scrollTop;
  $("saveEditBtn").disabled = true;
  $("cancelEditBtn").disabled = true;
  try {
    const data = await api("/api/file/save", {
      method: "POST",
      body: JSON.stringify({
        rootId: state.fileRootId,
        path: state.filePath,
        content: editor.value,
        expectedHash: state.fileHash,
        confirmedEncoding: state.encodingCertain
          ? null
          : $("encodingSelect").value,
      }),
    });
    // 儲存成功：先離開編輯（避免 loadFile 的未儲存確認），
    // 重新載入同步閱讀模式與原始碼檢視，位置盡量保留。
    exitEditMode();
    await loadFile(state.fileRootId, state.filePath);
    $("sourceView").scrollTop = keepScroll;
    setStatus(`已儲存，備份：${data.backupName}`, "ok");
  } catch (err) {
    // 儲存被拒（外部修改/編碼無法表示/混合換行等）：留在編輯模式，
    // 內容不遺失，使用者可修正或取消；原檔未被動過。
    setStatus(err.message, "error");
  } finally {
    $("saveEditBtn").disabled = false;
    $("cancelEditBtn").disabled = false;
    updateEditButton();
  }
}

$("editBtn").addEventListener("click", enterEditMode);
$("saveEditBtn").addEventListener("click", saveEdit);
$("cancelEditBtn").addEventListener("click", () => {
  // 取消不寫入，回到原始碼檢視；有改過先確認捨棄。
  if (!confirmDiscardEdit("取消編輯")) return;
  const keepScroll = $("sourceEditor").scrollTop;
  exitEditMode();
  $("sourceView").scrollTop = keepScroll;
  setStatus("已取消編輯，未寫入任何變更。");
});
$("sourceEditor").addEventListener("input", updateEditButton);
// Tab 鍵插入定位字元，不要跳出編輯區（寫程式/清單常用）。
$("sourceEditor").addEventListener("keydown", (event) => {
  if (event.key !== "Tab") return;
  event.preventDefault();
  const editor = event.target;
  editor.setRangeText("\t", editor.selectionStart, editor.selectionEnd, "end");
  updateEditButton();
});
// 編碼不確定時，使用者動過確認選單才算確認，之後才可編輯儲存。
// 確認後警告列消失（若同時有混合換行等其他問題，只剩那部分）。
$("encodingSelect").addEventListener("change", () => {
  state.encodingConfirmed = true;
  const tab = activeTab();
  if (tab) {
    tab.encodingConfirmed = true;
    tab.encodingChoice = $("encodingSelect").value;
    renderFileWarning(tab.file);
  }
  if (!state.fileWarning)
    setStatus(
      `編碼已確認為 ${$("encodingSelect").value}，可以下指令寫入。`, "ok");
  updateEditButton();
});
// 關閉/重新整理頁面時，未儲存修改也提醒。
window.addEventListener("beforeunload", (event) => {
  if (isEditDirty()) event.preventDefault();
});

// ---------- 修改密碼 ----------

$("changePasswordBtn").addEventListener("click", async () => {
  const status = $("passwordStatus");
  const currentPassword = $("currentPasswordInput").value;
  const newPassword = $("newPasswordInput").value;
  const newPassword2 = $("newPassword2Input").value;
  // 前端先擋明顯錯誤，後端仍會再驗證一次（不信任前端）。
  if (!currentPassword || !newPassword) {
    status.textContent = "請輸入目前密碼與新密碼。";
    status.className = "status error";
    return;
  }
  if (newPassword.length < 8) {
    status.textContent = "新密碼至少 8 個字元。";
    status.className = "status error";
    return;
  }
  if (newPassword !== newPassword2) {
    status.textContent = "兩次輸入的新密碼不一致。";
    status.className = "status error";
    return;
  }
  $("changePasswordBtn").disabled = true;
  try {
    await api("/api/auth/change-password", {
      method: "POST",
      body: JSON.stringify({ currentPassword, newPassword, newPassword2 }),
    });
    $("currentPasswordInput").value = "";
    $("newPasswordInput").value = "";
    $("newPassword2Input").value = "";
    status.textContent = "密碼已修改，其他裝置的登入已失效，這台裝置保持登入。";
    status.className = "status ok";
  } catch (err) {
    status.textContent = err.message;
    status.className = "status error";
  } finally {
    $("changePasswordBtn").disabled = false;
  }
});

loadLayoutState();
initAuth().catch((err) => setStatus(err.message, "error"));
