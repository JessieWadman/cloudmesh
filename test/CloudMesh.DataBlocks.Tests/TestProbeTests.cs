namespace CloudMesh.DataBlocks.Tests;

public class TestProbeTests
{
    [Fact]
    public async Task WhenExpectedResultIsReceived()
    {
        var testProbe = new TestProbe();
        await using var worker = new Forwarder(testProbe);
        
        DataBlockScheduler.ScheduleTellOnce(worker, 100, "Hello", null);
        
        var result = testProbe.Expect<string>();
        Assert.Equal("Hello", result);
    }
    
    [Fact]
    public async Task WhenWrongResultIsReceived()
    {
        var testProbe = new TestProbe();
        await using var worker = new Forwarder(testProbe);
        
        DataBlockScheduler.ScheduleTellOnce(worker, 100, "Hello", null);

        Assert.Throws<InvalidOperationException>(() => testProbe.Expect<int>());
    }
    
    [Fact]
    public void WhenNoMessageShouldBeReceived()
    {
        var testProbe = new TestProbe();
        testProbe.ExpectNoMessage();
    }
    
    [Fact]
    public async Task WhenNoMessageIsExpectedButReceived()
    {
        var testProbe = new TestProbe();
        await using var worker = new Forwarder(testProbe);
        
        DataBlockScheduler.ScheduleTellOnce(worker, 100, "Hello", null);

        Assert.Throws<InvalidOperationException>(() => testProbe.ExpectNoMessage());
    }
    
    [Fact]
    public async Task AMessageEndsTheWaitWhenItArrives()
    {
        const int messages = 1000;
        var testProbe = new TestProbe();
        await using var worker = new Forwarder(testProbe);

        var started = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < messages; i++)
        {
            await worker.SubmitAsync(i, null);
            Assert.Equal(i, testProbe.Expect<int>());
        }

        // A probe that looks for a message every 10 ms needs 10 seconds or more.
        Assert.True(started.Elapsed < TimeSpan.FromSeconds(5), $"{messages} messages took {started.Elapsed}");
    }

    [Fact]
    public async Task AMessageOfADerivedClassThatDoesNotPulseIsFound()
    {
        var testProbe = new Silent();
        var adder = Task.Run(() => testProbe.Put("Hello"));

        Assert.Equal("Hello", testProbe.Expect<string>());
        await adder;
    }

    private sealed class Silent : TestProbe
    {
        public void Put(string message)
        {
            lock (Locker) Messages.Enqueue(message);
        }
    }

    private class Forwarder : DataBlock
    {
        public Forwarder(ICanSubmit target)
        {
            ReceiveAnyAsync(msg => target.SubmitAsync(msg, Sender));
        }
    }
}