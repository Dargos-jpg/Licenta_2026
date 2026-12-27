# WiFi Signal Optimizer

> **Network Audit Suite** — Desktop application for WiFi coverage analysis, router placement optimization, and network diagnostics.

Built as a Computer Science bachelor's thesis project at *Universitatea „Dunărea de Jos" din Galați* · **Grade: 10/10**

![Platform](https://img.shields.io/badge/platform-Windows-blue)
![.NET](https://img.shields.io/badge/.NET-10.0-purple)
![WPF](https://img.shields.io/badge/UI-WPF-informational)
![License](https://img.shields.io/badge/license-MIT-green)

---

## What it does

WiFi Signal Optimizer is a professional-grade desktop tool that helps you understand, visualize, and improve your home or office WiFi coverage:

- **Scan** all nearby WiFi networks in real time (signal strength, channel, SNR, band)
- **Map** your floor plan and mark measurement points throughout your space
- **Generate** a color-coded WiFi signal heatmap using IDW interpolation + physics-based raycasting
- **Find** the optimal router placement using Log-Distance Path Loss modeling + multi-criteria AI optimization
- **Locate** your current router from the survey measurements alone, or mark it on the plan and link it to its network (SSID, bands, WiFi standard)
- **Predict** the coverage before measuring anything: walls + router on the plan are enough; a few survey points calibrate the model
- **Diagnose** network health with ML-powered channel analysis (K-Means clustering)
- **Manage** your network with an interactive terminal (ping, tracert, adapter management, DNS control, and more)

---

## Screenshots

> *(add screenshots here)*

| Heatmap View | Optimized View | Doctor WiFi | Network Terminal |
|:---:|:---:|:---:|:---:|
| Signal coverage map | AI-optimal router position | K-Means channel analysis | Interactive network CLI |

---

## Features

### WiFi Heatmap
- Real-time WiFi scanning via Windows native API (`wlanapi.dll`) — every access point listed separately (BSSID), band detected from the real frequency (2.4 / 5 / 6 GHz)
- Interactive floor plan canvas — upload an image or draw from scratch on a grid
- Survey point placement: click anywhere on the map to record signal at that location
- **Physics-informed IDW** (v2.1): `weight = 1/(dist³ × exp(wallLoss/30))` — walls reduce both signal AND interpolation influence
- **Per-band attenuation** (v2.2): air loss 2.5 / 4.0 / 5.5 dB/m and wall loss 5 / 8 / 12 dB (2.4 / 5 / 6 GHz)
- Mesh / multi-AP networks: each point uses the strongest access point of the selected network
- Calibration: drag a line between two known points to set the pixel-per-meter scale
- Dead zone overlay: highlights areas below a configurable signal threshold

### Router Optimization (AI)
- Log-Distance Path Loss (LDPL) physical model, with default parameters per WiFi band:
  - 2.4 GHz (WiFi 4/5/6): range ~28m, path loss exponent 2.8
  - 5 GHz (WiFi 5/6): range ~18m, path loss exponent 3.3
  - 6 GHz (WiFi 6E/7): range ~10m, path loss exponent 3.7
  - WiFi 7 MLO (checkbox): simulates all 3 bands simultaneously, takes best signal per pixel
- **AI pipeline** (v2.2; step 2a in v2.9, step 0 in v2.10):
  0. **Check the measurements** (v2.10) — frozen readings (the same dBm several points in a row, cached by Windows) or a nearly flat signal are flagged as unreliable; the same router's other band (sibling BSSID) is used instead when its readings are good
  1. **Locate the current router** — the one marked on the map, or estimated from the measurements (v2.10: searched only inside the home outline)
  2. **Learn the environment** — least-squares fit of TX power **and** path loss exponent on the real measurements
  2a. **Local correction from the measurements** (v2.9) — where the calibrated model is off at a measured point (a closed door, a wardrobe, a wall missing from the sketch), half of that error is kept around the point (gaussian, σ = 1.5 m) for every simulated position, so the search no longer sees only the geometry of the home
  3. **Hierarchical Grid Search** on the calibrated model: coarse pass (40px step) → Top-8 candidates → fine pass (5px step, 60px radius)
- Multi-criteria scoring: minimum coverage (50%), signal uniformity (35%), position quality (15%; 5% when the measurement correction is active), evaluated on a 1 m grid over the same area as the coverage statistics (v2.9)
- **Customizable optimization** (v2.3), inspired by requirement-based WiFi design tools:
  - draw **priority zones** with a signal target per use case — Gaming / 4K streaming (≥ -60 dBm), video calls (≥ -67), browsing (≥ -70), smart home / IoT (≥ -75) — and an importance level
  - draw **ignored zones** (balcony, garage) and **forbidden zones** where the router cannot go (bathroom, outside)
  - with priority zones the score becomes: zones 40% + minimum signal 25% + uniformity 20% + position 15%
- **Top-5 explained positions** (v2.3): all recommendations are shown on the optimized map at once, next to the current router; click any router icon to see its heatmap, stats and the concrete reasons for the choice (per-zone signal vs. today, weakest point, distance to move, trade-off vs. option #1)
- **Practical constraints** (v2.4):
  - mark the **possible spots** where the router can really go (outlet, ethernet socket) — the AI then compares only those
  - set a **maximum relocation distance** (2 / 3 / 5 / 8 m) around the current router — every recommendation stays inside that circle
  - choose the **band to plan for** (Auto / 2.4 / 5 / 6 GHz): the model is calibrated on the measured band and the calibration is transferred to the chosen one
- **Multi-node mesh planning** (v2.5): choose 2 / 3 / 4 mesh nodes (optionally keeping the main router where it is) — the AI places the satellites with **Simulated Annealing**, scoring coverage (each client uses the strongest node) and the wireless **backhaul** between nodes; the plan is drawn with every link and its signal, and compared in dBm with the best single router
- **Router on the map linked to its network** (v2.10): placing the Router icon opens a dialog with the scanned networks grouped per device (one card for a dual-band router) and the WiFi standard (4 / 5 / 6 / 6E / 7, suggested from the bands); right-click edits the link, which is saved in the project
- **Prediction without survey points** (v2.10): with the walls drawn and the router marked, the coverage is simulated with the default band parameters (typical accuracy ±8 dB; 4.5 dB measured on a real apartment); 3–5 survey points calibrate it
- **Area of interest = the home** (v2.10): with walls drawn, scores and statistics cover the wall outline (plus any survey points outside it) instead of "survey points + 1 m"
- Before/After comparison on the same area and the same physical model: coverage percentages, average signal, uniformity score, walls crossed
- **PDF export** of the Before/After optimization report (v2.1)

### Doctor WiFi (ML)
- Channel interference analysis using logarithmic IEEE 802.11 model
- Adjacent channel interference for 2.4 GHz (ch±1 × 0.7, ch±2 × 0.3)
- K-Means clustering (ML.NET, k=3) classifying channels as: 🟢 Optimal / 🟡 Congested / 🔴 Critical
- Network health score (0–100) with classification: Excellent / Good / Acceptable / Poor / Critical
- Detected issues: overcrowded spectrum, hidden SSID, multi-AP roaming setup, marginal signal
- Smart recommendations: channel switch, band upgrade, router repositioning
- PDF report export with full analysis

### Network Terminal
An interactive command-line interface for network management — inspired by Cisco CLI style. Since v2.8 it lives in the bottom panel (Ctrl+`), next to the status log, so it can run while the map stays visible:

```
net ❯ help
net ❯ wifi list
net ❯ ping 8.8.8.8 -n 5
net ❯ adapter list
net ❯ dns flush
net ❯ gateway
net ❯ router open
```

**Available commands:** `ping`, `tracert`, `ipconfig`, `nslookup`, `netstat`, `arp`, `route`, `wifi`, `adapter`, `dns`, `gateway`, `router`, `whoami`, `hostname`, `sysinfo`  
**Features:** Tab autocomplete, ↑/↓ command history, live streaming output, Ctrl+C cancel, color-coded results

### VS Code–style workspace (v2.8)
- Custom title bar with menu (File / Edit / View / Network / Analysis / Help) and a command center that opens the **command palette** (Ctrl+Shift+P / F1)
- Activity bar + side bar views: Wi-Fi networks, Plan & tools, AI optimization, Project (Ctrl+B hides the side bar)
- Editor tabs: Map / Optimized map / WiFi Doctor (Ctrl+1/2/3), breadcrumbs with the active tool and network
- Bottom panel (Ctrl+J): Network Terminal and a timestamped status log
- Status bar with clickable network, survey points, mode, scale / calibration
- "Dark Modern" theme (VS Code default dark palette)

### Beginner's Guide (Wizard)
Step-by-step guide for first-time users: Scan → Load Plan → Calibrate → Draw Walls → Mark Locations → Generate Heatmap → Optimize Router

---

## Tech Stack

| Layer | Technology |
|-------|-----------|
| UI Framework | WPF (Windows Presentation Foundation) |
| Runtime | .NET 10 |
| Language | C# 13 (preview features) |
| Architecture | MVVM — CommunityToolkit.Mvvm 8.3.2 |
| Icons | MahApps.Metro.IconPacks 6.2.1 |
| WiFi Scanning | ManagedNativeWifi 2.1.0 |
| Machine Learning | ML.NET / Microsoft.ML 5.0.0 |
| PDF Export | QuestPDF 2026.2.4 |

---

## Architecture

```
├── Models/          Data models (WifiNetwork, SurveyPoint, MapElement, CoverageStats, ...)
├── Services/        Business logic (HeatmapService, RouterOptimizationService, WifiDoctorService, ...)
├── ViewModels/      MainViewModel — central MVVM hub with RelayCommands and ObservableProperties
├── Views/           MainWindow, DoctorPanelView, SysadminTerminalView, CalibrationDialog
├── Converters/      Value converters for XAML bindings
└── App.xaml         Global "Dark Modern" theme (VS Code palette), menu / combo / scrollbar / tooltip styles
```

**Communication:** `WeakReferenceMessenger` from CommunityToolkit.Mvvm handles cross-component messages (heatmap generation, canvas redraw, save/load events) without tight coupling.

**Central view switching:** `CentralViewMode` enum (Normal / Optimized / Doctor) drives which editor tab is visible in the main area; the terminal moved to the bottom panel in v2.8.

---

## Requirements

- **OS:** Windows 10 / 11
- **Runtime:** [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)
- **WiFi adapter:** Required for scanning (any standard 802.11 adapter)
- **Admin rights:** Optional — needed only for `adapter enable/disable` and `dns set` commands in the terminal

---

## Building from source

```bash
git clone https://github.com/yourusername/wifi-signal-optimizer.git
cd wifi-signal-optimizer/Licenta
dotnet restore
dotnet build WifiSignalOptimizer.csproj
dotnet run --project WifiSignalOptimizer.csproj
```

Or open `Licenta.sln` in Visual Studio 2022+ and press F5.

---

## Project structure (docs)

| File | Description |
|------|-------------|
| [`docs/APP_OVERVIEW.md`](docs/APP_OVERVIEW.md) | Full technical documentation — architecture, algorithms, UI layout, data models |
| [`docs/CHANGELOG.md`](docs/CHANGELOG.md) | Version history and feature list by release |
| [`docs/BUGLOG.md`](docs/BUGLOG.md) | Bug history — symptoms, root causes, and fixes |
| [`docs/TEST_RESULTS.md`](docs/TEST_RESULTS.md) | Test results and version comparison (v2.1 vs v2.4, mesh v2.5, v2.6 / v2.7 bug-fix checks on synthetic floor plans with known ground truth, v2.8 UI tour, v2.9 measurement correction on real data, v2.10 frozen-reading fix and prediction accuracy) |

---

## Algorithms

| Algorithm | Used for | Complexity |
|-----------|----------|------------|
| IDW (β=3) | Heatmap interpolation from survey points | O(n·p) |
| Raycasting 2D | Wall/obstacle attenuation in heatmap | O(n·w) per pixel |
| LDPL | Signal simulation from known router position | O(p) per pixel |
| Hierarchical Grid Search | Find optimal router position | O(g·p) |
| Greedy diverse Top-N | Pick 5 distinct recommended positions (min. 1.5 m apart) | O(N·c) |
| Calibration transfer | Reuse the measured-band calibration (TX offset, n ratio) on another band | O(1) |
| Simulated Annealing | Mesh plan: place 2–4 nodes (greedy start, Metropolis acceptance, geometric cooling) | O(I·e) |
| Prim (maximum spanning tree) | Mesh backhaul topology on the strongest node-to-node links | O(m³) |
| K-Means (ML.NET) | Channel quality clustering | O(k·n·i) |
| Router localization | Estimate the current router from measurements | O(g·n) |
| Least-squares calibration | Fit TX power + path loss exponent (LDPL) to measurements | O(n) |
| Residual correction (v2.9) | Gaussian-weighted spread of the model residuals at the survey points | O(n·p/25) once |
| Measurement quality (v2.10) | Spread + longest run of identical readings; same-device BSSID match for the sibling band | O(n) |

*n = survey points, p = pixels, w = wall segments, g = grid candidates, c = scored candidates, N = positions kept, k = clusters, i = iterations, I = annealing iterations, e = evaluation points, m = mesh nodes*

---

## Academic context

This project was developed as a bachelor's thesis in Computer Science:

- **Title:** Sistem de Optimizare a Semnalului WiFi folosind Algoritmi de Machine Learning  
  *(WiFi Signal Optimization System using Machine Learning Algorithms)*
- **University:** Universitatea „Dunărea de Jos" din Galați, Facultatea de Automatică, Calculatoare, Inginerie Electrică și Electronică
- **Author:** Barbu Dragos-Andrei
- **Grade:** 10/10

---

## Roadmap

- [x] **v2.0** — Network Terminal (Sysadmin view), UI overhaul, dark scrollbars
- [x] **v2.1** — Physics-informed IDW, hierarchical grid search, Shannon capacity (Doctor WiFi), view animations, loading overlay, PDF export for optimization, auto-load last session, UAC elevation for adapter commands
- [x] **v2.2** — Fixed optimization pipeline (router localization + TX / path-loss calibration), unified propagation model, correct Before/After comparison, 6 GHz detection from frequency, every access point listed (mesh), WiFi 7 MLO option
- [x] **v2.3** — Customizable AI optimization: priority / ignored / forbidden zones, signal requirement presets, top-5 positions with explanations (clickable on the map), DPI-correct heatmaps
- [x] **v2.4** — Possible router spots, maximum relocation distance, band selection with calibration transfer
- [x] **v2.5** — Multi-node mesh placement (Simulated Annealing + wireless backhaul)
- [x] **v2.6** — Full code review: 17 bugs fixed (obstacle duplication on drag, calibration on Romanian locale, terminal crash on cancel, wall materials and wall vertices in the propagation model, legacy project loading, global error handler)
- [x] **v2.7** — Second review: 6 fixes (project files now keep the imported floor plan, a mesh error no longer discards the single-router results, Doctor re-diagnoses on network change, safe export file names, warning for survey points taken from the same scan, candidate search along narrow corridors)
- [x] **v2.8** — VS Code–style UI: custom title bar with menu and command palette (Ctrl+Shift+P), activity bar + side bar views, editor tabs, bottom panel with Network Terminal and status log, status bar, "Dark Modern" theme; fixed the dead-zone overlay toggle
- [x] **v2.9** — Measurement-aware optimization: local correction from the model residuals at the survey points (tested on real apartment data and on a synthetic house with a hidden room), score evaluated on the same area as the statistics, "within the model error" message for small gains
- [x] **v2.10** — Router marked on the map and linked to its network (SSID, bands, WiFi standard), prediction mode without survey points, frozen / flat reading detection with sibling-band fallback (fixes a 2.4 GHz router located 23 m away), router search and area of interest limited to the home outline
- [ ] **v3.0** — Mobile companion app (.NET MAUI) — scan survey points from a phone and send to PC via local network API

---

## License

MIT License — see [LICENSE](LICENSE) for details.
