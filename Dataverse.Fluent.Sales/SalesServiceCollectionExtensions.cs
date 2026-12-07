using Dataverse.Fluent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Dataverse.Fluent.Sales;

/// <summary>
/// Extension methods for registering <see cref="SalesClient"/> with dependency injection.
/// </summary>
/// <remarks>
/// <para>
/// Register the Dataverse client with <c>AddDataverseClient</c> or <c>AddKeyedDataverseClient</c>, with whichever of
/// their overloads fits (a credential, a token provider, options, configuration, resilience settings), then add the
/// <see cref="SalesClient"/> over it.
/// </para>
/// <para>
/// Both methods add a registration only when there is none, so a derived client registered first is kept and a
/// second call changes nothing.
/// </para>
/// </remarks>
public static class SalesServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="SalesClient"/> as a scoped service over the registered <see cref="IDataverseClient"/>,
    /// unless a <see cref="SalesClient"/> is already registered.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The service collection for chaining.</returns>
    /// <example>
    /// <code>
    /// services.AddDataverseClient("https://yourorg.api.crm.dynamics.com/api/data/v9.2", new DefaultAzureCredential());
    /// services.AddDynamicsSalesClient();
    /// </code>
    /// </example>
    public static IServiceCollection AddDynamicsSalesClient(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddScoped(sp => new SalesClient(sp.GetRequiredService<IDataverseClient>()));
        return services;
    }

    /// <summary>
    /// Registers a keyed <see cref="SalesClient"/> over the keyed <see cref="IDataverseClient"/> of the same name
    /// (see <c>AddKeyedDataverseClient</c>), unless one is already registered under that name. Resolve it with
    /// <c>[FromKeyedServices(name)] SalesClient</c>.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="name">The registration name of the Dataverse client.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddKeyedDynamicsSalesClient(this IServiceCollection services, string name)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        services.TryAddKeyedScoped(name, (sp, _) => new SalesClient(sp.GetRequiredKeyedService<IDataverseClient>(name)));
        return services;
    }
}
