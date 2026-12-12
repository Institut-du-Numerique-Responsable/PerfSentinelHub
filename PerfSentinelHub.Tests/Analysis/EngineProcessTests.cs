using PerfSentinelHub.Analysis;

namespace PerfSentinelHub.Tests.Analysis;

public sealed class EngineProcessTests
{
    [Fact]
    public async Task Reading_a_huge_stderr_keeps_only_its_tail_in_memory()
    {
        // 64 million chars, 128 MB as a string. Read whole and cut afterwards, as before the fix,
        // the read alone allocates that much. The reader completes every read synchronously, so the
        // whole read runs on this thread and the thread's allocation counter sees all of it.
        var reader = new EndlessLog(64_000_000);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var read = EngineProcess.ReadTailAsync(reader, TestContext.Current.CancellationToken);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(read.IsCompletedSuccessfully);
        Assert.InRange(allocated, 0, 1024 * 1024);
        var tail = await read;
        Assert.InRange(tail.Length, 1, 4096);
        Assert.EndsWith("line\n", tail, StringComparison.Ordinal);
    }

    // "line\n" repeated up to a fixed length, served without allocating.
    private sealed class EndlessLog(long length) : TextReader
    {
        private long _served;

        public override ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken cancellationToken = default)
        {
            var count = (int)Math.Min(buffer.Length, length - _served);
            var span = buffer.Span;
            for (var i = 0; i < count; i++)
                span[i] = "line\n"[(int)((_served + i) % 5)];
            _served += count;
            return ValueTask.FromResult(count);
        }
    }
}
