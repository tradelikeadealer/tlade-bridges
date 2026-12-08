// TLADe — Java copy of tools/indicatorV3/calc/TLADeLevels.cs (for MotiveWave): one of its public classes, in its own file as Java requires.
package tlade.calc;

/** The snapshot's system levels (payload `system`), futures scale. */
public class SystemLevels
{
    public Double ZeroGamma, MaxPain, DeltaFlip, EmHigh, EmLow, EmHighRth, EmLowRth, VolBandHigh, VolBandLow, PutWall1, CallWall1;
    /** context.zeroGamma: where the analysis' reclaim stops. ZeroGamma above is systemGexLevels' (the chart's line). */
    public Double ContextZeroGamma;
    /** systemGexLevels.emRangeRth: the WIDTH of the RTH expected-move band. The terminal anchors it on the RTH open
     * (Structure.EmRth) and writes the band into EmHighRth / EmLowRth (TerminalView.Recompute, as App.tsx). */
    public Double EmRangeRth;
    /** system.charmMagnet: the chart's Charm Magnet line (LWChart.tsx CHARM MAGNET LINE), its strike and its kind as
     * published ("Pressure", ...); null when the snapshot has none. */
    public Double CharmMagnet;
    public String CharmMagnetKind;
}
