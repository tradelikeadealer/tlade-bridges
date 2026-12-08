// TLADe — Java copy of tools/indicatorV3/calc/TLADeLevels.cs (for MotiveWave): one of its public classes, in its own file as Java requires.
package tlade.calc;

import java.util.ArrayList;
import java.util.List;

public class ChartSelection
{
    public List<ChartLine> Lines = new ArrayList<>();
    /** LWChart's loadedStrikeKey: every wall with a line (the active GEX bars and the Quantum nodes). */
    public List<Double> LoadedStrikes = new ArrayList<>();
}
