using AwesomeAssertions;
using DataUi.Core.Diagram;

namespace DataUi.Tests;

public sealed class LayeredLayoutTests
{
    [Fact]
    public void Referenced_tables_sit_to_the_right_and_nothing_overlaps()
    {
        // 1 order_line -> 2 orders -> 3 customer, 2 orders -> 4 product, 5 invoice -> 3 customer; 6 alone.
        LayoutNode[] nodes = [new(1, 120, 80), new(2, 160, 140), new(3, 140, 100), new(4, 100, 60), new(5, 130, 90), new(6, 90, 40)];
        (int, int)[] edges = [(1, 2), (2, 3), (2, 4), (5, 3)];

        var positions = LayeredLayout.Arrange(nodes, edges).ToDictionary(position => position.Id);

        positions.Should().HaveCount(6);
        foreach (var (from, to) in edges)
        {
            positions[to].X.Should().BeGreaterThan(positions[from].X, $"{to} is referenced by {from}");
        }

        var boxes = nodes.Select(node => (node.Id, Left: positions[node.Id].X, Top: positions[node.Id].Y, Right: positions[node.Id].X + node.Width, Bottom: positions[node.Id].Y + node.Height)).ToList();
        foreach (var a in boxes)
        {
            foreach (var b in boxes.Where(b => b.Id > a.Id))
            {
                var overlap = a.Left < b.Right && b.Left < a.Right && a.Top < b.Bottom && b.Top < a.Bottom;
                overlap.Should().BeFalse($"{a.Id} and {b.Id} must not overlap");
            }
        }

        positions[6].Y.Should().BeGreaterThan(boxes.Where(box => box.Id != 6).Max(box => box.Bottom), "an unconnected table goes below the group");
    }

    [Fact]
    public void Cycles_and_self_references_still_lay_out()
    {
        LayoutNode[] nodes = [new(1, 100, 50), new(2, 100, 50), new(3, 100, 50)];

        var positions = LayeredLayout.Arrange(nodes, [(1, 2), (2, 3), (3, 1), (2, 2)]);

        positions.Select(position => position.X).Distinct().Should().HaveCount(3);
    }

    [Fact]
    public void A_large_schema_lays_out_quickly()
    {
        // 600 tables, each referencing up to two earlier ones: a sizeable real database.
        var nodes = Enumerable.Range(0, 600).Select(id => new LayoutNode(id, 160, 120)).ToList();
        var edges = Enumerable.Range(1, 599).SelectMany(id => new[] { (id, id / 2), (id, (id * 7) % id) }).ToList();
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        var positions = LayeredLayout.Arrange(nodes, edges);

        positions.Should().HaveCount(600);
        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
    }
}
