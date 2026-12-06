internal static class QualityPolicy
{
    internal static (int Candidate,string Reason) Choose(IReadOnlyList<ComparisonLane> lanes)
    {
        if(lanes.Count<2||!lanes[0].Original||lanes[0].Metrics is not {} original)return(-1,"No analyzed local original.");
        bool lossy=Path.GetExtension(original.Path).ToLowerInvariant() is ".mp3" or ".ogg" or ".opus" or ".aac";
        if(!lossy)return(-1,"Original is not a recognized lossy input; mastering preference requires review.");
        for(int i=1;i<lanes.Count;i++)
        {
            var lane=lanes[i];var m=lane.Metrics;var a=lane.Alignment;var f=lane.Fingerprint;
            if(m is null||a is null||f is null||lane.Error is not null)continue;
            if(Path.GetExtension(m.Path).ToLowerInvariant() is not (".flac" or ".wav" or ".aiff" or ".alac" or ".ape" or ".wv"))continue;
            if(m.AudioIdentity==original.AudioIdentity)continue;
            if(m.Channels!=original.Channels||m.SampleRate<original.SampleRate)continue;
            if(a.Confidence<.95||a.ResidualMs>3||Math.Abs(a.Rate-1)>.00005||a.SharedStart>.1||a.SharedEnd<original.Duration-.1)continue;
            if(f.FingerprintBitSimilarity<.95||f.ReferenceCoverage<.98||f.SegmentSimilarities.Any(s=>s<.9))continue;
            if(m.Events.Any(e=>e.Kind is "clipping" or "impulse")||m.Spectral is null||m.Spectral.CutoffPrevalence>.2)continue;
            // A container change alone is not an improvement. Require measured bandwidth evidence.
            if(original.Spectral is not {CutoffPrevalence: >= .6,CutoffHz: not null} os)continue;
            int cutoffBand=(int)(os.CutoffHz.Value/1000);int improvedBands=0;
            for(int b=cutoffBand;b<Math.Min(os.BandDensityDb.Length,m.Spectral.BandDensityDb.Length);b++)
                if(m.Spectral.BandDensityDb[b]>-60&&m.Spectral.BandDensityDb[b]-os.BandDensityDb[b]>=6)improvedBands++;
            if(improvedBands<3)continue;
            if(m.TruePeakDb is null||m.TruePeakDb>0||m.Lufs is null||original.Lufs is null||Math.Abs(m.Lufs.Value-original.Lufs.Value)>1)continue;
            if(m.Duration>original.Duration+2)continue;
            return(i,"Rule-qualified lossless candidate: strong whole-track match, complete overlap, measured bandwidth extension, similar loudness, no detected clipping/impulse or persistent cutoff. Source provenance is not proven.");
        }
        return(-1,"No candidate meets the conservative automatic rules. Original retained; manual comparison available.");
    }
}
