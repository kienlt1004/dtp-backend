using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.DataModelConfig;

public class OrderCodeConfiguration : IEntityTypeConfiguration<OrderCode>
{
    public void Configure(EntityTypeBuilder<OrderCode> builder)
    {
        builder.HasKey(x => x.Code);
        builder.Property(x => x.Code).ValueGeneratedNever();
    }
}

public class DepositRequestConfiguration : IEntityTypeConfiguration<DepositRequest>
{
    public void Configure(EntityTypeBuilder<DepositRequest> builder)
    {
        builder.HasIndex(x => x.OrderCode).IsUnique();
        builder.HasOne<OrderCode>("_allocatedCode").WithOne().HasForeignKey<DepositRequest>(x => x.OrderCode)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => new { x.UserId, x.CreatedAt });
        builder.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
    }
}
