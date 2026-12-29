using ClaudeRevit.Services;
using System.Text.Json;
using Xunit;
namespace ClaudeRevit.Tests;

public class TeamTests
{
    [Fact]
    public void TeamCoversAllSheetsInBoundedSteps()
    {
        var ids = Enumerable.Range(1,240);
        var plan = AnalysisPlan.Parse(AnalysisPlan.Team(JsonSerializer.SerializeToElement(ids)));
        Assert.Equal(50,plan.Length);
        Assert.Equal("model",AnalysisPlan.Specialist(plan[0]));
        Assert.Equal("quantities",AnalysisPlan.Specialist(plan[1]));
        Assert.Equal(ids,plan.Skip(2).SelectMany(s=>s.Arguments["sheet_ids"].EnumerateArray().Select(i=>i.GetInt32())));
        var report=JsonSerializer.SerializeToElement(AnalysisPlan.Brief(plan[2],JsonSerializer.SerializeToElement(new {count=120,next_finding_offset=100,incomplete_checks=2}),3));
        Assert.Equal(100,report.GetProperty("next_finding_offset").GetInt32());
        Assert.Equal(2,report.GetProperty("incomplete").GetInt32());
        Assert.Throws<ArgumentException>(()=>AnalysisPlan.Team(JsonSerializer.SerializeToElement(ids.Append(241))));
    }
}
