using System.ComponentModel.DataAnnotations;
using Application.Contracts.Persistence;
using Domain.Common;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using VoucherEntity = Domain.ValueObject.Voucher;

namespace Application.Features.Voucher.Commands;
public class FutureDateAttribute : ValidationAttribute
{
    protected override ValidationResult? IsValid(object? value, ValidationContext validationContext)
    {
        var now = validationContext.GetRequiredService<TimeProvider>().GetUtcNow().ToVietnamTime();
        return value is DateTime date && date > now
            ? ValidationResult.Success
            : new ValidationResult(FormatErrorMessage(validationContext.DisplayName), [validationContext.MemberName!]);
    }
}
public record CreateVoucherCommand : IRequest<Guid>
{
    
    [Range(0.01, double.MaxValue, ErrorMessage = "Max discount amount must be between 0.01 and 1000.")]
    public decimal MaxDiscountAmount { get; set; }

    [Range(0.0001, 1.0, ErrorMessage = "Discount percent must be between 1% and 100% (0.01 to 1.0).")]
    public double Percent { get; set; }

    [Required(ErrorMessage = "Expiry date is required.")]
    [DataType(DataType.Date)]
    [FutureDate(ErrorMessage = "Expiry date must be in the future.")]
    public required DateTime ExpiryDate { get; set; }

    [Range(1, int.MaxValue, ErrorMessage = "Quantity must be greater than 0.")]
    public int Quantity { get; set; }
    
    [MaxLength(500, ErrorMessage = "Description must be less than 500 characters.")]
    public string? Description { get; set; }
}

public class CreateVoucherCommandHandler(IDtpDbContext context, TimeProvider clock) : IRequestHandler<CreateVoucherCommand, Guid>
{
    public async Task<Guid> Handle(CreateVoucherCommand request, CancellationToken cancellationToken)
    {
        var voucher = new VoucherEntity(
            request.MaxDiscountAmount,
            request.Percent, 
            request.ExpiryDate, 
            request.Quantity,
            request.Description,
            clock.GetUtcNow());
        
        context.Voucher.Add(voucher);
        await context.SaveChangesAsync(cancellationToken);
        return voucher.Id;
    }
}