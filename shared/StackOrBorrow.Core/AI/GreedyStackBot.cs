using StackOrBorrow.Core.Actions;
using StackOrBorrow.Core.Engine;
using StackOrBorrow.Core.Models;

namespace StackOrBorrow.Core.AI;

public interface IBotPlayer
{
    GameAction? ChooseNextAction(TableState state, string botPlayerId);
}

/// <summary>
/// Baseline practice AI that prefers borrowing, then stacking, then extending, then discarding.
/// </summary>
public sealed class GreedyStackBot(IStackOrBorrowEngine engine) : IBotPlayer
{
    public GameAction? ChooseNextAction(TableState state, string botPlayerId)
    {
        var legal = engine.GetLegalActions(state, botPlayerId);
        if (legal.Count == 0)
        {
            return null;
        }

        return legal.OfType<BorrowCardAction>().FirstOrDefault()
            ?? (GameAction?)legal.OfType<CreateStackAction>().FirstOrDefault()
            ?? (GameAction?)legal.OfType<AddToStackAction>().FirstOrDefault()
            ?? (GameAction?)legal.OfType<DrawCardAction>().FirstOrDefault()
            ?? legal.OfType<DiscardCardAction>().FirstOrDefault();
    }
}
