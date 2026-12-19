# Add-ons for Oracle Server Dashboard

> **Ελληνικά, σύντομα:** Ένα πρόσθετο είναι ένα `.zip` με ένα `addon.json` και ένα DLL. Προσθέτει δικές του σελίδες
> στο αριστερό μενού και μπορεί να τρέχει εντολές στον server, να ανοίγει τούνελ προς υπηρεσίες που ακούν μόνο
> στον server (π.χ. ένα admin API), να διαβάζει/γράφει αρχεία και να στέλνει ειδοποιήσεις. Εγκατάσταση από
> ⋯ → **Πρόσθετα…** → **Εγκατάσταση από αρχείο…**. Οι λεπτομέρειες για όποιον φτιάχνει πρόσθετα είναι παρακάτω (στα Αγγλικά).

This document is everything needed to write an add-on. The sample in [`samples/HelloAddon`](../samples/HelloAddon)
is a complete, working add-on to copy from.

## What an add-on can do

An add-on is a .NET 10 Windows Forms class library. The app loads it at start-up and gives it an `IAddonHost`.
Through the host it can:

| Need | API |
|---|---|
| Show its own screens | `CreatePages()` returns `AddonPage`s: each is a menu entry under **ΠΡΟΣΘΕΤΑ** plus any WinForms `Control` |
| Run shell commands on the server | `RunAsync`, `RunStreamingAsync` (live output), `Quote` |
| Talk to a service that listens only on the server (admin API, game server control port, database) | `CreateHttpClientAsync(port)` or `OpenTunnelAsync(port)`: an SSH tunnel, nothing opened to the internet |
| Read / write / upload / download files | `ListFilesAsync`, `ReadTextAsync`, `WriteTextAsync`, `UploadFileAsync`, `DownloadFileAsync` … |
| Remember settings and tokens | `GetSetting` / `SetSetting`, `GetSecret` / `SetSecret` (encrypted for the Windows user), `SaveSettings` |
| Tell the user something happened | `Notify` (Ειδοποιήσεις page + Windows notification) |
| React to connect / disconnect | `ConnectionChanged` event, `IsConnected`, `Server`, `ConnectionToken` |

All server access goes through the connection the user already opened in the app, with the user's own login on the
server (e.g. `ubuntu`). The add-on never sees the SSH key or password.

Anything that isn't on the server (a public web API, Firebase, GitHub) can be called directly with a normal
`HttpClient`; the tunnel is only for services bound to `127.0.0.1` on the server.

## Project setup

1. Create a class library for `net10.0-windows` with Windows Forms (C# or VB.NET both work).
2. Reference the SDK, **without copying it** into the add-on. Either the project from this repo:

   ```xml
   <ProjectReference Include="..\Oracle-Server-Dashboard\OracleServerDashboard.Addons\OracleServerDashboard.Addons.vbproj">
     <Private>false</Private>
   </ProjectReference>
   ```

   or the DLL attached to every release (`OracleServerDashboard.Addons.dll`, with `.xml` docs next to it):

   ```xml
   <Reference Include="OracleServerDashboard.Addons">
     <HintPath>lib\OracleServerDashboard.Addons.dll</HintPath>
     <Private>false</Private>
   </Reference>
   ```

3. Add `addon.json` (below) and copy it to the output.

C# project example:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0-windows</TargetFramework>
    <UseWindowsForms>true</UseWindowsForms>
    <Nullable>enable</Nullable>
    <AssemblyName>WsCommand</AssemblyName>
  </PropertyGroup>
  <ItemGroup>
    <Reference Include="OracleServerDashboard.Addons">
      <HintPath>lib\OracleServerDashboard.Addons.dll</HintPath>
      <Private>false</Private>
    </Reference>
    <None Update="addon.json" CopyToOutputDirectory="PreserveNewest" />
  </ItemGroup>
</Project>
```

NuGet packages the add-on uses are fine: their DLLs go in the zip next to the add-on DLL. Don't ship
`OracleServerDashboard.Addons.dll` (the installer drops it anyway) and don't reference SSH.NET: use the host.

## addon.json

```json
{
  "id": "ws-command",
  "name": "WS Command",
  "version": "1.0.0",
  "author": "polemarxos",
  "description": "Control of the game server.",
  "entry": "WsCommand.dll",
  "sdk": 1,
  "minAppVersion": "1.4.0",
  "update": {
    "repo": "polemarxos/Oracle-Server-Dashboard-Addons",
    "asset": "WsCommand.zip",
    "tagPrefix": "ws-command-"
  }
}
```

| Field | Rules |
|---|---|
| `id` | lower-case letters, digits and `-`, 2–41 chars. Folder name, settings file name; never change it. |
| `name` | shown in the menu and the add-on list |
| `version` | `major.minor.patch` |
| `entry` | file name of the DLL that contains the `IAddon` class (no folders) |
| `sdk` | API version the add-on was built for: `AddonSdk.Version` (currently **1**) |
| `minAppVersion` | optional; the app refuses to load the add-on if it is older |
| `update` | optional; where new versions are published, see [Automatic updates](#automatic-updates). Apps before 1.5.0 ignore it. |

## The add-on class

Exactly one public, non-abstract class in the entry DLL implements `IAddon`, with a public parameterless constructor.

```csharp
using OracleServerDashboard.Addons;

public sealed class WsCommandAddon : IAddon
{
    IAddonHost host = null!;

    public void Initialize(IAddonHost host) => this.host = host;   // once, at start-up, UI thread

    public IEnumerable<AddonPage> CreatePages()                       // once, right after Initialize
    {
        var page = new AddonPage("WS Command", new MainPage(host), Theme.IcoServices, "Έλεγχος του game server.");
        return new[] { page };
    }

    public void Shutdown() { /* stop timers */ }                       // when the app closes
}
```

`AddonPage(title, content, glyph, subtitle)`:

- `content` is any `Control` (usually a `UserControl`). It fills the page under the app's title and subtitle.
- `glyph` is a character from *Segoe Fluent Icons / Segoe MDL2 Assets*; `Theme` has constants (`IcoPuzzle`, `IcoServices`, `IcoCommand`, `IcoFolder`, `IcoBell`, `IcoChip`, `IcoPlay`, `IcoStop`, `IcoRefresh`, …).
- `page.Shown` (an `Action`) runs every time the user opens the page — a good place to refresh.

Several pages per add-on are fine (e.g. *Agora · Apps*, *Agora · News*).

## The host (`IAddonHost`)

### Connection

```csharp
host.IsConnected            // a server is connected
host.Server                 // Name, Host, Port, User — or null
host.ConnectionChanged += (s, e) => Refresh();   // raised on the UI thread
host.ConnectionToken        // cancelled at disconnect; pass it to long work
```

Server methods throw `InvalidOperationException` when nothing is connected, and `OperationCanceledException`
when the user disconnects mid-call.

### Commands

```csharp
var r = await host.RunAsync("systemctl is-active ws-server", timeoutSeconds: 30);
if (r.Success) status.Text = r.Output.Trim();            // r.ExitCode, r.Output (stdout), r.Error (stderr)

await host.RunAsync("sudo -n systemctl restart " + host.Quote("ws-server.service"));

int code = await host.RunStreamingAsync("journalctl -u ws-server -f -n 50",
    chunk => BeginInvoke(() => log.AppendText(chunk)),   // background thread → marshal to the UI
    cts.Token);                                            // cancel to stop a never-ending command
```

- Each call runs in its own shell: `cd` does not carry over between calls.
- No terminal is attached: programs that need one (`nano`, `top`) won't work; `sudo` must be passwordless (`sudo -n` fails fast instead of hanging). Oracle's `ubuntu`/`opc` users have passwordless sudo.
- Always pass user input through `host.Quote(...)`.

### Services on the server (admin APIs)

If the game server or the Agora hub has an HTTP admin endpoint on `127.0.0.1:PORT`:

```csharp
using var http = await host.CreateHttpClientAsync(8080);           // BaseAddress = http://127.0.0.1:<local>/
http.DefaultRequestHeaders.Authorization = new("Bearer", host.GetSecret("adminToken"));
var players = await http.GetFromJsonAsync<Player[]>("api/players");
await http.PostAsJsonAsync("api/broadcast", new { text = "Restart in 5 minutes" });
```

`OpenTunnelAsync(port, remoteHost)` gives just the local port, for non-HTTP protocols (WebSocket, MQTT, a database
driver: connect it to `127.0.0.1:<returned port>`). `remoteHost` is as seen from the server, so another machine on
the server's private network is reachable too. Tunnels are reused per target and closed at disconnect.

### Files

```csharp
var cfg = await host.ReadTextAsync("/home/ubuntu/ws/config.json");
await host.WriteTextAsync("/home/ubuntu/ws/config.json", newJson);
var files = await host.ListFilesAsync("/home/ubuntu/ws/saves");
await host.UploadFileAsync(@"C:\build\server.zip", "/home/ubuntu/ws/server.zip", new Progress<long>(b => bar.Value = ...));
await host.DownloadFileAsync("/var/log/ws.log", @"C:\Temp\ws.log");
```

Files are read and written as the connected user. For root-owned paths, upload to the home folder and move with
`RunAsync("sudo -n mv ...")`.

### Settings and secrets

```csharp
host.SetSetting("port", "8080");
host.SetSecret("adminToken", token);     // DPAPI-encrypted for the current Windows user
host.SaveSettings();                     // nothing is written to disk before this
var port = int.Parse(host.GetSetting("port", "8080")!);
```

Stored in `%AppData%\OracleServerDashboard\addon-settings\<id>.json`. Settings are per add-on, not per server; prefix
keys with `host.Server.Host` if they differ between servers. Write only when the user saves something (the user
cares about SSD wear: no settings writes on a timer).

### Notifications and navigation

```csharp
host.Notify("Game server", "The server stopped.", isProblem: true);   // safe from any thread
host.ShowPage(myPage);                                                  // bring a page of this add-on to the front
```

## Look and feel

Use the SDK's `Theme` so pages match the app (light grey background, white cards, one blue accent):

```csharp
BackColor = Theme.Back; Font = Theme.UiFont;
var card = new Card { Dock = DockStyle.Fill };                         // white rounded panel
var start = Theme.MakeButton("Εκκίνηση", Theme.ButtonKind.Primary, Theme.IcoPlay);
var refresh = Theme.IconButton(Theme.IcoRefresh, "Ανανέωση");          // icon-only, name in the tooltip
Theme.StyleList(listView);                                             // flat list, full-row select
```

Colours: `Theme.Text`, `Theme.Muted`, `Theme.Accent`, `Theme.Danger`, `Theme.Success`, `Theme.Warning`, `Theme.Border`,
`Theme.Surface`, `Theme.ConsoleBack` / `ConsoleText`. Fonts: `UiFont`, `UiFontBold`, `TitleFont`, `MonoFont`.

Guidelines: Greek UI text like the rest of the app; keep toolbars short (secondary actions as icon buttons) so
nothing is cut at the default window size (1200 × 780); confirm destructive actions; never freeze the UI thread —
`await` the host methods.

## Threading and errors

- `Initialize`, `CreatePages`, `Shutdown`, `ConnectionChanged` and `page.Shown` run on the UI thread.
- Awaiting host methods from UI code is safe (continuations come back to the UI thread).
- `RunStreamingAsync` output callbacks run on a background thread: use `BeginInvoke`.
- An exception from a button handler shows a message ("Σφάλμα στο πρόσθετο …") and the app keeps running.
  An exception in `Initialize`/`CreatePages` disables the add-on for that run and is shown in the add-on list.
  Exceptions on your own background threads can still close the app: catch them.

## Packaging

The zip holds `addon.json` and the DLL(s), at its root or inside one folder:

```
WsCommand.zip
├── addon.json
├── WsCommand.dll
└── (any NuGet dependency DLLs)
```

PowerShell:

```powershell
dotnet build -c Release
Compress-Archive bin\Release\net10.0-windows\addon.json, bin\Release\net10.0-windows\*.dll -DestinationPath WsCommand.zip -Force
```

Releases of the add-on can be GitHub releases of its own repo; attach the zip.

## Automatic updates

Add an `update` object to `addon.json` and the dashboard keeps the add-on up to date by itself — the add-on needs
no code for it:

| Field | Meaning |
|---|---|
| `repo` | GitHub repository `owner/name` whose **releases** carry the add-on zip. Public or private. |
| `asset` | file name of the zip in each release, e.g. `WsCommand.zip` |
| `tagPrefix` | the release tag is prefix + version, e.g. `ws-command-1.2.0`. Lets one repository hold several add-ons. Use `""` for plain `1.2.0` / `v1.2.0` tags. |

How it works (Oracle Server Dashboard 1.5.0+):

1. At start-up, and with **Έλεγχος ενημερώσεων** in ⋯ → Πρόσθετα…, the app reads the repository's releases
   (one request per repository), keeps the tags that start with `tagPrefix`, ignores drafts and pre-releases, and
   picks the highest version above the installed one.
2. If there is one, it appears in Ειδοποιήσεις and in the add-on list ("Νέα έκδοση x.y.z"); **Ενημέρωση** installs it.
3. Before installing, the zip must match a SHA-256: from the release's `SHA256SUMS.txt` (which must list the zip)
   and/or GitHub's own digest of the file; if both exist they must agree. Then its `addon.json` must have the same
   `id`, exactly the version of the tag, and be compatible with the app.
4. A running add-on is replaced at the next start (the app offers to restart).

So each release of the add-on needs: tag `<prefix><version>` (same version as `addon.json`), the zip, and
preferably `SHA256SUMS.txt` with a line `<sha256>  <zip name>` (what `sha256sum` writes).

### Private repositories

GitHub hides private repositories from requests without a login, so the user saves a **GitHub token** once:
⋯ → Πρόσθετα… → **Κλειδί GitHub…**. Recommended token: *fine-grained*, *Only select repositories* (the add-ons'
repositories), permission *Contents: Read-only*, nothing else. It is stored encrypted (DPAPI) in
`%AppData%\OracleServerDashboard\addons.json` and sent only to `api.github.com`: files are fetched through the
release-asset API (`Accept: application/octet-stream`), and GitHub's redirect to its download host doesn't carry the
token. Without a token, a private repository shows "ιδιωτικό repo: χρειάζεται κλειδί GitHub"; with a token that
can't see the repository, "το κλειδί GitHub δεν έχει πρόσβαση". When the token expires, save a new one.

## Installing, updating, removing

⋯ → **Πρόσθετα…**:

- **Εγκατάσταση από αρχείο…** shows name, version, author, description and the zip's SHA-256, then unpacks it to
  `addons\<id>\` next to the app. Installing a zip with the same `id` updates it.
- **Απενεργοποίηση / Ενεργοποίηση**, **Αφαίρεση**, **Φάκελος**.
- Changes apply after a restart (the app offers it). Loaded DLLs can't be replaced while running, so updates and
  removals of a running add-on are finished at the next start.

Each add-on loads in its own `AssemblyLoadContext`: its own dependency versions don't clash with other add-ons.

## Security

Add-ons are ordinary .NET code with the same rights as the app and full use of the user's server connection. The
install dialog says so. Only install add-ons you built or trust. Never log or `Notify` secrets.

## Versioning of the API

`AddonSdk.Version` goes up only when something existing changes in a way that breaks add-ons. New members can be
added within the same version; an add-on that uses them should set `minAppVersion` to the app version that added them.

| SDK | App | Notes |
|---|---|---|
| 1 | 1.4.0 | First version |
| 1 | 1.5.0 | `update` in addon.json (automatic updates, private repos with a token). No API change. |

## Checklist for a new add-on

1. `addon.json` with a unique `id`, `"sdk": 1`, `"minAppVersion": "1.4.0"`.
2. One `IAddon` class; pages built in `CreatePages`; no server calls in the constructor.
3. Buttons disabled while `!host.IsConnected`; refresh on `ConnectionChanged`.
4. Long work takes `host.ConnectionToken` (or a linked token) and can be cancelled.
5. Secrets in `SetSecret`; `SaveSettings` only on user action.
6. Build, zip, install through ⋯ → Πρόσθετα…, restart, test connected and disconnected.
