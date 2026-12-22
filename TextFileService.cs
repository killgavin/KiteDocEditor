// ============================================================
// TextFileService.cs：檔案讀寫服務（階段二安全版）
// ------------------------------------------------------------
// 負責：讀檔（偵測編碼/換行/二進位）、寫回（保留原格式、備份、
//       外部修改偵測、原子替換）。
// 落實複審 P1-05/06/07：
//   - Big5 用例外回退：新內容有 Big5 表示不了的字元就拒絕寫入，
//     不靜默換成「?」寫壞檔案。
//   - 編碼不確定（UTF-8/Big5 雙重有效）禁止寫入，人工確認後才可。
//   - 混合換行拒絕寫入；二進位檔拒絕開啟。
//   - 每檔鎖＋同目錄暫存檔＋替換前重驗雜湊＋File.Replace 原子替換。
//   - 備份以完整路徑雜湊分目錄，同名不同目錄互不干擾；
//     每檔保留 20 份，寫入成功後才清理舊備份。
// VB.NET 對照：相當於一支 FileHelper.vb，裡面放 Shared 方法。
// C# 差異重點：
//   1. static class = VB 的 Module（不能建立實例、成員全是 Shared）。
//   2. using var x = ...; 離開範圍自動 Dispose，相當於 VB 的 Using...End Using。
//   3. switch 運算式（x switch { ... }）：VB 的 Select Case 只能當陳述式，
//      C# 可以把 switch 當運算式直接賦值。
// ============================================================

using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace KiteDocEditor;

public static class TextFileService
{
    // 每檔一把鎖：同一檔案同時只允許一個寫回流程（P1-06）。
    // SemaphoreSlim(1,1) 是非同步版的互斥鎖；VB 也有同一個類別。
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> FileLocks = new();

    private const int BackupKeepCount = 20;

    // 靜態建構函式：類別第一次被用到時自動執行一次（VB：Shared Sub New）。
    static TextFileService()
    {
        // 註冊 CodePages 編碼提供者，之後 Encoding.GetEncoding("big5") 才找得到。
        // .NET 10 已內含此提供者，不需另外參考 NuGet 套件，但註冊不能省。
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    /// <summary>
    /// 讀檔並偵測編碼、換行、二進位、計算雜湊。
    /// 回傳 (內容, 錯誤訊息)；二進位或無法辨識編碼時內容為 null。
    /// </summary>
    public static (TextFileContent? File, string? Error) Read(string fullPath)
    {
        if (!File.Exists(fullPath)) return (null, "檔案不存在。");

        var bytes = File.ReadAllBytes(fullPath);
        var decoded = Decode(bytes);
        if (decoded is null)
            return (null, "無法辨識編碼或疑似二進位檔，不開啟。");

        var (content, encodingName, certain) = decoded.Value;

        // 換行偵測：CRLF 與孤立 LF 同時存在 = 混合換行（拒絕寫入，P1-06）。
        var hasCrlf = content.Contains("\r\n");
        var hasLoneLf = content.Replace("\r\n", "").Contains('\n');
        var newline = hasCrlf && hasLoneLf ? "mixed" : hasCrlf ? "CRLF" : "LF";
        var normalized = content.Replace("\r\n", "\n");

        string? blockReason =
            newline == "mixed" ? "檔案為混合換行（CRLF 與 LF 混雜），為避免寫壞格式，拒絕寫入；請先統一換行。" :
            !certain ? "編碼不確定（UTF-8 與 Big5 皆可解讀），確認編碼後才能寫入。" :
            null;

        return (new TextFileContent
        {
            Name = Path.GetFileName(fullPath),
            Content = normalized,
            EncodingName = encodingName,
            EncodingCertain = certain,
            Newline = newline,
            Hash = ComputeHash(bytes),
            Writable = blockReason is null,
            WriteBlockReason = blockReason,
        }, null);
    }

    /// <summary>
    /// 寫回檔案（非同步，因為要等每檔鎖）。
    /// 流程：取鎖 → 重讀比對雜湊（外部修改偵測）→ 嚴格編碼（失敗拒寫）
    ///       → 備份 → 寫暫存檔 → 替換前再驗雜湊 → File.Replace → 清理舊備份。
    /// confirmedEncoding：使用者人工確認的編碼（編碼不確定時必填）。
    /// 回傳 (成功?, 錯誤訊息, 備份顯示名稱, 新雜湊)。
    /// </summary>
    public static async Task<(bool Ok, string? Error, string? BackupName, string? NewHash)> WriteAsync(
        string fullPath, string newContent, string expectedHash, string? confirmedEncoding)
    {
        var gate = FileLocks.GetOrAdd(fullPath, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            if (!File.Exists(fullPath))
                return (false, "檔案不存在。", null, null);

            var currentBytes = File.ReadAllBytes(fullPath);
            if (ComputeHash(currentBytes) != expectedHash)
                return (false, "檔案已被外部修改，請重新載入後再試。", null, null);

            var decoded = Decode(currentBytes);
            if (decoded is null)
                return (false, "無法辨識編碼或疑似二進位檔，拒絕寫入。", null, null);
            var (originalContent, detectedEncoding, certain) = decoded.Value;

            // 編碼決定：確定就用偵測值；不確定必須有人工確認值，且只能是兩種候選之一。
            string encodingName;
            if (certain)
            {
                encodingName = detectedEncoding;
            }
            else if (confirmedEncoding is "utf-8" or "big5")
            {
                encodingName = confirmedEncoding;
            }
            else
            {
                return (false, "編碼不確定，請先確認編碼（UTF-8 或 Big5）再寫入。", null, null);
            }

            // 換行：混合拒寫；其餘依原格式還原。
            var hasCrlf = originalContent.Contains("\r\n");
            var hasLoneLf = originalContent.Replace("\r\n", "").Contains('\n');
            if (hasCrlf && hasLoneLf)
                return (false, "檔案為混合換行，拒絕寫入；請先統一換行。", null, null);
            var toWrite = hasCrlf ? newContent.Replace("\n", "\r\n") : newContent;

            // 嚴格編碼：Big5 表示不了的字元會拋例外，在這裡拒絕寫入（P1-05），
            // 絕不讓它靜默變成「?」。
            byte[] newBytes;
            try
            {
                newBytes = EncodeStrict(toWrite, encodingName);
            }
            catch (EncoderFallbackException ex)
            {
                return (false,
                    $"新內容含有 {encodingName} 無法表示的字元（位置 {ex.Index}），拒絕寫入以免寫壞檔案。",
                    null, null);
            }

            // 備份原檔（完整路徑雜湊分目錄，同名檔互不干擾，P1-07）。
            var backupName = CreateBackup(fullPath, currentBytes);

            // 原子替換：先寫同目錄暫存檔並 flush，再 File.Replace（P1-06）。
            // 暫存檔與目標同目錄，確保在同一磁碟、替換是原子操作。
            var dir = Path.GetDirectoryName(fullPath)!;
            var tempPath = Path.Combine(dir,
                $".kite-tmp-{Guid.NewGuid():N}.tmp");
            try
            {
                await File.WriteAllBytesAsync(tempPath, newBytes);

                // 替換前最後再驗一次雜湊，縮小外部並發修改的競態窗口
                // （極短窗口仍存在，Gavin 已接受，見規劃書）。
                var latestBytes = File.ReadAllBytes(fullPath);
                if (ComputeHash(latestBytes) != expectedHash)
                    return (false, "檔案已被外部修改，請重新載入後再試。", null, null);

                File.Replace(tempPath, fullPath, destinationBackupFileName: null);
            }
            finally
            {
                // 暫存檔若還在（替換失敗或中途拒絕），清掉不留垃圾。
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }

            // 寫入成功後才清理舊備份（失敗時備份全留著，P1-07）。
            CleanupBackups(fullPath);

            return (true, null, backupName, ComputeHash(newBytes));
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>備份目錄：backups/&lt;完整路徑雜湊前16碼&gt;/，同名不同目錄分開。</summary>
    private static string BackupDirFor(string fullPath)
    {
        var pathHash = ComputeHash(Encoding.UTF8.GetBytes(
            OperatingSystem.IsWindows() ? fullPath.ToLowerInvariant() : fullPath));
        return Path.Combine(SettingsStore.BackupDirFull, pathHash[..16]);
    }

    /// <summary>備份原檔，回傳顯示用名稱（原檔名＋UTC 時間戳記）。</summary>
    private static string CreateBackup(string fullPath, byte[] originalBytes)
    {
        var dir = BackupDirFor(fullPath);
        Directory.CreateDirectory(dir);
        // UTC 時間戳記：避免夏令時間/時區調整造成排序混亂；字典序即時間序。
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff");
        var backupName = $"{Path.GetFileName(fullPath)}.{stamp}.bak";
        File.WriteAllBytes(Path.Combine(dir, backupName), originalBytes);
        return backupName;
    }

    /// <summary>每檔保留最近 20 份備份，超過刪最舊（寫入成功後呼叫）。</summary>
    private static void CleanupBackups(string fullPath)
    {
        var dir = BackupDirFor(fullPath);
        if (!Directory.Exists(dir)) return;
        var backups = Directory.GetFiles(dir, Path.GetFileName(fullPath) + ".*.bak")
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();
        foreach (var old in backups.Take(Math.Max(0, backups.Count - BackupKeepCount)))
            File.Delete(old);
    }

    /// <summary>
    /// 編碼偵測。回傳 (內容, 編碼名稱, 是否確定)，無法辨識/二進位回傳 null。
    /// 順序：BOM → 嚴格 UTF-8 → 嚴格 Big5；雙重有效標記不確定。
    /// </summary>
    private static (string Content, string EncodingName, bool Certain)? Decode(byte[] bytes)
    {
        // UTF-8 BOM：EF BB BF
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return (Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3), "utf-8-bom", true);

        // UTF-16 LE BOM：FF FE；BE BOM：FE FF（先判 BOM 再判 NUL，避免誤判二進位）
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return (Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2), "utf-16le", true);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return (Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2), "utf-16be", true);

        // 二進位偵測：無 BOM 卻含 NUL 位元組，幾乎確定不是純文字。
        if (bytes.Contains((byte)0))
            return null;

        var strictUtf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);
        string? utf8Text = null;
        try { utf8Text = strictUtf8.GetString(bytes); }
        catch (DecoderFallbackException) { /* 不是 UTF-8，往下試 Big5 */ }

        if (utf8Text is not null)
        {
            // 純 ASCII：UTF-8 與 Big5 解讀相同，視為確定（寫回結果一樣）。
            if (bytes.All(b => b < 0x80))
                return (utf8Text, "utf-8", true);

            // 雙重有效檢查：同一串位元組也能嚴格 Big5 解碼且往返一致、
            // 解讀結果不同 → 無法分辨，標記不確定（P1-05）。
            var big5Text = TryDecodeStrictBig5(bytes);
            if (big5Text is not null && big5Text != utf8Text)
                return (utf8Text, "utf-8", false);
            return (utf8Text, "utf-8", true);
        }

        var big5 = TryDecodeStrictBig5(bytes);
        if (big5 is not null)
            return (big5, "big5", true);

        return null; // 兩種都解不了：二進位或未知編碼
    }

    /// <summary>嚴格 Big5 解碼：不合法序列或往返不一致回傳 null。</summary>
    private static string? TryDecodeStrictBig5(byte[] bytes)
    {
        // ExceptionFallback：遇到無法解碼的位元組就拋例外（預設會換成「?」掩蓋問題）。
        var strict = Encoding.GetEncoding("big5",
            EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        try
        {
            var text = strict.GetString(bytes);
            // 往返檢查：解碼後再編碼必須與原位元組完全一致，
            // 否則代表有位元組被寬鬆對應掉，解讀不可信。
            return strict.GetBytes(text).SequenceEqual(bytes) ? text : null;
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
        catch (EncoderFallbackException)
        {
            return null;
        }
    }

    /// <summary>嚴格編碼：表示不了的字元拋 EncoderFallbackException，由呼叫端拒寫。</summary>
    private static byte[] EncodeStrict(string content, string encodingName)
    {
        return encodingName switch
        {
            "utf-8-bom" => WithBom(Encoding.UTF8, content),
            "utf-16le" => WithBom(Encoding.Unicode, content),
            "utf-16be" => WithBom(Encoding.BigEndianUnicode, content),
            "big5" => Encoding.GetEncoding("big5",
                          EncoderFallback.ExceptionFallback,
                          DecoderFallback.ExceptionFallback)
                      .GetBytes(content),
            _ => new UTF8Encoding(false, throwOnInvalidBytes: true).GetBytes(content),
        };
    }

    private static byte[] WithBom(Encoding encoding, string content)
    {
        var preamble = encoding.GetPreamble(); // BOM 位元組
        var body = encoding.GetBytes(content);
        // [..a, ..b] 是 C# 12 的集合運算式，把兩個陣列接起來；
        // VB 對照：preamble.Concat(body).ToArray()。
        return [.. preamble, .. body];
    }

    public static string ComputeHash(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}
