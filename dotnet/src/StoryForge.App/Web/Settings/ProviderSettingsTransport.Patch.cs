using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using InferencePlatform.Generated.Models;
using Microsoft.Kiota.Abstractions.Serialization;
using Microsoft.Kiota.Serialization.Json;
using StoryForge.App.Security;

namespace StoryForge.App.Web.Settings;

/// <summary>
/// The part of the runtime config a change sends. The runtime replaces a
/// submitted map whole and keeps an omitted one, so the patch carries only the
/// map the request touches.
/// </summary>
internal sealed class ProviderConfigPatch : IParsable
{
    public RuntimeConfig_providers? Providers { get; set; }

    public RuntimeConfig_integration_endpoints? IntegrationEndpoints { get; set; }

    // Nothing reads a patch: the deserializers exist because IParsable requires
    // them. Only Serialize defines the request body.
    public IDictionary<string, Action<IParseNode>> GetFieldDeserializers() =>
        new Dictionary<string, Action<IParseNode>>
        {
            {
                "providers",
                node => Providers = node.GetObjectValue<RuntimeConfig_providers>(
                    RuntimeConfig_providers.CreateFromDiscriminatorValue)
            },
            {
                "integration_endpoints",
                node => IntegrationEndpoints = node.GetObjectValue<RuntimeConfig_integration_endpoints>(
                    RuntimeConfig_integration_endpoints.CreateFromDiscriminatorValue)
            },
        };

    public void Serialize(ISerializationWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteObjectValue("providers", Providers);
        writer.WriteObjectValue("integration_endpoints", IntegrationEndpoints);
    }
}
