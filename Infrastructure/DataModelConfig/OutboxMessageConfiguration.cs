using Infrastructure.Repositories.MessageBroker;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.DataModelConfig;

public class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> builder)
    {
        builder.Property(x => x.Type).HasMaxLength(OutboxMessage.MaxTypeLength);
        builder.HasIndex(x => new { x.SentAt, x.NextAttemptAt });
    }
}
