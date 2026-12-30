using ClaudeRevit.Services;
using System.Text.Json;
using Xunit;
namespace ClaudeRevit.Tests;

public sealed class ProjectIndexTests : IDisposable
{
    static ProjectIndexTests()
    {
        if(OperatingSystem.IsLinux())
            System.Runtime.InteropServices.NativeLibrary.SetDllImportResolver(typeof(SQLitePCL.SQLite3Provider_sqlite3).Assembly,
                (name,_,_)=>name=="sqlite3"?System.Runtime.InteropServices.NativeLibrary.Load("libsqlite3.so.0"):IntPtr.Zero);
    }
    readonly string root = Directory.CreateTempSubdirectory().FullName;
    public void Dispose()=>Directory.Delete(root,true);
    private ProjectIndex Open()=>new(Path.Combine(root,"cache.db"));
    static IndexRow Row(int i,string mark="m")=>new(i,"uid"+i,"walls","Стена",7,3,mark,2,4,i);
    [Fact]
    public void LargeSelectionDoesNotExpandTheReturnedPageOrSurviveARebuildAsCurrent()
    {
        const int count=50000;
        using(var db=Open())
        {
            db.Sync(Enumerable.Range(1,count).Select(i=>Row(i)),null,1,default);
            using var response=JsonDocument.Parse(db.Read(new("query",Limit:count),1,default));
            Assert.Equal(200,response.RootElement.GetProperty("rows").GetArrayLength());
            using var aggregate=JsonDocument.Parse(db.Read(new("aggregate"),1,default));
            Assert.Equal(count,aggregate.RootElement.GetProperty("rows")[0].GetProperty("elements").GetInt32());
        }
        using var reopened=Open();
        Assert.Equal(1,reopened.Revision("live"));
        reopened.Sync([Row(9)],null,2,default);
        using var changed=JsonDocument.Parse(reopened.Read(new("query"),2,default));
        Assert.Equal(1,changed.RootElement.GetProperty("rows").GetArrayLength());
    }
    [Fact]
    public void LazyFactsRejectFailedRefreshAndScopeChanges()
    {
        using var db=Open();
        static IEnumerable<(long,string,string)> Broken()
        {
            yield return (1,"new","{}");
            throw new IOException();
        }
        string Read(string stamp,IEnumerable<(long,string,string)> rows)=>db.Facts("types",stamp,rows,null,"",0,10,default);
        Assert.Contains("old",Read("1:host",[(1,"old","{}")]));
        Assert.Throws<IOException>(()=>Read("2:host",Broken()));
        Assert.Contains("old",Read("1:host",Broken()));
        Assert.DoesNotContain("old",Read("1:link",[(2,"new","{}")]));
        Assert.DoesNotContain("new",Read("1:host",[]));
        db.Sync([Row(1)],null,1,default);
        db.Sync([Row(2)],[1,2],2,default);
        Assert.Contains("\"invalidated\":1",db.Read(new("history"),2,default));
        Assert.Contains("\"current\":false",db.Health(3,1,false));
        Assert.Contains("\"cache_setting\":-2048",db.Health(2,0,false));
    }
    [Fact]
    public void SnapshotRemainsHistoricalAndDeltaIsAtomic()
    {
        using var db=Open();
        db.Sync([Row(1),Row(2)],null,1,default);
        var key=JsonDocument.Parse(db.Read(new("save"),1,default)).RootElement.GetProperty("result_id").GetString()!;
        Assert.Throws<InvalidOperationException>(()=>db.Read(new("query"),2,default));
        Assert.ThrowsAny<Exception>(()=>db.Sync([Row(2),Row(2)],[1,2],2,default));
        Assert.Equal(1,db.Revision("live"));
        db.Sync([Row(2,"x"),Row(3)],[1,2,3],2,default);
        var diff=db.Read(new("compare",key,"live"),2,default);
        foreach(var change in new[]{"removed","added","modified","\"stale\":true"})Assert.Contains(change,diff);
        Assert.Contains("\"other_mark\":\"x\"",db.Read(new("join",key,"live"),2,default));
        Assert.Contains("\"total\":5",db.Read(new("aggregate",Group:"category,level_id"),2,default));
        Assert.Contains("\"next_offset\":1",db.Read(new("query",Limit:1),2,default));
        db.Read(new("drop",key),2,default);
        Assert.Equal(-1,db.Revision(key));
    }
    [Fact]
    public void ValuesAreBoundAndCancelledSyncNeverPublishes()
    {
        using var db=Open();
        db.Sync([Row(1,"=A1")],null,1,default);
        Assert.Throws<ArgumentException>(()=>db.Read(new("aggregate",Group:"name; DELETE FROM versions"),1,default));
        Assert.Contains("\"rows\":[]",db.Read(new("query",Category:"' OR 1=1"),1,default));
        Assert.Throws<OperationCanceledException>(()=>db.Sync([],null,2,new CancellationToken(true)));
        Assert.Equal(1,db.Revision("live"));
        var csv=JsonDocument.Parse(db.Read(new("export"),1,default)).RootElement.GetProperty("csv").GetString()!;
        Assert.Contains("'=A1",File.ReadAllText(csv));
    }

    [Fact]
    public void VerifyAndSeekDetectStaleRowsAndMissingIds()
    {
        using var db=Open();
        db.Sync([Row(1),Row(2),Row(4)],null,1,default);
        Assert.Equal(0,db.Verify([Row(4),Row(1),Row(2)],default).Different);
        Assert.Equal(2,db.Verify([Row(4,"changed"),Row(3)],default).Different);
        var page=JsonSerializer.Deserialize<JsonElement>(db.Read(new("query",Limit:1,AfterId:1),1,default));
        Assert.Equal(2,page.GetProperty("next_after_id").GetInt64());
        Assert.Throws<ArgumentException>(()=>db.Read(new("aggregate",AfterId:2),1,default));
        db.Facts("types","a",[(1,"a","{}")],null,"",0,5,default);
        db.Facts("types","b",[(2,"b","{}")],2,"",0,5,default);
        Assert.Contains("\"rebuilt\":false",db.Facts("types","a",[],null,"",0,5,default));
    }

    [Fact]
    public void FactCursorKeepsRepeatedIdsAndRefusesDifferentRevisions()
    {
        using var db=Open();
        var raw=db.Facts("parameters","v1",[(1,"one","{}"),(1,"two","{}"),(2,"three","{}")],null,"",0,1,default);
        var cursor=JsonSerializer.Deserialize<JsonElement>(raw).GetProperty("next_cursor");
        var next=db.Facts("parameters","v1",[],null,"",0,2,default,cursor);
        Assert.Contains("two",next);
        Assert.Contains("three",next);
        Assert.DoesNotContain("one",next);
        Assert.Throws<InvalidOperationException>(()=>db.Facts("parameters","v2",[],null,"",0,1,default,cursor));
    }
}
