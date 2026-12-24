using Domain.Extensions;

namespace Domain.ValueObject;

public class Voucher : AuditEntity
{
    public string Code { get; set; }
    public decimal MaxDiscountAmount { get; set; }
    public double Percent { get; set; }
    public DateTime ExpiryDate { get; set; }

    public int Quantity { get; set; }
    public string Description { get; set; }

    public int AvailableVoucher { get; private set; }


    public Voucher()
    {
    }

    public Voucher(decimal maxDiscountAmount,
        double percent, DateTime expiryDate,
        int quantity, string description)
    {
        Code = StringExtensions.GenerateCode();
        MaxDiscountAmount = maxDiscountAmount;
        Percent = percent;
        ExpiryDate = expiryDate > DateTime.UtcNow ? expiryDate : throw new BadRequestException("Expiry date must be in the future.");
        Quantity = quantity;
        Description = description;
        AvailableVoucher = Quantity;
    }

    public bool IsValid()
    {
        // Check if the voucher is expired
        return !IsDeleted && DateTime.Now <= ExpiryDate && AvailableVoucher > 0;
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