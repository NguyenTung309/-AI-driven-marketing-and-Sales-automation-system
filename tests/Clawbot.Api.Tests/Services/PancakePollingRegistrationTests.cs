using Clawbot.Api.Services;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Clawbot.Api.Tests.Services;

public sealed class PancakePollingRegistrationTests
{
    [Theory]
    [InlineData(false, "active", true)]
    [InlineData(true, "active", true)]
    [InlineData(false, "passive", false)]
    [InlineData(true, "passive", false)]
    public void Polling_IsControlledByStartupMode_IndependentlyOfDemoMode(
        bool demoMode, string startupMode, bool expectedPolling)
    {
        using var factory = new RegistrationFactory(demoMode, startupMode);

        var exception = Record.Exception(() => _ = factory.Server);

        exception.Should().NotBeNull();
        exception!.GetBaseException().Should().BeOfType<RegistrationsCapturedException>();
        factory.Registrations.Should().NotBeNull();
        var services = factory.Registrations!;
        services.Any(service => service.ServiceType == typeof(IHostedService)
            && service.ImplementationType == typeof(PancakePollingService))
            .Should().Be(expectedPolling);
        if (expectedPolling)
        {
            services.Should().Contain(service => service.ServiceType == typeof(DemoRuntimeConfigStore));
            services.Should().Contain(service => service.ServiceType == typeof(DemoTraceService));
        }
    }

    private sealed class RegistrationsCapturedException : Exception;

    private sealed class RegistrationFactory(bool demoMode, string startupMode)
        : WebApplicationFactory<Program>
    {
        public IServiceCollection? Registrations { get; private set; }

        protected override IHost CreateHost(IHostBuilder builder)
        {
            builder.UseEnvironment("Staging");
            builder.ConfigureHostConfiguration(config => config.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Demo:Mode"] = demoMode.ToString(),
                    ["Clawbot:StartupMode"] = startupMode,
                    ["ConnectionStrings:SqlServer"] = "Server=(local);Database=registration_test;Integrated Security=true",
                    ["AgentService:Url"] = "https://localhost:5001",
                    ["AgentServiceAuthentication:SigningKey"] = Convert.ToBase64String(new byte[32]),
                    ["Jwt:SigningKey"] = "registration-test-public-signing-key-at-least-32-bytes",
                }));
            builder.ConfigureServices(services =>
            {
                Registrations = services;
                // Inspect the real entry point before any external service starts.
                throw new RegistrationsCapturedException();
            });
            return base.CreateHost(builder);
        }
    }
}
