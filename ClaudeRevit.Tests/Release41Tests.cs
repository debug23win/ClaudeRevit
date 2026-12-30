using System.Text.Json;
using ClaudeRevit.Services;
using Xunit;

namespace ClaudeRevit.Tests;
public class Release41Tests
{
    [Fact]
    public void BeamScreenMatchesOpenSeesFixtureAndRejectsWrongUnits()
    {
        var load=new BeamCase("a","b",Guid.NewGuid(),Guid.NewGuid(),6000,10,200000,200000000,1000000,100,12);
        var reference=load.Calculate();
        var solver=new BeamResult(45.000000000000014,30.000000000000004,4.218750000000001,45.000000000000014);
        Assert.True(reference.Matches(solver));
        Assert.False(reference.Matches(solver with{SupportKn=30000}));
        Assert.False(reference.Matches(solver with{MomentKnM=double.NaN}));
        Assert.Throws<ArgumentException>(()=>(load with{I_mm4=0}).Calculate());
        Assert.NotEqual(load,load with{SectionVersion=Guid.NewGuid()});
    }

    [Fact]
    public void AdaptiveSheetSplitPreservesCoverageAndRequirements()
    {
        var s=AnalysisPlan.Parse(AnalysisPlan.Team(JsonSerializer.SerializeToElement(new[]{1,2,3,4,5})))[2];
        s.Arguments["expected_scale"]=JsonSerializer.SerializeToElement(100);
        var split=AnalysisPlan.Split(s);
        Assert.Equal(2,split.Length);
        Assert.Equal(Enumerable.Range(1,5),split.SelectMany(g=>g.Arguments["sheet_ids"].EnumerateArray().Select(e=>e.GetInt32())));
        Assert.All(split,g=>Assert.Equal(100,g.Arguments["expected_scale"].GetInt32()));
        s.Arguments["offset"]=JsonSerializer.SerializeToElement(0);
        Assert.Empty(AnalysisPlan.Split(s));
        Assert.Empty(AnalysisPlan.Split(new("project_data",new())));
    }

    [Fact]
    public void RejectBlankChangedEdgesOrLostInk()
    {
        JsonElement Page(int mask=1,int pixels=10,double ink=.1,bool blank=false)=>JsonSerializer.SerializeToElement(
            new{edge_mask=mask,edge_pixels=pixels,ink_fraction=ink,possible_blank=blank,pages=1});
        Assert.True(SheetPrint.Accept(Page(),Page(0,0)));
        Assert.False(SheetPrint.Accept(Page(),Page(2)));
        Assert.False(SheetPrint.Accept(Page(),Page(pixels:11)));
        Assert.False(SheetPrint.Accept(Page(),Page(ink:.03)));
        Assert.False(SheetPrint.Accept(Page(),Page(blank:true)));
    }
}
