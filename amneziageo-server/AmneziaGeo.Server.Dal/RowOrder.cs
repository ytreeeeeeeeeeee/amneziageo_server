namespace AmneziaGeo.Server.Dal;

internal static class RowOrder
{
    public static int Destination(int from, int target, bool before)
    {
        if (from == target)
        {
            return from;
        }

        var after = before ? target : target + 1;
        return from < target ? after - 1 : after;
    }

    public static void Place<T, TPosition>(List<T> rows, int from, int to, Func<T, TPosition> position, Action<T, TPosition> set)
    {
        var first = Math.Min(from, to);
        var last = Math.Max(from, to);
        var positions = rows.GetRange(first, last - first + 1).Select(position).ToArray();
        var moved = rows[from];
        rows.RemoveAt(from);
        rows.Insert(to, moved);
        for (var at = first; at <= last; at++)
        {
            set(rows[at], positions[at - first]);
        }
    }
}
