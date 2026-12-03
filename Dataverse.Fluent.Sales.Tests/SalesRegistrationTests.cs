using Dataverse.Fluent;
using Microsoft.Extensions.DependencyInjection;

namespace Dataverse.Fluent.Sales.Tests;

/// <summary>
/// Registering <see cref="SalesClient"/> with dependency injection, and constructing it. None of this needs an
/// environment, so it runs in CI (#184, #187).
/// </summary>
public class SalesRegistrationTests
{
    private const string UrlA = "https://a.crm.dynamics.com/api/data/v9.2";
    private const string UrlB = "https://b.crm.dynamics.com/api/data/v9.2";

    private sealed class MySalesClient(IDataverseClient dataverse) : SalesClient(dataverse);

    private static ServiceCollection WithDataverseClients()
    {
        var services = new ServiceCollection();
        services.AddDataverseClient(UrlA, () => Task.FromResult("t"));
        services.AddKeyedDataverseClient("b", o => { o.BaseUrl = UrlB; o.TokenProvider = () => Task.FromResult("t"); });
        return services;
    }

    private static T Resolve<T>(IServiceCollection services, string? key = null) where T : notnull
    {
        var scope = services.BuildServiceProvider().CreateScope();
        return key is null ? scope.ServiceProvider.GetRequiredService<T>() : scope.ServiceProvider.GetRequiredKeyedService<T>(key);
    }

    [Fact]
    public void AddDynamicsSalesClient_WrapsTheRegisteredDataverseClient()
    {
        var services = WithDataverseClients().AddDynamicsSalesClient();

        var sales = Resolve<SalesClient>(services);

        Assert.Equal(UrlA, sales.Dataverse.Transport.BaseUrl);
    }

    [Fact]
    public void KeyedAndDefault_ResolveASalesClientPerEnvironment()
    {
        var services = WithDataverseClients().AddDynamicsSalesClient().AddKeyedDynamicsSalesClient("b");
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        Assert.Equal(UrlA, scope.ServiceProvider.GetRequiredService<SalesClient>().Dataverse.Transport.BaseUrl);
        Assert.Equal(UrlB, scope.ServiceProvider.GetRequiredKeyedService<SalesClient>("b").Dataverse.Transport.BaseUrl);
    }

    [Fact]
    public void ADerivedClientRegisteredFirst_IsKept()
    {
        // Until #184 AddDynamicsSalesClient added its own registration, which replaced this one.
        var services = WithDataverseClients();
        services.AddScoped<SalesClient>(sp => new MySalesClient(sp.GetRequiredService<IDataverseClient>()));
        services.AddKeyedScoped<SalesClient>("b", (sp, key) => new MySalesClient(sp.GetRequiredKeyedService<IDataverseClient>(key)));

        services.AddDynamicsSalesClient().AddKeyedDynamicsSalesClient("b");

        Assert.IsType<MySalesClient>(Resolve<SalesClient>(services));
        Assert.IsType<MySalesClient>(Resolve<SalesClient>(services, "b"));
    }

    [Fact]
    public void ADerivedClientRegisteredAfter_Replaces()
    {
        var services = WithDataverseClients().AddDynamicsSalesClient();
        services.AddScoped<SalesClient>(sp => new MySalesClient(sp.GetRequiredService<IDataverseClient>()));

        Assert.IsType<MySalesClient>(Resolve<SalesClient>(services));
    }

    [Fact]
    public void ASecondCall_ChangesNothing()
    {
        var services = WithDataverseClients();

        services.AddDynamicsSalesClient().AddDynamicsSalesClient();
        services.AddKeyedDynamicsSalesClient("b").AddKeyedDynamicsSalesClient("b");

        Assert.Single(services, d => d.ServiceType == typeof(SalesClient) && !d.IsKeyedService);
        Assert.Single(services, d => d.ServiceType == typeof(SalesClient) && d.IsKeyedService && Equals(d.ServiceKey, "b"));
    }

    [Fact]
    public void InvalidArguments_AreRejected()
    {
        Assert.Throws<ArgumentNullException>(() => ((IServiceCollection)null!).AddDynamicsSalesClient());
        Assert.Throws<ArgumentNullException>(() => ((IServiceCollection)null!).AddKeyedDynamicsSalesClient("b"));
        Assert.Throws<ArgumentException>(() => new ServiceCollection().AddKeyedDynamicsSalesClient(" "));
    }

    [Fact]
    public void SalesClient_ExposesTheDataverseClient_AndRejectsNull()
    {
        var dataverse = Resolve<IDataverseClient>(WithDataverseClients());

        Assert.Same(dataverse, new SalesClient(dataverse).Dataverse);
        Assert.Throws<ArgumentNullException>(() => new SalesClient(null!));
    }
}
