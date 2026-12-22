// ============================================================
// AppSettings.cs：本機設定（settings.local.json）的讀寫
// ------------------------------------------------------------
// 設定檔放在程式旁邊，內含密碼雜湊與（可選）LLM 金鑰，
// 因此檔名帶 .local 並被 .gitignore 排除，絕不進版控。
// 環境變數可覆寫：KITE_DOC_EDITOR_SETTINGS（設定檔路徑，測試用）、
// LLM_SHARE_API_KEY / LLM_SHARE_BASE_URL（金鑰與位址，優先於設定檔）。
// VB.NET 對照：相當於自己寫的 AppConfig.vb，用 System.Text.Json 序列化。
// C# 差異重點：
//   1. class 屬性 { get; set; } 相當於 VB 的 Public Property。
//   2. lock (物件) { } 相當於 VB 的 SyncLock 物件 ... End SyncLock。
// ============================================================

using System.Text.Json;

namespace KiteDocEditor;

public sealed class AppSettings
{
    /// <summary>允許瀏覽的根目錄（正式環境 D:\、E:\）。</summary>
    public List<string> AllowedRoots { get; set; } = new() { @"D:\", @"E:\" };

    /// <summary>備份資料夾（相對路徑以程式目錄為基準）。</summary>
    public string BackupDir { get; set; } = "backups";

    /// <summary>存取密碼的 PBKDF2 雜湊（格式見 AuthService），null 表示尚未設定密碼。</summary>
    public string? PasswordHash { get; set; }

    /// <summary>LLM share API 位址（OpenAI 相容）。</summary>
    public string LlmBaseUrl { get; set; } = "https://llm-share.duotify.com/v1";

    /// <summary>目前選用的模型。</summary>
    public string LlmModel { get; set; } = "deepseek-v4.1-flash";

    /// <summary>
    /// LLM 金鑰（可選）。建議改用環境變數 LLM_SHARE_API_KEY；
    /// 若填在這裡，設定檔務必只留在 RD-04 本機、不要複製到其他地方。
    /// 程式永遠不把這個值回傳給前端、也不寫進 log。
    /// </summary>
    public string? LlmApiKey { get; set; }

    /// <summary>HTTPS 憑證檔路徑（.pfx）。設定後改走 HTTPS 對內網開放。</summary>
    public string? CertPath { get; set; }

    /// <summary>憑證檔密碼（若憑證有設密碼）。</summary>
    public string? CertPassword { get; set; }

    /// <summary>HTTPS 連接埠。</summary>
    public int HttpsPort { get; set; } = 5443;

    /// <summary>
    /// HTTP 例外模式：true 時未設憑證也對內網開放 HTTP（明文）。
    /// 預設 false——未設憑證時只綁 localhost，不默默對內網開 HTTP。
    /// 開啟前請先讀 README 的防火牆限縮與剩餘風險說明。
    /// </summary>
    public bool AllowHttpOnLan { get; set; } = false;

    /// <summary>HTTP 連接埠（localhost 或 HTTP 例外模式用）。</summary>
    public int HttpPort { get; set; } = 5080;

    /// <summary>最近開啟檔案（最多 20 筆，新的在前）。</summary>
    public List<RecentFile> RecentFiles { get; set; } = new();
}

/// <summary>設定檔存取：載入、儲存、環境變數覆寫。執行緒安全。</summary>
public static class SettingsStore
{
    private static readonly object Gate = new();

    /// <summary>程式根目錄（發佈後 exe 旁邊；開發時往上找到含 wwwroot 的目錄）。</summary>
    public static string AppRoot { get; } = FindAppRoot();

    private static string FindAppRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "wwwroot")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return AppContext.BaseDirectory;
    }

    /// <summary>設定檔完整路徑（環境變數優先，測試時指向暫存檔）。</summary>
    public static string SettingsPath =>
        Environment.GetEnvironmentVariable("KITE_DOC_EDITOR_SETTINGS")
        ?? Path.Combine(AppRoot, "settings.local.json");

    private static AppSettings? _current;

    /// <summary>目前設定（第一次讀取時載入，之後用記憶體中的同一份）。</summary>
    public static AppSettings Current
    {
        get
        {
            lock (Gate)
            {
                _current ??= Load();
                return _current;
            }
        }
    }

    private static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json);
                if (loaded is not null) return loaded;
            }
        }
        catch (Exception ex)
        {
            // 設定檔壞掉時用預設值啟動並警告，不要讓程式開不起來；
            // 但密碼雜湊讀不到等於「尚未設定密碼」，首次設定流程會重新引導。
            Console.WriteLine($"警告：設定檔讀取失敗（{ex.Message}），改用預設值。");
        }
        return new AppSettings();
    }

    /// <summary>把目前設定寫回設定檔（先寫暫存檔再取代，避免寫到一半斷電損壞）。</summary>
    public static void Save()
    {
        lock (Gate)
        {
            var json = JsonSerializer.Serialize(Current,
                new JsonSerializerOptions { WriteIndented = true });
            var tmp = SettingsPath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, SettingsPath, overwrite: true);
        }
    }

    /// <summary>備份資料夾完整路徑（相對路徑以程式目錄為基準）。</summary>
    public static string BackupDirFull =>
        Path.GetFullPath(Path.IsPathRooted(Current.BackupDir)
            ? Current.BackupDir
            : Path.Combine(AppRoot, Current.BackupDir));

    /// <summary>LLM 金鑰：環境變數優先，其次設定檔。回傳 null 表示未設定。</summary>
    public static string? LlmApiKey =>
        Environment.GetEnvironmentVariable("LLM_SHARE_API_KEY")
        ?? (string.IsNullOrWhiteSpace(Current.LlmApiKey) ? null : Current.LlmApiKey);

    /// <summary>LLM 位址：環境變數優先（測試時指向本機 mock server）。</summary>
    public static string LlmBaseUrl =>
        (Environment.GetEnvironmentVariable("LLM_SHARE_BASE_URL")
         ?? Current.LlmBaseUrl).TrimEnd('/');

    /// <summary>記錄最近開啟（去重、新的在前、最多 20 筆）並存檔。</summary>
    public static void TouchRecent(string rootId, string relativePath, string name)
    {
        lock (Gate)
        {
            Current.RecentFiles.RemoveAll(
                r => r.RootId == rootId && r.RelativePath == relativePath);
            Current.RecentFiles.Insert(0,
                new RecentFile(rootId, relativePath, name, DateTimeOffset.Now));
            if (Current.RecentFiles.Count > 20)
                Current.RecentFiles.RemoveRange(20, Current.RecentFiles.Count - 20);
        }
        Save();
    }
}
