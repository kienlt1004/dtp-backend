using Application.Contracts.Persistence;
using Application.Extensions;
using Application.Features.Company.Queries;
using Application.Features.Payment;
using Domain.Common;
using Domain.Constants;
using Domain.Entities;
using Domain.Enum;
using Domain.Extensions;
using Infrastructure.Contexts;
using Infrastructure.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Repositories.Persistence;

public class CompanyRepository(DtpDbContext dbContext, UserManager<User> userManager,
    BookingCancellation cancellation, IUnitOfWork unitOfWork) : ICompanyRepository
{
    public async Task<GrantedCompany> GrantCompanyAsync(Company company)
    {
        var (user, initialPassword) = await CreateUserForCompanyAsync(company);
        await dbContext.SaveChangesAsync();
        return new GrantedCompany(company, user, initialPassword);
    }

    public async Task<Company?> LockCompanyAsync(Guid id, CancellationToken cancellationToken)
    {
        await unitOfWork.LockCompanyAsync(id, cancellationToken);
        return await GetCompanyAsync(id, false);
    }

    public Task<Guid?> FindByResubmissionTokenAsync(string tokenHash) =>
        dbContext.Companies
            .Where(c => c.ResubmissionTokenHash == tokenHash)
            .Select(c => (Guid?)c.Id)
            .FirstOrDefaultAsync();

    private async Task<(User User, string InitialPassword)> CreateUserForCompanyAsync(Company company)
    {
        var userName = company.Email.RemoveSubstring(ApplicationConst.GmailDomain).Trim();

        if (string.IsNullOrWhiteSpace(userName))
            throw new BusinessException("Derived username from company email is invalid.");

        var user = new User(
            userName: userName,
            email: company.Email,
            name: company.Name,
            address: company.Address,
            phoneNumber: company.Phone
        );

        var initialPassword = InitialPassword.Generate();

        var creationResult = await userManager.CreateAsync(user, initialPassword);
        if (!creationResult.Succeeded)
        {
            var errorDetails = string.Join("; ", creationResult.Errors.Select(e => e.Description));
            throw new BusinessException($"Failed to create user account: {errorDetails}");
        }

        await userManager.AddToRoleAsync(user, ApplicationRole.OPERATOR);
        user.AssignCompany(company.Id);
        return (user, initialPassword);
    }

    public Task<List<CompanyDto>> GetCompaniesAsync() =>
        dbContext.Companies
            .OrderBy(c => c.Name)
            .Select(c => new CompanyDto(c.Id, c.Name, c.Phone, c.Email, c.TaxCode, c.Address,
                c.Status == CompanyStatus.Approved, c.Staffs.Count, c.Tours.Count, c.CommissionRate, c.IsDeleted,
                c.Status, c.RejectionReason,
                c.ReviewedAt == null ? null : VietnamTime.FromUtc(c.ReviewedAt.Value), c.ReviewedBy))
            .ToListAsync();

    public async Task<Company?> GetCompanyAsync(Guid id, bool noTracking) =>
        await dbContext.Companies
            .Where(c => c.Id == id)
            .Include(c => c.Staffs)
            .Include(c => c.Tours)
            .ApplyNoTracking(noTracking)
            .FirstOrDefaultAsync();

    public async Task<bool> UpsertCompanyAsync(Company company)
    {
        if (company.Id == Guid.Empty)
        {
            return await CreateCompanyAsync(company);
        }

        return await UpdateCompanyAsync(company);
    }

    public async Task<bool> IsNameFreeAsync(string name, Guid? exceptCompanyId = null) =>
        !await dbContext.Companies.AnyAsync(c => c.Name == name && c.Id != exceptCompanyId);

    public async Task<bool> IsEmailFreeAsync(string email, Guid? exceptCompanyId = null) =>
        !await dbContext.Companies.AnyAsync(c => c.Email == email && c.Id != exceptCompanyId);

    public async Task<string> GetNameByIdAsync(Guid id) =>
        await dbContext.Companies
            .Where(c => c.Id == id)
            .Select(c => c.Name).FirstOrDefaultAsync() ?? string.Empty;

    private async Task<bool> CreateCompanyAsync(Company company)
    {
        await dbContext.Companies.AddAsync(company);
        return await SaveChangesAsync();
    }

    private async Task<bool> UpdateCompanyAsync(Company company)
    {
        var existingCompany = await GetCompanyAsync(company.Id, false)
                              ?? throw new NotFoundException("Company not found.");

        if (company.IsDeleted)
        {
            var tours = await dbContext.Tours.Where(t => t.CompanyId == company.Id).ToListAsync();
            foreach (var tour in tours)
            {
                tour.IsDeleted = true;
            }

            var tourId = tours.Select(t => t.Id).ToList();

            var tourSchedules = await dbContext.TourSchedules.Where(t => tourId.Contains(t.TourId)).ToListAsync();

            // First, because every request locks the tickets of a schedule before anything else
            await cancellation.CancelSchedulesAsync(tourSchedules.Select(t => t.Id).ToList(), null, default);

            foreach (var tourSchedule in tourSchedules)
            {
                tourSchedule.IsDeleted = true;
            }
        }

        dbContext.Entry(existingCompany).CurrentValues.SetValues(company);
        return await SaveChangesAsync();
    }

    private async Task<bool> SaveChangesAsync()
    {
        return await dbContext.SaveChangesAsync() > 0;
    }
}