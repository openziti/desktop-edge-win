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
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using NLog;
using ZitiDesktopEdge.Utility;

namespace Ziti.Desktop.Edge.Utils {
    internal sealed class ProxyLookup {
        internal ProxyLookup(DnsEndPoint proxy, string errorText) {
            Proxy = proxy;
            ErrorText = errorText;
        }

        internal DnsEndPoint Proxy { get; }

        internal string ErrorText { get; }
    }

    internal static class SystemProxy {
        internal const string NoProxyText = "No system proxy is set.";

        private const int ErrorFileNotFound = 2;

        private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

        [StructLayout(LayoutKind.Sequential)]
        private struct WinHttpCurrentUserIEProxyConfig {
            public bool fAutoDetect;
            public IntPtr lpszAutoConfigUrl;
            public IntPtr lpszProxy;
            public IntPtr lpszProxyBypass;
        }

        [DllImport("winhttp.dll", SetLastError = true)]
        private static extern bool WinHttpGetIEProxyConfigForCurrentUser(ref WinHttpCurrentUserIEProxyConfig proxyConfig);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GlobalFree(IntPtr hMem);

        internal static ProxyLookup LookUpCurrentUserStaticProxy() {
            try {
                return new ProxyLookup(ReadCurrentUserStaticProxy(), null);
            } catch (Win32Exception ex) {
                Logger.Error(ex, "could not read the Windows proxy settings");
                return new ProxyLookup(null, "Error: " + ex.Message);
            } catch (FormatException ex) {
                Logger.Error(ex, "could not use the Windows proxy settings");
                return new ProxyLookup(null, "Error: " + ex.Message);
            }
        }

        /// <summary>
        /// The static proxy in the current user's Windows proxy settings, or null when none is set. A PAC script or
        /// automatic detection is not evaluated.
        /// </summary>
        private static DnsEndPoint ReadCurrentUserStaticProxy() {
            WinHttpCurrentUserIEProxyConfig proxyConfig = new WinHttpCurrentUserIEProxyConfig();
            if (!WinHttpGetIEProxyConfigForCurrentUser(ref proxyConfig)) {
                int error = Marshal.GetLastWin32Error();
                // the user has no Internet Explorer proxy settings at all
                if (error == ErrorFileNotFound) {
                    return null;
                }
                throw new Win32Exception(error, "WinHttpGetIEProxyConfigForCurrentUser failed");
            }
            try {
                string proxyList = Marshal.PtrToStringUni(proxyConfig.lpszProxy);
                if (string.IsNullOrWhiteSpace(proxyList)) {
                    return null;
                }
                // either one "host:port" for every protocol, or a per-protocol list like "http=a:80;https=b:443"
                string[] entries = proxyList.Split(new[] { ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                string address = entries.FirstOrDefault(e => e.StartsWith("https=", StringComparison.OrdinalIgnoreCase))
                    ?? entries.FirstOrDefault(e => e.StartsWith("http=", StringComparison.OrdinalIgnoreCase))
                    ?? entries.FirstOrDefault(e => !e.Contains("="));
                if (address == null) {
                    throw new FormatException($"the system proxy setting '{proxyList}' has no HTTP or HTTPS proxy");
                }
                address = address.Substring(address.IndexOf('=') + 1);
                if (!address.Contains("://")) {
                    address = "http://" + address;
                }
                if (!Uri.TryCreate(address, UriKind.Absolute, out _)) {
                    throw new FormatException($"the system proxy setting '{proxyList}' has an unreadable address '{address}'");
                }
                return ProxyEndpoint.ParseEndpoint(address);
            } finally {
                GlobalFree(proxyConfig.lpszAutoConfigUrl);
                GlobalFree(proxyConfig.lpszProxy);
                GlobalFree(proxyConfig.lpszProxyBypass);
            }
        }
    }
}
