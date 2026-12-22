// ============================================================
// PathGuard.cs：路徑防護（P1-02）——允許根目錄、瀏覽、路徑解析
// ------------------------------------------------------------
// 階段二開放 D:\、E:\ 整顆碟，防護重點：
//   1. 前端只用「根目錄編號＋相對路徑」指認檔案，不傳絕對路徑。
//   2. 正規化後必須落在允許根目錄之下（擋 ../ 穿越）。
//   3. 逐層檢查 reparse point（junction/symlink）：路徑中任何一層
//      是連結就拒絕，避免連結指向根目錄外（例如 C 碟）繞過範圍。
//   4. 排除工具自身目錄與備份目錄（就算它們在 D/E 碟上也不開放）。
//   5. 只列/只開文字檔副檔名白名單。
// VB.NET 對照：Path、Directory、FileAttributes 用法與 VB 相同。
// ============================================================

namespace KiteDocEditor;

public static class PathGuard
{
    /// <summary>
    /// 允許的文字檔副檔名（小寫）。要增減改這裡即可，
    /// 例如加上 ".rst"；不要加二進位格式（.docx、.xlsx 等），
    /// 本工具只處理純文字。
    /// </summary>
    public static readonly string[] AllowedExtensions =
    {
        ".md", ".markdown", ".txt", ".sql", ".cs", ".vb", ".json", ".xml",
        ".csv", ".tsv", ".log", ".ini", ".config", ".ps1", ".bat", ".cmd",
        ".py", ".js", ".ts", ".html", ".htm", ".css", ".yml", ".yaml",
        ".toml", ".sh", ".gitignore",
    };

    // 路徑大小寫敏感度：Windows 不分大小寫，Linux 分。依作業系統決定。
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    /// <summary>允許根目錄清單（正規化後的完整路徑，含結尾分隔符號）。</summary>
    public static IReadOnlyList<string> Roots =>
        SettingsStore.Current.AllowedRoots
            .Select(r => EnsureTrailingSeparator(Path.GetFullPath(r)))
            .ToList();

    private static string EnsureTrailingSeparator(string path) =>
        path.EndsWith(Path.DirectorySeparatorChar) || path.EndsWith(Path.AltDirectorySeparatorChar)
            ? path
            : path + Path.DirectorySeparatorChar;

    /// <summary>根目錄顯示名稱（例如 "D:\"）。</summary>
    public static string RootDisplayName(int index) =>
        SettingsStore.Current.AllowedRoots.ElementAtOrDefault(index) ?? $"根目錄 {index}";

    /// <summary>是否為允許的文字檔副檔名（無副檔名的 .gitignore 這類也算）。</summary>
    public static bool IsAllowedFile(string fileName)
    {
        var ext = Path.GetExtension(fileName);
        if (ext.Length == 0)
            return AllowedExtensions.Contains(fileName.ToLowerInvariant());
        return AllowedExtensions.Contains(ext.ToLowerInvariant());
    }

    /// <summary>
    /// 把「根目錄編號＋相對路徑」解析成完整路徑並做完整防護檢查。
    /// requireFile=true 時另外檢查副檔名白名單。
    /// 不合法回傳 (null, 錯誤訊息)。
    /// </summary>
    public static (string? FullPath, string? Error) Resolve(
        string rootId, string relativePath, bool requireFile)
    {
        if (!int.TryParse(rootId, out var index) || index < 0 || index >= Roots.Count)
            return (null, "根目錄編號不合法。");

        var root = Roots[index];

        // 相對路徑不允許絕對路徑、磁碟機代號或 UNC。
        relativePath = (relativePath ?? "").Replace('\\', '/').Trim('/');
        if (relativePath.Contains(':') || relativePath.StartsWith('/'))
            return (null, "路徑不合法。");

        // 正規化：把 ../ 之類的段落展開，再確認仍在根目錄之下。
        var combined = relativePath.Length == 0
            ? root
            : Path.GetFullPath(Path.Combine(root,
                relativePath.Replace('/', Path.DirectorySeparatorChar)));
        var combinedDir = EnsureTrailingSeparator(combined);
        if (!combinedDir.StartsWith(root, PathComparison) &&
            !string.Equals(combinedDir, root, PathComparison))
        {
            return (null, "路徑超出允許範圍。");
        }

        // 排除工具自身目錄與備份目錄。
        foreach (var excluded in ExcludedDirs())
        {
            if (combinedDir.StartsWith(excluded, PathComparison))
                return (null, "此目錄為工具自身或備份目錄，不開放存取。");
        }

        // 逐層檢查 reparse point：從根目錄下一層開始，沿路徑每層都檢查。
        // junction/symlink 本身的 FileAttributes 會帶 ReparsePoint 旗標。
        var relative = Path.GetRelativePath(root, combined);
        if (relative != ".")
        {
            var current = root;
            foreach (var segment in relative.Split(
                         Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, segment);
                if (!File.Exists(current) && !Directory.Exists(current))
                    return (null, "檔案或目錄不存在。");
                var attrs = File.GetAttributes(current);
                if (attrs.HasFlag(FileAttributes.ReparsePoint))
                    return (null, "路徑包含連結（junction/symlink），基於安全不開放。");
            }
        }

        if (requireFile)
        {
            if (!File.Exists(combined))
                return (null, "檔案不存在。");
            if (!IsAllowedFile(Path.GetFileName(combined)))
                return (null, "只允許文字檔（副檔名不在白名單）。");
        }
        else if (!Directory.Exists(combined))
        {
            return (null, "目錄不存在。");
        }

        return (combined, null);
    }

    /// <summary>不開放存取的目錄：工具自身目錄、備份目錄。</summary>
    private static IEnumerable<string> ExcludedDirs()
    {
        yield return EnsureTrailingSeparator(Path.GetFullPath(SettingsStore.AppRoot));
        yield return EnsureTrailingSeparator(SettingsStore.BackupDirFull);
    }

    /// <summary>
    /// 瀏覽某個目錄：回傳子資料夾（跳過連結與排除目錄）與文字檔清單。
    /// 回傳 (項目清單, 錯誤訊息)。
    /// </summary>
    public static (IReadOnlyList<BrowseEntry>? Entries, string? Error) Browse(
        string rootId, string relativePath)
    {
        var (dir, error) = Resolve(rootId, relativePath, requireFile: false);
        if (dir is null) return (null, error);

        var entries = new List<BrowseEntry>();
        var prefix = string.IsNullOrEmpty(relativePath.Trim('/'))
            ? ""
            : relativePath.Replace('\\', '/').Trim('/') + "/";

        try
        {
            foreach (var sub in Directory.GetDirectories(dir).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(sub);
                // 連結目錄不列出（點了也會被 Resolve 擋下，乾脆不顯示）。
                if (File.GetAttributes(sub).HasFlag(FileAttributes.ReparsePoint))
                    continue;
                var subFull = EnsureTrailingSeparator(Path.GetFullPath(sub));
                if (ExcludedDirs().Any(ex => subFull.StartsWith(ex, PathComparison)))
                    continue;
                entries.Add(new BrowseEntry(name, prefix + name, true, null));
            }

            foreach (var file in Directory.GetFiles(dir).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(file);
                if (!IsAllowedFile(name)) continue;
                if (File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))
                    continue;
                entries.Add(new BrowseEntry(
                    name, prefix + name, false, new FileInfo(file).Length));
            }
        }
        catch (UnauthorizedAccessException)
        {
            return (null, "沒有權限讀取此目錄。");
        }

        return (entries, null);
    }
}
