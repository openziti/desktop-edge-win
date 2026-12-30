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
using System.Linq;
using NLog;
using Ziti.Desktop.Edge.Utils;
using ZitiDesktopEdge.Models;

namespace ZitiDesktopEdge.ViewModels {
    public class IdentityPolicyViewModel {
        public const string AddIdentityDisabledMessage = "Adding identities is managed by your organization.";

        private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

        private IdentityPolicy _policy = new IdentityPolicy { Networks = new List<ManagedNetwork>() };
        private string _lastPolicyLog;

        public List<ManagedNetwork> PendingNetworks { get; } = new List<ManagedNetwork>();

        public bool IsAddIdentityDisabled => _policy.DisableAddIdentity;

        public void Refresh(IEnumerable<ZitiIdentity> identities) {
            _policy = IdentityPolicyReader.Read();
            string policyLog = GetPolicyLog(_policy);
            if (policyLog != _lastPolicyLog) {
                Logger.Info(policyLog);
                _lastPolicyLog = policyLog;
            }

            List<ZitiIdentity> knownIdentities = identities.ToList();
            PendingNetworks.Clear();
            foreach (ManagedNetwork network in _policy.Networks) {
                if (!knownIdentities.Any(identity => IsOnNetwork(identity, network))) {
                    PendingNetworks.Add(network);
                }
            }
        }

        public ManagedNetwork GetNetwork(Uri controller) {
            return _policy.Networks.FirstOrDefault(network => network.IsController(controller));
        }

        public ZitiIdentity GetIdentity(ManagedNetwork network, IEnumerable<ZitiIdentity> identities) {
            return identities.FirstOrDefault(identity => IsOnNetwork(identity, network));
        }

        public bool IsRemoveIdentityDisabled(ZitiIdentity identity) {
            return _policy.DisableRemoveIdentity && _policy.Networks.Any(network => IsOnNetwork(identity, network));
        }

        private static bool IsOnNetwork(ZitiIdentity identity, ManagedNetwork network) {
            foreach (string controllerUrl in identity.ControllerUrls) {
                Uri controller;
                if (Uri.TryCreate(controllerUrl, UriKind.Absolute, out controller) && network.IsController(controller)) {
                    return true;
                }
            }
            return false;
        }

        private static string GetPolicyLog(IdentityPolicy policy) {
            List<string> parts = new List<string> { policy.Networks.Count + " networks" };
            if (policy.DisableAddIdentity) {
                parts.Add("adding turned off");
            }
            if (policy.DisableRemoveIdentity) {
                parts.Add("removing turned off");
            }
            return "Identity policy: " + string.Join(", ", parts);
        }
    }
}
