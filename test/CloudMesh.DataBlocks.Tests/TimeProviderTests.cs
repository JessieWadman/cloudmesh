using System.Threading.Channels;
using Microsoft.Extensions.Time.Testing;

namespace CloudMesh.DataBlocks.Tests;

/// <summary>
/// Proves the DataBlock timers run on the injected <see cref="TimeProvider"/>: the fake clock is advanced and no
/// test sleeps. A "sync" message is a FIFO marker that is only handled after every earlier message, so it proves
/// the block has caught up with the test (timers armed, earlier messages handled) before the clock moves.
/// </summary>
public class TimeProviderTests
{
    private static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(30);

    private static async Task<T> NextAsync<T>(ChannelReader<T> reader)
        => await reader.ReadAsync().AsTask().WaitAsync(HangGuard);

    private static void AssertNothingPending<T>(ChannelReader<T> reader)
        => Assert.False(reader.TryRead(out _));

    // ---------------------------------------------------------------- idle timeout

    private sealed class IdleBlock : DataBlock
    {
        public readonly Channel<string> Events = Channel.CreateUnbounded<string>();

        public IdleBlock(TimeProvider timeProvider, TimeSpan idle, bool handleTimeout)
            : base(8, timeProvider)
        {
            SetIdleTimeout(idle);
            ReceiveAsync<string>(msg => Events.Writer.WriteAsync("msg:" + msg));
            if (handleTimeout)
                ReceiveTimeoutAsync(() => Events.Writer.WriteAsync("timeout"));
        }

        protected override ValueTask AfterStop()
        {
            Events.Writer.TryWrite("stopped");
            return ValueTask.CompletedTask;
        }

        public async Task SyncAsync(string name)
        {
            await SubmitAsync(name, null);
            Assert.Equal("msg:" + name, await NextAsync(Events.Reader));
        }
    }

    [Fact]
    public async Task IdleTimeout_FiresExactlyWhenDue_NotBefore()
    {
        var clock = new FakeTimeProvider();
        await using var block = new IdleBlock(clock, TimeSpan.FromMilliseconds(300), handleTimeout: true);

        clock.Advance(TimeSpan.FromMilliseconds(299));
        await block.SyncAsync("a");          // resets the window: due at 299 + 300
        AssertNothingPending(block.Events.Reader);

        clock.Advance(TimeSpan.FromMilliseconds(299));
        await block.SyncAsync("b");          // still 1 ms short of the window, so no timeout; resets again
        AssertNothingPending(block.Events.Reader);

        clock.Advance(TimeSpan.FromMilliseconds(299));
        await block.SyncAsync("c");
        AssertNothingPending(block.Events.Reader);

        clock.Advance(TimeSpan.FromMilliseconds(300));   // exactly the window since "c"
        Assert.Equal("timeout", await NextAsync(block.Events.Reader));
        AssertNothingPending(block.Events.Reader);
    }

    [Fact]
    public async Task IdleTimeout_WithoutHandler_StopsTheBlockWhenDue()
    {
        var clock = new FakeTimeProvider();
        await using var block = new IdleBlock(clock, TimeSpan.FromSeconds(10), handleTimeout: false);

        clock.Advance(TimeSpan.FromSeconds(10) - TimeSpan.FromMilliseconds(1));
        await block.SyncAsync("a");
        AssertNothingPending(block.Events.Reader);

        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal("stopped", await NextAsync(block.Events.Reader));
    }

    [Fact]
    public async Task IdleTimeout_MeasuresIdleOnTheInjectedClock_NotTheWallClock()
    {
        var clock = new FakeTimeProvider();
        await using var block = new IdleBlock(clock, TimeSpan.FromHours(1), handleTimeout: true);

        // A real second passes during the awaits; the fake clock has not moved, so nothing may fire.
        await block.SyncAsync("a");
        await block.SyncAsync("b");
        AssertNothingPending(block.Events.Reader);

        clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal("timeout", await NextAsync(block.Events.Reader));
    }

    // ---------------------------------------------------------------- BufferBlock flush

    private sealed class Batcher : BufferBlock<int>
    {
        public readonly Channel<int[]> Batches = Channel.CreateUnbounded<int[]>();
        public readonly Channel<string> Syncs = Channel.CreateUnbounded<string>();

        public Batcher(TimeProvider timeProvider, int capacity, TimeSpan maxWait)
            : base(capacity, maxWait, timeProvider)
        {
            ReceiveAsync<string>(s => Syncs.Writer.WriteAsync(s));
        }

        protected override ValueTask FlushAsync(int[] messages)
        {
            Batches.Writer.TryWrite(messages);
            return ValueTask.CompletedTask;
        }

        public async Task SendAsync(params int[] values)
        {
            foreach (var v in values)
                await SubmitAsync(v, null);
            await SyncAsync();
        }

        public async Task SyncAsync()
        {
            await SubmitAsync("sync", null);
            await NextAsync(Syncs.Reader);
        }
    }

    [Fact]
    public async Task BufferBlock_FlushesExactlyWhenMaxWaitElapses_NotBefore()
    {
        var clock = new FakeTimeProvider();
        await using var block = new Batcher(clock, 10, TimeSpan.FromMilliseconds(500));

        await block.SendAsync(1, 2);

        clock.Advance(TimeSpan.FromMilliseconds(499));
        await block.SyncAsync();
        AssertNothingPending(block.Batches.Reader);

        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(new[] { 1, 2 }, await NextAsync(block.Batches.Reader));
        AssertNothingPending(block.Batches.Reader);
    }

    [Fact]
    public async Task BufferBlock_MaxWaitIsMeasuredFromTheFirstMessageOfTheBatch()
    {
        var clock = new FakeTimeProvider();
        await using var block = new Batcher(clock, 10, TimeSpan.FromMilliseconds(500));

        await block.SendAsync(1);
        clock.Advance(TimeSpan.FromMilliseconds(300));
        await block.SendAsync(2);            // a later message does not push the flush back

        clock.Advance(TimeSpan.FromMilliseconds(199));
        await block.SyncAsync();
        AssertNothingPending(block.Batches.Reader);

        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(new[] { 1, 2 }, await NextAsync(block.Batches.Reader));
    }

    [Fact]
    public async Task BufferBlock_NextBatchStartsItsOwnWindowAfterAFlush()
    {
        var clock = new FakeTimeProvider();
        await using var block = new Batcher(clock, 10, TimeSpan.FromMilliseconds(500));

        await block.SendAsync(1);
        clock.Advance(TimeSpan.FromMilliseconds(500));
        Assert.Equal(new[] { 1 }, await NextAsync(block.Batches.Reader));

        await block.SendAsync(2);
        clock.Advance(TimeSpan.FromMilliseconds(499));
        await block.SyncAsync();
        AssertNothingPending(block.Batches.Reader);

        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(new[] { 2 }, await NextAsync(block.Batches.Reader));
    }

    [Fact]
    public async Task BufferBlock_FlushesAtCapacityWithoutTheClockMoving()
    {
        var clock = new FakeTimeProvider();
        await using var block = new Batcher(clock, 3, TimeSpan.FromHours(1));

        await block.SendAsync(1, 2, 3);

        Assert.Equal(new[] { 1, 2, 3 }, await NextAsync(block.Batches.Reader));
    }

    [Fact]
    public async Task BufferRouter_AcceptsAnInjectedClock_AndForwardsAFullBatch()
    {
        var clock = new FakeTimeProvider();
        var sink = new Recorder();
        await using var router = new BufferRouter<int>(2, TimeSpan.FromHours(1), sink, clock);

        await router.SubmitAsync(7, null);
        await router.SubmitAsync(8, null);

        Assert.Equal(new[] { 7, 8 }, Assert.IsType<int[]>(await NextAsync(sink.Received.Reader)));
    }

    // ---------------------------------------------------------------- AggregationDataBlock flush

    private sealed class Summer : AggregationDataBlock<int>
    {
        private int sum;
        public readonly Channel<int> Flushed = Channel.CreateUnbounded<int>();
        public readonly Channel<string> Syncs = Channel.CreateUnbounded<string>();

        public Summer(TimeProvider timeProvider, TimeSpan window)
            : base(window, 8, timeProvider)
        {
            ReceiveAsync<string>(s => Syncs.Writer.WriteAsync(s));
        }

        protected override bool ReceiveOne(int message)
        {
            sum += message;
            return true;
        }

        protected override ValueTask FlushAsync()
        {
            Flushed.Writer.TryWrite(sum);
            sum = 0;
            return ValueTask.CompletedTask;
        }

        public async Task SyncAsync()
        {
            await SubmitAsync("sync", null);
            await NextAsync(Syncs.Reader);
        }
    }

    [Fact]
    public async Task AggregationBlock_FlushesExactlyWhenTheWindowElapses_NotBefore()
    {
        var clock = new FakeTimeProvider();
        await using var block = new Summer(clock, TimeSpan.FromSeconds(2));

        await block.SubmitAsync(5, null);
        await block.SubmitAsync(6, null);
        await block.SyncAsync();

        clock.Advance(TimeSpan.FromMilliseconds(1999));
        await block.SyncAsync();
        AssertNothingPending(block.Flushed.Reader);

        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(11, await NextAsync(block.Flushed.Reader));

        // A new window opens with the next message.
        await block.SubmitAsync(1, null);
        await block.SyncAsync();
        clock.Advance(TimeSpan.FromMilliseconds(1999));
        await block.SyncAsync();
        AssertNothingPending(block.Flushed.Reader);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(1, await NextAsync(block.Flushed.Reader));
    }

    // ---------------------------------------------------------------- Scheduler

    private sealed class Recorder : ICanSubmit
    {
        public readonly Channel<object?> Received = Channel.CreateUnbounded<object?>();

        public ValueTask SubmitAsync<T>(T message, IDataBlockRef? sender)
        {
            Received.Writer.TryWrite(message);
            return ValueTask.CompletedTask;
        }

        public bool TrySubmit<T>(T message, IDataBlockRef? sender)
        {
            Received.Writer.TryWrite(message);
            return true;
        }
    }

    [Fact]
    public async Task ScheduleTellOnce_DeliversWhenTheFakeClockReachesTheDelay()
    {
        var clock = new FakeTimeProvider();
        var target = new Recorder();

        DataBlockScheduler.ScheduleTellOnce(target, TimeSpan.FromMilliseconds(100), "hello", null, clock);

        clock.Advance(TimeSpan.FromMilliseconds(99));
        AssertNothingPending(target.Received.Reader);

        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal("hello", await NextAsync(target.Received.Reader));
    }

    [Fact]
    public async Task ScheduleTellOnceCancelable_CancelBeforeDue_NeverDelivers()
    {
        var clock = new FakeTimeProvider();
        var target = new Recorder();

        var handle = DataBlockScheduler.ScheduleTellOnceCancelable(target, TimeSpan.FromSeconds(1), "late", null, clock);
        var kept = DataBlockScheduler.ScheduleTellOnceCancelable(target, TimeSpan.FromSeconds(1), "kept", null, clock);
        handle.Cancel();

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal("kept", await NextAsync(target.Received.Reader));
        AssertNothingPending(target.Received.Reader);
        kept.Cancel();
    }

    [Fact]
    public async Task ScheduleTellRepeatedly_DeliversWhenTheFirstIntervalElapses()
    {
        var clock = new FakeTimeProvider();
        var target = new Recorder();

        var handle = DataBlockScheduler.ScheduleTellRepeatedly(target, TimeSpan.FromSeconds(3), "tick", null, clock);

        clock.Advance(TimeSpan.FromMilliseconds(2999));
        AssertNothingPending(target.Received.Reader);

        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal("tick", await NextAsync(target.Received.Reader));
        handle.Cancel();
    }

    [Fact]
    public void NullTimeProvider_IsRejected()
    {
        Assert.Throws<ArgumentNullException>(() => new IdleBlock(null!, TimeSpan.FromSeconds(1), true));
        Assert.Throws<ArgumentNullException>(() =>
            DataBlockScheduler.ScheduleTellOnce(new Recorder(), TimeSpan.Zero, "x", null, null!));
    }
}
