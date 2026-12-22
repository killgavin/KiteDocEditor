// ============================================================
// app.js：前端邏輯（原生 JavaScript，不用框架）
// ------------------------------------------------------------
// 流程：選檔載入 → 輸入指令送出 → 取得提案 →（兩處以上先跳提醒）
//       → 逐處接受/拒絕 → 預覽 diff → 確認寫回 → 重新載入。
// 階段一送出不接 AI，後端回傳寫死的示範提案。
// ============================================================

"use strict";

// 畫面狀態：目前檔案、目前提案組、每處提案的接受與否。
const state = {
  fileName: null,
  content: "",
  proposalSetId: null,
  changes: [],          // 後端回傳的提案清單（含定位狀態）
  accepted: new Set(),  // 已接受的提案 Id 集合
};

const $ = (id) => document.getElementById(id);

function setStatus(message, kind = "") {
  const el = $("status");
  el.textContent = message;
  el.className = "status " + kind;
}

// HTML 跳脫：把文字安全地放進 innerHTML，避免文件內容被當成標籤。
function escapeHtml(text) {
  return text
    .replaceAll("&", "&amp;")
    .replaceAll("<", "&lt;")
    .replaceAll(">", "&gt;")
    .replaceAll('"', "&quot;");
}

// 統一的 API 呼叫：失敗時把後端 error 訊息丟出來給呼叫端顯示。
async function api(path, options = {}) {
  const response = await fetch(path, {
    headers: { "Content-Type": "application/json" },
    ...options,
  });
  const data = await response.json().catch(() => ({}));
  if (!response.ok) {
    throw new Error(data.error || `請求失敗（HTTP ${response.status}）`);
  }
  return data;
}

// ---------- 載入檔案清單與文件 ----------

async function loadFileList() {
  const { files } = await api("/api/files");
  const select = $("fileSelect");
  select.innerHTML = "";
  for (const name of files) {
    const option = document.createElement("option");
    option.value = name;
    option.textContent = name;
    select.appendChild(option);
  }
  if (files.length > 0) {
    select.value = state.fileName && files.includes(state.fileName)
      ? state.fileName
      : files[0];
    await loadFile(select.value);
  } else {
    setStatus("sample/ 資料夾裡沒有文字檔。", "error");
  }
}

async function loadFile(name) {
  const file = await api(`/api/file?name=${encodeURIComponent(name)}`);
  state.fileName = file.name;
  state.content = file.content;
  clearProposals();
  $("docView").innerHTML = file.html;
  renderSource();
  $("fileMeta").textContent =
    `編碼：${file.encodingName}　換行：${file.newline}　唯讀顯示，寫入需經提案確認`;
  setStatus("");
}

// 原始碼模式：原文＋顏色標記（有提案時）。
// 標記方式：delete 紅色刪除線、replace 黃底顯示新文字、
//           add 在錨點後插入綠底新文字、typo 紫色虛線框。
function renderSource() {
  const view = $("sourceView");
  if (state.changes.length === 0) {
    view.textContent = state.content;
    return;
  }

  // 先找出每處提案在原文中的位置（前端用 targetText 搜尋，僅供顯示；
  // 真正的定位驗證在後端，寫回也以後端為準）。
  const marks = [];
  for (const change of state.changes) {
    if (change.status !== "ok") continue;
    const index = state.content.indexOf(change.targetText);
    if (index < 0) continue;
    marks.push({ change, index });
  }
  marks.sort((a, b) => a.index - b.index);

  let html = "";
  let cursor = 0;
  for (const { change, index } of marks) {
    if (index < cursor) continue; // 與前一處重疊就跳過顯示標記
    html += escapeHtml(state.content.slice(cursor, index));
    const rejected = !state.accepted.has(change.id);
    const cls = change.category === "typo" ? "typo" : change.type;
    if (change.type === "add") {
      html += escapeHtml(change.targetText);
      if (!rejected) html += `<mark class="add">${escapeHtml(change.newText)}</mark>`;
    } else if (change.type === "delete") {
      html += rejected
        ? escapeHtml(change.targetText)
        : `<mark class="delete">${escapeHtml(change.targetText)}</mark>`;
    } else {
      // replace：拒絕時顯示原文，接受時黃底顯示新文字。
      html += rejected
        ? escapeHtml(change.targetText)
        : `<mark class="${cls}">${escapeHtml(change.newText)}</mark>`;
    }
    cursor = index + change.targetText.length;
  }
  html += escapeHtml(state.content.slice(cursor));
  view.innerHTML = html;
}

// ---------- 提案流程 ----------

function clearProposals() {
  state.proposalSetId = null;
  state.changes = [];
  state.accepted.clear();
  $("proposalPanel").hidden = true;
  $("diffPanel").hidden = true;
}

async function sendInstruction() {
  if (!state.fileName) return;
  try {
    const data = await api("/api/proposals/demo", {
      method: "POST",
      body: JSON.stringify({ fileName: state.fileName }),
    });
    state.proposalSetId = data.proposalSetId;
    state.changes = data.changes;
    // 預設全部接受，使用者再逐處拒絕；定位失敗的不能接受。
    state.accepted = new Set(
      data.changes.filter((c) => c.status === "ok").map((c) => c.id));

    if (data.changeCount >= 2) {
      // 兩處以上：先跳提醒，列出指定變更與連帶影響，確認後才顯示提案面板。
      showMultiDialog(data);
    } else {
      showProposalPanel();
    }
    renderSource();
  } catch (err) {
    setStatus(err.message, "error");
  }
}

function showMultiDialog(data) {
  const ok = data.changes.filter((c) => c.status === "ok");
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
      li.textContent = `${c.title}${c.category === "typo" ? "（錯字修正）" : ""}`;
      ul.appendChild(li);
    }
  };
  fill("multiDesignated", ok.filter((c) => !c.isCollateral));
  fill("multiCollateral", ok.filter((c) => c.isCollateral));
  $("multiDialog").showModal();
}

function showProposalPanel() {
  $("proposalPanel").hidden = false;
  renderChangeList();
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

    const statusNote = change.status === "ok"
      ? ""
      : change.status === "not-found"
        ? "（定位失敗：找不到目標原文，無法套用）"
        : "（定位失敗：目標原文出現多次，無法確定）";

    li.innerHTML = `
      <label>
        <input type="checkbox" ${isAccepted ? "checked" : ""}
               ${change.status !== "ok" ? "disabled" : ""}>
        <strong>${escapeHtml(change.title)}</strong>
      </label>
      <span class="tag">${typeLabel[change.type] || change.type}</span>
      ${change.isCollateral ? '<span class="tag">連帶影響</span>' : ""}
      ${change.category === "typo" ? '<span class="tag">錯字修正</span>' : ""}
      <div class="reason">${escapeHtml(change.reason)}${statusNote}</div>
      <div class="snippet">${escapeHtml(snippet(change))}</div>`;

    li.querySelector("input").addEventListener("change", (event) => {
      if (event.target.checked) state.accepted.add(change.id);
      else state.accepted.delete(change.id);
      li.classList.toggle("rejected", !event.target.checked);
      renderSource();
      updateSummary();
    });
    list.appendChild(li);
  }
  updateSummary();
}

function snippet(change) {
  if (change.type === "add") return `＋ ${change.newText.trim()}`;
  if (change.type === "delete") return `－ ${change.targetText.trim()}`;
  return `－ ${change.targetText}\n＋ ${change.newText}`;
}

function updateSummary() {
  $("proposalSummary").textContent =
    `（共 ${state.changes.length} 處，已接受 ${state.accepted.size} 處）`;
}

async function previewDiff() {
  try {
    const data = await api("/api/preview", {
      method: "POST",
      body: JSON.stringify({
        proposalSetId: state.proposalSetId,
        acceptedIds: [...state.accepted],
      }),
    });
    const prefix = { add: "+ ", delete: "- ", context: "  " };
    $("diffView").innerHTML = data.diff
      .map((line) =>
        `<span class="line ${line.type}">${prefix[line.type]}${escapeHtml(line.text)}</span>`)
      .join("");
    $("diffPanel").hidden = false;
  } catch (err) {
    setStatus(err.message, "error");
  }
}

async function applyChanges() {
  if (state.accepted.size === 0) {
    setStatus("沒有接受任何變更，不寫入。", "error");
    return;
  }
  try {
    const data = await api("/api/apply", {
      method: "POST",
      body: JSON.stringify({
        proposalSetId: state.proposalSetId,
        acceptedIds: [...state.accepted],
      }),
    });
    // 先重新載入文件，再顯示成功訊息（loadFile 會清掉 status，順序反了訊息會消失）。
    await loadFile(state.fileName);
    setStatus(
      `已寫回 ${data.appliedCount} 處變更，備份：backups/${data.backupName}`, "ok");
  } catch (err) {
    // 包含外部修改被拒絕（409）的情況：提示後重新載入看最新內容。
    setStatus(err.message, "error");
  }
}

// ---------- 事件綁定 ----------

$("fileSelect").addEventListener("change", (e) => loadFile(e.target.value));
$("reloadBtn").addEventListener("click", () => loadFileList());
$("sendBtn").addEventListener("click", sendInstruction);
$("previewBtn").addEventListener("click", previewDiff);
$("applyBtn").addEventListener("click", applyChanges);
$("cancelBtn").addEventListener("click", () => {
  clearProposals();
  renderSource();
  setStatus("已取消提案，未寫入任何變更。");
});
$("rejectTyposBtn").addEventListener("click", () => {
  for (const change of state.changes) {
    if (change.category === "typo") state.accepted.delete(change.id);
  }
  renderChangeList();
  renderSource();
});
$("multiConfirmBtn").addEventListener("click", () => {
  $("multiDialog").close();
  showProposalPanel();
});
$("multiCancelBtn").addEventListener("click", () => {
  $("multiDialog").close();
  clearProposals();
  renderSource();
  setStatus("已取消提案，未寫入任何變更。");
});

$("modeRenderBtn").addEventListener("click", () => setMode("render"));
$("modeSourceBtn").addEventListener("click", () => setMode("source"));
function setMode(mode) {
  $("docView").hidden = mode !== "render";
  $("sourceView").hidden = mode !== "source";
  $("modeRenderBtn").classList.toggle("active", mode === "render");
  $("modeSourceBtn").classList.toggle("active", mode === "source");
}

loadFileList().catch((err) => setStatus(err.message, "error"));
