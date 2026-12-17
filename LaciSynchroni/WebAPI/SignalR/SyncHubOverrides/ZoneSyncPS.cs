using LaciSynchroni.Common.Data.Enum;
using LaciSynchroni.Common.Dto.CharaData;
using LaciSynchroni.Services.Mediator;
using LaciSynchroni.SyncConfiguration;
using LaciSynchroni.SyncConfiguration.Configurations;
using MessagePack;
using Microsoft.Extensions.Logging;
using System.Text.RegularExpressions;

namespace LaciSynchroni.WebAPI.SignalR.SyncHubOverrides;

/// <summary>
/// PlayerSync's <c>GroupZoneJoinDto</c> (MareAPI/MareSynchronosAPI/Dto/Group/GroupZoneJoinDto.cs).
/// <see cref="LocationInfo"/> and <see cref="GroupUserPreferredPermissions"/> are identical in Laci's Common.
/// </summary>
[MessagePackObject(keyAsPropertyName: true)]
public record GroupZoneJoinDtoPS(LocationInfo LocationInfo, GroupUserPreferredPermissions GroupUserPreferredPermissions);

/// <summary>The user turned Zone Sync on or off for a PlayerSync server.</summary>
public record ZoneSyncToggledMessagePS(int ServerIndex, bool Enabled) : MessageBase;

/// <summary>The user changed the Zone Sync allow/deny rules; re-check the current location.</summary>
public record ZoneSyncRulesChangedMessagePS : MessageBase;

/// <summary>
/// The server accepted a Zone Sync join for this location (as sent, with the instance in <see cref="LocationInfo.RoomId"/>).
/// In duties and PvP <see cref="LocationInfo.ServerId"/> is the data center, not a world.
/// </summary>
public record ZoneSyncJoinedMessagePS(int ServerIndex, LocationInfo Location, bool DataCenterWide) : MessageBase;

public class ZoneSyncConfigPS : ISyncConfiguration
{
    public int Version { get; set; } = 0;

    /// <summary>PlayerSync's zone list: territory id → forbidden. Replaced, never changed in place (read from other threads).</summary>
    public Dictionary<uint, bool> Territories { get; set; } = [];

    public DateTime TerritoriesFetchedUtc { get; set; } = DateTime.MinValue;

    /// <summary>PlayerSync's town list (<c>TownTerritoryIds</c>). Empty = unknown. Replaced, never changed in place.</summary>
    public List<uint> Towns { get; set; } = [];

    // Where Zone Sync may not join: everything is allowed unless denied here. Saved.
    // Replaced, never changed in place (read from other threads).
    public List<uint> DeniedZones { get; set; } = [];

    /// <summary>Seconds to wait after a zone change before joining, like PlayerSync's ZoneJoinDelayTime (5-30, default 10). Saved.</summary>
    public int JoinDelaySeconds { get; set; } = 10;

    /// <summary>Zone list shows the per-zone table; off (the default) shows one allow/deny checkbox per tab.</summary>
    public bool DetailedZoneList { get; set; }

    /// <summary>URIs of the PlayerSync servers Zone Sync is on for. Saved. Replaced, never changed in place (read from other threads).</summary>
    public List<string> EnabledServerUris { get; set; } = [];
}

/// <summary>
/// Zone Sync on/off per PlayerSync server (saved), and PlayerSync's zone list, which says where a location may be sent.
/// The list is PlayerSync's own <c>TerritoryStaticMap.cs</c>, fetched from their repository and only read as data.
/// Without a list nothing is allowed, and a download that fails or looks wrong never replaces the saved list.
/// </summary>
public sealed class ZoneSyncConfigServicePS : ConfigurationServiceBase<ZoneSyncConfigPS>
{
    public const string ConfigName = "zonesync-ps.json";

    private const string ZoneListUrl = "https://raw.githubusercontent.com/universalconquistador/MareSynchronosClient/main/PlayerSync/Utils/TerritoryStaticMap.cs";
    // PlayerSync's lookup. If its meaning changes, the list can't be trusted any more.
    private const string ExpectedLookup = "IsTerritoryForbidden(uint territoryId) => _map.TryGetValue(territoryId, out var v) ? v : (bool?)null;";
    // The list had 1,250 entries on 2026-12-01; far fewer means a broken file, not removed zones.
    private const int MinimumEntries = 1000;
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromDays(1);
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromSeconds(15);
    private static readonly Regex TownsRegex = new(@"TownTerritoryIds\s*\{[^}]*\}\s*=\s*new\s+List<uint>\(\[(?<ids>[\d,\s]+)\]\)", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture,
        TimeSpan.FromSeconds(1));
    private static readonly Regex EntryRegex = new(@"^\s*\[(?<id>\d+)\]\s*=\s*(?<forbidden>true|false)\s*,", RegexOptions.Multiline | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture,
        TimeSpan.FromSeconds(1));

    private readonly ILogger<ZoneSyncConfigServicePS> _logger;
    private readonly HttpClient _httpClient;
    private readonly SyncMediator _mediator;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);

    public ZoneSyncConfigServicePS(string configDir, ILogger<ZoneSyncConfigServicePS> logger, HttpClient httpClient, SyncMediator mediator) : base(configDir)
    {
        _logger = logger;
        _httpClient = httpClient;
        _mediator = mediator;
    }

    public override string ConfigurationName => ConfigName;

    public bool IsEnabled(string serverUri) => Current.EnabledServerUris.Contains(serverUri, StringComparer.OrdinalIgnoreCase);

    public void SetEnabled(string serverUri, bool enabled)
    {
        var uris = Current.EnabledServerUris.Where(u => !string.Equals(u, serverUri, StringComparison.OrdinalIgnoreCase)).ToList();
        if (enabled) uris.Add(serverUri);
        Current.EnabledServerUris = uris;
        Save();
    }

    /// <summary>True only for a zone PlayerSync's list marks as allowed. Unknown zones and a missing list are not allowed.</summary>
    public bool IsZoneAllowed(uint territoryId) => Current.Territories.TryGetValue(territoryId, out var forbidden) && !forbidden;

    /// <summary>Downloads PlayerSync's zone list if the saved one is missing or older than a day. Never throws.</summary>
    public async Task RefreshZoneListIfStaleAsync()
    {
        if (!await _refreshLock.WaitAsync(0).ConfigureAwait(false)) return; // a refresh is already running
        try
        {
            if (Current.Territories.Count > 0 && Current.Towns.Count > 0 && DateTime.UtcNow - Current.TerritoriesFetchedUtc < RefreshInterval) return;

            using var cts = new CancellationTokenSource(DownloadTimeout);
            var text = await _httpClient.GetStringAsync(ZoneListUrl, cts.Token).ConfigureAwait(false);

            var territories = ParseZoneList(text);
            // Zones are added with game patches, hardly ever removed: a much shorter list means a broken file
            if (territories == null || territories.Count < Current.Territories.Count * 9 / 10)
            {
                _logger.LogWarning("[PS] Zone Sync: PlayerSync's zone list didn't look as expected; keeping the saved list ({count} zones)", Current.Territories.Count);
                return;
            }

            Current.Territories = territories;
            var towns = ParseTowns(text);
            if (towns != null) Current.Towns = towns;
            else _logger.LogWarning("[PS] Zone Sync: couldn't read PlayerSync's town list; keeping the saved one ({count} towns)", Current.Towns.Count);
            Current.TerritoriesFetchedUtc = DateTime.UtcNow;
            Save();
            _logger.LogInformation("[PS] Zone Sync: zone list updated, {count} zones", territories.Count);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[PS] Zone Sync: couldn't download PlayerSync's zone list; keeping the saved list ({count} zones)", Current.Territories.Count);
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    /// <summary>The user's deny list: everything is allowed unless denied.</summary>
    public bool IsZoneDenied(uint territoryId) => Current.DeniedZones.Contains(territoryId);

    /// <summary>
    /// Denies or allows one zone, or many at once (the zone list's "all visible" buttons). Replaces the list (it's read
    /// from other threads), saves, and asks clients to re-check.
    /// </summary>
    public void SetZonesDenied(IEnumerable<uint> territoryIds, bool deny)
    {
        var ids = territoryIds.ToHashSet();
        var denied = Current.DeniedZones.Where(i => !ids.Contains(i)).ToList();
        if (deny) denied.AddRange(ids);
        Current.DeniedZones = denied;
        Save();
        _mediator.Publish(new ZoneSyncRulesChangedMessagePS());
    }

    /// <summary>Reads PlayerSync's <c>TownTerritoryIds</c>. Null when it isn't there or doesn't parse.</summary>
    internal static List<uint>? ParseTowns(string text)
    {
        var match = TownsRegex.Match(text);
        if (!match.Success) return null;
        var towns = new List<uint>();
        foreach (var part in match.Groups["ids"].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!uint.TryParse(part, out var id)) return null;
            towns.Add(id);
        }
        return towns.Count > 0 ? towns : null;
    }

    /// <summary>Reads the <c>[id] = true/false</c> entries. Null when the file doesn't look like the list we know.</summary>
    internal static Dictionary<uint, bool>? ParseZoneList(string text)
    {
        if (!text.Contains(ExpectedLookup, StringComparison.Ordinal)) return null;

        var territories = new Dictionary<uint, bool>();
        foreach (Match match in EntryRegex.Matches(text))
        {
            if (!uint.TryParse(match.Groups["id"].Value, out var id)) return null;
            territories[id] = string.Equals(match.Groups["forbidden"].Value, "true", StringComparison.Ordinal);
        }

        return territories.Count >= MinimumEntries ? territories : null;
    }
}
