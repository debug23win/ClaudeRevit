using System.Text.Json;
using ClaudeRevit.Services;
using static ClaudeRevit.Services.SteelFabrication;
using Xunit;

namespace ClaudeRevit.Tests;

public class SteelFabricationTests
{
    [Fact]
    public void PrototypeNeverBypassesRcLoads()
    {
        Assert.True(SteelRules.Prototype("drawing_prototype","create_steel"));
        Assert.False(SteelRules.Prototype("design","create_steel"));
        Assert.Throws<ArgumentException>(()=>SteelRules.Prototype("drawing_prototype","create_rc"));
        Assert.True(SteelRules.IsPrototype(JsonSerializer.SerializeToElement(new{mode="drawing_prototype"})));
    }
    [Fact]
    public void GripIncludesGapWithoutAddingOverlap()
    {
        var stack=Measure([new("angle",10,19,true),new("plate",-8,0,true),new("shim",8,12,true)],16,[50,40,45,50]);
        Assert.Equal(21,stack.MaterialMm);
        Assert.Equal(27,stack.GripMm);
        Assert.Equal(8,stack.Interfaces[0].GapMm);
        Assert.Equal(2,stack.Interfaces[1].OverlapMm);
        Assert.Equal(new double[]{45,50},stack.CandidatesMm);
    }
    [Fact]
    public void UnknownAllowanceCannotRecommendLength()
    {
        var stack=Measure([new("plate",0,8,true)],null,[10,15]);
        Assert.Null(stack.RequiredMm);
        Assert.Empty(stack.CandidatesMm);
        Assert.Throws<ArgumentException>(()=>Measure([new("plate",0,8,true)],-1,[10]));
    }
    [Fact]
    public void CompareAggregatesRepeatedMarksAndFindsSubstitution()
    {
        var diff=Compare([new("B1","M16x50",2),new("b1","M16x50 ",3)],
            [new("B1","M16x50",4),new("B1","M16x60",1)]);
        Assert.Equal(2,diff.Length);
        Assert.Contains(diff,d=>d.Detail==5&&d.Schedule==4);
        Assert.Contains(diff,d=>d.Detail==0&&d.Schedule==1);
    }
}
