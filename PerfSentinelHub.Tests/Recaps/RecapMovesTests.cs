using PerfSentinelHub.Recaps;

namespace PerfSentinelHub.Tests.Recaps;

public sealed class RecapMovesTests
{
    private static RecapPriority Priority(int rank, string trend)
    {
        return new RecapPriority(
            rank, "n_plus_one_sql", "warning", "svc", "plain", null, null, null, false, true, trend, null, null,
            null, null, null, null, null, null, null, null, null);
    }

    private static RecapMove MoveRow()
    {
        return new RecapMove("n_plus_one_sql", "svc", "plain", "up", null, null, null, null, null);
    }

    private static RecapMovements Moves(
        IReadOnlyList<RecapMove>? up = null,
        IReadOnlyList<RecapMove>? doneStillDetected = null)
    {
        return new RecapMovements([], [], 0, up ?? [], [], [], doneStillDetected ?? []);
    }

    [Fact]
    public void NothingMoved_ignores_a_move_below_rank_ten()
    {
        var ranked = Enumerable.Range(1, 10).Select(rank => Priority(rank, "flat"))
            .Append(Priority(11, "up")).ToList();

        Assert.True(RecapMoves.NothingMoved(Moves([MoveRow()]), ranked));
        Assert.False(RecapMoves.NothingMoved(Moves(), [Priority(1, "down")]));
    }

    [Fact]
    public void NothingMoved_is_false_with_one_contradicted_action()
    {
        Assert.False(RecapMoves.NothingMoved(Moves(doneStillDetected: [MoveRow()]), [Priority(1, "flat")]));
    }
}
