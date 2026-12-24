using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.DataModelConfig;

public class SettlementConfiguration : IEntityTypeConfiguration<Settlement>
{
    public void Configure(EntityTypeBuilder<Settlement> builder)
    {
        builder.HasIndex(x => x.BookingId).IsUnique();
        builder.HasOne(x => x.Booking).WithOne().HasForeignKey<Settlement>(x => x.BookingId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
