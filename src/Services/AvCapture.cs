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
    private static readonly SemaphoreSlim Busy=new(1,1);
    // Only the chosen application's client area. Never capture the desktop or other windows.
    private static (double Light,string? Jpeg)? Frame(HashSet<int> ids,bool image)
    {
        nint hwnd=GetForegroundWindow();
        GetWindowThreadProcessId(hwnd,out int pid);
        if(!ids.Contains(pid) || !GetClientRect(hwnd,out var rect) || rect.Width<64 || rect.Height<64 ||
            rect.Width>8192 || rect.Height>4320)return null;
        using var bitmap=new Bitmap(rect.Width,rect.Height,PixelFormat.Format32bppRgb);
        using(var graphics=Graphics.FromImage(bitmap))
        {
            nint dc=graphics.GetHdc();
            try {if(!PrintWindow(hwnd,dc,3))return null;}
            finally {graphics.ReleaseHdc(dc);}
        }
        GetWindowThreadProcessId(hwnd,out int next);
        if(next!=pid || hwnd!=GetForegroundWindow())return null;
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
    public static async Task<object> SampleAsync(HashSet<int> ids,AvRequest req,CancellationToken ct)
    {
        if(!await Busy.WaitAsync(0,ct))return new {ok=false,message="Capture already running."};
        async Task<object> Run()
        {
            try
            {
                var values=new List<double>();
                string? jpeg=null;
                for(int i=0;i<Math.Clamp(req.Seconds,1,10)*3;i++)
                {
                    if(i!=0)await Task.Delay(320,ct);
                    var sample=await Task.Run(()=>Frame(ids,i==0),ct);
                    if(sample==null)return new {ok=false,message="Focus this title. Protected or inaccessible windows cannot be sampled."};
                    jpeg??=sample.Value.Jpeg;
                    values.Add(sample.Value.Light);
                }
                int jumps=values.Zip(values.Skip(1),(a,b)=>Math.Abs(a-b)).Count(d=>d>=Math.Clamp(req.Threshold,5,220));
                return new {ok=true,jpeg,values,jumps,dark=values.All(n=>n<5),suspect=jumps>=3};
            }
            finally{Busy.Release();}
        }
        return await Run().WaitAsync(TimeSpan.FromSeconds(18),ct);
    }
}
