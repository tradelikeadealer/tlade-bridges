// TLADe — Java copy of tools/indicatorV3/calc/TLADeView.cs (for MotiveWave): one of its public classes, in its own file as Java requires.
package tlade.calc;

/** A wall with its Hold share: Hot = a published wall (hotLevels), which the terminal moves with the chart
 * (TLADeHoldBreak.cs); a band file's wall keeps the published value. */
public final class ViewWall { public double Price; public Double HoldV2; public boolean Hot; }
