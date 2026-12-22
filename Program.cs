// ============================================================
// Program.cs：程式進入點與 API 路由（ASP.NET Core Minimal API）
// ------------------------------------------------------------
// Minimal API 是 ASP.NET Core 的輕量寫法：不用 Controller 類別，
// 直接用 app.MapGet / app.MapPost 註冊路由，適合這種個人小工具。
// VB.NET 對照：相當於主程式 Module 的 Sub Main ＋ 路由設定；
//              ASP.NET Core 不支援 VB.NET 網站專案，所以這支必須用 C#。
// C# 差異重點：
//   1. 頂層陳述式（top-level statements）：不用寫 class Program 和 Main，
//      檔案由上往下直接執行。VB 沒有對應寫法。
//   2. Lambda：() => ... 相當於 VB 的 Function() ... 或 Sub() ...。
//      例如 app.MapGet("/api/files", () => ...) 就是把一個匿名函式註冊成路由處理器。
//   3. async/await：與 VB 的 Async/Await 概念相同，關鍵字大小寫不同而已。
// ============================================================

using System.Collections.Concurrent;
using KiteDocEditor;
using Markdig;

// 建立 Web 應用程式建構器（讀取設定、準備相依注入容器）。
var builder = WebApplication.CreateBuilder(args);

// 監聽位址：階段一只綁 localhost（本機測試）。
// 階段二在 RD-04 上改為內網位址，讓手機經 VPN 連入；
// 可用環境變數 KITE_DOC_EDITOR_URLS 覆寫，不必改程式。
var urls = Environment.GetEnvironmentVariable("KITE_DOC_EDITOR_URLS")
           ?? "http://localhost:5080";
builder.WebHost.UseUrls(urls);

var app = builder.Build();

// 提供 wwwroot/ 內的靜態檔案（index.html、app.js、style.css）。
// UseDefaultFiles 讓「/」自動對應到 index.html。
app.UseDefaultFiles();
app.UseStaticFiles();

// Markdown 轉 HTML 的管線。DisableHtml：文件內的原始 HTML 不直接輸出，
// 避免文件內容夾帶 script 在瀏覽器執行（文件是自己的，但習慣先養好）。
var markdownPipeline = new MarkdownPipelineBuilder()
    .UseAdvancedExtensions()   // 表格、任務清單等常用擴充
    .DisableHtml()
    .Build();

// 提案組暫存（記憶體）：產生提案後存這裡，前端用 ProposalSetId 指認。
// ConcurrentDictionary 是執行緒安全的 Dictionary，VB 也有同一個類別可用。
var proposalSets = new ConcurrentDictionary<string, ProposalSet>();

// ---------- API：檔案清單 ----------
app.MapGet("/api/files", () =>
{
    return Results.Ok(new { files = TextFileService.ListFiles() });
});

// ---------- API：讀取單一檔案（原文＋渲染後 HTML＋格式資訊） ----------
app.MapGet("/api/file", (string name) =>
{
    var file = TextFileService.Read(name);
    if (file is null)
        return Results.NotFound(new { error = "檔案不存在或檔名不合法。" });

    return Results.Ok(new
    {
        file.Name,
        file.Content,
        Html = Markdown.ToHtml(file.Content, markdownPipeline),
        file.EncodingName,
        file.Newline,
        file.Hash,
    });
});

// ---------- API：取得示範提案（階段一模擬 AI 回傳） ----------
// 階段二：這支改為把文件與使用者指令送到 LLM share，解析回傳的結構化提案。
app.MapPost("/api/proposals/demo", (DemoProposalRequest request) =>
{
    var file = TextFileService.Read(request.FileName);
    if (file is null)
        return Results.NotFound(new { error = "檔案不存在或檔名不合法。" });

    // 每一處提案都先定位驗證；找不到或出現多次的標記狀態，不直接報錯整組，
    // 讓前端能顯示哪一處有問題、其餘仍可處理。
    var located = ProposalService.CreateDemoProposals()
        .Select(change => ProposalService.Locate(file.Content, change))
        .ToList();

    var set = new ProposalSet
    {
        Id = Guid.NewGuid().ToString("N"),
        FileName = file.Name,
        BaseHash = file.Hash,
        OriginalContent = file.Content,
        Changes = located,
    };
    proposalSets[set.Id] = set;

    return Results.Ok(new
    {
        ProposalSetId = set.Id,
        // 前端據此決定是否跳「兩處以上」提醒。
        ChangeCount = located.Count(c => c.Status == "ok"),
        Changes = located.Select(c => new
        {
            c.Change.Id,
            c.Change.Type,
            c.Change.Category,
            c.Change.IsCollateral,
            c.Change.Title,
            c.Change.Reason,
            c.Change.TargetText,
            c.Change.NewText,
            c.Status,
        }),
    });
});

// ---------- API：預覽（套用已接受變更後的 diff，不寫檔） ----------
app.MapPost("/api/preview", (PreviewRequest request) =>
{
    if (!proposalSets.TryGetValue(request.ProposalSetId, out var set))
        return Results.NotFound(new { error = "提案組不存在或已過期，請重新產生提案。" });

    var accepted = set.Changes
        .Where(c => request.AcceptedIds.Contains(c.Change.Id))
        .ToList();

    var (ok, error, newContent) = ProposalService.Apply(set.OriginalContent, accepted);
    if (!ok)
        return Results.BadRequest(new { error });

    return Results.Ok(new
    {
        Diff = DiffService.Diff(set.OriginalContent, newContent!),
        PreviewHtml = Markdown.ToHtml(newContent!, markdownPipeline),
    });
});

// ---------- API：套用並寫回（備份＋外部修改偵測＋保留編碼換行） ----------
app.MapPost("/api/apply", (ApplyRequest request) =>
{
    if (!proposalSets.TryGetValue(request.ProposalSetId, out var set))
        return Results.NotFound(new { error = "提案組不存在或已過期，請重新產生提案。" });

    var accepted = set.Changes
        .Where(c => request.AcceptedIds.Contains(c.Change.Id))
        .ToList();
    if (accepted.Count == 0)
        return Results.BadRequest(new { error = "沒有接受任何變更，不寫入。" });

    var (ok, error, newContent) = ProposalService.Apply(set.OriginalContent, accepted);
    if (!ok)
        return Results.BadRequest(new { error });

    // Write 內部會比對 BaseHash：檔案若已被外部修改，回傳失敗不覆寫。
    var (written, writeError, backupName, newHash) =
        TextFileService.Write(set.FileName, newContent!, set.BaseHash);
    if (!written)
    {
        // 409 Conflict：語意是「檔案狀態已變」，前端提示重新載入。
        return Results.Json(new { error = writeError }, statusCode: 409);
    }

    // 寫入成功後這組提案就失效了（原文基準已變），移除避免重複套用。
    proposalSets.TryRemove(set.Id, out _);

    return Results.Ok(new
    {
        AppliedCount = accepted.Count,
        BackupName = backupName,
        NewHash = newHash,
    });
});

// 啟動伺服器並等待請求（相當於 VB 的 Application.Run 訊息迴圈，
// 程式會停在這裡直到 Ctrl+C）。
Console.WriteLine($"KiteDocEditor 階段一 PoC 啟動：{urls}");
app.Run();
