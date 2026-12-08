// TLADe — an H1 AVWAP displacement line (Worldline of tools/indicatorV3/calc/TLADeWorldlines.cs), Java copy.
package tlade.calc;

import java.util.ArrayList;
import java.util.List;

public final class Worldline
{
    public String Id;
    public boolean Bull;
    public String Intensity;          // STRONG / REGULAR / WEAK
    public long AnchorTs; public double AnchorPrice;
    public long DisplacementBarTs;
    public List<WlPoint> Series = new ArrayList<>();
    public boolean Alive = true;
    public Long DeathTs; public Double DeathPrice;
    public List<WlHold> Holds = new ArrayList<>();
}
