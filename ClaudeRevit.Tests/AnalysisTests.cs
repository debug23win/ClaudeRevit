using ClaudeRevit.Services;
using System.Text.Json;
using Xunit;
namespace ClaudeRevit.Tests;

public class AnalysisTests
{
    [Fact]
    public void PaperGeometryAllowsTouchAndTolerance()
    {
        var sheet=new PaperBox(0,0,10,10);
        Assert.True(sheet.Valid);
        Assert.False(default(PaperBox).Valid);
        Assert.False(sheet.Overlaps(new(10,0,12,10),0));
        Assert.True(sheet.Overlaps(new(9,1,12,11),.01));
        Assert.False(new PaperBox(-.001,1,3,3).Outside(sheet,.01));
        Assert.True(new PaperBox(-.1,1,3,3).Outside(sheet,.01));
    }
    [Theory]
    [InlineData("project_data","aggregate",true)]
    [InlineData("project_data","drop",false)]
    [InlineData("project_data","export",false)]
    [InlineData("analysis_jobs","start",false)]
    [InlineData("execute_csharp","query",false)]
    [InlineData("audit_drawings","",true)]
    public void BackgroundJobsCannotInvokeWrites(string tool,string action,bool allow)
    {
        var steps=JsonSerializer.SerializeToElement(new[]{new {tool,arguments=new{action}}});
        if(allow) Assert.Single(AnalysisPlan.Parse(steps));
        else Assert.Throws<ArgumentException>(()=>AnalysisPlan.Parse(steps));
    }
}
