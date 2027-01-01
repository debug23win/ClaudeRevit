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
}
