// ============================================================
// LlmService.cs：LLM share（OpenAI 相容 API）呼叫
// ------------------------------------------------------------
// 端點：GET /models（模型清單）、POST /chat/completions（產生提案）。
// 金鑰由 Gavin 自行填入（環境變數 LLM_SHARE_API_KEY 優先，其次本機設定），
// 程式不內建、不記錄、不回傳金鑰值；沒金鑰時明確提示。
// 系統提示詞落實編輯規則（規劃書 §2.2）：保留原文、錯字標點最小修正
// 獨立標示、明說「請幫我修飾」才最小修飾、連帶影響要標記。
// 模型回傳視為不可信，解析後交 ProposalService 嚴格驗證。
// VB.NET 對照：HttpClient 在 VB 用法相同；async/await 概念相同。
// ============================================================

using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace KiteDocEditor;

public static class LlmService
{
    // 共用一個 HttpClient（每次請求新建會耗盡連接埠，這是 .NET 常見陷阱）。
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(180),
    };

    // 送給模型的文件長度上限（字元）。LLM share 輸入預算約 272k tokens，
    // 中文一字約一 token 上下，留餘裕給提示詞與輸出。
    public const int MaxDocumentChars = 200_000;

    /// <summary>是否已設定金鑰（不回傳金鑰本身）。</summary>
    public static bool HasApiKey => SettingsStore.LlmApiKey is not null;

    /// <summary>取得模型清單。回傳 (模型 Id 清單, 錯誤訊息)。</summary>
    public static async Task<(IReadOnlyList<string>? Models, string? Error)> ListModelsAsync()
    {
        var (json, error) = await SendAsync(HttpMethod.Get, "/models", null);
        if (error is not null) return (null, error);

        try
        {
            using var doc = JsonDocument.Parse(json!);
            var models = new List<string>();
            if (doc.RootElement.TryGetProperty("data", out var data) &&
                data.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in data.EnumerateArray())
                {
                    if (item.TryGetProperty("id", out var id) &&
                        id.ValueKind == JsonValueKind.String)
                        models.Add(id.GetString()!);
                }
            }
            models.Sort(StringComparer.Ordinal);
            return (models, null);
        }
        catch (JsonException)
        {
            return (null, "LLM share 回傳的模型清單格式無法解析。");
        }
    }

    /// <summary>
    /// 請模型依指令產生變更提案（回傳模型輸出的 JSON 字串，未驗證）。
    /// 驗證由 ProposalService.ValidateModelJson 負責。
    /// </summary>
    public static async Task<(string? ProposalJson, string? Error)> CreateProposalsAsync(
        string fileName, string documentContent, string instruction)
    {
        if (documentContent.Length > MaxDocumentChars)
            return (null, $"文件太長（{documentContent.Length} 字），超過送 AI 的上限 {MaxDocumentChars} 字。");

        var payload = new
        {
            model = SettingsStore.Current.LlmModel,
            temperature = 0.2,
            messages = new[]
            {
                new { role = "system", content = SystemPrompt },
                new
                {
                    role = "user",
                    content =
                        $"檔案名稱：{fileName}\n\n使用者指令：{instruction}\n\n" +
                        $"文件內容如下（---BEGIN DOCUMENT--- 與 ---END DOCUMENT--- 之間）：\n" +
                        $"---BEGIN DOCUMENT---\n{documentContent}\n---END DOCUMENT---",
                },
            },
        };

        var (json, error) = await SendAsync(
            HttpMethod.Post, "/chat/completions",
            JsonSerializer.Serialize(payload));
        if (error is not null) return (null, error);

        // OpenAI 相容格式：choices[0].message.content 是模型輸出文字。
        try
        {
            using var doc = JsonDocument.Parse(json!);
            var content = doc.RootElement
                .GetProperty("choices")[0]
                .GetProperty("message")
                .GetProperty("content")
                .GetString();
            if (string.IsNullOrWhiteSpace(content))
                return (null, "AI 回傳內容為空。");
            return (ExtractJson(content), null);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException
                                       or IndexOutOfRangeException or InvalidOperationException)
        {
            return (null, "AI 回傳格式無法解析（非預期的 chat completions 結構）。");
        }
    }

    /// <summary>
    /// 從模型輸出中取出 JSON 物件（容忍前後夾帶說明文字或 ```json 圍欄）。
    /// 取出後仍須通過嚴格驗證，這裡只是找邊界。
    /// </summary>
    private static string ExtractJson(string content)
    {
        var start = content.IndexOf('{');
        var end = content.LastIndexOf('}');
        return start >= 0 && end > start
            ? content[start..(end + 1)]   // C# 範圍運算子，相當於 VB 的 Substring(start, length)
            : content;
    }

    /// <summary>送出 HTTP 請求並回傳回應字串；錯誤訊息不含金鑰。</summary>
    private static async Task<(string? Body, string? Error)> SendAsync(
        HttpMethod method, string path, string? jsonBody)
    {
        var apiKey = SettingsStore.LlmApiKey;
        if (apiKey is null)
            return (null, "尚未設定 LLM share 金鑰。請在設定區填入金鑰，或設定環境變數 LLM_SHARE_API_KEY 後重啟。");

        // 本機測試模式（Base URL 明確設為 mock:// 才啟用，見 MockLlm.cs）。
        if (MockLlm.IsEnabled)
            return MockLlm.Handle(method, path, jsonBody);

        using var request = new HttpRequestMessage(method, SettingsStore.LlmBaseUrl + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        if (jsonBody is not null)
            request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");

        try
        {
            using var response = await Http.SendAsync(request);
            var body = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
            {
                // 只回報狀態碼與簡短訊息，不把整個回應（可能含敏感資訊）丟給前端。
                return (null, $"LLM share 回應錯誤（HTTP {(int)response.StatusCode}）。" +
                              (response.StatusCode == System.Net.HttpStatusCode.Unauthorized
                                  ? "金鑰可能不正確或已失效。"
                                  : "請稍後再試，或檢查模型名稱。"));
            }
            return (body, null);
        }
        catch (TaskCanceledException)
        {
            return (null, "LLM share 請求逾時，請稍後再試。");
        }
        catch (HttpRequestException ex)
        {
            return (null, $"無法連線 LLM share：{ex.Message}");
        }
    }

    // 系統提示詞：編輯規則＋輸出格式。改規則改這裡。
    private const string SystemPrompt = """
        你是文件修改助理。使用者會給你一份文件與修改指令，你只能提出「變更提案」，
        不能直接改檔；使用者會逐處檢視你的提案後決定是否套用。

        編輯規則（務必遵守）：
        1. 寫入內容盡可能保留使用者原文與原意，不要改寫使用者沒要求改的文字。
           使用者在指令中給出的文字必須逐字寫入，包含句尾標點符號，
           不可省略、增減或改寫任何一個字元。
        2. 明顯錯字與標點符號問題可以做最小幅度修正，但必須獨立成一處提案、
           category 設為 "typo"，不要混在一般變更裡。
        3. 只有使用者指令明確說「請幫我修飾」時，才可以修飾文字，且只能最小幅度，
           並參考修改位置前後文與整篇文件的用字脈絡；沒說就不要修飾。
        4. 使用者通常只指定某一段的修改；若你的修改會連帶影響其他地方
           （例如狀態改了、後文的舊敘述變得矛盾），把連帶修改獨立成提案、
           isCollateral 設為 true，並在 reason 說明為什麼需要連帶改。
           使用者直接指定的變更 isCollateral 設為 false。
        5. 不要為了湊數提出無關變更；沒有需要改的就回傳空的 changes 並在 note 說明。

        定位方式：每處提案用 targetText（目標原文，必須與文件逐字相同）定位，
        並附 contextBefore / contextAfter（目標前後各一小段原文）幫助分辨重複段落。
        contextBefore / contextAfter 必須逐字複製文件原文，包含空白與換行，
        不可改寫、縮寫或自行編造；不確定原文長什麼樣就留空字串，不要猜。
        - replace：targetText 是要被取代的原文，newText 是新內容。
        - delete：targetText 是要刪除的原文（含必要的換行），newText 必須為空字串。
        - add：targetText 是錨點原文，新內容插入在錨點之後，newText 以換行開頭銜接。
        targetText 盡量短而唯一；不要把整段文件塞進 targetText。
        同一文字在文件多處出現、且每一處都要改時，只開一筆提案即可，
        不要為每一處各開一筆相同提案——使用者檢視時可選擇「全部套用」一次改完。

        輸出格式：只輸出一個 JSON 物件，不要加說明文字或 markdown 圍欄：
        {
          "changes": [
            {
              "type": "add" | "delete" | "replace",
              "category": "normal" | "typo",
              "isCollateral": true | false,
              "title": "簡短標題",
              "reason": "變更理由",
              "targetText": "目標原文",
              "contextBefore": "目標前文",
              "contextAfter": "目標後文",
              "newText": "新內容"
            }
          ],
          "note": "可選的整體說明"
        }
        不要輸出以上以外的欄位，不要指定檔案路徑。
        """;
}
