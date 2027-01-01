using System.Text.Json;
using ClaudeRevit.Services;
using Xunit;

namespace ClaudeRevit.Tests;
public class SteelTests
{
    [Fact]
    public void OneMeasuredBoltCannotClearWholeGroup()
    {
        var axes = new[] { ("A",1), ("A",1), ("A",2) };
        Assert.Equal(1,SteelRules.UncheckedAxes(axes,[("A",1)]));
        Assert.Equal(0,SteelRules.UncheckedAxes(axes,[("A",2),("A",1)]));
    }

    [Fact]
    public void ReplicasMustRetainDiametersAndDistances()
    {
        (double,double)[] reference = [(16,25),(20,30),(16,25)];
        Assert.True(SteelRules.SameEdges(reference,[(20,30),(16,25.00001),(16,25)]));
        Assert.False(SteelRules.SameEdges(reference,[(16,30),(20,25),(16,25)]));
        Assert.False(SteelRules.SameEdges(reference,[(16,25),(20,30)]));
    }

    [Fact]
    public void CanopyAnchorBreakout()
    {
        var distance=(202-200)/2d;
        Assert.Equal("breakout",SteelRules.Edge(distance,16,25));
        Assert.Equal("below_minimum",SteelRules.Edge(24,16,25));
        Assert.Equal("within_supplied_limit",SteelRules.Edge(25,16,25));
        Assert.Equal("review_required",SteelRules.Edge(25,16,0));
        Assert.Equal("unknown",SteelRules.Edge(double.NaN,16,25));
    }
    [Theory]
    [InlineData(10,20,"bottom",0)]
    [InlineData(10,20,"top",1)]
    [InlineData(20,10,"bottom",1)]
    [InlineData(20,10,"top",0)]
    public void PhysicalEndsFollowColumnDirection(double z0,double z1,string end,int index)
        =>Assert.Equal(index,SteelRules.End(z0,z1,end));
    [Fact]
    public void AmbiguousEndsRejected()
    {
        Assert.Throws<ArgumentException>(()=>SteelRules.End(0,0,"top"));
        Assert.Throws<ArgumentException>(()=>SteelRules.End(0,5,"left"));
    }
    [Fact]
    public void FilerTypesPreserved()
    {
        var value=JsonSerializer.SerializeToElement(200);
        Assert.IsType<int>(SteelRules.ConvertValue(1,value));
        Assert.IsType<double>(SteelRules.ConvertValue(1d,value));
        Assert.Throws<ArgumentException>(()=>SteelRules.ConvertValue(2,JsonSerializer.SerializeToElement(3.5)));
        Assert.Throws<ArgumentException>(()=>SteelRules.ConvertValue("name",value));
        Assert.Throws<ArgumentException>(()=>SteelRules.ConvertValue(true,value));
    }
}
