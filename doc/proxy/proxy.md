# HTTP proxy

Ziti Desktop Edge for Windows can reach the OpenZiti controller and edge routers through an HTTP proxy, for networks
that only let traffic out through one. The tunnel service, `ziti-edge-tunnel`, makes those connections, and its
[proxy documentation](https://github.com/openziti/ziti-tunnel-sdk-c/blob/main/docs/proxy.md) covers the commands
and events behind this page.

## Set the proxy

To set the proxy:

1. Open the main menu and click **Tunnel Config**.
2. Select a mode in **HTTP Proxy**.
3. For **Manual**, enter the proxy host and port. If the proxy asks for a login, enter **Username** and **Password**.
4. Click **Test Proxy** to check that the proxy reaches your controller.
5. Click **Save**.

The new proxy applies to the next connection. You don't need to restart anything. The tunnel service saves the
proxy for every user of the PC, and uses it from startup, before anyone signs in.

The modes:

- **None**: Connect directly, with no proxy.
- **Manual**: Use the proxy host and port you enter here, with your own **Username** and **Password** if the proxy
  asks for a login. One login saved for every user of the PC is possible but not recommended: the tunnel service's
  `config.json` holds its password in plain text. Use it only where identities must connect after a restart, with
  nobody signed in to send a login. For it, enter a whole URL in the host box, such as
  `http://alice:correct-horse@proxy.example.com:3128`. It shows afterward as
  `http://alice:****@proxy.example.com:3128`.
- **System**: Use the proxy in your Windows proxy settings (**Settings > Network & internet > Proxy > Manual proxy
  setup**), as they are when you click **Save**. Ziti Desktop Edge does not follow later changes. A setup
  script (PAC file) or **Automatically detect settings** is not used. If Windows lists a proxy per protocol, the
  HTTPS one is used, else the HTTP one.

If the tunnel service was started with a proxy of its own (its `-x` option or the `HTTP_PROXY` variable), it keeps
that proxy and refuses the one you save here.

The fields:

- **Username** and **Password**: Your login for the proxy. Ziti Desktop Edge saves it in Windows Credential Manager
  under your Windows account, so other users of the PC don't get it. Enter a login here or in the URL, not both.
- **Test Proxy**: Opens a connection through the proxy to the controller of your first identity and shows the
  proxy's answer, such as `OK: connected to the controller`. You need at least one identity to test.

If the URL in the host box shows a saved password as `****` and you change the URL, type the password again.

## Sign in to the proxy

When the proxy asks for a login and none is saved for your account, Ziti Desktop Edge shows a notification and the
**Proxy Login** screen in place of your identities. Enter your proxy username and password, and click **Save**. Your
identities connect once the proxy accepts the login, and Ziti Desktop Edge saves it for next time.

If the proxy refuses the login, the screen shows `Proxy sign-in failed: check your username and password.` Ziti
Desktop Edge does not send that login again, so enter the right one to continue.

Until a login is accepted, your identities stay disconnected, and adding an identity fails.

Saved logins are listed in **Credential Manager > Windows Credentials**, one per proxy, named
`OpenZiti Desktop Edge proxy <host>:<port>`. Remove one to make Ziti Desktop Edge ask again.

## Signing out and switching users

The tunnel service runs for the whole PC, so the proxy you save applies to every user. The proxy stays when you sign
out, switch users or disconnect from Remote Desktop. The login in **Username** and **Password** does not: the tunnel
service forgets it, and no identity connects until the next user's Ziti Desktop Edge sends their saved login. A user
with no saved login gets the **Proxy Login** screen. A proxy that needs no login keeps working. After you switch
back to your session, unlock it or reconnect over Remote Desktop, Ziti Desktop Edge sends your login if the tunnel
service still waits for one.

While your Windows settings have no proxy, picking **System** shows "No system proxy is set." and keeps the mode you
had. If you remove your Windows proxy while **System** is saved, pick **None** and **Save**.
