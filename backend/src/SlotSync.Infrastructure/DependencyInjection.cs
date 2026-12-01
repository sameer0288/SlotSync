using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SlotSync.Application.Common;
using SlotSync.Infrastructure.Auth;
using SlotSync.Infrastructure.Integrations;
using SlotSync.Infrastructure.Jobs;
using SlotSync.Infrastructure.Persistence;

namespace SlotSync.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration config)
    {
        services.AddDbContext<AppDbContext>(o => o.UseSqlServer(
            config.GetConnectionString("Default"),
            sql => sql.EnableRetryOnFailure(maxRetryCount: 3))); // retries transient network/SQL errors
        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());

        services.Configure<JwtOptions>(config.GetSection("Jwt"));
        services.Configure<CalendarOptions>(config.GetSection("Calendar"));

        // Singleton = one instance for the app's lifetime (these hold no per-request state).
        services.AddSingleton<IPasswordHasher, PasswordHasher>();
        services.AddSingleton<ITokenService, TokenService>();
        services.AddSingleton<IPaymentGateway, SimulatedPaymentGateway>();
        services.AddSingleton<ICalendarProvider, SimulatedCalendarProvider>();

        if (config.GetValue("BackgroundJobs:Enabled", true))
            services.AddHostedService<BackgroundWorker>();
        return services;
    }
}
