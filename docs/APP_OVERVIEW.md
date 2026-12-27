# WiFi Signal Optimizer — Documentație Completă Aplicație

> **Proiect licență** · Barbu Dragos-Andrei · Universitatea „Dunărea de Jos" din Galați  
> **Notă obținută:** 10/10  
> **Stack:** WPF · .NET 10 · C# · MVVM · ML.NET

---

## 1. Structura proiectului

```
Licenta/
├── Models/
│   ├── WifiNetwork.cs          — rețea WiFi detectată (SSID, BSSID, dBm, canal, frecvență, bandă, SNR, calitate)
│   ├── WifiBand.cs             — [v2.2] enum bandă (2.4/5/6 GHz) detectată din frecvența reală
│   ├── SurveyPoint.cs          — punct de măsurare pe hartă (X, Y, timestamp, rețele detectate)
│   ├── MapElement.cs           — obstacol plasat pe hartă (tip, poziție, penalizare semnal; routerul are și `Network`, v2.10)
│   ├── RouterLink.cs           — [v2.10] legătura router ↔ rețea: SSID, BSSID-uri, benzi, standard WiFi (WiFi 4 … 7), grupare pe dispozitiv
│   ├── HeatmapPoint.cs         — punct simplificat pentru interpolare (X, Y, SignalStrength)
│   ├── NetworkHealthReport.cs  — raport complet diagnostic WiFi (scor, recomandări, canale)
│   ├── CoverageStats.cs        — statistici acoperire (excellent/good/fair/poor/dead %, avg dBm)
│   ├── OptimizationReport.cs   — raport optimizare router
│   ├── OptimizationZone.cs     — [v2.3] zonă prioritară / ignorată / interzisă + preseturi de cerințe de semnal
│   ├── RouterCandidate.cs      — [v2.3] poziție recomandată: scor, statistici, rezultate pe zone, motive
│   ├── OptimizationConstraints.cs — [v2.4] locuri posibile router, rază maximă de mutare, opțiuni bandă / mutare
│   ├── MeshPlan.cs             — [v2.5] nod mesh, setări mesh (noduri, router principal fix), info căutare SA
│   └── ProjectData.cs          — serializar JSON proiect salvat
│
├── Services/
│   ├── WifiScannerService.cs       — scanare rețele via ManagedNativeWifi / wlanapi.dll
│   ├── IWifiScannerService.cs      — interfață pentru scanner (testabilitate)
│   ├── PropagationModel.cs         — [v2.2] model de propagare comun (BandProfile, raycasting, LDPL, IDW, statistici)
│   ├── HeatmapService.cs           — generare heatmap IDW + raycasting
│   ├── RouterOptimizationService.cs — optimizare poziție router (localizare + calibrare + Grid Search ierarhic + Top-N explicat)
│   ├── RouterOptimizationService.Mesh.cs — [v2.5] plan mesh multi-nod: pornire greedy + Simulated Annealing, backhaul (arbore Prim)
│   ├── RouterOptimizationService.Correction.cs — [v2.9] corecție locală din măsurători (reziduuri model → hartă de corecție)
│   ├── MeasurementQuality.cs       — [v2.10] verificare măsurători înghețate / prea uniforme + BSSID-ul dominant al unei benzi
│   ├── WifiDoctorService.cs        — diagnostic AI rețea (K-Means clustering ML.NET)
│   ├── MapService.cs               — încărcare/salvare imagine plan
│   ├── IMapService.cs              — interfață pentru map service
│   ├── ProjectService.cs           — salvare/încărcare proiect JSON + ISF strokes
│   ├── ReportExportService.cs      — export PDF cu QuestPDF
│   └── SysadminCommandService.cs   — [NOU] motor comenzi terminal de rețea
│
├── ViewModels/
│   └── MainViewModel.cs        — ViewModel central (MVVM, 1100+ linii)
│
├── Views/
│   ├── MainWindow.xaml/.cs     — fereastra principală (v2.8: layout VS Code — bară de titlu, activity bar, sidebar, tab-uri, panou jos, status bar, paletă de comenzi)
│   ├── DoctorPanelView.xaml/.cs — panou diagnostic embedded (UserControl)
│   ├── DoctorReportWindow.xaml/.cs — fereastră raport detaliată (nefolosită — raportul e afișat în DoctorPanelView, vezi NOTE-2026-001 în BUGLOG)
│   ├── CalibrationDialog.xaml/.cs  — dialog calibrare scară (metri)
│   ├── ZoneDialog.xaml/.cs     — [v2.3] dialog zonă prioritară (nume, utilizare, importanță)
│   ├── RouterLinkDialog.xaml/.cs — [v2.10] dialog „Routerul tău”: rețea scanată + standard WiFi
│   └── SysadminTerminalView.xaml/.cs — [NOU] terminal de rețea interactiv
│
├── Converters/
│   ├── InvertBooleanConverter.cs
│   ├── NullToVisibilityConverter.cs
│   ├── InvertNullToVisibilityConverter.cs
│   ├── SignConverter.cs
│   └── WizardStepBrushConverter.cs
│
├── App.xaml/.cs                — resurse globale, stiluri, scrollbar slim; handler global de erori (v2.6, log în %LocalAppData%\WifiSignalOptimizer\errors.log)
└── WifiSignalOptimizer.csproj  — .NET 10, WPF, pachete NuGet
```

---

## 2. Dependențe NuGet

| Pachet | Versiune | Utilizare |
|--------|----------|-----------|
| `CommunityToolkit.Mvvm` | 8.3.2 | `[ObservableProperty]`, `[RelayCommand]`, `WeakReferenceMessenger` |
| `MahApps.Metro.IconPacks` | 6.2.1 | Iconițe `PackIconMaterial` (Console, Stethoscope, Router, etc.) |
| `ManagedNativeWifi` | 2.1.0 | Scanare rețele WiFi reale prin `wlanapi.dll` |
| `Microsoft.ML` | 5.0.0 | K-Means clustering pentru Doctor WiFi |
| `QuestPDF` | 2026.2.4 | Export rapoarte PDF |

---

## 3. Arhitectură MVVM

### Flux de date
```
WifiScannerService (hardware) 
    → MainViewModel.VisibleNetworks (ObservableCollection)
    → UI DataGrid (binding)

MapCanvas (click) 
    → RecordPointCommand 
    → _surveyPoints (List<SurveyPoint>)
    → WeakReferenceMessenger → RequestHeatmapGenerationMessage
    → HeatmapService.GenerateHeatmap()
    → MainViewModel.HeatmapOverlay (ImageSource)
    → HeatmapImage (binding)
```

### Enum-uri centrale
```csharp
public enum CentralViewMode { Normal, Optimized, Doctor }   // Sysadmin eliminat în v2.8 — terminalul e în panoul de jos
public enum WizardStep { ScanWifi=0, LoadPlan, Calibrate, DrawWalls, MarkLocations, GenerateHeatmap, OptimizeRouter, Done }
public enum ElementType { Router, Fridge, Microwave, ConcreteWall, BrickWall, WoodDoor, TV }
```

### Mesaje WeakReferenceMessenger
| Mesaj | Sender | Receiver | Scop |
|-------|--------|----------|------|
| `ClearSurveyPointsMessage` | ViewModel | MainWindow | Șterge vizual punctele de survey |
| `RedrawSurveyPointsMessage` | ViewModel | MainWindow | Redesenează punctele (undo/redo) |
| `RedrawMapElementsMessage` | ViewModel | MainWindow | Redesenează obstacolele |
| `RestoreSketchMessage` | ViewModel | MainWindow | Restaurează stroke-urile InkCanvas |
| `RequestSaveWithSketchMessage` | ViewModel | MainWindow | Declanșează salvare cu schiță |
| `RequestHeatmapGenerationMessage` | ViewModel | MainWindow | Generează heatmap async |
| `RequestOptimalRouterMessage` | ViewModel | MainWindow | Calculează poziție optimă async |
| `ResetMapCanvasMessage` | ViewModel | MainWindow | Reset complet canvasuri |
| `StartCalibrationFromWizardMessage` | ViewModel | MainWindow | Pornește mod calibrare |
| `ActivateDrawLineForCalibrationMessage` | ViewModel | MainWindow | Activează tool linie dreaptă |
| `RedrawZonesMessage` | ViewModel | MainWindow | Redesenează zonele de optimizare (v2.3) |
| `CandidateSelectedMessage` | ViewModel | MainWindow | Poziție recomandată selectată → heatmap + markere (v2.3) |

---

## 4. Funcționalități detaliate

### 4.1 Scanare WiFi
- **Serviciu:** `WifiScannerService` via `ManagedNativeWifi`
- **Date returnate per rețea:** SSID, BSSID, dBm, canal, frecvență (MHz), calitate %, SNR estimat, bandă (2.4G/5G/6G)
- **Un rând per access point** (v2.2): rețelele cu același SSID (mesh, extendere, mai multe routere) apar separat, cu BSSID
- **Bandă din frecvență** (v2.2): canalele 6 GHz sunt numerotate tot 1–233, deci banda nu se poate deduce doar din canal
- **Auto-scan:** `DispatcherTimer` cu interval configurabil (2-60s)
- **Signal history:** `Queue<int>` per BSSID (v2.2, înainte per SSID), ultimele 10 valori → trend (↑/↓/stabil)
- **Alert degradare:** dacă semnalul scade >10 dBm față de baseline

### 4.2 Heatmap Normal (Physics-Informed IDW + Raycasting) — v2.2
- **Model comun** (v2.2): toate calculele trec prin `PropagationModel` — același model pentru heatmap, zone moarte și statistica „Înainte”
- **Algoritm:** Inverse Distance Weighting Physics-Informed, β=3.0
- **Parametri per bandă** (`BandProfile`), banda detectată din frecvența reală a rețelei:

  | Bandă | Pierdere în aer | Perete desenat |
  |---|---|---|
  | 2.4 GHz | 2.5 dB/m | 5 dB |
  | 5 GHz | 4.0 dB/m | 8 dB |
  | 6 GHz | 5.5 dB/m | 12 dB |

- **Greutate IDW physics-informed** (v2.1): `weight = 1/(dist³ × wallFactor)` unde `wallFactor = exp(wallLoss/30)`
  - Pereții reduc SIMULTAN semnalul efectiv și influența în interpolare
  - Guard performanță: `wallFactor = 1.0` când `wallLoss == 0` (evită `Math.Exp` inutil)
- **Raycasting:** pentru fiecare pixel → verifică intersecția cu pereți desenați (segmente, linie-linie) și obstacole (cercuri r=20px, linie-cerc)
  - Intersecția cu peretele folosește intervalul semi-deschis `[0, 1)` pe segment (v2.6): o rază prin vârful comun a două segmente numără peretele o dată, nu de zero ori
- **Materialul pereților desenați** (v2.6): `WallSegment.LossFactor`, după culoarea creionului din schiță — standard ×1, beton ×2.4, cărămidă ×1.2, ușă ×0.6, frigider ×3, microunde ×1.6, TV ×1 — înmulțit cu atenuarea benzii din tabelul de mai sus (ex. beton: 12 / 19 / 29 dB pe 2.4 / 5 / 6 GHz)
- **Obstacole:** penalizarea tipului (frigider 15 dB, beton 12 dB, microunde 8 dB, cărămidă 6 dB, TV 5 dB, ușă 3 dB) × factor după cât de central trece raza (minim 50%)
- **Semnal per punct** (v2.2): cel mai puternic access point al rețelei pe banda selectată (`SurveyPoint.SignalFor`); punct fără rețea detectată = -100 dBm
- **Scanare refolosită** (v2.7): un punct copiază rezultatele ultimei scanări; dacă punctul anterior a folosit aceeași scanare (`_scanGeneration`), bara de stare avertizează că valorile sunt identice
- **Step:** pixel 2×2 pentru performanță (rezoluție efectivă ½)
- **Fade:** alpha scade sub -80 dBm, dispare la -90 dBm
- **Paletă:** verde (#00C800) → galben-verde → galben → portocaliu → roșu (#FF0000)

### 4.3 Optimizare Router (Localizare + Calibrare + Hierarchical Grid Search) — v2.2
- **Model fizic:** Log-Distance Path Loss (LDPL)
  - `signal = TX - PL(d0) - 10·n·log10(d/d0) - wallLoss - obstacleLoss - σ/2`, cu `PL(d0)` = pierderea în spațiu liber la 1 m, σ = 8 dB
- **Parametri impliciți per bandă** (înainte de calibrare):
  - 2.4 GHz: n=2.8, perete 5 dB, TX=20 dBm, rază 28 m
  - 5 GHz: n=3.3, perete 8 dB, TX=23 dBm, rază 18 m
  - 6 GHz: n=3.7, perete 12 dB, TX=23 dBm, rază 10 m
  - WiFi 7 MLO (opțiune în interfață): max(2.4 + 5 + 6 GHz) per punct, TX 5/6 GHz = 26 dBm
- **Pipeline în 3 pași** (v2.2; pasul 2a în v2.9, pasul 0 în v2.10):
  0. **Verificarea măsurătorilor** (v2.10, `MeasurementQuality.Assess`): de la 5 puncte în sus, abatere standard < 2.5 dB sau ≥ 5 valori identice la rând = „nesigure” (valori din cache-ul Windows), avertizare și măsurători ignorate. Dacă aceeași rețea are măsurători sigure pe altă bandă (5 → 2.4 → 6 GHz) și BSSID-urile dominante sunt ale aceluiași dispozitiv (`WifiNetwork.IsSameDevice`), localizarea și calibrarea se fac pe acea bandă, apoi se transferă (`TransferCalibrationTo`)
  1. **Localizare router actual** (`LocateCurrentRouter`): routerul marcat de utilizator; altfel estimat din măsurători (≥3 puncte) — grid 20px + rafinare 4px, doar în `LocateBounds` (v2.10: dreptunghiul pereților ∪ punctele; fără pereți, punctele ± 3 m; înainte pe toată harta, BUG-2026-041); pentru fiecare candidat, TX-ul optim e media reziduurilor, iar eroarea = abaterea medie absolută
  2. **Calibrare mediu** (`CalibrateModel`): LDPL e liniar în TX și n → `y_i = TX − n·x_i`, unde `x_i = 10·log10(d_i)` și `y_i = măsurat_i + PL(d0) + pierderi_i + σ/2`; regresie liniară (cele mai mici pătrate) → panta = −n, interceptul = TX. Limite: TX 10–33 dBm, n 2.0–5.0. Cu <3 puncte sau distanțe prea apropiate se calibrează doar TX
  2a. **Corecție locală din măsurători** (v2.9, `ApplyMeasurementCorrection`, fișierul `RouterOptimizationService.Correction.cs`): pentru fiecare punct măsurat, reziduul `r_i = măsurat_i − simulat_i` (router actual, model calibrat). Puncte sub 1 m de router ignorate, reziduuri limitate la ±15 dB, minim 5 puncte. Reziduurile se întind în jurul punctului (gaussian, σ = 1.5 m), cu `corecție(p) = 0.5 · Σ w_i·r_i / max(Σ w_i, 1)` (departe de măsurători → 0, adică se crede modelul). Hartă precalculată la 5 px; se adaugă la orice semnal simulat (`SignalAt`), dar nu la backhaul-ul mesh (`ModelSignalAt`). Doar pe banda măsurată: nu se aplică pentru altă bandă (`TransferCalibrationTo` o șterge) și nici pentru WiFi 7 MLO. Doar 50% din reziduu se păstrează, pentru că o parte din eroare ține de drumul de la routerul actual și nu se mută odată cu el. Diferența față de termenul eliminat în v2.2: acela recompensa poziția care explică măsurătorile (= routerul actual); corecția nu favorizează nicio poziție, corectează semnalul prezis într-un loc din casă
  3. **Hierarchical Grid Search** (`FindOptimalPosition`) pe modelul calibrat:
     - Faza 1 Coarse: `COARSE_STEP=40px` — scanează `SearchBounds` (v2.10: dreptunghiul punctelor cu ≥ 3 puncte, altfel casa, altfel 60% din mijlocul hărții), reține Top-8 candidați
       - o axă îngustă a ariei măsurate (ex. un hol, ≤ 60 px după margini) se reduce la linia ei de mijloc, cealaltă axă rămâne completă (v2.7, `AxisValues`)
     - Faza 2 Fine: `FINE_STEP=5px` în raza `FINE_RADIUS=60px` în jurul fiecărui candidat
     - Complexitate: `O(g_coarse × p + TOP_K × g_fine × p)`
- **Scor compus (3 criterii, v2.2):**
  - semnal minim normalizat `(min+90)/60`: 50%
  - uniformitate `1/(1+var/100)`: 35%
  - poziție (penalizare margini/colțuri): 15% — **5% cu corecția din măsurători activă** (v2.9); celelalte ponderi cresc proporțional (55.9% / 39.1%)
  - *eliminat în v2.2:* „consistență cu măsurătorile (MAE)” 30% — favoriza poziția actuală a routerului (BUG-2026-001)
  - **puncte de evaluare** (v2.9): grilă de 1 m pe aceeași arie ca statisticile (`AreaOfInterest`, cu margini și colțuri incluse) + punctele măsurate; înainte de v2.9, grilă de 120 px doar pe dreptunghiul punctelor (BUG-2026-040)
  - un câștig de cel mult 3 puncte față de routerul actual e prezentat ca „în marja de eroare a modelului”
- **Raza maximă** a benzii se aplică și în scor (dincolo de ea semnal = -100 dBm), la fel ca în heatmap-ul optimizat
- **Aria de interes** (`PropagationModel.AreaOfInterest`, v2.10): cu pereți desenați = dreptunghiul pereților (`HouseBounds`, ignorat sub 2 m pe o latură) ∪ dreptunghiul punctelor; fără pereți = punctele + 1 m (până la v2.10 mereu așa, ieșea din casă — BUG-2026-042); fără nimic = toată harta; zonele prioritare se adaugă
- **Statistici Înainte/După** pe aceeași arie (`CoverageSamples`, pas 8px): ExcellentPercent, GoodPercent, FairPercent, PoorPercent, DeadZonePercent, AverageSignal, UniformityScore, AvgWallCount (număr real de pereți traversați)
- **Status după rulare:** TX și n calibrate, eroarea medie a modelului (±dB), sursa routerului actual (marcat / estimat) și, din v2.9, „corecție locală din N măsurători (abatere maximă −X / +Y dB)”. Dacă un punct e cu ≥ 8 dB mai slab decât modelul, varianta #1 primește motivul „zona din stânga-sus … poate lipsește din schiță un perete, o ușă sau o mobilă mare”

#### 4.3.1 Optimizare personalizabilă (v2.3)
- **Zone desenate de utilizator** (trusa de unelte → „ZONE OPTIMIZARE AI”, drag dreptunghi):
  - **Prioritară** — semnal țintă după tipul de utilizare (Gaming/Streaming 4K -60, Apeluri video -67, Navigare/Email -70, Smart home/IoT -75 dBm) + importanță 1–3 (`ZoneDialog`)
  - **Ignorată** — scoasă din punctele de evaluare și din statistici (balcon, garaj)
  - **Interzisă** — nicio poziție candidat nu poate fi aici (baie, exterior); zona rămâne acoperită
- **Scor cu zone prioritare:** zone 40% + semnal minim 25% + uniformitate 20% + poziție 15% (cu corecția v2.9: poziție 5%, restul scalate × 95/85)
  - scor zonă = `0.7 × fracția ≥ țintă + 0.3 × clamp((s − (țintă − 15)) / 15)`, medie ponderată cu importanța
- **Top-5 poziții distincte** (`Optimize()`): după faza fină, selecție greedy a celor mai bune poziții aflate la cel puțin `max(1.5 m, 60px)` una de alta
- **Fiecare poziție (`RouterCandidate`)** are: scor + componente, statistici, cel mai slab punct, distanța față de routerul actual, rezultatul pe fiecare zonă prioritară (simulat vs. măsurat azi) și **motive în limbaj natural** (`BuildReasons`)
- **Routerul actual** (marcat sau estimat) e simulat ca referință (rank 0) — motivele compară fiecare variantă cu el și cu varianta #1

#### 4.3.2 Restricții practice și alegerea benzii (v2.4)
- **Locuri posibile** (`CandidateSpot`, unealta „Loc posibil router”): dacă există, se evaluează **doar** ele, cu același scor (zone incluse); cele din zone interzise / din afara razei sunt excluse
- **Rază maximă de mutare** (Oriunde / 2 / 3 / 5 / 8 m) în jurul routerului actual:
  - `IsAllowed(p)` = în afara zonelor interzise **și** `dist(p, router actual) ≤ R`
  - grilă proprie în cerc (`RelocationCandidates`: pas `clamp(R/4, 5px, 40px)` + centrul)
  - separarea minimă Top-5 = `max(10px, min(max(1.5 m, 60px), R/2))`
  - fără router actual cunoscut → limita e ignorată (anunțat în status)
- **Bandă optimizare** (Auto / 2.4 / 5 / 6 GHz): calibrarea se face pe banda măsurată, apoi `TransferCalibrationTo(band)`:
  - `TX_nou = TX_implicit(bandă) + (TX_calibrat − TX_implicit(măsurat))`
  - `n_nou = n_implicit(bandă) × (n_calibrat / n_implicit(măsurat))`, ambele în limitele fizice (TX 10–33 dBm, n 2–5)
  - pe altă bandă: „Înainte” = routerul actual simulat pe banda aleasă; valorile „azi (măsurat)” ale zonelor nu se afișează
  - dezactivat în modul WiFi 7 MLO (care simulează deja toate benzile)

#### 4.3.3 Planificare mesh multi-nod (v2.5)
- **Setări** (sidebar → „NODURI MESH”): Fără / 2 / 3 / 4 noduri (routerul principal inclus) + „Routerul principal rămâne pe loc” (implicit da; necesită routerul actual cunoscut)
- **Model:** clientul folosește nodul cel mai puternic → semnal = `max(nod_i)`; sateliții se leagă wireless (backhaul) într-un arbore cu rădăcina în routerul principal, construit ca algoritmul lui Prim pe legăturile cele mai puternice
- **Scor:** fără zone `0.50·min + 0.30·uniformitate + 0.20·backhaul`; cu zone `0.40·zone + 0.25·min + 0.15·uniformitate + 0.20·backhaul`; backhaul per satelit = `clamp((link + 80) / 15, 0, 1)` (1 la ≥ -65 dBm); orice legătură < -80 dBm → scor × 0.5
- **Căutare liberă — Simulated Annealing** (`SearchMeshAnnealing`):
  1. pornire greedy: principalul (fix sau cea mai bună poziție unică), apoi fiecare satelit pe punctul din grila de 40 px care crește scorul cel mai mult
  2. 3000 iterații: se mută un nod ales aleator cu un pas gaussian `σ = max(5px, ¼·latura_zonei·T/T₀)`; acceptare Metropolis `Δ ≥ 0` sau `rand < exp(Δ/T)`; răcire geometrică T: 0.05 → 0.0005; se păstrează cel mai bun plan văzut
  3. principalul respectă limita de mutare (`IsAllowed`), sateliții doar zonele interzise; seed fix 42 → rezultate reproductibile
- **Locuri posibile marcate** (`SearchMeshSpots`): toate combinațiile de noduri pe locuri sunt evaluate exhaustiv (max 200.000)
- **Performanță:** semnalul unui nod către toate punctele de evaluare + zone = un rând precalculat; mutarea unui nod recalculează doar rândul lui (~100–130 ms pentru un plan)
- **Rezultat:** `RouterCandidate` cu `MeshNodes` (`Rank = MeshRank = 100`), inserat înaintea pozițiilor unice și selectat automat; explicații în dBm față de cel mai bun router unic și față de routerul actual, plus fiecare legătură backhaul

#### 4.3.4 Routerul marcat pe hartă și predicția fără măsurători (v2.10)
- **Legătura cu rețeaua** (`RouterLink` pe `MapElement.Network`): la plasarea iconiței „Router” se deschide `RouterLinkDialog`
  - rețelele scanate (ultima scanare + rețelele din punctele de măsurare) sunt grupate pe dispozitiv cu `RouterLink.GroupDevices` (același SSID + `WifiNetwork.IsSameDevice`), deci un router dual-band apare o singură dată (ex. „DIGI-JCn4 · 2.4G + 5G · WiFi 6 (802.11ax)”)
  - standardul WiFi (`WifiStandard`: WiFi 4 / 5 / 6 / 6E / 7) e propus după benzi (`SuggestStandard`: 6 GHz → 6E, doar 5 GHz → WiFi 5, altfel WiFi 6), pentru că ManagedNativeWifi nu expune tipul PHY; utilizatorul îl confirmă; WiFi 7 = `SupportsMlo`
  - Anulare = routerul nu se plasează; click dreapta pe iconiță = editare; tooltip cu rețea, benzi, standard; legătura se salvează în proiect
- **La optimizare:** SSID-ul = rețeaua selectată sau cea a routerului; routerele legate de alte SSID-uri sunt ignorate; banda planului = banda aleasă sau cea legată
- **Mod predicție** (`IsCalibrated = false` → `SearchContext.IsPrediction`): fără măsurători (sau cu măsurători nesigure și fără bandă soră), routerul marcat e poziția actuală, iar modelul folosește parametrii impliciți ai benzii. `Optimize` acceptă 0 puncte dacă există pereți: aria = casa, căutarea = casa. Panoul afișează „PREDICȚIE … precizie tipică ±8 dB” (`PredictionTypicalErrorDb` = σ de umbrire) și recomandă 3–5 puncte de măsurare (cu 2 puncte, n nu se poate estima: pe datele reale eroarea crește de la 4,5 la 5,6 dB — TEST_RESULTS §13.3)
- Statisticile „înainte” sunt cele simulate ale routerului actual când nu există măsurători folosibile pe banda planului

### 4.4 Doctor WiFi (K-Means ML.NET)
- **Detectare bandă** (v2.2): din frecvența reală (2400–2500 MHz → 2.4 GHz, 5150–5925 → 5 GHz, 5925–7200 → 6 GHz); doar rețelele din aceeași bandă intră în analiză
- **Canale 6 GHz** (v2.2): 1–233 cu pas 4; canale recomandate = PSC (5, 21, 37 … 229)
- **Multi-AP** (v2.2): numără BSSID-urile distincte cu același SSID pe aceeași bandă
- **Model interferență:** logaritmic IEEE 802.11 `weight = 10^((dBm+100)/20)`
- **Adjacent channel interference (2.4 GHz):** ch±1 × 0.7, ch±2 × 0.3
- **K-Means:** k=3, seed=0, features normalizate (v2.1): `[IF/max(IF), CoCh/max(CoCh), Adj/max(Adj)]`
  - Normalizare previne dominarea unui singur feature în clustering
- **Clasificare clustere:** 🟢 Optim / 🟡 Aglomerat / 🔴 Critic (ordonate după interference medie)
- **Scor sănătate 0-100:** penalizări pentru semnal slab + interferențe + congestie, bonus 5G
- **Clasificare:** Excelent (≥85) / Bun (≥70) / Acceptabil (≥50) / Slab (≥30) / Critic
- **Schimbarea rețelei în vizualizarea Doctor** (v2.7): rețeaua nou aleasă e diagnosticată automat
- **Estimare viteză Shannon** (v2.1): `C = B·log₂(1+SNR_linear)·η`
  - B = bandwidth (MHz): 20MHz (2.4GHz), 80MHz (5GHz), 160MHz (6GHz)
  - η = eficiență practică: 0.55 (2.4GHz), 0.65 (5/6GHz)
  - SNR_linear = `10^(SNR_dB/10)`
- **Probleme detectate:** spectru aglomerat, SSID ascuns, multi-AP, semnal marginal

### 4.5 Network Terminal (Sysadmin)
- **Loc** (v2.8): tab-ul TERMINAL din panoul de jos (Ctrl+`), ca terminalul din VS Code — poate rula `ping -t` cât timp harta e vizibilă
- **17 comenzi:** help, clear, ping, tracert, ipconfig, nslookup, netstat, arp, route, wifi, adapter, dns, gateway, router, whoami, hostname, sysinfo
- **Sub-comenzi:** wifi [scan/list/profiles/password], adapter [list/enable/disable], dns [show/flush/set]
- **Streaming live:** `IAsyncEnumerable<TerminalLine>` — output linie cu linie fără blocare UI
- **Colorare automată:** verde=succes, roșu=eroare, galben=warning, albastru=info, violet=comandă
- **Tab autocomplete:** primul cuvânt → comenzi, al doilea → sub-comenzi
- **History:** ↑/↓ navigare, snapshot linie curentă la navigare
- **Ctrl+C:** cancel comanda în rulare (`CancellationToken`)
- **Info bar:** hostname, adaptor WiFi activ, status conectivitate
- **UAC elevation** (v2.1): `adapter enable/disable` detectează privilegii admin (`WindowsPrincipal`)
  - Admin: execuție directă streamată
  - Non-admin: lansează `cmd.exe` cu `Verb="runas"` (UAC prompt) + mesaj de confirmare

### 4.6 Wizard (Beginner's Guide)
- **7 pași:** ScanWifi → LoadPlan → Calibrate → DrawWalls → MarkLocations → GenerateHeatmap → OptimizeRouter → Done
- **Auto-advance:** la fiecare pas când condiția e îndeplinită (ex: ≥2 rețele → avansează la LoadPlan)
- **Acces:** buton „Beginner's Guide" în sidebar stânga
- **Implicit dezactivat:** `IsExpertMode = true` by default

### 4.7 Calibrare scară
- **Metodă Ekahau-style:** drag pe hartă între 2 puncte cu distanță cunoscută
- **Dialog:** `CalibrationDialog` — utilizatorul introduce distanța în metri; acceptă „.” și „,” ca separator zecimal, indiferent de setările regionale (v2.6, `TryParseMeters`)
- **Rezultat:** `PixelsPerMeter = pixelDistance / realMeters`
- **Efect:** toate calculele de distanță și LDPL devin calibrate fizic

### 4.8 Toolbox (Trusa de Unelte)
- **Instrumente:** SurveyPoint, Pointer/Navigate, Router actual, ConcreteWall, BrickWall, WoodDoor, Fridge, TV, Microwave, DrawWall (InkCanvas), DrawLine (segment drept snap-to-grid), Eraser
- **Zone optimizare AI** (v2.3): Zonă prioritară, Zonă ignorată, Zonă interzisă router — drag dreptunghi, Esc anulează; lista zonelor (cu ștergere) apare în sidebar → Analiză avansată
- **Loc posibil router** (v2.4): click pe hartă → „Loc N” (icon priză); lista locurilor, banda de optimizare și mutarea maximă sunt în sidebar → Analiză avansată
- **Snap to grid:** linii drepte se fixează la grilă 20px
- **Drag & drop:** obstacolele pot fi mutate pe canvas după plasare
- **Undo/Redo:** Ctrl+Z / Ctrl+Y pentru survey points și strokes

### 4.9 Modul Optimized View
- **Afișare:** heatmap simulat din poziția selectată (implicit varianta #1); zonele desenate apar suprapuse
- **Comparație Before/After:** statistici paralelă cu heatmap-ul normal
- **Toate pozițiile pe hartă** (v2.3): cea selectată e opacă (verde, inel, „RECOMANDAT · scor”), celelalte semi-transparente cu număr și scor, routerul actual gri („ACTUAL”); linie punctată actual → selectată cu distanța de mutare
- **Click pe un router** (sau pe lista „POZIȚII RECOMANDATE”) → `SelectedCandidate` → `CandidateSelectedMessage`: heatmap generat la cerere (cache per rank), `AfterStats` și PDF-ul urmează selecția
- **Restricții vizibile** (v2.4): locurile posibile (chihlimbar) și cercul razei de mutare în jurul routerului actual
- **Plan mesh** (v2.5): noduri cyan numerotate în ordinea lanțului backhaul, linii backhaul colorate după calitate (verde ≥ -65, chihlimbar ≥ -75, roșu sub) cu valoarea în dBm; heatmap-ul arată nodul cel mai puternic în fiecare punct; neselectat → semi-transparent cu insigna „M”
- **„DE CE ACEASTĂ POZIȚIE”:** componentele scorului, motivele concrete, rezultatul pe fiecare zonă prioritară (galben dacă < 90% din zonă atinge ținta)
- **Pan/Zoom:** scroll wheel + drag

### 4.10 Export PDF
- **Bibliotecă:** QuestPDF 2026.2.4
- **Doctor WiFi PDF:** scor sănătate, statistici acoperire, canale K-Means, recomandări, probleme detectate, comparație Before/After dacă există
  - **Acces:** buton din DoctorPanelView
  - **Nume fișier propus** (v2.7): SSID-ul trece prin `ReportExportService.SafeFileNamePart` (caractere interzise → „_”, rețea ascunsă → „retea”); la fel la exportul heatmap PNG
- **Optimization PDF** (v2.1): raport dedicat cu scor înainte/după, tabel comparativ complet, distribuție calitate per categorie (Excelent/Bun/Acceptabil/Slab/Mort)
  - **Acces:** buton PDF din headerul panoului „ANALIZĂ AI OPTIMIZARE" (vizibil doar după optimizare)
  - **Metodă:** `ReportExportService.ExportOptimizationReport(CoverageStats before, CoverageStats after)`
  - **Command:** `ExportOptimizationReportCommand` (CanExecute = HasCompareStats)

### 4.11 Salvare/Încărcare Proiect + Auto-load (v2.1)
- **Format:** JSON + ISF (ink strokes) + PNG base64 (plan)
- **Planul salvat** (v2.7): planul afișat, așa cum e — imaginea importată (JPG/PNG, cu DPI-ul ei) sau schița setată ca plan; doar o schiță pe grilă nesetată ca plan e randată pe alb. Fișierul crește cu mărimea imaginii (Base64 ≈ 4/3 din PNG)
- **Salvare permisă** dacă există puncte, pereți, plan sau obstacole (v2.7)
- **Serviciu:** `ProjectService`
- **Restaurare completă:** survey points, obstacole, calibrare, schiță, rețele (câte una per BSSID), rețeaua selectată (SSID + bandă, v2.2), zonele de optimizare (v2.3), locurile posibile pentru router (v2.4)
- **Auto-save ultima cale:** `%LocalAppData%\WifiSignalOptimizer\lastproject.txt` — salvat automat după fiecare `SaveProject` / `LoadProject` reușit
- **Auto-load la startup:** `TryAutoLoadLastProjectAsync()` în `MainWindow.Loaded` — dialog Yes/No → restaurare silențioasă + regenerare heatmap automat

---

## 5. UI Layout (v2.8 — stil Visual Studio Code, tema Dark Modern)

```
┌──────────────────────────────────────────────────────────────────────────┐
│ ≋ Fișier Editare Vizualizare Rețea Analiză Ajutor  [🔍 WiFi Signal Optimizer — SSID]  ─ □ ✕ │  bară de titlu (WindowChrome)
├──┬──────────────┬────────────────────────────────────────────┬───────────┤
│📶│ REȚELE WI-FI │ 🗺 Hartă │ 📡 Hartă optimizată │ 🩺 Doctor │  ⧉ ▶ ▭ │ ANALIZĂ AI │
│🗺│ ▾ SCANARE    │ [ghid Basic — doar în modul Basic]         │ OPTIMIZARE│
│🧠│ ▾ REȚELE     │ Plan › unealta activă · Rețea · Zone moarte │ (doar pe  │
│📁│   VIZIBILE   │                                            │  Hartă    │
│  │              │        conținutul tab-ului activ           │ optimizată)│
│  │              ├────────────────────────────────────────────┤ Top-5,    │
│📖│              │ TERMINAL   JURNAL                    ⌃  ✕  │ De ce,    │
│⚙ │              │ net > ping 8.8.8.8                         │ scor …    │
├──┴──────────────┴────────────────────────────────────────────┴───────────┤
│ WiFi Optimizer │ 📶 SSID -52 dBm · 5G · ch 36 │ ⟳ │ ◉ 12 puncte │ mesaj de stare… │ ● 42.0 px/m │ Mod │ ⌨ │  status bar
└──────────────────────────────────────────────────────────────────────────┘
```

- **Bară de titlu proprie** (`WindowChrome`): logo, meniu (Fișier / Editare / Vizualizare / Rețea / Analiză / Ajutor), *command center* în centru (titlul + rețeaua selectată; click → paleta de comenzi) și butoanele ferestrei. Snap și redimensionare funcționează în continuare; la maximizare marginea se ajustează (`Window_StateChanged`).
- **Activity Bar** (stânga, 48 px): o iconiță per vedere a sidebar-ului — Rețele Wi-Fi, Plan și unelte, Optimizare AI, Proiect; jos: Ghid (mod Basic) și Setări (meniu contextual). Click pe iconița activă ascunde sidebar-ul, ca în VS Code.
- **Sidebar** (350 px, redimensionabil cu splitter, se închide dacă e tras sub 120 px), cu secțiuni pliabile:
  - *Rețele Wi-Fi*: SCANARE (scanare, diagnostic, Auto-Scan + interval), REȚELE VIZIBILE (tabelul de rețele)
  - *Plan și unelte*: PLAN DE ÎNCADRARE (încarcă plan, desen pereți, plan grilă, calibrare) și UNELTE (fosta „trusă de unelte” din dreapta: punct de măsurare, obstacole, router, zone AI, schiță)
  - *Optimizare AI*: heatmap, poziție optimă, WiFi 7 MLO, bandă, mutare maximă, mesh, lista zonelor și a locurilor posibile
  - *Proiect*: salvare / încărcare, undo / redo, export PNG, ștergere, reset
- **Tab-uri editor**: Hartă / Hartă optimizată / Doctor WiFi — înlocuiesc meniul hover „Vizualizare ▾”. Tab-ul activ are linia albastră sus (`Tag` = `IsXViewActive`). În dreapta tab-urilor: Generează heatmap, Optimizează (AI), Comută panoul.
- **Breadcrumbs** sub tab-uri: unealta activă, rețeaua selectată (+ trend la Auto-Scan), alerta de semnal, butonul Zone moarte.
- **Panou jos** (redimensionabil, maximizabil): TERMINAL (Network Terminal, mutat din zona centrală) și JURNAL (istoricul mesajelor de stare, cu oră — `MainViewModel.StatusLog`, max. 500).
- **Secondary sidebar** (dreapta, 300 px): panoul ANALIZĂ AI OPTIMIZARE, vizibil doar pe Hartă optimizată.
- **Status bar**: rețeaua selectată (semnal, bandă, canal; click → lista de rețele), scanare / Auto-Scan, numărul de puncte, alerta de semnal, mesajul de stare (textul complet în tooltip și în JURNAL), scara (verde = calibrat), modul Basic / Expert (click = comută), terminalul.
- **Paleta de comenzi** (Ctrl+Shift+P sau F1, ori click pe command center): ~33 de comenzi, căutare fără diacritice („salveaza” găsește „Salvează”), ↑/↓, Enter, Esc.

### Scurtături tastatură (v2.8)
| Tastă | Acțiune |
|---|---|
| Ctrl+Shift+P / F1 | Paletă de comenzi |
| Ctrl+B | Comută sidebar-ul |
| Ctrl+J | Comută panoul de jos |
| Ctrl+` | Terminal de rețea |
| Ctrl+1 / 2 / 3 | Hartă / Hartă optimizată / Doctor WiFi |
| Ctrl+S / Ctrl+O | Salvează / deschide proiect |
| Ctrl+Z / Ctrl+Y | Anulează / refă (în afara câmpurilor de text) |
| F5 / F6 | Scanează rețelele / poziție optimă router (AI) |
| R / Shift+R, Esc, scroll | Rotire, resetare poziție, zoom pe hartă |

### Temă (Dark Modern)
Paleta e în `App.xaml`, cu aceleași chei ca înainte (`BgBase`, `BgPanel`, `Accent` …), deci toate ferestrele o preiau: editor `#1F1F1F`, bare și sidebar `#181818`, carduri `#252526`, borduri `#2B2B2B`, accent `#0078D4`, text `#CCCCCC`, succes `#73C991`, eroare `#F14C4C`, avertizare `#CCA700`. Stiluri noi globale: meniu și meniu contextual, ComboBox, CheckBox, scrollbar de 10 px (ca în VS Code), secțiuni pliabile cu chevron. Culorile hărții (heatmap, materiale, markere) au rămas neschimbate.

### CentralViewMode switching
- Tab-urile editorului, meniul Vizualizare, paleta de comenzi sau Ctrl+1 / 2 / 3
- Moduri: `Normal`, `Optimized`, `Doctor` — `Sysadmin` a fost eliminat în v2.8 (terminalul e în panoul de jos)
- Alegerea unei unelte din sidebar sau pornirea desenului aduce tab-ul Hartă în față

---

## 6. Modele de date cheie

### WifiNetwork
```csharp
SSID, BSSID, SignalStrength (dBm), Channel
// Computed:
SignalQuality (0-100%), EstimatedSnr, BandLabel (2.4G/5G/6G), ShortBssid, SnrQuality
```

### SurveyPoint
```csharp
double X, Y
List<WifiNetwork> DetectedNetworks
DateTime Timestamp
```

### MapElement
```csharp
ElementType Type  // Router, Fridge, Microwave, ConcreteWall, BrickWall, WoodDoor, TV
double X, Y
int SignalPenalty  // Router=0, Fridge=15, Microwave=8, ConcreteWall=12, BrickWall=6, WoodDoor=3, TV=5
RouterLink? Network  // [v2.10] doar routere: SSID, BSSID-uri, benzi, standard WiFi
```

### CoverageStats (record)
```csharp
double ExcellentPercent, GoodPercent, FairPercent, PoorPercent, DeadZonePercent
double AverageSignal, UniformityScore, AvgWallCount
int TotalSamples
// Computed: OverallScore, EstimatedThroughputMbps
```

---

## 7. Stilizare globală (App.xaml)

- **Temă:** Dark Modern (v2.8, după tema implicită VS Code), bară de titlu proprie prin `WindowChrome` — detalii în secțiunea 5
- **Culori principale:** BgBase #1F1F1F (editor), BgPanel #181818 (bare, sidebar), BgSection #252526, BgCard #2A2A2A, BgHover #2A2D2E, BgActive #04395E, BgInput #313131
- **Accent:** #0078D4 (hover #026EC1, link #4DAAFC)
- **Text:** Primary #CCCCCC, Bright #E7E7E7, Secondary #ABABAB, Muted #8B8B8B, Disabled #5A5A5A
- **ScrollBar global:** 10px, fără săgeți, colțuri drepte, thumb #79797966 → hover #646464B3 → drag #BFBFBF66 (ca în VS Code)
- **ToolTip:** background #202020, border #454545, colțuri 4px
- **Noi în v2.8:** stiluri globale pentru MenuItem (bară de meniu + submeniu, gesture text), ContextMenu, ComboBox, CheckBox, Expander de sidebar (chevron, titlu 11px bold); `IconButton` pentru acțiunile din titlurile panourilor
