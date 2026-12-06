using Microsoft.AspNetCore.SignalR.Client;

namespace LaciSynchroni.WebAPI.SignalR.SyncHubOverrides;

internal partial class SyncHubClientPS
{
    public override bool SupportsPairRequestByIdent => true;
    public override async Task SendPairRequestByIdent(string hashedCid)
    {
        if (!IsConnected) throw new InvalidOperationException("Not connected");
        await _connection!.SendAsync("UserMakePairRequest", new UserPairRequestDtoPS(RequestTargetIdent: hashedCid)).ConfigureAwait(false);
    }
}
