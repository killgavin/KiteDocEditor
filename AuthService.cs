// ============================================================
// AuthService.cs：存取密碼（PBKDF2 雜湊）、登入工作階段、登入限速
// ------------------------------------------------------------
// P1-01：工具自己的密碼，與 Windows 密碼無關。
//   - 密碼只存 PBKDF2 雜湊（隨機鹽、迭代次數寫在雜湊字串裡），不存明文。
//   - 登入成功發隨機 session token 放 HttpOnly cookie（JS 讀不到），
//     SameSite=Strict 防跨站請求夾帶；HTTPS 時加 Secure。
//   - 登入失敗限速：同一來源 10 分鐘內失敗 5 次，之後擋 10 分鐘。
// VB.NET 對照：Rfc2898DeriveBytes、RandomNumberGenerator 在 VB 也能用，
//              寫法幾乎相同；差別在 C# 的 using 陳述式與字串插值。
// ============================================================

using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace KiteDocEditor;

public static class AuthService
{
    public const string CookieName = "kite_doc_session";

    // PBKDF2 迭代次數：OWASP 對 PBKDF2-HMAC-SHA256 的建議值約 600,000。
    // 個人工具登入不頻繁，這個成本（約零點幾秒）可以接受。
    private const int Iterations = 600_000;
    private const int SaltBytes = 16;
    private const int HashBytes = 32;

    // session 效期：7 天（每台裝置輸入一次記住；過期重新登入）。
    private static readonly TimeSpan SessionLifetime = TimeSpan.FromDays(7);

    // 工作階段暫存（記憶體）：token -> 到期時間。服務重啟後全部失效，需重新登入。
    private static readonly ConcurrentDictionary<string, DateTimeOffset> Sessions = new();

    // 登入失敗紀錄：來源 IP -> 失敗時間清單（限速用）。
    private static readonly ConcurrentDictionary<string, List<DateTimeOffset>> Failures = new();
    private const int MaxFailures = 5;
    private static readonly TimeSpan FailureWindow = TimeSpan.FromMinutes(10);

    /// <summary>是否已設定密碼（未設定時前端走首次設定流程）。</summary>
    public static bool PasswordIsSet => SettingsStore.Current.PasswordHash is not null;

    /// <summary>
    /// 首次設定密碼。只在尚未設定時允許，避免別人搶先改掉。
    /// 回傳錯誤訊息，成功回傳 null。
    /// </summary>
    public static string? SetupPassword(string password)
    {
        if (PasswordIsSet) return "密碼已設定，不能重複設定。";
        if (password.Length < 8) return "密碼至少 8 個字元。";
        SettingsStore.Current.PasswordHash = HashPassword(password);
        SettingsStore.Save();
        return null;
    }

    /// <summary>
    /// 修改密碼：驗證目前密碼、新密碼長度與兩次一致後更新雜湊並存檔。
    /// 成功後其他既有 session 全部失效，只保留 keepToken 這個 session，
    /// 避免改密碼後舊登入（例如遺失的裝置）還能繼續用。
    /// 目前密碼錯誤也計入登入限速，避免已登入畫面被拿來猜密碼。
    /// 回傳錯誤訊息，成功回傳 null。
    /// </summary>
    public static string? ChangePassword(
        string currentPassword, string newPassword, string newPassword2,
        string? keepToken, string sourceIp)
    {
        if (!PasswordIsSet) return "尚未設定密碼，請先完成首次設定。";
        if (IsRateLimited(sourceIp))
            return "嘗試次數過多，請 10 分鐘後再試。";
        if (!VerifyPassword(currentPassword))
        {
            RecordFailure(sourceIp);
            return "目前密碼不正確，未變更。";
        }
        if (newPassword.Length < 8) return "新密碼至少 8 個字元。";
        if (newPassword != newPassword2) return "兩次輸入的新密碼不一致。";

        SettingsStore.Current.PasswordHash = HashPassword(newPassword);
        SettingsStore.Save();

        // 清掉其他 session，保留目前這個（session 都在記憶體字典裡）。
        foreach (var token in Sessions.Keys)
        {
            if (token != keepToken)
                Sessions.TryRemove(token, out _);
        }
        Failures.TryRemove(sourceIp, out _);
        return null;
    }

    /// <summary>PBKDF2 雜湊。格式：pbkdf2-sha256$迭代次數$鹽(base64)$雜湊(base64)。</summary>
    private static string HashPassword(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var hash = Rfc2898DeriveBytes.Pbkdf2(
            password, salt, Iterations, HashAlgorithmName.SHA256, HashBytes);
        return $"pbkdf2-sha256${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    /// <summary>驗證密碼（固定時間比對，避免用回應時間猜測）。</summary>
    public static bool VerifyPassword(string password)
    {
        var stored = SettingsStore.Current.PasswordHash;
        if (stored is null) return false;
        var parts = stored.Split('$');
        if (parts.Length != 4 || parts[0] != "pbkdf2-sha256") return false;
        if (!int.TryParse(parts[1], out var iterations)) return false;

        byte[] salt, expected;
        try
        {
            salt = Convert.FromBase64String(parts[2]);
            expected = Convert.FromBase64String(parts[3]);
        }
        catch (FormatException)
        {
            return false;
        }

        var actual = Rfc2898DeriveBytes.Pbkdf2(
            password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
        // FixedTimeEquals：不管第幾個位元組不同都花一樣時間，防 timing attack。
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    /// <summary>
    /// 嘗試登入。回傳 (結果, session token)：
    /// 結果 "ok" / "bad-password" / "rate-limited" / "not-set"。
    /// </summary>
    public static (string Result, string? Token) TryLogin(string password, string sourceIp)
    {
        if (!PasswordIsSet) return ("not-set", null);
        if (IsRateLimited(sourceIp)) return ("rate-limited", null);

        if (!VerifyPassword(password))
        {
            RecordFailure(sourceIp);
            return ("bad-password", null);
        }

        Failures.TryRemove(sourceIp, out _);
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');
        Sessions[token] = DateTimeOffset.Now + SessionLifetime;
        return ("ok", token);
    }

    /// <summary>檢查 cookie 裡的 session token 是否有效（過期自動清除）。</summary>
    public static bool IsAuthenticated(string? token)
    {
        if (string.IsNullOrEmpty(token)) return false;
        if (!Sessions.TryGetValue(token, out var expiry)) return false;
        if (expiry <= DateTimeOffset.Now)
        {
            Sessions.TryRemove(token, out _);
            return false;
        }
        return true;
    }

    /// <summary>登出：讓這個 session 立即失效。</summary>
    public static void Logout(string? token)
    {
        if (!string.IsNullOrEmpty(token))
            Sessions.TryRemove(token, out _);
    }

    private static bool IsRateLimited(string sourceIp)
    {
        if (!Failures.TryGetValue(sourceIp, out var list)) return false;
        lock (list)
        {
            Prune(list);
            return list.Count >= MaxFailures;
        }
    }

    private static void RecordFailure(string sourceIp)
    {
        var list = Failures.GetOrAdd(sourceIp, _ => new List<DateTimeOffset>());
        lock (list)
        {
            Prune(list);
            list.Add(DateTimeOffset.Now);
        }
    }

    /// <summary>移除超出限速時間窗的舊失敗紀錄。</summary>
    private static void Prune(List<DateTimeOffset> list)
    {
        var cutoff = DateTimeOffset.Now - FailureWindow;
        list.RemoveAll(t => t < cutoff);
    }

    /// <summary>cookie 設定（HttpOnly＋SameSite=Strict；HTTPS 時加 Secure）。</summary>
    public static CookieOptions CookieOptions(bool isHttps) => new()
    {
        HttpOnly = true,
        SameSite = SameSiteMode.Strict,
        Secure = isHttps,
        Path = "/",
        MaxAge = SessionLifetime,
    };
}
