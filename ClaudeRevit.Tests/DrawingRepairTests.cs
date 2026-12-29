using ClaudeRevit.Services;
using Xunit;
namespace ClaudeRevit.Tests;
public class DrawingRepairTests
{
    [Fact]
    public void CannotDropTitleOutsidePaperOrIntoANeighbour()
    {
        var sheet=new PaperBox(0,0,20,20);
        var view=new PaperBox(-1,1,5,5);
        var title=new PaperBox(-1,6,6,7);
        var neighbour=new PaperBox(1,6,7,8);
        var delta=SheetPacking.Nearest(sheet,[view,title],[neighbour],.1,1,15);
        Assert.NotNull(delta);
        foreach(var p in new[]{view,title})
        {
            var (x,y)=delta.Value;
            var moved=new PaperBox(p.X1+x,p.Y1+y,p.X2+x,p.Y2+y);
            Assert.False(moved.Outside(sheet,0));
            Assert.False(moved.Overlaps(neighbour,0));
        }
        Assert.Null(SheetPacking.Nearest(sheet,[view],[sheet],0,1,10));
    }
    [Fact]
    public void ExactRepeatedNotesOnlyAndConflictsArePreserved()
    {
        var notes=AssistantDiagnostics.Notes("- steel=A\n- steel=A\n- steel=B");
        Assert.Equal(1,notes.Duplicates);
        Assert.Equal("- steel=A\n- steel=B",notes.Clean);
        Assert.Equal("steel",Assert.Single(notes.Conflicts));
        Assert.Contains("revit_api_lookup",AssistantDiagnostics.Explain("CS1061"));
    }
}
