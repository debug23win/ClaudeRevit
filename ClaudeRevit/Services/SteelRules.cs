using System.Text.Json;
namespace ClaudeRevit.Services;

internal static class SteelRules
{
    internal static bool Prototype(string mode,string action)=>mode switch
    {
        "design"=>false,
        "drawing_prototype" when action=="create_steel"=>true,
        _=>throw new ArgumentException("Use drawing_prototype only with create_steel.")
    };
    internal static bool IsPrototype(JsonElement? metadata)=>metadata is {ValueKind:JsonValueKind.Object} data
        &&data.TryGetProperty("mode",out var mode)&&mode.ToString()=="drawing_prototype";

    internal static object ConvertValue(object original,JsonElement value)=>original switch
    {
        int when value.TryGetInt32(out int integer)=>integer,
        double when value.TryGetDouble(out double number)&&double.IsFinite(number)=>number,
        string when value.ValueKind==JsonValueKind.String&&value.GetString() is {Length:<=512} text&&!text.Contains('\0')=>text,
        bool when value.ValueKind is JsonValueKind.True or JsonValueKind.False=>value.GetBoolean(),
        _=>throw new ArgumentException("Use the original Steel scalar type and native units.")
    };
    internal static int End(double startZ,double endZ,string end)
    {
        if(!double.IsFinite(startZ+endZ)||Math.Abs(endZ-startZ)<1e-7||end is not ("top" or "bottom"))
            throw new ArgumentException("Choose top or bottom on a non-horizontal column.");
        return (startZ>endZ)==(end=="top")?0:1;
    }
    // Compare the complete multiset, including repeated bolts. Revit coordinates may
    // differ by tiny amounts after rotation or translation of the same connection.
    internal static bool SameEdges(IEnumerable<(double Diameter,double Distance)> source,
        IEnumerable<(double Diameter,double Distance)> target)
    {
        static (double,double) Key((double Diameter,double Distance) e)
            => (Math.Round(e.Diameter,3),Math.Round(e.Distance,3));
        return source.Select(Key).Order().SequenceEqual(target.Select(Key).Order());
    }

    internal static int UncheckedAxes<T>(IEnumerable<T> expected,IEnumerable<T> measured)
        =>expected.Except(measured).Count();

    internal static string Edge(double distance,double diameter,double minimum)
    {
        if(!double.IsFinite(distance+diameter+minimum)||diameter<=0||minimum<0)return "unknown";
        return distance<=diameter/2?"breakout":distance<minimum?"below_minimum":minimum==0?"review_required":"within_supplied_limit";
    }
}
