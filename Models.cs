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
/// 一處變更提案。階段二由 AI 回傳這種結構，階段一由後端寫死的示範資料產生。
/// 定位方式：TargetText（目標原文）＋ ContextBefore/ContextAfter（周邊上下文），
/// 不靠行號，避免文件被改過後位置跑掉。
/// </summary>
public sealed record ChangeProposal
{
    /// <summary>提案編號（同一組提案內唯一），前端接受/拒絕時用它指認。</summary>
    public required string Id { get; init; }

    /// <summary>變更類型："add"（新增）/ "delete"（刪除）/ "replace"（修改）。</summary>
    public required string Type { get; init; }

    /// <summary>分類："normal"（一般變更）/ "typo"（錯字標點修正，獨立標示、可一鍵全拒）。</summary>
    public string Category { get; init; } = "normal";

    /// <summary>true 表示這是「連帶影響」的變更（不是使用者直接指定的那一處）。</summary>
    public bool IsCollateral { get; init; }

    /// <summary>給人看的標題，例如「更新目前狀態」。</summary>
    public required string Title { get; init; }

    /// <summary>變更理由（階段二由 AI 說明為什麼要連帶改這裡）。</summary>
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

    /// <summary>新內容。delete 時為空字串；add 時為要插入的文字。</summary>
    public string NewText { get; init; } = "";
}

/// <summary>提案定位驗證結果：每一處提案在原文中找不找得到、找到幾處。</summary>
public sealed record LocatedChange
{
    public required ChangeProposal Change { get; init; }

    /// <summary>定位狀態："ok" / "not-found"（找不到）/ "multiple"（出現多次，無法確定）。</summary>
    public required string Status { get; init; }

    /// <summary>定位成功時，TargetText 在原文中的起始字元位置；失敗時為 -1。</summary>
    public int Index { get; init; } = -1;
}

/// <summary>讀檔結果：內容（已正規化為 LF 換行）＋寫回時要保留的格式資訊。</summary>
public sealed record TextFileContent
{
    public required string Name { get; init; }

    /// <summary>文件文字內容，換行一律正規化為 \n（寫回時再還原成原格式）。</summary>
    public required string Content { get; init; }

    /// <summary>偵測到的編碼名稱："utf-8" / "utf-8-bom" / "big5" / "utf-16le" / "utf-16be"。</summary>
    public required string EncodingName { get; init; }

    /// <summary>偵測到的換行格式："CRLF" 或 "LF"。</summary>
    public required string Newline { get; init; }

    /// <summary>原始位元組的 SHA-256（十六進位），寫回前比對用來偵測外部修改。</summary>
    public required string Hash { get; init; }
}

/// <summary>一組提案（同一次指令產生的所有變更），存在伺服器記憶體中。</summary>
public sealed record ProposalSet
{
    public required string Id { get; init; }
    public required string FileName { get; init; }

    /// <summary>產生提案當下檔案的雜湊，寫回時若檔案已被外部修改就拒絕。</summary>
    public required string BaseHash { get; init; }

    /// <summary>產生提案當下的原文快照（預覽 diff 以它為基準）。</summary>
    public required string OriginalContent { get; init; }

    public required IReadOnlyList<LocatedChange> Changes { get; init; }
}

/// <summary>diff 的一行。Type："context"（未改）/ "add"（新增行）/ "delete"（刪除行）。</summary>
public sealed record DiffLine(string Type, string Text);

// ---------- API 請求模型 ----------
// VB.NET 對照：相當於 Web API 的 DTO Class，屬性由 JSON 自動對應填入。

public sealed record DemoProposalRequest(string FileName);

public sealed record PreviewRequest(string ProposalSetId, string[] AcceptedIds);

public sealed record ApplyRequest(string ProposalSetId, string[] AcceptedIds);
