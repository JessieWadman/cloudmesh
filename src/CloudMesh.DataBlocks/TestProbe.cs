namespace CloudMesh.DataBlocks;

/// <summary>
/// A <see cref="CaptureBlock"/> with blocking assertion helpers for tests, in the spirit of Akka's TestProbe.
/// Use it as a message target, then assert on what arrived with <see cref="Expect{T}(int, Func{T, bool})"/> and
/// <see cref="ExpectNoMessage(int)"/>.
/// </summary>
// PERF: This is primarily used for testing, so boxing is fine.
public class TestProbe : CaptureBlock
{
    private static long counter;

    /// <summary>Creates a probe with a unique auto-generated name.</summary>
    public TestProbe()
    {
        Name = "TestProbe-" + Interlocked.Increment(ref counter);
        Path = Name;
    }

    /// <summary>
    /// Asserts that no message arrives within the given window, throwing if one does.
    /// </summary>
    /// <param name="timeToWaitInMilliseconds">How long to watch for an unexpected message.</param>
    /// <exception cref="InvalidOperationException">A message was received.</exception>
    public void ExpectNoMessage(int timeToWaitInMilliseconds = 5000)
    {
        if (TryTake(timeToWaitInMilliseconds, out var result))
            throw new InvalidOperationException(
                $"Expected no message to be received, but got one of type {(result == null ? "null" : result.GetType().Name)}");
    }

    /// <summary>
    /// Waits for and returns the next message, asserting it is of type <typeparamref name="T"/> (and optionally
    /// satisfies <paramref name="predicate"/>).
    /// </summary>
    /// <typeparam name="T">The expected message type.</typeparam>
    /// <param name="timeToWaitInMilliseconds">Maximum time to wait for a message.</param>
    /// <param name="predicate">An optional predicate the message must satisfy.</param>
    /// <returns>The received message.</returns>
    /// <exception cref="TimeoutException">No message arrived within the window.</exception>
    /// <exception cref="InvalidOperationException">The message was of the wrong type or failed the predicate.</exception>
    public T Expect<T>(int timeToWaitInMilliseconds = 10000, Func<T, bool>? predicate = null)
    {
        if (!TryTake(timeToWaitInMilliseconds, out var result))
            throw new TimeoutException("No message received within the expected time.");

        if (result is not T value)
            throw new InvalidOperationException($"Expect message of type {typeof(T).Name} but got {result?.GetType().Name ?? "null"}");
        if (predicate != null && !predicate(value))
            throw new InvalidOperationException($"Expect message of type {typeof(T).Name} and got one, but the predicate failed.");
        return value;
    }

    // The arrival of a message ends the wait at once. The wait is also cut in steps, for a derived class that puts a message in
    // the queue itself and does not pulse the lock.
    private bool TryTake(int timeToWaitInMilliseconds, out object? message)
    {
        const int step = 10;
        var started = Environment.TickCount64;
        lock (Locker)
        {
            while (!Messages.TryDequeue(out message))
            {
                var left = timeToWaitInMilliseconds - (Environment.TickCount64 - started);
                if (left <= 0) return false;
                Monitor.Wait(Locker, (int)Math.Min(left, step));
            }
            return true;
        }
    }
}
