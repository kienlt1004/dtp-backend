using Domain.Common;
using Domain.Entities;
using Domain.ValueObject;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Infrastructure.Contexts;

/// <summary>Tells the model which times are in UTC, see <see cref="VietnamTime"/>.</summary>
public static class TimeModelExtensions
{
    private static readonly HashSet<(Type, string)> VietnamTimes =
    [
        (typeof(TourSchedule), nameof(TourSchedule.OpenDate)),
        (typeof(TourSchedule), nameof(TourSchedule.CloseDate)),
        (typeof(Voucher), nameof(Voucher.ExpiryDate))
    ];

    /// <summary>MySQL does not store the kind. Without it, a time that was read could be taken for a local one.</summary>
    public static void ReadTechnicalTimesAsUtc(this ModelBuilder modelBuilder)
    {
        var converter = new ValueConverter<DateTime, DateTime>(x => x, x => DateTime.SpecifyKind(x, DateTimeKind.Utc));
        var properties = modelBuilder.Model.GetEntityTypes()
            .SelectMany(type => type.GetProperties()
                .Where(x => (x.ClrType == typeof(DateTime) || x.ClrType == typeof(DateTime?))
                            && !VietnamTimes.Contains((type.ClrType, x.Name))));

        foreach (var property in properties) property.SetValueConverter(converter);
    }

    public static void TranslateVietnamTime(this ModelBuilder modelBuilder)
    {
        var fromUtc = typeof(VietnamTime).GetMethod(nameof(VietnamTime.FromUtc))!;
        modelBuilder.HasDbFunction(fromUtc).HasTranslation(arguments => new SqlFunctionExpression(
            "ADDTIME",
            [arguments[0], new SqlFragmentExpression($"'{VietnamTime.Offset:hh\\:mm\\:ss}'")],
            nullable: true,
            argumentsPropagateNullability: [true, false],
            typeof(DateTime),
            typeMapping: null));
    }
}
