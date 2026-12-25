// ============================================================
// ProposalService.cs：AI 提案的嚴格驗證、定位與套用
// ------------------------------------------------------------
// 核心原則：AI 只能「提案」，寫入與驗證永遠由本程式把關。
// 模型回傳視為不可信輸入（P1-03）：
//   - JSON 結構嚴格驗證，未知欄位一律拒絕（模型不得指定路徑）。
//   - Type/Category 白名單，未知值拒絕，不落入預設分支。
//   - 欄位長度與提案數量上限，防超長內容耗盡資源。
// 定位（P1-04）：原文＋上下文；出現多次回傳候選讓使用者選，不猜測。
// VB.NET 對照：相當於 ProposalHelper.vb（Module）。
// C# 差異重點：
//   1. JsonElement 是 System.Text.Json 的唯讀 JSON 節點，
//      相當於 VB 用 JsonDocument 解析後逐項檢查。
//   2. HashSet<string> 相當於 VB 的 HashSet(Of String)，查白名單用。
// ============================================================

using System.Text.Json;

namespace KiteDocEditor;

public static class ProposalService
{
    // ---- 驗證上限（P1-03 資源防護）----
    private const int MaxChanges = 50;
    private const int MaxTitleLength = 100;
    private const int MaxReasonLength = 500;
    private const int MaxTargetLength = 5_000;
    private const int MaxContextLength = 500;
    private const int MaxNewTextLength = 20_000;
    private const int MaxNoteLength = 500;

    private static readonly HashSet<string> AllowedTypes = new() { "add", "delete", "replace" };
    private static readonly HashSet<string> AllowedCategories = new() { "normal", "typo" };
    private static readonly HashSet<string> AllowedChangeFields = new()
    {
        "type", "category", "isCollateral", "title", "reason",
        "targetText", "contextBefore", "contextAfter", "newText",
    };

    /// <summary>
    /// 驗證模型回傳的 JSON 並轉成提案清單。
    /// 期望格式：{"changes":[ {...}, ... ], "note":"可選說明"}
    /// 任何一處不合規就整組拒絕（不部分接受，避免模型夾帶）。
    /// 回傳 (提案清單, 模型說明, 錯誤訊息)。
    /// </summary>
    public static (IReadOnlyList<ChangeProposal>? Changes, string? Note, string? Error)
        ValidateModelJson(string json)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return (null, null, "AI 回傳不是合法 JSON，已拒絕。");
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return (null, null, "AI 回傳格式不正確（根節點必須是物件）。");

            // 根節點只允許 changes 與 note，未知欄位拒絕。
            foreach (var prop in root.EnumerateObject())
            {
                if (prop.Name is not ("changes" or "note"))
                    return (null, null, $"AI 回傳含未知欄位「{prop.Name}」，已拒絕。");
            }

            string? note = null;
            if (root.TryGetProperty("note", out var noteEl))
            {
                if (noteEl.ValueKind != JsonValueKind.String ||
                    noteEl.GetString()!.Length > MaxNoteLength)
                    return (null, null, "AI 回傳的 note 格式不正確。");
                note = noteEl.GetString();
            }

            if (!root.TryGetProperty("changes", out var changesEl) ||
                changesEl.ValueKind != JsonValueKind.Array)
                return (null, null, "AI 回傳缺少 changes 陣列。");

            if (changesEl.GetArrayLength() > MaxChanges)
                return (null, null, $"AI 提案數量超過上限（{MaxChanges} 處），已拒絕。");

            var changes = new List<ChangeProposal>();
            var index = 0;
            foreach (var el in changesEl.EnumerateArray())
            {
                index++;
                var (change, error) = ValidateChange(el, index);
                if (error is not null) return (null, null, error);
                changes.Add(change!);
            }

            return (changes, note, null);
        }
    }

    /// <summary>驗證單一處提案（欄位白名單、型別、長度、語意規則）。</summary>
    private static (ChangeProposal? Change, string? Error) ValidateChange(JsonElement el, int index)
    {
        string Fail(string msg) => $"第 {index} 處提案不合規：{msg}";

        if (el.ValueKind != JsonValueKind.Object)
            return (null, Fail("必須是物件。"));

        foreach (var prop in el.EnumerateObject())
        {
            if (!AllowedChangeFields.Contains(prop.Name))
                return (null, Fail($"含未知欄位「{prop.Name}」（模型不得指定路徑或其他欄位）。"));
        }

        // 取字串欄位的小工具：不存在回傳 null，型別不對回傳錯誤標記。
        string? GetString(string name, bool required, int maxLength, out string? error)
        {
            error = null;
            if (!el.TryGetProperty(name, out var v))
            {
                if (required) error = Fail($"缺少 {name}。");
                return null;
            }
            if (v.ValueKind != JsonValueKind.String)
            {
                error = Fail($"{name} 必須是字串。");
                return null;
            }
            var s = v.GetString()!;
            if (s.Length > maxLength)
            {
                error = Fail($"{name} 超過長度上限（{maxLength} 字）。");
                return null;
            }
            return s;
        }

        var type = GetString("type", true, 20, out var err);
        if (err is not null) return (null, err);
        if (!AllowedTypes.Contains(type!))
            return (null, Fail($"type「{type}」不在白名單（add/delete/replace）。"));

        var category = GetString("category", false, 20, out err) ?? "normal";
        if (err is not null) return (null, err);
        if (!AllowedCategories.Contains(category))
            return (null, Fail($"category「{category}」不在白名單（normal/typo）。"));

        var isCollateral = false;
        if (el.TryGetProperty("isCollateral", out var colEl))
        {
            if (colEl.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return (null, Fail("isCollateral 必須是布林值。"));
            isCollateral = colEl.GetBoolean();
        }

        var title = GetString("title", true, MaxTitleLength, out err);
        if (err is not null) return (null, err);
        if (string.IsNullOrWhiteSpace(title))
            return (null, Fail("title 不可為空。"));

        var reason = GetString("reason", false, MaxReasonLength, out err) ?? "";
        if (err is not null) return (null, err);

        var target = GetString("targetText", true, MaxTargetLength, out err);
        if (err is not null) return (null, err);
        if (string.IsNullOrEmpty(target))
            return (null, Fail("targetText 不可為空。"));

        var contextBefore = GetString("contextBefore", false, MaxContextLength, out err) ?? "";
        if (err is not null) return (null, err);
        var contextAfter = GetString("contextAfter", false, MaxContextLength, out err) ?? "";
        if (err is not null) return (null, err);

        var newText = GetString("newText", false, MaxNewTextLength, out err) ?? "";
        if (err is not null) return (null, err);

        // 語意規則：delete 不帶新內容；add/replace 必須有新內容
        // （replace 成空字串等於 delete，要求模型明確用 delete）。
        if (type == "delete" && newText.Length > 0)
            return (null, Fail("delete 的 newText 必須為空。"));
        if (type != "delete" && newText.Length == 0)
            return (null, Fail($"{type} 的 newText 不可為空。"));

        // 換行正規化：模型可能回傳 CRLF，統一成 LF，
        // 避免寫回 CRLF 檔案時變成 CRCRLF（P1-06）。
        static string Norm(string s) => s.Replace("\r\n", "\n").Replace("\r", "\n");

        return (new ChangeProposal
        {
            Id = $"c{index}",
            Type = type!,
            Category = category,
            IsCollateral = isCollateral,
            Title = title!,
            Reason = reason,
            TargetText = Norm(target!),
            ContextBefore = Norm(contextBefore),
            ContextAfter = Norm(contextAfter),
            NewText = Norm(newText),
        }, null);
    }

    /// <summary>
    /// 合併完全相同的提案：type/targetText/newText/category 都一樣就併成一筆。
    /// AI 常為「同一文字出現多處、全部要改」逐處各開一筆相同提案，
    /// 使用者逐筆選位置不但麻煩，還會撞上重疊檢查；合併後只剩一筆，
    /// 定位成 multiple 時使用者可選單一處或「全部套用」（selection = -1）。
    /// 保留第一筆的標題/上下文，reason 註明合併筆數。
    /// VB.NET 對照：相當於用 Dictionary 以複合鍵分組後取每組第一筆。
    /// </summary>
    public static IReadOnlyList<ChangeProposal> MergeDuplicates(
        IReadOnlyList<ChangeProposal> changes)
    {
        var merged = new List<ChangeProposal>();
        var indexByKey = new Dictionary<(string, string, string, string), int>();
        var counts = new List<int>();
        foreach (var change in changes)
        {
            var key = (change.Type, change.TargetText, change.NewText, change.Category);
            if (indexByKey.TryGetValue(key, out var at))
            {
                counts[at]++;
            }
            else
            {
                indexByKey[key] = merged.Count;
                merged.Add(change);
                counts.Add(1);
            }
        }

        for (var i = 0; i < merged.Count; i++)
        {
            if (counts[i] < 2) continue;
            var note = $"（AI 原本提出 {counts[i]} 筆相同提案，已合併為一筆；" +
                       "目標出現多處時可選「全部套用」。）";
            merged[i] = merged[i] with
            {
                Reason = merged[i].Reason.Length > 0
                    ? merged[i].Reason + note
                    : note,
            };
        }
        return merged;
    }

    /// <summary>
    /// 定位驗證：在原文中找 TargetText，並用上下文確認是哪一處。
    /// 找不到回 "not-found"；出現多次回 "multiple"＋候選位置，
    /// 讓使用者選擇，伺服器不自行猜測（P1-04）。
    /// 兩段定位：先用上下文過濾；上下文只要有一字不符（空白/換行/AI 自創），
    /// 過濾結果會變 0，但目標原文明明存在——此時退回只用 TargetText 本身定位
    /// （1 處 ok、多處 multiple 讓使用者選），並標 ContextMismatch 提醒確認。
    /// TargetText 本身找不到才是 not-found。
    /// </summary>
    public static LocatedChange Locate(string content, ChangeProposal change)
    {
        var allMatches = new List<int>();
        var contextMatches = new List<int>();
        var searchFrom = 0;
        while (searchFrom <= content.Length - change.TargetText.Length)
        {
            var idx = content.IndexOf(change.TargetText, searchFrom, StringComparison.Ordinal);
            if (idx < 0) break;
            allMatches.Add(idx);
            if (ContextMatches(content, idx, change))
                contextMatches.Add(idx);
            searchFrom = idx + 1;
            if (allMatches.Count > 20) break; // 候選太多就截斷，避免回傳爆炸
        }

        // 上下文過濾有結果就用它（優先縮小候選）；為 0 才退回目標原文定位。
        var contextMismatch = contextMatches.Count == 0 && allMatches.Count > 0 &&
            (change.ContextBefore.Length > 0 || change.ContextAfter.Length > 0);
        var matches = contextMatches.Count > 0 ? contextMatches : allMatches;

        return matches.Count switch
        {
            1 => new LocatedChange
            {
                Change = change, Status = "ok", Index = matches[0],
                ContextMismatch = contextMismatch,
            },
            0 => new LocatedChange { Change = change, Status = "not-found" },
            _ => new LocatedChange
            {
                Change = change,
                Status = "multiple",
                Candidates = matches,
                ContextMismatch = contextMismatch,
            },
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
    /// 驗證使用者在面板手動修改的新內容（editedTexts：提案 Id -> 修改後文字），
    /// 回傳套上修改的已接受提案清單。安全邊界：
    ///   - 只能改已接受、定位成功（ok/multiple）的 add/replace 提案的 newText；
    ///     未知 Id、未接受、定位失敗、delete 型一律拒絕（delete 沒有新內容可改，
    ///     不讓它悄悄變成 replace，要改請取消勾選後重新下指令）。
    ///   - 目標原文、上下文、類型、分類、檔案路徑都不接受前端指定，
    ///     仍以伺服器保存的提案為準，定位與原文核對不變。
    ///   - 長度上限與模型提案相同（MaxNewTextLength），不可為空
    ///     （改成空字串等於刪除，要求明確取消勾選），換行正規化為 LF。
    /// 與原提案相同的文字視為未修改，直接沿用原提案。
    /// 回傳 (有效提案清單, 錯誤訊息)。
    /// </summary>
    public static (IReadOnlyList<LocatedChange>? Effective, string? Error)
        ValidateEditedTexts(
            IReadOnlyList<LocatedChange> accepted,
            Dictionary<string, string>? editedTexts)
    {
        if (editedTexts is null || editedTexts.Count == 0)
            return (accepted, null);
        if (editedTexts.Count > MaxChanges)
            return (null, $"手動修改數量超過上限（{MaxChanges} 處），已拒絕。");

        var byId = accepted.ToDictionary(c => c.Change.Id);
        var replacements = new Dictionary<string, LocatedChange>();
        foreach (var (id, rawText) in editedTexts)
        {
            if (!byId.TryGetValue(id, out var located))
                return (null, $"手動修改指向不存在或未接受的提案「{id}」，已拒絕。");
            var change = located.Change;
            if (change.Type == "delete")
                return (null,
                    $"提案「{change.Title}」是刪除型，沒有新內容可修改；" +
                    "若不想刪，請取消勾選後重新下指令。");
            if (located.Status == "not-found")
                return (null,
                    $"提案「{change.Title}」定位失敗，無法修改後套用。");
            if (rawText is null)
                return (null, $"提案「{change.Title}」的修改後內容不可為 null。");

            // 與模型提案相同的換行正規化，避免寫回 CRLF 檔案變成 CRCRLF。
            var text = rawText.Replace("\r\n", "\n").Replace("\r", "\n");
            if (text.Length > MaxNewTextLength)
                return (null,
                    $"提案「{change.Title}」修改後內容超過長度上限（{MaxNewTextLength} 字）。");
            if (text.Length == 0)
                return (null,
                    $"提案「{change.Title}」修改後內容不可為空；" +
                    "若不要這處變更，請取消勾選。");
            if (text == change.NewText) continue; // 改回原樣，視為未修改

            // record 的 with：複製一份只換 NewText，其餘欄位原封不動。
            // VB.NET 對照：沒有對應語法，相當於逐欄複製到新物件再改一欄。
            replacements[id] = located with
            {
                Change = change with { NewText = text },
            };
        }

        var effective = accepted
            .Select(c => replacements.TryGetValue(c.Change.Id, out var r) ? r : c)
            .ToList();
        return (effective, null);
    }

    /// <summary>
    /// 解析已接受提案的實際位置：ok 用定位位置；multiple 用使用者選的候選序號，
    /// 序號 -1 是約定值「全部候選都套用」（同一文字多處全部要改時用），
    /// 展開成每個候選位置各一筆。selections：提案 Id -> 候選序號（或 -1）。
    /// 此選擇會進 previewHash 綁定（見 Program.ComputePreviewHash），
    /// 預覽後改選單一處/全部、或套用時竄改，都會驗證失敗。
    /// 回傳 (位置清單, 錯誤訊息)。
    /// </summary>
    public const int SelectAllCandidates = -1;

    public static (IReadOnlyList<(LocatedChange Located, int Index)>? Resolved, string? Error)
        ResolveSelections(
            IReadOnlyList<LocatedChange> accepted,
            Dictionary<string, int>? selections)
    {
        var resolved = new List<(LocatedChange, int)>();
        foreach (var located in accepted)
        {
            switch (located.Status)
            {
                case "ok":
                    resolved.Add((located, located.Index));
                    break;
                case "multiple":
                    if (selections is null ||
                        !selections.TryGetValue(located.Change.Id, out var pick) ||
                        pick < SelectAllCandidates || pick >= located.Candidates.Count)
                    {
                        return (null,
                            $"提案「{located.Change.Title}」有多個候選位置，" +
                            "請先選擇要改哪一處，或選「全部套用」。");
                    }
                    if (pick == SelectAllCandidates)
                    {
                        // 全部套用：每個候選位置各展開一筆，Apply 由後往前套用。
                        foreach (var candidate in located.Candidates)
                            resolved.Add((located, candidate));
                    }
                    else
                    {
                        resolved.Add((located, located.Candidates[pick]));
                    }
                    break;
                default:
                    return (null,
                        $"提案「{located.Change.Title}」定位失敗（找不到目標原文），無法套用。");
            }
        }
        return (resolved, null);
    }

    /// <summary>
    /// 把已接受且已解析位置的變更套用到原文，回傳新內容。
    /// 依位置由後往前套用，前面的位置才不會被後面的修改推移。
    /// 變更範圍重疊時回傳錯誤（不寫入）。
    /// </summary>
    public static (bool Ok, string? Error, string? NewContent) Apply(
        string content, IReadOnlyList<(LocatedChange Located, int Index)> resolved)
    {
        var ranges = resolved
            .Select(r => (Start: r.Index,
                          End: r.Index + r.Located.Change.TargetText.Length,
                          r.Located.Change.Title))
            .OrderBy(r => r.Start)
            .ToList();
        for (var i = 1; i < ranges.Count; i++)
        {
            if (ranges[i].Start < ranges[i - 1].End)
                return (false,
                    $"提案「{ranges[i - 1].Title}」與「{ranges[i].Title}」範圍重疊，" +
                    "無法同時套用（例如一筆選了「全部套用」涵蓋另一筆的位置）。" +
                    "請取消勾選其中一筆後再試。",
                    null);
        }

        var result = content;
        foreach (var (located, index) in resolved.OrderByDescending(r => r.Index))
        {
            var change = located.Change;
            // Type 已在驗證階段白名單檢查，這裡三種情況寫明，
            // 不用預設分支吞掉未知類型（複審指出的缺口）。
            result = change.Type switch
            {
                "add" => result.Insert(index + change.TargetText.Length, change.NewText),
                "delete" => result.Remove(index, change.TargetText.Length),
                "replace" => result.Remove(index, change.TargetText.Length)
                                   .Insert(index, change.NewText),
                _ => throw new InvalidOperationException(
                    $"未知的提案類型「{change.Type}」，應在驗證階段就被拒絕。"),
            };
        }
        return (true, null, result);
    }
}
