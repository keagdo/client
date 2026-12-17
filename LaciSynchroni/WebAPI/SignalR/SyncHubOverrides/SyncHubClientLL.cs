using LaciSynchroni.PlayerData.Pairs;
using LaciSynchroni.Services;
using LaciSynchroni.Services.Mediator;
using LaciSynchroni.Services.ServerConfiguration;
using LaciSynchroni.SyncConfiguration;
using Microsoft.Extensions.Logging;

namespace LaciSynchroni.WebAPI.SignalR.SyncHubOverrides;
internal class SyncHubClientLL : SyncHubClient
{
    public SyncHubClientLL(int serverIndex,
        ServerConfigurationManager serverConfigurationManager, PairManager pairManager,
        DalamudUtilService dalamudUtilService,
        ILoggerFactory loggerFactory, ILoggerProvider loggerProvider, SyncMediator mediator, MultiConnectTokenService multiConnectTokenService, SyncConfigService syncConfigService, HttpClient httpClient) :
        base(serverIndex, serverConfigurationManager, pairManager, dalamudUtilService, loggerFactory, loggerProvider, mediator, multiConnectTokenService, syncConfigService, httpClient, true)
    {
        if (syncConfigService.Current.IsAllowedToConnectBlake3())
        {
            // Blake3 is required to access API 37
            ApiVersion = 38;
        }
        else
        {
            // Keep on 36 - first connect will prompt blake3 migration, which will trigger a re-create and then a bump to 37
            // LEAVE THIS VERSION - even if API bumps past 37. Allows us to easily control connect.
            ApiVersion = 36;
        }
    }

    // Lightless pushes for features Laci doesn't have (location sharing, Intoner layouts). Without a handler SignalR logs
    // a warning and an error for each one; read them as plain objects and drop them. Signatures from ILightlessHub.
    protected override void RegisterServiceHandlers()
    {
        Ignore("Client_SendLocationToClient", typeof(object), typeof(object)); // (LocationDto, DateTimeOffset)
        Ignore("Client_IntonerLayoutCatalogChanged");
        Ignore("Client_IntonerLayoutCatalogEntriesChanged", typeof(object)); // (List<IntonerLayoutActivationKeyDto>)
    }

    private void Ignore(string method, params Type[] parameters) =>
        _connection!.On(method, parameters, static (_, _) => Task.CompletedTask, this);
}
