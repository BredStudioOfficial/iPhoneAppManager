using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using App.Updates;

namespace App.Updater;
public static class Program
{
    [DllImport("user32",CharSet=CharSet.Unicode)]static extern int MessageBox(IntPtr hwnd,string text,string title,uint flags);
    [STAThread] public static void Main(string[] args) {
        try{Run(args).GetAwaiter().GetResult();}catch(Exception e){MessageBox(IntPtr.Zero,"Обновление не завершено. Предыдущая версия сохранена или восстановлена.\n"+(e is System.Security.Cryptography.CryptographicException?"Подпись или SHA-256 не прошли проверку.":"Проверьте журнал обновления в локальной папке данных и повторите запуск программы."),"iPhone App Manager — обновление",0x10);Environment.ExitCode=1;}
    }
    static async Task Run(string[] args) {
        if(args.Length!=4||!int.TryParse(args[2],out var pid)||!long.TryParse(args[3],out var started))throw new InvalidDataException("Аргументы обновления некорректны.");
        var directory=Path.GetFullPath(args[0]);var target=Path.GetFullPath(args[1]);
        var raw=await File.ReadAllBytesAsync(Path.Combine(directory,"update.json"));var sig=await File.ReadAllBytesAsync(Path.Combine(directory,"update.json.sig"));var manifest=ReleaseTrust.Verify(raw,sig);
        var payload=Path.Combine(directory,"payload.zip");await ReleaseTrust.VerifyArchive(payload,manifest,CancellationToken.None);
        var currentVersion=FileVersionInfo.GetVersionInfo(Path.Combine(target,ReleaseManifest.Executable));
        if(ProductVersion.Parse(manifest.Version)<=ProductVersion.Parse(currentVersion.ProductVersion ?? $"{currentVersion.FileMajorPart}.{currentVersion.FileMinorPart}.{currentVersion.FileBuildPart}"))throw new InvalidDataException("Обновление не новее установленной версии.");
        try{using var parent=Process.GetProcessById(pid);if(parent.StartTime.ToUniversalTime().Ticks!=started)throw new InvalidDataException("Процесс программы изменился.");using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(2));await parent.WaitForExitAsync(timeout.Token);}catch(ArgumentException){ /* Parent exited before updater startup. */ }
        var journal=Path.Combine(directory,"transaction.json");
        Process? launched=null;
        try {
            await UpdateTransaction.Apply(payload,target,manifest.Version,journal,async exe=> {
                var marker=Path.Combine(directory,"launch-ok.txt");
                if(File.Exists(marker))File.Delete(marker);
                var start=new ProcessStartInfo(exe){UseShellExecute=false,WorkingDirectory=target};start.ArgumentList.Add("--update-health");start.ArgumentList.Add(marker);
                var process=launched=Process.Start(start)??throw new IOException("Не удалось перезапустить программу.");
                var deadline=DateTime.UtcNow.AddSeconds(40);
                while(DateTime.UtcNow<deadline&&!File.Exists(marker)&&!process.HasExited)await Task.Delay(200);
                if(!File.Exists(marker)||File.ReadAllText(marker).Trim()!=manifest.Version){if(!process.HasExited){process.Kill();await process.WaitForExitAsync();}throw new IOException("Новая версия не подтвердила запуск.");}
            },async()=>{if(launched is {HasExited:false}){launched.Kill();await launched.WaitForExitAsync();}});
            try {
                using var registered=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\{895B1676-0138-44F6-9246-F3CBC8EE913E}_is1",true);
                if(registered?.GetValue("InstallLocation") is string location&&Path.GetFullPath(location).TrimEnd('\\').Equals(target.TrimEnd('\\'),StringComparison.OrdinalIgnoreCase))registered.SetValue("DisplayVersion",manifest.Version);
            }catch(System.Security.SecurityException){}catch(UnauthorizedAccessException){}
        }catch {var old=Path.Combine(target,ReleaseManifest.Executable);if(File.Exists(old))Process.Start(new ProcessStartInfo(old){UseShellExecute=false,WorkingDirectory=target});throw;}
        finally{launched?.Dispose();}
    }
}
