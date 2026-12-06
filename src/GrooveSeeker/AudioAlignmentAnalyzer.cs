internal record AlignmentAnchor(double ReferenceTime,double OffsetSeconds,double Correlation);
internal record AudioAlignment(double OffsetSeconds,double Rate,double Confidence,double ResidualMs,double SharedStart,double SharedEnd,string Relationship,AlignmentAnchor[] Anchors);
internal static class AudioAlignmentAnalyzer
{
    internal static float[] Read(string path) { byte[] bytes=File.ReadAllBytes(path);var samples=new float[bytes.Length/4];Buffer.BlockCopy(bytes,0,samples,0,bytes.Length);return samples; }
    internal static AudioAlignment Align(float[] a,float[] b)
    {
        const int rate=2000;
        double[] Envelope(float[] x) { var e=new double[x.Length/40]; for(int i=0;i<e.Length;i++){double p=0;for(int j=0;j<40;j++)p+=x[i*40+j]*x[i*40+j];e[i]=Math.Sqrt(p/40);}return e; }
        var ea=Envelope(a);var eb=Envelope(b);double best=-2;int shift=0;
        for(int o=-1500;o<=1500;o++)
        {
            double xy=0,xx=0,yy=0,sx=0,sy=0;int n=0;
            for(int i=Math.Max(0,-o);i<Math.Min(ea.Length,eb.Length-o);i+=5){double x=ea[i],y=eb[i+o];xy+=x*y;xx+=x*x;yy+=y*y;sx+=x;sy+=y;n++;}
            if(n<100)continue;double c=(xy-sx*sy/n)/Math.Sqrt(Math.Max(1e-20,(xx-sx*sx/n)*(yy-sy*sy/n)));
            if(c>best){best=c;shift=o;}
        }
        var anchors=new List<AlignmentAnchor>();int length=Math.Min(a.Length,b.Length);
        foreach(double fraction in new[]{0.15,0.5,0.85})
        {
            int center=(int)(length*fraction),start=Math.Max(0,center-2000),end=Math.Min(a.Length,start+4000);double high=-1;
            // Local content anchors can have different offsets after edits or speed drift.
            int anchorShift=shift;double localBest=-2;int ec=center/40,es=Math.Max(0,ec-100),ee=Math.Min(ea.Length,ec+100);
            for(int o=-1500;o<=1500;o++)
            {
                if(es+o<0||ee+o>eb.Length)continue;
                double xy=0,xx=0,yy=0,sx=0,sy=0;int n=ee-es;
                for(int i=es;i<ee;i++){double x=ea[i],y=eb[i+o];xy+=x*y;xx+=x*x;yy+=y*y;sx+=x;sy+=y;}
                double c=(xy-sx*sy/n)/Math.Sqrt(Math.Max(1e-20,(xx-sx*sx/n)*(yy-sy*sy/n)));
                if(c>localBest){localBest=c;anchorShift=o;}
            }
            int lag=anchorShift*40;
            foreach(int hypothesis in new[]{anchorShift,shift}.Distinct())
            for(int o=hypothesis*40-500;o<=hypothesis*40+500;o++)
            {
                if(start+o<0||end+o>b.Length)continue;
                double xy=0,xx=0,yy=0;
                for(int i=start;i<end;i+=2){double x=a[i],y=b[i+o];xy+=x*y;xx+=x*x;yy+=y*y;}
                double c=Math.Abs(xy)/Math.Sqrt(Math.Max(1e-20,xx*yy));if(c>high){high=c;lag=o;}
            }
            if(high>=0)anchors.Add(new(center/(double)rate,lag/(double)rate,high));
        }
        var strong=anchors.Where(x=>x.Correlation>=0.65).ToArray();double offset=shift/50.0,slope=0,residual=999;
        if(strong.Length>0)offset=strong.Average(x=>x.OffsetSeconds);
        if(strong.Length>=2){double t=strong.Average(x=>x.ReferenceTime),v=strong.Average(x=>x.OffsetSeconds);slope=strong.Sum(x=>(x.ReferenceTime-t)*(x.OffsetSeconds-v))/Math.Max(1e-20,strong.Sum(x=>Math.Pow(x.ReferenceTime-t,2)));offset=v-slope*t;residual=Math.Sqrt(strong.Average(x=>Math.Pow(x.OffsetSeconds-offset-slope*x.ReferenceTime,2)))*1000;}
        double confidence=anchors.Count==0?0:anchors.Average(x=>x.Correlation),scale=1+slope;
        double from=Math.Max(0,-offset/scale),to=Math.Min(a.Length/(double)rate,(b.Length/(double)rate-offset)/scale);
        bool aligned=strong.Length==3&&residual<15&&Math.Abs(slope)<0.005;
        string relation=aligned?(from>0.5||a.Length/(double)rate-to>0.5?"Probable trim or truncation; review missing reference audio":"Consistent recording alignment") : "Inconclusive or different edit/mix; manual alignment required";
        return new(offset,scale,confidence,residual,from,Math.Max(from,to),relation,anchors.ToArray());
    }
}
