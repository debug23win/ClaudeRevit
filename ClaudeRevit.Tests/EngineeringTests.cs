using ClaudeRevit.Services;
using Xunit;

namespace ClaudeRevit.Tests;
public class EngineeringTests
{
    [Fact] public void CyclesRequireAnActualSupport()
    {
        var p=Engineering.Paths([1],[(3,2),(2,3),(2,1),(4,5),(5,4)]);
        Assert.Equal(2L,p[3]);
        Assert.Equal(1L,p[2]);
        Assert.False(p.ContainsKey(4));
    }
    [Fact] public void TemplatesResolveWithoutDuplicateColumns()
    {
        Assert.Equal(11,ProjectSchedules.Templates.Count);
        foreach(var key in ProjectSchedules.Templates.Keys)
        {
            var columns=ProjectSchedules.Columns(key);
            Assert.Equal(columns.Count,columns.Select(c=>c.Key).Distinct().Count());
            Assert.Contains(columns,c=>c.Key=="quantity"||c.Key=="mass");
        }
        Assert.True(ProjectSchedules.Missing(" — "));
        Assert.False(ProjectSchedules.Missing("0,00"));
    }
    [Fact] public void VetoStalenessAndDuplicateRolesBlockIssue()
    {
        var votes=new[]{"model","quantities","drawing"}.Select(role=>new ReviewVote(role,"pass","checked")).ToArray();
        Assert.True(ReviewVote.Accepted(votes,true,false));
        Assert.False(ReviewVote.Accepted(votes,true,true));
        Assert.False(ReviewVote.Accepted(votes,false,false));
        Assert.False(ReviewVote.Accepted([votes[0],votes[0],votes[1]],true,false));
        votes[2]=votes[2] with {Decision="veto"};
        Assert.False(ReviewVote.Accepted(votes,true,false));
        Assert.Throws<ArgumentException>(()=>ReviewVote.Parse("model","{\"decision\":\"pass\",\"evidence\":\"\"}"));
    }
    [Theory]
    [InlineData(true,true,0,50,100,"unknown")]
    [InlineData(false,false,0,50,100,"excluded_or_layer_review")]
    [InlineData(false,true,1,50,100,"interference")]
    [InlineData(false,true,0,0,0,"no_vertical_contact")]
    [InlineData(false,true,0,0,10,"gap_or_curvature")]
    [InlineData(false,true,0,40,90,"gap_or_curvature")]
    [InlineData(false,true,0,50,100,"potential_bearing")]
    public void InterfaceProbes(bool unknown,bool eligible,double overlap,double half,double full,string expected)
    {
        var result=Engineering.Interface(unknown,eligible,overlap,half,full,1);
        Assert.Equal(expected,result.State);
        if(expected=="potential_bearing")Assert.Equal(100d,result.Area);
    }
    [Theory]
    [InlineData("model","{\"rows\":[]}",true)]
    [InlineData("quantities","{\"rows\":[]}",false)]
    [InlineData("quantities","{\"rows\":[1],\"stale\":true}",false)]
    [InlineData("drawing","{\"count\":1,\"incomplete_checks\":0}",false)]
    [InlineData("drawing","{\"count\":0,\"incomplete_checks\":0}",true)]
    [InlineData("drawing","{\"count\":0,\"incomplete_checks\":1}",false)]
    [InlineData("model","{\"rows\":[],\"next_cursor\":{}}",false)]
    public void IncompleteEvidenceCannotPass(string role,string raw,bool complete)
    {
        using var data=System.Text.Json.JsonDocument.Parse(raw);
        Assert.Equal(complete,ReviewVote.Complete(role,data.RootElement,raw.Length));
        Assert.False(ReviewVote.Complete(role,data.RootElement,48001));
    }
}
