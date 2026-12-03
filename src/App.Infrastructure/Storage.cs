using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using App.Core;
using Microsoft.Data.Sqlite;

namespace App.Infrastructure;

public sealed class Repository : IDisposable
{
    readonly SqliteConnection db;
    public string Root { get; }
    public Repository(string? root = null)
    {
        Root = root ?? Environment.GetEnvironmentVariable("IPHONE_APP_MANAGER_DATA") ?? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "iPhoneAppManager");
        Directory.CreateDirectory(Root); db = new($"Data Source={System.IO.Path.Combine(Root, "library.db")};Pooling=False"); db.Open();
        using var c = db.CreateCommand(); c.CommandText = "PRAGMA journal_mode=WAL; CREATE TABLE IF NOT EXISTS state (key TEXT PRIMARY KEY, value TEXT NOT NULL);"; c.ExecuteNonQuery();
    }
    public T Read<T>(string key, T fallback) { using var c = db.CreateCommand(); c.CommandText = "SELECT value FROM state WHERE key=$key"; c.Parameters.AddWithValue("$key", key); var v = c.ExecuteScalar() as string; return v is null ? fallback : JsonSerializer.Deserialize<T>(v) ?? fallback; }
    public void Write<T>(string key, T value) { using var c = db.CreateCommand(); c.CommandText = "INSERT INTO state VALUES($key,$value) ON CONFLICT(key) DO UPDATE SET value=excluded.value"; c.Parameters.AddWithValue("$key", key); c.Parameters.AddWithValue("$value", JsonSerializer.Serialize(value)); c.ExecuteNonQuery(); }
    public void Delete(string key) { using var c = db.CreateCommand(); c.CommandText = "DELETE FROM state WHERE key=$key"; c.Parameters.AddWithValue("$key", key); c.ExecuteNonQuery(); }
    public void Dispose() => db.Dispose();
}
public sealed class SecretStore : ISecretStore
{
    // The entire native session, including cookies, is protected for the current Windows user.
    public void Seal(string directory)
    {
        if (!Directory.Exists(directory)) return;
        foreach (var file in Directory.GetFiles(directory, "*", SearchOption.AllDirectories).Where(p => !p.EndsWith(".dpapi")))
        {
            var raw = File.ReadAllBytes(file);
            try { var encrypted = ProtectedData.Protect(raw, null, DataProtectionScope.CurrentUser); var temp = file + ".dpapi.new"; File.WriteAllBytes(temp, encrypted); File.Move(temp, file + ".dpapi", true); File.Delete(file); }
            finally { CryptographicOperations.ZeroMemory(raw); }
        }
    }
    public void Unseal(string directory)
    {
        Directory.CreateDirectory(directory);
        foreach (var file in Directory.GetFiles(directory, "*.dpapi", SearchOption.AllDirectories))
        {
            var raw = ProtectedData.Unprotect(File.ReadAllBytes(file), null, DataProtectionScope.CurrentUser);
            try { File.WriteAllBytes(file[..^6], raw); } finally { CryptographicOperations.ZeroMemory(raw); }
        }
    }
}
public static class SafeLog
{
    public static string Describe(Exception e) => e is ManagerException ? e.Message : e is OperationCanceledException ? "Операция отменена." : $"Ошибка {e.GetType().Name}. Повторите действие или проверьте компоненты.";
    public static void Append(string root, string text) => File.AppendAllText(System.IO.Path.Combine(root, "events.log"), $"{DateTimeOffset.Now:O} {text}{Environment.NewLine}");
    public static string ToolError(string text)
    {
        var s = text.ToLowerInvariant();
        if (s.Contains("2fa") || s.Contains("two-factor")) return "Apple запросила код 2FA. Повторите вход с кодом с доверенного устройства.";
        if (s.Contains("trust") || s.Contains("lockdown") || s.Contains("pair") || s.Contains("password protected")) return "Разблокируйте iPhone, подтвердите «Доверять» и повторите подключение.";
        if (s.Contains("license") || s.Contains("not purchased") || s.Contains("fairplay") || s.Contains("applicationverificationfailed") || s.Contains("0xe8008015")) return "Apple отклонила лицензию или подпись приложения. Проверьте право выбранного Apple ID; устройство может потребовать авторизацию этого аккаунта для покупок.";
        if (s.Contains("space") || s.Contains("storage")) return "Недостаточно свободной памяти. Освободите место и повторите.";
        if (s.Contains("minimumos") || s.Contains("osversion")) return "Приложению нужна другая версия iOS.";
        if (s.Contains("not logged") || s.Contains("expired") || s.Contains("401")) return "Сессия Apple ID отсутствует или истекла. Выполните вход заново.";
        if (s.Contains("not available") || s.Contains("not found") || s.Contains("404")) return "Apple не предоставила приложение. Проверьте регион и историю приобретений; удалённое приложение может быть недоступно для повторной загрузки.";
        if (s.Contains("login") || s.Contains("password") || s.Contains("credentials")) return "Apple отклонила вход. Проверьте данные и актуальность компонента ipatool. Автоматический повтор входа не выполняется.";
        if (s.Contains("resolve") || s.Contains("network") || s.Contains("connect") || s.Contains("tls")) return "Не удалось установить соединение. Проверьте USB, службу Apple и доступ к сети.";
        return "Внешний компонент завершился с ошибкой. Проверьте подключение, лицензию Apple и диагностику компонентов. Сырой ответ скрыт, поскольку может содержать персональные данные.";
    }
}
