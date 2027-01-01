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
}
