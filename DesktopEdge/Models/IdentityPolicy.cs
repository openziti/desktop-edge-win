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

namespace ZitiDesktopEdge.Models {
    public class ManagedNetwork {
        public string Name { get; set; }
        public Uri Controller { get; set; }
        // null when the policy gives a network JWT instead of a ziti://enroll link
        public EnrollmentLink Link { get; set; }

        public bool IsController(Uri controller) {
            return string.Equals(Controller.Host, controller.Host, StringComparison.OrdinalIgnoreCase)
                && Controller.Port == controller.Port;
        }
    }

    public class IdentityPolicy {
        public bool DisableAddIdentity { get; set; }
        public bool DisableRemoveIdentity { get; set; }
        public List<ManagedNetwork> Networks { get; set; }
    }
}
