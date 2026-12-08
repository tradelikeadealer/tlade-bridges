// TLADe — Java copy of tools/indicatorV3/calc/TLADeLevels.cs (for MotiveWave): one of its public classes, in its own file as Java requires.
package tlade.calc;

/** The chart legend's switches (ChartSection: showZeroGamma, showMaxPain, showDeltaFlip, showVolBands, showEM,
 * showCallWall, showPutWall). The GEX block itself (showGexLevels) is always on in the terminal. */
public class LevelVisibility
{
    public boolean ZeroGamma = true, MaxPain = true, DeltaFlip = true, VolBands = true, Em = true, CallWall = true, PutWall = true;
}
