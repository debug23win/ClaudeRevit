using ClaudeRevit.Services;
using Xunit;
namespace ClaudeRevit.Tests;

public class FrameTests
{
    [Fact]
    public void RectangularGridNeverWrapsRows()
    {
        var plan=FramePlan.Create([-1000,0,6000],[0,6000]);
        Assert.Equal(7,plan.Spans.Distinct().Count());
        Assert.DoesNotContain((2,3),plan.Spans);
        Assert.Contains((1,4),plan.Spans);
    }

    [Fact]
    public void RejectInvalidFrames()
    {
        foreach(var bad in new double[][]{[0],[0,0],[6000,0],[0,double.NaN],[0,double.PositiveInfinity]})
            Assert.Throws<ArgumentException>(()=>FramePlan.Create(bad,[0,6000]));
        var many=Enumerable.Range(0,11).Select(i=>i*1000d).ToArray();
        Assert.Throws<ArgumentException>(()=>FramePlan.Create(many,many));
    }
}
