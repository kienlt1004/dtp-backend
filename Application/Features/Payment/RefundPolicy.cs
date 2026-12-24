using Application.Contracts.Caching;
using Domain.Common;
using Domain.DataModel;
using Domain.Entities;

namespace Application.Features.Payment;

/// <summary>What a customer gets back for cancelling a paid order. Admins change the values in the system settings.</summary>
/// <param name="FreeCancellationDays">Days after booking in which the whole price is refunded.</param>
/// <param name="NonRefundableDays">Days before the start of the tour in which nothing is refunded. This comes first.</param>
/// <param name="FeePercent">What the customer loses in every other case.</param>
public record RefundPolicy(int FreeCancellationDays, int NonRefundableDays, int FeePercent)
{
    public static async Task<RefundPolicy> LoadAsync(ISystemSettingService settings) => new(
        (int)await settings.GetValueAsync(SettingKey.FreeCancellationPeriod),
        (int)await settings.GetValueAsync(SettingKey.NonRefundablePeriod),
        (int)await settings.GetValueAsync(SettingKey.CancelFee));

    /// <summary>Needs the schedule of the booking.</summary>
    public decimal GetRefund(TourBooking booking, decimal paidAmount, DateTimeOffset now)
    {
        if (!booking.TourSchedule.IsBeforeStartDate(NonRefundableDays, now)) return 0;
        if (booking.IsFreeCancellationPeriod(FreeCancellationDays, now)) return paidAmount;

        return Money.RoundToDong(paidAmount * (100 - FeePercent) / 100m);
    }
}
