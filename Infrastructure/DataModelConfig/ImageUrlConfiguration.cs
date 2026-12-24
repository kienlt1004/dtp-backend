using Domain.DataModel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.DataModelConfig;

public class ImageUrlConfiguration : IEntityTypeConfiguration<ImageUrl>
{
    public void Configure(EntityTypeBuilder<ImageUrl> builder)
    {
        // Not a foreign key, because it can be a tour, a destination of a tour or a rating
        builder.HasIndex(x => x.RefId);
    }
}
