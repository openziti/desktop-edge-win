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
    /// Sends ziti-edge-tunnel the signed-in user's proxy and saved login when it reports WaitingForSystemProxy or
    /// ProxyAuthRequired, and shows the proxy login screen after a 407 until the proxy accepts a login.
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

        private bool _waitingForSystemProxy;

        private bool _proxyAuthRequired;

        // ziti-edge-tunnel follows login_rejected with proxy_auth_required, and resending the same login would loop
        private bool _loginRejected;

        private string _sentProxyUrl;

        private NetworkCredential _sentLogin;

        private bool _sentFromLoginScreen;

        public ProxyLoginViewModel(ProxySettingsViewModel proxySettings) {
            _proxySettings = proxySettings;
            _proxySettings.ActiveProxyChanged += async () => await SendNewSavedLoginAsync();
            _proxySettings.UserLoginReplaced += async () => await SendNewSavedLoginAsync();
            SaveCommand = new ActionCommand(async () => await SendLoginFromScreenAsync());
            SystemEvents.SessionSwitch += OnSessionSwitch;
        }

        // ziti-edge-tunnel refuses SetUserProxy while no session is at the console, so resend once this one returns.
        // A session reaching the console raises ConsoleConnect, then SessionUnlock, even when it was not locked.
        private void OnSessionSwitch(object sender, SessionSwitchEventArgs e) {
            if (e.Reason != SessionSwitchReason.SessionUnlock) {
                return;
            }
            Application.Current.Dispatcher.BeginInvoke(new Action(SendSavedLoginIfProxyWaits));
        }

        private async void SendSavedLoginIfProxyWaits() {
            if (!WaitsForProxy || _loginRejected) {
                return;
            }
            Logger.Info("the user's session is at the console again and ziti-edge-tunnel waits for their proxy");
            await SendSavedLoginAsync();
        }

        private async Task SendNewSavedLoginAsync() {
            _loginRejected = false;
            if (WaitsForProxy) {
                await SendSavedLoginAsync();
            }
        }

        public ICommand SaveCommand { get; }

        private bool WaitsForProxy => _waitingForSystemProxy || _proxyAuthRequired;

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
            if (proxyEvent.Action == "waiting_for_system_proxy") {
                _waitingForSystemProxy = true;
                _proxyAuthRequired = false;
                _loginRejected = false;
                Logger.Info("ziti-edge-tunnel waits for the user's system proxy");
                await SendSavedLoginAsync();
            } else if (proxyEvent.Action == "proxy_auth_required") {
                // also when it already waited: the proxy answered 407 to the last SetUserProxy
                _waitingForSystemProxy = false;
                _proxyAuthRequired = true;
                if (!_loginRejected) {
                    Logger.Info("ziti-edge-tunnel requires the user's proxy login");
                    await SendSavedLoginAsync();
                }
            } else if (proxyEvent.Action == "connected") {
                Logger.Info("ziti-edge-tunnel connected through the proxy");
                _waitingForSystemProxy = false;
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
            _waitingForSystemProxy = false;
            _proxyAuthRequired = false;
            _loginRejected = false;
            _sentFromLoginScreen = false;
            HideLoginScreen();
        }

        public async Task ApplyProxyStatusAsync(ProxyInfo proxy) {
            bool waitingForSystemProxy = proxy != null && proxy.WaitingForSystemProxy;
            bool proxyAuthRequired = proxy != null && proxy.ProxyAuthRequired;
            bool loginRejected = proxy != null && proxy.ProxyLoginRejected;
            if (waitingForSystemProxy == _waitingForSystemProxy && proxyAuthRequired == _proxyAuthRequired && loginRejected == _loginRejected) {
                return;
            }
            _waitingForSystemProxy = waitingForSystemProxy;
            _proxyAuthRequired = proxyAuthRequired;
            _loginRejected = loginRejected;
            if (!waitingForSystemProxy && !proxyAuthRequired) {
                // a login typed on the screen keeps it up until the proxy answers
                if (!_sentFromLoginScreen) {
                    HideLoginScreen();
                }
            } else if (waitingForSystemProxy) {
                Logger.Info("ziti-edge-tunnel waits for the user's system proxy");
                await SendSavedLoginAsync();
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
            // ziti-edge-tunnel waits for the user only with a Manual or System proxy, so None means no monitor status yet
            if (_proxySettings.ActiveProxyMode == ProxyMode.None) {
                return;
            }
            ProxyLookup userProxy = LookUpUserProxy();
            if (userProxy.ErrorText != null) {
                OnError?.Invoke(userProxy.ErrorText);
                return;
            }
            if (userProxy.Proxy == null) {
                Logger.Info("the user has no proxy, connecting them directly");
                _sentFromLoginScreen = false;
                await SendAsync(null, null);
                return;
            }
            string proxyUrl = ProxyEndpoint.FormatUrl(userProxy.Proxy.Host, userProxy.Proxy.Port);
            NetworkCredential login;
            try {
                login = SavedProxyLogins.ReadLogin(userProxy.Proxy.Host, userProxy.Proxy.Port);
            } catch (Win32Exception ex) {
                Logger.Error(ex, "could not read the saved proxy login");
                OnError?.Invoke("Error: " + ex.Message);
                return;
            }
            // waiting for the system proxy, it is sent with no login, and a 407 to it then asks the user
            if (login == null && _proxyAuthRequired) {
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
            ProxyLookup userProxy = LookUpUserProxy();
            if (userProxy.ErrorText != null) {
                OnError?.Invoke(userProxy.ErrorText);
                return;
            }
            if (userProxy.Proxy == null) {
                Logger.Warn("the user has no proxy to send the login for");
                return;
            }
            _sentFromLoginScreen = true;
            await SendAsync(ProxyEndpoint.FormatUrl(userProxy.Proxy.Host, userProxy.Proxy.Port), new NetworkCredential(Username, Password));
        }

        private ProxyLookup LookUpUserProxy() {
            if (_proxySettings.ActiveProxyMode == ProxyMode.System) {
                return SystemProxy.LookUpCurrentUserStaticProxy();
            }
            return new ProxyLookup(_proxySettings.ActiveManualProxy, null);
        }

        private async Task SendAsync(string proxyUrl, NetworkCredential login) {
            SetUserProxyPayload userProxy = new SetUserProxyPayload { Url = proxyUrl, Username = null, Password = null };
            if (login != null) {
                userProxy.Username = login.UserName;
                if (login.Password.Length > 0) {
                    userProxy.Password = login.Password;
                }
            }
            // the proxy event can arrive before the reply
            _sentProxyUrl = proxyUrl;
            _sentLogin = login;
            DataClient client = (DataClient)Application.Current.Properties["ServiceClient"];
            try {
                await client.SetUserProxyAsync(userProxy);
                Logger.Info("sent ziti-edge-tunnel the user's proxy {proxyUrl}, username {proxyUsername}", proxyUrl, userProxy.Username);
            } catch (ServiceException ex) {
                Logger.Error(ex, "SetUserProxy for {proxyUrl} failed: {error}", proxyUrl, ex.AdditionalInfo);
                _sentFromLoginScreen = false;
                OnError?.Invoke("Error: " + ex.AdditionalInfo);
            } catch (Exception ex) when (ex is IOException || ex is TimeoutException) {
                Logger.Error(ex, "could not send SetUserProxy for {proxyUrl}", proxyUrl);
                _sentFromLoginScreen = false;
                OnError?.Invoke("Error: " + ex.Message);
            }
        }

        private void OnPropertyChanged(string propertyName) {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
