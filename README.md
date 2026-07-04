# NetSniffer

A minimal Fiddler-style HTTP/HTTPS traffic monitor built on WPF + Titanium.Web.Proxy.

## Architecture

```
NetSniffer.sln
├── NetSniffer.Core/              Class library — no UI dependencies
│   ├── Models/
│   │   ├── HttpSessionModel.cs   One captured request/response exchange
│   │   └── HeaderModel.cs        Single header name/value pair
│   └── Proxy/
│       ├── ProxyEngine.cs        Wraps Titanium.Web.Proxy, raises SessionStarted/SessionCompleted
│       └── CertificateManager.cs Installs/removes the self-signed root CA for HTTPS MITM
│
└── NetSniffer.App/               WPF UI (MVVM)
    ├── ViewModels/
    │   ├── MainViewModel.cs      Starts/stops capture, owns the session collection
    │   └── SessionViewModel.cs   Observable wrapper around HttpSessionModel for the grid
    ├── Views/
    │   ├── MainWindow.xaml       Toolbar + session DataGrid + tabbed detail pane
    │   └── MainWindow.xaml.cs
    ├── Converters/
    │   └── InverseBooleanConverter.cs
    └── app.manifest               Requests admin elevation
```

### How it works

1. **ProxyEngine** starts a local proxy (default port 8877) using Titanium.Web.Proxy.
2. On first run with "Decrypt HTTPS" checked, it generates a self-signed root CA
   and installs it into the current user's Trusted Root store (`CertificateManager`).
   This is why the app requires **Administrator** — both cert install and setting
   system-wide proxy settings (WinINET) need elevation.
3. `SetAsSystemHttpProxy` / `SetAsSystemHttpsProxy` point Windows (and anything using
   WinINET/WinHTTP — most browsers, .NET apps, etc.) at the local proxy automatically.
   Stopping capture calls `DisableAllSystemProxies` to restore normal settings.
4. Every request/response pair raises `BeforeRequest` / `BeforeResponse` events inside
   `ProxyEngine`, which are translated into `HttpSessionModel` and surfaced as
   `SessionStarted` / `SessionCompleted` events — the Core layer never references WPF.
5. `MainViewModel` subscribes to those events, marshals them onto the UI thread via
   `Dispatcher.BeginInvoke`, and adds/updates `SessionViewModel` entries in an
   `ObservableCollection` bound to the DataGrid.
6. Selecting a row shows request/response headers and bodies in the bottom tab control.

## Prerequisites

- Windows 10/11
- .NET 8 SDK (or bump `TargetFramework`/`TargetFramework` in both `.csproj` files to
  `net10.0` / `net10.0-windows` once you have that SDK installed — the code is otherwise
  unchanged)
- Visual Studio 2022 (or `dotnet build` from CLI)

## Build & run

```bash
cd NetSniffer
dotnet restore
dotnet build
```

Then run `NetSniffer.App` **as Administrator** (required for cert install + system proxy).
In Visual Studio, just F5 — the `app.manifest` will trigger the UAC prompt automatically.

1. Click **Start**. On first run, Windows will prompt to trust the new root certificate.
2. Browse normally — traffic from apps using system proxy settings will start appearing
   in the grid.
3. Click a row to inspect headers/body in the tabs below.
4. Click **Stop** before closing to restore original proxy settings and unhook the
   certificate trust (or just leave "Decrypt HTTPS" off if you only need plain HTTP
   visibility and want to skip the trust prompt).

## Where to go next

- **Composer tab**: add a request-builder panel (like Fiddler's Composer) using
  `HttpClient` directly, reusing `HeaderModel` for the editable header list.
- **Filtering/search**: add a `CollectionViewSource` over `Sessions` with a search box
  bound to a `Filter` predicate (host, status code, content-type).
- **Persistence**: serialize captured sessions (System.Text.Json) to support "Save
  Session Archive" / "Load Session Archive" like Fiddler's `.saz` files.
- **Process attribution**: Titanium.Web.Proxy exposes `e.HttpClient.ProcessId` on
  Windows — resolve it to a process name via `System.Diagnostics.Process.GetProcessById`
  to populate `HttpSessionModel.ProcessName`.
- **Timing breakdown**: Titanium exposes granular timing on `SessionEventArgs` you can
  capture for a waterfall-style timeline view.
