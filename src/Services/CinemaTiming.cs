namespace UltimateControlCenter.Services;

/// <summary>Find consistent dialogue timing across a whole cut. Avoid fitting isolated coincidences in dense subtitles.</summary>
public static class CinemaTiming
{
    private static readonly double[] Scales = [1, 1000d/1001, 1.001, 25d/24, 24d/25, 25025d/24000, 24000d/25025];
    public sealed record Fit(int DelayMs, double Speed, int Samples, int Before, int After, int[] Thirds, bool Reliable, string Reason);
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
        bool change=stable && after-before>=Math.Max(5,n*0.10)
            && (Math.Abs(best.Offset)>=175 || best.Speed!=1);
        return new(best.Offset,best.Speed,n,before,after,thirds,change,
            change ? "consistent-offset-or-drift" : stable ? "no-clear-improvement" : "unverified-cut");
    }
}
