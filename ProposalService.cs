// ============================================================
// ProposalService.cs：變更提案的產生（示範）、定位驗證與套用
// ------------------------------------------------------------
// 階段一：提案是寫死的示範資料，模擬階段二 AI 回傳的結構化提案。
// 階段二：把 CreateDemoProposals 換成呼叫 LLM share 解析回傳 JSON，
//         定位與套用邏輯（Locate / Apply）維持不變——這是刻意的分工，
//         讓 AI 只能「提案」，寫入與驗證永遠由本程式把關。
// VB.NET 對照：相當於 ProposalHelper.vb（Module）。
// C# 差異重點：
//   1. new() { ... } 物件初始化器，相當於 VB 的 New With { .Id = ... }。
//   2. 集合初始化器 new[] { a, b } / [a, b]，相當於 VB 的 {a, b} 陣列字面值。
// ============================================================

namespace KiteDocEditor;

public static class ProposalService
{
    /// <summary>
    /// 寫死的示範提案（對應 sample/範例文件.md 的內容）。
    /// 模擬情境：使用者下指令「把狀態更新為階段一實作中，並補上下一步的複審安排」，
    /// AI 除了指定的修改，還連帶發現舊注意事項該刪、錯字該修。
    /// 合計 4 處（新增/修改/刪除/錯字各一），用來觸發「兩處以上先提醒」流程。
    /// </summary>
    public static IReadOnlyList<ChangeProposal> CreateDemoProposals()
    {
        return new[]
        {
            new ChangeProposal
            {
                Id = "c1",
                Type = "replace",
                IsCollateral = false,
                Title = "更新目前狀態",
                Reason = "使用者指定的修改：狀態由「規劃中」改為「階段一實作中」。",
                TargetText = "目前狀態為「規劃中」",
                ContextBefore = "本次會議討論文件修改工具的進度，",
                ContextAfter = "。",
                NewText = "目前狀態為「階段一實作中」",
            },
            new ChangeProposal
            {
                Id = "c2",
                Type = "add",
                IsCollateral = false,
                Title = "補上複審安排",
                Reason = "使用者指定的新增：在「下一步」補上階段二前的三方複審。",
                // add 的 TargetText 是錨點：新內容插入在錨點後面。
                TargetText = "- 完成階段一 PoC 後，再評估階段二時程。",
                ContextBefore = "## 下一步\n\n",
                ContextAfter = "\n",
                NewText = "\n- 階段二開始前，進行三方複審（存取密碼、提案驗證、寫回安全）。",
            },
            new ChangeProposal
            {
                Id = "c3",
                Type = "delete",
                IsCollateral = true,
                Title = "刪除過時的舊版注意事項",
                Reason = "連帶影響：紙本表單已停用，這行注意事項與新流程矛盾，建議刪除。",
                TargetText = "- 舊版注意事項：紙本表單請於週五前繳回。\n",
                ContextBefore = "目前狀態為「規劃中」。\n",
                ContextAfter = "\n## 測試結果",
                NewText = "",
            },
            new ChangeProposal
            {
                Id = "c4",
                Type = "replace",
                Category = "typo",
                IsCollateral = true,
                Title = "錯字修正：「以經」→「已經」",
                Reason = "錯字標點最小修正，獨立標示，可一鍵全部拒絕。",
                TargetText = "系統以經完成初步測試",
                ContextBefore = "## 測試結果\n\n",
                ContextAfter = "，結果正常",
                NewText = "系統已經完成初步測試",
            },
        };
    }

    /// <summary>
    /// 定位驗證：在原文中找 TargetText，並用上下文確認是哪一處。
    /// 找不到回 "not-found"；符合上下文的出現多次回 "multiple"（不自行猜測）。
    /// </summary>
    public static LocatedChange Locate(string content, ChangeProposal change)
    {
        var matches = new List<int>();
        var searchFrom = 0;
        while (searchFrom <= content.Length - change.TargetText.Length)
        {
            var idx = content.IndexOf(change.TargetText, searchFrom, StringComparison.Ordinal);
            if (idx < 0) break;
            if (ContextMatches(content, idx, change))
                matches.Add(idx);
            searchFrom = idx + 1;
        }

        return matches.Count switch
        {
            1 => new LocatedChange { Change = change, Status = "ok", Index = matches[0] },
            0 => new LocatedChange { Change = change, Status = "not-found" },
            _ => new LocatedChange { Change = change, Status = "multiple" },
        };
    }

    /// <summary>檢查 TargetText 前後是否接著提案所附的上下文（上下文可為空＝不檢查）。</summary>
    private static bool ContextMatches(string content, int index, ChangeProposal change)
    {
        if (change.ContextBefore.Length > 0)
        {
            var start = index - change.ContextBefore.Length;
            if (start < 0 ||
                content.Substring(start, change.ContextBefore.Length) != change.ContextBefore)
                return false;
        }
        if (change.ContextAfter.Length > 0)
        {
            var start = index + change.TargetText.Length;
            if (start + change.ContextAfter.Length > content.Length ||
                content.Substring(start, change.ContextAfter.Length) != change.ContextAfter)
                return false;
        }
        return true;
    }

    /// <summary>
    /// 把已接受且定位成功的變更套用到原文，回傳新內容。
    /// 作法：依位置由後往前套用，前面的位置才不會被後面的修改推移。
    /// 變更範圍重疊時回傳錯誤（不寫入）。
    /// </summary>
    public static (bool Ok, string? Error, string? NewContent) Apply(
        string content, IReadOnlyList<LocatedChange> accepted)
    {
        // 只套用定位成功的；定位失敗的若被接受，視為錯誤（前端不該讓使用者接受它）。
        var bad = accepted.FirstOrDefault(c => c.Status != "ok");
        if (bad is not null)
            return (false, $"提案「{bad.Change.Title}」定位狀態為 {bad.Status}，無法套用。", null);

        // 檢查範圍重疊（add 的範圍視為錨點本身）。
        var ranges = accepted
            .Select(c => (Start: c.Index, End: c.Index + c.Change.TargetText.Length, c.Change.Title))
            .OrderBy(r => r.Start)
            .ToList();
        for (var i = 1; i < ranges.Count; i++)
        {
            if (ranges[i].Start < ranges[i - 1].End)
                return (false,
                    $"提案「{ranges[i - 1].Title}」與「{ranges[i].Title}」範圍重疊，無法同時套用。",
                    null);
        }

        var result = content;
        // OrderByDescending：由後往前。VB 對照：OrderByDescending(Function(c) c.Index)。
        foreach (var located in accepted.OrderByDescending(c => c.Index))
        {
            var change = located.Change;
            result = change.Type switch
            {
                // add：保留錨點，在其後插入新內容。
                "add" => result.Insert(located.Index + change.TargetText.Length, change.NewText),
                // delete / replace：移除 TargetText，換上 NewText（delete 的 NewText 為空）。
                _ => result.Remove(located.Index, change.TargetText.Length)
                           .Insert(located.Index, change.NewText),
            };
        }
        return (true, null, result);
    }
}
