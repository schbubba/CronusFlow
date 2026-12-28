using System.Net;
using System.Net.Sockets;
using StoryForge.Databases;

namespace StoryForge.App.Web.Databases;

internal enum DatabaseAddressClass
{
    Public,
    Private,
    Blocked,
}

/// <summary>
/// Database-specific blocked-address classifier. It is intentionally separate
/// from PublicWebhookPolicy and always rejects mapped forms, loopback,
/// link-local and metadata addresses.
/// </summary>
internal static class DatabaseAddressClassifier
{
    public static DatabaseAddressClass Classify(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (address.IsIPv4MappedToIPv6 || IsMappedOrTransition(address))
            {
                return DatabaseAddressClass.Blocked;
            }

            var v6 = address.GetAddressBytes();
            if (IPAddress.IPv6Any.Equals(address) || IPAddress.IPv6Loopback.Equals(address)
                || IsLinkLocalV6(v6)
                || (v6[0] & 0xff) == 0xff)
            {
                return DatabaseAddressClass.Blocked;
            }

            if (IsMetadataV6(v6))
            {
                return DatabaseAddressClass.Blocked;
            }

            var isPrivate = (v6[0] & 0xfe) == 0xfc;
            if (isPrivate)
            {
                return DatabaseAddressClass.Private;
            }

            if ((v6[0] & 0xe0) != 0x20
                || IsSpecialV6(v6))
            {
                return DatabaseAddressClass.Blocked;
            }

            return DatabaseAddressClass.Public;
        }

        if (address.AddressFamily != AddressFamily.InterNetwork)
        {
            return DatabaseAddressClass.Blocked;
        }

        var bytes = address.GetAddressBytes();
        if (bytes[0] == 0
            || bytes[0] == 127
            || bytes[0] >= 224
            || (bytes[0] == 169 && bytes[1] == 254)
            || (bytes[0] == 100 && bytes[1] is >= 64 and <= 127)
            || (bytes[0] == 192 && bytes[1] == 0 && bytes[2] is 0 or 2)
            || (bytes[0] == 192 && bytes[1] == 88 && bytes[2] == 99)
            || (bytes[0] == 192 && bytes[1] == 175 && bytes[2] == 48)
            || (bytes[0] == 198 && bytes[1] is 18 or 19 or 51)
            || (bytes[0] == 203 && bytes[1] == 0 && bytes[2] == 113)
            || (bytes[0] == 240))
        {
            return DatabaseAddressClass.Blocked;
        }

        if (bytes[0] == 10
            || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31)
            || (bytes[0] == 192 && bytes[1] == 168))
        {
            return DatabaseAddressClass.Private;
        }

        if (bytes[0] == 192 && bytes[1] == 0 && bytes[2] == 0)
        {
            return DatabaseAddressClass.Blocked;
        }

        return DatabaseAddressClass.Public;
    }

    public static bool IsBlocked(IPAddress address) =>
        Classify(address) == DatabaseAddressClass.Blocked;

    public static bool TryParseCidr(string text, out CidrRange range)
    {
        range = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var parts = text.Split('/');
        if (parts.Length != 2
            || !IPAddress.TryParse(parts[0], out var address)
            || !int.TryParse(parts[1], out var prefix)
            || prefix < 0
            || prefix > (address.AddressFamily == AddressFamily.InterNetwork ? 32 : 128))
        {
            return false;
        }

        range = new CidrRange(address, prefix);
        return true;
    }

    public static bool MatchesCidr(IPAddress address, string cidr)
    {
        if (!TryParseCidr(cidr, out var range)
            || address.AddressFamily != range.Network.AddressFamily)
        {
            return false;
        }

        var addressBytes = address.GetAddressBytes();
        var networkBytes = range.Network.GetAddressBytes();
        var fullBytes = range.Prefix / 8;
        var remainder = range.Prefix % 8;
        for (var index = 0; index < fullBytes; index++)
        {
            if (addressBytes[index] != networkBytes[index])
            {
                return false;
            }
        }

        if (remainder == 0)
        {
            return true;
        }

        var mask = (byte)(0xff << (8 - remainder));
        return (addressBytes[fullBytes] & mask) == (networkBytes[fullBytes] & mask);
    }

    private static bool IsMappedOrTransition(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        if (IsAllZero(bytes, 0, 10) && bytes[10] == 0xff && bytes[11] == 0xff)
        {
            return true;
        }

        if (IsAllZero(bytes, 0, 12))
        {
            return true;
        }

        // NAT64 64:ff9b::/96, 6to4 2002::/16, Teredo 2001:0::/32.
        if (bytes[0] == 0x00 && bytes[1] == 0x64 && bytes[2] == 0xff && bytes[3] == 0x9b
            && IsAllZero(bytes, 4, 8))
        {
            return true;
        }

        if (bytes[0] == 0x20 && bytes[1] == 0x02)
        {
            return true;
        }

        return bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] == 0x00 && bytes[3] == 0x00;
    }

    private static bool IsLinkLocalV6(byte[] bytes) =>
        bytes[0] == 0xfe && (bytes[1] & 0xc0) == 0x80;

    private static bool IsMetadataV6(byte[] bytes) =>
        bytes[0] == 0xfd && bytes[1] == 0x00 && bytes[2] == 0x0e && bytes[3] == 0xc2
        && bytes[4] == 0x00 && bytes[5] == 0x00 && IsAllZero(bytes, 6, 10)
        && bytes[14] == 0x02 && bytes[15] == 0x54;

    private static bool IsSpecialV6(byte[] bytes)
    {
        // Documentation, IETF protocol assignments, ORCHID, benchmarking.
        if (bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] == 0x0d && bytes[3] == 0xb8)
        {
            return true;
        }

        if (bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] <= 0x01)
        {
            return true;
        }

        if (bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] == 0x00 && bytes[3] == 0x10)
        {
            return true;
        }

        return bytes[0] == 0x3f && bytes[1] == 0xff && bytes[2] is >= 0x00 and <= 0x00;
    }

    private static bool IsAllZero(byte[] bytes, int start, int end)
    {
        for (var index = start; index < end; index++)
        {
            if (bytes[index] != 0)
            {
                return false;
            }
        }

        return true;
    }
}

internal readonly record struct CidrRange(IPAddress Network, int Prefix);

internal sealed record DatabasePinnedDestination(
    string Engine,
    string Host,
    int Port,
    IPAddress PinnedAddress,
    string TlsServerName);

internal sealed record DatabasePoolKey(
    string OrganizationId,
    string ConnectionId,
    int ConfigVersion,
    string SecretVersion,
    string PinnedAddress);

internal interface IDatabasePinnedConnector
{
    bool SupportsPinnedConnections { get; }

    Task<Stream> ConnectPinnedAsync(
        DatabasePinnedDestination destination,
        CancellationToken cancellationToken);
}

/// <summary>
/// Database network egress policy. It resolves every answer on each new
/// connection, requires an operator target and allowlist, classifies addresses
/// with the database-specific classifier and returns one pinned destination.
/// </summary>
internal sealed class DatabaseEgressPolicy
{
    private readonly DatabaseHostPolicy _policy;
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>> _resolver;

    public DatabaseEgressPolicy(
        DatabaseHostPolicy policy,
        Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>>? resolver = null)
    {
        ArgumentNullException.ThrowIfNull(policy);
        _policy = policy;
        _resolver = resolver ?? DefaultResolver;
    }

    /// <summary>Validates the static operator target and TLS contract without DNS or a connection.</summary>
    public DatabaseNetworkTarget ValidateTargetConfiguration(
        string organizationId,
        string engine,
        DatabaseConnectionConfig config)
    {
        _ = organizationId;
        ArgumentNullException.ThrowIfNull(config);
        if (!DatabaseEngines.IsNetwork(engine)
            || !string.Equals(config.Engine, engine, StringComparison.Ordinal))
        {
            throw new DatabaseException(
                400,
                DatabaseErrorCodes.UnsupportedEngine,
                "Network database egress is available only for approved network engines.");
        }

        if (string.IsNullOrWhiteSpace(config.Host)
            || config.Port is null
            || string.IsNullOrWhiteSpace(config.Database)
            || string.IsNullOrWhiteSpace(config.Username))
        {
            throw new DatabaseException(
                400,
                DatabaseErrorCodes.TlsRequired,
                "Network database connections require host, port, database and username with mandatory TLS.");
        }

        var target = _policy.NetworkTargets.FirstOrDefault(item =>
            string.Equals(item.Engine, engine, StringComparison.Ordinal)
            && string.Equals(item.Host, config.Host, StringComparison.OrdinalIgnoreCase)
            && item.Port == config.Port.Value);
        if (target is null)
        {
            throw Blocked("The database network target is not approved by the host operator.");
        }

        foreach (var text in target.AllowedAddresses)
        {
            if (!IPAddress.TryParse(text, out _))
            {
                throw Blocked("The host operator address allowlist is invalid.");
            }
        }

        return target;
    }

    public async Task<DatabasePinnedDestination> ResolvePinnedDestinationAsync(
        string organizationId,
        string engine,
        DatabaseConnectionConfig config,
        CancellationToken cancellationToken)
    {
        var target = ValidateTargetConfiguration(organizationId, engine, config);
        var host = config.Host!;
        var port = config.Port!.Value;
        var allowedAddresses = new HashSet<IPAddress>();
        foreach (var text in target.AllowedAddresses)
        {
            if (IPAddress.TryParse(text, out var parsed))
            {
                allowedAddresses.Add(parsed);
            }
        }

        IReadOnlyList<IPAddress> addresses;
        if (IPAddress.TryParse(host.Trim('[', ']'), out var literal))
        {
            addresses = [literal];
        }
        else
        {
            try
            {
                addresses = await _resolver(host, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                throw Blocked("The database host name could not be resolved.");
            }
        }

        if (addresses.Count == 0)
        {
            throw Blocked("The database host name has no approved address.");
        }

        foreach (var address in addresses)
        {
            var classification = DatabaseAddressClassifier.Classify(address);
            if (classification == DatabaseAddressClass.Blocked)
            {
                throw Blocked("The database destination resolves to a blocked address.");
            }

            if (classification == DatabaseAddressClass.Private
                && (!target.AllowPrivateNetwork
                    || !target.AllowedPrivateCidrs.Any(cidr =>
                        DatabaseAddressClassifier.MatchesCidr(address, cidr))))
            {
                throw Blocked("Private database access is not enabled by the host operator.");
            }

            if (!allowedAddresses.Contains(address))
            {
                throw Blocked("The database destination is not in the host operator allowlist.");
            }
        }

        var pinned = addresses
            .OrderBy(address => address.AddressFamily == AddressFamily.InterNetwork ? 0 : 1)
            .ThenBy(address => address.ToString(), StringComparer.Ordinal)
            .First();
        return new DatabasePinnedDestination(
            engine,
            host,
            port,
            pinned,
            config.TlsServerName ?? host);
    }

    public Stream ConnectPinned(
        DatabasePinnedDestination destination,
        IDatabasePinnedConnector connector,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(connector);
        if (!connector.SupportsPinnedConnections)
        {
            throw new DatabaseException(
                502,
                DatabaseErrorCodes.PinningUnavailable,
                "The database adapter cannot connect to a pinned destination with TLS hostname validation.");
        }

        return connector.ConnectPinnedAsync(destination, cancellationToken)
            .GetAwaiter()
            .GetResult();
    }

    private static async Task<IReadOnlyList<IPAddress>> DefaultResolver(
        string host,
        CancellationToken cancellationToken)
    {
        var addresses = await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
        return addresses;
    }

    private static DatabaseException Blocked(string message) =>
        new(400, DatabaseErrorCodes.DestinationBlocked, message);
}
