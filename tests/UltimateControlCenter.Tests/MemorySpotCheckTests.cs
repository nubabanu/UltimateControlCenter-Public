using UltimateControlCenter.Services;
using Xunit;
using static UltimateControlCenter.Services.MemorySpotCheck;

namespace UltimateControlCenter.Tests;

public sealed class MemorySpotCheckTests
{
    private const ulong MiB=1048576;

    [Fact]
    public void InvalidSizesPassCountsAndMissingConsentCannotAllocate()
    {
        foreach(int n in new[]{int.MinValue,0,1,63,128,1000,2048,int.MaxValue})
            Assert.Equal("invalid",BlockReason(new(n,4,true),ulong.MaxValue));
        foreach(int n in new[]{-1,0,1,3,7,10,int.MaxValue})
            Assert.Equal("invalid",BlockReason(new(64,n,true),ulong.MaxValue));
        Assert.Equal("invalid",BlockReason(new(64,2,false),ulong.MaxValue));
        Assert.Equal("unavailable",BlockReason(new(64,2,true),null));
        Assert.Equal("low-memory",BlockReason(new(64,2,true),2114*MiB-1));
        foreach(int n in new[]{64,256,512,1024})
            foreach(int p in new[]{2,4,6})Assert.Null(BlockReason(new(n,p,true),(ulong)(n+2050)*MiB));
    }

    [Fact]
    public void SingleBitDifferenceIsDetectedAtEveryPassAndWordIndex()
    {
        int start=262144*1000;
        int[][] expected=[[0,0],[-1,-1],[start,start+1],[~start,~(start+1)],
            [0x55555555,0x55555555],[~0x55555555,~0x55555555]];
        for(int p=0;p<6;p++)
        {
            Assert.Equal(-1,FirstMismatch(expected[p],p,start));
            for(int bit=0;bit<32;bit++)
            {
                expected[p][1]^=1<<bit;
                Assert.Equal(1,FirstMismatch(expected[p],p,start));
                expected[p][1]^=1<<bit;
            }
            expected[p][0]^=1;
            Assert.Equal(0,FirstMismatch(expected[p],p,start));
        }
    }

    [Fact]
    public async Task CancellationProducesNoPositiveVerdictAndReleasesTheSlot()
    {
        using var cts=new CancellationTokenSource();
        cts.Cancel();
        var result=await StartAsync(new(64,6,true),cts.Token);
        Assert.False(result.Ok);
        Assert.Equal("cancelled",result.State);
        Assert.Equal(0,result.VerifiedBytes);
        var invalid=await StartAsync(new(64,2,false),CancellationToken.None);
        Assert.False(invalid.Ok);
        Assert.Equal("invalid",invalid.State);
    }
}
