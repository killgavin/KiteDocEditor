// ============================================================
// Models.cs：資料模型定義（變更提案、檔案資訊、API 請求/回應）
// ------------------------------------------------------------
// VB.NET 對照：相當於一支放了好幾個 Public Class 的 .vb 檔。
// C# 差異重點：
//   1. record：不可變（immutable）的資料類別，VB.NET 沒有對應語法。
//      一行 record Foo(string Name); 就等於 VB 寫一個 Class 加唯讀屬性、
//      建構函式、Equals/GetHashCode 覆寫。這裡用 record 表達「純資料」。
//   2. 屬性寫法：public string Name { get; init; } 相當於 VB 的
//      Public ReadOnly Property Name As String（init = 只能在建立時賦值）。
//   3. string? 的問號：表示可以是 null。VB.NET 沒有這種標記。
// ============================================================

namespace KiteDocEditor;

/// <summary>
/// 一處變更提案。階段二由 AI 回傳這種結構，經嚴格驗證後才建立。
/// 定位方式：TargetText（目標原文）＋ ContextBefore/ContextAfter（周邊上下文），
/// 不靠行號，避免文件被改過後位置跑掉。
/// 注意：提案裡沒有、也不允許有檔案路徑欄位——改哪個檔案由使用者開啟的
/// 檔案決定，模型無權指定（P1-03）。
/// </summary>
public sealed record ChangeProposal
{
    /// <summary>提案編號（同一組提案內唯一），由伺服器指派，前端接受/拒絕時用它指認。</summary>
    public required string Id { get; init; }

    /// <summary>變更類型："add"（新增）/ "delete"（刪除）/ "replace"（修改）。白名單驗證。</summary>
    public required string Type { get; init; }

    /// <summary>分類："normal"（一般變更）/ "typo"（錯字標點修正，獨立標示、可一鍵全拒）。</summary>
    public string Category { get; init; } = "normal";

    /// <summary>true 表示這是「連帶影響」的變更（不是使用者直接指定的那一處）。</summary>
    public bool IsCollateral { get; init; }

    /// <summary>給人看的標題，例如「更新目前狀態」。</summary>
    public required string Title { get; init; }

    /// <summary>變更理由（AI 說明為什麼要連帶改這裡）。</summary>
    public string Reason { get; init; } = "";

    /// <summary>
    /// 目標原文。replace/delete：要被取代或刪除的原文；
    /// add：錨點原文，新內容插入在它後面。
    /// </summary>
    public required string TargetText { get; init; }

    /// <summary>目標原文前面的上下文（用來在重複段落中分辨是哪一處）。</summary>
    public string ContextBefore { get; init; } = "";

    /// <summary>目標原文後面的上下文。</summary>
    public string ContextAfter { get; init; } = "";

    /// <summary>新內容。delete 時必須為空字串；add/replace 時不可為空。</summary>
    public string NewText { get; init; } = "";
}

/// <summary>提案定位驗證結果：每一處提案在原文中找不找得到、找到幾處。</summary>
public sealed record LocatedChange
{
    public required ChangeProposal Change { get; init; }

    /// <summary>定位狀態："ok" / "not-found"（找不到）/ "multiple"（出現多次，需使用者選擇）。</summary>
    public required string Status { get; init; }

    /// <summary>定位成功（ok）時 TargetText 的起始字元位置；否則為 -1。</summary>
    public int Index { get; init; } = -1;

    /// <summary>
    /// multiple 時所有候選位置（起始字元位置），讓使用者選要改哪一處（P1-04）。
    /// 伺服器不自行猜測。
    /// </summary>
    public IReadOnlyList<int> Candidates { get; init; } = Array.Empty<int>();

    /// <summary>
    /// true 表示 AI 附的上下文與原文對不上，定位是退回只用目標原文找到的。
    /// 前端要提醒使用者確認位置（多處時仍由使用者選，不猜測）。
    /// </summary>
    public bool ContextMismatch { get; init; }
}

/// <summary>讀檔結果：內容（已正規化為 LF 換行）＋寫回時要保留的格式資訊。</summary>
public sealed record TextFileContent
{
    /// <summary>顯示用檔名（不含路徑）。</summary>
    public required string Name { get; init; }

    /// <summary>文件文字內容，換行一律正規化為 \n（寫回時再還原成原格式）。</summary>
    public required string Content { get; init; }

    /// <summary>偵測到的編碼名稱："utf-8" / "utf-8-bom" / "big5" / "utf-16le" / "utf-16be"。</summary>
    public required string EncodingName { get; init; }

    /// <summary>
    /// 編碼是否確定。false 表示 UTF-8 與 Big5 雙重有效、無法分辨（P1-05）：
    /// 可唯讀瀏覽，但寫入前必須由使用者人工確認編碼。
    /// </summary>
    public bool EncodingCertain { get; init; } = true;

    /// <summary>偵測到的換行格式："CRLF" / "LF" / "mixed"（混合，拒絕寫入）。</summary>
    public required string Newline { get; init; }

    /// <summary>原始位元組的 SHA-256（十六進位），寫回前比對用來偵測外部修改。</summary>
    public required string Hash { get; init; }

    /// <summary>是否可寫入（編碼確定、換行不混合、非二進位）。</summary>
    public bool Writable { get; init; } = true;

    /// <summary>不可寫入的原因（Writable 為 false 時顯示給使用者）。</summary>
    public string? WriteBlockReason { get; init; }
}

/// <summary>一組提案（同一次指令產生的所有變更），存在伺服器記憶體中。</summary>
public sealed record ProposalSet
{
    public required string Id { get; init; }

    /// <summary>目標檔案的根目錄編號與相對路徑（前端指認用，不含絕對路徑）。</summary>
    public required string RootId { get; init; }
    public required string RelativePath { get; init; }

    /// <summary>目標檔案完整路徑（僅伺服器內部使用，不回傳前端）。</summary>
    public required string FullPath { get; init; }

    /// <summary>產生提案當下檔案的雜湊，寫回時若檔案已被外部修改就拒絕。</summary>
    public required string BaseHash { get; init; }

    /// <summary>產生提案當下的原文快照（預覽 diff 以它為基準）。</summary>
    public required string OriginalContent { get; init; }

    /// <summary>使用者人工確認的編碼（編碼不確定時才需要），寫回時以它為準。</summary>
    public string? ConfirmedEncoding { get; init; }

    public required IReadOnlyList<LocatedChange> Changes { get; init; }
}

/// <summary>diff 的一行。Type："context"（未改）/ "add"（新增行）/ "delete"（刪除行）。</summary>
public sealed record DiffLine(string Type, string Text);

/// <summary>瀏覽目錄時的一筆項目（資料夾或文字檔）。</summary>
public sealed record BrowseEntry(string Name, string RelativePath, bool IsDirectory, long? Size);

/// <summary>最近開啟的一筆紀錄（存進本機設定）。</summary>
public sealed record RecentFile(string RootId, string RelativePath, string Name, DateTimeOffset OpenedAt);

// ---------- API 請求模型 ----------
// VB.NET 對照：相當於 Web API 的 DTO Class，屬性由 JSON 自動對應填入。

public sealed record PasswordRequest(string Password);

/// <summary>修改密碼請求：目前密碼＋新密碼（兩次，後端驗證一致）。</summary>
public sealed record ChangePasswordRequest(
    string CurrentPassword, string NewPassword, string NewPassword2);

public sealed record ProposalRequest(
    string RootId, string Path, string Instruction, string? ConfirmedEncoding);

/// <summary>
/// 預覽請求。Selections：multiple 提案的使用者選擇，
/// 鍵是提案 Id、值是候選序號（第幾個候選位置）；
/// 值 -1 是約定值「全部候選都套用」（見 ProposalService.SelectAllCandidates）。
/// EditedTexts：使用者在面板手動修改過的新內容，鍵是提案 Id、值是修改後文字。
/// 只允許改 newText 本身，目標位置、類型、分類仍以伺服器提案為準，
/// 且經 ProposalService.ValidateEditedTexts 驗證後才套用。
/// VB.NET 對照：Dictionary(Of String, Integer) / Dictionary(Of String, String)。
/// </summary>
public sealed record PreviewRequest(
    string ProposalSetId, string[] AcceptedIds,
    Dictionary<string, int>? Selections,
    Dictionary<string, string>? EditedTexts = null);

/// <summary>
/// 套用請求。PreviewHash 是預覽時伺服器以 HMAC 算出的綁定值（P1-04）：
/// 套用內容（含手動修改後文字）必須與預覽過的完全一致，否則拒絕。
/// 前端「一鍵確認」會先呼叫預覽取得 PreviewHash 再套用，不跳過綁定。
/// </summary>
public sealed record ApplyRequest(
    string ProposalSetId, string[] AcceptedIds,
    Dictionary<string, int>? Selections, string PreviewHash,
    Dictionary<string, string>? EditedTexts = null);

/// <summary>
/// 原始碼模式直接編輯的儲存請求。前端只用根目錄編號＋相對路徑指認檔案，
/// 後端仍走 PathGuard 解析；ExpectedHash 是開啟檔案當下的雜湊，
/// 儲存前比對用來偵測外部修改（與 AI 寫回同一條安全路徑）。
/// Content 換行由前端送 LF，後端正規化後再依原檔案換行風格還原。
/// </summary>
public sealed record SaveFileRequest(
    string RootId, string Path, string Content,
    string ExpectedHash, string? ConfirmedEncoding);

public sealed record ModelSettingRequest(string Model);

/// <summary>設定 API 金鑰（只寫入、不回傳；空字串表示清除）。</summary>
public sealed record ApiKeyRequest(string ApiKey);
