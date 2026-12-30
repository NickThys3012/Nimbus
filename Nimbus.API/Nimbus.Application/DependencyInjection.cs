using FluentValidation;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Nimbus.Application.Common;
using Nimbus.Application.Common.Behaviours;
using Nimbus.Application.Common.Interfaces;
using Nimbus.Application.Features.Balloons;
using Nimbus.Application.Features.FlightAssessment;
using Nimbus.Application.Features.LaunchLocations;
using Nimbus.Application.Features.Pilots;
using Nimbus.Application.Features.Trajectory.MapImage;
using Nimbus.Application.Helpers;
namespace Nimbus.Application;

public static class DependencyInjection
{
    public static void AddApplication(this IServiceCollection services)
    {
        services.AddMediatR(cfg =>
            cfg.RegisterServicesFromAssembly(typeof(DependencyInjection).Assembly));

        // Register validators from Contracts assembly (shared with Web)
        services.AddValidatorsFromAssembly(typeof(DependencyInjection).Assembly);

        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<EmailHelpers>();
        services.AddSingleton<IRichTextSanitizer, RichTextSanitizer>();
        services.AddScoped<IBalloonService, BalloonService>();
        services.AddScoped<IFlightAssessmentService, FlightAssessmentService>();
        services.AddScoped<IPilotService, PilotService>();
        services.AddScoped<ILaunchLocationService, LaunchLocationService>();
        services.AddScoped<ITrajectoryMapImageService, TrajectoryMapImageService>();
        services.AddTransient(
            typeof(IPipelineBehavior<,>),
            typeof(ValidationBehaviour<,>));
    }
}
