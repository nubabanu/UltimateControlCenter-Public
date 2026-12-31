namespace UltimateControlCenter.Services;

/// <summary>Find consistent dialogue timing across a whole cut. Avoid fitting isolated coincidences in dense subtitles.</summary>
public static class CinemaTiming
{
    private static readonly double[] Scales = [1, 1000d/1001, 1.001, 25d/24, 24d/25, 25025d/24000, 24000d/25025];
    public sealed record Fit(int DelayMs, double Speed, int Samples, int Before, int After, int[] Thirds, bool Reliable, string Reason, int Rival=0, int LaterReferences=0, int Algorithm=0);
    public const int CurrentAlgorithm=4;
    public static Fit MeasureWithCoverage(IEnumerable<long> starts,IEnumerable<long> reference,double seconds)
    {
        long[] cues=[..starts];
        long[] marks=[..reference];
        var fit=Measure(cues,marks);
        if(cues.Length<36 || marks.Length<36 || seconds<600 || !double.IsFinite(seconds))return fit;
        double end=cues.Max()*fit.Speed+fit.DelayMs;
        // A partial disc or edition may match perfectly in the first half. Later reference
        // dialogue together with a large uncovered interval makes a global shift unsafe.
        if (end < seconds*700 && marks.Count(t=>t>end+120_000)>=Math.Max(12,marks.Length/10))
            return fit with {Reliable=false,Reason="partial-subtitle"};
        return fit;
    }
    public static Fit Measure(IEnumerable<long> starts, IEnumerable<long> reference)
    {
        long[] cues = [.. starts.Where(t => t >= 0).Distinct().Order()];
        long[] marks = [.. reference.Where(t => t >= 0).Distinct().Order()];
        if (cues.Length < 36 || marks.Length < 36 || cues[^1] - cues[0] < 60_000 || marks.Length > 10 * cues.Length)
            return new(0, 1, cues.Length, 0, 0, [], false, "insufficient-reference");
        int step = Math.Max(1, (cues.Length + 2399) / 2400);
        cues = [.. cues.Where((_, i) => i % step == 0)];
        static long Nearest(long[] sorted, long value)
        {
            int k = Array.BinarySearch(sorted, value);
            if (k >= 0) return 0;
            k = ~k;
            long left = k == 0 ? long.MaxValue : sorted[k-1] - value;
            long right = k == sorted.Length ? long.MaxValue : sorted[k] - value;
            return Math.Abs(left) < Math.Abs(right) ? left : right;
        }
        // Fit on alternating cues. Reserve the rest to check early, middle and late dialogue.
        var candidates = new List<(double Speed, int Offset, int Score)>();
        foreach (double rate in Scales)
        {
            int[] bins = new int[2403];
            for (int i = 0; i < cues.Length; i += 2)
            {
                long t = (long)Math.Round(cues[i]*rate);
                int start = Array.BinarySearch(marks, t - 120000);
                for (int j = start < 0 ? ~start : start; j < marks.Length && marks[j] <= t + 120000; j++)
                    bins[1201 + (int)Math.Round((marks[j]-t)/100d)]++;
            }
            int top = 1;
            for (int j = 2; j < bins.Length-1; j++)
                if (bins[j-1]+bins[j]+bins[j+1] > bins[top-1]+bins[top]+bins[top+1]) top=j;
            int offset = (top-1201)*100;
            for (int it=0; it<2; it++)
            {
                int cur = offset;
                var deltas = cues.Where((_,i)=>i%2==0).Select(c=>Nearest(marks,(long)Math.Round(c*rate)+cur))
                    .Where(x=>Math.Abs(x)<=300).Order().ToArray();
                if (deltas.Length>0) offset+=(int)deltas[deltas.Length/2];
            }
            int score=cues.Where((_,i)=>i%2==0).Count(c=>Math.Abs(Nearest(marks,(long)Math.Round(c*rate)+offset))<=180);
            candidates.Add((rate,offset,score));
        }
        var best=candidates.OrderByDescending(c=>c.Score).First();
        int[] thirds=new int[3], total=new int[3];
        int before=0, after=0, baseline=0, n=0;
        for(int i=1;i<cues.Length;i+=2)
        {
            long t=(long)Math.Round(cues[i]*best.Speed)+best.Offset;
            int bin=3*i/cues.Length;
            total[bin]++;n++;
            if(Math.Abs(Nearest(marks,cues[i]))<=240) before++;
            if(Math.Abs(Nearest(marks,t))<=240){after++;thirds[bin]++;}
            if(Math.Abs(Nearest(marks,t+4137))<=240) baseline++;
        }
        bool stable=Enumerable.Range(0,3).All(k=>thirds[k]>=total[k]*0.32)
            && after>=n*0.42 && after-baseline>=n*0.18 && Math.Abs(best.Offset)<=120000;
        // A periodic sequence can match many offsets equally well. Count each held-out cue
        // once per 100 ms delay bin, merging overlaps from dense nearby reference marks.
        int rival=0;
        if(stable)
        {
            const int center=1200;
            int[] changes=new int[2*center+2];
            for(int i=1;i<cues.Length;i+=2)
            {
                long t=(long)Math.Round(cues[i]*best.Speed);
                int start=Array.BinarySearch(marks,t-120240);
                int covered=-1;
                for(int j=start<0?~start:start;j<marks.Length && marks[j]<=t+120240;j++)
                {
                    long d=marks[j]-t;
                    int first=Math.Max(covered+1,center+(int)Math.Ceiling((d-240)/100d));
                    int last=Math.Min(center*2,center+(int)Math.Floor((d+240)/100d));
                    if(first>last)continue;
                    changes[first]++;changes[last+1]--;covered=last;
                }
            }
            int hits=0;
            for(int i=0;i<changes.Length-1;i++)
            {
                hits+=changes[i];
                if(Math.Abs((i-center)*100-best.Offset)>=1200)rival=Math.Max(rival,hits);
            }
        }
        bool distinct=after-rival>=Math.Max(3,n*0.08);
        bool change=stable && distinct && after-before>=Math.Max(5,n*0.10)
            && (Math.Abs(best.Offset)>=175 || best.Speed!=1);
        long end=(long)Math.Round(cues[^1]*best.Speed)+best.Offset;
        return new(best.Offset,best.Speed,n,before,after,thirds,change,
            change ? "consistent-offset-or-drift" : !stable ? "unverified-cut" : !distinct?"ambiguous-repeated-cues":
                best.Speed==1 && Math.Abs(best.Offset)<175 && before>=n*0.42 ? "already-aligned":"no-clear-improvement",
            rival,marks.Count(t=>t>end+240),CurrentAlgorithm);
    }
}
