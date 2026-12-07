using System.Text.Json;
internal record ReplacementJournal(string Original,string Destination,string Backup,string OriginalHash,string InstalledHash,string State,DateTimeOffset Time);
internal static class AudioReplacement
{
    private static readonly StringComparison PathComparison=OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal;
    private static readonly SemaphoreSlim Gate=new(1,1);
    internal static async Task<ReplacementJournal> Apply(QualityMetrics original,QualityMetrics candidate,string folder,bool preserveMetadata,bool allowConflictingIds=false,string? backupDirectory=null)
    {
        await Gate.WaitAsync();
        try
        {
            string source=Path.GetFullPath(original.Path),winner=Path.GetFullPath(candidate.Path);
            if(source.Equals(winner,PathComparison))throw new IOException("Original and candidate are the same file.");
            if(await FileIdentity.Sha256Async(source)!=original.Hash||await FileIdentity.Sha256Async(winner)!=candidate.Hash)throw new IOException("Audio changed since analysis. Analyze again before replacement.");
            string destination=Path.ChangeExtension(source,Path.GetExtension(winner));
            if(!destination.Equals(source,PathComparison)&&File.Exists(destination))throw new IOException("Replacement path already exists; nothing changed.");
            string id=Guid.NewGuid().ToString("N"),backupDir=!string.IsNullOrWhiteSpace(backupDirectory)?backupDirectory:Path.Combine(Path.GetDirectoryName(source)!,".groove-backups");
            Directory.CreateDirectory(backupDir);
            string baseName=Path.GetFileNameWithoutExtension(source),ext=Path.GetExtension(source);
            string backup=Path.Combine(backupDir,baseName+ext);
            if(File.Exists(backup))
            {
                var ts=DateTime.UtcNow;
                do { backup=Path.Combine(backupDir,$"{baseName} ({ts:yyyy-MM-ddTHH-mm-ss.fffZ}){ext}"); ts=ts.AddMilliseconds(1); } while(File.Exists(backup));
            }
            Directory.CreateDirectory(folder);
            string prepared=Path.Combine(folder,".groove-prepared-"+id+Path.GetExtension(winner));
            string journalPath=Path.Combine(folder,"replacement.json");
            if(File.Exists(journalPath))throw new IOException("This comparison already has a replacement journal; undo it before applying again.");
            try
            {
                File.Copy(winner,prepared,false);
                if(preserveMetadata)
                {
                    using var src=TagLib.File.Create(source);using var dst=TagLib.File.Create(prepared);
                    if(!allowConflictingIds&&!string.IsNullOrWhiteSpace(src.Tag.MusicBrainzTrackId)&&!string.IsNullOrWhiteSpace(dst.Tag.MusicBrainzTrackId)&&src.Tag.MusicBrainzTrackId!=dst.Tag.MusicBrainzTrackId)
                        throw new IOException("Recording identifiers conflict. Review metadata before preserving original tags.");
                    src.Tag.CopyTo(dst.Tag,true);
                    if(src.Tag.Pictures is {Length: > 0})dst.Tag.Pictures=src.Tag.Pictures;
                    CopyCustomTags(src,dst);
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
            finally
            {
                for(int attempt=0;attempt<4&&File.Exists(prepared);attempt++)
                {
                    try{File.Delete(prepared);break;}
                    catch(IOException){if(attempt<3)await Task.Delay(120);}
                    catch(UnauthorizedAccessException){break;}
                }
            }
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
    private static void CopyCustomTags(TagLib.File src,TagLib.File dst)
    {
        var custom=new Dictionary<string,string[]>(StringComparer.OrdinalIgnoreCase);
        static bool IsSkipped(string k)=>string.IsNullOrWhiteSpace(k)||k.StartsWith("REPLAYGAIN_",StringComparison.OrdinalIgnoreCase)||k.Equals("ACOUSTID FINGERPRINT",StringComparison.OrdinalIgnoreCase)||k.Equals("ACOUSTID_FINGERPRINT",StringComparison.OrdinalIgnoreCase);
        if(src.GetTag(TagLib.TagTypes.Id3v2) is TagLib.Id3v2.Tag srcId3)
        {
            foreach(var frame in srcId3.GetFrames<TagLib.Id3v2.UserTextInformationFrame>())
                if(!IsSkipped(frame.Description)&&frame.Text is {Length: > 0})custom[frame.Description]=frame.Text;
            foreach(var (frameId,xiphName) in new[]{("TDOR","ORIGINALDATE"),("TMED","MEDIA"),("TCMP","COMPILATION"),("TSOP","ARTISTSORT"),("TSO2","ALBUMARTISTSORT"),("TSRC","ISRC"),("TPUB","ORGANIZATION")})
            {
                var f=TagLib.Id3v2.TextInformationFrame.Get(srcId3,frameId,false);
                if(f?.Text is {Length: > 0})custom[xiphName]=f.Text;
            }
        }
        if(src.GetTag(TagLib.TagTypes.Xiph) is TagLib.Ogg.XiphComment srcXiph)
        {
            var standard=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"TITLE","ARTIST","ALBUM","ALBUMARTIST","DATE","YEAR","TRACKNUMBER","TRACKTOTAL","DISCNUMBER","DISCTOTAL","GENRE","COMMENT","DESCRIPTION","LYRICS","COMPOSER","CONDUCTOR","COPYRIGHT"};
            foreach(string key in srcXiph)
            {
                if(IsSkipped(key)||standard.Contains(key))continue;
                var vals=srcXiph.GetField(key);
                if(vals is {Length: > 0})custom[key]=vals;
            }
        }
        if(src.GetTag(TagLib.TagTypes.Ape) is TagLib.Ape.Tag srcApe)
        {
            foreach(string key in srcApe)
            {
                if(IsSkipped(key))continue;
                var item=srcApe.GetItem(key);
                if(item?.ToStringArray() is {Length: > 0} vals)custom[key]=vals;
            }
        }
        if(dst.GetTag(TagLib.TagTypes.Xiph) is TagLib.Ogg.XiphComment dstXiph)
        {
            foreach(string key in dstXiph.ToArray())if(key.StartsWith("REPLAYGAIN_",StringComparison.OrdinalIgnoreCase))dstXiph.RemoveField(key);
            foreach(var (key,vals) in custom)dstXiph.SetField(key.ToUpperInvariant().Replace(' ','_'),vals);
        }
        else if(dst.GetTag(TagLib.TagTypes.Id3v2) is TagLib.Id3v2.Tag dstId3)
        {
            foreach(var f in dstId3.GetFrames<TagLib.Id3v2.UserTextInformationFrame>().ToArray())
                if(f.Description?.StartsWith("REPLAYGAIN_",StringComparison.OrdinalIgnoreCase)==true)dstId3.RemoveFrame(f);
            foreach(var (key,vals) in custom)
            {
                var frame=TagLib.Id3v2.UserTextInformationFrame.Get(dstId3,key,true);
                frame.Text=vals;
            }
        }
    }
    private static async Task Write(string file,ReplacementJournal j){string temp=file+".tmp";await File.WriteAllTextAsync(temp,JsonSerializer.Serialize(j,QualityAnalysis.Json));File.Move(temp,file,true);}
}
