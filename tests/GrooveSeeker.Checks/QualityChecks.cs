internal static class QualityChecks
{
    public static async Task Run()
    {
        void Check(bool condition,string message){if(!condition)throw new Exception(message);}
        var random=new Random(19);var a=new float[2000*20];for(int i=0;i<a.Length;i++)a[i]=(float)((random.NextDouble()-.5)*(.1+.3*Math.Sin(i/1700.0)*Math.Sin(i/1700.0)));
        var b=new float[a.Length+4000];for(int i=0;i<a.Length;i++)b[i+4000]=a[i]*.4f;
        var aligned=AudioAlignmentAnalyzer.Align(a,b);
        Check(Math.Abs(aligned.OffsetSeconds-2)<.002&&aligned.Confidence>.99,"Alignment failed on padding plus gain change");
        const double drift=1.0001;var drifting=new float[(int)(a.Length*drift)+4000];
        for(int i=4000;i<drifting.Length;i++){double source=(i-4000)/drift;int at=(int)source;if(at+1<a.Length)drifting[i]=(float)(a[at]*(1-source+at)+a[at+1]*(source-at));}
        var driftAlignment=AudioAlignmentAnalyzer.Align(a,drifting);
        Check(Math.Abs(driftAlignment.Rate-drift)<.00004,"Alignment did not estimate clock drift: "+System.Text.Json.JsonSerializer.Serialize(driftAlignment));
        var unrelated=new float[a.Length];for(int i=0;i<a.Length;i++)unrelated[i]=(float)(random.NextDouble()-.5);
        Check(AudioAlignmentAnalyzer.Align(a,unrelated).Confidence<.3,"Unrelated audio falsely aligned");
        string root=Path.Combine(Path.GetTempPath(),"groove-quality-check-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try
        {
            string original=Path.Combine(root,"original.wav"),candidate=Path.Combine(root,"candidate.flac"),analysis=Path.Combine(root,"analysis"),journal=Path.Combine(root,"journal");Directory.CreateDirectory(journal);
            await QualityAnalysis.Ffmpeg("-v","error","-f","lavfi","-i","sine=frequency=440:duration=3:sample_rate=44100","-c:a","pcm_s16le",original);
            await QualityAnalysis.Ffmpeg("-v","error","-i",original,"-af","volume=0.5",candidate);
            using(var tags=TagLib.File.Create(original)){tags.Tag.Title="Original title";if(tags.GetTag(TagLib.TagTypes.Id3v2,true) is TagLib.Id3v2.Tag id3){TagLib.Id3v2.UserTextInformationFrame.Get(id3,"mm_tags",true).Text=["World","Latin"];TagLib.Id3v2.UserTextInformationFrame.Get(id3,"MM_META",true).Text=["ftrack"];}tags.Save();}
            var first=await QualityAnalysis.Analyze(original,Path.Combine(analysis,"0"),_=>{});var second=await QualityAnalysis.Analyze(candidate,Path.Combine(analysis,"1"),_=>{});
            Check(Math.Abs(first.Duration-3)<.01&&first.Lufs is not null,"Full-file loudness / duration absent");
            Check(Math.Abs((second.Lufs!.Value-first.Lufs!.Value)+6.02)<.3,"Loudness delta wrong for half gain");
            string defects=Path.Combine(root,"defects.f32");
            using(var writer=new BinaryWriter(File.Create(defects)))for(int i=0;i<44100*3;i++){float v=(float)(.1*Math.Sin(i*.1));writer.Write(i is >= 50000 and <=50005?1f:v);writer.Write(i is >=60000 and <70000?0f:v);}
            var damaged=QualityAnalysis.InspectPcm(defects,defects,"fixture",44100,2,null,null,null);
            Check(damaged.Events.Any(e=>e.Kind=="clipping")&&damaged.Events.Any(e=>e.Kind=="channel-gap"),"Clipping/channel-gap events missing");
            var policyOriginal=first with{Path="original.mp3",AudioIdentity="original",Spectral=first.Spectral! with{CutoffPrevalence=1,CutoffHz=16000,BandDensityDb=Enumerable.Repeat(-80.0,22).ToArray()}};var policyCandidate=first with{Path="candidate.flac",AudioIdentity="different",Spectral=first.Spectral! with{CutoffPrevalence=0,BandDensityDb=Enumerable.Repeat(-30.0,22).ToArray()}};
            var lanes=new List<ComparisonLane>{new(){Original=true,Metrics=policyOriginal},new(){Metrics=policyCandidate,Alignment=new(0,1,1,0,0,3,"match",[]),Fingerprint=new("a","b",3,3,1,0,100,"fixture"){ReferenceCoverage=1,SegmentSimilarities=[1,1]}}};
            Check(QualityPolicy.Choose(lanes).Candidate==1,"Qualified policy candidate was rejected");
            lanes[1].Metrics=policyCandidate with{AudioIdentity="original"};Check(QualityPolicy.Choose(lanes).Candidate==-1,"Original-equivalent candidate passed policy");
            lanes[1].Metrics=policyCandidate;lanes[1].Alignment=lanes[1].Alignment! with{SharedEnd=1};Check(QualityPolicy.Choose(lanes).Candidate==-1,"Truncated candidate passed policy");
            var applied=await AudioReplacement.Apply(first,second,journal,true);
            Check(!File.Exists(original)&&File.Exists(applied.Destination)&&File.Exists(applied.Backup),"Replacement paths incorrect");
            using(var tags=TagLib.File.Create(applied.Destination)){Check(tags.Tag.Title=="Original title","Metadata not preserved");var xiph=tags.GetTag(TagLib.TagTypes.Xiph) as TagLib.Ogg.XiphComment;Check(xiph?.GetFirstField("MM_TAGS")=="World"&&xiph?.GetFirstField("MM_META")=="ftrack","Custom tags not preserved");}
            await AudioReplacement.Undo(journal);
            Check(File.Exists(original)&&!File.Exists(applied.Destination)&&await FileIdentity.Sha256Async(original)==first.Hash,"Undo did not restore exact original bytes");
            string sameOriginal=Path.Combine(root,"library.flac"),sameJournal=Path.Combine(root,"same-journal");Directory.CreateDirectory(sameJournal);File.Copy(candidate,sameOriginal);
            var sameMetrics=second with{Path=sameOriginal};await AudioReplacement.Apply(sameMetrics,second,sameJournal,false);await AudioReplacement.Undo(sameJournal);
            Check(await FileIdentity.Sha256Async(sameOriginal)==second.Hash,"Same-extension undo changed original bytes");
            string conflict=Path.ChangeExtension(original,".flac");await File.WriteAllTextAsync(conflict,"unrelated");
            bool conflictRefused=false;try{await AudioReplacement.Apply(first,second,journal,false);}catch(IOException){conflictRefused=true;}
            Check(conflictRefused&&await File.ReadAllTextAsync(conflict)=="unrelated","Unrelated destination overwritten");
            await File.AppendAllTextAsync(candidate,"changed");
            bool refused=false;try{await AudioReplacement.Apply(first,second,Path.Combine(root,"second"),false);}catch(IOException){refused=true;}Check(refused,"Changed candidate was not refused");
            string clean=Path.Combine(root,"clean.f32"),clicky=Path.Combine(root,"clicky.f32");
            using(var cw=new BinaryWriter(File.Create(clean)))using(var kw=new BinaryWriter(File.Create(clicky)))for(int i=0;i<44100*30;i++){float v=(float)(.3*Math.Sin(i*2*Math.PI*440/44100));cw.Write(v);kw.Write(i%(44100/3)==100?v+.5f:v);}
            Check(QualityAnalysis.Crackle(clean,44100,1).PerMinute<40,"Clean tone reported crackle");
            Check(QualityAnalysis.Crackle(clicky,44100,1).PerMinute>=150,"Clicks not reported as heavy crackle");
            Console.WriteLine("Quality, alignment, loudness, metadata, replacement and undo checks passed.");
        }
        finally{Directory.Delete(root,true);}
    }
}
