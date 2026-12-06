using System.Collections.Concurrent;
using System.Text.Json;
internal record ComparisonRequest(string SessionId,string? Original,string[] Candidates,bool Automatic=false,bool PreserveMetadata=true);
internal record DecisionRequest(int Candidate,bool PreserveMetadata,bool Automatic=false);
internal record LaneNoteRequest(int Lane,double OffsetMs,string Note);
internal class ComparisonLane
{
    public string Path {get;set;}="";public bool Original {get;set;}public double? MatchedLufs{get;set;}public double? SharedStart{get;set;}public double? SharedDuration{get;set;}public QualityMetrics? Metrics{get;set;}public AudioAlignment? Alignment{get;set;}public FingerprintComparison.Evidence? Fingerprint{get;set;}public string? Error{get;set;}public double OffsetMs{get;set;}public string Note{get;set;}="";
}
internal class ComparisonJob
{
    public string Id{get;set;}="";public string SessionId{get;set;}="";public string State{get;set;}="queued";public string Progress{get;set;}="Queued";public string? SnapshotDirectory{get;set;}public List<ComparisonLane> Lanes{get;set;}=[];public List<string> Log{get;set;}=[];public bool Automatic{get;set;}public bool PreserveMetadata{get;set;}=true;public string Outcome{get;set;}="Review required";
}
internal static class QualityWeb
{
    private static readonly ConcurrentDictionary<string,CancellationTokenSource> Cancellations=new();
    private static readonly SemaphoreSlim Workers=new(2,2);
    private static readonly ConcurrentDictionary<string,SemaphoreSlim> Locks=new();
    public static void Map(WebApplication app,string token,string sessionsDir)
    {
        string root=Path.Combine(sessionsDir,"quality");Directory.CreateDirectory(root);
        bool Auth(HttpContext c)=>c.Request.Headers["X-Groove-Token"]==token && (string.IsNullOrEmpty(c.Request.Headers.Origin)||c.Request.Headers.Origin==$"{c.Request.Scheme}://{c.Request.Host.Value}");
        string Folder(string id)=>Guid.TryParseExact(id,"N",out _)?Path.Combine(root,id):throw new ArgumentException("Invalid comparison ID");
        async Task<ComparisonJob> Load(string id)=>JsonSerializer.Deserialize<ComparisonJob>(await File.ReadAllTextAsync(Path.Combine(Folder(id),"comparison.json")),QualityAnalysis.Json)??throw new IOException("Missing comparison");
        async Task Save(ComparisonJob job)
        {
            string folder=Folder(job.Id);Directory.CreateDirectory(folder);string json=JsonSerializer.Serialize(job,QualityAnalysis.Json);string temp=Path.Combine(folder,"comparison.tmp");await File.WriteAllTextAsync(temp,json);File.Move(temp,Path.Combine(folder,"comparison.json"),true);
            if(job.SnapshotDirectory is not null) { try { await File.WriteAllTextAsync(Path.Combine(job.SnapshotDirectory,"quality-"+job.Id+".json"),json); } catch(Exception e){AppLog.Write("quality snapshot failed: "+e.Message);} }
        }
        void Launch(ComparisonJob job)=>_ = Task.Run(async()=>
        {
            var cancel=Cancellations.GetOrAdd(job.Id,_=>new());QualityAnalysis.Cancellation.Value=cancel.Token;await Workers.WaitAsync();var gate=Locks.GetOrAdd(job.Id,_=>new(1,1));await gate.WaitAsync();
            try
            {
                job.State="running";
                for(int i=0;i<job.Lanes.Count;i++)
                {
                    cancel.Token.ThrowIfCancellationRequested();var lane=job.Lanes[i];if(lane.Metrics is not null&&File.Exists(lane.Path)&&await FileIdentity.Sha256Async(lane.Path)==lane.Metrics.Hash)continue;lane.Metrics=null;lane.Alignment=null;lane.Fingerprint=null;job.Progress=$"Analyzing {i+1}/{job.Lanes.Count}: {Path.GetFileName(lane.Path)}";await Save(job);
                    try {lane.Metrics=await QualityAnalysis.Analyze(lane.Path,Path.Combine(Folder(job.Id),i.ToString()),message=>{job.Log.Add(message);job.Progress=message;Save(job).GetAwaiter().GetResult();AppLog.Write($"comparison={job.Id} lane={i} {message}");});lane.Error=null;}
                    catch(OperationCanceledException){throw;}
                    catch(Exception e){lane.Error=e.Message;job.Log.Add($"Lane {i+1} failed: {e.Message}");AppLog.Write($"comparison={job.Id} error={e}");}
                    await Save(job);
                }
                cancel.Token.ThrowIfCancellationRequested();job.Progress="Aligning candidates";await Save(job);
                if(job.Lanes[0].Metrics is not null)
                {
                    var reference=AudioAlignmentAnalyzer.Read(Path.Combine(Folder(job.Id),"0","alignment.f32"));
                    for(int i=1;i<job.Lanes.Count;i++)if(job.Lanes[i].Metrics is not null) {job.Lanes[i].Alignment=AudioAlignmentAnalyzer.Align(reference,AudioAlignmentAnalyzer.Read(Path.Combine(Folder(job.Id),i.ToString(),"alignment.f32")));try{job.Lanes[i].Fingerprint=await FingerprintComparison.CompareAsync(job.Lanes[0].Path,job.Lanes[i].Path);}catch(OperationCanceledException){throw;}catch(Exception e){job.Log.Add("Fingerprint unavailable: "+e.Message);}await Save(job);}
                }
                var alignable=job.Lanes.Skip(1).Where(l=>l.Metrics is not null&&l.Alignment is {Confidence: >=.65,ResidualMs:<15}).ToArray();
                if(job.Lanes[0].Metrics is {} referenceMetrics&&alignable.Length>0)
                {
                    double start=alignable.Max(l=>l.Alignment!.SharedStart),end=alignable.Min(l=>l.Alignment!.SharedEnd);
                    if(end-start>=10)
                    {
                        job.Progress="Matching loudness over shared music";await Save(job);
                        foreach(var lane in new[]{job.Lanes[0]}.Concat(alignable))
                        {
                            cancel.Token.ThrowIfCancellationRequested();double scale=lane.Alignment?.Rate??1,offset=lane.Alignment?.OffsetSeconds??0;
                            lane.SharedStart=Math.Max(0,offset+start*scale);lane.SharedDuration=(end-start)*scale;
                            try{lane.MatchedLufs=await QualityAnalysis.SharedLoudness(lane.Path,lane.SharedStart.Value,lane.SharedDuration.Value);}catch(OperationCanceledException){throw;}catch(Exception e){job.Log.Add("Shared loudness unavailable: "+e.Message);}
                        }
                    }
                }
                job.State=job.Lanes.Any(l=>l.Error!=null)?"partial":"complete";job.Progress="Comparison ready";
                var decision=QualityPolicy.Choose(job.Lanes);job.Outcome=decision.Reason;
                if(job.Automatic&&decision.Candidate>=1){await AudioReplacement.Apply(job.Lanes[0].Metrics!,job.Lanes[decision.Candidate].Metrics!,Folder(job.Id),job.PreserveMetadata);job.Outcome="Automatically replaced; verified backup available. "+decision.Reason;}
                await Save(job);
            }
            catch(OperationCanceledException){job.State="cancelled";job.Progress="Cancelled; completed measurements retained.";await Save(job);}
            catch(Exception e){job.State="failed";job.Progress=e.Message;job.Log.Add(e.ToString());await Save(job);}
            finally{gate.Release();Workers.Release();Cancellations.TryRemove(job.Id,out _);cancel.Dispose();}
        });
        foreach(string file in Directory.EnumerateFiles(root,"comparison.json",SearchOption.AllDirectories))
        {try{var job=JsonSerializer.Deserialize<ComparisonJob>(File.ReadAllText(file),QualityAnalysis.Json);if(job?.State is "queued" or "running")Launch(job);}catch(Exception e){AppLog.Write("quality recovery: "+e.Message);}}
        app.MapGet("/api/sessions/{id}/recover-downloads",async(HttpContext c,string id)=>
        {
            if(!Auth(c))return Results.StatusCode(403);
            try
            {
                if(!Guid.TryParseExact(id,"N",out _))throw new ArgumentException("Invalid session");
                using var session=JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(sessionsDir,id+".json")));
                string folder=session.RootElement.GetProperty("downloadPath").GetString()??throw new IOException("No session download folder");
                var recovered=new List<JsonElement>();var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach(var file in Directory.EnumerateFiles(folder,"acquisition-*.json",SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTimeUtc))
                {
                    using var report=JsonDocument.Parse(await File.ReadAllTextAsync(file));
                    foreach(var item in report.RootElement.GetProperty("results").EnumerateArray())
                        if(item.TryGetProperty("path",out var p)&&p.ValueKind==JsonValueKind.String&&File.Exists(p.GetString())&&paths.Add(p.GetString()!))recovered.Add(item.Clone());
                }
                return Results.Json(new{results=recovered,recovered=true});
            }catch(Exception e){return Results.BadRequest(new{error=e.Message});}
        });
        app.MapPost("/api/comparisons",async(HttpContext context,ComparisonRequest request)=>
        {
            if(!Auth(context))return Results.StatusCode(403);
            try
            {
                if(!Guid.TryParseExact(request.SessionId,"N",out _)||request.Candidates is null||request.Candidates.Length is <1 or >20)throw new ArgumentException("Choose 1–20 candidates from a saved session.");
                using var session=JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(sessionsDir,request.SessionId+".json")));
                var registered=new HashSet<string>(OperatingSystem.IsWindows()?StringComparer.OrdinalIgnoreCase:StringComparer.Ordinal);
                void Paths(JsonElement e){if(e.ValueKind==JsonValueKind.Object)foreach(var p in e.EnumerateObject()){if(p.Name is "path" or "referencePath" && p.Value.ValueKind==JsonValueKind.String){var s=p.Value.GetString();if(!string.IsNullOrWhiteSpace(s)&&Path.IsPathFullyQualified(s))registered.Add(Path.GetFullPath(s));}else Paths(p.Value);}else if(e.ValueKind==JsonValueKind.Array)foreach(var child in e.EnumerateArray())Paths(child);}
                Paths(session.RootElement);
                var paths=(request.Original is null?request.Candidates:new[]{request.Original}.Concat(request.Candidates)).Distinct(registered.Comparer).ToArray();
                if(paths.Any(p=>!registered.Contains(Path.GetFullPath(p))||!File.Exists(p)))throw new ArgumentException("Audio must be an existing file registered in this session.");
                var job=new ComparisonJob{Id=Guid.NewGuid().ToString("N"),SessionId=request.SessionId,Automatic=request.Automatic,PreserveMetadata=request.PreserveMetadata,Lanes=paths.Select(p=>new ComparisonLane{Path=Path.GetFullPath(p),Original=p==request.Original}).ToList()};
                if(session.RootElement.TryGetProperty("downloadPath",out var output)&&output.ValueKind==JsonValueKind.String&&Directory.Exists(output.GetString()))job.SnapshotDirectory=output.GetString();
                await Save(job);Launch(job);return Results.Json(job,QualityAnalysis.Json);
            }catch(Exception e){return Results.BadRequest(new{error=e.Message});}
        });
        app.MapGet("/api/comparisons",(HttpContext c,string sessionId)=>
        {
            if(!Auth(c))return Results.StatusCode(403);
            var jobs=new List<ComparisonJob>();foreach(var file in Directory.EnumerateFiles(root,"comparison.json",SearchOption.AllDirectories))try{var j=JsonSerializer.Deserialize<ComparisonJob>(File.ReadAllText(file),QualityAnalysis.Json);if(j?.SessionId==sessionId)jobs.Add(j);}catch(IOException){}catch(JsonException){}return Results.Json(jobs.Select(j=>new {j.Id,j.SessionId,j.State,lanes=j.Lanes.Select(l=>new {l.Path})}),QualityAnalysis.Json);
        });
        app.MapPost("/api/comparisons/{id}/cancel",async(HttpContext c,string id)=>{if(!Auth(c))return Results.StatusCode(403);try{var job=await Load(id);if(job.State is "queued" or "running")Cancellations.GetOrAdd(id,_=>new()).Cancel();return Results.Ok();}catch(Exception e){return Results.BadRequest(new{error=e.Message});}});
        app.MapPost("/api/comparisons/{id}/resume",async(HttpContext c,string id)=>{if(!Auth(c))return Results.StatusCode(403);try{var job=await Load(id);if(job.State is "running" or "queued")return Results.Conflict(new{error="Already running"});job.State="queued";await Save(job);Launch(job);return Results.Json(job,QualityAnalysis.Json);}catch(Exception e){return Results.BadRequest(new{error=e.Message});}});
        app.MapGet("/api/comparisons/{id}/status",async(HttpContext c,string id)=>{if(!Auth(c))return Results.StatusCode(403);try{var j=await Load(id);return Results.Json(new{j.State,j.Progress,j.Outcome,copies=j.Lanes.Count},QualityAnalysis.Json);}catch(Exception e){return Results.BadRequest(new{error=e.Message});}});
        app.MapGet("/api/comparisons/{id}",async(HttpContext c,string id)=>{if(!Auth(c))return Results.StatusCode(403);try{return Results.Json(await Load(id),QualityAnalysis.Json);}catch(Exception e){return Results.BadRequest(new{error=e.Message});}});
        app.MapGet("/api/comparisons/{id}/{lane:int}/{asset}",(HttpContext c,string id,int lane,string asset)=>
        {
            if(!Auth(c))return Results.StatusCode(403);
            if(lane<0||lane>20||asset is not ("preview.wav" or "spectrum.png"))return Results.NotFound();
            try{string file=Path.Combine(Folder(id),lane.ToString(),asset);return File.Exists(file)?Results.File(file,asset.EndsWith("wav")?"audio/wav":"image/png",enableRangeProcessing:true):Results.NotFound();}catch(ArgumentException){return Results.NotFound();}
        });
        app.MapPost("/api/comparisons/{id}/notes",async(HttpContext c,string id,LaneNoteRequest request)=>
        {
            if(!Auth(c))return Results.StatusCode(403);var gate=Locks.GetOrAdd(id,_=>new(1,1));if(!await gate.WaitAsync(0))return Results.Conflict(new{error="Analysis still running"});
            try{var job=await Load(id);if(request.Lane<0||request.Lane>=job.Lanes.Count||!double.IsFinite(request.OffsetMs)||Math.Abs(request.OffsetMs)>600000)throw new ArgumentException("Invalid lane or offset");job.Lanes[request.Lane].OffsetMs=request.OffsetMs;job.Lanes[request.Lane].Note=(request.Note??"")[..Math.Min(request.Note?.Length??0,4000)];await Save(job);return Results.Ok();}catch(Exception e){return Results.BadRequest(new{error=e.Message});}finally{gate.Release();}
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
                var result=await AudioReplacement.Apply(original,winner,Folder(id),request.PreserveMetadata);job.Outcome="Replaced with "+Path.GetFileName(winner.Path)+"; verified backup available.";await Save(job);return Results.Json(result,QualityAnalysis.Json);
            }catch(Exception e){AppLog.Write("replacement: "+e);return Results.BadRequest(new{error=e.Message});}finally{gate.Release();}
        });
        app.MapPost("/api/comparisons/{id}/undo",async(HttpContext c,string id)=>{if(!Auth(c))return Results.StatusCode(403);try{var result=await AudioReplacement.Undo(Folder(id));var job=await Load(id);job.Outcome="Original restored from verified backup.";await Save(job);return Results.Json(result,QualityAnalysis.Json);}catch(Exception e){return Results.BadRequest(new{error=e.Message});}});
    }
}
