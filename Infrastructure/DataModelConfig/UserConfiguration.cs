using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.DataModelConfig;

public class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.HasData(
            new User
            {
                Id = LegacySeedAccounts.AdminId,
                Email = "dtpAdmin@gmail.com",
                NormalizedEmail = "DTPADMIN@GMAIL.COM",
                UserName = "dtpAdmin",
                NormalizedUserName = "DTPADMIN",
                PasswordHash = LegacySeedAccounts.AdminPasswordHash,
                SecurityStamp = "c313a20b-d692-412b-a76e-42cab9428ca0",
                ConcurrencyStamp = "1fa01e39-6dbf-4eba-88aa-0a176b2fbda4",
                EmailConfirmed = true,
                Name = "Admin User",
                Address = "123 Admin St",
                PhoneNumber = "1234567890",
                CreatedAt = new DateTime(2025, 5, 8, 21, 27, 52, 348, DateTimeKind.Local).AddTicks(5835),
                IsActive = true
            },
            new User
            {
                Id = LegacySeedAccounts.OperatorId,
                Email = "operator@gmail.com",
                NormalizedEmail = "OPERATOR@GMAIL.COM",
                UserName = "operator",
                NormalizedUserName = "OPERATOR",
                PasswordHash = LegacySeedAccounts.OperatorPasswordHash,
                SecurityStamp = "41b69344-1c17-4a77-bcfc-b70dd76d8cc8",
                ConcurrencyStamp = "a0015870-a6d5-4997-bdf4-2ff3001f93b1",
                EmailConfirmed = true,
                Name = "Operator User",
                Address = "456 Operator Rd",
                PhoneNumber = "0987654321",
                CreatedAt = new DateTime(2025, 5, 8, 21, 27, 52, 406, DateTimeKind.Local).AddTicks(6511),
                IsActive = true
            }
        );
    }
}