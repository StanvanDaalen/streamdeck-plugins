namespace StanSpotify;

/// <summary>
/// Which part of a picture a key shows, from its place on the device. Keys that belong together are found by where
/// they are, so a block works anywhere on the page. No drawing and no Stream Deck here, so the tests can run it alone.
/// </summary>
internal static class Blocks
{
    public readonly record struct Cell(string Id, int Column, int Row);

    /// <summary>
    /// The place of each key in its block of <paramref name="size"/> × <paramref name="size"/> keys. The first key that is
    /// not in a block yet (from the top left) is the top left corner of the next one, so blocks can touch each other.
    /// </summary>
    public static Dictionary<string, (int Column, int Row, int Block)> Squares(IEnumerable<Cell> cells, int size)
    {
        var left = cells.OrderBy(c => c.Row).ThenBy(c => c.Column).ToList();
        var places = new Dictionary<string, (int, int, int)>();
        for (int block = 0; left.Count > 0; block++)
        {
            int row = left[0].Row, column = left[0].Column;
            bool In(Cell c, int from) => c.Row >= row && c.Row < row + size && c.Column >= from && c.Column < from + size;
            // A block that misses its corner (still being filled, or cut off by the edge of the device) starts further left.
            if (left.Count(c => In(c, column)) < size * size)
                column = left.Where(c => c.Row < row + size && c.Column > column - size && c.Column <= column).Min(c => c.Column);
            foreach (var c in left.Where(c => In(c, column))) places[c.Id] = (c.Column - column, c.Row - row, block);
            left.RemoveAll(c => In(c, column));
        }
        return places;
    }

    /// <summary>Keys next to each other in one row: the place of each key in its row, and how long that row is.</summary>
    public static Dictionary<string, (int Index, int Count)> Rows(IEnumerable<Cell> cells)
    {
        var places = new Dictionary<string, (int, int)>();
        foreach (var row in cells.GroupBy(c => c.Row))
        {
            var run = new List<Cell>();
            void Close() { for (int i = 0; i < run.Count; i++) places[run[i].Id] = (i, run.Count); run.Clear(); }
            foreach (var c in row.OrderBy(c => c.Column))
            {
                if (run.Count > 0 && c.Column != run[^1].Column + 1) Close();
                run.Add(c);
            }
            Close();
        }
        return places;
    }

    /// <summary>The key itself and every key that touches it, directly or through others.</summary>
    public static HashSet<string> Touching(IReadOnlyCollection<Cell> cells, string id)
    {
        var found = new HashSet<string>();
        var todo = new Queue<Cell>(cells.Where(c => c.Id == id));
        while (todo.TryDequeue(out var at))
        {
            if (!found.Add(at.Id)) continue;
            foreach (var c in cells)
                if (Math.Abs(c.Column - at.Column) + Math.Abs(c.Row - at.Row) == 1 && !found.Contains(c.Id)) todo.Enqueue(c);
        }
        return found;
    }
}
