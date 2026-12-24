using Application.Contracts;
using Application.Contracts.Persistence;
using Domain.DataModel;
using Domain.Entities;
using Domain.ValueObject;
using Infrastructure.Common.Extensions;
using Infrastructure.Repositories.MessageBroker;
using MediatR;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Contexts;

public class DtpDbContext(DbContextOptions<DtpDbContext> options, IMediator mediator, IUserContextService userContext, AuditableEntityInterceptor auditInterceptor)
    : IdentityDbContext<User>(options), IDtpDbContext, IDataProtectionKeyContext
{
    public virtual DbSet<Company> Companies { get; set; }

    public virtual DbSet<Destination> Destinations { get; set; }

    public virtual DbSet<Feedback> Feedbacks { get; set; }

    public virtual DbSet<Payment> Payments { get; set; }

    public virtual DbSet<Rating> Ratings { get; set; }

    public virtual DbSet<Tour> Tours { get; set; }

    public virtual DbSet<TourBooking> TourBookings { get; set; }

    public virtual DbSet<TourDestination> TourDestinations { get; set; }

    public virtual DbSet<TourSchedule> TourSchedules { get; set; }

    public virtual DbSet<Transaction> Transactions { get; set; }

    public virtual DbSet<Wallet> Wallets { get; set; }

    public virtual DbSet<Basket> Baskets { get; set; }

    public virtual DbSet<TourBasketItem> TourBasketItems { get; set; }

    public virtual DbSet<Ticket> Tickets { get; set; }

    public virtual DbSet<TicketType> TicketTypes { get; set; }
    public virtual DbSet<TourScheduleTicket> TourScheduleTicket { get; set; }
    public virtual DbSet<ImageUrl> ImageUrls { get; set; }
    public virtual DbSet<Category> Categories { get; set; }
    public virtual DbSet<DestinationActivity> DestinationActivities { get; set; }
    public virtual DbSet<Voucher> Voucher { get; set; }
    public virtual DbSet<ExternalTransaction> ExternalTransaction { get; set; }
    public virtual DbSet<SystemSetting> SystemSetting { get; set; }
    public virtual DbSet<Settlement> Settlements { get; set; }
    public virtual DbSet<PaymentReceipt> PaymentReceipts { get; set; }
    public virtual DbSet<DepositRequest> DepositRequests { get; set; }
    public virtual DbSet<OrderCode> OrderCodes { get; set; }
    public virtual DbSet<OutboxMessage> OutboxMessages { get; set; }
    public virtual DbSet<DataProtectionKey> DataProtectionKeys { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(DtpDbContext).Assembly);
        modelBuilder.ReadTechnicalTimesAsUtc();
        modelBuilder.TranslateVietnamTime();
    }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        optionsBuilder.AddInterceptors(auditInterceptor);
        base.OnConfiguring(optionsBuilder);
    }
    
    /// <summary>
    /// Handlers of domain events run before the save, so the messages they publish are part of the same transaction. What
    /// must not happen before the commit, such as a push notification, belongs in <see cref="UnitOfWork.AfterCommit"/>.
    /// </summary>
    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        foreach (var domainEvent in this.TakeDomainEvents())
            await mediator.Publish(domainEvent, cancellationToken);

        return await base.SaveChangesAsync(cancellationToken);
    }
}