/*
	Copyright NetFoundry Inc.

	Licensed under the Apache License, Version 2.0 (the "License");
	you may not use this file except in compliance with the License.
	You may obtain a copy of the License at

	https://www.apache.org/licenses/LICENSE-2.0

	Unless required by applicable law or agreed to in writing, software
	distributed under the License is distributed on an "AS IS" BASIS,
	WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
	See the License for the specific language governing permissions and
	limitations under the License.
*/

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using NLog;
using Ziti.Desktop.Edge.Utils;
using ZitiDesktopEdge.DataStructures;
using ZitiDesktopEdge.Models;
using ZitiDesktopEdge.ServiceClient;
using ZitiDesktopEdge.Utility;

namespace ZitiDesktopEdge.ViewModels {
    public sealed class ProxySettingsViewModel : INotifyPropertyChanged {
        private static readonly Logger Logger = LogManager.GetCurrentClassLogger();
        private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(5);

        public event PropertyChangedEventHandler PropertyChanged;

        public event Action ActiveProxyChanged;

        public event Action UserLoginReplaced;

        public ProxySettingsViewModel() {
            TestCommand = new ActionCommand(async () => await TestAsync());
        }

        public ICommand TestCommand { get; }

        public IReadOnlyList<ProxyMode> ProxyModes { get; } = new List<ProxyMode> { ProxyMode.None, ProxyMode.Manual, ProxyMode.System };

        private ProxyMode _selectedProxyMode = ProxyMode.None;
        public ProxyMode SelectedProxyMode {
            get => _selectedProxyMode;
            set {
                string systemProxyText = SelectProxyMode(value);
                if (systemProxyText != null) {
                    OnShowBlurb?.Invoke(systemProxyText);
                }
            }
        }

        /// <summary>The system proxy lookup's error or "no proxy" text for the user, or null.</summary>
        private string SelectProxyMode(ProxyMode mode) {
            _selectedProxyMode = mode;
            OnPropertyChanged(nameof(SelectedProxyMode));
            OnPropertyChanged(nameof(IsProxyEndpointEditable));
            OnPropertyChanged(nameof(IsProxyPortEditable));
            OnPropertyChanged(nameof(ShowsProxyFields));
            _systemProxyError = null;
            if (mode != ProxyMode.System) {
                return null;
            }
            return FillFieldsFromSystemProxy();
        }

        private bool IsManualProxy => SelectedProxyMode == ProxyMode.Manual;

        /// <summary>True while Group Policy sets the proxy mode, and with Manual its host and port.</summary>
        public bool ProxyLocked { get; private set; }

        public bool IsProxyModeEditable => !ProxyLocked;

        public bool IsProxyEndpointEditable => IsManualProxy && !ProxyLocked;

        /// <summary>A proxy url in the host box carries the port.</summary>
        public bool IsProxyPortEditable => IsProxyEndpointEditable && !HostIsUrl;

        public string ProxyLabel {
            get {
                if (ProxyLocked) {
                    return "\U0001F512 HTTP Proxy:";
                }
                return "HTTP Proxy:";
            }
        }

        public bool ShowsProxyFields => SelectedProxyMode != ProxyMode.None;

        private string _systemProxyError;

        private string _proxyHost = "";
        public string ProxyHost {
            get => _proxyHost;
            set {
                _proxyHost = value;
                OnPropertyChanged(nameof(ProxyHost));
                OnPropertyChanged(nameof(IsProxyPortEditable));
                Uri hostUrl = HostUrl;
                if (hostUrl != null) {
                    ProxyPort = hostUrl.Port.ToString();
                }
            }
        }

        private bool HostIsUrl => ProxyHost.Contains("://");

        private Uri HostUrl {
            get {
                if (!HostIsUrl || !Uri.TryCreate(ProxyHost.Trim(), UriKind.Absolute, out Uri hostUrl)) {
                    return null;
                }
                return hostUrl;
            }
        }

        private string _proxyPort = "";
        public string ProxyPort {
            get => _proxyPort;
            set { _proxyPort = value; OnPropertyChanged(nameof(ProxyPort)); }
        }

        private int? ProxyPortNumber {
            get {
                if (!int.TryParse(ProxyPort.Trim(), out int port) || port < 1 || port > 65535) {
                    return null;
                }
                return port;
            }
        }

        private string _proxyUsername = "";
        public string ProxyUsername {
            get => _proxyUsername;
            set { _proxyUsername = value; OnPropertyChanged(nameof(ProxyUsername)); }
        }

        private string _proxyPassword = "";
        public string ProxyPassword {
            get => _proxyPassword;
            set { _proxyPassword = value; OnPropertyChanged(nameof(ProxyPassword)); }
        }

        private NetworkCredential _savedLogin;

        private ProxyMode _activeProxyMode;

        private string _activeProxyUrl;

        public ProxyMode ActiveProxyMode => _activeProxyMode;

        public DnsEndPoint ActiveManualProxy {
            get {
                if (_activeProxyMode != ProxyMode.Manual || _activeProxyUrl == null) {
                    return null;
                }
                return ProxyEndpoint.ParseEndpoint(_activeProxyUrl);
            }
        }

        public string ActiveProxyText {
            get {
                if (_activeProxyMode == ProxyMode.System) {
                    return "System";
                }
                if (_activeProxyUrl == null) {
                    return "None";
                }
                return ProxyEndpoint.StripLogin(_activeProxyUrl);
            }
        }

        public event Action<string> OnShowBlurb;

        public string InputError {
            get {
                if (SelectedProxyMode == ProxyMode.None) {
                    return null;
                }
                // a save that keeps System mode does not need the system proxy, so only a switch to System is blocked
                bool switchesToSystemProxy = SelectedProxyMode == ProxyMode.System && _activeProxyMode != ProxyMode.System;
                if (switchesToSystemProxy && _systemProxyError != null) {
                    return _systemProxyError;
                }
                if (IsManualProxy && HostIsUrl) {
                    Uri hostUrl = HostUrl;
                    if (hostUrl == null || hostUrl.Scheme != Uri.UriSchemeHttp) {
                        return "Enter the proxy url as http://username:password@host:port.";
                    }
                    if (ProxyEndpoint.HasMaskedPassword(ProxyHost.Trim()) && !KeepsActiveManualProxy) {
                        return "Type the proxy password in the url again.";
                    }
                } else if (IsManualProxy) {
                    if (ProxyHost.Contains("@")) {
                        return "Start a proxy url with http://.";
                    }
                    if (ProxyHost.Trim().Trim('[', ']').Length == 0) {
                        return "Enter a proxy host.";
                    }
                    if (ProxyPortNumber == null) {
                        return "Proxy port must be 1 to 65535.";
                    }
                }
                if (ProxyUsername.Length == 0 && ProxyPassword.Length > 0) {
                    return "Enter a proxy username.";
                }
                return null;
            }
        }

        public void ApplyFromEvent(MonitorServiceStatusEvent evt) {
            if (evt.ProxyLocked != ProxyLocked) {
                ProxyLocked = evt.ProxyLocked;
                OnPropertyChanged(nameof(ProxyLocked));
                OnPropertyChanged(nameof(IsProxyModeEditable));
                OnPropertyChanged(nameof(IsProxyEndpointEditable));
                OnPropertyChanged(nameof(IsProxyPortEditable));
                OnPropertyChanged(nameof(ProxyLabel));
            }
            if (evt.ProxyMode != _activeProxyMode || evt.ProxyUrl != _activeProxyUrl) {
                _activeProxyMode = evt.ProxyMode;
                _activeProxyUrl = evt.ProxyUrl;
                OnPropertyChanged(nameof(ActiveProxyText));
                ActiveProxyChanged?.Invoke();
            }
        }

        public void ResetFields() {
            if (_activeProxyMode == ProxyMode.System) {
                SelectProxyMode(ProxyMode.System);
                // each open would repeat "no system proxy" for nothing, but a lookup error still needs fixing
                if (_systemProxyError != null) {
                    OnShowBlurb?.Invoke(_systemProxyError);
                }
            } else if (_activeProxyUrl == null) {
                SelectedProxyMode = ProxyMode.None;
                ProxyHost = "";
                ProxyPort = "";
                FillLogin(null);
            } else {
                DnsEndPoint proxy = ProxyEndpoint.ParseEndpoint(_activeProxyUrl);
                SelectedProxyMode = ProxyMode.Manual;
                // a url with a login shows as ziti-edge-tunnel's status gives it, the saved password masked
                if (ProxyEndpoint.ParseUsername(_activeProxyUrl) == null) {
                    ProxyHost = proxy.Host;
                } else {
                    ProxyHost = _activeProxyUrl;
                }
                ProxyPort = proxy.Port.ToString();
                FillLoginFromStore(proxy.Host, proxy.Port);
            }
        }

        private void FillLogin(NetworkCredential login) {
            _savedLogin = login;
            if (login == null) {
                ProxyUsername = "";
                ProxyPassword = "";
            } else {
                ProxyUsername = login.UserName;
                ProxyPassword = login.Password;
            }
        }

        private void FillLoginFromStore(string host, int port) {
            NetworkCredential savedLogin;
            try {
                savedLogin = SavedProxyLogins.ReadLogin(host, port);
            } catch (Win32Exception ex) {
                Logger.Error(ex, "could not read the saved proxy login");
                OnShowBlurb?.Invoke("Error: " + ex.Message);
                FillLogin(null);
                return;
            }
            FillLogin(savedLogin);
        }

        private string FillFieldsFromSystemProxy() {
            ProxyHost = "";
            ProxyPort = "";
            FillLogin(null);
            ProxyLookup lookup = SystemProxy.LookUpCurrentUserStaticProxy();
            if (lookup.ErrorText != null) {
                _systemProxyError = lookup.ErrorText;
                return _systemProxyError;
            }
            if (lookup.Proxy == null) {
                return SystemProxy.NoProxyText;
            }
            DnsEndPoint systemProxy = lookup.Proxy;
            ProxyHost = systemProxy.Host;
            ProxyPort = systemProxy.Port.ToString();
            FillLoginFromStore(systemProxy.Host, systemProxy.Port);
            return null;
        }

        public async Task<bool> SaveIfChangedAsync() {
            if (SelectedProxyMode == ProxyMode.None) {
                if (_activeProxyMode == ProxyMode.None) {
                    return true;
                }
                return await SetProxyAsync(new ProxyConfigRequest { Mode = ProxyMode.None, Host = null, Port = 0 });
            }
            bool proxyChanged;
            ProxyConfigRequest req;
            if (SelectedProxyMode == ProxyMode.System) {
                proxyChanged = _activeProxyMode != ProxyMode.System;
                req = new ProxyConfigRequest { Mode = ProxyMode.System, Host = null, Port = 0 };
            } else {
                proxyChanged = !KeepsActiveManualProxy;
                req = BuildManualProxyRequest();
            }
            if (!proxyChanged && !LoginChanged()) {
                return true;
            }
            // saved before SetProxy, since ziti-edge-tunnel asks the UI for the user's login as soon as the proxy applies
            DnsEndPoint proxy = EnteredProxy;
            if (proxy != null && !ReplaceUserLogin(proxy)) {
                return false;
            }
            if (!proxyChanged) {
                // ziti-edge-tunnel drops a SetProxy that keeps its mode and url, so the new login goes to it from the UI
                UserLoginReplaced?.Invoke();
                return true;
            }
            return await SetProxyAsync(req);
        }

        private bool KeepsActiveManualProxy {
            get {
                if (_activeProxyMode != ProxyMode.Manual) {
                    return false;
                }
                if (HostIsUrl) {
                    return ProxyHost.Trim() == _activeProxyUrl;
                }
                return ProxyEndpoint.FormatUrl(ProxyHost.Trim(), ProxyPortNumber.Value) == _activeProxyUrl;
            }
        }

        private DnsEndPoint EnteredProxy {
            get {
                if (HostIsUrl) {
                    return ProxyEndpoint.ParseEndpoint(ProxyHost.Trim());
                }
                int? port = ProxyPortNumber;
                string host = ProxyHost.Trim().Trim('[', ']');
                if (host.Length == 0 || port == null) {
                    return null;
                }
                return new DnsEndPoint(host, port.Value);
            }
        }

        private ProxyConfigRequest BuildManualProxyRequest() {
            DnsEndPoint proxy = EnteredProxy;
            ProxyConfigRequest req = new ProxyConfigRequest { Mode = ProxyMode.Manual, Host = proxy.Host, Port = proxy.Port };
            if (!HostIsUrl) {
                return req;
            }
            string url = ProxyHost.Trim();
            string username = ProxyEndpoint.ParseUsername(url);
            if (username != null) {
                req.Username = username;
                req.Password = ProxyEndpoint.ParsePassword(url);
            }
            return req;
        }

        private bool ReplaceUserLogin(DnsEndPoint proxy) {
            try {
                if (ProxyUsername.Length == 0) {
                    SavedProxyLogins.Delete(proxy.Host, proxy.Port);
                    _savedLogin = null;
                } else {
                    NetworkCredential login = new NetworkCredential(ProxyUsername, ProxyPassword);
                    SavedProxyLogins.Save(proxy.Host, proxy.Port, login);
                    _savedLogin = login;
                }
            } catch (Win32Exception ex) {
                Logger.Error(ex, "could not save the proxy login");
                OnShowBlurb?.Invoke("Error: " + ex.Message);
                return false;
            }
            return true;
        }

        private async Task<bool> SetProxyAsync(ProxyConfigRequest req) {
            MonitorClient monitorClient = (MonitorClient)Application.Current.Properties["MonitorClient"];
            try {
                SvcResponse resp = await monitorClient.SetProxyAsync(req);
                if (resp.Code != 0) {
                    Logger.Warn("SetProxy rejected: code={code} error={error}", resp.Code, resp.Error);
                    OnShowBlurb?.Invoke("Error: " + resp.Error);
                    return false;
                }
            } catch (MonitorServiceException ex) {
                Logger.Error(ex, "SetProxy failed");
                OnShowBlurb?.Invoke("Error: " + ex.Message);
                return false;
            } catch (Exception ex) when (ex is IOException || ex is TimeoutException) {
                Logger.Error(ex, "could not send SetProxy");
                OnShowBlurb?.Invoke("Error: " + ex.Message);
                return false;
            }
            return true;
        }

        private bool LoginChanged() {
            if (_savedLogin == null) {
                return ProxyUsername.Length > 0 || ProxyPassword.Length > 0;
            }
            return ProxyUsername != _savedLogin.UserName || ProxyPassword != _savedLogin.Password;
        }

        private async Task TestAsync() {
            if (SelectedProxyMode == ProxyMode.System && _systemProxyError != null) {
                OnShowBlurb?.Invoke(_systemProxyError);
                return;
            }
            string inputError = InputError;
            if (inputError != null) {
                OnShowBlurb?.Invoke(inputError);
                return;
            }
            string username = ProxyUsername;
            string password = ProxyPassword;
            if (HostIsUrl) {
                // a saved url passes InputError with its password masked, but the test needs the real one
                if (ProxyEndpoint.HasMaskedPassword(ProxyHost.Trim())) {
                    OnShowBlurb?.Invoke("Type the proxy password in the url to test.");
                    return;
                }
                ProxyConfigRequest req = BuildManualProxyRequest();
                if (req.Username != null) {
                    username = req.Username;
                    password = req.Password;
                }
            }
            DnsEndPoint proxy = EnteredProxy;
            if (proxy == null) {
                OnShowBlurb?.Invoke("Enter the proxy host and port to test.");
                return;
            }
            List<ZitiIdentity> identities = (List<ZitiIdentity>)Application.Current.Properties["Identities"];
            ZitiIdentity identity = identities?.FirstOrDefault(id => !string.IsNullOrEmpty(id.ControllerUrl));
            if (identity == null) {
                OnShowBlurb?.Invoke("Add an identity to test the proxy.");
                return;
            }
            Uri controllerUri = new Uri(identity.ControllerUrl);
            string target = $"{controllerUri.Host}:{controllerUri.Port}";
            string proxyAuthorization;
            if (username.Length == 0) {
                proxyAuthorization = "";
            } else {
                string basicCredentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}"));
                proxyAuthorization = $"Proxy-Authorization: Basic {basicCredentials}\r\n";
            }
            string result;
            try {
                string statusLine = await SendConnectAsync(proxy.Host, proxy.Port, target, proxyAuthorization);
                result = DescribeConnectReply(statusLine, username.Length > 0);
            } catch (SocketException ex) {
                result = $"Could not reach the proxy: {ex.SocketErrorCode}.";
            } catch (IOException ex) {
                result = $"The proxy closed the connection: {ex.Message}";
            } catch (TimeoutException ex) {
                result = ex.Message;
            }
            Logger.Info("proxy test {proxyHost}:{proxyPort} to {target}: {result}", proxy.Host, proxy.Port, target, result);
            OnShowBlurb?.Invoke(result);
        }

        private static async Task<string> SendConnectAsync(string proxyHost, int proxyPort, string target, string proxyAuthorization) {
            using (TcpClient client = new TcpClient()) {
                Task connect = client.ConnectAsync(proxyHost, proxyPort);
                if (await Task.WhenAny(connect, Task.Delay(TestTimeout)) != connect) {
                    throw new TimeoutException($"No answer from the proxy within {TestTimeout.TotalSeconds} s.");
                }
                await connect;
                NetworkStream stream = client.GetStream();
                byte[] request = Encoding.ASCII.GetBytes($"CONNECT {target} HTTP/1.1\r\nHost: {target}\r\n{proxyAuthorization}\r\n");
                await stream.WriteAsync(request, 0, request.Length);
                StreamReader reader = new StreamReader(stream, Encoding.ASCII);
                Task<string> readStatus = reader.ReadLineAsync();
                if (await Task.WhenAny(readStatus, Task.Delay(TestTimeout)) != readStatus) {
                    throw new TimeoutException($"The proxy did not answer CONNECT within {TestTimeout.TotalSeconds} s.");
                }
                string statusLine = await readStatus;
                if (statusLine == null) {
                    throw new IOException("no reply to CONNECT");
                }
                return statusLine;
            }
        }

        private static string DescribeConnectReply(string statusLine, bool sentLogin) {
            string[] parts = statusLine.Split(' ');
            if (parts.Length < 2 || !parts[0].StartsWith("HTTP/")) {
                return $"Not an HTTP proxy, it answered: {statusLine}";
            }
            switch (parts[1]) {
                case "200":
                    return "OK: connected to the controller";
                case "407":
                    if (sentLogin) {
                        return ProxyLoginViewModel.LoginRejectedText;
                    }
                    return ProxyLoginViewModel.AuthenticationRequiredText;
                default:
                    return $"The proxy refused to reach the controller: {statusLine}";
            }
        }

        private void OnPropertyChanged(string propertyName) {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
