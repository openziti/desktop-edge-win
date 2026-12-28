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
using ZitiDesktopEdge.Properties;
using ZitiDesktopEdge.ServiceClient;
using ZitiDesktopEdge.Utility;

namespace ZitiDesktopEdge.ViewModels {
    public sealed class ProxySettingsViewModel : INotifyPropertyChanged {
        private static readonly Logger Logger = LogManager.GetCurrentClassLogger();
        private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(5);

        public event PropertyChangedEventHandler PropertyChanged;

        public event Action ProxySaved;

        public ProxySettingsViewModel() {
            TestCommand = new ActionCommand(async () => await TestAsync());
        }

        public ICommand TestCommand { get; }

        public IReadOnlyList<ProxyMode> ProxyModes { get; } = new List<ProxyMode> { ProxyMode.None, ProxyMode.Manual, ProxyMode.System };

        private ProxyMode _selectedProxyMode = ProxyMode.None;
        public ProxyMode SelectedProxyMode {
            get => _selectedProxyMode;
            set {
                if (value != ProxyMode.System) {
                    SelectProxyMode(value);
                    return;
                }
                ProxyLookup lookup = SystemProxy.LookUpCurrentUserStaticProxy();
                string refusal = lookup.ErrorText;
                if (refusal == null && lookup.Proxy == null) {
                    refusal = SystemProxy.NoProxyText;
                }
                if (refusal != null) {
                    OnShowBlurb?.Invoke(refusal);
                    // the ComboBox ignores a change raised while it sets this, so it moves back to the mode still selected
                    // only once its selection finishes
                    Application.Current.Dispatcher.BeginInvoke(new Action(() => OnPropertyChanged(nameof(SelectedProxyMode))));
                    return;
                }
                SelectProxyMode(ProxyMode.System);
                FillFieldsFromSystemProxy(lookup);
            }
        }

        private void SelectProxyMode(ProxyMode mode) {
            _selectedProxyMode = mode;
            OnPropertyChanged(nameof(SelectedProxyMode));
            OnPropertyChanged(nameof(IsProxyEndpointEditable));
            OnPropertyChanged(nameof(IsProxyPortEditable));
            OnPropertyChanged(nameof(ShowsProxyFields));
            _systemProxyError = null;
        }

        private bool IsManualProxy => SelectedProxyMode == ProxyMode.Manual;

        public bool IsProxyEndpointEditable => IsManualProxy;

        /// <summary>A proxy url in the host box carries the port.</summary>
        public bool IsProxyPortEditable => IsProxyEndpointEditable && !HostIsUrl;

        public bool IsProxyLoginEditable => !HostContainsLogin;

        public bool ShowsProxyFields => SelectedProxyMode != ProxyMode.None;

        private string _systemProxyError;

        private string _proxyHost = "";
        public string ProxyHost {
            get => _proxyHost;
            set {
                _proxyHost = value;
                OnPropertyChanged(nameof(ProxyHost));
                OnPropertyChanged(nameof(IsProxyPortEditable));
                OnPropertyChanged(nameof(IsProxyLoginEditable));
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

        private bool HostContainsLogin {
            get {
                Uri hostUrl = HostUrl;
                return hostUrl != null && hostUrl.UserInfo.Length > 0;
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

        /// <summary>Its password is masked.</summary>
        private string _proxyInUseUrl;

        public ProxyMode SavedProxyMode => Settings.Default.ProxyMode;

        public DnsEndPoint ProxyInUse {
            get {
                if (_proxyInUseUrl == null) {
                    return null;
                }
                return ProxyEndpoint.ParseEndpoint(_proxyInUseUrl);
            }
        }

        public string ProxyInUseText {
            get {
                if (SavedProxyMode == ProxyMode.System) {
                    return "System";
                }
                if (_proxyInUseUrl == null) {
                    return "None";
                }
                return ProxyEndpoint.StripLogin(_proxyInUseUrl);
            }
        }

        private static SetProxyPayload BuildSetProxyPayload(string url, NetworkCredential login) {
            SetProxyPayload proxy = new SetProxyPayload { Url = url, Username = null, Password = null };
            if (login != null) {
                proxy.Username = login.UserName;
                if (login.Password.Length > 0) {
                    proxy.Password = login.Password;
                }
            }
            return proxy;
        }

        public event Action<string> OnShowBlurb;

        public string InputError {
            get {
                if (SelectedProxyMode == ProxyMode.None) {
                    return null;
                }
                if (IsManualProxy && HostIsUrl) {
                    Uri hostUrl = HostUrl;
                    if (hostUrl == null || hostUrl.Scheme != Uri.UriSchemeHttp) {
                        return "Enter the proxy url as http://host:port.";
                    }
                    if (ProxyEndpoint.HasMaskedPassword(ProxyHost.Trim()) && !KeepsProxyInUse) {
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

        public void ApplyProxyInUse(string proxyInUseUrl) {
            if (proxyInUseUrl == _proxyInUseUrl) {
                return;
            }
            _proxyInUseUrl = proxyInUseUrl;
            OnPropertyChanged(nameof(ProxyInUseText));
        }

        public void ResetFields() {
            ProxyMode savedProxyMode = SavedProxyMode;
            bool proxyInUseContainsLogin = _proxyInUseUrl != null && ProxyEndpoint.ParseUsername(_proxyInUseUrl) != null;
            if (savedProxyMode == ProxyMode.System) {
                SelectProxyMode(ProxyMode.System);
                ProxyLookup lookup = SystemProxy.LookUpCurrentUserStaticProxy();
                FillFieldsFromSystemProxy(lookup);
                // each open would repeat "no system proxy" for nothing, but a lookup error still needs fixing
                if (lookup.ErrorText != null) {
                    _systemProxyError = lookup.ErrorText;
                    OnShowBlurb?.Invoke(_systemProxyError);
                }
            } else if (proxyInUseContainsLogin) {
                // the url saved with its login shows as ziti-edge-tunnel's status gives it, the password masked
                SelectedProxyMode = ProxyMode.Manual;
                ProxyHost = _proxyInUseUrl;
                FillLogin(null);
            } else if (_proxyInUseUrl != null) {
                DnsEndPoint proxy = ProxyEndpoint.ParseEndpoint(_proxyInUseUrl);
                SelectedProxyMode = ProxyMode.Manual;
                ProxyHost = proxy.Host;
                ProxyPort = proxy.Port.ToString();
                FillLoginFromStore(proxy.Host, proxy.Port);
            } else {
                SelectedProxyMode = savedProxyMode;
                ProxyHost = "";
                ProxyPort = "";
                FillLogin(null);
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

        private void FillFieldsFromSystemProxy(ProxyLookup lookup) {
            ProxyHost = "";
            ProxyPort = "";
            FillLogin(null);
            if (lookup.Proxy == null) {
                return;
            }
            DnsEndPoint systemProxy = lookup.Proxy;
            ProxyHost = systemProxy.Host;
            ProxyPort = systemProxy.Port.ToString();
            FillLoginFromStore(systemProxy.Host, systemProxy.Port);
        }

        public async Task<bool> SaveIfChangedAsync() {
            ProxyMode savedProxyMode = SavedProxyMode;
            if (SelectedProxyMode == ProxyMode.None) {
                if (savedProxyMode == ProxyMode.None && _proxyInUseUrl == null) {
                    return true;
                }
                return await SendProxyAndSaveModeAsync(null, null, ProxyMode.None);
            }
            if (KeepsProxyInUse && !LoginChanged()) {
                SaveProxyMode(SelectedProxyMode);
                return true;
            }
            string url = ProxyHost.Trim();
            if (IsManualProxy && HostContainsLogin) {
                return await SendProxyAndSaveModeAsync(url, null, ProxyMode.Manual);
            }
            DnsEndPoint proxy = EnteredProxy;
            if (proxy == null) {
                // System with no system proxy set connects directly
                return await SendProxyAndSaveModeAsync(null, null, SelectedProxyMode);
            }
            // saved before SetProxy, since a 407 to it makes the UI send ziti-edge-tunnel the saved login
            if (!ReplaceSavedLogin(proxy)) {
                return false;
            }
            return await SendProxyAndSaveModeAsync(ProxyEndpoint.FormatUrl(proxy.Host, proxy.Port), _savedLogin, SelectedProxyMode);
        }

        private bool KeepsProxyInUse {
            get {
                if (HostContainsLogin) {
                    return ProxyHost.Trim() == _proxyInUseUrl;
                }
                DnsEndPoint proxy = EnteredProxy;
                if (proxy == null) {
                    return _proxyInUseUrl == null;
                }
                return ProxyEndpoint.FormatUrl(proxy.Host, proxy.Port) == _proxyInUseUrl;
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

        private bool ReplaceSavedLogin(DnsEndPoint proxy) {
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

        internal static async Task<string> SendProxyAsync(string url, NetworkCredential login) {
            DataClient client = (DataClient)Application.Current.Properties["ServiceClient"];
            try {
                await client.SetProxyAsync(BuildSetProxyPayload(url, login));
            } catch (ServiceException ex) {
                Logger.Error(ex, "SetProxy failed: {error}", ex.AdditionalInfo);
                return "Error: " + ex.AdditionalInfo;
            } catch (Exception ex) when (ex is IOException || ex is TimeoutException) {
                Logger.Error(ex, "could not send SetProxy");
                return "Error: " + ex.Message;
            }
            return null;
        }

        private async Task<bool> SendProxyAndSaveModeAsync(string url, NetworkCredential login, ProxyMode mode) {
            string sendError = await SendProxyAsync(url, login);
            if (sendError != null) {
                OnShowBlurb?.Invoke(sendError);
                return false;
            }
            Logger.Info("sent ziti-edge-tunnel the proxy for mode {proxyMode}", mode);
            SaveProxyMode(mode);
            ProxySaved?.Invoke();
            return true;
        }

        private void SaveProxyMode(ProxyMode mode) {
            Settings.Default.ProxyMode = mode;
            Settings.Default.Save();
            OnPropertyChanged(nameof(ProxyInUseText));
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
                string url = ProxyHost.Trim();
                // a saved url passes InputError with its password masked, but the test needs the real one
                if (ProxyEndpoint.HasMaskedPassword(url)) {
                    OnShowBlurb?.Invoke("Type the proxy password in the url to test.");
                    return;
                }
                string urlUsername = ProxyEndpoint.ParseUsername(url);
                if (urlUsername != null) {
                    username = urlUsername;
                    password = ProxyEndpoint.ParsePassword(url);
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
