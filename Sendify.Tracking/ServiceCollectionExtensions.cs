using Microsoft.Extensions.DependencyInjection;
using Sendify.Tracking.Abstractions;
using Sendify.Tracking.Services;

namespace Sendify.Tracking;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddSendifyTracking(this IServiceCollection services)
    {
        services.AddOptions<TrackingFetchOptions>()
            .BindConfiguration(TrackingFetchOptions.SectionName);
        services.AddScoped<ITrackingFetchService, BrowserTrackingFetchService>();
        return services;
    }
}
