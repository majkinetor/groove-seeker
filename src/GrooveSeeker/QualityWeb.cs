using System.Collections.Concurrent;
using System.Text.Json;
internal record ComparisonRequest(string SessionId,string? Original,string[] Candidates,bool Automatic=false,bool PreserveMetadata=true);
internal record DecisionRequest(int Candidate,bool PreserveMetadata,bool Automatic=false);
internal record LaneNoteRequest(int Lane,double OffsetMs,string Note);
internal record WinnerRequest(int? Winner,bool Auto=false,string? Why=null,bool Collect=false);
internal class ComparisonLane
{
    public string Path {get;set;}="";public bool Original {get;set;}public double? MatchedLufs{get;set;}public double? SharedStart{get;set;}public double? SharedDuration{get;set;}public QualityMetrics? Metrics{get;set;}public AudioAlignment? Alignment{get;set;}public FingerprintComparison.Evidence? Fingerprint{get;set;}public string? Error{get;set;}public double OffsetMs{get;set;}public string Note{get;set;}="";public bool Removed=>!string.IsNullOrEmpty(Path)&&!File.Exists(Path);
}
internal class ComparisonJob
{
    public string Id{get;set;}="";public string SessionId{get;set;}="";public string State{get;set;}="queued";public string Progress{get;set;}="Queued";public string? SnapshotDirectory{get;set;}public List<ComparisonLane> Lanes{get;set;}=[];public List<string> Log{get;set;}=[];public bool Automatic{get;set;}public bool PreserveMetadata{get;set;}=true;public string Outcome{get;set;}="Review required";public int? Winner{get;set;}public string? WinnerMovedFrom{get;set;}public bool WinnerAuto{get;set;}public string? WinnerWhy{get;set;}
}
internal static class QualityWeb
{
    private static readonly ConcurrentDictionary<string,CancellationTokenSource> Cancellations=new();
    private static readonly SemaphoreSlim CreationGate=new(1,1);
    private static readonly SemaphoreSlim Workers=new(2,2);
    private static readonly SemaphoreSlim LaneWorkers=new(4,4);
    private static readonly ConcurrentDictionary<string,SemaphoreSlim> Locks=new();
    private static readonly ConcurrentDictionary<string,SemaphoreSlim> SaveLocks=new();
    private static readonly ConcurrentDictionary<string,string> ComparisonFolders=new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string,(DateTime Stamp,ComparisonJob Job)> ListCache=new(StringComparer.OrdinalIgnoreCase);
    public static void ClearCache()=>ComparisonFolders.Clear();
    public static void Map(WebApplication app,string token,Func<string> getSessionsRoot,Func<string,string?> findSessionFolder)
    {
        bool Auth(HttpContext c)=>c.Request.Headers["X-Groove-Token"]==token && (string.IsNullOrEmpty(c.Request.Headers.Origin)||c.Request.Headers.Origin==$"{c.Request.Scheme}://{c.Request.Host.Value}");
        string? TryFindFolder(string id)
        {
            if(!Guid.TryParseExact(id,"N",out _))throw new ArgumentException("Invalid comparison ID");
            if(ComparisonFolders.TryGetValue(id,out var cached))
            {
                if(Directory.Exists(cached))return cached;
                ComparisonFolders.TryRemove(id,out _);
            }
            string sessionsRoot=getSessionsRoot();
            if(Directory.Exists(sessionsRoot))
            {
                foreach(string sessionDir in Directory.EnumerateDirectories(sessionsRoot))
                {
                    string candidate=Path.Combine(sessionDir,"quality",id);
                    if(File.Exists(Path.Combine(candidate,"comparison.json")))
                    {
                        ComparisonFolders[id]=candidate;
                        return candidate;
                    }
                }
            }
            return null;
        }
        string Folder(string id)=>TryFindFolder(id)??throw new IOException("Comparison not found");
        var previewLocks=new System.Collections.Concurrent.ConcurrentDictionary<string,SemaphoreSlim>();
        // Rebuilds a trimmed listening preview from the lane's source file when that file still exists.
        async Task<bool> EnsurePreview(string id,int lane,string laneDir)
        {
            string flac=Path.Combine(laneDir,"preview.flac");
            if(File.Exists(flac)||File.Exists(Path.Combine(laneDir,"preview.wav")))return true;
            var gate=previewLocks.GetOrAdd(laneDir,_=>new SemaphoreSlim(1,1));await gate.WaitAsync();
            try
            {
                if(File.Exists(flac))return true;
                var job=JsonSerializer.Deserialize<ComparisonJob>(await File.ReadAllTextAsync(Path.Combine(Folder(id),"comparison.json")),QualityAnalysis.Json);
                if(job is null||lane>=job.Lanes.Count||!File.Exists(job.Lanes[lane].Path))return false;
                Directory.CreateDirectory(laneDir);string temp=Path.Combine(laneDir,"preview.tmp.flac");
                await QualityAnalysis.Ffmpeg("-v","error","-nostdin","-y","-i",job.Lanes[lane].Path,"-map","0:a:0","-vn","-ac","2","-ar","48000","-c:a","flac","-compression_level","4",temp);
                File.Move(temp,flac,true);AppLog.Write($"quality event=preview-rebuilt comparison={id} lane={lane}");return true;
            }
            catch(Exception e)when(e is IOException or JsonException or InvalidOperationException or UnauthorizedAccessException){AppLog.Write($"quality event=preview-rebuild-failed comparison={id} lane={lane} error={e.Message}");return false;}
            finally{gate.Release();}
        }
        async Task<ComparisonJob> Load(string id)=>JsonSerializer.Deserialize<ComparisonJob>(await File.ReadAllTextAsync(Path.Combine(Folder(id),"comparison.json")),QualityAnalysis.Json)??throw new IOException("Missing comparison");
        async Task Save(ComparisonJob job)
        {
            var saveGate=SaveLocks.GetOrAdd(job.Id,_=>new(1,1));
            await saveGate.WaitAsync();
            try
            {
                string? folder=TryFindFolder(job.Id);
                if(folder is null)
                {
                    string sessionDir=findSessionFolder(job.SessionId)??throw new IOException("Session not found");
                    folder=Path.Combine(sessionDir,"quality",job.Id);
                    ComparisonFolders[job.Id]=folder;
                }
                Directory.CreateDirectory(folder);
                string json;
                lock(job){json=JsonSerializer.Serialize(job,QualityAnalysis.Json);}
                string temp=Path.Combine(folder,"comparison."+Guid.NewGuid().ToString("N")+".tmp");
                await File.WriteAllTextAsync(temp,json);
                File.Move(temp,Path.Combine(folder,"comparison.json"),true);
            }
            finally{saveGate.Release();}
        }
        void Launch(ComparisonJob job)=>_ = Task.Run(async()=>
        {
            var cancel=Cancellations.GetOrAdd(job.Id,_=>new());QualityAnalysis.Cancellation.Value=cancel.Token;await Workers.WaitAsync();var gate=Locks.GetOrAdd(job.Id,_=>new(1,1));await gate.WaitAsync();
            try
            {
                cancel.Token.ThrowIfCancellationRequested();lock(job){job.State="running";}
                await Task.WhenAll(Enumerable.Range(0,job.Lanes.Count).Select(async i=>
                {
                    await LaneWorkers.WaitAsync(cancel.Token);
                    try
                    {
                        QualityAnalysis.Cancellation.Value=cancel.Token;
                        cancel.Token.ThrowIfCancellationRequested();
                        var lane=job.Lanes[i];
                        if(lane.Metrics is not null&&lane.Metrics.Version==QualityAnalysis.CurrentVersion&&File.Exists(lane.Path)&&await FileIdentity.Sha256Async(lane.Path)==lane.Metrics.Hash)return;
                        lock(job){lane.Metrics=null;lane.Alignment=null;lane.Fingerprint=null;job.Progress=$"Analyzing {i+1}/{job.Lanes.Count}: {Path.GetFileName(lane.Path)}";}
                        await Save(job);
                        try
                        {
                            var analyzed=await QualityAnalysis.Analyze(lane.Path,Path.Combine(Folder(job.Id),i.ToString()),message=>{lock(job){job.Log.Add(message);job.Progress=message;}Save(job).GetAwaiter().GetResult();AppLog.Write($"comparison={job.Id} lane={i} {message}");});
                            lock(job){lane.Metrics=analyzed;lane.Error=null;}
                        }
                        catch(OperationCanceledException){throw;}
                        catch(Exception e){lock(job){lane.Error=e.Message;job.Log.Add($"Lane {i+1} failed: {e.Message}");}AppLog.Write($"comparison={job.Id} error={e}");}
                        await Save(job);
                    }
                    finally{LaneWorkers.Release();}
                }));
                cancel.Token.ThrowIfCancellationRequested();lock(job){job.Progress="Aligning candidates";}await Save(job);
                if(job.Lanes[0].Metrics is not null)
                {
                    var reference=AudioAlignmentAnalyzer.Read(Path.Combine(Folder(job.Id),"0","alignment.f32"));
                    await Task.WhenAll(Enumerable.Range(1,Math.Max(0,job.Lanes.Count-1)).Select(async i=>
                    {
                        if(job.Lanes[i].Metrics is null)return;
                        await LaneWorkers.WaitAsync(cancel.Token);
                        try
                        {
                            QualityAnalysis.Cancellation.Value=cancel.Token;
                            cancel.Token.ThrowIfCancellationRequested();
                            var al=AudioAlignmentAnalyzer.Align(reference,AudioAlignmentAnalyzer.Read(Path.Combine(Folder(job.Id),i.ToString(),"alignment.f32")));
                            FingerprintComparison.Evidence? fp=null;
                            string? fpErr=null;
                            try{fp=await FingerprintComparison.CompareAsync(job.Lanes[0].Path,job.Lanes[i].Path);}
                            catch(OperationCanceledException){throw;}
                            catch(Exception e){fpErr="Fingerprint unavailable: "+e.Message;}
                            lock(job){job.Lanes[i].Alignment=al;if(fp is not null)job.Lanes[i].Fingerprint=fp;if(fpErr is not null)job.Log.Add(fpErr);}
                            await Save(job);
                        }
                        finally{LaneWorkers.Release();}
                    }));
                }
                var alignable=job.Lanes.Skip(1).Where(l=>l.Metrics is not null&&l.Alignment is {Confidence: >=.65,ResidualMs:<15}).ToArray();
                if(job.Lanes[0].Metrics is {} referenceMetrics&&alignable.Length>0)
                {
                    double start=alignable.Max(l=>l.Alignment!.SharedStart),end=alignable.Min(l=>l.Alignment!.SharedEnd);
                    if(end-start>=10)
                    {
                        lock(job){job.Progress="Matching loudness over shared music";}await Save(job);
                        await Task.WhenAll(new[]{job.Lanes[0]}.Concat(alignable).Select(async lane=>
                        {
                            await LaneWorkers.WaitAsync(cancel.Token);
                            try
                            {
                                QualityAnalysis.Cancellation.Value=cancel.Token;
                                cancel.Token.ThrowIfCancellationRequested();
                                double scale=lane.Alignment?.Rate??1,offset=lane.Alignment?.OffsetSeconds??0;
                                double shStart=Math.Max(0,offset+start*scale),shDur=(end-start)*scale;
                                double? matched=null;string? lufsErr=null;
                                try{matched=await QualityAnalysis.SharedLoudness(lane.Path,shStart,shDur);}
                                catch(OperationCanceledException){throw;}
                                catch(Exception e){lufsErr="Shared loudness unavailable: "+e.Message;}
                                lock(job){lane.SharedStart=shStart;lane.SharedDuration=shDur;lane.MatchedLufs=matched;if(lufsErr is not null)job.Log.Add(lufsErr);}
                            }
                            finally{LaneWorkers.Release();}
                        }));
                    }
                }
                lock(job){job.State=job.Lanes.Any(l=>l.Error!=null)?"partial":"complete";job.Progress="Comparison ready";}
                var decision=QualityPolicy.Choose(job.Lanes);lock(job){job.Outcome=decision.Reason;}
                if(job.Automatic&&decision.Candidate>=1){string? sDir=findSessionFolder(job.SessionId);string? bDir=sDir is null?null:Path.Combine(sDir,"backups");await AudioReplacement.Apply(job.Lanes[0].Metrics!,job.Lanes[decision.Candidate].Metrics!,Folder(job.Id),job.PreserveMetadata,false,bDir);lock(job){job.Outcome="Automatically replaced; verified backup available. "+decision.Reason;}}
                await Save(job);
            }
            catch(OperationCanceledException){lock(job){job.State="cancelled";job.Progress="Cancelled; completed measurements retained.";}await Save(job);}
            catch(Exception e){lock(job){job.State="failed";job.Progress=e.Message;job.Log.Add(e.ToString());}await Save(job);}
            finally{gate.Release();Workers.Release();Cancellations.TryRemove(job.Id,out _);cancel.Dispose();}
        });
        string initialSessionsRoot=getSessionsRoot();
        if(Directory.Exists(initialSessionsRoot))
        {
            foreach(string sessionDir in Directory.EnumerateDirectories(initialSessionsRoot))
            {
                string qualityDir=Path.Combine(sessionDir,"quality");
                if(!Directory.Exists(qualityDir))continue;
                var recovered=new List<ComparisonJob>();
                foreach(string file in Directory.EnumerateFiles(qualityDir,"comparison.json",SearchOption.AllDirectories))
                {try{var job=JsonSerializer.Deserialize<ComparisonJob>(File.ReadAllText(file),QualityAnalysis.Json);if(job is not null){ComparisonFolders[job.Id]=Path.GetDirectoryName(file)!;recovered.Add(job);}}catch(Exception e){AppLog.Write("quality recovery: "+e.Message);}}
                var retained=new List<ComparisonJob>();
                foreach(var job in recovered.OrderByDescending(j=>j.Lanes.Count))
                {
                    if(job.State is not ("queued" or "running")){if(job.State=="complete")retained.Add(job);continue;}
                    bool covered=job.Winner is null&&retained.Any(other=>other.Lanes.FirstOrDefault()?.Path==job.Lanes.FirstOrDefault()?.Path&&job.Lanes.All(l=>other.Lanes.Any(o=>o.Path==l.Path)));
                    if(covered){job.State="cancelled";job.Progress="Superseded by a comparison containing all these candidates.";Save(job).GetAwaiter().GetResult();}
                    else{retained.Add(job);Launch(job);}
                }
            }
        }
        app.MapGet("/api/sessions/{id}/recover-downloads",async(HttpContext c,string id)=>
        {
            if(!Auth(c))return Results.StatusCode(403);
            try
            {
                string sessionDir=findSessionFolder(id)??throw new IOException("Session not found");
                string folder=Path.Combine(sessionDir,"downloads");
                if(!Directory.Exists(folder))throw new IOException("No session downloads folder");
                var recovered=new List<JsonElement>();var recoveredAttempts=new List<JsonElement>();var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var terminalTracks=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach(var file in Directory.EnumerateFiles(folder,"acquisition-*.json",SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTimeUtc))
                {
                    using var report=JsonDocument.Parse(await File.ReadAllTextAsync(file));
                    if(report.RootElement.TryGetProperty("acquisition",out var attempts)&&attempts.ValueKind==JsonValueKind.Array)recoveredAttempts.AddRange(attempts.EnumerateArray().Select(a=>a.Clone()));
                    foreach(var item in report.RootElement.GetProperty("results").EnumerateArray())
                    {
                        if(item.TryGetProperty("path",out var p)&&p.ValueKind==JsonValueKind.String&&File.Exists(p.GetString())&&paths.Add(p.GetString()!))
                        {
                            recovered.Add(item.Clone());
                        }
                        else if(item.TryGetProperty("status",out var st)&&st.ValueKind==JsonValueKind.String&&st.GetString() is "no-distinct-candidate" or "not-found" or "needs-review")
                        {
                            string key=(item.TryGetProperty("referencePath",out var rp)&&rp.ValueKind==JsonValueKind.String?rp.GetString():null)
                                ??$"{(item.TryGetProperty("artist",out var ar)?ar.GetString():"")}|{(item.TryGetProperty("title",out var ti)?ti.GetString():"")}";
                            if(!string.IsNullOrWhiteSpace(key)&&terminalTracks.Add(key))recovered.Add(item.Clone());
                        }
                    }
                }
                return Results.Json(new{results=recovered,acquisition=recoveredAttempts.OrderBy(a=>a.TryGetProperty("completed",out var t)?t.GetString():a.TryGetProperty("started",out var st)?st.GetString():""),recovered=true});
            }catch(Exception e){return Results.BadRequest(new{error=e.Message});}
        });
        app.MapPost("/api/comparisons",async(HttpContext context,ComparisonRequest request)=>
        {
            if(!Auth(context))return Results.StatusCode(403);
            await CreationGate.WaitAsync();
            try
            {
                if(!Guid.TryParseExact(request.SessionId,"N",out _)||request.Candidates is null||request.Candidates.Length is <1 or >20)throw new ArgumentException("Choose 1–20 candidates from a saved session.");
                string sessionDir=findSessionFolder(request.SessionId)??throw new IOException("Session not found");
                using var session=JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(sessionDir,"session.json")));
                var registered=new HashSet<string>(OperatingSystem.IsWindows()?StringComparer.OrdinalIgnoreCase:StringComparer.Ordinal);
                void Paths(JsonElement e){if(e.ValueKind==JsonValueKind.Object)foreach(var p in e.EnumerateObject()){if(p.Name is "path" or "referencePath" && p.Value.ValueKind==JsonValueKind.String){var s=p.Value.GetString();if(!string.IsNullOrWhiteSpace(s)&&Path.IsPathFullyQualified(s))registered.Add(Path.GetFullPath(s));}else Paths(p.Value);}else if(e.ValueKind==JsonValueKind.Array)foreach(var child in e.EnumerateArray())Paths(child);}
                Paths(session.RootElement);
                string downloadsPrefix=Path.GetFullPath(Path.Combine(sessionDir,"downloads")).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)+Path.DirectorySeparatorChar;
                var cmp=OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal;
                bool AllowedPath(string p){string full=Path.GetFullPath(p);return File.Exists(full)&&(registered.Contains(full)||full.StartsWith(downloadsPrefix,cmp));}
                request=request with{Original=request.Original is not null&&AllowedPath(request.Original)?request.Original:null,Candidates=request.Candidates.Where(AllowedPath).ToArray()};
                if(request.Candidates.Length==0)throw new ArgumentException("No candidate audio file exists anymore for this track.");
                var paths=(request.Original is null?request.Candidates:new[]{request.Original}.Concat(request.Candidates)).Distinct(registered.Comparer).ToArray();
                if(paths.Any(p=>!AllowedPath(p)))throw new ArgumentException("Audio must be an existing file registered in this session.");
                var normalizedSet=new HashSet<string>(paths.Select(Path.GetFullPath),registered.Comparer);
                string qualityRoot=Path.Combine(sessionDir,"quality");
                if(Directory.Exists(qualityRoot))
                {
                    foreach(string existingFile in Directory.EnumerateFiles(qualityRoot,"comparison.json",SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTimeUtc))
                    {
                        try
                        {
                            var existing=JsonSerializer.Deserialize<ComparisonJob>(await File.ReadAllTextAsync(existingFile),QualityAnalysis.Json);
                            if(existing is not null&&existing.SessionId==request.SessionId&&existing.State=="queued"&&existing.Winner is null&&existing.Lanes.FirstOrDefault()?.Path==request.Original&&existing.Lanes.Count<normalizedSet.Count&&existing.Lanes.All(l=>normalizedSet.Contains(Path.GetFullPath(l.Path))))
                            {
                                ComparisonFolders[existing.Id]=Path.GetDirectoryName(existingFile)!;
                                Cancellations.GetOrAdd(existing.Id,_=>new()).Cancel();
                                existing.State="cancelled";existing.Progress="Superseded by a comparison containing all these candidates.";await Save(existing);
                            }
                            if(existing is not null&&existing.SessionId==request.SessionId&&existing.State is "complete" or "partial" or "running" or "queued"&&existing.Lanes.Count==normalizedSet.Count&&existing.Lanes.All(l=>normalizedSet.Contains(Path.GetFullPath(l.Path))))
                            {
                                ComparisonFolders[existing.Id]=Path.GetDirectoryName(existingFile)!;
                                return Results.Json(existing,QualityAnalysis.Json);
                            }
                        }catch(IOException){}catch(JsonException){}
                    }
                }
                var job=new ComparisonJob{Id=Guid.NewGuid().ToString("N"),SessionId=request.SessionId,Automatic=request.Automatic,PreserveMetadata=request.PreserveMetadata,Lanes=paths.Select(p=>new ComparisonLane{Path=Path.GetFullPath(p),Original=p==request.Original}).ToList()};
                ComparisonFolders[job.Id]=Path.Combine(sessionDir,"quality",job.Id);
                await Save(job);Launch(job);return Results.Json(job,QualityAnalysis.Json);
            }catch(Exception e){return Results.BadRequest(new{error=e.Message});}finally{CreationGate.Release();}
        });
        app.MapGet("/api/comparisons",(HttpContext c,string sessionId,bool? summary)=>
        {
            if(!Auth(c))return Results.StatusCode(403);
            var jobs=new List<ComparisonJob>();
            string? sessionDir=findSessionFolder(sessionId);
            string? qualityDir=sessionDir is null?null:Path.Combine(sessionDir,"quality");
            if(qualityDir is not null&&Directory.Exists(qualityDir))
                foreach(var file in Directory.EnumerateDirectories(qualityDir).Select(d=>Path.Combine(d,"comparison.json")).Where(File.Exists))try{var stamp=File.GetLastWriteTimeUtc(file);var j=ListCache.TryGetValue(file,out var hit)&&hit.Stamp==stamp?hit.Job:JsonSerializer.Deserialize<ComparisonJob>(File.ReadAllText(file),QualityAnalysis.Json);if(j is not null)ListCache[file]=(stamp,j);if(j?.SessionId==sessionId){ComparisonFolders[j.Id]=Path.GetDirectoryName(file)!;jobs.Add(j);}}catch(IOException){}catch(JsonException){}
            if(summary==true)return Results.Json(jobs.Select(j=>new{j.Id,j.State,j.Progress,j.Winner,winnerAuto=j.WinnerAuto,winnerWhy=j.WinnerWhy,candidateCount=j.Lanes.Count(l=>!l.Original)}),QualityAnalysis.Json);
            return Results.Json(jobs.Select(j=>new {j.Id,j.SessionId,j.State,candidateCount=j.Lanes.Count(l=>!l.Original),lanes=j.Lanes.Select(l=>new {l.Path,l.Original,exists=File.Exists(l.Path),durationSeconds=l.Metrics?.Duration,sizeBytes=l.Metrics?.Bytes,sampleRate=l.Metrics?.SampleRate,bitrateKbps=l.Metrics?.BitrateKbps,fingerprintSimilarity=l.Fingerprint?.FingerprintBitSimilarity,qualityState=l.Error is not null?"failed":l.Metrics is not null?"measured":j.State,error=l.Error})}),QualityAnalysis.Json);
        });
        app.MapPost("/api/comparisons/{id}/cancel",async(HttpContext c,string id)=>{if(!Auth(c))return Results.StatusCode(403);try{var job=await Load(id);if(job.State is "queued" or "running")Cancellations.GetOrAdd(id,_=>new()).Cancel();return Results.Ok();}catch(Exception e){return Results.BadRequest(new{error=e.Message});}});
        app.MapPost("/api/comparisons/{id}/resume",async(HttpContext c,string id)=>{if(!Auth(c))return Results.StatusCode(403);try{var job=await Load(id);if(job.State is "running" or "queued")return Results.Conflict(new{error="Already running"});job.State="queued";await Save(job);Launch(job);return Results.Json(job,QualityAnalysis.Json);}catch(Exception e){return Results.BadRequest(new{error=e.Message});}});
        app.MapGet("/api/comparisons/{id}/status",async(HttpContext c,string id)=>{if(!Auth(c))return Results.StatusCode(403);try{var j=await Load(id);bool replaced=false;string jp=Path.Combine(Folder(id),"replacement.json");if(File.Exists(jp))try{var rj=JsonSerializer.Deserialize<ReplacementJournal>(await File.ReadAllTextAsync(jp),QualityAnalysis.Json);replaced=rj?.State is "applied" or "prepared";}catch{}if(!replaced&&j.Lanes.Count>0&&j.Lanes[0].Original&&!string.IsNullOrWhiteSpace(j.Lanes[0].Path)){string orig=j.Lanes[0].Path;string? origDir=Path.GetDirectoryName(orig);string origName=Path.GetFileName(orig);string? sDir=findSessionFolder(j.SessionId);bool hasSessionBackup=sDir is not null&&File.Exists(Path.Combine(sDir,"backups",origName));bool hasLegacyBackup=!string.IsNullOrEmpty(origDir)&&File.Exists(Path.Combine(origDir,".groove-backups",origName));if(!string.IsNullOrEmpty(origDir)&&Directory.Exists(origDir)&&!File.Exists(orig)&&(hasSessionBackup||hasLegacyBackup))replaced=true;}return Results.Json(new{j.State,j.Progress,j.Outcome,j.Winner,replaced,copies=j.Lanes.Count,candidateCount=j.Lanes.Count(l=>!l.Original)},QualityAnalysis.Json);}catch(Exception e){return Results.BadRequest(new{error=e.Message});}});
        app.MapGet("/api/comparisons/{id}",async(HttpContext c,string id)=>{if(!Auth(c))return Results.StatusCode(403);try{return Results.Json(await Load(id),QualityAnalysis.Json);}catch(Exception e){return Results.BadRequest(new{error=e.Message});}});
        app.MapGet("/api/comparisons/{id}/{lane:int}/{asset}",async(HttpContext c,string id,int lane,string asset)=>
        {
            if(!Auth(c))return Results.StatusCode(403);
            if(lane<0||lane>20||asset is not ("preview.wav" or "preview.flac" or "spectrum.png"))return Results.NotFound();
            try
            {
                string laneDir=Path.Combine(Folder(id),lane.ToString());
                string file=Path.Combine(laneDir,asset);
                string contentType=asset.EndsWith("png")?"image/png":asset.EndsWith("flac")?"audio/flac":"audio/wav";
                if(asset is "preview.wav" or "preview.flac")
                {
                    string flac=Path.Combine(laneDir,"preview.flac"),wav=Path.Combine(laneDir,"preview.wav");
                    await EnsurePreview(id,lane,laneDir);
                    if(File.Exists(flac)){file=flac;contentType="audio/flac";}
                    else if(File.Exists(wav)){file=wav;contentType="audio/wav";}
                    else return Results.NotFound();
                }
                else if(!File.Exists(file))return Results.NotFound();
                else if(asset=="spectrum.png"&&PngWidth(file)!=3200)
                {
                    // Older analyses drew ffmpeg's legend (unreadable axes); redraw the plain plot from the cached preview.
                    await EnsurePreview(id,lane,laneDir);string src=Path.Combine(laneDir,"preview.flac");if(!File.Exists(src))src=Path.Combine(laneDir,"preview.wav");
                    if(File.Exists(src))try{await QualityAnalysis.Ffmpeg("-v","error","-nostdin","-y","-i",src,"-lavfi","showspectrumpic=s=3200x1280:mode=separate:legend=0:scale=log:fscale=lin:drange=100:limit=0:stop=24000","-frames:v","1",file);}catch{}
                }
                if(asset=="spectrum.png"){c.Response.Headers.CacheControl="no-cache";return Results.File(file,contentType);}
                c.Response.Headers.CacheControl="private, max-age=86400, immutable";
                return Results.File(file,contentType,enableRangeProcessing:true);
            }catch(ArgumentException){return Results.NotFound();}
        });
        static int PngWidth(string f){try{using var fs=File.OpenRead(f);var b=new byte[24];if(fs.Read(b,0,24)<24)return 0;return (b[16]<<24)|(b[17]<<16)|(b[18]<<8)|b[19];}catch{return 0;}}
        // A short decoded slice of a lane's preview, so listening starts at once while the full preview loads in the background.
        app.MapGet("/api/comparisons/{id}/{lane:int}/window.wav",async(HttpContext c,string id,int lane,double start,double length)=>
        {
            if(!Auth(c))return Results.StatusCode(403);
            if(lane<0||lane>20||!double.IsFinite(start)||!double.IsFinite(length)||start<0||length<=0||length>120)return Results.BadRequest();
            string laneDir;try{laneDir=Path.Combine(Folder(id),lane.ToString());}catch(Exception){return Results.NotFound();}
            await EnsurePreview(id,lane,laneDir);
            string file=Path.Combine(laneDir,"preview.flac");if(!File.Exists(file))file=Path.Combine(laneDir,"preview.wav");if(!File.Exists(file))return Results.NotFound();
            var psi=new System.Diagnostics.ProcessStartInfo(Environment.GetEnvironmentVariable("GROOVE_FFMPEG")??"ffmpeg"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(var a in new[]{"-v","error","-nostdin","-ss",start.ToString("R",System.Globalization.CultureInfo.InvariantCulture),"-t",length.ToString("R",System.Globalization.CultureInfo.InvariantCulture),"-i",file,"-map","0:a:0","-vn","-c:a","pcm_s16le","-f","wav","pipe:1"})psi.ArgumentList.Add(a);
            using var p=System.Diagnostics.Process.Start(psi);if(p is null)return Results.Problem("Cannot start FFmpeg");
            _=p.StandardError.ReadToEndAsync();
            var ms=new MemoryStream();
            try{await p.StandardOutput.BaseStream.CopyToAsync(ms,c.RequestAborted);await p.WaitForExitAsync(c.RequestAborted);}
            finally{if(!p.HasExited)try{p.Kill(true);}catch{}}
            if(p.ExitCode!=0||ms.Length<=44)return Results.NotFound();
            c.Response.Headers.CacheControl="private, max-age=86400, immutable";
            return Results.File(ms.ToArray(),"audio/wav");
        });
        app.MapPost("/api/comparisons/{id}/notes",async(HttpContext c,string id,LaneNoteRequest request)=>
        {
            if(!Auth(c))return Results.StatusCode(403);var gate=Locks.GetOrAdd(id,_=>new(1,1));if(!await gate.WaitAsync(0))return Results.Conflict(new{error="Analysis still running"});
            try{var job=await Load(id);if(request.Lane<0||request.Lane>=job.Lanes.Count||!double.IsFinite(request.OffsetMs)||Math.Abs(request.OffsetMs)>600000)throw new ArgumentException("Invalid lane or offset");job.Lanes[request.Lane].OffsetMs=request.OffsetMs;job.Lanes[request.Lane].Note=(request.Note??"")[..Math.Min(request.Note?.Length??0,4000)];await Save(job);return Results.Ok();}catch(Exception e){return Results.BadRequest(new{error=e.Message});}finally{gate.Release();}
        });
        app.MapPost("/api/comparisons/{id}/winner",async(HttpContext c,string id,WinnerRequest request)=>
        {
            if(!Auth(c))return Results.StatusCode(403);var gate=Locks.GetOrAdd(id,_=>new(1,1));if(!await gate.WaitAsync(0))return Results.Conflict(new{error="Analysis still running"});
            try
            {
                var job=await Load(id);
                if(request.Winner is int w&&(w<0||w>=job.Lanes.Count))throw new ArgumentException("Invalid winner lane");
                string? sDir=findSessionFolder(job.SessionId);
                if(sDir is not null&&!job.Lanes.Any(l=>l.Original))await MoveWinner(job,request.Winner,sDir,request.Collect);
                job.Winner=request.Winner;job.WinnerAuto=request.Auto&&request.Winner!=null;job.WinnerWhy=job.WinnerAuto?request.Why:null;
                if(request.Winner is int idx){string letter=((char)('A'+idx)).ToString();job.Outcome=job.Lanes[idx].Original?$"Winner selected: {letter} · Original retained":$"Winner selected: {letter} · {Path.GetFileName(job.Lanes[idx].Path)}";}
                await Save(job);
                return Results.Json(new{winner=job.Winner,outcome=job.Outcome},QualityAnalysis.Json);
            }catch(Exception e){return Results.BadRequest(new{error=e.Message});}finally{gate.Release();}
        });
        static async Task MoveWinner(ComparisonJob job,int? next,string sDir,bool collect)
        {
            if(job.Winner is int prev&&prev!=next&&prev<job.Lanes.Count&&job.WinnerMovedFrom is string from)
            {
                var lane=job.Lanes[prev];if(File.Exists(lane.Path)&&!File.Exists(from)){Directory.CreateDirectory(Path.GetDirectoryName(from)!);File.Move(lane.Path,from);}
                lane.Path=from;job.WinnerMovedFrom=null;
            }
            if(collect&&next is int w&&job.WinnerMovedFrom is null&&File.Exists(job.Lanes[w].Path))
            {
                var lane=job.Lanes[w];string folder=Path.Combine(sDir,"winners",await SourceFolderName(sDir));Directory.CreateDirectory(folder);
                string name=Path.GetFileNameWithoutExtension(lane.Path),ext=Path.GetExtension(lane.Path);
                var m=System.Text.RegularExpressions.Regex.Match(name,@"^(\d+) - (.+?) - candidate-[0-9a-f]+$");
                if(m.Success)name=$"{int.Parse(m.Groups[1].Value):D2} - {m.Groups[2].Value}";
                string dest=Path.Combine(folder,name+ext);if(string.Equals(Path.GetFullPath(lane.Path),Path.GetFullPath(dest),StringComparison.OrdinalIgnoreCase))return;
                var esc=System.Text.RegularExpressions.Regex.Escape(name);string old=Path.Combine(folder,".replaced");
                foreach(var f in Directory.GetFiles(folder).Where(f=>System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileNameWithoutExtension(f),$@"^{esc}( \(\d+\))?$",System.Text.RegularExpressions.RegexOptions.IgnoreCase))){Directory.CreateDirectory(old);string t=Path.Combine(old,Path.GetFileName(f));for(int n=2;File.Exists(t);n++)t=Path.Combine(old,$"{Path.GetFileNameWithoutExtension(f)} ({n}){Path.GetExtension(f)}");File.Move(f,t);AppLog.Write($"winner event=superseded file={f} to={t}");}
                File.Move(lane.Path,dest);job.WinnerMovedFrom=lane.Path;lane.Path=dest;
                AppLog.Write($"winner event=moved from={job.WinnerMovedFrom} to={dest}");
            }
        }
        static async Task<string> SourceFolderName(string sDir)
        {
            string cache=Path.Combine(sDir,"winners",".source-name");
            if(File.Exists(cache)&&(await File.ReadAllTextAsync(cache)).Trim() is {Length:>0} cached)return cached;
            string input="",result;
            try{using var doc=JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(sDir,"session.json")));if(doc.RootElement.TryGetProperty("input",out var i)&&i.ValueKind==JsonValueKind.String)input=i.GetString()!;}catch(Exception e)when(e is IOException or JsonException){}
            string? domain=null,title=null;
            if(Uri.TryCreate(input,UriKind.Absolute,out var uri))
            {
                string host=uri.Host.ToLowerInvariant();var seg=uri.AbsolutePath.Split('/',StringSplitOptions.RemoveEmptyEntries);
                using var http=new HttpClient{Timeout=TimeSpan.FromSeconds(20)};http.DefaultRequestHeaders.UserAgent.ParseAdd("GrooveSeeker/0.1 (+https://github.com/majkinetor/Groove-Seeker)");
                try
                {
                    if(host.EndsWith("spotify.com"))
                    {
                        domain="Spotify";
                        if(seg.Length>=2&&seg[^2]=="collection"&&seg[^1]=="tracks")title="Liked Songs";
                        else if(seg.Length>=2&&seg[^2]=="playlist")
                        {
                            string html=await http.GetStringAsync($"https://open.spotify.com/embed/playlist/{seg[^1]}");
                            var sc=System.Text.RegularExpressions.Regex.Match(html,"<script\\s+id=\"__NEXT_DATA__\"[^>]*>(.*?)</script>",System.Text.RegularExpressions.RegexOptions.Singleline);
                            if(sc.Success){using var j=JsonDocument.Parse(sc.Groups[1].Value);var en=j.RootElement.GetProperty("props").GetProperty("pageProps").GetProperty("state").GetProperty("data").GetProperty("entity");title=(en.TryGetProperty("name",out var n)?n:en.GetProperty("title")).GetString();}
                            title??=seg[^1];
                        }
                    }
                    else if(host.EndsWith("musicbrainz.org"))
                    {
                        domain="MusicBrainz";
                        if(seg.Length>=2&&seg[^2]=="collection"){using var j=JsonDocument.Parse(await http.GetStringAsync($"https://musicbrainz.org/ws/2/collection/{seg[^1]}?fmt=json"));title=j.RootElement.GetProperty("name").GetString();title??=seg[^1];}
                    }
                    else if(host.EndsWith("youtube.com")||host=="youtu.be")
                    {
                        domain="YouTube";string? list=System.Web.HttpUtility.ParseQueryString(uri.Query)["list"];
                        if(list is not null)
                        {
                            string html=await http.GetStringAsync($"https://www.youtube.com/playlist?list={Uri.EscapeDataString(list)}");
                            var t=System.Text.RegularExpressions.Regex.Match(html,"<meta property=\"og:title\" content=\"([^\"]*)\"");
                            title=t.Success?System.Net.WebUtility.HtmlDecode(t.Groups[1].Value):list;
                        }
                    }
                }
                catch(Exception e)when(e is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException){AppLog.Write($"winner event=source-name-error input={input} error={e.Message}");title??=seg.LastOrDefault();}
            }
            else if(input.Length>0)title=Path.GetFileName(input.TrimEnd('\\','/'));
            result=domain is null?(title??"Session"):title is null?domain:$"{domain} - {title}";
            result=string.Concat(result.Select(ch=>Path.GetInvalidFileNameChars().Contains(ch)?'_':ch)).Trim().TrimEnd('.');
            if(result.Length>120)result=result[..120].Trim();
            Directory.CreateDirectory(Path.GetDirectoryName(cache)!);await File.WriteAllTextAsync(cache,result);
            return result;
        }
        (int files,long bytes,int tracks,int skipped) TrimPart(string id,string sessionDir,string part,bool dry)
        {
            string root=Path.GetFullPath(sessionDir).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)+Path.DirectorySeparatorChar;
            var cmp=OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal;
            int files=0,tracks=0,skipped=0;long bytes=0;
            void Del(string full){try{long size=new FileInfo(full).Length;if(!dry)File.Delete(full);bytes+=size;files++;}catch(Exception e)when(e is IOException or UnauthorizedAccessException){AppLog.Write($"trim event=delete-error path={full} error={e.Message}");}}
            var opts=new EnumerationOptions{RecurseSubdirectories=true,IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint};
            if(part=="backups"){string b=Path.Combine(sessionDir,"backups");if(Directory.Exists(b))foreach(var f in Directory.EnumerateFiles(b,"*",opts))Del(f);if(!dry&&Directory.Exists(b))try{Directory.Delete(b,true);}catch(IOException){}return(files,bytes,0,0);}
            string qualityDir=Path.Combine(sessionDir,"quality");
            if(Directory.Exists(qualityDir))foreach(var file in Directory.EnumerateFiles(qualityDir,"comparison.json",SearchOption.AllDirectories))
            {
                ComparisonJob? job;try{job=JsonSerializer.Deserialize<ComparisonJob>(File.ReadAllText(file),QualityAnalysis.Json);}catch(Exception e)when(e is IOException or JsonException){continue;}
                if(job is null||job.SessionId!=id)continue;
                if(job.State is "queued" or "running"){skipped++;continue;}
                int before=files;
                if(part=="previews")
                {
                    foreach(var f in Directory.EnumerateFiles(Path.GetDirectoryName(file)!,"preview.*",opts))Del(f);
                }
                else if(part=="candidates")
                {
                    if(job.Winner is not int w)continue;
                    string keep=w>=0&&w<job.Lanes.Count?job.Lanes[w].Path:"";
                    foreach(var lane in job.Lanes)
                    {
                        if(lane.Original||string.Equals(lane.Path,keep,cmp))continue;
                        string full;try{full=Path.GetFullPath(lane.Path);}catch(ArgumentException){continue;}
                        if(full.StartsWith(root,cmp)&&File.Exists(full))Del(full);
                    }
                }
                if(files>before)tracks++;
            }
            if(!dry)AppLog.Write($"trim session={id} part={part} files={files} bytes={bytes}");
            return(files,bytes,tracks,skipped);
        }
        app.MapGet("/api/sessions/{id}/usage",(HttpContext c,string id)=>
        {
            if(!Auth(c))return Results.StatusCode(403);
            if(!Guid.TryParseExact(id,"N",out _))return Results.BadRequest(new{error="Invalid session ID."});
            string? dir=findSessionFolder(id);if(dir is null)return Results.NotFound(new{error="Session not found."});
            var opts=new EnumerationOptions{RecurseSubdirectories=true,IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint};
            long Size(string sub,string pattern="*"){string d=Path.Combine(dir,sub);long n=0;if(Directory.Exists(d))foreach(var f in new DirectoryInfo(d).EnumerateFiles(pattern,opts))try{n+=f.Length;}catch(IOException){}return n;}
            long total=0;foreach(var f in new DirectoryInfo(dir).EnumerateFiles("*",opts))try{total+=f.Length;}catch(IOException){}
            long downloads=Size("downloads"),quality=Size("quality"),previews=Size("quality","preview.*"),backups=Size("backups");
            var cand=TrimPart(id,dir,"candidates",true);
            return Results.Json(new{total,downloads,unselected=cand.bytes,unselectedFiles=cand.files,kept=downloads-cand.bytes,previews,analysis=quality-previews,backups,other=total-downloads-quality-backups});
        });
        app.MapPost("/api/sessions/{id}/trim",(HttpContext c,string id,bool? dryRun,string? part)=>
        {
            if(!Auth(c))return Results.StatusCode(403);
            if(!Guid.TryParseExact(id,"N",out _))return Results.BadRequest(new{error="Invalid session ID."});
            part??="candidates";if(part is not ("candidates" or "previews" or "backups"))return Results.BadRequest(new{error="Unknown part."});
            string? dir=findSessionFolder(id);if(dir is null)return Results.NotFound(new{error="Session not found."});
            var r=TrimPart(id,dir,part,dryRun==true);
            return Results.Json(new{files=r.files,bytes=r.bytes,tracks=r.tracks,skipped=r.skipped});
        });
        app.MapPost("/api/comparisons/{id}/replace",async(HttpContext c,string id,DecisionRequest request)=>
        {
            if(!Auth(c))return Results.StatusCode(403);var gate=Locks.GetOrAdd(id,_=>new(1,1));if(!await gate.WaitAsync(0))return Results.Conflict(new{error="Analysis still running"});
            try
            {
                var job=await Load(id);if(job.State is not ("complete" or "partial"))throw new IOException("Wait for analysis to finish.");
                if(request.Automatic)return Results.Json(new{state="unchanged",reason="No calibrated automatic quality policy is available. Original retained."});
                if(request.Candidate<1||request.Candidate>=job.Lanes.Count||!job.Lanes[0].Original)throw new ArgumentException("Choose a candidate with a linked original.");
                var original=job.Lanes[0].Metrics??throw new IOException("Original analysis failed");var winner=job.Lanes[request.Candidate].Metrics??throw new IOException("Candidate analysis failed");
                string? sDir=findSessionFolder(job.SessionId);string? bDir=sDir is null?null:Path.Combine(sDir,"backups");
                var result=await AudioReplacement.Apply(original,winner,Folder(id),request.PreserveMetadata,!request.Automatic,bDir);job.Winner=request.Candidate;job.WinnerAuto=false;job.WinnerWhy=null;job.Outcome="Replaced with "+Path.GetFileName(winner.Path)+"; verified backup available.";await Save(job);return Results.Json(result,QualityAnalysis.Json);
            }catch(Exception e){AppLog.Write("replacement: "+e);return Results.BadRequest(new{error=e.Message});}finally{gate.Release();}
        });
        app.MapPost("/api/comparisons/{id}/undo",async(HttpContext c,string id)=>{if(!Auth(c))return Results.StatusCode(403);try{var result=await AudioReplacement.Undo(Folder(id));var job=await Load(id);job.Outcome="Original restored from verified backup.";await Save(job);return Results.Json(result,QualityAnalysis.Json);}catch(Exception e){return Results.BadRequest(new{error=e.Message});}});
    }
}
