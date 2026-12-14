namespace SlayMyStats.SlayMyStatsCode.BotNet.Graph;

public static partial class GraphSupport
{
    static GraphSupport()
    {
        // Where is a plain select, implemented for every element type (the unpatched Fool model needs it for bool).
        Signatures["Where"] = Signatures["Where"].Append("BOOL,BOOL,BOOL>BOOL").ToArray();
    }
}
