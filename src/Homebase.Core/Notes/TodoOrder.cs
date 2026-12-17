namespace Homebase.Core.Notes;

/// <summary>
/// The order a day's to-dos are in (docs/notes.md, In order): as somebody put them, from whichever pages they're in, with
/// what they haven't put anywhere in a place that makes sense.
/// </summary>
internal static class TodoOrder
{
    /// <summary>How far apart neighbors are put, so that there's room to put another between them many times over.</summary>
    private const long Apart = 1024;

    /// <summary>To-dos in order: each day's together, with what's overdue under today, and those with no day last, as they came.</summary>
    /// <param name="todos">As they are in their pages.</param>
    /// <param name="today">The day it is where the person is, or null when nobody said.</param>
    public static IEnumerable<Todo> Arrange(IEnumerable<(Todo Todo, LineOrder? Order)> todos, DateOnly? today)
    {
        var all = todos.ToArray();
        return all.Where(one => one.Todo.Day is not null).GroupBy(one => Under(one.Todo.Day!.Value, today)).OrderBy(group => group.Key)
            .SelectMany(group => Day(group.ToArray(), group.Key)).Select(one => one.Todo)
            .Concat(all.Where(one => one.Todo.Day is null).Select(one => one.Todo));
    }

    /// <summary>The day a to-do is shown under: its own, or today once that's gone by.</summary>
    public static DateOnly Under(DateOnly day, DateOnly? today) => today is { } now && day < now ? now : day;

    /// <summary>
    /// One day's, in order: what's left from days before first, then what's been put in order for this day, with anything
    /// that has a time and hasn't been put anywhere ahead of the first that's later, and the rest at the end.
    /// </summary>
    public static List<(Todo Todo, LineOrder? Order)> Day(IReadOnlyList<(Todo Todo, LineOrder? Order)> todos, DateOnly day)
    {
        bool Put((Todo Todo, LineOrder? Order) one) => one.Order?.On == day;
        bool Left((Todo Todo, LineOrder? Order) one) => one.Todo.Day < day && !Put(one);

        // Left over, they're in the order they had when they were last in one, the longest left first.
        var order = todos.Where(Left).OrderBy(one => one.Order?.On ?? one.Todo.Day).ThenBy(one => one.Order?.At ?? long.MaxValue).ToList();
        var left = order.Count;
        order.AddRange(todos.Where(Put).OrderBy(one => one.Order!.Value.At));
        foreach (var one in todos.Where(one => !Put(one) && !Left(one)))
        {
            var later = one.Todo.Time is { } time
                ? order.FindIndex(left, other => string.CompareOrdinal(other.Todo.Time, time) > 0)
                : -1;
            order.Insert(later < 0 ? order.Count : later, one);
        }
        return order;
    }

    /// <summary>
    /// Where each of a day's has to be said to be for them to be in this order, for those that don't say so already: only
    /// <paramref name="moved"/>, when there's room where it's gone, or every one that needs it.
    /// </summary>
    public static IEnumerable<(Todo Todo, LineOrder Order)> Places(
        IReadOnlyList<(Todo Todo, LineOrder? Order)> order, int moved, DateOnly day)
    {
        long? At(int index) => order[index].Order is { } put && put.On == day ? put.At : null;
        var others = Enumerable.Range(0, order.Count).Where(index => index != moved).ToArray();
        if (others.All(index => At(index) is not null))
        {
            var before = moved > 0 ? At(moved - 1) : null;
            var after = moved < order.Count - 1 ? At(moved + 1) : null;
            long? between = (before, after) switch
            {
                (null, null) => 0,
                ({ } last, null) => last + Apart,
                (null, { } first) => first - Apart,
                ({ } last, { } first) when first - last > 1 => last + (first - last) / 2,
                _ => null
            };
            if (between is { } at && Math.Abs(at) < 1L << 50)
            {
                yield return (order[moved].Todo, new LineOrder(day, at));
                yield break;
            }
        }
        // The one that moved last, so that if this stops partway it's where it was rather than ahead of all the rest.
        foreach (var index in others.Append(moved))
            if (At(index) != (index + 1) * Apart || index == moved)
                yield return (order[index].Todo, new LineOrder(day, (index + 1) * Apart));
    }
}
