// ============================================================
// DiffService.cs：行級 diff（Myers 演算法，自行實作，不引入第三方套件）
// ------------------------------------------------------------
// 用途：把「原文」與「套用變更後的預覽」逐行比對，
//       產生 context/add/delete 行清單給前端畫成 Git diff 樣式。
// 演算法：Myers O(ND)——Git 預設 diff 演算法的基礎。
//         概念是找一條從左上到右下、經過最多共同行的最短路徑；
//         往右走 = 刪除原文一行，往下走 = 新增一行，斜走 = 共同行。
// VB.NET 對照：純邏輯程式，語法差異只有陣列索引與迴圈寫法，
//              演算法本身搬回 VB 也能照抄。
// ============================================================

namespace KiteDocEditor;

public static class DiffService
{
    /// <summary>計算兩份文字的行級 diff。輸入換行須已正規化為 LF。</summary>
    public static IReadOnlyList<DiffLine> Diff(string oldText, string newText)
    {
        var a = SplitLines(oldText);
        var b = SplitLines(newText);
        return Myers(a, b);
    }

    private static string[] SplitLines(string text)
    {
        // 文件結尾的換行不產生額外空行；空文件回傳空陣列。
        if (text.Length == 0) return Array.Empty<string>();
        var lines = text.Split('\n');
        return text.EndsWith('\n') ? lines[..^1] : lines;
        // [..^1] 是範圍運算子：取到「倒數第一個之前」。VB 對照：lines.Take(lines.Length - 1)。
    }

    private static IReadOnlyList<DiffLine> Myers(string[] a, string[] b)
    {
        var n = a.Length;
        var m = b.Length;
        var max = n + m;
        if (max == 0) return Array.Empty<DiffLine>();

        // v[k + offset] = 在對角線 k 上目前能走到的最遠 x。
        // 每一步的 v 都存進 trace，最後回溯出完整路徑。
        var offset = max;
        var trace = new List<int[]>();
        var v = new int[2 * max + 1];
        var foundDepth = -1;

        for (var d = 0; d <= max; d++)
        {
            trace.Add((int[])v.Clone());
            for (var k = -d; k <= d; k += 2)
            {
                int x;
                if (k == -d || (k != d && v[k - 1 + offset] < v[k + 1 + offset]))
                    x = v[k + 1 + offset];       // 往下走：新增 b 的一行
                else
                    x = v[k - 1 + offset] + 1;   // 往右走：刪除 a 的一行

                var y = x - k;
                // 沿對角線盡量走（共同行）。
                while (x < n && y < m && a[x] == b[y])
                {
                    x++;
                    y++;
                }
                v[k + offset] = x;

                if (x >= n && y >= m)
                {
                    foundDepth = d;
                    break;
                }
            }
            if (foundDepth >= 0) break;
        }

        // 回溯：從終點 (n, m) 沿 trace 往回走，收集每一步的動作，最後反轉。
        var result = new List<DiffLine>();
        var cx = n;
        var cy = m;
        for (var d = foundDepth; d > 0; d--)
        {
            var prevV = trace[d];
            var k = cx - cy;
            // 判斷這一步是往下（新增）還是往右（刪除），規則與前進時相同。
            var prevK = (k == -d || (k != d && prevV[k - 1 + offset] < prevV[k + 1 + offset]))
                ? k + 1
                : k - 1;
            var prevX = prevV[prevK + offset];
            var prevY = prevX - prevK;

            // 先收這一步之後的共同行（回溯方向是反的）。
            while (cx > prevX && cy > prevY)
            {
                result.Add(new DiffLine("context", a[cx - 1]));
                cx--;
                cy--;
            }

            if (cx == prevX)
            {
                // x 沒變、y 前進一格：新增了 b[cy - 1]。
                result.Add(new DiffLine("add", b[cy - 1]));
                cy--;
            }
            else
            {
                // y 沒變、x 前進一格：刪除了 a[cx - 1]。
                result.Add(new DiffLine("delete", a[cx - 1]));
                cx--;
            }
        }
        // 剩下的開頭共同行。
        while (cx > 0 && cy > 0)
        {
            result.Add(new DiffLine("context", a[cx - 1]));
            cx--;
            cy--;
        }

        result.Reverse();
        return result;
    }
}
