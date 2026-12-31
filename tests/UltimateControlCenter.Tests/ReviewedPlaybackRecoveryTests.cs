using System.Text.Json;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

[Collection("PcProfileSerialTests")]
public sealed class ReviewedPlaybackRecoveryTests
{
    [Fact]
    public void WhisperSidecarAndChangedDubStayBoundToTheRightVideo()
    {
        string dir=Directory.CreateTempSubdirectory().FullName;
        try
        {
            string video=Path.Combine(dir,"Movie.mkv");
            string whisper=Path.Combine(dir,"Movie.whisper.srt");
            File.WriteAllText(video,"example video");
            File.WriteAllText(whisper,"example subtitle");
            Assert.Equal(whisper,Wave4SemanticMediaAndHardwareService.SelectSubtitle(video,whisper));
            Assert.False(Wave4SemanticMediaAndHardwareService.ExactSubtitleStem(video,"Movie.2.whisper.srt"));
            string dub=Path.Combine(dir,"Movie.de.dub.ac3");
            File.WriteAllText(dub,"first");
            DateTime stamp=File.GetLastWriteTimeUtc(dub);
            string before=CinemaAndSystemService.VideoStamp(video);
            File.WriteAllText(dub,"other");
            File.SetLastWriteTimeUtc(dub,stamp);
            Assert.NotEmpty(before);
            Assert.NotEqual(before,CinemaAndSystemService.VideoStamp(video));
        }
        finally { Directory.Delete(dir,true); }
    }

    [Theory]
    [InlineData(false,false)]
    [InlineData(true,false)]
    [InlineData(false,true)]
    public void InterruptedAlignmentRestoresOnlyVerifiedPairs(bool prior,bool tamper)
    {
        string dir=Directory.CreateTempSubdirectory().FullName;
        try
        {
            string path=Path.Combine(dir,"Film.de.srt");
            string first=path+".ucc_align_bak", receipt=first+".sha256", staging=path+".tmp";
            static string Hash(string file)=>AtomicJsonStore.ComputeSha256Hex(File.ReadAllBytes(file));
            File.WriteAllText(path,"original");
            if(prior)
            {
                File.Copy(path,first);
                File.WriteAllText(path,"previous");
                File.WriteAllText(receipt,Hash(path)+" "+Hash(first));
            }
            File.WriteAllText(staging,"new");
            File.WriteAllText(staging+".sha256",Hash(staging)+" "+Hash(prior?first:path));
            Wave4SemanticMediaAndHardwareService.ReplaceWithPendingReceipt(
                staging,path,prior?first+".previous":first,staging+".sha256",receipt);
            // Simulate process exit before finalizing the receipt.
            if(tamper)File.WriteAllText(path,"manual edit");
            var svc=new Wave4SemanticMediaAndHardwareService(new ProcessRunner());
            var result=JsonSerializer.SerializeToElement(svc.RollbackAlignedSubtitle(path));
            Assert.Equal(!tamper,result.GetProperty("ok").GetBoolean());
            Assert.Equal(tamper?"manual edit":"original",File.ReadAllText(path));
        }
        finally { Directory.Delete(dir,true); }
    }
}
