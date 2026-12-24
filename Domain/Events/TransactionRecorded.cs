using Domain.Enum;
using MediatR;

namespace Domain.Events;

public record TransactionRecorded(
    Guid WalletId,
    decimal Amount, 
    string Description,
    TransactionType TransactionType,
    string TransactionCode,
    decimal AvailableBalance
    ) : INotification;