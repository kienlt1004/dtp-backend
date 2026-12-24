namespace Domain.Common;

public static class Money
{
    /// <summary>The dong has no smaller unit, so every amount that is moved is a whole number.</summary>
    public static decimal RoundToDong(decimal amount) => decimal.Round(amount, 0, MidpointRounding.AwayFromZero);
}
