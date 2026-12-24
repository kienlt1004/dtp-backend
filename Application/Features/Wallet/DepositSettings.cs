namespace Application.Features.Wallet;

public class DepositSettings
{
    public const string SectionKey = "Environment:Deposit";

    /// <summary>In dong, for one deposit. PayOS takes no amount above <see cref="int.MaxValue"/>.</summary>
    public int MinAmount { get; set; } = 10_000;

    public int MaxAmount { get; set; } = 50_000_000;

    /// <summary>How many deposits of one user can wait for money at the same time.</summary>
    public int MaxPending { get; set; } = 5;

    public int ExpirationMinutes { get; set; } = 60;

    /// <summary>Where PayOS sends users whose client named no address.</summary>
    public string? ReturnUrl { get; set; }

    public string? CancelUrl { get; set; }

    public bool IsValid() => MinAmount > 0 && MaxAmount >= MinAmount && MaxPending > 0 && ExpirationMinutes > 0;
}
