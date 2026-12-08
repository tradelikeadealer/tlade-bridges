// TLADe — Java copy of tools/indicatorV3/calc/TLADeView.cs (for MotiveWave): one of its public classes, in its own file as Java requires.
package tlade.calc;

/** The terminal chart's settings the user picks: the tab, Levels, range and the legend's switches. */
public final class ViewSettings
{
    public boolean NetView;                 // NET GEX tab; else TOT GEX ("both")
    public int LevelCount = 6;
    public Double RangePct;                 // null = the expected-move arena; else 3, 5, 8 or 10
    public LevelVisibility Visibility = new LevelVisibility();
}
