using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace UltimateControlCenter.Services;

internal static class AvCapture
{
    [DllImport("user32.dll")]private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")]private static extern uint GetWindowThreadProcessId(nint hwnd,out int pid);
    [DllImport("user32.dll")]private static extern bool GetClientRect(nint hwnd,out Rectangle rect);
    [DllImport("user32.dll")]private static extern bool PrintWindow(nint hwnd,nint dc,uint flags);
    [DllImport("user32.dll")]private static extern bool IsHungAppWindow(nint hwnd);
    private static readonly SemaphoreSlim Busy=new(1,1);
    internal sealed record Context(int Pid,nint Handle,int Width,int Height,DateTime ProcessStart,AvScreen Screen);
    internal static Context? Current(HashSet<int> ids)
    {
        nint window=GetForegroundWindow();
        GetWindowThreadProcessId(window,out var pid);
        if(!ids.Contains(pid) || !GetClientRect(window,out var size) || IsHungAppWindow(window))return null;
        try
        {
            using var process=System.Diagnostics.Process.GetProcessById(pid);
            var context=new Context(pid,window,size.Width,size.Height,process.StartTime.ToUniversalTime(),
                CinemaAndSystemService.ProcessScreen(pid));
            return !process.HasExited && GetForegroundWindow()==window ? context : null;
        }
        catch{return null;}
    }
    internal static bool Focused(HashSet<int> ids)
    {
        GetWindowThreadProcessId(GetForegroundWindow(),out int pid);
        return ids.Contains(pid);
    }
    internal static int Reversals(IReadOnlyList<double> light,int threshold)
    {
        int flips=0;
        for(int i=2;i<light.Count;i++)
        {
            double a=light[i-1]-light[i-2],b=light[i]-light[i-1];
            if(a*b<0 && Math.Min(Math.Abs(a),Math.Abs(b))>=threshold)flips++;
        }
        return flips;
    }
    // Only the chosen application's client area. Never capture the desktop or other windows.
    private static (double Light,string? Jpeg)? Frame(Context binding,bool image)
    {
        nint hwnd=GetForegroundWindow();
        GetWindowThreadProcessId(hwnd,out int pid);
        if(hwnd!=binding.Handle || pid!=binding.Pid || IsHungAppWindow(hwnd) || !GetClientRect(hwnd,out var rect) ||
            rect.Width!=binding.Width || rect.Height!=binding.Height || rect.Width<64 || rect.Height<64 ||
            rect.Width>8192 || rect.Height>4320)return null;
        using var bitmap=new Bitmap(rect.Width,rect.Height,PixelFormat.Format32bppRgb);
        using(var graphics=Graphics.FromImage(bitmap))
        {
            nint dc=graphics.GetHdc();
            try {if(!PrintWindow(hwnd,dc,3))return null;}
            finally {graphics.ReleaseHdc(dc);}
        }
        GetWindowThreadProcessId(hwnd,out int next);
        if(next!=pid || hwnd!=GetForegroundWindow() || !GetClientRect(hwnd,out var after) || rect!=after)return null;
        using var small=new Bitmap(bitmap,new Size(480,Math.Clamp(480*rect.Height/rect.Width,90,480)));
        double sum=0;
        int n=0;
        for(int y=small.Height/8;y<small.Height*7/8;y+=8)
        for(int x=20;x<460;x+=10)
        {
            var c=small.GetPixel(x,y);
            sum+=.2126*c.R+.7152*c.G+.0722*c.B;
            n++;
        }
        using var data=new MemoryStream();
        if(image)small.Save(data,ImageFormat.Jpeg);
        return (Math.Round(sum/n,1),image?Convert.ToBase64String(data.ToArray()):null);
    }
    public static async Task<object> SampleAsync(HashSet<int> ids,AvRequest req,CancellationToken ct,
        AvScreen expected,Func<bool> unchanged,string revision,string env,string stamp)
    {
        if(!await Busy.WaitAsync(0,ct))return new {ok=false,message="Capture already running."};
        async Task<object> Run()
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                var binding=Current(ids);
                if(binding==null || binding.Screen!=expected || !unchanged())
                    return new {ok=false,message="Foreground title, screen or settings changed. Refresh and re-arm."};
                var drivers=HardwareAndTvService.DisplayDrivers(true);
                if(HardwareAndTvService.DisplayHealth(expected.Hz,drivers)!="ready")
                    return new {ok=false,message="Display driver status could not be verified. Capture paused."};
                ids=[binding.Pid];
                var values=new List<double>();
                var sampleMs=new List<long>();
                string? jpeg=null;
                var clock=System.Diagnostics.Stopwatch.StartNew();
                int count=Math.Clamp(req.Seconds,1,10)*3;
                for(int i=0;i<count;i++)
                {
                    if(i!=0)await Task.Delay(320,ct);
                    ct.ThrowIfCancellationRequested();
                    bool boundary=i%3==0 || i==count-1;
                    if(Current(ids)!=binding || boundary && !unchanged())
                        return new {ok=false,message="Focus, process, window, display, output or settings changed. No result saved."};
                    var sample=await Task.Run(()=>Frame(binding,i==0),ct);
                    if(sample==null || Current(ids)!=binding)
                        return new {ok=false,message="Focus this title. Protected or inaccessible windows cannot be sampled."};
                    if(boundary && (!unchanged() || !HardwareAndTvService.DisplayDrivers(true).SequenceEqual(drivers)))
                        return new {ok=false,message="Driver, file or output changed during sampling. No result saved."};
                    jpeg??=sample.Value.Jpeg;
                    values.Add(sample.Value.Light);
                    sampleMs.Add(clock.ElapsedMilliseconds);
                }
                int jumps=values.Zip(values.Skip(1),(a,b)=>Math.Abs(a-b)).Count(d=>d>=Math.Clamp(req.Threshold,5,220));
                int reversals=Reversals(values,Math.Clamp(req.Threshold,5,220));
                bool dark=values.All(n=>n<5);
                bool suspect=!dark && reversals>=2;
                return new {ok=true,jpeg,values,jumps,reversals,dark,suspect,revision,env,stamp,
                    screen=expected.Label,expected.Hdr,expected.ColorStamp,threshold=req.Threshold,
                    binding.Pid,binding.Width,binding.Height,atUtc=DateTime.UtcNow,sampleMs,
                    measuredHz=sampleMs.Count<=1 || sampleMs[^1]<=sampleMs[0]?0:Math.Round((sampleMs.Count-1)*1000d/(sampleMs[^1]-sampleMs[0]),2)};
            }
            finally{Busy.Release();}
        }
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(18));
        ct=timeout.Token;
        try{return await Run().WaitAsync(ct);}
        catch(OperationCanceledException){return new {ok=false,message="Window sampling stopped or timed out. No result saved."};}
    }
}
