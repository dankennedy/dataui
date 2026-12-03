using System.Collections.Concurrent;
using System.Diagnostics;
using AwesomeAssertions;
using DataUi.Core.Execution;

namespace DataUi.Platforms.Tests;

public sealed class SqlServerLongRunningTests(SqlServerFixture fixture) : IClassFixture<SqlServerFixture>
{
    private const string Loop =
        """
        DECLARE @i int = 0;
        WHILE @i < 3
        BEGIN
            SET @i += 1;
            RAISERROR('progress %d', 0, 1, @i) WITH NOWAIT;
            RAISERROR('problem %d', 16, 1, @i) WITH NOWAIT;
            WAITFOR DELAY '00:00:01';
        END
        """;

    [Fact]
    public async Task Messages_and_errors_sent_with_nowait_arrive_while_the_batch_runs()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        await using var session = fixture.NewSession("sales");
        var stopwatch = Stopwatch.StartNew();
        var arrived = new ConcurrentQueue<(long At, ExecutionMessage Message)>();

        var result = await session.ExecuteAsync(Loop, ExecutionOptions.Default, message => arrived.Enqueue((stopwatch.ElapsedMilliseconds, message)), CancellationToken.None);

        var finishedAt = stopwatch.ElapsedMilliseconds;
        var messages = arrived.Where(item => item.Message.Text.Contains("progress", StringComparison.Ordinal) || item.Message.Text.Contains("problem", StringComparison.Ordinal)).ToList();
        messages.Select(item => (item.Message.Severity, item.Message.Text)).Should().Equal(
            (MessageSeverity.Info, "progress 1"),
            (MessageSeverity.Error, "Msg 50000, Level 16, State 1, Line 6: problem 1"),
            (MessageSeverity.Info, "progress 2"),
            (MessageSeverity.Error, "Msg 50000, Level 16, State 1, Line 6: problem 2"),
            (MessageSeverity.Info, "progress 3"),
            (MessageSeverity.Error, "Msg 50000, Level 16, State 1, Line 6: problem 3"));
        messages[1].At.Should().BeLessThan(finishedAt - 1_500, "the first error is shown while the loop still runs");
        result.Status.Should().Be(ExecutionStatus.Failed);
        result.ErrorMessage.Should().Be("Msg 50000, Level 16, State 1, Line 6: problem 1");
    }

    [Fact]
    public async Task Cancelling_a_wait_stops_the_batch_promptly()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        await using var session = fixture.NewSession("sales");
        using var cancellation = new CancellationTokenSource();

        var run = Task.Run(() => session.ExecuteAsync("WHILE 1 = 1 WAITFOR DELAY '00:00:05'", ExecutionOptions.Default, _ => { }, cancellation.Token));
        await Task.Delay(1_000);
        var stopwatch = Stopwatch.StartNew();
        await cancellation.CancelAsync();
        var result = await run;

        result.Status.Should().Be(ExecutionStatus.Cancelled);
        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
        (await session.ExecuteAsync("SELECT 1", ExecutionOptions.Default, _ => { }, CancellationToken.None)).Status.Should().Be(ExecutionStatus.Succeeded);
    }

    [Fact]
    public async Task Cancelling_stops_a_batch_that_has_already_sent_messages()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        await using var session = fixture.NewSession("sales");
        using var cancellation = new CancellationTokenSource();
        var firstMessage = new TaskCompletionSource();
        const string loop = "DECLARE @i int = 0; WHILE @i < 10 BEGIN SET @i += 1; RAISERROR('Run number %d', 0, 1, @i) WITH NOWAIT; WAITFOR DELAY '00:00:02'; END";

        var run = Task.Run(() => session.ExecuteAsync(
            loop,
            ExecutionOptions.Default,
            message =>
            {
                if (message.Text.StartsWith("Run number", StringComparison.Ordinal))
                {
                    firstMessage.TrySetResult();
                }
            },
            cancellation.Token));
        await firstMessage.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.Delay(500);
        var stopwatch = Stopwatch.StartNew();
        await cancellation.CancelAsync();
        var result = await run;

        result.Status.Should().Be(ExecutionStatus.Cancelled);
        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(1), "the server stops the batch rather than the client waiting for it");
        (await session.ExecuteAsync("SELECT 1", ExecutionOptions.Default, _ => { }, CancellationToken.None)).Status.Should().Be(ExecutionStatus.Succeeded);
    }

    [Fact]
    public async Task Export_writes_every_row_through_the_synchronous_path()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        await using var session = fixture.NewSession("sales");
        var path = Path.Combine(Path.GetTempPath(), "dataui-tests", $"{Guid.NewGuid():N}.csv");

        var result = await session.ExportAsync(
            "SELECT order_id, note FROM dbo.orders ORDER BY order_id", path, new DataUi.Core.Export.ExportOptions(DataUi.Core.Export.ExportFormat.Csv), _ => { }, CancellationToken.None);

        result.Status.Should().Be(ExecutionStatus.Succeeded, result.ErrorMessage);
        var lines = await File.ReadAllLinesAsync(path);
        lines[0].Should().Be("order_id,note");
        lines.Should().HaveCount((int)result.RowsFetched + 1);
        result.RowsFetched.Should().BeGreaterThan(ExecutionOptions.DefaultRowLimit);
        File.Delete(path);
    }
}
