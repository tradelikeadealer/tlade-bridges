// TLADe — Java copy of tools/indicatorV3/calc/TLADeLevels.cs (for MotiveWave): one of its public classes, in its own file as Java requires.
package tlade.calc;

/** A wall of the payload (walls / band): the fields the terminal's chart and analysis read. */
public class GexWall
{
    public double Strike;
    public String Label, State;
    public boolean IsBalanced, Spring;
    public double Call, Put;
    public Double HoldV2, BreakV2;
}
