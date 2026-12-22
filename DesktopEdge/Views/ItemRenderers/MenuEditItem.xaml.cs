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
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using System.Windows.Shapes;

namespace ZitiDesktopEdge {
    /// <summary>
    /// Interaction logic for MenuItem.xaml
    /// </summary>
    public partial class MenuEditItem : UserControl {

        public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
            nameof(Label), typeof(string), typeof(MenuEditItem),
            new PropertyMetadata("", (d, e) => ((MenuEditItem)d).MainLabel.Text = (string)e.NewValue));

        public string Label {
            get {
                return (string)GetValue(LabelProperty);
            }
            set {
                SetValue(LabelProperty, value);
            }
        }
        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
            nameof(Value), typeof(string), typeof(MenuEditItem),
            new PropertyMetadata("", (d, e) => ((MenuEditItem)d).MainEdit.Text = (string)e.NewValue));

        public string Value {
            get {
                return MainEdit.Text;
            }
            set {
                MainEdit.Text = value;
            }
        }
        public bool IsLocked {
            get {
                return MainEdit.IsReadOnly;
            }
            set {
                MainEdit.IsReadOnly = value;
            }
        }

        public MenuEditItem() {
            InitializeComponent();
        }

        private void MainEdit_PreviewMouseUp(object sender, MouseButtonEventArgs e) {
            var textbox = (sender as TextBox);
            textbox.SelectAll();

        }
    }
}
