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
}
