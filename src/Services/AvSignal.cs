namespace UltimateControlCenter.Services;

public sealed record AvSignal(string Matrix,string Primaries,string Curve,string Levels,string Evidence,string Filter);

public sealed partial class CinemaAndSystemService
{
    // Supply missing fields only. An untagged transfer and a 10-bit pixel format do not establish HDR.
    public static AvSignal ResolveSignal(AvMedia media,AvProfile profile)
    {
        if(!profile.Valid())throw new InvalidDataException("Invalid colour profile");
        bool unknown=media.Transfer is "unknown" or "";
        bool wide=media.DolbyVision || media.Primaries is "bt2020" or "smpte431" or "smpte432" || media.Matrix.StartsWith("bt2020",StringComparison.Ordinal);
        bool canEstimate=unknown && !wide && media.Width>0 && media.Height>0 && media.PixelFormat.StartsWith("yuv",StringComparison.Ordinal);
        bool sd=media.Width<1280 && media.Height<=576;
        bool pal=media.Height==576 || media.Rate is "25/1" or "50/1" or "25/2";
        string matrix=media.Matrix switch
        {
            "bt709"=>"bt.709","smpte170m" or "bt470bg"=>"bt.601","bt2020nc"=>"bt.2020-ncl",
            "unknown" when canEstimate=>media.Primaries=="bt709" || !sd?"bt.709":"bt.601",
            _=>media.Matrix
        };
        bool overrideInput=profile.InputMatrix is not ("auto" or "player") || profile.InputPrimaries is not ("auto" or "player")
            || profile.InputCurve is not ("auto" or "player") || profile.InputRange!="auto";
        bool manualHdr=profile.InputCurve is "pq" or "hlg";
        var fields=new List<string>();
        string Pick(string field,string choice,string detected,string proposed)
        {
            if(profile.Picture=="player" || choice=="player")return detected;
            string selected=choice=="auto"?proposed:choice;
            if(choice!="auto" || detected=="unknown" && selected!="unknown" && canEstimate && !manualHdr)
                fields.Add(field+"="+selected);
            return selected;
        }
        string mx=Pick("colormatrix",profile.InputMatrix,media.Matrix,manualHdr && media.Matrix=="unknown"?"unknown":matrix);
        string pr=Pick("primaries",profile.InputPrimaries,media.Primaries,media.Primaries!="unknown"?media.Primaries:
            !canEstimate || manualHdr?"unknown":mx=="bt.601"?pal?"bt.601-625":"bt.601-525":mx=="bt.709"?"bt.709":"unknown");
        string curve=Pick("gamma",profile.InputCurve,media.Transfer,canEstimate?"bt.1886":media.Transfer);
        string levels=Pick("colorlevels",profile.InputRange,media.Range,media.Range);
        string reason=media.Width==0?"source-unavailable":profile.Picture=="player"?"player":overrideInput?"manual":
            !unknown?"tagged-transfer":!canEstimate?"unknown-wide-or-non-yuv":profile.InputCurve=="player"?"player":
            media.Matrix!="unknown" || media.Primaries!="unknown"?"partial-tags-estimated-transfer":sd?"SD-estimate":"HD-estimate";
        return new(mx,pr,curve,levels,reason,fields.Count==0?"":"@ucc-input:format="+string.Join(':',fields));
    }
}
