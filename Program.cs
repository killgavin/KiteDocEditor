// ============================================================
// Program.cs：程式進入點與 API 路由（ASP.NET Core Minimal API）
// ------------------------------------------------------------
// 階段二：存取密碼驗證、D/E 碟瀏覽、LLM share 提案、HTTPS。
// 安全預設：未設定憑證且未開啟 HTTP 例外時，只綁 localhost，
//           不默默對內網開放 HTTP（複審 P1-01）。
// VB.NET 對照：相當於主程式 Module 的 Sub Main ＋ 路由設定。
// C# 差異重點：
//   1. 頂層陳述式：不用寫 class Program 和 Main，由上往下直接執行。
//   2. Lambda：() => ... 相當於 VB 的 Function() ...。
//   3. async/await 與 VB 概念相同。
//   4. 中介軟體（middleware）app.Use(async (context, next) => ...)：
//      每個請求先經過這段檢查，通過才 next() 放行到路由。
//      VB WebForms 的 Global.asax Application_BeginRequest 概念類似。
// ============================================================

using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using KiteDocEditor;
using Markdig;

var builder = WebApplication.CreateBuilder(args);
var settings = SettingsStore.Current;

// ---------- 監聽位址與 HTTPS ----------
// 優先序：環境變數覆寫（開發/測試）> 憑證 HTTPS > HTTP 例外 > 只綁 localhost。
var envUrls = Environment.GetEnvironmentVariable("KITE_DOC_EDITOR_URLS");
string listenDescription;
if (!string.IsNullOrWhiteSpace(envUrls))
{
    builder.WebHost.UseUrls(envUrls);
    listenDescription = envUrls + "（環境變數覆寫）";
}
else if (!string.IsNullOrWhiteSpace(settings.CertPath))
{
    // Kestrel 直接掛憑證，不需 IIS 或反向代理（複審收斂方案）。
    builder.WebHost.ConfigureKestrel(kestrel =>
    {
        kestrel.ListenAnyIP(settings.HttpsPort, listen =>
        {
            listen.UseHttps(settings.CertPath, settings.CertPassword);
        });
    });
    listenDescription = $"https://0.0.0.0:{settings.HttpsPort}";
}
else if (settings.AllowHttpOnLan)
{
    builder.WebHost.UseUrls($"http://0.0.0.0:{settings.HttpPort}");
    listenDescription = $"http://0.0.0.0:{settings.HttpPort}（HTTP 例外模式：明文傳輸）";
    Console.WriteLine("警告：HTTP 例外模式，密碼與內容在內網為明文。請確認防火牆已限縮來源，見 README。");
}
else
{
    builder.WebHost.UseUrls($"http://localhost:{settings.HttpPort}");
    listenDescription = $"http://localhost:{settings.HttpPort}（只綁本機；設定憑證後才對內網開放）";
}

var app = builder.Build();

// ---------- 驗證與 CSRF 中介軟體 ----------
// 全部 /api/* 都要登入，只有 auth/status、auth/setup、auth/login 例外。
// 寫入類 POST 另外檢查 Origin/Referer 必須與 Host 相同（防 CSRF，P1-01）。
app.Use(async (context, next) =>
{
    var path = context.Request.Path.Value ?? "";
    if (path.StartsWith("/api/", StringComparison.Ordinal))
    {
        var isPublic = path is "/api/auth/status" or "/api/auth/setup" or "/api/auth/login";
        if (!isPublic)
        {
            var token = context.Request.Cookies[AuthService.CookieName];
            if (!AuthService.IsAuthenticated(token))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(
                    new { error = "尚未登入或登入已過期。" });
                return;
            }
        }

        if (HttpMethods.IsPost(context.Request.Method))
        {
            // 瀏覽器 fetch 同源 POST 會帶 Origin；跨站偽造請求的 Origin 會不同。
            var origin = context.Request.Headers.Origin.ToString();
            var referer = context.Request.Headers.Referer.ToString();
            var host = context.Request.Host.Value;
            bool OriginOk(string value) =>
                Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
                string.Equals(uri.Authority, host, StringComparison.OrdinalIgnoreCase);

            var ok = origin.Length > 0 ? OriginOk(origin)
                   : referer.Length > 0 ? OriginOk(referer)
                   : false; // 兩個都沒有：不是正常瀏覽器請求，拒絕
            if (!ok)
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(
                    new { error = "來源檢查失敗（CSRF 防護）。" });
                return;
            }
        }
    }
    await next();
});

app.UseDefaultFiles();
app.UseStaticFiles();

// Markdown 轉 HTML：DisableHtml 避免文件內原始 HTML 被執行。
var markdownPipeline = new MarkdownPipelineBuilder()
    .UseAdvancedExtensions()
    .DisableHtml()
    .Build();

// 提案組暫存（記憶體）。
var proposalSets = new ConcurrentDictionary<string, ProposalSet>();

// previewHash 的 HMAC 秘密：程序啟動時隨機產生，只存在記憶體（P1-04）。
var previewSecret = RandomNumberGenerator.GetBytes(32);

string ComputePreviewHash(ProposalSet set, string[] acceptedIds,
                          Dictionary<string, int>? selections,
                          Dictionary<string, string>? editedTexts)
{
    // 正規化輸入後算 HMAC：提案組、檔案基準雜湊、接受清單（排序）、
    // 候選選擇（排序，含 -1「全部套用」約定值）、手動修改後文字（排序，逐處取 SHA-256 避免分隔字元混淆）。
    // 修改後文字納入綁定：預覽後再改字、或套用時換內容，都會驗證失敗。
    var acceptedPart = string.Join(",", acceptedIds.OrderBy(x => x, StringComparer.Ordinal));
    var selectionPart = selections is null
        ? ""
        : string.Join(",", selections
            .OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => $"{kv.Key}={kv.Value}"));
    var editedPart = editedTexts is null
        ? ""
        : string.Join(",", editedTexts
            .OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv =>
            {
                var normalized = (kv.Value ?? "")
                    .Replace("\r\n", "\n").Replace("\r", "\n");
                var digest = Convert.ToHexString(
                    SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
                return $"{kv.Key}={normalized.Length}:{digest}";
            }));
    var payload = $"{set.Id}|{set.BaseHash}|{acceptedPart}|{selectionPart}|{editedPart}";
    using var hmac = new HMACSHA256(previewSecret);
    return Convert.ToHexString(
        hmac.ComputeHash(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
}

// ---------- API：登入狀態 / 首次設定 / 登入 / 登出 ----------
app.MapGet("/api/auth/status", (HttpContext ctx) => Results.Ok(new
{
    PasswordSet = AuthService.PasswordIsSet,
    Authenticated = AuthService.IsAuthenticated(ctx.Request.Cookies[AuthService.CookieName]),
}));

app.MapPost("/api/auth/setup", (PasswordRequest request, HttpContext ctx) =>
{
    var error = AuthService.SetupPassword(request.Password ?? "");
    if (error is not null) return Results.BadRequest(new { error });
    // 設定完成直接登入，省一步。
    var (result, token) = AuthService.TryLogin(request.Password!, SourceIp(ctx));
    if (result != "ok") return Results.Ok(new { ok = true });
    ctx.Response.Cookies.Append(AuthService.CookieName, token!,
        AuthService.CookieOptions(ctx.Request.IsHttps));
    return Results.Ok(new { ok = true });
});

app.MapPost("/api/auth/login", (PasswordRequest request, HttpContext ctx) =>
{
    var (result, token) = AuthService.TryLogin(request.Password ?? "", SourceIp(ctx));
    return result switch
    {
        "ok" => LoginOk(ctx, token!),
        "rate-limited" => Results.Json(
            new { error = "登入失敗次數過多，請 10 分鐘後再試。" }, statusCode: 429),
        "not-set" => Results.BadRequest(new { error = "尚未設定密碼，請先完成首次設定。" }),
        _ => Results.Json(new { error = "密碼不正確。" }, statusCode: 401),
    };

    static IResult LoginOk(HttpContext ctx, string token)
    {
        ctx.Response.Cookies.Append(AuthService.CookieName, token,
            AuthService.CookieOptions(ctx.Request.IsHttps));
        return Results.Ok(new { ok = true });
    }
});

// 修改密碼：不在公開清單裡，所以中介軟體已要求登入＋Origin/Referer 檢查。
// 成功後其他 session 失效，目前這個保留（見 AuthService.ChangePassword）。
app.MapPost("/api/auth/change-password",
    (ChangePasswordRequest request, HttpContext ctx) =>
{
    var error = AuthService.ChangePassword(
        request.CurrentPassword ?? "",
        request.NewPassword ?? "",
        request.NewPassword2 ?? "",
        ctx.Request.Cookies[AuthService.CookieName],
        SourceIp(ctx));
    return error is null
        ? Results.Ok(new { ok = true })
        : Results.BadRequest(new { error });
});

app.MapPost("/api/auth/logout", (HttpContext ctx) =>
{
    AuthService.Logout(ctx.Request.Cookies[AuthService.CookieName]);
    ctx.Response.Cookies.Delete(AuthService.CookieName);
    return Results.Ok(new { ok = true });
});

static string SourceIp(HttpContext ctx) =>
    ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";

// ---------- API：根目錄 / 瀏覽 / 最近開啟 ----------
app.MapGet("/api/roots", () => Results.Ok(new
{
    Roots = PathGuard.Roots.Select((_, i) => new
    {
        Id = i.ToString(),
        Name = PathGuard.RootDisplayName(i),
    }),
}));

app.MapGet("/api/browse", (string rootId, string? path) =>
{
    var (entries, error) = PathGuard.Browse(rootId, path ?? "");
    if (entries is null) return Results.BadRequest(new { error });
    return Results.Ok(new { Entries = entries });
});

app.MapGet("/api/recent", () => Results.Ok(new
{
    Recent = SettingsStore.Current.RecentFiles,
}));

// ---------- API：讀取檔案 ----------
app.MapGet("/api/file", (string rootId, string path) =>
{
    var (fullPath, error) = PathGuard.Resolve(rootId, path, requireFile: true);
    if (fullPath is null) return Results.BadRequest(new { error });

    var (file, readError) = TextFileService.Read(fullPath);
    if (file is null) return Results.BadRequest(new { error = readError });

    SettingsStore.TouchRecent(rootId, path, file.Name);

    return Results.Ok(new
    {
        file.Name,
        RootId = rootId,
        Path = path,
        file.Content,
        Html = Markdown.ToHtml(file.Content, markdownPipeline),
        file.EncodingName,
        file.EncodingCertain,
        file.Newline,
        file.Hash,
        file.Writable,
        file.WriteBlockReason,
    });
});

// ---------- API：原始碼模式直接編輯儲存 ----------
// 與 AI 寫回共用 TextFileService.WriteAsync 安全路徑：寫入前備份、
// 外部修改偵測（ExpectedHash 比對）、原子替換、編碼嚴格保留
// （Big5 表示不了的字元拒寫）、換行依原檔案風格還原、混合換行拒寫。
// 登入與 CSRF Origin 檢查由中介軟體統一處理（不在公開清單）。
app.MapPost("/api/file/save", async (SaveFileRequest request) =>
{
    if (request.Content is null)
        return Results.BadRequest(new { error = "缺少文件內容。" });
    // 內容長度上限：個人文件編輯綽綽有餘，也擋異常大請求。
    if (request.Content.Length > 2_000_000)
        return Results.BadRequest(new { error = "文件內容太長（上限 200 萬字），拒絕儲存。" });
    if (string.IsNullOrWhiteSpace(request.ExpectedHash))
        return Results.BadRequest(new { error = "缺少檔案版本資訊，請重新載入後再試。" });

    // 路徑仍走 PathGuard：根目錄範圍、副檔名白名單、reparse 逐層檢查，
    // 前端不可指定任意絕對路徑繞過。
    var (fullPath, error) = PathGuard.Resolve(request.RootId, request.Path, requireFile: true);
    if (fullPath is null) return Results.BadRequest(new { error });

    // textarea 送來的是 LF（或貼上的 CRLF/CR）：先正規化成 LF，
    // WriteAsync 會依原檔案換行風格還原，避免 CRLF 變成 CRCRLF。
    var normalized = request.Content.Replace("\r\n", "\n").Replace("\r", "\n");

    var (written, writeError, backupName, newHash) = await TextFileService.WriteAsync(
        fullPath, normalized, request.ExpectedHash.Trim(), request.ConfirmedEncoding);
    if (!written)
        return Results.Json(new { error = writeError }, statusCode: 409);

    return Results.Ok(new { ok = true, BackupName = backupName, NewHash = newHash });
});

// ---------- API：設定（模型、金鑰狀態；金鑰只寫不讀） ----------
app.MapGet("/api/settings", () => Results.Ok(new
{
    Model = SettingsStore.Current.LlmModel,
    BaseUrl = SettingsStore.LlmBaseUrl,
    HasApiKey = LlmService.HasApiKey,
}));

app.MapPost("/api/settings/model", (ModelSettingRequest request) =>
{
    if (string.IsNullOrWhiteSpace(request.Model) || request.Model.Length > 200)
        return Results.BadRequest(new { error = "模型名稱不合法。" });
    SettingsStore.Current.LlmModel = request.Model.Trim();
    SettingsStore.Save();
    return Results.Ok(new { ok = true, Model = SettingsStore.Current.LlmModel });
});

app.MapPost("/api/settings/apikey", (ApiKeyRequest request) =>
{
    // 只寫入本機設定，不回傳、不記錄。空字串清除。
    SettingsStore.Current.LlmApiKey =
        string.IsNullOrWhiteSpace(request.ApiKey) ? null : request.ApiKey.Trim();
    SettingsStore.Save();
    return Results.Ok(new { ok = true, HasApiKey = LlmService.HasApiKey });
});

app.MapGet("/api/models", async () =>
{
    var (models, error) = await LlmService.ListModelsAsync();
    if (models is null) return Results.BadRequest(new { error });
    return Results.Ok(new { Models = models, Current = SettingsStore.Current.LlmModel });
});

// ---------- API：產生提案（呼叫 LLM share） ----------
app.MapPost("/api/proposals", async (ProposalRequest request) =>
{
    if (string.IsNullOrWhiteSpace(request.Instruction))
        return Results.BadRequest(new { error = "請輸入修改指令。" });
    if (request.Instruction.Length > 4000)
        return Results.BadRequest(new { error = "指令太長（上限 4000 字）。" });

    var (fullPath, error) = PathGuard.Resolve(request.RootId, request.Path, requireFile: true);
    if (fullPath is null) return Results.BadRequest(new { error });

    var (file, readError) = TextFileService.Read(fullPath);
    if (file is null) return Results.BadRequest(new { error = readError });

    // 不可寫入的檔案（混合換行等）直接擋在提案前；編碼不確定需人工確認。
    if (file.Newline == "mixed")
        return Results.BadRequest(new { error = file.WriteBlockReason });
    if (!file.EncodingCertain && request.ConfirmedEncoding is not ("utf-8" or "big5"))
        return Results.BadRequest(new
        {
            error = "編碼不確定，請先確認此檔案編碼（UTF-8 或 Big5）再下指令。",
            NeedEncodingConfirm = true,
        });

    var (proposalJson, llmError) = await LlmService.CreateProposalsAsync(
        file.Name, file.Content, request.Instruction.Trim());
    if (proposalJson is null) return Results.BadRequest(new { error = llmError });

    var (changes, note, validationError) = ProposalService.ValidateModelJson(proposalJson);
    if (changes is null) return Results.BadRequest(new { error = validationError });

    // 完全相同的提案先合併成一筆（AI 為多處相同文字逐處開提案時），
    // 使用者選「全部套用」即可一次改完，不必逐筆選位置撞重疊檢查。
    var located = ProposalService.MergeDuplicates(changes)
        .Select(change => ProposalService.Locate(file.Content, change))
        .ToList();

    var set = new ProposalSet
    {
        Id = Guid.NewGuid().ToString("N"),
        RootId = request.RootId,
        RelativePath = request.Path,
        FullPath = fullPath,
        BaseHash = file.Hash,
        OriginalContent = file.Content,
        ConfirmedEncoding = file.EncodingCertain ? null : request.ConfirmedEncoding,
        Changes = located,
    };
    proposalSets[set.Id] = set;

    return Results.Ok(new
    {
        ProposalSetId = set.Id,
        Note = note,
        ChangeCount = located.Count(c => c.Status != "not-found"),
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
            // true＝AI 上下文對不上、退回目標原文定位，前端提醒使用者確認位置。
            c.ContextMismatch,
            // multiple 時候選位置與前後文片段，讓使用者選要改哪一處。
            Candidates = c.Candidates.Select((idx, ordinal) => new
            {
                Ordinal = ordinal,
                Snippet = CandidateSnippet(file.Content, idx, c.Change.TargetText.Length),
            }),
        }),
    });

    static string CandidateSnippet(string content, int index, int length)
    {
        var start = Math.Max(0, index - 30);
        var end = Math.Min(content.Length, index + length + 30);
        return (start > 0 ? "…" : "") +
               content[start..end].Replace("\n", "⏎") +
               (end < content.Length ? "…" : "");
    }
});

// ---------- API：預覽（回 diff＋previewHash，不寫檔） ----------
app.MapPost("/api/preview", (PreviewRequest request) =>
{
    if (!proposalSets.TryGetValue(request.ProposalSetId, out var set))
        return Results.NotFound(new { error = "提案組不存在或已過期，請重新產生提案。" });

    var accepted = set.Changes
        .Where(c => request.AcceptedIds.Contains(c.Change.Id))
        .ToList();
    // 手動修改後文字先驗證（只能改已接受 add/replace 的 newText），再定位套用。
    var (effective, editError) =
        ProposalService.ValidateEditedTexts(accepted, request.EditedTexts);
    if (effective is null) return Results.BadRequest(new { error = editError });

    var (resolved, resolveError) =
        ProposalService.ResolveSelections(effective, request.Selections);
    if (resolved is null) return Results.BadRequest(new { error = resolveError });

    var (ok, error, newContent) = ProposalService.Apply(set.OriginalContent, resolved);
    if (!ok) return Results.BadRequest(new { error });

    return Results.Ok(new
    {
        Diff = DiffService.Diff(set.OriginalContent, newContent!),
        PreviewHtml = Markdown.ToHtml(newContent!, markdownPipeline),
        PreviewHash = ComputePreviewHash(
            set, request.AcceptedIds, request.Selections, request.EditedTexts),
    });
});

// ---------- API：套用並寫回（驗 previewHash＋備份＋外部修改偵測） ----------
app.MapPost("/api/apply", async (ApplyRequest request) =>
{
    if (!proposalSets.TryGetValue(request.ProposalSetId, out var set))
        return Results.NotFound(new { error = "提案組不存在或已過期，請重新產生提案。" });

    // P1-04：套用內容必須與預覽過的完全一致（HMAC 綁定，含手動修改後文字）。
    // 前端一鍵確認會先呼叫 /api/preview 取得綁定值，不跳過這道檢查。
    var expected = ComputePreviewHash(
        set, request.AcceptedIds, request.Selections, request.EditedTexts);
    if (!CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(expected),
            Encoding.UTF8.GetBytes(request.PreviewHash ?? "")))
    {
        return Results.BadRequest(new
        {
            error = "預覽綁定驗證失敗：請先預覽 diff，確認後再寫回（勾選變更後需重新預覽）。",
        });
    }

    var accepted = set.Changes
        .Where(c => request.AcceptedIds.Contains(c.Change.Id))
        .ToList();
    if (accepted.Count == 0)
        return Results.BadRequest(new { error = "沒有接受任何變更，不寫入。" });

    // 手動修改後文字再驗證一次（不信任前端），才定位套用。
    var (effective, editError) =
        ProposalService.ValidateEditedTexts(accepted, request.EditedTexts);
    if (effective is null) return Results.BadRequest(new { error = editError });

    var (resolved, resolveError) =
        ProposalService.ResolveSelections(effective, request.Selections);
    if (resolved is null) return Results.BadRequest(new { error = resolveError });

    var (ok, error, newContent) = ProposalService.Apply(set.OriginalContent, resolved);
    if (!ok) return Results.BadRequest(new { error });

    var (written, writeError, backupName, newHash) = await TextFileService.WriteAsync(
        set.FullPath, newContent!, set.BaseHash, set.ConfirmedEncoding);
    if (!written)
        return Results.Json(new { error = writeError }, statusCode: 409);

    proposalSets.TryRemove(set.Id, out _);
    return Results.Ok(new
    {
        // 以實際套用位置數計（選「全部套用」的一筆提案可能涵蓋多處）。
        AppliedCount = resolved.Count,
        BackupName = backupName,
        NewHash = newHash,
    });
});

Console.WriteLine($"KiteDocEditor 階段二啟動：{listenDescription}");
Console.WriteLine(AuthService.PasswordIsSet
    ? "存取密碼已設定。"
    : "尚未設定存取密碼：第一次開啟網頁會引導設定。");
Console.WriteLine(LlmService.HasApiKey
    ? $"LLM share 金鑰已設定，模型：{SettingsStore.Current.LlmModel}"
    : "尚未設定 LLM share 金鑰：請在網頁設定區填入，或設定環境變數 LLM_SHARE_API_KEY。");
app.Run();
