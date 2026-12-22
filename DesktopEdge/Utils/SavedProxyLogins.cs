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
using System.Net;
using System.Runtime.InteropServices;
using System.Text;

namespace Ziti.Desktop.Edge.Utils {
    /// <summary>
    /// The current user's proxy logins in Windows Credential Manager, one generic credential per proxy host and port.
    /// </summary>
    internal static class SavedProxyLogins {
        private const int CredTypeGeneric = 1;
        private const int CredPersistLocalMachine = 2;
        private const int ErrorNotFound = 1168;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct Credential {
            public int Flags;
            public int Type;
            public string TargetName;
            public string Comment;
            public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
            public int CredentialBlobSize;
            public IntPtr CredentialBlob;
            public int Persist;
            public int AttributeCount;
            public IntPtr Attributes;
            public string TargetAlias;
            public string UserName;
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CredReadW(string target, int type, int flags, out IntPtr credential);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CredWriteW(ref Credential credential, int flags);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CredDeleteW(string target, int type, int flags);

        [DllImport("advapi32.dll")]
        private static extern void CredFree(IntPtr buffer);

        private static string FormatTargetName(string host, int port) {
            return $"OpenZiti Desktop Edge proxy {host}:{port}";
        }

        /// <summary>The login saved for the proxy, or null when none is saved.</summary>
        internal static NetworkCredential ReadLogin(string host, int port) {
            if (!CredReadW(FormatTargetName(host, port), CredTypeGeneric, 0, out IntPtr credentialPtr)) {
                int error = Marshal.GetLastWin32Error();
                if (error == ErrorNotFound) {
                    return null;
                }
                throw new Win32Exception(error, $"CredRead of the login for proxy {host}:{port} failed");
            }
            try {
                Credential credential = Marshal.PtrToStructure<Credential>(credentialPtr);
                string password = "";
                if (credential.CredentialBlobSize > 0) {
                    password = Marshal.PtrToStringUni(credential.CredentialBlob, credential.CredentialBlobSize / 2);
                }
                return new NetworkCredential(credential.UserName, password);
            } finally {
                CredFree(credentialPtr);
            }
        }

        internal static void Save(string host, int port, NetworkCredential login) {
            byte[] passwordBytes = Encoding.Unicode.GetBytes(login.Password);
            IntPtr passwordPtr = Marshal.AllocCoTaskMem(Math.Max(passwordBytes.Length, 1));
            try {
                Marshal.Copy(passwordBytes, 0, passwordPtr, passwordBytes.Length);
                Credential credential = new Credential {
                    Type = CredTypeGeneric,
                    TargetName = FormatTargetName(host, port),
                    CredentialBlobSize = passwordBytes.Length,
                    CredentialBlob = passwordPtr,
                    Persist = CredPersistLocalMachine,
                    UserName = login.UserName,
                };
                if (!CredWriteW(ref credential, 0)) {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), $"CredWrite of the login for proxy {host}:{port} failed");
                }
            } finally {
                Marshal.FreeCoTaskMem(passwordPtr);
            }
        }

        /// <summary>Deletes the login saved for the proxy. Deleting a login that is not saved succeeds.</summary>
        internal static void Delete(string host, int port) {
            if (!CredDeleteW(FormatTargetName(host, port), CredTypeGeneric, 0)) {
                int error = Marshal.GetLastWin32Error();
                if (error != ErrorNotFound) {
                    throw new Win32Exception(error, $"CredDelete of the login for proxy {host}:{port} failed");
                }
            }
        }
    }
}
