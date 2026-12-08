// TLADe — a breakout marker (Breakout of tools/indicatorV3/calc/TLADeStructure.cs), Java copy.
package tlade.calc;

public final class Breakout
{
    public long Time; public double Price; public boolean Bull; public String Tf;
    public boolean Invalidated, HasFvg, FvgMitigated;
    public Double FvgTop, FvgBottom; public Long FvgTime;
    public String getLabel() { return "BO " + (Bull ? "L" : "S") + " " + Tf; }
}
