using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.DataModelConfig;

public class DestinationConfiguration : IEntityTypeConfiguration<Destination>
{
    public void Configure(EntityTypeBuilder<Destination> builder)
    {
        var currentTime = new DateTime(2025, 5, 8, 21, 27, 52, 299, DateTimeKind.Local).AddTicks(8138);
        builder.HasData(
            new Destination
            {
                Id = new Guid("ae2652fe-39eb-4b7f-818d-4f7a4ecdfe2e"),
                Name = "Kỳ Co",
                Latitude = "13.3456",
                Longitude = "109.1456",
                IsDeleted = false,
                CreatedAt = currentTime,
                CreatedBy = "admin",
                LastModified = currentTime,
                LastModifiedBy = "admin"
            },
            new Destination
            {
                Id = new Guid("652760bc-6567-4175-9260-961654cfff88"),
                Name = "Eo Gió",
                Latitude = "13.3457",
                Longitude = "109.1457",
                IsDeleted = false,
                CreatedAt = currentTime,
                CreatedBy = "admin",
                LastModified = currentTime,
                LastModifiedBy = "admin"
            },
            new Destination
            {
                Id = new Guid("5518f659-a253-4a78-afc0-becdf72f227a"),
                Name = "Tháp Đôi",
                Latitude = "13.3490",
                Longitude = "109.1888",
                IsDeleted = false,
                CreatedAt = currentTime,
                CreatedBy = "admin",
                LastModified = currentTime,
                LastModifiedBy = "admin"
            },
            new Destination
            {
                Id = new Guid("3f71194b-0653-433f-b571-211ff8d1c3eb"),
                Name = "Bãi Xép",
                Latitude = "13.3580",
                Longitude = "109.2065",
                IsDeleted = false,
                CreatedAt = currentTime,
                CreatedBy = "admin",
                LastModified = currentTime,
                LastModifiedBy = "admin"
            },
            new Destination
            {
                Id = new Guid("77d58d4c-e75d-4fac-8711-532761586db1"),
                Name = "Cù Lao Xanh",
                Latitude = "13.4644",
                Longitude = "109.1999",
                IsDeleted = false,
                CreatedAt = currentTime,
                CreatedBy = "admin",
                LastModified = currentTime,
                LastModifiedBy = "admin"
            }
        );
    }
}