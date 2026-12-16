# RDP4me – remote PC support

**English** | [Slovensky](README.sk.md)

A single small `RDP4me.exe` (~60 kB) for Windows 10/11, no installation needed (it uses .NET Framework 4.8, which ships with Windows).
Inspired by AnyDesk / RustDesk: the client reads out their **permanent 7-digit ID**, the technician enters it, the client
**must approve the connection**, and the technician then gets **full control** (screen, mouse, keyboard including Win/Alt+Tab, clipboard).

The user interface is in Slovak.

## Download and running your own server

The prebuilt `RDP4me.exe` in [Releases](https://github.com/Mirekk1312/RDP4me/releases) is configured for the author's relay server
and is meant **only for the author's customers**. Anyone can run it as a client, but only technicians allowed on that server
can start a session.

**For your own use, run your own relay server** (see below) and build the exe with its address.
Releases are built automatically by GitHub Actions ([`.github/workflows/build.yml`](.github/workflows/build.yml))
and signed according to the [code signing policy](CODE_SIGNING_POLICY.md).

## How it works

```
 Client (RDP4me.exe) ──┐                   ┌── Technician (RDP4me.exe)
                       └──► relay server ◄─┘
                        (RDP4me.exe --server)
```

* Both computers connect **outbound** to the relay server, so no ports have to be opened on the client's or the technician's side.
* The technician ↔ client connection is **end-to-end encrypted** (ECDH P-256 + AES-256 + HMAC-SHA256). The server cannot see the content.
* Both sides see the same **6-digit verification code**. If the codes match, nobody is intercepting the connection.
* The **ID** is derived from the Windows `MachineGuid`, so it does not change after a restart or an application update
  (it only changes when Windows is reinstalled).

## 1. Relay server

On a computer with a public IP address (a VPS, or an office PC with a port forwarded on the router):

```
RDP4me.exe --server            (default port 21950)
RDP4me.exe --server 443        (a different port)
RDP4me.exe --server 21950 C:\rdp4me\technici.txt   (custom path to the technician list)
```

Allow incoming TCP connections on the chosen port in the firewall. To keep it running, we recommend Task Scheduler
(run at system startup). A Linux build for Docker is in `relay/` and `deploy/`.

### Who may control other PCs (technician list)

Without a technician file the server is open: anyone who knows a client's ID can start a session (the client still has to approve it).
To restrict the server to your own technicians, create a file `technici.txt` next to the exe
(in Docker `deploy/config/technici.txt`, mounted as `/config/technici.txt`):

```
# ID key note
1234567 0123456789abcdef0123456789abcdef Technician's laptop
```

The technician's key is never shown anywhere. When a technician who is not allowed tries to connect, the server rejects them
and writes the line `ODMIETNUTÝ technik <ID> kľúč <key>` ("rejected technician") to the log. Copy it from there into `technici.txt`.
Changes take effect immediately, without a restart. Clients who are only being controlled do not need to be on the list.

## 2. Building the exe with the server address

```
.\build.ps1 -Server myserver.example:21950
```

Output: `dist\RDP4me.exe`. Send it to your clients; the server address is built into it.
The server address can also be overridden without rebuilding: create `RDP4me.ini` next to the exe containing the line `server=address:port`.

## 3. Usage

**Client:** runs `RDP4me.exe` and reads out the number shown in the *Toto pracovisko* ("This workstation") section. When a technician
connects, a request appears with the verification code and *Povoliť / Odmietnuť* (Allow / Deny) buttons; after 60 s the request
is denied automatically. During a session a red bar with an **Ukončiť** (End) button is shown at the top of the screen.

**Technician:** runs `RDP4me.exe`, enters the client's ID, clicks *Pripojiť* (Connect) and checks the verification code with the client.
Every successful connection is added to the **Posledné pripojenia** (Recent connections) list, stored in `%APPDATA%\RDP4me\history.txt`.
A connection can be given a name (*Premenovať…* (Rename) or F2); double-click to reconnect, Del removes the entry.
The session window has *Celá obrazovka* (Full screen) and *Odpojiť* (Disconnect) buttons. While the session window is active,
all keys (including Win and Alt+Tab) go to the remote PC.

**Inactivity:** if the technician does not move the mouse or press a key for 10 minutes, the session ends automatically.
During the last minute a countdown is shown on the bar, and after disconnecting a message explains why.

## Limitations

* If the client does not run the application **as administrator** (link in the window footer), the technician cannot control
  windows running with administrator rights (installers, Task Manager, etc.).
* UAC prompts and the lock screen are not visible (they run on the Windows secure desktop). Ctrl+Alt+Del cannot be sent.
* Files are transferred only via the clipboard (Copy/Cut, then Paste on the other PC), up to 2 GB at a time. They are sent
  right after copying, so wait until the technician's bar shows they are ready. Cut does not delete the original file on the source PC.
* Only one instance may run on a PC.
* The technician's key is sent to the relay server unencrypted (the session itself is end-to-end encrypted). Someone eavesdropping
  on the network between the technician and the server could impersonate the technician. The client would still have to approve the session.

## Structure

| file | purpose |
|---|---|
| `src/RelayServer.cs` | relay server (`--server`) |
| `src/SecureChannel.cs` | encrypted channel, verification code |
| `src/HostSession.cs`, `ScreenCapturer.cs`, `Injector.cs` | client side: consent, screen capture (only changed tiles, as JPEG), input injection |
| `src/ViewerForm.cs` | technician window |
| `src/MainForm.cs`, `ConsentForm.cs` | main window, consent dialog, session bar |
| `src/Config.cs` | computer ID, server address |
| `src/History.cs` | technician's connection history |
| `relay/` | Linux build of the relay server for Docker |
| `deploy/` | `docker-compose.yml` for the relay and the download page, page content |
| `.github/workflows/build.yml`, `.signpath/` | automated build and signing |

## License

[MIT](LICENSE). Free code signing provided by [SignPath.io](https://about.signpath.io/), certificate by [SignPath Foundation](https://signpath.org/).
