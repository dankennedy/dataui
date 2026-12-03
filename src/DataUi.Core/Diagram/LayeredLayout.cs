namespace DataUi.Core.Diagram;

/// <summary>A box to lay out: its id and size.</summary>
public sealed record LayoutNode(int Id, double Width, double Height);

/// <summary>Where a box goes: its top-left corner.</summary>
public sealed record LayoutPosition(int Id, double X, double Y);

/// <summary>
/// A layered (Sugiyama-style) layout for relationship diagrams: each edge points from a referencing
/// table to the one it references, which is placed in a column further right. Cycles are broken
/// first; a few barycentre sweeps order each column to reduce crossings; unconnected groups stack
/// vertically. Simple, deterministic and quick for the tens of tables a diagram holds.
/// </summary>
public static class LayeredLayout
{
    public const double ColumnGap = 90;
    public const double RowGap = 30;
    public const double GroupGap = 60;
    private const int Sweeps = 6;

    public static IReadOnlyList<LayoutPosition> Arrange(IReadOnlyList<LayoutNode> nodes, IReadOnlyList<(int From, int To)> edges)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(edges);
        var byId = nodes.ToDictionary(node => node.Id);
        var links = edges.Where(edge => edge.From != edge.To && byId.ContainsKey(edge.From) && byId.ContainsKey(edge.To)).Distinct().ToList();
        var positions = new List<LayoutPosition>();
        var top = 0.0;
        foreach (var group in Groups(nodes, links))
        {
            var groupEdges = links.Where(edge => group.Contains(edge.From)).ToList();
            var placed = ArrangeGroup([.. nodes.Where(node => group.Contains(node.Id))], groupEdges, top);
            positions.AddRange(placed);
            top = placed.Max(position => position.Y + byId[position.Id].Height) + GroupGap;
        }

        return positions;
    }

    private static List<LayoutPosition> ArrangeGroup(List<LayoutNode> nodes, List<(int From, int To)> edges, double top)
    {
        var acyclic = BreakCycles(nodes, edges);
        var layerOf = Layers(nodes, acyclic);
        var layers = nodes.GroupBy(node => layerOf[node.Id]).OrderBy(group => group.Key).Select(group => group.Select(node => node.Id).ToList()).ToList();
        Order(layers, acyclic);

        var byId = nodes.ToDictionary(node => node.Id);
        var heights = layers.Select(layer => layer.Sum(id => byId[id].Height) + (RowGap * (layer.Count - 1))).ToList();
        var tallest = heights.Max();
        var positions = new List<LayoutPosition>();
        var x = 0.0;
        for (var index = 0; index < layers.Count; index++)
        {
            var y = top + ((tallest - heights[index]) / 2);
            foreach (var id in layers[index])
            {
                positions.Add(new LayoutPosition(id, x, y));
                y += byId[id].Height + RowGap;
            }

            x += layers[index].Max(id => byId[id].Width) + ColumnGap;
        }

        return positions;
    }

    // Connected groups (ignoring direction), in the order their first node appears.
    private static List<HashSet<int>> Groups(IReadOnlyList<LayoutNode> nodes, List<(int From, int To)> edges)
    {
        var neighbours = nodes.ToDictionary(node => node.Id, _ => new List<int>());
        foreach (var (from, to) in edges)
        {
            neighbours[from].Add(to);
            neighbours[to].Add(from);
        }

        var groups = new List<HashSet<int>>();
        var seen = new HashSet<int>();
        foreach (var node in nodes)
        {
            if (!seen.Add(node.Id))
            {
                continue;
            }

            var group = new HashSet<int> { node.Id };
            var stack = new Stack<int>([node.Id]);
            while (stack.TryPop(out var id))
            {
                foreach (var next in neighbours[id].Where(seen.Add))
                {
                    group.Add(next);
                    stack.Push(next);
                }
            }

            groups.Add(group);
        }

        return groups;
    }

    // Drops edges that close a cycle (found depth-first) so layers can be assigned.
    private static List<(int From, int To)> BreakCycles(List<LayoutNode> nodes, List<(int From, int To)> edges)
    {
        var outgoing = nodes.ToDictionary(node => node.Id, node => edges.Where(edge => edge.From == node.Id).Select(edge => edge.To).ToList());
        var state = new Dictionary<int, int>(); // 1 on the current path, 2 finished.
        var kept = new List<(int From, int To)>();

        void Visit(int id)
        {
            state[id] = 1;
            foreach (var to in outgoing[id])
            {
                var seen = state.GetValueOrDefault(to);
                if (seen == 1)
                {
                    continue;
                }

                kept.Add((id, to));
                if (seen == 0)
                {
                    Visit(to);
                }
            }

            state[id] = 2;
        }

        foreach (var node in nodes.Where(node => !state.ContainsKey(node.Id)))
        {
            Visit(node.Id);
        }

        return kept;
    }

    // Longest path from the referencing side: a table sits one column right of every table referencing it.
    private static Dictionary<int, int> Layers(List<LayoutNode> nodes, List<(int From, int To)> edges)
    {
        var layer = nodes.ToDictionary(node => node.Id, _ => 0);
        for (var changed = true; changed;)
        {
            changed = false;
            foreach (var (from, to) in edges)
            {
                if (layer[to] < layer[from] + 1)
                {
                    layer[to] = layer[from] + 1;
                    changed = true;
                }
            }
        }

        return layer;
    }

    private static void Order(List<List<int>> layers, List<(int From, int To)> edges)
    {
        for (var sweep = 0; sweep < Sweeps; sweep++)
        {
            var forward = sweep % 2 == 0;
            for (var step = 1; step < layers.Count; step++)
            {
                var index = forward ? step : layers.Count - 1 - step;
                var neighbour = layers[forward ? index - 1 : index + 1];
                var rank = neighbour.Select((id, position) => (id, position)).ToDictionary(pair => pair.id, pair => (double)pair.position);
                var current = layers[index];
                var original = current.Select((id, position) => (id, position)).ToDictionary(pair => pair.id, pair => (double)pair.position);
                layers[index] = [.. current.OrderBy(id =>
                {
                    var linked = edges
                        .Where(edge => edge.From == id || edge.To == id)
                        .Select(edge => edge.From == id ? edge.To : edge.From)
                        .Where(rank.ContainsKey)
                        .Select(other => rank[other])
                        .ToList();
                    return linked.Count == 0 ? original[id] : linked.Average();
                }).ThenBy(id => original[id])];
            }
        }
    }
}
