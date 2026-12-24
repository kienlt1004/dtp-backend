using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.DataModelConfig;

public class TourBookingConfiguration : IEntityTypeConfiguration<TourBooking>
{
    public void Configure(EntityTypeBuilder<TourBooking> builder)
    {
        builder.HasOne(b => b.TourSchedule) 
            .WithMany(s => s.TourBookings) 
            .HasForeignKey(b => b.TourScheduleId);

        // PayOS identifies the order by it
        builder.HasIndex(b => b.RefCode).IsUnique();
        builder.HasOne<OrderCode>("_allocatedCode").WithOne().HasForeignKey<TourBooking>(b => b.RefCode)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Property(b => b.CancellationJobId).HasMaxLength(100);

        // Every use of a voucher counts the bookings that have its code
        builder.Property(b => b.VoucherCode).HasMaxLength(50);
        builder.HasIndex(b => new { b.VoucherCode, b.Status });
    }
}