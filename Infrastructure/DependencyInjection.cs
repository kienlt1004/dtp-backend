using System.Text;
using Application.Contracts;
using Application.Contracts.Authentication;
using Application.Contracts.Caching;
using Application.Contracts.Cloudinary;
using Application.Contracts.EventBus;
using Application.Contracts.Firebase;
using Application.Contracts.Job;
using Application.Contracts.Payments;
using Application.Contracts.Persistence;
using Domain.Constants;
using Domain.Entities;
using Hangfire;
using Hangfire.Redis.StackExchange;
using Infrastructure.Common.Settings;
using Infrastructure.Contexts;
using Infrastructure.Repositories;
using Infrastructure.Repositories.MessageBroker;
using Infrastructure.Repositories.Persistence;
using Infrastructure.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using StackExchange.Redis;

namespace Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructureService(this IServiceCollection services,
        IConfiguration configuration)
    {
        var environmentSection = configuration.GetSection("Environment");

        var connectionString = environmentSection.GetConnectionString("DefaultConnection");
        var jwtSettings = environmentSection.GetSection("JwtSettings");
        var redisSettings = environmentSection.GetSection("Redis");
        var cloudinarySettings = environmentSection.GetSection("CloudinarySettings");

        var jwtKey  = Encoding.UTF8.GetBytes(jwtSettings["Key"]);
        
        services.Configure<JwtSettings>(jwtSettings);
        services.Configure<CloudinarySettings>(cloudinarySettings);
        services.Configure<FirebaseSettings>(environmentSection.GetSection("Firebase"));
        services.Configure<OutboxSettings>(environmentSection.GetSection("Outbox"));
        
        services.AddSingleton(TimeProvider.System);
        services.AddDbContext<DtpDbContext>((sp, options) =>
        {
            options.UseMySQL(connectionString)
                // It repeats refused values, such as email addresses. Whoever handles the exception logs it
                .ConfigureWarnings(warnings => warnings.Ignore(CoreEventId.SaveChangesFailed))
                .AddInterceptors(sp.GetService<AuditableEntityInterceptor>(), sp.GetRequiredService<CacheEvictionInterceptor>());
        });

        var redisConfig = new ConfigurationOptions
        {
            EndPoints = { redisSettings["Endpoint"] },
            Password = redisSettings["Password"],
            User = redisSettings["User"],
            AllowAdmin = true,
            ConnectTimeout = 10000,
            SyncTimeout = 10000
        };

        services.AddStackExchangeRedisCache(options => { options.ConfigurationOptions = redisConfig; });

        services.AddSingleton<IConnectionMultiplexer>(_ => ConnectionMultiplexer.Connect(redisConfig));

        services.AddIdentity<User, IdentityRole>(options =>
            {
                options.Password.RequireDigit = true;
                options.Password.RequiredLength = 8;
                options.Password.RequireNonAlphanumeric = true;
                options.Password.RequireUppercase = true;
                options.Password.RequireLowercase = true;
                options.User.RequireUniqueEmail = true;
                options.SignIn.RequireConfirmedEmail = true;
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(5);
            })
            .AddEntityFrameworkStores<DtpDbContext>()
            .AddDefaultTokenProviders();
        services.AddSharedKeyRing();

        services.AddScoped<IAuthenticationService, AuthenticationService>();
        services.AddScoped<IAuthenticatorService, AuthenticatorService>();
        services.AddSingleton<RedisCacheService>();
        services.AddSingleton<IRedisCacheService>(sp => sp.GetRequiredService<RedisCacheService>());
        services.AddScoped<ISystemSettingService, SystemSettingService>();
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<ITourScheduleRepository, TourScheduleRepository>();
        services.AddScoped<ICompanyRepository, CompanyRepository>();
        services.AddScoped<IVoucherRepository, VoucherRepository>();
        services.AddScoped<JwtTokenService>();
        services.AddScoped<SessionService>();
        services.AddScoped<ISessionService>(sp => sp.GetRequiredService<SessionService>());
        services.AddScoped<IEmailChangeService, EmailChangeService>();
        services.AddScoped<IOtpService, OtpService>();
        services.AddScoped<SeedAccountInitializer>();
        // The same instance, or the transaction of a request would not cover what its handlers save
        services.AddScoped<IDtpDbContext>(sp => sp.GetRequiredService<DtpDbContext>());
        services.AddScoped<UnitOfWork>();
        services.AddScoped<IUnitOfWork>(sp => sp.GetRequiredService<UnitOfWork>());
        services.AddScoped<IPaymentGateway, PayOsGateway>();
        services.AddHttpContextAccessor();
        services.AddScoped<IUserContextService, UserContextService>();
        services.AddSingleton<ICloudinaryService, CloudinaryService>();
        services.AddTransient<IEventBus, EventBus>();
        services.AddSingleton<IMessagePublisher, RabbitMqPublisher>();
        services.AddSingleton<OutboxSerializer>();
        services.AddSingleton<OutboxSignal>();
        services.AddHostedService<OutboxDispatcher>();
        services.AddScoped<AuditableEntityInterceptor>();
        services.AddScoped<CacheEvictionInterceptor>();
        services.AddScoped<IHangfireJobService, HangfireJobService>();
        services.AddScoped<IOrderJobService, OrderJobService>();
        services.AddScoped<IDepositJobService, DepositJobService>();
        services.AddScoped<IFcmService, FcmService>();

        services.AddAuthentication(item =>
        {
            item.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
            item.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
        }).AddJwtBearer(item =>
        {
            item.RequireHttpsMetadata = true;
            item.SaveToken = true;
            item.TokenValidationParameters = new TokenValidationParameters()
            {
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                ValidAudience = jwtSettings["Audience"],
                ValidIssuer = jwtSettings["Issuer"],
                IssuerSigningKey = new SymmetricSecurityKey(jwtKey)
            };
        });

        services.AddAuthorization(options =>
        {
            options.AddPolicy(ApplicationConst.AuthenticatedUser,
                policy => policy.RequireAuthenticatedUser());
            options.AddPolicy(ApplicationConst.AdminPermission,
                policy => policy.RequireRole(ApplicationRole.ADMIN));
            options.AddPolicy(ApplicationConst.ManagementPermission,
                policy => policy.RequireRole(ApplicationRole.ADMIN, ApplicationRole.OPERATOR));
            options.AddPolicy(ApplicationConst.HighLevelPermission,
                policy => policy.RequireRole(ApplicationRole.ADMIN, ApplicationRole.OPERATOR, ApplicationRole.MANAGER));
        });

        services.AddHangfire(config => config
            .UseSimpleAssemblyNameTypeSerializer()
            .UseRecommendedSerializerSettings()
            .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
            .UseSimpleAssemblyNameTypeSerializer()
            .UseRecommendedSerializerSettings()
            .UseRedisStorage(ConnectionMultiplexer.Connect(redisConfig), new RedisStorageOptions
            {
                Prefix = ApplicationConst.HangfirePrefix,
                InvisibilityTimeout = TimeSpan.FromMinutes(30),
                FetchTimeout = TimeSpan.FromMinutes(5),
                Db = 0,
                ExpiryCheckInterval = TimeSpan.FromMinutes(30),
                DeletedListSize = 6,
                SucceededListSize = 6,
                UseTransactions = false
            }));

        services.AddHangfireServer(options =>
        {
            options.Queues =
            [
                ApplicationConst.CompleteOrderQueue,
                ApplicationConst.CancelOrderQueue,
                "default"
            ];
        });

        return services;
    }
}