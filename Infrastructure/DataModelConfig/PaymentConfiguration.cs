using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.DataModelConfig;

public class PaymentConfiguration : IEntityTypeConfiguration<Payment>
{
    public void Configure(EntityTypeBuilder<Payment> builder)
    {
        // Not the default name, so that a migration can create it before it drops the index it replaces:
        // MySQL refuses to leave the foreign key without one
        builder.HasIndex(x => x.BookingId).IsUnique().HasDatabaseName("UX_Payments_BookingId");

        builder.Property(x => x.RefExternalTransactionCode).HasMaxLength(PaymentReceiptConfiguration.ReferenceLength);
        builder.HasIndex(x => x.RefExternalTransactionCode).IsUnique();
        builder.Property(x => x.RefundTransactionCode).HasMaxLength(50);
    }
}

public class PaymentReceiptConfiguration : IEntityTypeConfiguration<PaymentReceipt>
{
    public const int ReferenceLength = 200;

    public void Configure(EntityTypeBuilder<PaymentReceipt> builder)
    {
        builder.Property(x => x.Reference).HasMaxLength(ReferenceLength);
        builder.HasIndex(x => new { x.OrderCode, x.Reference }).IsUnique();
        builder.HasOne<TourBooking>().WithMany().HasForeignKey(x => x.BookingId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<DepositRequest>().WithMany().HasForeignKey(x => x.DepositRequestId).OnDelete(DeleteBehavior.Restrict);
    }
}
