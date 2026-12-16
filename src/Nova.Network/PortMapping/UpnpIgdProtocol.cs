using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using PeerCast.Nova.Foundation.Logging;
using PeerCast.Nova.Foundation.Net;

namespace PeerCast.Nova.Network.PortMapping;

internal sealed record UpnpIgdService(string ServiceType, Uri ControlUrl);
internal sealed record UpnpSoapReply(int? ErrorCode, XElement? Response);

internal interface IUpnpSsdpClient : IDisposable
{
    Task SendAsync(byte[] packet, IPEndPoint endpoint, CancellationToken cancellationToken);
    Task<(int Length, IPAddress Sender)> ReceiveAsync(Memory<byte> buffer, CancellationToken cancellationToken);
}

internal interface IUpnpIgdTransport
{
    Task<UpnpSoapReply> InvokeAsync(string action, IReadOnlyList<KeyValuePair<string, string>> arguments,
        CancellationToken cancellationToken);

    Task<string?> TryGetExternalIpAddressAsync(CancellationToken cancellationToken) =>
        Task.FromResult<string?>(null);
}

/// <summary>Only the selected gateway's numeric HTTP endpoints are admitted.</summary>
internal static class UpnpIgdProtocol
{
    internal const int MaximumXmlBytes = 65536;
    internal static readonly XNamespace DeviceNamespace = "urn:schemas-upnp-org:device-1-0";
    internal static readonly XNamespace SoapNamespace = "http://schemas.xmlsoap.org/soap/envelope/";
    internal static readonly string[] SearchTargets =
    [
        "upnp:rootdevice",
        "urn:schemas-upnp-org:device:InternetGatewayDevice:2",
        "urn:schemas-upnp-org:device:InternetGatewayDevice:1",
    ];
    internal static readonly string[] ServiceTypes =
    [
        "urn:schemas-upnp-org:service:WANIPConnection:2",
        "urn:schemas-upnp-org:service:WANIPConnection:1",
        "urn:schemas-upnp-org:service:WANPPPConnection:1",
    ];

    internal static bool IsGatewayUrl(Uri uri, NatNetworkIdentity network) =>
        uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttp && uri.UserInfo.Length == 0 &&
        uri.Fragment.Length == 0 && uri.HostNameType == UriHostNameType.IPv4 &&
        IPAddress.TryParse(uri.Host, out var address) && address.ToString() == network.Device.GatewayAddress;

    internal static Uri? ParseSsdp(ReadOnlySpan<byte> packet, IPAddress sender, NatNetworkIdentity network)
    {
        if (packet.Length > 8192 || sender.ToString() != network.Device.GatewayAddress) return null;
        var text = Encoding.ASCII.GetString(packet);
        var lines = text.Contains("\r\n", StringComparison.Ordinal)
            ? text.Split("\r\n", StringSplitOptions.None)
            : text.Split('\n', StringSplitOptions.None);
        if (lines.Length < 4 || !IsValidSsdpStatusLine(lines[0]) || !lines.Contains(string.Empty)) return null;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            if (line.Length == 0) break;
            var colon = line.IndexOf(':');
            if (colon < 1) return null;
            var name = line[..colon].Trim();
            if (name.Length == 0) return null;
            var value = line[(colon + 1)..].Trim();
            if (headers.TryGetValue(name, out var existing))
            {
                if ((name.Equals("LOCATION", StringComparison.OrdinalIgnoreCase) ||
                     name.Equals("ST", StringComparison.OrdinalIgnoreCase) ||
                     name.Equals("USN", StringComparison.OrdinalIgnoreCase)) &&
                    !string.Equals(existing, value, StringComparison.Ordinal))
                {
                    return null;
                }

                continue;
            }

            headers.Add(name, value);
        }
        return headers.TryGetValue("ST", out var st) &&
            SearchTargets.Any(target => string.Equals(st, target, StringComparison.OrdinalIgnoreCase)) &&
            headers.TryGetValue("USN", out var usn) &&
            usn.StartsWith("uuid:", StringComparison.OrdinalIgnoreCase) &&
            usn.Length > "uuid:".Length &&
            headers.TryGetValue("LOCATION", out var location) && Uri.TryCreate(location, UriKind.Absolute, out var uri) &&
            IsGatewayUrl(uri, network) ? uri : null;
    }

    private static bool IsValidSsdpStatusLine(string line)
    {
        var trimmed = line.Trim();
        return trimmed is "HTTP/1.1 200" or "HTTP/1.0 200" ||
               trimmed.StartsWith("HTTP/1.1 200 ", StringComparison.Ordinal) ||
               trimmed.StartsWith("HTTP/1.0 200 ", StringComparison.Ordinal);
    }

    internal static XDocument ParseXml(byte[] bytes)
    {
        if (bytes.Length > MaximumXmlBytes) throw new XmlException("UPnP response too large.");
        using var stream = new MemoryStream(bytes, writable: false);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaximumXmlBytes,
            MaxCharactersFromEntities = 0,
        });
        return XDocument.Load(reader);
    }

    internal static UpnpIgdService? ParseDescription(byte[] bytes, Uri location, NatNetworkIdentity network)
    {
        if (!IsGatewayUrl(location, network)) return null;
        var doc = ParseXml(bytes);
        if (doc.Root is not { Name.LocalName: "root" } root ||
            (root.Name.Namespace != DeviceNamespace && root.Name.Namespace != XNamespace.None)) return null;
        var ns = root.Name.Namespace;
        var rootDevice = root.Element(ns + "device");
        if (rootDevice?.Element(ns + "deviceType")?.Value.Trim() is not
            ("urn:schemas-upnp-org:device:InternetGatewayDevice:1" or "urn:schemas-upnp-org:device:InternetGatewayDevice:2")) return null;
        var baseUrl = location;
        if (root.Element(ns + "URLBase") is { } value)
        {
            var rawBase = value.Value.Trim();
            if (rawBase.Length > 0 && (!Uri.TryCreate(rawBase, UriKind.Absolute, out baseUrl) || !IsGatewayUrl(baseUrl, network)))
                return null;
        }
        foreach (var type in ServiceTypes)
        {
            foreach (var service in rootDevice.Descendants(ns + "service"))
            {
                var deviceType = service.Parent?.Parent?.Element(ns + "deviceType")?.Value.Trim();
                if (deviceType is not ("urn:schemas-upnp-org:device:WANConnectionDevice:1" or
                    "urn:schemas-upnp-org:device:WANConnectionDevice:2")) continue;
                var controlText = service.Element(ns + "controlURL")?.Value.Trim();
                if (string.IsNullOrEmpty(controlText)) continue;
                if (service.Element(ns + "serviceType")?.Value.Trim() == type &&
                    Uri.TryCreate(baseUrl, controlText, out var url) && IsGatewayUrl(url, network))
                    return new(type, url);
            }
        }
        return null;
    }

    internal static Task<UpnpIgdService?> DiscoverAsync(NatNetworkIdentity network, CancellationToken cancellationToken) =>
        DiscoverAsync(network, () => new UpnpSsdpSocket(network), async (location, token) =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, location);
            return await SendAsync(network, request, token).ConfigureAwait(false);
        }, TimeProvider.System, cancellationToken);

    internal static async Task<UpnpIgdService?> DiscoverAsync(NatNetworkIdentity network,
        Func<IUpnpSsdpClient> createClient, Func<Uri, CancellationToken, Task<byte[]>> readDescription,
        TimeProvider clock, CancellationToken cancellationToken)
    {
        network.Validate();
        // Only a usable IGD service suppresses fallback: a valid SSDP location
        // may still describe an unsupported device or an invalid control URL.
        IPEndPoint[] endpoints =
        [
            new(IPAddress.Parse("239.255.255.250"), 1900),
            new(IPAddress.Parse(network.Device.GatewayAddress), 1900),
        ];
        foreach (var endpoint in endpoints)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var client = createClient();
            var locations = await SearchAsync(network, endpoint, client, clock, cancellationToken).ConfigureAwait(false);
            foreach (var location in locations.OrderBy(item => item.AbsoluteUri, StringComparer.Ordinal))
            {
                try
                {
                    var bytes = await readDescription(location, cancellationToken).ConfigureAwait(false);
                    var service = ParseDescription(bytes, location, network);
                    if (service is not null) return service;
                }
                catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
                {
                    FileNovaLogger.Default.Log(LogLevel.Debug, $"UPnP description fetch timed out for '{location}'.", exception);
                }
                catch (Exception exception) when (exception is XmlException or HttpRequestException or IOException)
                {
                    FileNovaLogger.Default.Log(LogLevel.Debug, $"UPnP description fetch or parse failed for '{location}'.", exception);
                }
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return null;
    }

    private static async Task<HashSet<Uri>> SearchAsync(NatNetworkIdentity network, IPEndPoint endpoint,
        IUpnpSsdpClient client, TimeProvider clock, CancellationToken cancellationToken)
    {
        var locations = new HashSet<Uri>();
        var isGatewayUnicast = endpoint.Address.ToString() == network.Device.GatewayAddress;
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(1200), clock);
        using var search = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        CancellationTokenSource? drainTimeout = null;
        CancellationTokenSource? drainSearch = null;
        try
        {
            foreach (var target in SearchTargets)
            {
                var packet = Encoding.ASCII.GetBytes($"M-SEARCH * HTTP/1.1\r\nHOST: {endpoint}\r\nMAN: \"ssdp:discover\"\r\nMX: 1\r\nST: {target}\r\n\r\n");
                await client.SendAsync(packet, endpoint, search.Token).ConfigureAwait(false);
            }

            var buffer = new byte[8193];
            for (var count = 0; count < 64 && locations.Count < 4; count++)
            {
                var activeToken = (drainSearch ?? search).Token;
                var received = await client.ReceiveAsync(buffer, activeToken).ConfigureAwait(false);
                var location = ParseSsdp(buffer.AsSpan(0, received.Length), received.Sender, network);
                if (location is not null)
                {
                    locations.Add(location);
                    // A directed response supplies one gateway description;
                    // leave time for HTTP within the manager's budget.
                    if (isGatewayUnicast) return locations;
                    if (drainTimeout is null)
                    {
                        drainTimeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(200), clock);
                        drainSearch = CancellationTokenSource.CreateLinkedTokenSource(search.Token, drainTimeout.Token);
                    }
                }
            }
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            FileNovaLogger.Default.Log(LogLevel.Debug, $"UPnP SSDP search timed out for '{endpoint}' (discovered={locations.Count}).", exception);
        }
        finally
        {
            drainSearch?.Dispose();
            drainTimeout?.Dispose();
        }
        return locations;
    }

    internal static async Task<byte[]> SendAsync(NatNetworkIdentity network, HttpRequestMessage request,
        CancellationToken cancellationToken, bool allowSoapFault = false)
    {
        var uri = request.RequestUri!;
        if (!IsGatewayUrl(uri, network)) throw new HttpRequestException("Invalid gateway URL.");
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(TimeSpan.FromSeconds(2));
        using var client = NovaHttpClientFactory.Create(
            timeout: Timeout.InfiniteTimeSpan,
            configureHandler: handler =>
            {
                handler.AllowAutoRedirect = false;
                handler.UseProxy = false;
                handler.UseCookies = false;
                handler.MaxResponseHeadersLength = 16;
                handler.ConnectTimeout = TimeSpan.FromSeconds(1);
                handler.ConnectCallback = async (context, token) =>
                {
                    if (context.DnsEndPoint.Host != uri.Host || context.DnsEndPoint.Port != uri.Port)
                        throw new HttpRequestException("Gateway endpoint changed.");
                    var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                    try
                    {
                        socket.Bind(new IPEndPoint(IPAddress.Parse(network.InternalAddress), 0));
                        await socket.ConnectAsync(new IPEndPoint(IPAddress.Parse(network.Device.GatewayAddress), uri.Port), token).ConfigureAwait(false);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch { socket.Dispose(); throw; }
                };
            });
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, budget.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode && !(allowSoapFault && response.StatusCode == HttpStatusCode.InternalServerError))
            throw new HttpRequestException("UPnP HTTP response rejected.");
        if (response.Content.Headers.ContentLength > MaximumXmlBytes) throw new IOException("UPnP response too large.");
        using var stream = await response.Content.ReadAsStreamAsync(budget.Token).ConfigureAwait(false);
        using var output = new MemoryStream();
        var buffer = new byte[4096];
        int length;
        while ((length = await stream.ReadAsync(buffer, budget.Token).ConfigureAwait(false)) != 0)
        {
            if (output.Length + length > MaximumXmlBytes) throw new IOException("UPnP response too large.");
            output.Write(buffer, 0, length);
        }
        var bytes = output.ToArray();
        if (response.StatusCode == HttpStatusCode.InternalServerError &&
            ParseXml(bytes).Root?.Element(SoapNamespace + "Body")?.Element(SoapNamespace + "Fault") is null)
            throw new XmlException("HTTP error without SOAP fault.");
        return bytes;
    }
}

internal sealed class UpnpSsdpSocket : IUpnpSsdpClient
{
    private readonly Socket socket = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);

    internal UpnpSsdpSocket(NatNetworkIdentity network)
    {
        try
        {
            socket.Bind(new IPEndPoint(IPAddress.Parse(network.InternalAddress), 0));
            socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface,
                IPAddress.Parse(network.InternalAddress).GetAddressBytes());
            socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 2);
        }
        catch { socket.Dispose(); throw; }
    }

    public async Task SendAsync(byte[] packet, IPEndPoint endpoint, CancellationToken cancellationToken) =>
        _ = await socket.SendToAsync(packet, SocketFlags.None, endpoint, cancellationToken).ConfigureAwait(false);

    public async Task<(int Length, IPAddress Sender)> ReceiveAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        var result = await socket.ReceiveFromAsync(buffer, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0),
            cancellationToken).ConfigureAwait(false);
        return (result.ReceivedBytes, ((IPEndPoint)result.RemoteEndPoint).Address);
    }

    public void Dispose() => socket.Dispose();
}

internal sealed class UpnpIgdTransport(NatNetworkIdentity network, UpnpIgdService service) : IUpnpIgdTransport
{
    public async Task<UpnpSoapReply> InvokeAsync(string action, IReadOnlyList<KeyValuePair<string, string>> arguments,
        CancellationToken cancellationToken)
    {
        XNamespace soap = UpnpIgdProtocol.SoapNamespace;
        XNamespace ns = service.ServiceType;
        var xml = new XDocument(new XElement(soap + "Envelope", new XAttribute(XNamespace.Xmlns + "s", soap),
            new XAttribute(soap + "encodingStyle", "http://schemas.xmlsoap.org/soap/encoding/"),
            new XElement(soap + "Body", new XElement(ns + action, new XAttribute(XNamespace.Xmlns + "u", ns),
                arguments.Select(pair => new XElement(pair.Key, pair.Value))))));
        using var request = new HttpRequestMessage(HttpMethod.Post, service.ControlUrl);
        request.Headers.Add("SOAPAction", $"\"{service.ServiceType}#{action}\"");
        request.Content = new StringContent(xml.ToString(SaveOptions.DisableFormatting), Encoding.UTF8,
            new MediaTypeHeaderValue("text/xml"));
        var bytes = await UpnpIgdProtocol.SendAsync(network, request, cancellationToken, allowSoapFault: true).ConfigureAwait(false);
        return ParseReply(bytes, service.ServiceType, action);
    }

    public async Task<string?> TryGetExternalIpAddressAsync(CancellationToken cancellationToken)
    {
        try
        {
            var reply = await InvokeAsync("GetExternalIPAddress", [], cancellationToken).ConfigureAwait(false);
            if (reply.ErrorCode is not null || reply.Response is null)
            {
                return null;
            }

            var value = reply.Response.Elements()
                .FirstOrDefault(item => item.Name.LocalName == "NewExternalIPAddress")
                ?.Value.Trim();
            return PeerCast.Nova.Network.Publishing.PublishingIpv4.IsPublicAddress(value) ? value : null;
        }
        catch (Exception exception)
        {
            FileNovaLogger.Default.Log(LogLevel.Debug, "UPnP GetExternalIPAddress failed.", exception);
            return null;
        }
    }

    internal static UpnpSoapReply ParseReply(byte[] bytes, string serviceType, string action)
    {
        var doc = UpnpIgdProtocol.ParseXml(bytes);
        var body = doc.Root?.Name == UpnpIgdProtocol.SoapNamespace + "Envelope"
            ? doc.Root.Element(UpnpIgdProtocol.SoapNamespace + "Body") : null;
        if (body?.Element(UpnpIgdProtocol.SoapNamespace + "Fault") is { } fault)
        {
            XNamespace control = "urn:schemas-upnp-org:control-1-0";
            var detail = fault.Element("detail") ?? fault.Element(UpnpIgdProtocol.SoapNamespace + "detail");
            var upnpError = detail?.Element(control + "UPnPError") ?? detail?.Element("UPnPError");
            var code = (upnpError?.Element(control + "errorCode") ?? upnpError?.Element("errorCode"))?.Value.Trim();
            if (int.TryParse(code, NumberStyles.None, CultureInfo.InvariantCulture, out var error)) return new(error, null);
        }
        var responseName = action + "Response";
        if (body?.Element(XName.Get(responseName, serviceType)) is { } response) return new(null, response);
        if (body?.Elements().FirstOrDefault(item => item.Name.LocalName == responseName && item.Name.Namespace == XNamespace.None) is { } unqualifiedResponse)
            return new(null, unqualifiedResponse);
        throw new XmlException("Invalid UPnP SOAP response.");
    }
}
