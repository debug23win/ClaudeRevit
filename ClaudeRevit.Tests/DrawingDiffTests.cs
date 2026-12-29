using ClaudeRevit.Services;
using System.Text.Json;
using Xunit;
namespace ClaudeRevit.Tests;
public class DrawingDiffTests
{
    [Fact]
    public void AlignedReverseAndDuplicateLabels()
    {
        PdfVectorPage a=new(1,1,100,100,0,[new(new(0,0),new(50,0),1)],
            [new("A",new(1,0),2),new("A",new(1,0),2)],0,false);
        var b=a with {Segments=[new(new(110,0),new(10,0),1)],Labels=[new("A",new(12,0),2),new("B",new(12,0),2)]};
        var t=Similarity.FromPairs(default,new Pt(10,0)*Similarity.MmPerPoint,new Pt(50,0),new Pt(110,0)*Similarity.MmPerPoint);
        var r=JsonSerializer.SerializeToElement(DrawingDiff.Compare(a,b,t,.2,default));
        Assert.Equal(0,r.GetProperty("missing_lines").GetInt32());
        Assert.Equal(1,r.GetProperty("missing_words").GetInt32());
        Assert.Equal(1,r.GetProperty("added_words").GetInt32());
        Assert.False(JsonSerializer.SerializeToElement(DrawingDiff.Compare(a,b with {Segments=[]},t,.2,default)).GetProperty("vector_comparable").GetBoolean());
        Assert.Throws<ArgumentException>(()=>DrawingDiff.Compare(a,b,t,double.NaN,default));
    }
}
