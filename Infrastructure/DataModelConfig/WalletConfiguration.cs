using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.DataModelConfig;

public class WalletConfiguration : IEntityTypeConfiguration<Wallet>
{
    public void Configure(EntityTypeBuilder<Wallet> builder)
    {
        builder.HasData(
            new Wallet(LegacySeedAccounts.AdminId, 1000) { Id = new Guid("14358248-735f-4505-b913-cf3aad11c468") },
            new Wallet(LegacySeedAccounts.OperatorId, 500) { Id = new Guid("b5fd5b31-ff02-4258-bcd8-a953fa6d8670") }
        );
    }
}