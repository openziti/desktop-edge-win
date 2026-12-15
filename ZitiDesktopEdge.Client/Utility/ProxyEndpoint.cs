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
using System.Net;

namespace ZitiDesktopEdge.Utility {
    public static class ProxyEndpoint {
        public static string FormatUrl(string host, int port) {
            return "http://" + FormatHostAndPort(host, port);
        }

        public static string FormatUrlWithLogin(string host, int port, string username, string password) {
            string login = Uri.EscapeDataString(username);
            if (password.Length > 0) {
                login += ":" + Uri.EscapeDataString(password);
            }
            return $"http://{login}@{FormatHostAndPort(host, port)}";
        }

        public static string StripPassword(string url) {
            UriBuilder withoutPassword = new UriBuilder(url) { Password = "" };
            return withoutPassword.Uri.ToString();
        }

        public static string ParseUsername(string url) {
            string login = new Uri(url).UserInfo;
            if (login.Length == 0) {
                return null;
            }
            return Uri.UnescapeDataString(login.Split(':')[0]);
        }

        public static string ParsePassword(string url) {
            string login = new Uri(url).UserInfo;
            int colon = login.IndexOf(':');
            if (colon < 0) {
                return "";
            }
            return Uri.UnescapeDataString(login.Substring(colon + 1));
        }

        /// <summary>ziti-edge-tunnel's status masks a saved password as four asterisks.</summary>
        public static bool HasMaskedPassword(string url) {
            return ParsePassword(url) == "****";
        }

        public static string StripLogin(string url) {
            Uri proxyUri = new Uri(url);
            return FormatUrl(proxyUri.Host, proxyUri.Port);
        }

        public static DnsEndPoint ParseEndpoint(string url) {
            Uri proxyUri = new Uri(url);
            return new DnsEndPoint(proxyUri.Host.Trim('[', ']'), proxyUri.Port);
        }

        private static string FormatHostAndPort(string host, int port) {
            if (Uri.CheckHostName(host) == UriHostNameType.IPv6) {
                return $"[{host.Trim('[', ']')}]:{port}";
            }
            return $"{host}:{port}";
        }
    }
}
