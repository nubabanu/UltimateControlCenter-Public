namespace UltimateControlCenter.Services;

// Offset in the recorded frame stream. Gaps without telemetry are not represented.
public sealed record GameStutterEvent(double AtSeconds,double Ms);

// Store microsecond buckets instead of evicting the first part of long sessions.
// All valid frames, including startup and loading, contribute to the results.
internal sealed class SessionFrames
{
    readonly Dictionary<int,int> counts = new();
    private const int EventLimit=32;
    private readonly PriorityQueue<(long At,int Us),int> _longest=new();
    public int Count { get; private set; }
    long totalUs;
    public double Seconds => totalUs / 1_000_000d;
    public void Add(double ms)
    {
        if (!double.IsFinite(ms) || ms <= .3 || ms >= 2000) return;
        int us=(int)Math.Round(ms*1000);
        if (_longest.Count<EventLimit) _longest.Enqueue((totalUs,us),us);
        else if (_longest.Peek().Us<us) _longest.DequeueEnqueue((totalUs,us),us);
        counts[us]=counts.GetValueOrDefault(us)+1;
        totalUs+=us;
        Count++;
    }
    public void Clear(){counts.Clear(); _longest.Clear(); Count=0; totalUs=0;}
    public GameStutterEvent[] Events(double minimumMs,double multiple)
    {
        if(Count==0)return [];
        double cutoff=Math.Max(minimumMs*1000,totalUs/(double)Count*multiple);
        return _longest.UnorderedItems.Where(x=>x.Element.Us>cutoff).OrderBy(x=>x.Element.At)
            .Select(x=>new GameStutterEvent(Math.Round(x.Element.At/1_000_000d,3),x.Element.Us/1000d)).ToArray();
    }
    internal readonly record struct Stats(double avgFps,double low1Fps,double low01Fps,double minFps,double maxFps,
        double avgMs,double p99Ms,int stutters,double stuttersPerMin,double p50,double p90,double p95,double p999,double threshold);
    public Stats Read(double minimumMs=22, double multiple=2.2)
    {
        if(Count==0)return default;
        var keys=counts.Keys.ToArray();
        Array.Sort(keys);
        double Percentile(double p)
        {
            int rank=(int)Math.Ceiling(p*Count);
            foreach(var k in keys) if((rank-=counts[k])<=0)return Math.Round(k/1000d,2);
            return 0;
        }
        double Low(double part)
        {
            int need=(int)Math.Ceiling(Count*part), left=need;
            long time=0;
            for(int i=keys.Length-1;i>=0 && left>0;i--)
            {
                int n=Math.Min(left,counts[keys[i]]);
                time+=(long)n*keys[i];
                left-=n;
            }
            return Math.Round(1_000_000d*need/time,1);
        }
        double avg=totalUs/(1000d*Count);
        double threshold=Math.Max(minimumMs,avg*multiple);
        int spikes=counts.Where(x=>x.Key>threshold*1000).Sum(x=>x.Value);
        return new(Math.Round(1000/avg,1),Low(.01),Low(.001),Math.Round(1_000_000d/keys[^1],1),
            Math.Round(1_000_000d/keys[0],1),Math.Round(avg,2),Percentile(.99),spikes,
            Math.Round(spikes*60/Seconds,1),Percentile(.50),Percentile(.90),Percentile(.95),Percentile(.999),Math.Round(threshold,2));
    }
}
