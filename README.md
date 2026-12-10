# 🌍 S100Viewer Global

> **3D Globe & Curved S-101 Electronic Navigational Chart Viewer**  
> An offline Windows x64 desktop application combining **WPF 3D** and the **NEXORA Public C ABI** to project and query protected IHO S-101 charts directly onto a curved 3D globe.

[![Platform](https://img.shields.io/badge/Platform-Windows%20x64-0F4C81.svg)](#build-and-run)
[![Framework](https://img.shields.io/badge/Framework-.NET%208%20%7C%20C%23%20WPF%203D-1E56A0.svg)](#project-structure)
[![Engine](https://img.shields.io/badge/Engine-NEXORA%20Public%20C%20ABI-2563EB.svg)](#architecture-and-nexora-integration)
[![Standard](https://img.shields.io/badge/IHO%20Standard-S--101%20%7C%20S--100%20Part%2015-0D9488.svg)](#key-features)
[![Offline](https://img.shields.io/badge/Mode-100%25%20Offline%20Ready-334155.svg)](#satellite-imagery)

---

## 📌 Table of Contents
1. [Overview](#-overview)
2. [Architecture and NEXORA Integration](#-architecture-and-nexora-integration)
3. [Key Features](#-key-features)
4. [UI & Controls](#-ui--controls)
5. [Configuration (`S100Viewer-Global.settings`)](#-configuration-s100viewer-globalsettings)
6. [Project Structure](#-project-structure)
7. [Build and Run](#-build-and-run)
8. [Verification Commands](#-verification-commands)
9. [Satellite Imagery](#-satellite-imagery)

---

## 📖 Overview

**S100Viewer Global** brings International Hydrographic Organization (**IHO S-100 / S-101**) Electronic Navigational Charts (ENCs) onto a true **3D curved globe**, rather than limiting chart portrayal to a flat 2D viewport.

- **Dedicated 3D Globe Viewport**: Renders a deep-space starfield backdrop and local NASA Blue Marble satellite imagery (`5,400×2,700` instant boot → parallel background upgrade to `21,600×10,800`) with smooth orbit, tilt (`0°–65°`), and cursor-anchored zoom.
- **Curved S-101 PC/Lua Portrayal**: Maps official S-101 symbols, areas, lines, and soundings rendered by `NEXORA.dll` onto the 3D globe surface using `DataCoverage` alpha masking and an `nxScreenToGeo` inverse-projection mesh.
- **Full S-100 Part 15 Protection Support**: Validates IHO trust roots (`CRT`), `PERMIT.XML` / `PERMIT.SIGN`, and compatible OEM modules to automatically load protected multi-cell Exchange Sets and updates (`.001+`).

![S100Viewer Global Main Screen](assets/main_screen.jpg)

---

## ⚡ Architecture and NEXORA Integration

```mermaid
flowchart TD
    UI["WPF 3D UI · MainWindow (WindowChrome · White/Ocean-Blue)"] --> Globe["GlobeScene (3D Globe · Camera · Cursor-Anchored Zoom)"]
    UI --> Curved["CurvedChartBuilder (Parallel.For DataCoverage Masking · Curved Mesh)"]
    UI --> Query["EncLayerBuilder (Buoy Pixel Hit · Sounding Overlay)"]

    UI --> Session["NexoraChartSession (Dedicated STA Background Thread)"]
    Session --> ABI["NEXORA.dll Public C ABI (P/Invoke)"]

    subgraph NEXORA_Core["NEXORA Runtime (win-x64)"]
        ABI --> Part15["IHO S-100 Part 15 (Trust Root · Permit · OEM)"]
        ABI --> Cache["NEXORA.PreparedCache (.nxpc / .nxpr / .nxpd)"]
        ABI --> Render["S-101 FC/PC Lua Portrayal Engine & nxScreenToGeo"]
    end
```

### Key Architectural Highlights
- **Dedicated STA Thread Isolation (`NexoraChartSession`)**: Serializes `NEXORA.dll` initialization, cell selection, Part 15 verification, portrayal rendering, and feature queries on a dedicated STA thread to keep the WPF UI responsive.
- **Automatic DPI & Resolution Scaling (`ComputePatchRenderSpec`)**: Accounts for monitor DPI (`VisualTreeHelper.GetDpi`) to maintain 1:1 physical texel density with a 12% overscan margin on all sides. On ultrawide/4K fullscreen displays or window state transitions (minimize/restore/maximize), patch dimensions and `targetDisplayScale` are proportionally compensated so charts fill the viewport without edge gaps or blurring.
- **Dual-Layer Caching**:
  - **NEXORA Prepared Disk Cache**: Persists prepared cell artifacts (`.nxpc`/`.nxpr`/`.nxpd`) in `%LOCALAPPDATA%\S100Viewer-Global\NEXORA.PreparedCache` for fast warm restarts.
  - **Verified Coverage Cache (`_verifiedCoverageCache`)**: Reuses `DataCoverage` polygons when revisiting previously loaded sea areas, and switches display modes by re-rendering only the raster patch without a full Exchange reload.

---

## 🌟 Key Features

| Area | Details |
|---|---|
| **Curved S-101 Portrayal** | • `Parallel.For` `DataCoverage` alpha masking and `nxScreenToGeo` 3D curved surface alignment<br>• Automatic `ScaleBand`-aware cell switching (from `1:7,190,000` wide-area overview down to `1:5,000` harbor Level 6 `101KR006*` cells)<br>• Valid ENC areas fill seamlessly to viewport edges while unlicensed/no-data waters preserve the satellite backdrop |
| **Instant Display Mode Switching** | • Supports **DisplayBase (`0`)**, **StandardDisplay (`1`)**, and **OtherInformation (`2`)**<br>• Re-renders only the raster patch without reloading the Exchange Set, committing menu checkmarks on success and reverting cleanly on failure |
| **Part 15 Security** | • Integrates IHO trust root, `PERMIT.XML`/`PERMIT.SIGN`, and OEM DLL when `S101_protected=true`<br>• Clearly distinguishes authorization/OEM errors from empty-sea regions in the status bar |
| **Buoy & Sounding Inspection** | • Clicking the chart identifies the selected buoy (`dataset_id`, `source_feature_id`, coordinates)<br>• Queries `nxFindNearestSounding` within a `10 km` radius and displays observed depth, position, and distance |
| **Deep-Space UI & Loading Indicator** | • Deep-space radial backdrop with procedural starfield and a clean white/ocean-blue custom titlebar (`WindowChrome`)<br>• Bottom navigation bar displays an indeterminate `ProgressBar` while chart loading or raster updates are in progress |

---

## 🎮 UI & Controls

| Input / Menu | Action |
|---|---|
| **Left-Click Drag** | Orbit the 3D globe |
| **Right-Click Drag** / `Shift + Left Drag` | Tilt camera pitch (`0° – 65°`) |
| **Mouse Wheel** / Bottom-Right `+` · `−` | Cursor-anchored zoom in / out |
| **Left-Click on Chart** | Inspect buoy metadata and nearest observed sounding (`10 km` radius) |
| **Compass (`▲ N`)** / `Esc` | Reset tilt to `0°` (North-up) / Close active overlay cards and panels |
| **`해도 ▾` (Chart Menu)** | Toggle chart layer visibility, open Data Settings (switch mode / open unprotected `.000` cell) |
| **`보기 ▾` (View Menu)** | Reset tilt (`0°`), focus current cell bounds, switch Display Mode (`Base`/`Standard`/`Other`), adjust tilt, open Help |

---

## ⚙ Configuration (`S100Viewer-Global.settings`)

On first launch, `S100Viewer-Global.settings` is created next to the executable from `S100Viewer-Global.default.settings`. Relative paths are resolved against the settings file directory.

| Section | Key | Description |
|---|---|---|
| `[Viewer]` | `view_center_longitude`, `view_center_latitude` | Initial camera center longitude and latitude |
| `[Viewer]` | `globe_camera_distance`, `view_display_scale` | Initial camera distance (globe radii) or nominal display scale (`1:N` at 96 DPI) |
| `[Viewer]` | `display_mode` | SDK display mode (`0`: DisplayBase, `1`: StandardDisplay, `2`: OtherInformation) |
| `[Viewer]` | `prepared_cache_enabled`, `prepared_cache_maximum_mebibytes`, `prepared_cache_directory` | NEXORA prepared cache toggle, max size in MiB, and directory (default: `%LOCALAPPDATA%\S100Viewer-Global\NEXORA.PreparedCache`) |
| `[S101]` | `S101_feature_catalogue`, `S101_portrayal_catalogue`, `S101_chart` | S-101 FC/PC XML paths and unprotected single-cell `.000` path |
| `[S101]` | `S101_data_root`, `S101_update_data_root` | Base and Update Exchange Set root or `CATALOG.XML` paths |
| `[S101]` | `S101_permit`, `S101_permit_signature`, `part15_trust_root`, `S101_oem_module`, `S101_protected` | Part 15 Permit, signature, trust root, OEM DLL path, and protection flag |

> **Security Note**: Never commit permits, signatures, manufacturer keys, or protected ENC datasets (`.000`, etc.) to the repository or logs.

---

## 📁 Project Structure

```text
S100Viewer-Global/
├── assets/
│   └── main_screen.jpg                     # README showcase screenshot
├── src/
│   ├── S100Viewer.Global.App/              # .NET 8 WPF 3D globe application
│   │   ├── Assets/                         # NASA Blue Marble textures & app icon
│   │   ├── MainWindow.xaml(.cs)            # Custom titlebar, starfield, UI/inspection/reload logic
│   │   ├── GlobeScene.cs                   # 3D sphere mesh, camera, coordinate transforms
│   │   ├── CurvedChartBuilder.cs           # DataCoverage masking & curved chart mesh builder
│   │   ├── EncLayerBuilder.cs              # Buoy pixel hit-testing & sounding overlays
│   │   └── GlobalSettings.cs               # INI-style settings & default cache directory
│   └── S100Viewer.Global.NexoraInterop/    # NEXORA public C ABI P/Invoke wrapper
│       ├── NexoraNative.cs                 # Native C ABI structs & delegates
│       ├── NexoraChartSession.cs           # Dedicated STA-thread SDK session manager
│       └── S101ChartQueryParser.cs         # SDK JSON feature & DataCoverage parser
└── S100Viewer-Global.sln
```

---

## 🛠 Build and Run

Only standard `bin/Debug` and `bin/Release` output folders are used.

```powershell
# Build and run Release x64
dotnet build .\S100Viewer-Global.sln -c Release -p:Platform=x64
dotnet run --project .\src\S100Viewer.Global.App -c Release -p:Platform=x64
```

- Requires Release x64 `NEXORA.dll`, `lua51.dll`, and `zlib1.dll` in `runtime/nexora/win-x64/` next to `src/S100Viewer.Global.App/bin/Release/net8.0-windows/S100Viewer.Global.App.exe`.
- Target machines must have a compatible **Visual C++ / MFC x64 Runtime** installed.

---

## 🧪 Verification Commands

```powershell
$exe = (Resolve-Path -LiteralPath '.\src\S100Viewer.Global.App\bin\Release\net8.0-windows\S100Viewer.Global.App.exe').Path
$cfg = (Resolve-Path -LiteralPath '.\src\S100Viewer.Global.App\bin\Release\net8.0-windows\S100Viewer-Global.settings').Path

# 1. Protected Korea ENC smoke (wide mode 0/1/2 switching & Busan Harbor 1:5,000 Level 6 auto-load)
[System.Diagnostics.Process]::Start($exe, "--smoke-stage55 `"$cfg`"").WaitForExit()

# 2. Zoom/coverage/cache regression smokes & first-frame benchmark
[System.Diagnostics.Process]::Start($exe, "--smoke-stage51 `"$cfg`"").WaitForExit()
[System.Diagnostics.Process]::Start($exe, "--smoke-stage52 `"$cfg`"").WaitForExit()
[System.Diagnostics.Process]::Start($exe, "--smoke-stage53 `"$cfg`"").WaitForExit()
[System.Diagnostics.Process]::Start($exe, "--smoke-stage54 `"$cfg`"").WaitForExit()
[System.Diagnostics.Process]::Start($exe, "--bench-stage52-first `"$cfg`"").WaitForExit()
```

---

## 🛰 Satellite Imagery

Includes NASA Earth Observatory Blue Marble Next Generation (`world.200408.3x21600x10800.jpg`, `world.200407.3x5400x2700.jpg`).  
[NASA Source Catalog](https://science.nasa.gov/earth/earth-observatory/blue-marble-next-generation/base-map/) · [NASA Media Usage Guidelines](https://www.nasa.gov/nasa-brand-center/images-and-media/)
