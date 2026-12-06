using System.Text.Json;
internal record ReplacementJournal(string Original,string Destination,string Backup,string OriginalHash,string InstalledHash,string State,DateTimeOffset Time);
internal static class AudioReplacement
{
    private static readonly StringComparison PathComparison=OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal;
    private static readonly SemaphoreSlim Gate=new(1,1);
    internal static async Task<ReplacementJournal> Apply(QualityMetrics original,QualityMetrics candidate,string folder,bool preserveMetadata)
    {
        await Gate.WaitAsync();
        try
        {
            string source=Path.GetFullPath(original.Path),winner=Path.GetFullPath(candidate.Path);
            if(source.Equals(winner,PathComparison))throw new IOException("Original and candidate are the same file.");
            if(await FileIdentity.Sha256Async(source)!=original.Hash||await FileIdentity.Sha256Async(winner)!=candidate.Hash)throw new IOException("Audio changed since analysis. Analyze again before replacement.");
            string destination=Path.ChangeExtension(source,Path.GetExtension(winner));
            if(!destination.Equals(source,PathComparison)&&File.Exists(destination))throw new IOException("Replacement path already exists; nothing changed.");
            string id=Guid.NewGuid().ToString("N"),backup=Path.Combine(Path.GetDirectoryName(source)!,".groove-backups",id+Path.GetExtension(source));
            Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
            string prepared=Path.Combine(Path.GetDirectoryName(source)!,".groove-prepared-"+id+Path.GetExtension(winner));
            string journalPath=Path.Combine(folder,"replacement.json");
            if(File.Exists(journalPath))throw new IOException("This comparison already has a replacement journal; undo it before applying again.");
            try
            {
                File.Copy(winner,prepared,false);
                if(preserveMetadata)
                {
                    using var src=TagLib.File.Create(source);using var dst=TagLib.File.Create(prepared);
                    if(!string.IsNullOrWhiteSpace(src.Tag.MusicBrainzTrackId)&&!string.IsNullOrWhiteSpace(dst.Tag.MusicBrainzTrackId)&&src.Tag.MusicBrainzTrackId!=dst.Tag.MusicBrainzTrackId)
                        throw new IOException("Recording identifiers conflict. Review metadata before preserving original tags.");
                    src.Tag.CopyTo(dst.Tag,true);
                    // Gain tags depend on the actual audio and album context. Do not copy stale values.
                    dst.Tag.ReplayGainTrackGain=double.NaN;dst.Tag.ReplayGainTrackPeak=double.NaN;dst.Tag.ReplayGainAlbumGain=double.NaN;dst.Tag.ReplayGainAlbumPeak=double.NaN;
                    dst.Save();
                }
                if(await AudioIdentity.CalculateAsync(prepared)!=candidate.AudioIdentity)throw new IOException("Prepared audio failed identity validation.");
                File.Copy(source,backup,false);
                if(await FileIdentity.Sha256Async(backup)!=original.Hash)throw new IOException("Backup verification failed.");
                var journal=new ReplacementJournal(source,destination,backup,original.Hash,await FileIdentity.Sha256Async(prepared),"prepared",DateTimeOffset.Now);
                await Write(journalPath,journal);
                // Recheck immediately before changing the library. Never overwrite an unrelated destination.
                if(await FileIdentity.Sha256Async(source)!=original.Hash)throw new IOException("Original changed during preparation.");
                if(destination.Equals(source,PathComparison))File.Move(prepared,source,true);
                else { File.Move(prepared,destination,false);File.Delete(source); }
                journal=journal with{State="applied"};await Write(journalPath,journal);return journal;
            }
            finally{if(File.Exists(prepared))File.Delete(prepared);}
        }
        finally{Gate.Release();}
    }
    internal static async Task<ReplacementJournal> Undo(string folder)
    {
        await Gate.WaitAsync();
        try
        {
            string file=Path.Combine(folder,"replacement.json");var j=JsonSerializer.Deserialize<ReplacementJournal>(await File.ReadAllTextAsync(file),QualityAnalysis.Json)??throw new IOException("Invalid journal");
            if(j.State is not ("applied" or "prepared"))throw new IOException("Replacement is already undone.");
            if(await FileIdentity.Sha256Async(j.Backup)!=j.OriginalHash)throw new IOException("Backup changed; undo refused.");
            bool same=j.Original.Equals(j.Destination,PathComparison);
            if(j.State=="prepared"&&File.Exists(j.Original)&&await FileIdentity.Sha256Async(j.Original)==j.OriginalHash&&(same||!File.Exists(j.Destination)))
            {j=j with{State="undone"};await Write(file,j);return j;}
            if(File.Exists(j.Destination)&&await FileIdentity.Sha256Async(j.Destination)!=j.InstalledHash)throw new IOException("Installed file changed; undo refused.");
            if(!same&&File.Exists(j.Original)&&await FileIdentity.Sha256Async(j.Original)!=j.OriginalHash)throw new IOException("Original path now contains another file.");
            string temp=j.Original+".restore-"+Guid.NewGuid().ToString("N");File.Copy(j.Backup,temp,false);File.Move(temp,j.Original,true);
            if(!same&&File.Exists(j.Destination))File.Delete(j.Destination);
            j=j with{State="undone"};await Write(file,j);return j;
        }
        finally{Gate.Release();}
    }
    private static async Task Write(string file,ReplacementJournal j){string temp=file+".tmp";await File.WriteAllTextAsync(temp,JsonSerializer.Serialize(j,QualityAnalysis.Json));File.Move(temp,file,true);}
}
