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

The new proxy applies at once. You don't need to restart anything.

The modes:

- **None**: Connect directly, with no proxy.
- **Manual**: Use the proxy you enter here, for every user of this PC. You can also enter a whole URL in the host
  box, such as `http://alice:correct-horse@proxy.example.com:3128`. A login in the URL is saved by the tunnel
  service, applies before anyone signs in, and shows afterward as `http://alice:****@proxy.example.com:3128`.
- **System**: Use the proxy in each user's Windows proxy settings (**Settings > Network & internet > Proxy >
  Manual proxy setup**). This is for a PC whose users each get their proxy from Windows, often through Group Policy.
  A setup script (PAC file) or **Automatically detect settings** is not used. If Windows lists a proxy per protocol,
  the HTTPS one is used, else the HTTP one.

The fields:

- **Username** and **Password**: Your login for the proxy. Ziti Desktop Edge saves it in Windows Credential Manager
  under your Windows account, so other users of the PC don't get it. When you sign out, the tunnel service drops it,
  and identities disconnect until the next user's login arrives.
- **Test Proxy**: Opens a connection through the proxy to the controller of your first identity and shows the
  proxy's answer, such as `OK: connected to the controller`. You need at least one identity to test.

If the URL in the host box shows a saved password as `****` and you change the URL, type the password again.

## Proxy set by your organization

An administrator can set the proxy with the **Configure HTTP Proxy** Group Policy. The menu then shows **Proxy
managed by your organization**, and you can't change the mode, host or port. A policy can't set a proxy login, so you
still enter your own **Username** and **Password**. The registry values behind the policy are listed in
[`ZitiUpdateService/windows/gpo/README.md`](../../ZitiUpdateService/windows/gpo/README.md).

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

The tunnel service runs for the whole PC, but in **System** mode, and for a proxy that asks for a login, it uses the
proxy and login of the user at the console. When you sign out, it forgets yours and waits for the next user's Ziti
Desktop Edge to send theirs. Until then, no identity connects. After you switch back to your session or unlock it,
Ziti Desktop Edge sends your proxy and login again.

If **System** mode is set and your Windows settings have no proxy, your identities connect directly.
