using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace MultiSkyLineII
{
    public sealed class UpnpPortMapper
    {
        private readonly object _sync = new object();
        private string _status = "Idle";
        private string _externalIp = string.Empty;
        private int _mappedPort;
        private string _controlUrl = string.Empty;
        private string _serviceType = string.Empty;
        private string _lastError = string.Empty;

        public string Status { get { lock (_sync) return _status; } }
        public string ExternalIp { get { lock (_sync) return _externalIp; } }
        public int MappedPort { get { lock (_sync) return _mappedPort; } }
        public string LastError { get { lock (_sync) return _lastError; } }

        public string PublicEndpoint
        {
            get
            {
                lock (_sync)
                {
                    if (string.IsNullOrWhiteSpace(_externalIp) || _mappedPort <= 0)
                        return string.Empty;
                    return $"{_externalIp}:{_mappedPort}";
                }
            }
        }

        public async Task<bool> TryMapPortAsync(int port, string localLanIp, CancellationToken token)
        {
            SetState("Discovering...", string.Empty, 0, string.Empty, string.Empty, string.Empty);

            try
            {
                var location = await Task.Run(() => DiscoverGatewayLocation(token), token).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(location))
                {
                    SetState("Unavailable", string.Empty, 0, string.Empty, string.Empty, "UPnP unavailable on router");
                    return false;
                }

                var serviceInfo = await Task.Run(() => FetchControlService(location), token).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(serviceInfo.ControlUrl) || string.IsNullOrWhiteSpace(serviceInfo.ServiceType))
                {
                    SetState("Unavailable", string.Empty, 0, string.Empty, string.Empty, "WANIPConnection service not found");
                    return false;
                }

                var addBody =
                    $"<u:AddPortMapping xmlns:u=\"{serviceInfo.ServiceType}\">" +
                    "<NewRemoteHost></NewRemoteHost>" +
                    $"<NewExternalPort>{port}</NewExternalPort>" +
                    "<NewProtocol>TCP</NewProtocol>" +
                    $"<NewInternalPort>{port}</NewInternalPort>" +
                    $"<NewInternalClient>{localLanIp}</NewInternalClient>" +
                    "<NewEnabled>1</NewEnabled>" +
                    "<NewPortMappingDescription>MultiSkyLines II</NewPortMappingDescription>" +
                    "<NewLeaseDuration>0</NewLeaseDuration>" +
                    "</u:AddPortMapping>";

                await Task.Run(() => SendSoapRequest(serviceInfo.ControlUrl, serviceInfo.ServiceType, "AddPortMapping", addBody), token).ConfigureAwait(false);

                var externalIp = string.Empty;
                try
                {
                    var ipBody = $"<u:GetExternalIPAddress xmlns:u=\"{serviceInfo.ServiceType}\"></u:GetExternalIPAddress>";
                    var ipResp = await Task.Run(() => SendSoapRequest(serviceInfo.ControlUrl, serviceInfo.ServiceType, "GetExternalIPAddress", ipBody), token).ConfigureAwait(false);
                    externalIp = ExtractXmlValue(ipResp, "NewExternalIPAddress");
                }
                catch
                {
                }

                SetState("Mapped", externalIp, port, serviceInfo.ControlUrl, serviceInfo.ServiceType, string.Empty);
                ModDiagnostics.Info($"UPnP mapped TCP port {port} -> {localLanIp} (WAN: {(string.IsNullOrEmpty(externalIp) ? "unknown" : externalIp)})");
                return true;
            }
            catch (OperationCanceledException)
            {
                SetState("Idle", string.Empty, 0, string.Empty, string.Empty, string.Empty);
                return false;
            }
            catch (Exception e)
            {
                SetState("Unavailable", string.Empty, 0, string.Empty, string.Empty, e.Message);
                ModDiagnostics.Info($"UPnP unavailable: {e.Message}");
                return false;
            }
        }

        public void TryUnmapPortAsync()
        {
            string controlUrl;
            string serviceType;
            int port;
            lock (_sync)
            {
                controlUrl = _controlUrl;
                serviceType = _serviceType;
                port = _mappedPort;
                _status = "Idle";
                _externalIp = string.Empty;
                _mappedPort = 0;
                _controlUrl = string.Empty;
                _serviceType = string.Empty;
                _lastError = string.Empty;
            }

            if (string.IsNullOrWhiteSpace(controlUrl) || string.IsNullOrWhiteSpace(serviceType) || port <= 0)
                return;

            _ = Task.Run(() =>
            {
                try
                {
                    var delBody =
                        $"<u:DeletePortMapping xmlns:u=\"{serviceType}\">" +
                        "<NewRemoteHost></NewRemoteHost>" +
                        $"<NewExternalPort>{port}</NewExternalPort>" +
                        "<NewProtocol>TCP</NewProtocol>" +
                        "</u:DeletePortMapping>";
                    SendSoapRequest(controlUrl, serviceType, "DeletePortMapping", delBody);
                    ModDiagnostics.Info($"UPnP unmapped TCP port {port}.");
                }
                catch
                {
                }
            });
        }

        private void SetState(string status, string externalIp, int port, string controlUrl, string serviceType, string error)
        {
            lock (_sync)
            {
                _status = status;
                _externalIp = externalIp ?? string.Empty;
                _mappedPort = port;
                _controlUrl = controlUrl ?? string.Empty;
                _serviceType = serviceType ?? string.Empty;
                _lastError = error ?? string.Empty;
            }
        }

        private static string DiscoverGatewayLocation(CancellationToken token)
        {
            var targets = new[]
            {
                "urn:schemas-upnp-org:device:InternetGatewayDevice:1",
                "urn:schemas-upnp-org:service:WANIPConnection:1"
            };

            for (var t = 0; t < targets.Length && !token.IsCancellationRequested; t++)
            {
                var query =
                    "M-SEARCH * HTTP/1.1\r\n" +
                    "HOST: 239.255.255.250:1900\r\n" +
                    "MAN: \"ssdp:discover\"\r\n" +
                    "MX: 2\r\n" +
                    $"ST: {targets[t]}\r\n\r\n";

                var payload = Encoding.ASCII.GetBytes(query);
                using (var udp = new UdpClient(AddressFamily.InterNetwork))
                {
                    udp.Client.ReceiveTimeout = 2500;
                    udp.Client.SendTimeout = 1500;
                    var multicast = new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900);
                    udp.Send(payload, payload.Length, multicast);

                    var deadline = DateTime.UtcNow.AddMilliseconds(2500);
                    while (DateTime.UtcNow < deadline && !token.IsCancellationRequested)
                    {
                        try
                        {
                            var ep = new IPEndPoint(IPAddress.Any, 0);
                            var respBytes = udp.Receive(ref ep);
                            var respText = Encoding.ASCII.GetString(respBytes);
                            var location = ParseHeaderValue(respText, "LOCATION:");
                            if (!string.IsNullOrWhiteSpace(location))
                                return location;
                        }
                        catch (SocketException)
                        {
                            break;
                        }
                    }
                }
            }

            return null;
        }

        private static string ParseHeaderValue(string httpText, string headerPrefix)
        {
            if (string.IsNullOrWhiteSpace(httpText))
                return null;

            var lines = httpText.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i].Trim();
                if (line.StartsWith(headerPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    return line.Substring(headerPrefix.Length).Trim();
                }
            }
            return null;
        }

        private static (string ControlUrl, string ServiceType) FetchControlService(string locationUrl)
        {
            var req = (HttpWebRequest)WebRequest.Create(locationUrl);
            req.Timeout = 3000;
            req.ReadWriteTimeout = 3000;
            req.Method = "GET";

            string xml;
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var stream = resp.GetResponseStream())
            using (var reader = new StreamReader(stream ?? Stream.Null, Encoding.UTF8))
            {
                xml = reader.ReadToEnd();
            }

            var doc = XDocument.Parse(xml);
            var baseUri = new Uri(locationUrl);
            foreach (var svc in doc.Descendants())
            {
                if (!string.Equals(svc.Name.LocalName, "service", StringComparison.OrdinalIgnoreCase))
                    continue;

                string svcType = null;
                string ctrlUrl = null;
                foreach (var child in svc.Elements())
                {
                    if (string.Equals(child.Name.LocalName, "serviceType", StringComparison.OrdinalIgnoreCase))
                        svcType = child.Value?.Trim();
                    else if (string.Equals(child.Name.LocalName, "controlURL", StringComparison.OrdinalIgnoreCase))
                        ctrlUrl = child.Value?.Trim();
                }

                if (string.IsNullOrWhiteSpace(svcType) || string.IsNullOrWhiteSpace(ctrlUrl))
                    continue;

                if (svcType.IndexOf("WANIPConnection", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    svcType.IndexOf("WANPPPConnection", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    var resolved = ctrlUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                                   ctrlUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                        ? ctrlUrl
                        : new Uri(baseUri, ctrlUrl).ToString();
                    return (resolved, svcType);
                }
            }

            return (null, null);
        }

        private static string SendSoapRequest(string controlUrl, string serviceType, string action, string innerXml)
        {
            var envelope =
                "<?xml version=\"1.0\"?>" +
                "<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\">" +
                "<s:Body>" + innerXml + "</s:Body></s:Envelope>";

            var bytes = Encoding.UTF8.GetBytes(envelope);
            var req = (HttpWebRequest)WebRequest.Create(controlUrl);
            req.Method = "POST";
            req.Timeout = 3000;
            req.ReadWriteTimeout = 3000;
            req.ContentType = "text/xml; charset=\"utf-8\"";
            req.Headers.Add("SOAPAction", $"\"{serviceType}#{action}\"");
            req.ContentLength = bytes.Length;

            using (var reqStream = req.GetRequestStream())
            {
                reqStream.Write(bytes, 0, bytes.Length);
            }

            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var respStream = resp.GetResponseStream())
            using (var reader = new StreamReader(respStream ?? Stream.Null, Encoding.UTF8))
            {
                return reader.ReadToEnd();
            }
        }

        private static string ExtractXmlValue(string xml, string localElementName)
        {
            if (string.IsNullOrWhiteSpace(xml))
                return string.Empty;

            var doc = XDocument.Parse(xml);
            foreach (var el in doc.Descendants())
            {
                if (string.Equals(el.Name.LocalName, localElementName, StringComparison.OrdinalIgnoreCase))
                {
                    return el.Value?.Trim() ?? string.Empty;
                }
            }
            return string.Empty;
        }
    }
}
