using Api.Extensions;
using Api.Filters;
using Api.Media;
using Api.OutputCachingPolicy;
using Application.Dtos;
using Application.Features.Company.Queries;
using Application.Features.Order.Queries;
using Application.Features.Tour.Queries;
using Application.Features.Users.Queries;
using Application.Features.Voucher.Queries;
using Application.Features.Wallet.Queries;
using Domain.Common;
using Domain.Entities;
using Infrastructure.Services;
using Microsoft.AspNetCore.OData;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.OData.Edm;
using Microsoft.OData.ModelBuilder;
using Microsoft.OpenApi.Models;
using Net.payOS;

namespace Api;

public static class DependencyInjection
{
    /// <summary>
    /// The highest $top a client may ask for. A list without $top is still sent completely, as clients expect.
    /// </summary>
    public const int MaxTop = 10_000;

    public static IServiceCollection AddEndpointServices(this IServiceCollection services, IConfiguration configuration)
    {
        
        services.AddControllers().AddOData(
            options =>
            {
                options.TimeZone = VietnamTime.Zone;
                options.EnableQueryFeatures(maxTopValue: MaxTop).AddRouteComponents(
                    routePrefix: "odata",
                    model: GetEdmModel()).Select().Filter().Count().OrderBy();
            });
        
        services.AddOutputCache(options =>
        {
            options.MaximumBodySize = PublicTourCachePolicy.MaxAnswerBytes;
            options.AddPolicy(PublicTourCachePolicy.Name, new PublicTourCachePolicy());
        });
        services.AddSingleton<IOutputCacheStore>(sp => sp.GetRequiredService<RedisCacheService>());
        var payOs = new PayOS(configuration["Environment:PayOs:ClientId"] ?? throw new Exception("Cannot find environment"),
            configuration["Environment:PayOs:ApiKey"] ?? throw new Exception("Cannot find environment"),
            configuration["Environment:PayOs:ChecksumKey"] ?? throw new Exception("Cannot find environment"));
        services.AddSingleton(payOs);
        services.AddScoped<OtpAuthorizeFilter>();
        services.AddScoped<PaymentOtpFilter>();
        services.Configure<MediaOptions>(configuration.GetSection(MediaOptions.SectionKey));
        services.AddConfiguredRateLimiting(configuration);
        
        services.AddSwaggerGen(c =>
        {
            c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
            {
                In = ParameterLocation.Header,
                Description = "Please enter token",
                Name = "Authorization",
                Type = SecuritySchemeType.Http,
                BearerFormat = "JWT",
                Scheme = "bearer"
            });
        
            c.AddSecurityRequirement(new OpenApiSecurityRequirement
            {
                {
                    new OpenApiSecurityScheme
                    {
                        Reference = new OpenApiReference
                        {
                            Type = ReferenceType.SecurityScheme,
                            Id = "Bearer"
                        }
                    },
                    new string[] { }
                }
            });
        });
        return services;
    }
    
    private static IEdmModel GetEdmModel()
    {
        var modelBuilder = new ODataConventionModelBuilder();
        
        var voucher = modelBuilder.EntitySet<VoucherResponse>("Voucher");
        voucher.EntityType.HasKey(x => x.Id).Property(x => x.ExpiryDate).AsDate();
        
        voucher.EntityType.Collection.Function("Own").ReturnsFromEntitySet<VoucherResponse>("Voucher");
        
        modelBuilder.EntitySet<TourTemplateResponse>("Tour");
        modelBuilder.EntityType<TourScheduleResponse>()
            .Property(x => x.OpenDate).AsDate();
        
        modelBuilder.EntitySet<ExternalTransactionResponse>("ExternalTransaction")
            .EntityType.Property(x=> x.CreatedAt).AsDate();
        
        var transactionEntity = modelBuilder.EntitySet<TransactionResponse>("Wallet");
        transactionEntity.EntityType.Property(x=> x.CreatedAt).AsDate();
        transactionEntity.EntityType.Collection.Function("ExternalTransaction")
            .ReturnsFromEntitySet<ExternalTransactionResponse>("ExternalTransaction");
        
        transactionEntity.EntityType.Collection.Function("OwnExternalTransaction")
            .ReturnsFromEntitySet<ExternalTransactionResponse>("ExternalTransaction");
        
        var order = modelBuilder.EntitySet<OrderByTourResponse>("Order");
        order.EntityType.Property(x =>  x.TourDate).AsDate();
        order.EntityType.Property(x =>  x.OrderDate).AsDate();
        
        modelBuilder.EntitySet<Destination>("Destination");
        modelBuilder.EntitySet<Category>("Category");
        modelBuilder.EntitySet<UserDto>("User");
        
        var companyEntity = modelBuilder.EntitySet<CompanyDto>("Company");
        companyEntity.EntityType.Collection.Function("Tour")
            .ReturnsFromEntitySet<TourByCompanyResponse>("Owner");
        
        modelBuilder.EnableLowerCamelCase();
        return modelBuilder.GetEdmModel();
    }
}