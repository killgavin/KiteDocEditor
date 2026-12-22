// ============================================================
// TextFileService.cs：檔案讀寫服務
// ------------------------------------------------------------
// 負責：列出 sample/ 內的文字檔、讀檔（偵測編碼與換行）、
//       寫回（保留原編碼與換行、寫入前備份、外部修改偵測）。
// VB.NET 對照：相當於一支 FileHelper.vb，裡面放 Shared 方法。
// C# 差異重點：
//   1. static class = VB 的 Module（不能建立實例、成員全是 Shared）。
//   2. using var x = ...; 是「using 陳述式」，離開範圍自動 Dispose，
//      相當於 VB 的 Using x As New ... ... End Using，只是少了 End Using。
//   3. switch 運算式（x switch { ... }）：VB 的 Select Case 只能當陳述式，
//      C# 可以把 switch 當運算式直接賦值。
// ============================================================

using System.Security.Cryptography;
using System.Text;

namespace KiteDocEditor;

public static class TextFileService
{
    // 階段一：只允許讀寫專案 sample/ 資料夾內的文字檔。
    // 階段二改為設定檔列出的 D:\、E:\ 根目錄（屆時再改這裡的路徑解析邏輯）。
    // AppRoot 判斷：發佈後 sample/ 在 exe 旁邊；開發時（dotnet run）執行檔在
    // bin/Debug/net10.0/ 底下，要往上找到含 sample/ 的專案根目錄。
    private static readonly string AppRoot = FindAppRoot();

    private static readonly string SampleDir = Path.Combine(AppRoot, "sample");

    private static readonly string BackupDir = Path.Combine(AppRoot, "backups");

    private static string FindAppRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "sample")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return AppContext.BaseDirectory;
    }

    // 允許的副檔名（只列文字檔，二進位檔不顯示不開啟）。
    private static readonly string[] AllowedExtensions = { ".md", ".txt" };

    // 靜態建構函式：類別第一次被用到時自動執行一次。
    // VB.NET 對照：Shared Sub New()。
    static TextFileService()
    {
        // 註冊 CodePages 編碼提供者，之後 Encoding.GetEncoding("big5") 才找得到。
        // .NET Framework 不需要這步，現代 .NET 才需要（.NET 10 已內含此提供者，
        // 不需另外參考 NuGet 套件，但註冊這一步不能省）。
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    /// <summary>列出 sample/ 內的文字檔名（只回檔名，不含路徑）。</summary>
    public static IReadOnlyList<string> ListFiles()
    {
        Directory.CreateDirectory(SampleDir);
        // LINQ：Where/Select/OrderBy 串接，相當於 VB 的 LINQ 查詢語法
        // （From f In ... Where ... Select ...），C# 慣用方法串接寫法。
        return Directory.GetFiles(SampleDir)
            .Select(Path.GetFileName)
            .Where(name => name is not null &&
                           AllowedExtensions.Contains(
                               Path.GetExtension(name), StringComparer.OrdinalIgnoreCase))
            .Select(name => name!)   // 「!」是 null 寬恕運算子：告訴編譯器這裡確定不是 null
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// 把檔名解析成完整路徑，並擋下路徑穿越（例如 "../" 想跳出 sample/）。
    /// 不合法時回傳 null。
    /// </summary>
    public static string? ResolvePath(string fileName)
    {
        // 只接受純檔名：含有目錄分隔符號的一律拒絕。
        if (string.IsNullOrWhiteSpace(fileName) ||
            fileName != Path.GetFileName(fileName) ||
            !AllowedExtensions.Contains(
                Path.GetExtension(fileName), StringComparer.OrdinalIgnoreCase))
        {
            return null;
        }

        var fullPath = Path.GetFullPath(Path.Combine(SampleDir, fileName));
        var sampleFull = Path.GetFullPath(SampleDir);
        // 再驗證一次完整路徑確實在 sample/ 之內（防符號連結等邊界情況）。
        return fullPath.StartsWith(sampleFull + Path.DirectorySeparatorChar,
                                   StringComparison.Ordinal)
            ? fullPath
            : null;
    }

    /// <summary>讀檔並偵測編碼、換行格式、計算雜湊。檔案不存在回傳 null。</summary>
    public static TextFileContent? Read(string fileName)
    {
        var path = ResolvePath(fileName);
        if (path is null || !File.Exists(path)) return null;

        var bytes = File.ReadAllBytes(path);
        var (content, encodingName) = Decode(bytes);

        // 換行偵測：出現 CRLF 就視為 CRLF 檔案（混合換行時以 CRLF 為準，屬已知限制）。
        var newline = content.Contains("\r\n") ? "CRLF" : "LF";
        // 內部一律正規化為 LF，寫回時再依原格式還原。
        var normalized = content.Replace("\r\n", "\n");

        return new TextFileContent
        {
            Name = fileName,
            Content = normalized,
            EncodingName = encodingName,
            Newline = newline,
            Hash = ComputeHash(bytes),
        };
    }

    /// <summary>
    /// 寫回檔案。流程：比對雜湊（外部修改偵測）→ 備份 → 依原編碼與換行寫入。
    /// 回傳 (成功?, 錯誤訊息, 備份檔名, 新雜湊)。
    /// VB.NET 對照：C# 的 ValueTuple 回傳多個值，相當於 VB 用 ByRef 參數回傳多個結果。
    /// </summary>
    public static (bool Ok, string? Error, string? BackupName, string? NewHash) Write(
        string fileName, string newContent, string expectedHash)
    {
        var path = ResolvePath(fileName);
        if (path is null || !File.Exists(path))
            return (false, "檔案不存在或檔名不合法。", null, null);

        var currentBytes = File.ReadAllBytes(path);
        var currentHash = ComputeHash(currentBytes);
        if (currentHash != expectedHash)
        {
            // 自開啟（或產生提案）後檔案被外部改過：拒絕寫入，不覆寫他人變更。
            return (false, "檔案已被外部修改，請重新載入後再試。", null, null);
        }

        // 寫入前備份（複製原始位元組，完整保留原編碼與換行）。
        var backupName = CreateBackup(fileName, currentBytes);

        // 依原格式還原：換行轉回 CRLF（若原檔是 CRLF），再以原編碼編碼。
        var (originalContent, encodingName) = Decode(currentBytes);
        var newline = originalContent.Contains("\r\n") ? "CRLF" : "LF";
        var toWrite = newline == "CRLF"
            ? newContent.Replace("\n", "\r\n")
            : newContent;
        var newBytes = Encode(toWrite, encodingName);

        File.WriteAllBytes(path, newBytes);
        return (true, null, backupName, ComputeHash(newBytes));
    }

    /// <summary>備份原檔到 backups/，每檔保留最近 20 份，超過刪最舊。</summary>
    private static string CreateBackup(string fileName, byte[] originalBytes)
    {
        Directory.CreateDirectory(BackupDir);
        // 備份檔名：原檔名 + 時間戳記，例如 範例文件.md.20261222-211530-123.bak
        // $"{...}" 是字串插值，相當於 VB 的 $"..."（VB 14 以後也有，寫法相同）。
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
        var backupName = $"{fileName}.{stamp}.bak";
        File.WriteAllBytes(Path.Combine(BackupDir, backupName), originalBytes);

        // 清理舊備份：同一個原檔的備份依檔名排序（時間戳記在檔名中，字典序即時間序），
        // 只留最後 20 份。
        var backups = Directory.GetFiles(BackupDir, fileName + ".*.bak")
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();
        foreach (var old in backups.Take(Math.Max(0, backups.Count - 20)))
        {
            File.Delete(old);
        }
        return backupName;
    }

    /// <summary>
    /// 編碼偵測：先看 BOM（UTF-8 / UTF-16），再試嚴格 UTF-8 解碼，
    /// 失敗則視為 Big5（臺灣舊文件最常見的傳統編碼）。
    /// </summary>
    private static (string Content, string EncodingName) Decode(byte[] bytes)
    {
        // UTF-8 BOM：EF BB BF
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return (Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3), "utf-8-bom");

        // UTF-16 LE BOM：FF FE；BE BOM：FE FF
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return (Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2), "utf-16le");
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return (Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2), "utf-16be");

        try
        {
            // throwOnInvalidBytes: true 表示遇到不合法的 UTF-8 序列就拋例外，
            // 用來分辨「真的是 UTF-8」還是「其實是 Big5」。
            var strictUtf8 = new UTF8Encoding(
                encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            return (strictUtf8.GetString(bytes), "utf-8");
        }
        catch (DecoderFallbackException)
        {
            return (Encoding.GetEncoding("big5").GetString(bytes), "big5");
        }
    }

    /// <summary>依偵測到的編碼名稱把文字編回位元組（BOM 依原檔有無決定）。</summary>
    private static byte[] Encode(string content, string encodingName)
    {
        // switch 運算式：依 encodingName 回傳對應的位元組陣列。
        return encodingName switch
        {
            "utf-8-bom" => WithBom(Encoding.UTF8, content),
            "utf-16le" => WithBom(Encoding.Unicode, content),
            "utf-16be" => WithBom(Encoding.BigEndianUnicode, content),
            "big5" => Encoding.GetEncoding("big5").GetBytes(content),
            _ => new UTF8Encoding(false).GetBytes(content), // utf-8（無 BOM）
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

    private static string ComputeHash(byte[] bytes)
    {
        // SHA256.HashData 是靜態便捷方法；Convert.ToHexString 轉十六進位字串。
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }
}
