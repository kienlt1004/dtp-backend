using Domain.Extensions;

namespace Domain.ValueObject;

public class Voucher : AuditEntity
{
    public string Code { get; set; }
    public decimal MaxDiscountAmount { get; set; }
    public double Percent { get; set; }
    /// <summary>In the time of Vietnam.</summary>
    public DateTime ExpiryDate { get; set; }

    public int Quantity { get; set; }
    public string Description { get; set; }

    public int AvailableVoucher { get; private set; }


    public Voucher()
    {
    }

    public Voucher(decimal maxDiscountAmount,
        double percent, DateTime expiryDate,
        int quantity, string description, DateTimeOffset now)
    {
        Code = StringExtensions.GenerateCode();
        MaxDiscountAmount = maxDiscountAmount;
        Percent = percent;
        ExpiryDate = expiryDate > now.ToVietnamTime() ? expiryDate : throw new BadRequestException("Expiry date must be in the future.");
        Quantity = quantity;
        Description = description;
        AvailableVoucher = Quantity;
    }

    public bool IsValid(DateTimeOffset now)
    {
        // Check if the voucher is expired
        return !IsDeleted && now.ToVietnamTime() <= ExpiryDate && AvailableVoucher > 0;
    }

    /// <summary>In whole dong, and never more than the order costs.</summary>
    public decimal ApplyVoucherDiscount(decimal orderTotal)
    {
        var discountAmount = Percent > 0 ? orderTotal * (decimal)Percent : MaxDiscountAmount;

        return Math.Min(Money.RoundToDong(Math.Min(discountAmount, MaxDiscountAmount)), orderTotal);
    }

    public void CalAvailableVoucher(int used)
    {
        AvailableVoucher = Quantity - used;
    }
}