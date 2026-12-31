using System.Globalization;

namespace UltimateControlCenter.Services;

/// <summary>One continuous run of frame intervals from one foreground process and one provider.</summary>
internal readonly record struct FrameReading(int Pid,string Source,long Generation,long At,long Frames,double Milliseconds,double Fps);
internal sealed class FrameTrial
{
    private readonly Lock _gate=new();
    private readonly Queue<(long At,double[] Times)> _series=[];
    private FrameReading _reading;
    private uint _rtssEnd;
    private long _generation;
    private int _armed;
    internal bool Armed=>Volatile.Read(ref _armed)!=0;
    internal bool Current(FrameReading reading)
    {
        lock(_gate)return Armed && reading.Generation==_generation && reading.Pid>0 &&
            reading.Pid==_reading.Pid && reading.Source==_reading.Source && reading.At<=_reading.At;
    }
    internal void Arm(bool enabled)
    {
        lock(_gate)
        {
            Volatile.Write(ref _armed,enabled?1:0);
            _series.Clear();
            Reset();
        }
    }

    private void Reset()
    {
        _generation++;
        _reading=default;
        _rtssEnd=0;
        _series.Clear();
    }

    internal static bool Reaches(double fps,int target)=>double.IsFinite(fps) && fps>0 &&
        fps+Math.Max(1,target)*1e-10>=target;
    internal static bool ValidInterval(double ms)=>double.IsFinite(ms) && ms>0.2 && ms<2000;
    internal static bool ParseFrame(string[] fields,int pidColumn,int durationColumn,int pid,out double ms)
    {
        ms=0;
        // A provider process filter is also applied when invoking PresentMon.
        if(pid<=0 || pidColumn<0 || pidColumn>=fields.Length ||
            !int.TryParse(fields[pidColumn].AsSpan().Trim().Trim('"'),NumberStyles.None,CultureInfo.InvariantCulture,out int actual) ||
            actual!=pid || durationColumn<0 || durationColumn>=fields.Length)return false;
        return double.TryParse(fields[durationColumn].AsSpan().Trim().Trim('"'),NumberStyles.Float,CultureInfo.InvariantCulture,out ms) &&
            ValidInterval(ms);
    }

    internal FrameReading Observe(int pid,string source,long now,uint first,uint last,uint frames,List<double> times)
    {
        lock(_gate)
        {
            if(pid<=0 || source is not ("RTSS" or "PresentMon"))
            {
                if(_reading.Pid!=0)Reset();
                return default;
            }
            if(pid!=_reading.Pid || _reading.Source!=source || now<_reading.At || now-_reading.At>3000)Reset();
            int count;
            double duration;
            if(source=="RTSS")
            {
                // Both native clocks wrap at 2^32. The frame ring may advance many times
                // within a single reporting interval. Never count that interval twice.
                uint length=unchecked(last-first);
                uint age=unchecked((uint)now-last);
                if(length is 0 or >3000 || (age>2500 && age<0xffffff00u) ||
                    frames is 0 or >15000 || !ValidInterval(length/(double)frames))return default;
                if(_reading.Pid!=0)
                {
                    if(last==_rtssEnd)return _reading;
                    int gap=unchecked((int)(first-_rtssEnd));
                    if(gap is < -8 or > 100)Reset();
                }
                _rtssEnd=last;
                count=(int)frames;
                duration=length;
            }
            else
            {
                if(times.Count==0)return _reading;
                if(times.Any(x=>!ValidInterval(x))){Reset();return default;}
                count=times.Count;
                duration=times.Sum();
            }
            if(Armed)
            {
                // RTSS interval counts and ring slots do not necessarily share a boundary.
                // Only retain percentiles for one-to-one measured frame durations.
                if(source=="PresentMon")_series.Enqueue((now,times.ToArray()));
                while(_series.TryPeek(out var old) && now-old.At>130000)_series.Dequeue();
            }
            return _reading=new(pid,source,_generation,now,_reading.Frames+count,
                _reading.Milliseconds+duration,1000d*count/duration);
        }
    }

    internal double? Percentile(FrameReading first,FrameReading last)
    {
        lock(_gate)
        {
            if(first.Generation!=_generation || last.Generation!=_generation || last.Source!="PresentMon")return null;
            var samples=_series.Where(x=>x.At>first.At && x.At<=last.At).SelectMany(x=>x.Times).ToArray();
            return samples.Length<100 || samples.Length!=last.Frames-first.Frames?null:
                GameMetricsOverlayService.ComputePercentilesMs(samples).p99;
        }
    }

    internal static bool Measure(FrameReading first,FrameReading last,out long frames,out double seconds,out double rate)
    {
        frames=last.Frames-first.Frames;
        seconds=(last.Milliseconds-first.Milliseconds)/1000d;
        rate=seconds>0?frames/seconds:0;
        double span=(last.At-first.At)/1000d;
        return first.Pid>0 && first.Pid==last.Pid && first.Generation==last.Generation &&
            first.Source==last.Source && first.Source is "RTSS" or "PresentMon" &&
            frames>1 && seconds>0 && double.IsFinite(rate) && rate>0 && span>0 &&
            Math.Abs(span-seconds)<=Math.Max(.50,span*.08);
    }
}
