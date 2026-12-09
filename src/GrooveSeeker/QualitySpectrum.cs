using System.Numerics;
internal record SpectralEvidence(int WindowSize,int SampledWindows,double[] BandDensityDb,double? CutoffHz,double CutoffPrevalence,string Verdict,string NoiseObservation,string HumObservation);
internal static class QualitySpectrum
{
    internal static SpectralEvidence Analyze(string pcm,int rate,int channels)
    {
        const int size=8192;using var stream=File.OpenRead(pcm);using var reader=new BinaryReader(stream);
        long total=stream.Length/(4*channels);var powers=new double[size/2];int windows=0,cutoffs=0;var observed=new List<double>();
        for(long start=0;start+size<=total;start+=Math.Max(size,rate))for(int channel=0;channel<channels;channel++)
        {
            QualityAnalysis.Cancellation.Value.ThrowIfCancellationRequested();stream.Position=start*4*channels;var fft=new Complex[size];
            for(int i=0;i<size;i++){for(int c=0;c<channels;c++){float sample=reader.ReadSingle();if(c==channel)fft[i]=sample*(.5-.5*Math.Cos(2*Math.PI*i/(size-1)));}}
            SpectrumAnalysis.Transform(fft);var p=new double[size/2];for(int i=0;i<p.Length;i++){p[i]=fft[i].Magnitude*fft[i].Magnitude;powers[i]+=p[i];}
            double? cutoff=FindCutoff(p,rate,size);if(cutoff.HasValue){cutoffs++;observed.Add(cutoff.Value);}windows++;
        }
        double[] bands=Enumerable.Range(0,Math.Max(1,rate/2000)).Select(b=>{var bins=powers.Where((_,i)=>i*rate/(double)size>=b*1000&&i*rate/(double)size<(b+1)*1000).ToArray();return bins.Length==0?0:bins.Average();}).ToArray();
        double max=Math.Max(1e-20,bands.Max());var db=bands.Select(p=>Math.Round(10*Math.Log10(Math.Max(p,1e-20)/max),1)).ToArray();
        double prevalence=windows==0?0:cutoffs/(double)windows;double? edge=observed.Count==0?null:observed.Order().ElementAt(observed.Count/2);
        bool hum=false;double humDb=0;int humHz=0;foreach(int hz in new[]{50,60,100,120,150,180}){int bin=(int)Math.Round(hz*size/(double)rate);if(bin<2||bin+7>=powers.Length)continue;double peak=Math.Max(powers[bin],Math.Max(powers[bin-1],powers[bin+1]));double local=(powers[bin-6]+powers[bin-5]+powers[bin-4]+powers[bin+4]+powers[bin+5]+powers[bin+6])/6;double prom=10*Math.Log10(Math.Max(peak,1e-20)/Math.Max(local,1e-20));if(prom>humDb&&peak>max*1e-4){humDb=prom;humHz=hz;}}hum=humDb>=9;
        return new(size,windows,db,edge,prevalence,prevalence>.35?$"Suspected bandwidth limitation near {edge:F0} Hz in {prevalence:P0} of sampled windows; possible lossy history, not proof of transcoding.":"Inconclusive: no persistent sharp high-frequency cutoff detected. Lossless origin is not established.","Quiet-region level must be interpreted with the waveform; no clean reference SNR is available.",hum?$"Narrow 50/60 Hz energy detected ({humHz} Hz, +{humDb:F0} dB over neighbours); tonal music can mimic hum. Audition quiet regions.":"No strong narrow 50/60 Hz warning in sampled spectrum.");
    }
    private static double? FindCutoff(double[] power,int rate,int size)
    {
        double Band(int from,int to){int a=Math.Clamp((int)(from*(double)size/rate),0,power.Length-1),b=Math.Clamp((int)(to*(double)size/rate),a+1,power.Length);return power[a..b].Average();}
        double basePower=Band(1000,10000);int best=0;double bestRatio=0;
        for(int hz=14000;hz<=Math.Min(21500,rate/2-700);hz+=125)
        {
            double below=Band(hz-600,hz-100),above=Band(hz+100,hz+600);
            if(below<basePower*.0001)continue;double ratio=below/Math.Max(above,1e-30);
            if(ratio>bestRatio){bestRatio=ratio;best=hz;}
        }
        if(bestRatio<100)return null;
        double level=Math.Sqrt(Band(best-600,best-100)*Math.Max(Band(best+100,best+600),1e-30));
        int from=Math.Max(1,(int)((best-400)*(double)size/rate)),to=Math.Min(power.Length-3,(int)((best+400)*(double)size/rate));
        for(int i=from;i<=to;i++)if((power[i]+power[i+1]+power[i+2])/3<level)return Math.Round(i*rate/(double)size/10)*10;
        return best;
    }
}
