using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.DataModelConfig;

public class CompanyConfiguration : IEntityTypeConfiguration<Company>
{
    public void Configure(EntityTypeBuilder<Company> builder)
    {
        builder.HasQueryFilter(c => !c.IsDeleted);
        builder.Property(c => c.RejectionReason).HasMaxLength(Company.MaxRejectionReasonLength);
        builder.Property(c => c.ReviewedBy).HasMaxLength(255);
        builder.Property(c => c.ResubmissionTokenHash).HasMaxLength(64);
        builder.HasIndex(c => c.ResubmissionTokenHash).IsUnique();
        var now = new DateTime(2025, 5, 8, 21, 27, 52, 299, DateTimeKind.Local).AddTicks(7404);
        builder.HasData(new Company("Công ty Du lịch XYZ", "xyz@example.com", "0988999111", "123456789", "Hà Nội", 12)
            {
                Id = new Guid("db155d3b-db8f-4c20-bdc9-afaccf4df307"),
                CreatedAt = now,
                CreatedBy = "System",
                LastModified = now,
                LastModifiedBy = "System",
                IsDeleted = false
            },
            new Company("Du lịch Sài Gòn Travel", "sgtravel@example.com", "0909222333", "987654321", "TP. Hồ Chí Minh",
                15)
            {
                Id = new Guid("05c05958-13b0-4f94-be71-cf5ae1c56540"),
                CreatedAt = now,
                CreatedBy = "System",
                LastModified = now,
                LastModifiedBy = "System",
                IsDeleted = false
            },
            new Company("Khám phá Việt Nam", "info@khamphavn.vn", "0912345678", "1122334455", "Đà Nẵng", 10)
            {
                Id = new Guid("5a476a66-36c4-4c5d-af85-2177d1638e49"),
                CreatedAt = now,
                CreatedBy = "System",
                LastModified = now,
                LastModifiedBy = "System",
                IsDeleted = false
            });
    }
}