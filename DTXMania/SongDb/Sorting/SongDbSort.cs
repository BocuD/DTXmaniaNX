namespace DTXMania.SongDb.Sorting;

public abstract class SongDbSort
{
    /// <summary>Every sort the game offers, in the order the sort menu shows them. One instance each: a
    /// sorter is a strategy, and the sort cache keys on it.</summary>
    public static readonly SongDbSort[] All =
    [
        new SortDefault(),
        new SortByBox(),
        new SortByTitle(),
        new SortByArtist(),
        new SortByDifficulty(),
        new SortByLevel(),
        new SortByPlayer(),
        new SortByAllSongs(),
        new SortBySkill()
    ];

    public abstract string Name { get; }
    public abstract string IconName { get; }
    public abstract Task<SongNode> Sort(SongDb songDb);
    public virtual bool requireResort => false;
    
    protected static void OrderByDifficulty(List<SongNode> nodes)
    {
        nodes.Sort((a, b) =>
        {
            CChartData chartDataA = a.charts.FirstOrDefault(x => x != null);
            CChartData chartDataB = b.charts.FirstOrDefault(x => x != null);

            //push null-chart nodes to a consistent end instead of "equal"
            if (chartDataA == null && chartDataB == null) return 0;
            if (chartDataA == null) return 1;
            if (chartDataB == null) return -1;

            double levelA = chartDataA.SongInformation.GetLevel((int)a.filteredInstrumentPart);
            double levelB = chartDataB.SongInformation.GetLevel((int)b.filteredInstrumentPart);

            int cmp = levelA.CompareTo(levelB);
            if (cmp != 0) return cmp;

            //tie-break 1: title
            cmp = string.Compare(a.title, b.title, StringComparison.OrdinalIgnoreCase);
            if (cmp != 0) return cmp;

            //tie-break 2: use path so identical titles stay put
            return string.Compare(a.path, b.path, StringComparison.Ordinal);
        });
    }
    
    //null if it was never played on the current instrument
    protected static DateTime? GetLastPlayed(SongNode node)
    {
        return node.charts
            .Where(chart => chart != null && chart.HasChartForCurrentMode())
            .Select(chart => chart.ForCurrentInstrument().ScoreIniInformation)
            .Where(scoreIni => scoreIni.FileSize != 0)
            .Max(scoreIni => (DateTime?)scoreIni.LastModified);
    }

    protected static List<SongNode> OrderByLastPlayedDate(List<SongNode> nodes)
    {
        return nodes
            .OrderByDescending(node => node.nodeType == SongNode.ENodeType.BACKBOX)
            .ThenByDescending(GetLastPlayed)
            .ThenBy(node => node.title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(node => node.path, StringComparer.Ordinal)
            .ToList();
    }
}