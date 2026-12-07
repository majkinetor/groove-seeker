using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

internal record AudioEvent(string Kind, double Start, double End, int Channel, string Detail);
internal record QualityMetrics(string Path, string Hash, string AudioIdentity, int SampleRate, int Channels, long Bytes, double Duration,
    double? Lufs, double? TruePeakDb, double? LoudnessRange, double PeakDb, double RmsDb, double CrestDb,
    double[] ChannelDc, double[] ChannelRmsDb, double StereoCorrelation, double[] Envelope, List<AudioEvent> Events, string SpectrumVerdict, string[] Notes) { public int Version {get;init;} public SpectralEvidence? Spectral {get;init;} public int? BitrateKbps {get;init;} }
internal static class QualityAnalysis
{
    internal const int CurrentVersion = 6;
    internal static readonly AsyncLocal<CancellationToken> Cancellation = new();
    internal static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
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
        if (File.Exists(cache)) { var old = JsonSerializer.Deserialize<QualityMetrics>(await File.ReadAllTextAsync(cache), Json); bool hasPreview = File.Exists(System.IO.Path.Combine(folder,"preview.flac")) || File.Exists(System.IO.Path.Combine(folder,"preview.wav")); if (old?.Version == CurrentVersion && old.Hash == hash && hasPreview && File.Exists(System.IO.Path.Combine(folder,"alignment.f32")) && File.Exists(System.IO.Path.Combine(folder,"spectrum.png"))) return old; }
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
        try { result = InspectPcm(pcm,path,hash,rate,channels,Metric("input_i"),Metric("input_tp"),Metric("input_lra")); var spectral=QualitySpectrum.Analyze(pcm,rate,channels); result=result with{Spectral=spectral,SpectrumVerdict=spectral.Verdict}; }
        finally { if(File.Exists(pcm))File.Delete(pcm); }
        progress("Audio identity and listening preview: " + System.IO.Path.GetFileName(path));
        int? bitrateKbps = null;
        try { using var tf = TagLib.File.Create(path); if (tf.Properties.AudioBitrate > 0) bitrateKbps = tf.Properties.AudioBitrate; } catch { }
        var extraNotes = new List<string>{(await Ffmpeg("-version")).Split('\n')[0],$"Analysis algorithm: quality-v{CurrentVersion}; alignment: three-anchor normalized waveform correlation at 2 kHz."};
        if (hadDecodeWarning) extraNotes.Add("Decoder warning: minor corrupt frame or trailing garbage skipped during decode.");
        result = result with { Version=CurrentVersion, BitrateKbps = bitrateKbps, AudioIdentity = await AudioIdentity.CalculateAsync(path), Notes=result.Notes.Concat(extraNotes).ToArray() };
        await Ffmpeg("-v","error","-nostdin","-y","-i",path,"-map","0:a:0","-vn","-ac","2","-ar","48000","-c:a","flac","-compression_level","4",System.IO.Path.Combine(folder,"preview.flac"));
        await Ffmpeg("-v","error","-nostdin","-y","-i",path,"-map","0:a:0","-vn","-ac","1","-ar","2000","-f","f32le",System.IO.Path.Combine(folder,"alignment.f32"));
        progress("Full-track spectrogram: " + System.IO.Path.GetFileName(path));
        await Ffmpeg("-v","error","-nostdin","-y","-i",path,"-lavfi","showspectrumpic=s=1200x480:mode=separate:legend=1:scale=log:fscale=lin:drange=100:limit=0:stop=24000","-frames:v","1",System.IO.Path.Combine(folder,"spectrum.png"));
        if (await FileIdentity.Sha256Async(path) != hash) throw new IOException("Source changed during analysis. Run again.");
        await File.WriteAllTextAsync(cache,JsonSerializer.Serialize(result,Json)); return result;
    }
    internal static double Db(double x) => Math.Round(20*Math.Log10(Math.Max(x,1e-10)),2);
    internal static QualityMetrics InspectPcm(string pcm,string path,string hash,int rate,int channels,double? lufs,double? tp,double? lra)
    {
        using var reader = new BinaryReader(File.OpenRead(pcm));
        long frames=reader.BaseStream.Length/(4*channels), index=0; int window=Math.Max(1,rate/50);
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
        if(envelope.Take(5).Average()>0.01)Event("boundary",0,0.1,-1,"Audio starts above -40 dBFS; possible abrupt start or album segue.");
        if(envelope.TakeLast(5).Average()>0.01)Event("boundary",Math.Max(0,frames/(double)rate-0.1),frames/(double)rate,-1,"Audio ends above -40 dBFS; possible abrupt end or album segue.");
        return new(path,hash,"",rate,channels,new FileInfo(path).Length,frames/(double)rate,lufs,tp,lra,Db(peak),Db(rmsAll),Math.Round(Db(peak)-Db(rmsAll),2),sums.Select(x=>x/frames).ToArray(),powers.Select(x=>Db(Math.Sqrt(x/frames))).ToArray(),channels>=2?cross/Math.Max(1e-20,Math.Sqrt(powers[0]*powers[1])):1,envelope.ToArray(),events,"Inconclusive: inspect spectrogram; bandwidth alone cannot establish encoding history.",new[]{$"Quietest 10% envelope threshold: {Db(envelope.Order().ElementAt(envelope.Count/10)):F1} dBFS; not a measured noise floor or SNR.","Full native-rate PCM coverage. Loudness and true peak from FFmpeg loudnorm input measurements.","Impulse, silence and boundary detectors are heuristic, not calibrated defect verdicts. Event display capped at 2000.",$"Impulse detections: {clicks}; density: {clicks/(frames/(double)rate)*60:F1}/minute. Preview is 48 kHz 16-bit stereo; source measurements retain native format."});
    }
}
