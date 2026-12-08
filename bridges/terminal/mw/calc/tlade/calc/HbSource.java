// TLADe — Java copy of tools/indicatorV3/calc/TLADeHoldBreak.cs (for MotiveWave): HbSource, one of its public classes,
// in its own file as Java requires.
package tlade.calc;

/** A confluence: a price (within the wall's tolerance) or a zone (containing the wall), worth some points. */
public final class HbSource { public boolean Zone; public double Price, Low, High, Points; public String Tag; }
