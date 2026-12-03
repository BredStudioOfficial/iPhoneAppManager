using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using App.Core;

namespace App.Infrastructure;

// Windows ConPTY: the helper gets a real TTY, but no visible console is created.
// Secrets travel through the input pipe, never the command line or environment.
public static class ConsoleLogin
{
    [StructLayout(LayoutKind.Sequential)] struct Coord { public short X, Y; public Coord(short x, short y) { X = x; Y = y; } }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Startup
    {
        public int cb; public string? reserved, desktop, title; public int x, y, cx, cy, xc, yc, fill, flags; public short show, reserved2; public IntPtr reservedPtr, input, output, error;
    }
    [StructLayout(LayoutKind.Sequential)] struct StartupEx { public Startup Info; public IntPtr Attributes; }
    [StructLayout(LayoutKind.Sequential)] struct ProcessInfo { public IntPtr Process, Thread; public int ProcessId, ThreadId; }
    [DllImport("kernel32", SetLastError = true)] static extern bool CreatePipe(out IntPtr read, out IntPtr write, IntPtr attributes, int size);
    [DllImport("kernel32")] static extern int CreatePseudoConsole(Coord size, IntPtr input, IntPtr output, uint flags, out IntPtr console);
    [DllImport("kernel32")] static extern void ClosePseudoConsole(IntPtr console);
    [DllImport("kernel32", SetLastError = true)] static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);
    [DllImport("kernel32", SetLastError = true)] static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, IntPtr value, IntPtr size, IntPtr previous, IntPtr returned);
    [DllImport("kernel32")] static extern void DeleteProcThreadAttributeList(IntPtr list);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CreateProcess(string app, StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string cwd, ref StartupEx startup, out ProcessInfo info);
    [DllImport("kernel32")] static extern uint WaitForSingleObject(IntPtr handle, uint ms);
    [DllImport("kernel32")] static extern bool GetExitCodeProcess(IntPtr handle, out uint code);
    [DllImport("kernel32")] static extern bool TerminateProcess(IntPtr handle, uint code);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr handle);
    public static string Quote(string s)
    {
        if (s.Length > 0 && !s.Any(c => char.IsWhiteSpace(c) || c == '\"')) return s;
        return "\"" + Regex.Replace(s, @"(\\*)\""", m => new string('\\', m.Groups[1].Length * 2 + 1) + "\"").TrimEnd('\\') + new string('\\', s.Reverse().TakeWhile(c => c == '\\').Count() * 2) + "\"";
    }
    public static string ReadLoginResult(string terminal)
    {
        var clean = Regex.Replace(terminal, @"\x1B\[[0-?]*[ -/]*[@-~]", "");
        if (clean.Contains("could not save account", StringComparison.OrdinalIgnoreCase)) throw new ManagerException("Не удалось сохранить сессию Apple ID.");
        var end = clean.LastIndexOf('}');
        for (var start = end < 0 ? -1 : clean.LastIndexOf('{', end); start >= 0; start = start == 0 ? -1 : clean.LastIndexOf('{', start - 1))
        {
            try
            {
                using var doc = JsonDocument.Parse(clean[start..(end + 1)].Replace("\r", "").Replace("\n", ""));
                var info = doc.RootElement;
                if (!info.TryGetProperty("success", out var success) || success.ValueKind != JsonValueKind.True) continue;
                var region = StoreService.ResolveAccountRegion(new("", "", ""), info).Region;
                // Only these two non-secret fields may leave the terminal reader.
                return JsonSerializer.Serialize(new { success = true, storefront = region });
            }
            catch (JsonException) { }
        }
        throw new ManagerException("Компонент не подтвердил успешный вход Apple ID.");
    }
    public static async Task<ToolResult> Run(string exe, IEnumerable<string> args, string profile, Func<string, Task<string?>> prompt, CancellationToken ct, IProgress<string>? progress = null)
    {
        IntPtr inputRead = IntPtr.Zero, inputWrite = IntPtr.Zero, outputRead = IntPtr.Zero, outputWrite = IntPtr.Zero, pc = IntPtr.Zero, attributes = IntPtr.Zero, env = IntPtr.Zero;
        progress?.Report("Подготавливаю защищённый вход Apple ID…");
        var pi = new ProcessInfo();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct); limit.CancelAfter(TimeSpan.FromMinutes(5));
        try
        {
            if (!CreatePipe(out inputRead, out inputWrite, IntPtr.Zero, 0) || !CreatePipe(out outputRead, out outputWrite, IntPtr.Zero, 0)) throw new ManagerException("Не удалось создать защищённый канал входа.");
            Marshal.ThrowExceptionForHR(CreatePseudoConsole(new(140, 32), inputRead, outputWrite, 0, out pc));
            IntPtr size = IntPtr.Zero; InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size); attributes = Marshal.AllocHGlobal(size);
            if (!InitializeProcThreadAttributeList(attributes, 1, 0, ref size) || !UpdateProcThreadAttribute(attributes, 0, (IntPtr)0x00020016, pc, (IntPtr)IntPtr.Size, IntPtr.Zero, IntPtr.Zero)) throw new ManagerException("Windows не поддерживает скрытый интерактивный вход. Нужна Windows 10 версии 1809 или новее.");
            var variables = Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>().ToDictionary(x => (string)x.Key, x => x.Value?.ToString() ?? "", StringComparer.OrdinalIgnoreCase);
            variables["USERPROFILE"] = profile; variables["HOME"] = profile; variables["PATH"] = System.IO.Path.GetDirectoryName(exe) + ";" + variables.GetValueOrDefault("PATH", "");
            env = Marshal.StringToHGlobalUni(string.Join('\0', variables.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase).Select(x => x.Key + "=" + x.Value)) + "\0\0");
            // Explicit null standard handles prevent inheriting redirected handles from a test host/launcher.
            // See microsoft/terminal#11276.
            var si = new StartupEx { Info = new() { cb = Marshal.SizeOf<StartupEx>(), flags = 0x100 }, Attributes = attributes };
            var cmd = new StringBuilder(Quote(exe) + " " + string.Join(" ", args.Select(Quote)));
            if (!CreateProcess(exe, cmd, IntPtr.Zero, IntPtr.Zero, false, 0x00080000 | 0x00000400, env, System.IO.Path.GetDirectoryName(exe)!, ref si, out pi)) throw new ManagerException("Не удалось запустить интерактивный компонент Apple ID.");
            CloseHandle(inputRead); inputRead = IntPtr.Zero; CloseHandle(outputWrite); outputWrite = IntPtr.Zero;
            using var input = new FileStream(new SafeFileHandle(inputWrite, true), FileAccess.Write); inputWrite = IntPtr.Zero;
            using var output = new FileStream(new SafeFileHandle(outputRead, true), FileAccess.Read); outputRead = IntPtr.Zero;
            var captured = new StringBuilder(); bool passwordSent = false, codeSent = false;
            using var cancel = limit.Token.Register(() => TerminateProcess(pi.Process, 1));
            var read = Task.Run(async () =>
            {
                using var reader = new StreamReader(output, Encoding.UTF8, false, 4096, true); var buffer = new char[4096];
                try
                {
                    int count;
                    while ((count = await reader.ReadAsync(buffer)) > 0)
                    {
                        if (captured.Length + count > 2 * 1024 * 1024) { TerminateProcess(pi.Process, 1); throw new ManagerException("Ответ входа превысил допустимый размер."); }
                        captured.Append(buffer, 0, count);
                        var tailStart = Math.Max(0, captured.Length - 8192);
                        var text = Regex.Replace(captured.ToString(tailStart, captured.Length - tailStart), @"\x1B\[[0-?]*[ -/]*[@-~]", "");
                        string? question = null;
                        if (!passwordSent && text.Contains("Enter password:", StringComparison.OrdinalIgnoreCase)) { passwordSent = true; question = "Пароль Apple ID"; }
                        else if (!codeSent && text.Contains("Enter 2FA code:", StringComparison.OrdinalIgnoreCase)) { codeSent = true; question = "Код двухфакторной аутентификации"; }
                        if (question != null)
                        {
                            progress?.Report(question == "Пароль Apple ID" ? "Введите пароль Apple ID." : "Apple запросила код 2FA. Подтвердите вход на доверенном устройстве.");
                            var secret = await prompt(question).WaitAsync(limit.Token);
                            if (secret is null) { TerminateProcess(pi.Process, 1); throw new OperationCanceledException(); }
                            if (secret.Contains('\r') || secret.Contains('\n') || secret.Any(c => char.IsControl(c))) throw new ManagerException("Недопустимый символ в данных входа.");
                            var bytes = Encoding.UTF8.GetBytes(secret + "\r");
                            try { await input.WriteAsync(bytes, limit.Token); await input.FlushAsync(limit.Token); } finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes); }
                            progress?.Report(question == "Пароль Apple ID" ? "Данные переданы компоненту Apple. Ожидаю запрос 2FA…" : "Код передан Apple. Ожидаю подтверждение входа…");
                        }
                    }
                }
                catch (IOException) { /* ConPTY pipe closes when the process exits. */ }
                catch { TerminateProcess(pi.Process, 1); throw; }
            });
            await Task.Run(() => WaitForSingleObject(pi.Process, uint.MaxValue)); GetExitCodeProcess(pi.Process, out var exit);
            ClosePseudoConsole(pc); pc = IntPtr.Zero;
            await read; limit.Token.ThrowIfCancellationRequested();
            // Return only a classification; the terminal transcript can echo the 2FA code.
            var raw = captured.ToString();
            if (exit != 0) return new((int)exit, SafeLog.ToolError(raw));
            var result = ReadLoginResult(raw);
            progress?.Report("Apple подтвердила вход. Сохраняю аккаунт…");
            return new(0, result);
        }
        finally
        {
            if (pi.Process != IntPtr.Zero) { TerminateProcess(pi.Process, 1); CloseHandle(pi.Process); }
            if (pi.Thread != IntPtr.Zero) CloseHandle(pi.Thread);
            if (pc != IntPtr.Zero) ClosePseudoConsole(pc);
            if (attributes != IntPtr.Zero) { DeleteProcThreadAttributeList(attributes); Marshal.FreeHGlobal(attributes); }
            if (env != IntPtr.Zero) Marshal.FreeHGlobal(env);
            foreach (var h in new[] { inputRead, inputWrite, outputRead, outputWrite }) if (h != IntPtr.Zero) CloseHandle(h);
        }
    }
}
