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
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using Microsoft.Win32;
using Newtonsoft.Json;
using NLog;
using ZitiDesktopEdge.Models;

namespace Ziti.Desktop.Edge.Utils {
    internal static class IdentityPolicyReader {
        private const string PolicyKey = @"SOFTWARE\Policies\NetFoundry\Ziti Desktop Edge for Windows\ziti-edge-tunnel";

        private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

        internal class EnrollmentJwt {
            [JsonProperty("iss")]
            public string Issuer { get; set; }

            [JsonProperty("em")]
            public string EnrollmentMethod { get; set; }
        }

        internal static IdentityPolicy Read() {
            using (RegistryKey machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)) {
                RegistryKey policyKey;
                try {
                    policyKey = machine.OpenSubKey(PolicyKey);
                } catch (SecurityException ex) {
                    // same as ZET: a policy key that cannot be read keeps both locks on
                    Logger.Warn(ex, "could not open policy key {0}, treating adding and removing as turned off", PolicyKey);
                    return new IdentityPolicy { DisableAddIdentity = true, DisableRemoveIdentity = true, Networks = new List<ManagedNetwork>() };
                }
                if (policyKey == null) {
                    return new IdentityPolicy { Networks = new List<ManagedNetwork>() };
                }
                using (policyKey) {
                    return new IdentityPolicy {
                        DisableAddIdentity = IsOn(policyKey, "DisableAddIdentity"),
                        DisableRemoveIdentity = IsOn(policyKey, "DisableRemoveIdentity"),
                        Networks = GetNetworks(policyKey),
                    };
                }
            }
        }

        // a value that is not a DWORD counts as on, so a mistake in the policy does not lift a lock
        private static bool IsOn(RegistryKey policyKey, string valueName) {
            object value = policyKey.GetValue(valueName);
            if (value == null) {
                return false;
            }
            if (value is int dword) {
                return dword != 0;
            }
            Logger.Warn("policy value {0} is a {1}, not a DWORD, treating it as on", valueName, value.GetType().Name);
            return true;
        }

        private static List<ManagedNetwork> GetNetworks(RegistryKey policyKey) {
            List<ManagedNetwork> networks = new List<ManagedNetwork>();
            RegistryKey openedNetworksKey;
            try {
                openedNetworksKey = policyKey.OpenSubKey("Networks");
            } catch (SecurityException ex) {
                Logger.Warn(ex, "could not open policy key {0}\\Networks, no managed networks apply", PolicyKey);
                return networks;
            }
            using (RegistryKey networksKey = openedNetworksKey) {
                if (networksKey == null) {
                    return networks;
                }
                IEnumerable<string> names = networksKey.GetValueNames().OrderBy(name => name, StringComparer.OrdinalIgnoreCase);
                foreach (string name in names) {
                    RegistryValueKind kind;
                    try {
                        kind = networksKey.GetValueKind(name);
                    } catch (IOException ex) {
                        Logger.Warn(ex, "skipping managed network {0}: could not read its type", name);
                        continue;
                    }
                    if (kind != RegistryValueKind.String) {
                        Logger.Warn("skipping managed network {0}: type {1}, expected REG_SZ", name, kind);
                        continue;
                    }
                    string text = networksKey.GetValue(name) as string;
                    if (text == null) {
                        Logger.Warn("skipping managed network {0}: deleted or retyped while reading", name);
                        continue;
                    }
                    ManagedNetwork network = GetNetwork(name, text.Trim());
                    if (network == null) {
                        continue;
                    }
                    ManagedNetwork earlier = networks.FirstOrDefault(entry => entry.IsController(network.Controller));
                    if (earlier != null) {
                        Logger.Warn("skipping managed network {0}: managed network {1} already names controller {2}",
                            name, earlier.Name, network.Controller);
                        continue;
                    }
                    networks.Add(network);
                }
            }
            return networks;
        }

        private static ManagedNetwork GetNetwork(string name, string value) {
            if (value.StartsWith("ziti://", StringComparison.OrdinalIgnoreCase)) {
                EnrollmentLink link = EnrollmentLinkReader.GetEnrollmentLink(value);
                if (link == null) {
                    Logger.Warn("skipping managed network {0}: not a valid ziti://enroll link", name);
                    return null;
                }
                return new ManagedNetwork { Name = name, Controller = link.Controller, Link = link };
            }
            Uri controller = GetNetworkJwtController(value);
            if (controller == null) {
                Logger.Warn("skipping managed network {0}: neither a ziti://enroll link nor a network JWT", name);
                return null;
            }
            return new ManagedNetwork { Name = name, Controller = controller };
        }

        // a one-time token JWT gives null: it cannot be shared by every device the policy reaches
        private static Uri GetNetworkJwtController(string jwt) {
            EnrollmentJwt enrollmentJwt = GetEnrollmentJwt(jwt);
            if (enrollmentJwt == null || enrollmentJwt.EnrollmentMethod != "network") {
                return null;
            }
            Uri controller = GetIssuer(enrollmentJwt);
            if (controller == null || controller.Scheme != Uri.UriSchemeHttps) {
                return null;
            }
            return controller;
        }

        internal static Uri GetIssuer(EnrollmentJwt enrollmentJwt) {
            Uri issuer;
            if (enrollmentJwt == null || !Uri.TryCreate(enrollmentJwt.Issuer, UriKind.Absolute, out issuer)) {
                return null;
            }
            return issuer;
        }

        internal static EnrollmentJwt GetEnrollmentJwt(string jwt) {
            string[] parts = jwt.Trim().Split('.');
            if (parts.Length != 3) {
                return null;
            }
            try {
                return JsonConvert.DeserializeObject<EnrollmentJwt>(Encoding.UTF8.GetString(DecodeBase64Url(parts[1])));
            } catch (FormatException ex) {
                Logger.Debug(ex, "JWT payload is not base64url");
                return null;
            } catch (JsonException ex) {
                Logger.Debug(ex, "JWT payload is not JSON");
                return null;
            }
        }

        private static byte[] DecodeBase64Url(string base64Url) {
            string base64 = base64Url.Replace('-', '+').Replace('_', '/');
            int padding = 4 - (base64.Length % 4);
            if (padding < 4) {
                base64 += new string('=', padding);
            }
            return Convert.FromBase64String(base64);
        }
    }
}
