using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

internal record AudioEvent(string Kind, double Start, double End, int Channel, string Detail);
internal record QualityMetrics(string Path, string Hash, string AudioIdentity, int SampleRate, int Channels, long Bytes, double Duration,
    double? Lufs, double? TruePeakDb, double? LoudnessRange, double PeakDb, double RmsDb, double CrestDb,
    double[] ChannelDc, double[] ChannelRmsDb, double StereoCorrelation, double[] Envelope, List<AudioEvent> Events, string SpectrumVerdict, string[] Notes) { public int Version {get;init;} public SpectralEvidence? Spectral {get;init;} public int? BitrateKbps {get;init;} public int? BitDepth {get;init;} public string? PcmMd5 {get;init;} public string? Pcm16Md5 {get;init;} public double? CrackleRate {get;init;} }
internal static class QualityAnalysis
{
    internal const int CurrentVersion = 11;
    internal static readonly AsyncLocal<CancellationToken> Cancellation = new();
    internal static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
    static int? BitDepthOf(string path) { try { using var f = TagLib.File.Create(path); int b = f.Properties.BitsPerSample; if (b > 0) return b; } catch { } return FlacBits(path); }
    static int? FlacBits(string path) { try { using var fs = File.OpenRead(path); var buf = new byte[(int)Math.Min(fs.Length, 4 << 20)]; fs.ReadExactly(buf); for (int i = 0; i + 22 < buf.Length; i++) if (buf[i] == 'f' && buf[i+1] == 'L' && buf[i+2] == 'a' && buf[i+3] == 'C' && (buf[i+4] & 0x7f) == 0) { int s = i + 8; int b = (((buf[s+12] & 1) << 4) | (buf[s+13] >> 4)) + 1; return b is >= 4 and <= 32 ? b : null; } } catch { } return null; }
    static async Task<string?> PcmMd5Async(string path, string codec) { var m = Regex.Match(await Ffmpeg("-v","error","-nostdin","-i",path,"-map","0:a:0","-vn","-c:a",codec,"-f","md5","-"), "MD5=([0-9a-f]{32})"); return m.Success ? m.Groups[1].Value : null; }
    internal static async Task<string> Ffmpeg(params string[] args)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("GROOVE_FFMPEG") ?? "ffmpeg") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("Cannot start FFmpeg");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation.Value); timeout.CancelAfter(TimeSpan.FromHours(2));
        var error = process.StandardError.ReadToEndAsync(); var output = process.StandardOutput.ReadToEndAsync();
        try { await process.WaitForExitAsync(timeout.Token); }
        finally { if (!process.HasExited) { process.Kill(true); await process.WaitForExitAsync(); } }
        string log = await error; string stdout=await output;
        if (process.ExitCode != 0) throw new InvalidDataException("FFmpeg: " + log[^Math.Min(log.Length, 4000)..]);
        return log+stdout;
    }
    internal static async Task<double?> SharedLoudness(string path,double start,double duration)
    {
        string log=await Ffmpeg("-hide_banner","-nostdin","-i",path,"-ss",start.ToString("R",CultureInfo.InvariantCulture),"-t",duration.ToString("R",CultureInfo.InvariantCulture),"-map","0:a:0","-vn","-af","loudnorm=I=-23:TP=-1:LRA=11:print_format=json","-f","null","-");
        int begin=log.LastIndexOf('{'),end=log.LastIndexOf('}');if(begin<0||end<begin)return null;
        using var json=JsonDocument.Parse(log[begin..(end+1)]);return double.TryParse(json.RootElement.GetProperty("input_i").GetString(),NumberStyles.Float,CultureInfo.InvariantCulture,out double value)&&double.IsFinite(value)?value:null;
    }
    public static async Task<QualityMetrics> Analyze(string path, string folder, Action<string> progress)
    {
        Directory.CreateDirectory(folder);
        string hash = await FileIdentity.Sha256Async(path), cache = System.IO.Path.Combine(folder,"metrics.json");
        if (File.Exists(cache)) { var old = JsonSerializer.Deserialize<QualityMetrics>(await File.ReadAllTextAsync(cache), Json); bool hasPreview = File.Exists(System.IO.Path.Combine(folder,"preview.flac")) || File.Exists(System.IO.Path.Combine(folder,"preview.wav")); if (old?.Version == CurrentVersion && old.Hash == hash && hasPreview && File.Exists(System.IO.Path.Combine(folder,"alignment.f32")) && File.Exists(System.IO.Path.Combine(folder,"spectrum.png"))) { if (old.PcmMd5 == null) { old = old with { BitDepth = BitDepthOf(path) }; old = old with { PcmMd5 = await PcmMd5Async(path,"pcm_s32le"), Pcm16Md5 = await PcmMd5Async(path,"pcm_s16le") }; await File.WriteAllTextAsync(cache, JsonSerializer.Serialize(old, Json)); } return old; } }
        using var tags = TagLib.File.Create(path);
        int rate = tags.Properties.AudioSampleRate, channels = tags.Properties.AudioChannels;
        if (rate <= 0 || channels is < 1 or > 8 || tags.Properties.Duration.TotalHours > 4) throw new InvalidDataException("Unsupported rate, channels, or duration (maximum four hours).");
        progress("Full decode, loudness and integrity: " + System.IO.Path.GetFileName(path));
        string pcm = System.IO.Path.Combine(folder,"native.f32");
        string log = await Ffmpeg("-hide_banner","-nostdin","-y","-i",path,"-map","0:a:0","-vn","-af","loudnorm=I=-23:TP=-1:LRA=11:print_format=json","-f","null","-");
        double? Metric(string name) { var m = Regex.Match(log,"\""+name+"\"\\s*:\\s*\"([^\"]+)\""); return double.TryParse(m.Groups[1].Value,NumberStyles.Float,CultureInfo.InvariantCulture,out var n)&&double.IsFinite(n)?n:null; }
        string pcmLog = await Ffmpeg("-v","error","-nostdin","-y","-i",path,"-map","0:a:0","-vn","-c:a","pcm_f32le","-f","f32le",pcm);
        bool hadDecodeWarning = log.Contains("Invalid data", StringComparison.OrdinalIgnoreCase) || pcmLog.Contains("Invalid data", StringComparison.OrdinalIgnoreCase) || pcmLog.Contains("Error", StringComparison.OrdinalIgnoreCase);
        QualityMetrics result;
        try { result = InspectPcm(pcm,path,hash,rate,channels,Metric("input_i"),Metric("input_tp"),Metric("input_lra")); var spectral=QualitySpectrum.Analyze(pcm,rate,channels); var (crackle,dense)=Crackle(pcm,rate,channels); var ev=result.Events.Where(e=>e.Kind!="crackle").ToList(); foreach(var t in dense.Take(400))ev.Add(new("crackle",t,t+1,-1,"Dense high-frequency ticks in this second; likely vinyl surface noise.")); result=result with{Spectral=spectral,SpectrumVerdict=spectral.Verdict,CrackleRate=crackle,Events=ev}; }
        finally { if(File.Exists(pcm))File.Delete(pcm); }
        progress("Audio identity and listening preview: " + System.IO.Path.GetFileName(path));
        int? bitrateKbps = null;
        try { using var tf = TagLib.File.Create(path); if (tf.Properties.AudioBitrate > 0) bitrateKbps = tf.Properties.AudioBitrate; } catch { }
        var extraNotes = new List<string>{(await Ffmpeg("-version")).Split('\n')[0],$"Analysis algorithm: quality-v{CurrentVersion}; alignment: three-anchor normalized waveform correlation at 2 kHz."};
        if (hadDecodeWarning) extraNotes.Add("Decoder warning: minor corrupt frame or trailing garbage skipped during decode.");
        result = result with { Version=CurrentVersion, BitrateKbps = bitrateKbps, BitDepth = BitDepthOf(path), PcmMd5 = await PcmMd5Async(path,"pcm_s32le"), Pcm16Md5 = await PcmMd5Async(path,"pcm_s16le"), AudioIdentity = await AudioIdentity.CalculateAsync(path), Notes=result.Notes.Concat(extraNotes).ToArray() };
        await Ffmpeg("-v","error","-nostdin","-y","-i",path,"-map","0:a:0","-vn","-ac","2","-ar","48000","-c:a","flac","-compression_level","4",System.IO.Path.Combine(folder,"preview.flac"));
        await Ffmpeg("-v","error","-nostdin","-y","-i",path,"-map","0:a:0","-vn","-ac","1","-ar","2000","-f","f32le",System.IO.Path.Combine(folder,"alignment.f32"));
        progress("Full-track spectrogram: " + System.IO.Path.GetFileName(path));
        await Ffmpeg("-v","error","-nostdin","-y","-i",path,"-lavfi","showspectrumpic=s=3200x1280:mode=separate:legend=0:scale=log:fscale=lin:drange=100:limit=0:stop=24000","-frames:v","1",System.IO.Path.Combine(folder,"spectrum.png"));
        if (await FileIdentity.Sha256Async(path) != hash) throw new IOException("Source changed during analysis. Run again.");
        await File.WriteAllTextAsync(cache,JsonSerializer.Serialize(result,Json)); return result;
    }
    internal static double Db(double x) => Math.Round(20*Math.Log10(Math.Max(x,1e-10)),2);
    internal static QualityMetrics InspectPcm(string pcm,string path,string hash,int rate,int channels,double? lufs,double? tp,double? lra)
    {
        using var reader = new BinaryReader(File.OpenRead(pcm));
        long frames=reader.BaseStream.Length/(4*channels), index=0; int window=Math.Max(1,rate/200);
        var sums=new double[channels]; var powers=new double[channels]; var prev=new double[channels]; var prev2=new double[channels]; var residual=new double[channels]; var fastResidual=new double[channels]; var localPower=new double[channels]; var lastImpulse=Enumerable.Repeat(-(long)rate,channels).ToArray(); int impulseCooldown=Math.Max(1,rate/10); var clipped=new int[channels]; var lastClip=Enumerable.Repeat(-(long)rate,channels).ToArray(); int clipCooldown=Math.Max(1,rate/2);
        double peak=0,cross=0; var envelope=new List<double>();var events=new List<AudioEvent>();double quietStart=-1;double blockPower=0;int blockFrames=0;long clicks=0;var channelBlock=new double[channels];var channelQuiet=Enumerable.Repeat(-1.0,channels).ToArray();long clicksThisSecond=0;
        void Event(string kind,double start,double end,int c,string detail) { if(events.Count<2000) events.Add(new(kind,Math.Max(0,start),end,c,detail)); }
        var frame=new double[channels];
        while(index<frames)
        {
            if(index%rate==0)Cancellation.Value.ThrowIfCancellationRequested();
            for(int c=0;c<channels;c++)
            {
                double x=reader.ReadSingle(); if(!double.IsFinite(x))throw new InvalidDataException("Non-finite PCM sample");frame[c]=x;
                sums[c]+=x;powers[c]+=x*x;peak=Math.Max(peak,Math.Abs(x));blockPower+=x*x/channels;channelBlock[c]+=x*x;
                clipped[c]=Math.Abs(x)>=0.9999?clipped[c]+1:0;
                if(clipped[c]==6 && index-lastClip[c]>=clipCooldown){lastClip[c]=index;Event("clipping",(index-5)/(double)rate,index/(double)rate,c,"Six consecutive near-full-scale samples (flat-top clipping); inspect intentional distortion.");}
                double r=Math.Abs(x-2*prev[c]+prev2[c]);
                double localRms=Math.Sqrt(localPower[c]);
                if(index>rate && index-lastImpulse[c]>=impulseCooldown && r>0.035 && r>30*Math.Max(residual[c],0.0002) && r>18*Math.Max(fastResidual[c],0.0002) && (Math.Abs(x)>7*Math.Max(localRms,0.001) || r>1.2)) { clicks++;clicksThisSecond++;lastImpulse[c]=index; Event("impulse",index/(double)rate,index/(double)rate,c,"Isolated click/pop standing sharply above local background; inspect for vinyl pop or digital glitch."); }
                residual[c]=residual[c]*0.9995+r*0.0005;fastResidual[c]=fastResidual[c]*0.99+r*0.01;localPower[c]=localPower[c]*0.9995+(x*x)*0.0005;prev2[c]=prev[c];prev[c]=x;
            }
            if(channels>=2)cross+=frame[0]*frame[1];index++;blockFrames++;
            if(index%rate==0){if(clicksThisSecond>=6)Event("crackle",index/(double)rate-1,index/(double)rate,-1,$"{clicksThisSecond} isolated clicks/pops in one second; possible vinyl crackle or digital dropouts.");clicksThisSecond=0;}
            if(blockFrames==window||index==frames)
            {
                double rms=Math.Sqrt(blockPower/blockFrames);envelope.Add(rms);
                for(int c=0;c<channels;c++){double crms=Math.Sqrt(channelBlock[c]/blockFrames);if(crms<0.0001&&channelQuiet[c]<0)channelQuiet[c]=(index-blockFrames)/(double)rate;
                    if(crms>=0.0001&&channelQuiet[c]>=0){double end=(index-blockFrames)/(double)rate;if(end-channelQuiet[c]>=.06&&rms>.001)Event("channel-gap",channelQuiet[c],end,c,"Channel silence while other channels carry audio; inspect intentional stereo effects.");channelQuiet[c]=-1;}channelBlock[c]=0;}

                if(rms<0.0001&&quietStart<0)quietStart=(index-blockFrames)/(double)rate;
                if(rms>=0.0001&&quietStart>=0) { if((index-blockFrames)/(double)rate-quietStart>=1.0)Event("silence",quietStart,(index-blockFrames)/(double)rate,-1,"Below -80 dBFS for >= 1 s; may be a musical rest or gap.");quietStart=-1; }
                blockPower=0;blockFrames=0;
            }
        }
        if(frames==0)throw new InvalidDataException("Empty decoded audio");
        if(quietStart>=0 && frames/(double)rate-quietStart>=1.0)Event("silence",quietStart,frames/(double)rate,-1,"Trailing silence (>= 1 s)");
        double rmsAll=Math.Sqrt(powers.Sum()/(frames*channels));
        if(envelope.Take(20).Average()>0.01)Event("boundary",0,0.1,-1,"Audio starts above -40 dBFS; possible abrupt start or album segue.");
        if(envelope.TakeLast(20).Average()>0.01)Event("boundary",Math.Max(0,frames/(double)rate-0.1),frames/(double)rate,-1,"Audio ends above -40 dBFS; possible abrupt end or album segue.");
        return new(path,hash,"",rate,channels,new FileInfo(path).Length,frames/(double)rate,lufs,tp,lra,Db(peak),Db(rmsAll),Math.Round(Db(peak)-Db(rmsAll),2),sums.Select(x=>x/frames).ToArray(),powers.Select(x=>Db(Math.Sqrt(x/frames))).ToArray(),channels>=2?cross/Math.Max(1e-20,Math.Sqrt(powers[0]*powers[1])):1,envelope.ToArray(),events,"Inconclusive: inspect spectrogram; bandwidth alone cannot establish encoding history.",new[]{$"Quietest 10% envelope threshold: {Db(envelope.Order().ElementAt(envelope.Count/10)):F1} dBFS; not a measured noise floor or SNR.","Full native-rate PCM coverage. Loudness and true peak from FFmpeg loudnorm input measurements.","Impulse, silence and boundary detectors are heuristic, not calibrated defect verdicts. Event display capped at 2000.",$"Impulse detections: {clicks}; density: {clicks/(frames/(double)rate)*60:F1}/minute. Preview is 48 kHz 16-bit stereo; source measurements retain native format."});
    }
    // Vinyl crackle: count 1 ms peaks above 6 kHz that stand 8x over the 41 ms median of the same band. Tuned on labelled samples (vinyl rips ~55-290/min, clean 4-15/min).
    internal static (double PerMinute,List<double> DenseSeconds) Crackle(string pcm,int rate,int channels)
    {
        (double b0,double b1,double b2,double a1,double a2) Hp(double q){double w=2*Math.PI*6000/rate,c=Math.Cos(w),al=Math.Sin(w)/(2*q),a0=1+al;return((1+c)/2/a0,-(1+c)/a0,(1+c)/2/a0,-2*c/a0,(1-al)/a0);}
        var f1=Hp(0.5412);var f2=Hp(1.3066);double x1=0,x2=0,y1=0,y2=0,u1=0,u2=0,v1=0,v2=0;
        using var reader=new BinaryReader(File.OpenRead(pcm));long frames=reader.BaseStream.Length/(4*channels);int F=Math.Max(1,rate/1000);
        var peaks=new List<float>((int)(frames/F)+1);double pk=0;
        for(long i=0;i<frames;i++)
        {
            if(i%rate==0)Cancellation.Value.ThrowIfCancellationRequested();
            double x=0;for(int c=0;c<channels;c++)x+=reader.ReadSingle();x/=channels;
            double y=f1.b0*x+f1.b1*x1+f1.b2*x2-f1.a1*y1-f1.a2*y2;x2=x1;x1=x;y2=y1;y1=y;
            double z=f2.b0*y+f2.b1*u1+f2.b2*u2-f2.a1*v1-f2.a2*v2;u2=u1;u1=y;v2=v1;v1=z;
            pk=Math.Max(pk,Math.Abs(z));if((i+1)%F==0){peaks.Add((float)pk);pk=0;}
        }
        int n=peaks.Count,count=0;bool was=false;var win=new float[41];var perSecond=new Dictionary<int,int>();
        for(int k=0;k<n;k++)
        {
            int a=Math.Max(0,k-20),b=Math.Min(n,k+21);peaks.CopyTo(a,win,0,b-a);Array.Sort(win,0,b-a);double med=win[(b-a)/2]+1e-7;
            bool hit=peaks[k]>8*med;if(hit&&!was){count++;int sec=k*F/rate;perSecond[sec]=perSecond.GetValueOrDefault(sec)+1;}was=hit;
        }
        double minutes=Math.Max(frames/(double)rate/60,1e-6);
        return(Math.Round(count/minutes,1),perSecond.Where(p=>p.Value>=4).Select(p=>(double)p.Key).Order().ToList());
    }
}
