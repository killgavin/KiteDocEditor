// ============================================================
// MockLlm.cs：本機測試用的假 LLM（僅供開發驗證）
// ------------------------------------------------------------
// 啟用方式：把 LLM Base URL 明確設為 mock://local
// （環境變數 LLM_SHARE_BASE_URL=mock://local）。
// 正式環境預設是 https://llm-share.duotify.com/v1，不會走到這裡。
// 用途：在沒有真實金鑰、或測試環境無法對外連線時，
//       驗證「提案→驗證→預覽→寫回」完整流程。
// 回傳內容依指令關鍵字切換，涵蓋正常提案與各種拒絕案例。
// 注意：這是測試替身，不是 AI；不要在正式環境啟用。
// ============================================================

using System.Text.Json;

namespace KiteDocEditor;

public static class MockLlm
{
    public static bool IsEnabled =>
        SettingsStore.LlmBaseUrl.StartsWith("mock://", StringComparison.OrdinalIgnoreCase);

    /// <summary>模擬 LLM API 回應。回傳 (回應 JSON, 錯誤訊息)。</summary>
    public static (string? Body, string? Error) Handle(
        HttpMethod method, string path, string? jsonBody)
    {
        if (method == HttpMethod.Get && path == "/models")
        {
            return (JsonSerializer.Serialize(new
            {
                data = new[]
                {
                    new { id = "deepseek-v4.1-flash" },
                    new { id = "mock-model-2" },
                },
            }), null);
        }

        if (method == HttpMethod.Post && path == "/chat/completions")
        {
            var instruction = ExtractInstruction(jsonBody);
            if (instruction.Contains("伺服器錯誤"))
                return (null, "LLM share 回應錯誤（HTTP 500）。請稍後再試，或檢查模型名稱。");

            var proposalJson = ProposalsFor(instruction);
            return (JsonSerializer.Serialize(new
            {
                choices = new[]
                {
                    new { message = new { role = "assistant", content = proposalJson } },
                },
            }), null);
        }

        return (null, $"Mock LLM 不支援的請求：{method} {path}");
    }

    private static string ExtractInstruction(string? jsonBody)
    {
        if (jsonBody is null) return "";
        try
        {
            using var doc = JsonDocument.Parse(jsonBody);
            var content = doc.RootElement.GetProperty("messages")[1]
                .GetProperty("content").GetString() ?? "";
            // 只取指令那一段，避免文件內容裡的關鍵字誤觸發測試案例。
            var start = content.IndexOf("使用者指令：", StringComparison.Ordinal);
            var end = content.IndexOf("\n\n文件內容", StringComparison.Ordinal);
            return start >= 0 && end > start
                ? content[(start + "使用者指令：".Length)..end]
                : content;
        }
        catch
        {
            return "";
        }
    }

    /// <summary>依指令關鍵字回傳不同提案（正常與拒絕案例）。</summary>
    private static string ProposalsFor(string instruction)
    {
        if (instruction.Contains("未知類型"))
            return """{"changes":[{"type":"hack","title":"x","targetText":"目前狀態","newText":"y"}]}""";
        if (instruction.Contains("超長"))
            return JsonSerializer.Serialize(new
            {
                changes = new[]
                {
                    new
                    {
                        type = "replace", title = "x", targetText = "目前狀態",
                        newText = new string('字', 21_000),
                    },
                },
            });
        if (instruction.Contains("路徑欄位"))
            return """{"changes":[{"type":"replace","title":"x","targetText":"目前狀態","newText":"y","path":"C:\\evil.md"}]}""";
        if (instruction.Contains("重複"))
            return """
                {"changes":[{"type":"replace","title":"改重複段落","reason":"測試候選選擇",
                "targetText":"這是重複段落範例，用來驗證定位邏輯。","newText":"這是已修改的段落。"}]}
                """;
        if (instruction.Contains("emoji"))
            return """
                {"changes":[{"type":"replace","title":"加 emoji","reason":"測試 Big5 無法表示字元",
                "targetText":"測試文件","newText":"測試文件 🎉"}]}
                """;
        if (instruction.Contains("同名"))
            return """
                {"changes":[{"type":"replace","title":"改同名","reason":"測試備份隔離",
                "targetText":"原始內容","newText":"修改後內容"}]}
                """;

        // 預設：對應 sample/範例文件.md 的四處示範提案
        // （新增/修改/刪除/錯字各一，含連帶影響）。
        return """
            {"changes":[
              {"type":"replace","category":"normal","isCollateral":false,
               "title":"更新目前狀態","reason":"使用者指定的修改",
               "targetText":"目前狀態為「規劃中」","contextBefore":"進度，","contextAfter":"。",
               "newText":"目前狀態為「階段二實作中」"},
              {"type":"add","category":"normal","isCollateral":false,
               "title":"補上驗收安排","reason":"使用者指定的新增",
               "targetText":"- 完成階段一 PoC 後，再評估階段二時程。",
               "contextBefore":"## 下一步\n\n","contextAfter":"\n",
               "newText":"\n- 階段二完成後進行驗收。"},
              {"type":"delete","category":"normal","isCollateral":true,
               "title":"刪除過時的舊版注意事項","reason":"連帶影響：紙本表單已停用",
               "targetText":"- 舊版注意事項：紙本表單請於週五前繳回。\n",
               "contextBefore":"目前狀態為「規劃中」。\n","contextAfter":"\n## 測試結果",
               "newText":""},
              {"type":"replace","category":"typo","isCollateral":true,
               "title":"錯字修正：「以經」→「已經」","reason":"錯字標點最小修正",
               "targetText":"系統以經完成初步測試","contextBefore":"## 測試結果\n\n",
               "contextAfter":"，結果正常","newText":"系統已經完成初步測試"}
            ],"note":"Mock 示範提案（非真實 AI）"}
            """;
    }
}
