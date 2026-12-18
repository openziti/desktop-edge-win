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
using System.ComponentModel;
using System.IO;
using System.Net;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using NLog;
using Ziti.Desktop.Edge.Utils;
using ZitiDesktopEdge.DataStructures;
using ZitiDesktopEdge.ServiceClient;
using ZitiDesktopEdge.Utility;

namespace ZitiDesktopEdge.ViewModels {
    /// <summary>
    /// ziti-edge-tunnel keeps a proxy login only in memory, so this sends the user's saved login each time it asks for one.
    /// </summary>
    public sealed class ProxyLoginViewModel : INotifyPropertyChanged {
        public const string AuthenticationRequiredText = "Proxy requires authentication.";
        public const string LoginRejectedText = "Proxy sign-in failed: check your username and password.";

        private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

        public event PropertyChangedEventHandler PropertyChanged;

        /// <summary>Raised with the text of the toast that opens the proxy login screen.</summary>
        public event Action<string> LoginNeeded;

        public event Action<string> OnError;

        private readonly ProxySettingsViewModel _proxySettings;

        private bool _proxyAuthRequired;

        // ziti-edge-tunnel follows login_rejected with proxy_auth_required, and resending the same login would loop
        private bool _loginRejected;

        private string _sentProxyUrl;

        private NetworkCredential _sentLogin;

        private bool _sentFromLoginScreen;

        public ProxyLoginViewModel(ProxySettingsViewModel proxySettings) {
            _proxySettings = proxySettings;
            _proxySettings.UserProxySent += () => _loginRejected = false;
            SaveCommand = new ActionCommand(async () => await SendLoginFromScreenAsync());
            SystemEvents.SessionSwitch += OnSessionSwitch;
        }

        // ziti-edge-tunnel refuses a SetProxy login from a session no user is connected to, so a login it asked for
        // meanwhile is sent on return. A session reaching the console or reconnecting over RDP raises SessionUnlock, even
        // when it was not locked.
        private void OnSessionSwitch(object sender, SessionSwitchEventArgs e) {
            if (e.Reason != SessionSwitchReason.SessionUnlock) {
                return;
            }
            Application.Current.Dispatcher.BeginInvoke(new Action(SendSavedLoginAtConsole));
        }

        private async void SendSavedLoginAtConsole() {
            if (!_proxyAuthRequired || _loginRejected) {
                return;
            }
            Logger.Info("the user's session is at the console again, sending ziti-edge-tunnel their proxy login");
            await SendSavedLoginAsync();
        }

        public ICommand SaveCommand { get; }

        private string _username = "";
        public string Username {
            get => _username;
            set { _username = value; OnPropertyChanged(nameof(Username)); }
        }

        private string _password = "";
        public string Password {
            get => _password;
            set { _password = value; OnPropertyChanged(nameof(Password)); }
        }

        private bool _showsLoginScreen;
        private bool ShowsLoginScreen {
            set {
                _showsLoginScreen = value;
                OnPropertyChanged(nameof(LoginScreenVisibility));
                OnPropertyChanged(nameof(IdentityListVisibility));
            }
        }

        public Visibility LoginScreenVisibility {
            get {
                if (_showsLoginScreen) {
                    return Visibility.Visible;
                }
                return Visibility.Collapsed;
            }
        }

        public Visibility IdentityListVisibility {
            get {
                if (_showsLoginScreen) {
                    return Visibility.Collapsed;
                }
                return Visibility.Visible;
            }
        }

        private bool _showsLoginRejected;
        public Visibility LoginRejectedVisibility {
            get {
                if (_showsLoginRejected) {
                    return Visibility.Visible;
                }
                return Visibility.Collapsed;
            }
        }

        private bool ShowsLoginRejected {
            set { _showsLoginRejected = value; OnPropertyChanged(nameof(LoginRejectedVisibility)); }
        }

        public async Task ApplyProxyEventAsync(ProxyEvent proxyEvent) {
            if (proxyEvent.Action == "proxy_auth_required") {
                _proxyAuthRequired = true;
                if (!_loginRejected) {
                    Logger.Info("ziti-edge-tunnel requires the user's proxy login");
                    await SendSavedLoginAsync();
                }
            } else if (proxyEvent.Action == "connected") {
                Logger.Info("ziti-edge-tunnel connected through the proxy");
                _proxyAuthRequired = false;
                _loginRejected = false;
                if (_sentFromLoginScreen) {
                    _sentFromLoginScreen = false;
                    DnsEndPoint sentProxy = ProxyEndpoint.ParseEndpoint(_sentProxyUrl);
                    try {
                        SavedProxyLogins.Save(sentProxy.Host, sentProxy.Port, _sentLogin);
                    } catch (Win32Exception ex) {
                        Logger.Error(ex, "could not save the proxy login");
                        OnError?.Invoke("Error: " + ex.Message);
                    }
                }
                _sentProxyUrl = null;
                _sentLogin = null;
                HideLoginScreen();
            } else if (proxyEvent.Action == "login_rejected") {
                Logger.Info("ziti-edge-tunnel reports the proxy login rejected: {error}", proxyEvent.Error);
                _loginRejected = true;
                _sentFromLoginScreen = false;
                ShowLoginRejected();
            } else {
                Logger.Warn("unexpected proxy event action {action}", proxyEvent.Action);
            }
        }

        // ApplyProxyStatusAsync ignores a status equal to these flags, and a restarted ziti-edge-tunnel reports its proxy state only in status
        public void ForgetTunnelerProxyState() {
            _proxyAuthRequired = false;
            _loginRejected = false;
            _sentFromLoginScreen = false;
            HideLoginScreen();
        }

        public async Task ApplyProxyStatusAsync(ProxyInfo proxy) {
            string proxyInUseUrl = null;
            if (proxy != null) {
                proxyInUseUrl = proxy.Url;
            }
            _proxySettings.ApplyProxyInUse(proxyInUseUrl);
            bool proxyAuthRequired = proxy != null && proxy.ProxyAuthRequired;
            bool loginRejected = proxy != null && proxy.ProxyLoginRejected;
            if (proxyAuthRequired == _proxyAuthRequired && loginRejected == _loginRejected) {
                return;
            }
            _proxyAuthRequired = proxyAuthRequired;
            _loginRejected = loginRejected;
            if (!proxyAuthRequired) {
                // a login typed on the screen keeps it up until the proxy answers
                if (!_sentFromLoginScreen) {
                    HideLoginScreen();
                }
            } else if (loginRejected) {
                ShowLoginRejected();
            } else {
                Logger.Info("ziti-edge-tunnel requires the user's proxy login");
                await SendSavedLoginAsync();
            }
        }

        private void ShowLoginRejected() {
            ShowsLoginScreen = true;
            ShowsLoginRejected = true;
            LoginNeeded?.Invoke(LoginRejectedText);
        }

        private void HideLoginScreen() {
            Password = "";
            ShowsLoginRejected = false;
            ShowsLoginScreen = false;
        }

        private async Task SendSavedLoginAsync() {
            DnsEndPoint proxy = _proxySettings.ProxyInUse;
            if (proxy == null) {
                Logger.Warn("ziti-edge-tunnel requires a proxy login but reports no proxy in use");
                return;
            }
            string proxyUrl = ProxyEndpoint.FormatUrl(proxy.Host, proxy.Port);
            NetworkCredential login;
            try {
                login = SavedProxyLogins.ReadLogin(proxy.Host, proxy.Port);
            } catch (Win32Exception ex) {
                Logger.Error(ex, "could not read the saved proxy login");
                OnError?.Invoke("Error: " + ex.Message);
                return;
            }
            if (login == null) {
                Logger.Info("no saved login for proxy {proxyUrl}, asking the user", proxyUrl);
                ShowsLoginRejected = false;
                ShowsLoginScreen = true;
                LoginNeeded?.Invoke(AuthenticationRequiredText);
                return;
            }
            _sentFromLoginScreen = false;
            await SendAsync(proxyUrl, login);
        }

        private async Task SendLoginFromScreenAsync() {
            if (Username.Length == 0) {
                OnError?.Invoke("Enter a proxy username.");
                return;
            }
            DnsEndPoint proxy = _proxySettings.ProxyInUse;
            if (proxy == null) {
                Logger.Warn("ziti-edge-tunnel reports no proxy in use to send the login for");
                return;
            }
            _sentFromLoginScreen = true;
            await SendAsync(ProxyEndpoint.FormatUrl(proxy.Host, proxy.Port), new NetworkCredential(Username, Password));
        }

        private async Task SendAsync(string proxyUrl, NetworkCredential login) {
            SetProxyPayload userProxy = ProxySettingsViewModel.BuildSetProxyPayload(proxyUrl, login);
            // the proxy event can arrive before the reply
            _sentProxyUrl = proxyUrl;
            _sentLogin = login;
            string sendError = await ProxySettingsViewModel.SendProxyAsync(userProxy);
            if (sendError != null) {
                _sentFromLoginScreen = false;
                OnError?.Invoke(sendError);
                return;
            }
            Logger.Info("sent ziti-edge-tunnel the user's proxy {proxyUrl}, username {proxyUsername}", proxyUrl, userProxy.Username);
        }

        private void OnPropertyChanged(string propertyName) {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
