using System.Diagnostics;
using System.Text.Json;
using ClaudeRevit.Services;
if(OperatingSystem.IsLinux())System.Runtime.InteropServices.NativeLibrary.SetDllImportResolver(typeof(SQLitePCL.SQLite3Provider_sqlite3).Assembly,(name,_,_)=>name=="sqlite3"?System.Runtime.InteropServices.NativeLibrary.Load("libsqlite3.so.0"):IntPtr.Zero);
var path=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".db");
try
{
using var db=new ProjectIndex(path);
IndexRow Row(int n,string mark)=>new(n,"UID"+n,"Walls","Wall "+n,n%70,n%23,mark,4,10,2);
int N=args.Length==0?1000000:int.Parse(args[0]);
if(N is <100 or >5000000)throw new ArgumentOutOfRangeException(nameof(N));
void Measure(string step,Action f){
 var sw=Stopwatch.StartNew();f();sw.Stop();
 using var proc=Process.GetCurrentProcess();
 Console.WriteLine($"{step}: {sw.ElapsedMilliseconds} ms; peakRSS={proc.PeakWorkingSet64/1048576.0:f1} MiB; db={new FileInfo(path).Length/1048576.0:f1} MiB; live heap={GC.GetTotalMemory(true)/1048576.0:f1} MiB");
}
Measure("base",()=>{});
Measure($"sync {N}",()=>db.Sync(Enumerable.Range(1,N).Select(i=>Row(i,"A")),null,1,default));
Measure("update 100",()=>db.Sync(Enumerable.Range(1,100).Select(i=>Row(i,"B")),Enumerable.Range(1,100).Select(i=>(long)i),2,default));
var q=new IndexQuery("query",Search:"B",Limit:150);
var result=JsonSerializer.Deserialize<JsonElement>(db.Read(q,2,default));
if(result.GetProperty("rows").GetArrayLength()!=100)throw new Exception("delta mismatch");
IEnumerable<(long,string,string)> Fields()=>Enumerable.Range(1,N*5).Select(i=>((long)((i-1)/5+1),"Field"+i%5,"{\"value\":\"parameter\"}"));
Measure($"{N*5} parameters",()=>db.Facts("parameters","2",Fields(),null,"",0,100,default));
Measure("100 cached reads",()=>{for(int i=0;i<100;i++){var r=db.Facts("parameters","2",Fields(),null,"",100*i,100,default);if(r.Contains("\"rebuilt\":true"))throw new Exception();}});
JsonElement? cursor=null;
Measure("100 cursor reads",()=>{
    for(int i=0;i<100;i++)
    {
        using var response=JsonDocument.Parse(db.Facts("parameters","2",Fields(),null,"",0,100,default,cursor));
        var next=response.RootElement.GetProperty("next_cursor");
        if(next.ValueKind==JsonValueKind.Null)break;
        cursor=next.Clone();
    }
});
Measure("verify rows",()=>{
    var check=db.Verify(Enumerable.Range(1,N).Select(i=>Row(i,i<=100?"B":"A")),default);
    if(check.Different!=0||check.Checked!=N||check.Indexed!=N)throw new Exception("verification mismatch");
});
}
finally {File.Delete(path);}
