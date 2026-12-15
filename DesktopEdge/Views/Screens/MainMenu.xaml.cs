#define PROCESS_STOPPED_ZITI_SERVICE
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

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Diagnostics;
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Net.Mail;
using System.IO;
using NLog;
using System.Windows.Media.Animation;

using ZitiDesktopEdge.Models;
using ZitiDesktopEdge.DataStructures;
using ZitiDesktopEdge.ServiceClient;
using ZitiDesktopEdge.Server;
using System.Configuration;
using Ziti.Desktop.Edge.Models;
using System.Threading;
using System.Threading.Tasks;
using ZitiDesktopEdge.Utility;
using System.ComponentModel;
using Newtonsoft.Json.Linq;
using Ziti.Desktop.Edge.Utils;
using ZitiDesktopEdge.ViewModels;
using System.Windows.Navigation;

namespace ZitiDesktopEdge {
    /// <summary>
    /// Interaction logic for MainMenu.xaml
    /// </summary>
    public partial class MainMenu : UserControl, INotifyPropertyChanged {
        private static readonly Logger logger = LogManager.GetCurrentClassLogger();

        public delegate void AttachementChanged(bool attached);
        public event AttachementChanged OnAttachmentChange;
        public delegate Task<bool> LogLevelChanged(string level);
        public event LogLevelChanged OnLogLevelChanged;
        public delegate void Detched(MouseButtonEventArgs e);
        public event Detched OnDetach;
        public delegate void ShowBlurb(string message);
        public event ShowBlurb OnShowBlurb;
        public string menuState = "Main";
        // True while SaveSettingsButton_Click_Async is mid-flight. Each Set* IPC await returns
        // a service config-change event that fires policyViewModel.PropertyChanged, which would
        // otherwise call UpdateState() and re-render the panel with whatever the viewmodel has
        // at that instant (partially-applied state). Suppress the re-render until the save
        // completes, then run UpdateState() once.
        private bool _suppressPolicyVmReRender = false;
        public string LogLevel = "";
        private string appVersion = null;

        private ZDEWViewState state;
        private ManagedSettingsViewModel policyViewModel;
        private ProxySettingsViewModel proxyViewModel;

        public bool ShowUnexpectedFailure { get; set; }

        private bool _l2Enabled;
        public bool L2Enabled {
            get { return _l2Enabled; }
            set {
                _l2Enabled = value;
                if (!value) { UsePcap = false; }
                OnPropertyChanged(nameof(L2Enabled));
                OnPropertyChanged(nameof(IsPcapDropdownEnabled));
            }
        }

        // Only relevant when L2Enabled is true. Controls whether a PcapInterface is sent to the tunneler.
        private bool _usePcap;
        public bool UsePcap {
            get { return _usePcap; }
            set {
                _usePcap = value;
                if (!value) { SelectedPcapInterface = null; }
                OnPropertyChanged(nameof(UsePcap));
                OnPropertyChanged(nameof(IsPcapDropdownEnabled));
            }
        }

        public bool IsPcapDropdownEnabled {
            get { return L2Enabled && UsePcap; }
        }

        public ObservableCollection<string> PcapInterfaces { get; } = new ObservableCollection<string>();

        private string _selectedPcapInterface;
        public string SelectedPcapInterface {
            get { return _selectedPcapInterface; }
            set { _selectedPcapInterface = value; OnPropertyChanged(nameof(SelectedPcapInterface)); }
        }

        public event PropertyChangedEventHandler PropertyChanged;
        protected void OnPropertyChanged(string propertyName) {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        private void ResetDeferCheckbox() {
            DeferToRestartCheckbox.IsChecked = false;
            DeferToRestartCheckbox.IsEnabled = true;
            ForceUpdate.Content = "Update Now";
        }

        private void SetDeferCheckboxStaged() {
            DeferToRestartCheckbox.IsChecked = true;
            DeferToRestartCheckbox.IsEnabled = false;
            ForceUpdate.Content = "Update on Restart";
        }

        public void ShowUpdateAvailable() {
            if (policyViewModel.AutomaticUpdatesDisabled) {
                // Policy has disabled automatic updates — hide all update UI and suppress tray badge/alert.
                // state.UpdateAvailable is intentionally NOT cleared so the UI restores automatically
                // when policy is removed (state.AutomaticUpdatesDisabled gates the badge in SetNotifyIcon).
                ForceUpdate.Visibility = Visibility.Collapsed;
                TriggerUpdateButton.Visibility = Visibility.Collapsed;
                DeferToRestartCheckbox.Visibility = Visibility.Collapsed;
                CheckForUpdateStatus.Visibility = Visibility.Collapsed;
                UpdateTimeLeft.Visibility = Visibility.Collapsed;
                MainWindow?.RefreshNotifyIcon();
                SetAutomaticUpgradesState();
                return;
            }

            if (state.UpdateAvailable) {
                // Checkbox is only shown when the user has a free choice —
                // if DeferInstallToRestart is locked by policy, the service already handles deferral.
                ForceUpdate.Visibility = Visibility.Visible;
                TriggerUpdateButton.Visibility = Visibility.Visible;
                DeferToRestartCheckbox.Visibility = state.DeferInstallToRestartLocked ? Visibility.Collapsed : Visibility.Visible;
                if (!state.StagingDownloadPending && !state.DeferToRestartPending) {
                    ResetDeferCheckbox();
                }
                MainWindow?.RefreshNotifyIcon();  // restore badge + AlertCanvas if they were suppressed
            }

            if (state.StagingDownloadPending) {
                SetDeferCheckboxStaged();
                CheckForUpdateStatus.Content = "Downloading update for next restart...";
                CheckForUpdateStatus.Visibility = Visibility.Visible;
                UpdateTimeLeft.Content = "Downloading update for next restart...";
                UpdateTimeLeft.Visibility = Visibility.Visible;
                SetAutomaticUpgradesState();
                return;
            }

            if (state.DeferToRestartPending) {
                SetDeferCheckboxStaged();
                CheckForUpdateStatus.Content = "Update staged for next restart";
                CheckForUpdateStatus.Visibility = Visibility.Visible;
                UpdateTimeLeft.Content = "Update staged for next restart";
                UpdateTimeLeft.Visibility = Visibility.Visible;
                SetAutomaticUpgradesState();
                return;
            }

            if (state.DeferredInstallPending) {
                CheckForUpdateStatus.Content = "Update scheduled for maintenance window";
                CheckForUpdateStatus.Visibility = Visibility.Visible;
                UpdateTimeLeft.Content = "Update scheduled for maintenance window";
                UpdateTimeLeft.Visibility = Visibility.Visible;
                SetAutomaticUpgradesState();
                return;
            }

            if (state.PendingUpdate.TimeLeft > 0) {
                UpdateTimeLeft.Content = $"Automatic update to {state.PendingUpdate.Version} will occur on or after {state.PendingUpdate.InstallTime.ToString("g")}";
                UpdateTimeLeft.Visibility = Visibility.Visible;
                // Matches the monitor's DoUpdateCheck reply, which races this notification to set the same label.
                CheckForUpdateStatus.Content = $"An update is available: {state.PendingUpdate.Version}";
                CheckForUpdateStatus.Visibility = Visibility.Visible;
            }
            SetAutomaticUpgradesState();
        }

        internal MainWindow MainWindow { get; set; }

        public MainMenu() {
            InitializeComponent();
            this.DataContext = this;
            Application.Current.MainWindow.Title = "Ziti Desktop Edge";
            state = (ZDEWViewState)Application.Current.Properties["ZDEWViewState"];
            policyViewModel = (ManagedSettingsViewModel)Application.Current.Properties["ManagedSettingsViewModel"];
            proxyViewModel = (ProxySettingsViewModel)Application.Current.Properties["ProxySettingsViewModel"];
            ProxyManagedBanner.DataContext = proxyViewModel;
            ConfigProxy.DataContext = proxyViewModel;
            ProxyEditFields.DataContext = proxyViewModel;
            proxyViewModel.PropertyChanged += CopyProxyPasswordToBox;
            proxyViewModel.OnShowBlurb += message => this.OnShowBlurb?.Invoke(message);
            policyViewModel.PropertyChanged += (s, e) => {
                if (menuState == "ConfigureAutomaticUpgrades" && !_suppressPolicyVmReRender) {
                    Dispatcher.Invoke(UpdateState);
                }
            };

            // PopulateHourCombos / PopulateFrequencyAndDayCombos are now owned by the
            // MaintenanceWindowControl's constructor; no init wiring needed here.
            AutomaticUpgradesToggle.OnToggled += AutomaticUpgradesToggle_OnToggled;

            try {
                ShowUnexpectedFailure = bool.Parse(ConfigurationManager.AppSettings.Get("ShowUnexpectedFailure"));
            } catch {
                //if we can't parse the config - leave it as false...
                ShowUnexpectedFailure = false; //setting it here in case anyone changes the default above
            }

            appVersion = Assembly.GetExecutingAssembly().GetName().Version.ToString();
        }

        private void HideMenu(object sender, MouseButtonEventArgs e) {
            menuState = "Menu";
            UpdateState();
            MainMenuArea.Visibility = Visibility.Collapsed;
        }
        private void Window_MouseDown(object sender, MouseButtonEventArgs e) {
            OnDetach(e);
        }

        private void CloseApp(object sender, MouseButtonEventArgs e) {
            Application.Current.Shutdown();
        }

        private void ShowAbout(object sender, MouseButtonEventArgs e) {
            menuState = "About";
            UpdateState();
        }

        private void ShowWelcomeFromMenu(object sender, MouseButtonEventArgs e) {
            // Close the main menu first so the welcome screen has the foreground to itself.
            this.Visibility = Visibility.Collapsed;
            MainWindow?.ShowWelcomeScreen();
        }

        private void ShowAdvanced(object sender, MouseButtonEventArgs e) {
            menuState = "Advanced";
            UpdateState();
        }
        private void ShowIdentities(object sender, MouseButtonEventArgs e) {
            menuState = "Identities";
            UpdateState();
        }
        private void ShowConfig(object sender, MouseButtonEventArgs e) {
            menuState = "Config";
            UpdateState();
        }
        private void ShowLogs(object sender, MouseButtonEventArgs e) {
            menuState = "Logs";
            UpdateState();
        }
        private void ShowUILogs(object sender, MouseButtonEventArgs e) {
            menuState = "UILogs";
            UpdateState();
        }
        private void ShowReleaseStreamMenuAction(object sender, MouseButtonEventArgs e) {
            logger.Warn("this is ShowReleaseStreamMenuAction at warn");
            logger.Info("this is ShowReleaseStreamMenuAction at info");
            logger.Debug("this is ShowReleaseStreamMenuAction at debug");
            logger.Trace("this is ShowReleaseStreamMenuAction at trace");
            menuState = "SetReleaseStream";
            UpdateState();
        }

        private void ShowAutomaticUpgradesMenuAction(object sender, MouseButtonEventArgs e) {
            menuState = "ConfigureAutomaticUpgrades";
            UpdateState();
        }

        async private void AutomaticUpgradesToggle_OnToggled(bool enabled) {
            if (policyViewModel.AutomaticUpgradesPolicyControlled) {
                MainWindow.ShowError("Managed by your organization", "Automatic upgrade settings are controlled by your organization and cannot be changed.");
                // Revert visual state since the change is rejected.
                AutomaticUpgradesToggle.OnToggled -= AutomaticUpgradesToggle_OnToggled;
                AutomaticUpgradesToggle.Enabled   = !enabled;
                AutomaticUpgradesToggle.OnToggled += AutomaticUpgradesToggle_OnToggled;
                return;
            }
            bool disableAutomaticUpgrades = !enabled;
            var monitorClient = (MonitorClient)Application.Current.Properties["MonitorClient"];
            try {
                SvcResponse r = await monitorClient.SetAutomaticUpgradeDisabledAsync(disableAutomaticUpgrades);
                if (r.Code != 0) {
                    logger.Error(r?.Error);
                } else {
                    AutomaticUpgradesToggleLabel.Content = enabled ? "ENABLED" : "DISABLED";
                    ApplyUpgradesDetailsDimming(policyViewModel.AutomaticUpgradesPolicyControlled, disableAutomaticUpgrades);
                    this.OnShowBlurb?.Invoke("Automatic upgrades " + AutomaticUpgradesToggleLabel.Content);
                }
            } catch (MonitorServiceException) {
                MainWindow.ShowError("Could Not Set Automatic Update", "The monitor service is offline");
            } catch (Exception ex) {
                logger.Error("unexpected error when setting automatic upgrade enabled", ex);
            }
        }

        private void checkResponse(SvcResponse r, string titleOnErr, string msgOnErr) {
            if (r == null) {
                MainWindow.ShowError(titleOnErr, msgOnErr);
            } else {
                logger.Info(r?.ToString());
            }
        }

        private void SetLogLevel(object sender, MouseButtonEventArgs e) {
            menuState = "LogLevel";
            UpdateState();
        }

        private void UpdateState() {
            double h = this.ActualHeight - 100.00;
            if (h > 0) {
                IdListScrollView.Height = h;
            }
            IdListScrollView.Visibility = Visibility.Collapsed;
            MainItems.Visibility = Visibility.Collapsed;
            AboutItems.Visibility = Visibility.Collapsed;
            MainItemsButton.Visibility = Visibility.Collapsed;
            AboutItemsArea.Visibility = Visibility.Collapsed;
            BackArrow.Visibility = Visibility.Collapsed;
            AdvancedItems.Visibility = Visibility.Collapsed;
            LogsItems.Visibility = Visibility.Collapsed;
            ConfigItems.Visibility = Visibility.Collapsed;
            LogLevelItems.Visibility = Visibility.Collapsed;
            AutomaticUpgradesItems.Visibility = Visibility.Collapsed;
            Visibility visibilityFromUpdateAvail = state.UpdateAvailable && !policyViewModel.AutomaticUpdatesDisabled ? Visibility.Visible : Visibility.Collapsed;
            TriggerUpdateButton.Visibility = visibilityFromUpdateAvail;
            ForceUpdate.Visibility = visibilityFromUpdateAvail;
            DeferToRestartCheckbox.Visibility = visibilityFromUpdateAvail == Visibility.Visible && !state.DeferInstallToRestartLocked
                ? Visibility.Visible : Visibility.Collapsed;
            CheckForUpdateStatus.Visibility = visibilityFromUpdateAvail;

            if (menuState == "About") {
                MenuTitle.Content = "About";
                AboutItemsArea.Visibility = Visibility.Visible;
                AboutItems.Visibility = Visibility.Visible;
                BackArrow.Visibility = Visibility.Visible;

                string version = "";
                try {
                    TunnelStatus s = (TunnelStatus)Application.Current.Properties["CurrentTunnelStatus"];
                    version = $"{s.ServiceVersion.Version}";
                } catch (Exception e) {
                    logger.Warn(e, "Could not get service version/revision?");
                }

#if WIN32CRYPTO
                string crypto = "win32crypto";
#else
                string crypto = "openssl";
#endif

                // Interface Version
                VersionInfo.Content = $"App: {appVersion} Service: {version} {crypto}";

            } else if (menuState == "Advanced") {
                MenuTitle.Content = "Advanced Settings";
                AdvancedItems.Visibility = Visibility.Visible;
                BackArrow.Visibility = Visibility.Visible;
            } else if (menuState == "Logs") {
                MenuTitle.Content = "Advanced Settings";
                AdvancedItems.Visibility = Visibility.Visible;
                //string targetFile = NativeMethods.GetFinalPathName(MainWindow.ExpectedLogPathServices);
                string targetFile = MainWindow.ExpectedLogPathServices;

                OpenLogFile("service", targetFile);
                BackArrow.Visibility = Visibility.Visible;
            } else if (menuState == "UILogs") {
                MenuTitle.Content = "Advanced Settings";
                AdvancedItems.Visibility = Visibility.Visible;
                BackArrow.Visibility = Visibility.Visible;
                // UI log folder is provisioned by the monitor service. Clicking "application logs" after deleting the folder crashes the UI. See Issue #1029.
                if (!Directory.Exists(Path.GetDirectoryName(MainWindow.ExpectedLogPathUI))) {
                    logger.Error("UI log folder not found at {0}", MainWindow.ExpectedLogPathUI);
                    this.OnShowBlurb?.Invoke("No UI log folder found");
                    return;
                }
                OpenLogFile("UI", MainWindow.ExpectedLogPathUI);
            } else if (menuState == "LogLevel") {
                ResetLevels();

                MenuTitle.Content = "Set Log Level";
                LogLevelItems.Visibility = Visibility.Visible;
                BackArrow.Visibility = Visibility.Visible;
            } else if (menuState == "ConfigureAutomaticUpgrades") {
                MenuTitle.Content = "Automatic Upgrades";
                AutomaticUpgradesItems.Visibility = Visibility.Visible;
                BackArrow.Visibility = Visibility.Visible;

                if (!policyViewModel.IsMonitorConnected) {
                    // Service is offline — show the offline banner, hide all settings so stale
                    // values from the last connection are never displayed.
                    MonitorOfflineBanner.Visibility       = Visibility.Visible;
                    AutomaticUpgradesContent.Visibility   = Visibility.Collapsed;
                    return;
                }

                MonitorOfflineBanner.Visibility     = Visibility.Collapsed;
                AutomaticUpgradesContent.Visibility = Visibility.Visible;

                SetAutomaticUpgradesState();
                SetMaintenanceWindowState();

                bool policyControlled = policyViewModel.AutomaticUpgradesPolicyControlled;
                PolicyManagedBanner.Visibility = policyControlled ? Visibility.Visible : Visibility.Collapsed;

                AutomaticUpgradesHeading.Opacity         = policyControlled ? 0.3 : 1.0;
                AutomaticUpgradesToggle.IsEnabled        = !policyControlled;
                AutomaticUpgradesToggle.Opacity          = policyControlled ? 0.3 : 1.0;
                AutomaticUpgradesToggleLabel.Opacity     = policyControlled ? 0.3 : 1.0;
                ApplyUpgradesDetailsDimming(policyControlled, policyViewModel.AutomaticUpdatesDisabled);
            } else if (menuState == "Config") {
                MenuTitle.Content = "Tunnel Config";
                ConfigItems.Visibility = Visibility.Visible;
                BackArrow.Visibility = Visibility.Visible;

                ConfigPageSize.Value = ((Application.Current.Properties.Contains("ApiPageSize")) ? Application.Current.Properties["ApiPageSize"].ToString() : "25");
                ConfigIp.Value = Application.Current.Properties["ip"]?.ToString();
                ConfigSubnet.Value = Application.Current.Properties["subnet"]?.ToString();
                ConfigMtu.Value = Application.Current.Properties["mtu"]?.ToString();
                ConfigDns.Value = Application.Current.Properties["dns"]?.ToString();
                ConfigDnsEnabled.Value = Application.Current.Properties["dnsenabled"]?.ToString();
                ConfigL2Enabled.Value = ((Application.Current.Properties.Contains("L2Enabled")) ? Application.Current.Properties["L2Enabled"].ToString() : "False");
                string storedPcap = (Application.Current.Properties.Contains("PcapInterface")) ? Application.Current.Properties["PcapInterface"]?.ToString() : "";
                ConfigUsePcap.Value = (!string.IsNullOrEmpty(storedPcap)).ToString();
                ConfigPcapInterface.Value = storedPcap;
                bool dnsEnabled;
                if(Boolean.TryParse(Application.Current.Properties["dnsenabled"]?.ToString(), out dnsEnabled)) {
                    if (dnsEnabled) {
                        ConfigDnsEnabled.Visibility = Visibility.Visible;
                    } else {
                        // uncomment when we want to remove ConfigDnsEnabled.Visibility = Visibility.Collapsed;
                    }
                } else {
                    // uncomment when we want to remove ConfigDnsEnabled.Visibility = Visibility.Collapsed;
                }
            } else if (menuState == "Identities") {
                MenuTitle.Content = "Identities";
                IdListScrollView.Visibility = Visibility.Visible;
                BackArrow.Visibility = Visibility.Visible;
            } else {
                MenuTitle.Content = "Main Menu";
                MainItems.Visibility = Visibility.Visible;
                MainItemsButton.Visibility = Visibility.Visible;
            }

            // ShowUpdateAvailable();
        }

        private void OpenLogFile(string which, string logFile) {
            var whichRoot = Path.Combine(MainWindow.ExpectedLogPathRoot, which);
            try {
                string target = Native.NativeMethods.GetFinalPathName(logFile);
                if (File.Exists(target)) {
                    logger.Info("opening {0} logs at: {1}", which, target);
                    var p = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
                    if (p != null) {
                        logger.Info("showing {0} logs. file: {1}", which, target);
                    } else {
                        Process.Start(whichRoot);
                    }
                    return;
                } else {
                    logger.Warn("could not show {0} logs. file not found: {1}", which, target);
                }
            } catch {
            }
            Process.Start(whichRoot);
        }

        private void GoBack(object sender, MouseButtonEventArgs e) {
            if (menuState == "Config" || menuState == "LogLevel" || menuState == "UILogs" || menuState == "SetReleaseStream" || menuState == "ConfigureAutomaticUpgrades") {
                menuState = "Advanced";
            } else {
                menuState = "Menu";
            }
            UpdateState();
        }
        private void ShowPrivacy(object sender, MouseButtonEventArgs e) {
            Process.Start(new ProcessStartInfo("https://netfoundry.io/privacy") { UseShellExecute = true });
        }
        private void ShowTerms(object sender, MouseButtonEventArgs e) {
            Process.Start(new ProcessStartInfo("https://netfoundry.io/terms") { UseShellExecute = true });
        }

        async public void CollectFeedbackLogs(object sender, MouseButtonEventArgs e) {
            MonitorClient mc = (MonitorClient)Application.Current.Properties["MonitorClient"];
            if (mc != null && mc.IsServiceCapturingFeedback) {
                logger.Debug("Service still emitting CaptureFeedback heartbeats - previous capture not yet finished");
                await MainWindow.ShowBlurbAsync("Feedback in progress", "A previous feedback collection is still running.");
                return;
            }
            try {
                logger.Debug("Feedback collection started");

                string exeLocation = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                string logLocation = Path.Combine(exeLocation, "logs");
                string serviceLogsLocation = Path.Combine(logLocation, "service");

                MainWindow.ShowLoad("Collecting Information", "Please wait...");

                var dataClient = (DataClient)Application.Current.Properties["ServiceClient"];

                await dataClient.zitiDump(serviceLogsLocation);

                var monitorClient = (MonitorClient)Application.Current.Properties["MonitorClient"];
                MonitorServiceStatusEvent resp = await monitorClient.CaptureLogsAsync();
                if (resp == null) {
                    logger.Error("no response from monitorClient?");
                    MainWindow mw = (MainWindow)Application.Current.MainWindow;
                    mw?.ShowError("Error Collecting Feedback", "An error occurred while trying to gather feedback.\nIs the monitor service running?");
                    return;
                }
                string pathToLogs = resp.Message;
                logger.Info("Feedback collection completed at {0}: {1}", DateTime.Now, pathToLogs);
                string args = string.Format("/Select, \"{0}\"", pathToLogs);

                ProcessStartInfo pfi = new ProcessStartInfo("Explorer.exe", args);
                Process.Start(pfi);
            } catch (MonitorServiceException ex) {
                logger.Error("Feedback collection aborted: {0}", ex.Message);
                MainWindow.ShowError("Could Not Collect Feedback", ex.Message);
            } catch (Exception ex) {
                logger.Error(ex, "Feedback collection failed: {0}", ex.Message);
                MainWindow.ShowError("Could Not Collect Feedback", "The monitor service is offline");
            } finally {
                MainWindow.HideLoad();
            }
        }

        private void ShowSupport(object sender, MouseButtonEventArgs e) {
            Process.Start(new ProcessStartInfo("https://openziti.discourse.group/") { UseShellExecute = true });
        }

        private void DetachWindow(object sender, MouseButtonEventArgs e) {
            Application.Current.MainWindow.ShowInTaskbar = true;
            DetachButton.Visibility = Visibility.Collapsed;
            AttachButton.Visibility = Visibility.Visible;
            if (OnAttachmentChange != null) {
                OnAttachmentChange(false);
            }
            MainMenuArea.Visibility = Visibility.Collapsed;
        }

        public void Detach() {
            Application.Current.MainWindow.ShowInTaskbar = true;
            DetachButton.Visibility = Visibility.Collapsed;
            AttachButton.Visibility = Visibility.Visible;
        }
        public void Retach() {
            Application.Current.MainWindow.ShowInTaskbar = false;
            DetachButton.Visibility = Visibility.Visible;
            AttachButton.Visibility = Visibility.Collapsed;
        }
        private void RetachWindow(object sender, MouseButtonEventArgs e) {
            Application.Current.MainWindow.ShowInTaskbar = false;
            DetachButton.Visibility = Visibility.Visible;
            AttachButton.Visibility = Visibility.Collapsed;
            if (OnAttachmentChange != null) {
                OnAttachmentChange(true);
            }
        }

        private void ResetLevels() {
            if (this.LogLevel == "") this.LogLevel = "error";
            LogVerbose.IsSelected = false;
            LogDebug.IsSelected = false;
            LogInfo.IsSelected = false;
            LogError.IsSelected = false;
            LogWarn.IsSelected = false;
            LogTrace.IsSelected = false;
            if (this.LogLevel == "verbose") LogVerbose.IsSelected = true;
            else if (this.LogLevel == "debug") LogDebug.IsSelected = true;
            else if (this.LogLevel == "info") LogInfo.IsSelected = true;
            else if (this.LogLevel == "error") LogError.IsSelected = true;
            else if (this.LogLevel == "warn") LogWarn.IsSelected = true;
            else if (this.LogLevel == "trace") LogTrace.IsSelected = true;
        }

        async private void SetLevel(object sender, MouseButtonEventArgs e) {
            SubOptionItem item = (SubOptionItem)sender;
            if (OnLogLevelChanged != null) {
                if (await OnLogLevelChanged(item.Label.ToLower())) {
                    this.LogLevel = item.Label.ToLower();
                }
            }
            ResetLevels();
        }

        private void SetAutomaticUpgradesState() {
            bool enabled = !policyViewModel.AutomaticUpdatesDisabled;
            // Suspend the OnToggled handler while we set state from the policy / service event
            // so we don't echo the change back to the service as if it were a user click.
            AutomaticUpgradesToggle.OnToggled -= AutomaticUpgradesToggle_OnToggled;
            AutomaticUpgradesToggle.Enabled   = enabled;
            AutomaticUpgradesToggle.OnToggled += AutomaticUpgradesToggle_OnToggled;
            AutomaticUpgradesToggleLabel.Content = enabled ? "ENABLED" : "DISABLED";
            this.UpdateUrl.Text = policyViewModel.AutomaticUpdateURL ?? GithubAPI.ProdUrl;
        }

        private void ApplyUpgradesDetailsDimming(bool policyControlled, bool upgradesDisabled) {
            bool detailsEditable = !policyControlled && !upgradesDisabled;
            UpdateUrlHeading.Opacity    = detailsEditable ? 1.0 : 0.3;
            UpdateUrl.IsEnabled         = detailsEditable;
            UpdateUrl.Opacity           = detailsEditable ? 1.0 : 0.3;
            UpdateUrlWarning.Visibility = detailsEditable ? Visibility.Visible : Visibility.Collapsed;
            ResetUrlButton.Visibility   = detailsEditable ? Visibility.Visible : Visibility.Collapsed;
            CheckForUpdate.IsEnabled    = !upgradesDisabled;
            CheckForUpdate.Opacity      = upgradesDisabled ? 0.3 : 1.0;
            if (upgradesDisabled) {
                CheckForUpdateStatus.Visibility   = Visibility.Collapsed;
                TriggerUpdateButton.Visibility    = Visibility.Collapsed;
                DeferToRestartCheckbox.Visibility = Visibility.Collapsed;
                ForceUpdate.Visibility            = Visibility.Collapsed;
            }
            // MaintenanceWindowControl owns its own heading-dim + per-combo IsEnabled/opacity
            // logic from a single IsEditable flag (including the AnyTime checkbox's sub-rule).
            MaintenanceWindow.IsEditable  = detailsEditable;
            SaveSettingsButton.Visibility = detailsEditable ? Visibility.Visible : Visibility.Collapsed;
        }

        // Pushes the saved-state cadence values into the extracted MaintenanceWindowControl.
        // The control owns all combo lifecycle (populate, visibility, value-extraction) -- this
        // method just forwards what the view model has.
        private void SetMaintenanceWindowState() {
            MaintenanceWindow.ApplyFromState(
                windowStart: policyViewModel.MaintenanceWindowStart,
                windowEnd:   policyViewModel.MaintenanceWindowEnd,
                frequency:   policyViewModel.MaintenanceWindowFrequency,
                monthlyMode: policyViewModel.MaintenanceWindowMonthlyMode,
                dayOfWeek:   policyViewModel.MaintenanceWindowDayOfWeek,
                dayOfMonth:  policyViewModel.MaintenanceWindowDayOfMonth,
                monthlyOrdinal: policyViewModel.MaintenanceWindowMonthlyOrdinal);
        }

        async private void SaveSettingsButton_Click(object sender, MouseButtonEventArgs e) {
            await SaveSettingsButton_Click_Async();
        }

        async private Task SaveSettingsButton_Click_Async() {
            if (policyViewModel.AutomaticUpgradesPolicyControlled) {
                MainWindow.ShowError("Managed by your organization", "These settings are controlled by your organization and cannot be changed.");
                return;
            }
            // Block PropertyChanged-driven UpdateState() re-renders for the full save burst.
            // Each Set* IPC return event fires the viewmodel listener, and re-rendering with
            // partially-applied state flashes the panel. We re-enable + re-render once at end.
            _suppressPolicyVmReRender = true;
            try {
                MonitorClient monitorClient = (MonitorClient)Application.Current.Properties["MonitorClient"];

                string url = UpdateUrl.Text;
                SvcResponse urlResponse = await monitorClient.SetAutomaticUpgradeURLAsync(url);
                if (urlResponse != null && urlResponse.Code == (int)ErrorCodes.URL_INVALID) {
                    logger.Warn("update URL {0} rejected: {1}", url, urlResponse.Error);
                    await MainWindow.ShowBlurbAsync(urlResponse.Error, "", "error");
                    return;
                }
                if (urlResponse == null || urlResponse.Code != 0) {
                    logger.Error("SetAutomaticUpgradeURLAsync failed: {0}", urlResponse?.Error ?? "(null response)");
                    MainWindow.ShowError("Error Saving Settings", !string.IsNullOrEmpty(urlResponse?.Error) ? urlResponse.Error : "Could not set update URL.");
                    return;
                }
                state.AutomaticUpdateURL = url;

                var mwResult = await MaintenanceWindow.PersistAsync(monitorClient);
                if (!mwResult.Success) {
                    logger.Error("{0} failed: {1}", mwResult.FailedOperation, mwResult.ErrorMessage);
                    MainWindow.ShowError("Error Saving Settings", mwResult.ErrorMessage);
                    return;
                }
                state.MaintenanceWindowStart          = mwResult.StartHour;
                state.MaintenanceWindowEnd            = mwResult.EndHour;
                state.MaintenanceWindowFrequency      = mwResult.Frequency;
                state.MaintenanceWindowMonthlyMode    = mwResult.MonthlyMode;
                state.MaintenanceWindowDayOfWeek      = mwResult.DayOfWeek;
                state.MaintenanceWindowDayOfMonth     = mwResult.DayOfMonth;
                state.MaintenanceWindowMonthlyOrdinal = mwResult.MonthlyOrdinal;

                this.OnShowBlurb?.Invoke("Settings Saved.");
            } catch (MonitorServiceException) {
                MainWindow.ShowError("Could Not Save Settings", "The monitor service is offline");
            } catch (Exception ex) {
                logger.Error("unexpected error saving automatic upgrade settings", ex);
            } finally {
                // Always re-enable PropertyChanged-driven re-renders, even on error, so the
                // panel can't get stuck stale. Run one final UpdateState() so the panel
                // reflects whatever ended up in the viewmodel after the save burst settled.
                _suppressPolicyVmReRender = false;
                if (menuState == "ConfigureAutomaticUpgrades") {
                    UpdateState();
                }
            }
        }

        async private void CheckForUpdate_OnClick(object sender, MouseButtonEventArgs e) {
            logger.Info("checking for update...");
            CheckForUpdateStatus.Content = "Checking for updates...";
            await Task.Delay(1000);
            try {
                CheckForUpdate.IsEnabled = false;
                CheckForUpdateStatus.Visibility = Visibility.Visible;
                var monitorClient = (MonitorClient)Application.Current.Properties["MonitorClient"];
                var r = await monitorClient.DoUpdateCheck();
                checkResponse(r, "Error When Checking for Update", "An error occurred while trying check for update.");
                CheckForUpdateStatus.Content = r.Message;
                bool showUpdate = r.UpdateAvailable && !policyViewModel.AutomaticUpdatesDisabled;
                TriggerUpdateButton.Visibility = showUpdate ? Visibility.Visible : Visibility.Collapsed;
                ForceUpdate.Visibility         = showUpdate ? Visibility.Visible : Visibility.Collapsed;
            } catch (MonitorServiceException) {
                CheckForUpdateStatus.Content = "Monitor service is offline";
            } catch (Exception ex) {
                logger.Error(ex, "unexpected error in update check: {0}", ex.Message);
                CheckForUpdateStatus.Content = "Error checking for updates. See logs.";
            }
            CheckForUpdate.IsEnabled = true;
        }

        async private void TriggerUpdate_RoutedEventArgs_Click(object sender, RoutedEventArgs e) {
            Button src = null;
            if (sender is Button) {
                src = sender as Button;
            }
            try {
                CheckForUpdateStatus.Content = "Requesting automatic update...";
                var monitorClient = (MonitorClient)Application.Current.Properties["MonitorClient"];
                bool forceDefer = sender == ForceUpdate && DeferToRestartCheckbox.IsChecked == true;
                var r = await monitorClient.TriggerUpdate(forceDefer: forceDefer);
                if (r == null) {
                    CheckForUpdateStatus.Content = "Error requesting update.";
                    MainWindow.ShowError("Error When Triggering Update", "An error occurred while trying to trigger the update.");
                    if (src != null) src.IsEnabled = true;
                } else if (r.Message != null && r.Message == "Update scheduled for maintenance window") {
                    state.DeferredInstallPending = true;
                    CheckForUpdateStatus.Content = r.Message;
                    UpdateTimeLeft.Content = r.Message;
                    UpdateTimeLeft.Visibility = Visibility.Visible;
                    if (src != null) src.IsEnabled = true;
                } else if (r.Message != null && r.Message == "Downloading update for next restart...") {
                    state.StagingDownloadPending = true;
                    CheckForUpdateStatus.Content = r.Message;
                    CheckForUpdateStatus.Visibility = Visibility.Visible;
                    UpdateTimeLeft.Content = r.Message;
                    UpdateTimeLeft.Visibility = Visibility.Visible;
                    if (src != null) src.IsEnabled = true;
                } else {
                    this.OnShowBlurb?.Invoke("Update Requested");
                    if (src != null) src.Content = "Request Update Again";
                    UpdateTimeLeft.Content = "Update Requested at " + DateTime.Now;
                    TriggerUpdateButton.Visibility = Visibility.Collapsed;
                    logger.Info(r?.ToString());
                    menuState = "Menu";
                    UpdateState();
                    MainMenuArea.Visibility = Visibility.Collapsed;
                }
            } catch (Exception ex) {
                logger.Error(ex, "unexpected error in update check: {0}", ex.Message);
                MainWindow.ShowError("Error When Triggering Update", "An error occurred while trying to trigger the update.");
                if (src != null) src.IsEnabled = true;
            }
        }

        private void DeferToRestartCheckbox_Changed(object sender, RoutedEventArgs e) {
            bool deferred = DeferToRestartCheckbox.IsChecked == true;
            ForceUpdate.Content = deferred ? "Update on Restart" : "Update Now";
        }

        public void SetupIdList(ZitiIdentity[] ids) {
            IdListView.Children.Clear();
            for (int i = 0; i < ids.Length; i++) {
                MenuIdentityItem item = new MenuIdentityItem();
                item.HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
                item.Label = ids[i].Name;
                item.Identity = ids[i];
                item.ToggleSwitch.Enabled = ids[i].IsEnabled;
                IdListView.Children.Add(item);
            }
        }

        public void SetAppUpgradeAvailableText(string msg) {
            this.Dispatcher.Invoke(() => {
                VersionOlder.Content = msg;
                VersionNewer.Content = "";
                VersionOlder.Visibility = Visibility.Visible;
                VersionNewer.Visibility = Visibility.Collapsed;
            });
        }
        public void SetAppIsNewer(string msg) {
            this.Dispatcher.Invoke(() => {
                VersionNewer.Content = msg;
                VersionOlder.Content = "";
                VersionNewer.Visibility = Visibility.Visible;
                VersionOlder.Visibility = Visibility.Collapsed;
            });
        }

        public void Disconnected() {
#if PROCESS_STOPPED_ZITI_SERVICE
            ConfigItems.IsEnabled = false;
            ConfigItems.Opacity = 0.3;
            LogLevelItems.IsEnabled = false;
            LogLevelItems.Opacity = 0.3;
#if DEBUG
            logger.Warn("========================================");
            logger.Warn("PROCESS_STOPPED_ZITI_SERVICE is enabled. if the ziti service is running - editing advanced options will appear broken.");
            logger.Warn("========================================");
#endif
#endif
        }

        public void Connected() {
            ConfigItems.IsEnabled = true;
            ConfigItems.Opacity = 1.0;
            LogLevelItems.IsEnabled = true;
            LogLevelItems.Opacity = 1.0;
        }

        /// <summary>
        /// Save the config information to the properties and queue for update.
        /// </summary>
        async private void UpdateConfig() {
            if (L2Enabled && UsePcap && string.IsNullOrEmpty(SelectedPcapInterface)) {
                this.OnShowBlurb?.Invoke("Select a Pcap Interface");
                return;
            }
            string proxyInputError = proxyViewModel.InputError;
            if (proxyInputError != null) {
                this.OnShowBlurb?.Invoke(proxyInputError);
                return;
            }

            Properties.Settings.Default.Save();

            logger.Info("updating config...");
            DataClient client = (DataClient)Application.Current.Properties["ServiceClient"];
            try {
                ComboBoxItem selectedMask = (ComboBoxItem)ConfigMaskNew.SelectedValue;
                int prefixLength = Int32.Parse(selectedMask.Tag.ToString());
                bool addDns = Convert.ToBoolean(AddDnsNew.IsChecked);
                ConfigDnsEnabled.Value = addDns.ToString();
                CheckRange();
                int pageSize = Int32.Parse(ConfigePageSizeNew.Text);
                ConfigPageSize.Value = ConfigePageSizeNew.Text;

                ConfigL2Enabled.Value = L2Enabled.ToString();
                ConfigUsePcap.Value = (L2Enabled && UsePcap).ToString();
                string pcapInterface = (L2Enabled && UsePcap) ? SelectedPcapInterface ?? "" : "";
                ConfigPcapInterface.Value = pcapInterface;

                if (!await proxyViewModel.SaveIfChangedAsync()) {
                    return;
                }
                SvcResponse response = await client.UpdateInterfaceConfigAsync(ConfigIpNew.Text, prefixLength, addDns, pageSize, L2Enabled, pcapInterface);
                if (response.Code != 0) {
                    this.OnShowBlurb?.Invoke("Error: " + response.Error);
                    logger.Debug("ERROR: {0} : {1}", response.Message, response.Error);
                } else {
                    Application.Current.Properties["L2Enabled"] = L2Enabled;
                    Application.Current.Properties["PcapInterface"] = pcapInterface;
                    this.OnShowBlurb?.Invoke("Config Save, Please Restart Ziti to Update");
                    this.CloseEdit();
                }
                logger.Info("Got response from update interface config task : {0}", response);
            } catch (DataStructures.ServiceException se) {
                this.OnShowBlurb?.Invoke("Error: " + se.Message);
                logger.Error(se, "service exception in update check: {0}", se.Message);
            } catch (Exception ex) {
                this.OnShowBlurb?.Invoke("Error: " + ex.Message);
                logger.Error(ex, "unexpected error in update check: {0}", ex.Message);
            }
        }

        /// <summary>
        /// Save the frequency information to the properties and queue for update.
        /// </summary>
        async private void UpdateFrequency() {
            logger.Info("updating frequency...");
            DataClient client = (DataClient)Application.Current.Properties["ServiceClient"];
            try {
                var newFrequencyVar = Int32.Parse(Frequency.Text);

                var r = await client.NotificationFrequencyPayloadAsync(newFrequencyVar);
                if (r.Code != 0) {
                    this.OnShowBlurb?.Invoke("Error: " + r.Error);
                    logger.Debug("ERROR: {0} : {1}", r.Message, r.Error);
                } else {
                    this.OnShowBlurb?.Invoke("Frequency Saved");
                    this.CloseFrequency();
                }
                logger.Info("Got response from update frequency task : {0}", r);
            } catch (DataStructures.ServiceException se) {
                this.OnShowBlurb?.Invoke("Error: " + se.Message);
                logger.Error(se, "service exception in update frequency check: {0}", se.Message);
            } catch (Exception ex) {
                this.OnShowBlurb?.Invoke("Error: " + ex.Message);
                logger.Error(ex, "unexpected error in update frequency check: {0}", ex.Message);
            }
        }


        /// <summary>
        /// Show the Edit Modal and blur the background
        /// </summary>
        private void ShowEdit_Click(object sender, MouseButtonEventArgs e) {
            ConfigIpNew.Text = ConfigIp.Value;
            ConfigePageSizeNew.Text = ConfigPageSize.Value;
            CheckRange();
            for (int i = 0; i < ConfigMaskNew.Items.Count; i++) {
                ComboBoxItem item = (ComboBoxItem)ConfigMaskNew.Items.GetItemAt(i);
                if (item.Content.ToString().IndexOf(ConfigSubnet.Value) > 0) {
                    ConfigMaskNew.SelectedIndex = i;
                    break;
                }
            }
            if (Application.Current.Properties.Contains("dnsenabled")) {
                AddDnsNew.IsChecked = (bool)Application.Current.Properties["dnsenabled"];
                if (true == AddDnsNew.IsChecked) {
                    AddDnsNew.Visibility = Visibility.Visible;
                } else {
                    // uncomment when we want to remove AddDnsNew.Visibility = Visibility.Collapsed;
                }
            } else {
                // uncomment when we want to remove AddDnsNew.Visibility = Visibility.Collapsed;
            }

            if (Application.Current.Properties.Contains("L2Enabled")) {
                L2Enabled = (bool)Application.Current.Properties["L2Enabled"];
            } else {
                L2Enabled = false;
            }

            PcapInterfaces.Clear();
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .OrderBy(n => n.Name)) {
                PcapInterfaces.Add(nic.Name);
            }
            if (Application.Current.Properties.Contains("PcapInterface")) {
                string storedPcapInterface = Application.Current.Properties["PcapInterface"]?.ToString();
                SelectedPcapInterface = storedPcapInterface;
                UsePcap = !string.IsNullOrEmpty(storedPcapInterface);
            } else {
                UsePcap = false;
            }

            proxyViewModel.ResetFields();

            EditArea.Opacity = 0;
            EditArea.Visibility = Visibility.Visible;
            EditArea.Margin = new Thickness(0, 0, 0, 0);
            EditArea.BeginAnimation(Grid.OpacityProperty, new DoubleAnimation(1, TimeSpan.FromSeconds(.3)));
            EditArea.BeginAnimation(Grid.MarginProperty, new ThicknessAnimation(new Thickness(30, 30, 30, 30), TimeSpan.FromSeconds(.3)));
            ShowModal();
        }

        /// <summary>
        /// Show the Frequency Modal and blur the background
        /// </summary>
        private void ShowFrequency() {
            Frequency.Text = "";
            FrequencyArea.Opacity = 0;
            FrequencyArea.Visibility = Visibility.Visible;
            FrequencyArea.Margin = new Thickness(0, 0, 0, 0);
            FrequencyArea.BeginAnimation(Grid.OpacityProperty, new DoubleAnimation(1, TimeSpan.FromSeconds(.3)));
            FrequencyArea.BeginAnimation(Grid.MarginProperty, new ThicknessAnimation(new Thickness(30, 30, 30, 30), TimeSpan.FromSeconds(.3)));
            ShowModal();
        }

        /// <summary>
        /// Hide the Edit Config
        /// </summary>
        private void CloseFrequency() {
            DoubleAnimation animation = new DoubleAnimation(0, TimeSpan.FromSeconds(.3));
            ThicknessAnimation animateThick = new ThicknessAnimation(new Thickness(0, 0, 0, 0), TimeSpan.FromSeconds(.3));
            animation.Completed += CloseFrequencyComplete;
            FrequencyArea.BeginAnimation(Grid.OpacityProperty, animation);
            FrequencyArea.BeginAnimation(Grid.MarginProperty, animateThick);
            HideModal();
        }

        /// <summary>
        /// Close the config window
        /// </summary>
        /// <param name="sender">The close button</param>
        /// <param name="e">The event arguments</param>
        private void CloseFrequencyComplete(object sender, EventArgs e) {
            FrequencyArea.Visibility = Visibility.Collapsed;
        }

        /// <summary>
        /// Hide the Edit Config
        /// </summary>
        private void CloseEdit() {
            DoubleAnimation animation = new DoubleAnimation(0, TimeSpan.FromSeconds(.3));
            ThicknessAnimation animateThick = new ThicknessAnimation(new Thickness(0, 0, 0, 0), TimeSpan.FromSeconds(.3));
            animation.Completed += CloseComplete;
            EditArea.BeginAnimation(Grid.OpacityProperty, animation);
            EditArea.BeginAnimation(Grid.MarginProperty, animateThick);
            HideModal();
        }

        /// <summary>
        /// Show the modal, aniimating opacity
        /// </summary>
        private void ShowModal() {
            ModalBg.Visibility = Visibility.Visible;
            ModalBg.Opacity = 0;
            DoubleAnimation animation = new DoubleAnimation(.8, TimeSpan.FromSeconds(.3));
            ModalBg.BeginAnimation(Grid.OpacityProperty, animation);
        }

        /// <summary>
        /// Close the config window
        /// </summary>
        /// <param name="sender">The close button</param>
        /// <param name="e">The event arguments</param>
        private void CloseComplete(object sender, EventArgs e) {
            EditArea.Visibility = Visibility.Collapsed;
        }

        /// <summary>
        /// Hide the modal animating the opacity
        /// </summary>
        private void HideModal() {
            DoubleAnimation animation = new DoubleAnimation(0, TimeSpan.FromSeconds(.3));
            animation.Completed += ModalHideComplete;
            ModalBg.BeginAnimation(Grid.OpacityProperty, animation);
        }

        /// <summary>
        /// When the animation completes, set the visibility to avoid UI object conflicts
        /// </summary>
        /// <param name="sender">The animation</param>
        /// <param name="e">The event</param>
        private void ModalHideComplete(object sender, EventArgs e) {
            ModalBg.Visibility = Visibility.Collapsed;
        }

        /// <summary>
        /// Close the config editor without saving
        /// </summary>
        /// <param name="sender">The image button</param>
        /// <param name="e">The click event</param>
        private void CloseEditConfig(object sender, MouseButtonEventArgs e) {
            CloseEdit();
        }

        private void SaveConfig_Click(object sender, MouseButtonEventArgs e) {
            this.UpdateConfig();
        }

        private void TestProxy_Click(object sender, MouseButtonEventArgs e) {
            proxyViewModel.TestCommand.Execute(null);
        }

        private void ProxyPassword_Changed(object sender, RoutedEventArgs e) {
            proxyViewModel.ProxyPassword = ProxyPasswordNew.Password;
        }

        /// <summary>
        /// PasswordBox.Password is not a dependency property, so it cannot bind to the view model.
        /// The compare ends the loop with ProxyPassword_Changed.
        /// </summary>
        private void CopyProxyPasswordToBox(object viewModel, PropertyChangedEventArgs args) {
            if (args.PropertyName != nameof(ProxySettingsViewModel.ProxyPassword)) {
                return;
            }
            if (ProxyPasswordNew.Password != proxyViewModel.ProxyPassword) {
                ProxyPasswordNew.Password = proxyViewModel.ProxyPassword;
            }
        }

        private void SaveFrequencyButton_OnClick(object sender, MouseButtonEventArgs e) {
            UpdateFrequency();
        }

        private void CloseFrequencyArea(object sender, MouseButtonEventArgs e) {
            CloseFrequency();
        }

        private void EditFreqButton_OnClick(object sender, MouseButtonEventArgs e) {
            ShowFrequency();
        }

        private void Frequency_KeyUp(object sender, KeyEventArgs e) {
            if (e.Key == Key.Return) {
                UpdateFrequency();
            }
        }

        private void ConfigePageSizeNew_KeyDown(object sender, KeyEventArgs e) {
        }

        private void ConfigePageSizeNew_LostFocus(object sender, RoutedEventArgs e) {
            CheckRange();
        }

        private void CheckRange() {
            int defaultVal = 250;
            string setVal = ConfigePageSizeNew.Text;
            int value = defaultVal;
            if (Int32.TryParse(ConfigePageSizeNew.Text, out value)) {
            }
            if (value < 10 || value > 500) value = defaultVal;
            ConfigePageSizeNew.Text = value.ToString();
        }

        private void ResetUrlButton_Click(object sender, RoutedEventArgs e) {
            if (policyViewModel.AutomaticUpgradesPolicyControlled) return;
            UpdateUrl.Text = GithubAPI.ProdUrl;
        }


        private void UpdateUrl_TextChanged(object sender, TextChangedEventArgs e) {
            logger.Info("url: {}", state.AutomaticUpdateURL);
        }

        private void Button_Click(object sender, RoutedEventArgs e) {
            logger.Info("sender name: {}", sender);

        }

        private void MainUI_PreviewMouseDown(object sender, MouseButtonEventArgs e) {
            UIUtils.ClickedControl = e.Source as UIElement;
        }

        private void Hyperlink_RequestNavigate(object sender, RequestNavigateEventArgs e) {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
            e.Handled = true;
        }
    }
}
