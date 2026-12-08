// TLADe — Java copy of tools/indicatorV3/calc/TLADeLevels.cs (for MotiveWave): one of its public classes, in its own file as Java requires.
package tlade.calc;

public class FieldArrow
{
    public String Kind, Side; public double From, To;
    public FieldArrow() { }
    FieldArrow(String kind, double from, double to) { Kind = kind; From = from; To = to; }
}
