using Azure.Core;
using Azure.Identity;

namespace Dataverse.Fluent.Tool;

/// <summary>
/// Connects to the environment, signing in once a run: every connection the run makes (fix validates, rebuilds and
/// validates again) takes the same credential, so <c>--interactive</c> opens the browser once and
/// <c>DefaultAzureCredential</c> looks for a sign-in once (#271). A run has one connector; each connection is a
/// transport of its own, which the caller disposes.
/// </summary>
/// <param name="signIn">Makes the run's credential, the first time a connection is made.</param>
/// <param name="transport">Makes a connection with the credential.</param>
internal sealed class Connector(Func<ToolSettings, TokenCredential> signIn, Func<ToolSettings, TokenCredential, IDataverseTransport> transport)
{
    private TokenCredential? _credential;

    /// <summary>Signs in with <c>DefaultAzureCredential</c>, or a browser sign-in with <c>--interactive</c>.</summary>
    public Connector()
        : this(SignIn, (settings, credential) => new DataverseHttpTransport(new DataverseClientOptions { BaseUrl = settings.WebApiUrl, Credential = credential }))
    {
    }

    /// <summary>A connection to the environment, with the run's credential.</summary>
    public IDataverseTransport Connect(ToolSettings settings) => transport(settings, _credential ??= signIn(settings));

    private static TokenCredential SignIn(ToolSettings settings) => settings.Interactive
        ? new InteractiveBrowserCredential(new InteractiveBrowserCredentialOptions { TenantId = settings.TenantId })
        : new DefaultAzureCredential(new DefaultAzureCredentialOptions { TenantId = settings.TenantId });
}
