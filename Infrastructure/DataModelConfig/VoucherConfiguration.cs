using Domain.ValueObject;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.DataModelConfig;

public class VoucherConfiguration : IEntityTypeConfiguration<Voucher>
{
    public void Configure(EntityTypeBuilder<Voucher> builder)
    {
        builder.Ignore(e => e.AvailableVoucher).HasKey(x => x.Id);

        builder.HasData(new Voucher
            {
                Id = new Guid("16cb777b-9e88-4416-946e-c49ef6753047"),
                Code = "8OMPKJGX2P",
                MaxDiscountAmount = 100000,
                Percent = 0.1,
                ExpiryDate = new DateTime(2025, 12, 31, 23, 59, 59),
                Quantity = 100,
                Description = "Giảm 10% tối đa 100K",
                IsDeleted = false,
                CreatedAt = new DateTime(2025, 5, 8, 21, 27, 52, 407, DateTimeKind.Local).AddTicks(4398),
                CreatedBy = "System"
            },
            new Voucher
            {
                Id = new Guid("e3cbd5b5-22e8-4e83-a79d-88b91b18d9e2"),
                Code = "8OMPKJGX2F",
                MaxDiscountAmount = 150000,
                Percent = 0.2,
                ExpiryDate = new DateTime(2025, 12, 31, 23, 59, 59),
                Quantity = 50,
                Description = "Giảm 20% tối đa 150K",
                IsDeleted = false,
                CreatedAt = new DateTime(2025, 5, 8, 21, 27, 52, 407, DateTimeKind.Local).AddTicks(4416),
                CreatedBy = "System"
            },
            new Voucher
            {
                Id = new Guid("553a8605-e1b9-4f0d-857f-942e08e279f3"),
                Code = "8OMPKJGXE3",
                MaxDiscountAmount = 200000,
                Percent = 0.5,
                ExpiryDate = new DateTime(2025, 6, 30, 23, 59, 59),
                Quantity = 20,
                Description = "Giảm 50% tối đa 200K",
                IsDeleted = false,
                CreatedAt = new DateTime(2025, 5, 8, 21, 27, 52, 407, DateTimeKind.Local).AddTicks(4424),
                CreatedBy = "System"
            });
    }
}