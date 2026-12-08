// TLADe — Java copy of tools/indicatorV3/calc/TLADeLevels.cs (for MotiveWave): one of its public classes, in its own file as Java requires.
package tlade.calc;

import java.util.ArrayList;
import java.util.List;

public class LevelPayload
{
    public String Ticker, DateId, SessionId;
    public Long PublishedAtMs;
    public Double Spot;
    public SystemLevels System = new SystemLevels();
    public List<GexWall> Walls = new ArrayList<>(), Band = new ArrayList<>();
    public LevelRules Rules = new LevelRules();
}
