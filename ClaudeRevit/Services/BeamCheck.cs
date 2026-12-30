namespace ClaudeRevit.Services;

// Independent pin/roller elastic reference, uniform downward load. N/mm == kN/m.
internal sealed record BeamCase(string Document, string Member, Guid Version, Guid SectionVersion,
    double SpanMm,double LoadKnM,double E_MPa,double I_mm4,double W_mm3,double LimitMPa,double LimitMm)
{
    public BeamResult Calculate()
    {
        double[] values=[SpanMm,LoadKnM,E_MPa,I_mm4,W_mm3,LimitMPa,LimitMm];
        if(values.Any(v=>!double.IsFinite(v)||v<=0))throw new ArgumentException("Every beam input must be positive and finite.");
        var moment=LoadKnM*SpanMm*SpanMm/8;
        var deflection=5*LoadKnM*Math.Pow(SpanMm,4)/(384*E_MPa*I_mm4);
        var result=new BeamResult(moment/1e6,LoadKnM*SpanMm/2000,deflection,moment/W_mm3);
        if(!result.Valid)throw new ArgumentException("Out of range beam inputs.");
        return result;
    }
}
internal sealed record BeamResult(double MomentKnM,double SupportKn,double DeflectionMm,double StressMPa)
{
    internal bool Valid=>new[]{MomentKnM,SupportKn,DeflectionMm,StressMPa}.All(n=>n>0&&double.IsFinite(n));
    internal bool Matches(BeamResult other)
    {
        static bool Near(double a,double b)=>Math.Abs(a-b)<=a*0.001;
        return other.Valid && Near(MomentKnM,other.MomentKnM) && Near(SupportKn,other.SupportKn)
            && Near(DeflectionMm,other.DeflectionMm) && Near(StressMPa,other.StressMPa);
    }
}
