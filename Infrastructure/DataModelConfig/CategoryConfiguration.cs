using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.DataModelConfig;

public class CategoryConfiguration : IEntityTypeConfiguration<Category>
{
    public void Configure(EntityTypeBuilder<Category> builder)
    {
        var currentTime = new DateTime(2025, 5, 8, 21, 27, 52, 299, DateTimeKind.Local).AddTicks(6401);
        builder.HasData(
            new Category
            {
                Id = new Guid("07da38e8-23f6-47bd-8068-0d5d979c9410"),
                Name = "Tour 1 ngày",
                IsDeleted = false,
                CreatedAt = currentTime,
                CreatedBy = "admin",
                LastModified = currentTime,
                LastModifiedBy = "admin"
            },
            new Category
            {
                Id = new Guid("f9ac5bc5-7b0d-4252-b7c6-40b8da0d9ca4"),
                Name = "Tour 3 ngày",
                IsDeleted = false,
                CreatedAt = currentTime,
                CreatedBy = "admin",
                LastModified = currentTime,
                LastModifiedBy = "admin"
            },
            new Category
            {
                Id = new Guid("bb6f624a-1c1e-4bc7-9ab1-b840c9adbf70"),
                Name = "Tour 7 ngày",
                IsDeleted = false,
                CreatedAt = currentTime,
                CreatedBy = "admin",
                LastModified = currentTime,
                LastModifiedBy = "admin"
            },
            new Category
            {
                Id = new Guid("a43bdf43-8b5c-4e5a-a5f2-b4ca8ae9367e"),
                Name = "Tour trong ngày",
                IsDeleted = false,
                CreatedAt = currentTime,
                CreatedBy = "admin",
                LastModified = currentTime,
                LastModifiedBy = "admin"
            },
            new Category
            {
                Id = new Guid("dbb44662-9e09-41fe-8e67-eefade9004d4"),
                Name = "Tour nửa ngày",
                IsDeleted = false,
                CreatedAt = currentTime,
                CreatedBy = "admin",
                LastModified = currentTime,
                LastModifiedBy = "admin"
            }
        );
    }
}