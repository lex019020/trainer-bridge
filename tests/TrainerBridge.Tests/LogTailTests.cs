using System.Text;
using TrainerBridge.Core;

namespace TrainerBridge.Tests;

public class LogTailTests
{
    /// <summary>A file cut short after its length was read: it still claims the old length, but nothing is left to read.</summary>
    sealed class CutShort(byte[] left, long claimed) : MemoryStream(left)
    {
        public override long Length => claimed;
    }

    [Fact]
    public void AFileCutShortBetweenItsLengthAndTheReadIsLeftForTheNextLook()
    {
        Stream next = new MemoryStream(Encoding.UTF8.GetBytes("one\ntwo\n"));
        var tail = new LogTail(() => next);
        Assert.True(tail.Read());
        Assert.Equal(["one", "two"], tail.Lines);

        // truncated to nothing while the bridge looked: no exception, no lines
        next = new CutShort([], claimed: 100);
        Assert.False(tail.Read());
        // the same on the very first look
        Assert.False(new LogTail(() => new CutShort([], claimed: 50)).Read());

        // the program writes its new file: read from the start
        next = new MemoryStream(Encoding.UTF8.GetBytes("three\n"));
        Assert.True(tail.Read());
        Assert.Equal(["three"], tail.Lines);
    }
}
