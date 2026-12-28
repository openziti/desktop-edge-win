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

using System.ComponentModel;
using ZitiDesktopEdge.DataStructures;

namespace ZitiDesktopEdge.ViewModels {
    public class InterceptOnlyViewModel : INotifyPropertyChanged {
        private bool _isOn;
        private bool _isLocked;

        public event PropertyChangedEventHandler PropertyChanged;

        public bool IsOn {
            get { return _isOn; }
            set {
                _isOn = value;
                OnPropertyChanged(nameof(IsOn));
                OnPropertyChanged(nameof(BindString));
            }
        }

        public string BindString {
            get {
                if (_isOn) {
                    return "BIND (not hosted)";
                }
                return "Bind";
            }
        }

        public bool IsEditable => !_isLocked;

        public string ToolTip {
            get {
                if (_isLocked) {
                    return "Managed by your organization";
                }
                return null;
            }
        }

        public void Update(TunnelStatus status) {
            IsOn = status.InterceptOnly;
            _isLocked = status.InterceptOnlyLockedByPolicy;
            OnPropertyChanged(nameof(IsEditable));
            OnPropertyChanged(nameof(ToolTip));
        }

        private void OnPropertyChanged(string propertyName) {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
