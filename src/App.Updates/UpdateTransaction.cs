using System.Diagnostics;
using System.Text.Json;

namespace App.Updates;

public sealed record UpdateJournal(string Target,string Backup,string Staging,string Version,string State);
public static class UpdateTransaction
{
    static void Write(string file,UpdateJournal journal){var temp=file+".tmp";File.WriteAllText(temp,JsonSerializer.Serialize(journal));File.Move(temp,file,true);}
    public static void Restore(string journalFile) {
        var journal=JsonSerializer.Deserialize<UpdateJournal>(File.ReadAllText(journalFile))??throw new InvalidDataException("Нет журнала обновления.");
        ValidatePaths(journal);
        if(journal.State=="Committed"||!Directory.Exists(journal.Backup))return;
        if(Directory.Exists(journal.Target))Directory.Move(journal.Target,journal.Target+".failed-"+Guid.NewGuid().ToString("N"));
        Directory.Move(journal.Backup,journal.Target);Write(journalFile,journal with{State="RolledBack"});
    }
    static void ValidatePaths(UpdateJournal j) {
        var target=Path.GetFullPath(j.Target);var parent=Path.GetDirectoryName(target)??throw new InvalidDataException("Недопустимая папка установки.");
        if(target==Path.GetPathRoot(target)||!Path.GetFullPath(j.Backup).StartsWith(target+".backup-",StringComparison.OrdinalIgnoreCase)||!Path.GetFullPath(j.Staging).StartsWith(target+".staging-",StringComparison.OrdinalIgnoreCase)||Path.GetDirectoryName(j.Backup)!=parent||Path.GetDirectoryName(j.Staging)!=parent)throw new InvalidDataException("Некорректные пути отката.");
    }
    public static async Task Apply(string payload,string target,string version,string journalFile,Func<string,Task> validateLaunch,Func<Task>? beforeRollback=null) {
        target=Path.GetFullPath(target).TrimEnd(Path.DirectorySeparatorChar);if(!File.Exists(Path.Combine(target,ReleaseManifest.Executable)))throw new InvalidDataException("Целевая папка не содержит программу.");
        if(Path.GetFullPath(payload).StartsWith(target+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Загрузка должна находиться вне папки программы.");
        var suffix=Guid.NewGuid().ToString("N");var stage=target+".staging-"+suffix;var backup=target+".backup-"+suffix;
        var journal=new UpdateJournal(target,backup,stage,version,"Preparing");ValidatePaths(journal);Write(journalFile,journal);
        bool moved=false;
        try {
            ReleaseTrust.Extract(payload,stage);
            // Preserve files outside the signed payload, including installer metadata and custom IPA folders.
            foreach(var file in Directory.EnumerateFiles(target,"*",new EnumerationOptions{RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint})) {
                var destination=Path.Combine(stage,Path.GetRelativePath(target,file));
                if(File.Exists(destination))continue;Directory.CreateDirectory(Path.GetDirectoryName(destination)!);File.Copy(file,destination);
            }
            Write(journalFile,journal with{State="Prepared"});
            Directory.Move(target,backup);moved=true;Write(journalFile,journal with{State="BackedUp"});
            Directory.Move(stage,target);Write(journalFile,journal with{State="Installed"});
            await validateLaunch(Path.Combine(target,ReleaseManifest.Executable));
            Write(journalFile,journal with{State="Committed"});
            // Retain one recoverable backup; it is deliberately not deleted as part of the transaction.
        }catch {
            if(beforeRollback!=null)await beforeRollback();
            if(moved&&Directory.Exists(backup))Restore(journalFile);
            throw;
        }finally{if(Directory.Exists(stage))Directory.Delete(stage,true);}
    }
}
