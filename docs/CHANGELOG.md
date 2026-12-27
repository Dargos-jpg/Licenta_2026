# Changelog — WiFi Signal Optimizer

Toate modificările față de versiunea predată la teză (commit `60ed887 — Versiune finala licenta`).  
Rezultatele testelor și comparația între versiuni (v2.1 vs v2.4, mesh v2.5, verificările v2.6 – v2.10): [TEST_RESULTS.md](TEST_RESULTS.md).

---

## [v2.10.0] — Routerul marcat pe hartă, predicție fără măsurători, căutare limitată la casă

Pornind de la testarea pe date reale: pe rețeaua DIGI-JCn4 la 2,4 GHz (cu WiFi 7 MLO), routerul actual a fost „găsit” la 23 m de locul real, în afara apartamentului. Detalii în [BUGLOG.md](BUGLOG.md) (BUG-2026-041, BUG-2026-042, DESIGN-2026-009, NOTE-2026-003), teste în [TEST_RESULTS.md](TEST_RESULTS.md), secțiunea 13.

### Adăugat
- **Routerul de pe hartă legat de o rețea** (nou `Models/RouterLink.cs`, nou dialog `Views/RouterLinkDialog.xaml`):
  - la plasarea iconiței „Router” se deschide dialogul „ROUTERUL TĂU · Rețea și standard WiFi”: lista rețelelor scanate, grupate pe dispozitiv (același router, benzi diferite → un singur card, ex. „DIGI-JCn4 · 2.4G + 5G”), plus varianta „Router fără rețea”;
  - se alege standardul WiFi (WiFi 4 … WiFi 7); aplicația propune unul după benzile văzute (6 GHz → WiFi 6E, doar 5 GHz → WiFi 5, altfel WiFi 6). Biblioteca de scanare nu dă tipul PHY, deci propunerea trebuie confirmată;
  - Anulare = routerul nu se plasează; click dreapta pe iconiță = editare legătură; tooltip-ul arată rețeaua, benzile și standardul;
  - legătura se salvează în proiect (`MapElement.Network`); proiectele vechi se deschid fără probleme.
- **Mod predicție, fără puncte de măsurare**: cu pereții desenați și routerul marcat pe hartă, „Poziție Optimă Router” simulează acoperirea cu parametrii impliciți ai benzii. Panoul și bara de stare spun „PREDICȚIE … precizie tipică ±8 dB” și recomandă 3–5 puncte de măsurare pentru calibrare (lângă router, în camere diferite și în cea mai îndepărtată). Secțiune nouă în OPTIMIZARE AI: „FĂRĂ MĂSURĂTORI (PREDICȚIE)”.
- **Verificarea calității măsurătorilor** (nou `Services/MeasurementQuality.cs`): valori „înghețate” (≥ 5 puncte la rând cu exact aceeași valoare, din cache-ul Windows) sau prea uniforme (abatere standard < 2,5 dB) → mesaj „Măsurători nesigure”, iar măsurătorile nu mai sunt folosite pentru localizare și calibrare.
- **A doua bandă a aceluiași router**: dacă măsurătorile benzii alese sunt nesigure, aplicația caută aceeași rețea pe altă bandă (5 → 2,4 → 6 GHz) cu măsurători bune și același dispozitiv (`WifiNetwork.IsSameDevice`, BSSID-uri la cel mult 16 adrese distanță). Localizează și calibrează routerul pe ea, apoi transferă calibrarea pe banda cerută.

### Modificat
- **Căutarea routerului actual** se face doar în casă (dreptunghiul pereților ∪ punctele) sau, fără pereți, în dreptunghiul punctelor ± 3 m. Înainte se căuta pe toată harta (BUG-2026-041).
- **Aria de interes** (scor și statistici): cu pereți desenați = dreptunghiul pereților ∪ punctele, nu „punctele + 1 m” (BUG-2026-042). Fără pereți, comportamentul rămâne cel din v2.9.
- **Zona de căutare a pozițiilor noi**: dreptunghiul punctelor (≥ 3 puncte), altfel casa, altfel 60% din mijlocul hărții.
- Optimizarea pornește și cu 0–1 puncte, dacă există pereți și router marcat pe hartă. Routerele legate de alte rețele sunt ignorate la optimizarea unei rețele.

### Verificat
- Datele reale (18 puncte la 5 GHz, 16 puncte la 2,4 GHz): routerul de 2,4 GHz nu mai e la 23 m. Măsurătorile de 2,4 sunt marcate nesigure (7 puncte la rând cu −56 dBm, abatere 1,7 dB), routerul e localizat pe 5 GHz la (306, 230), iar calibrarea se transferă pe 2,4 GHz.
- Cu aria limitată la pereți, la 5 GHz varianta #1 e la 0,3 m de routerul actual (35 vs 36 de puncte).
- Predicția fără măsurători față de cele 18 puncte reale: eroare medie 4,5 dB.
- Regresie: v2.6 (23/23), v2.7 (11/11), casa sintetică și casa mică neschimbate. Pe casa mare din testul mesh (fără pereți exteriori), aria se schimbă și rezultatele se mută cu 0–1,8 dB (vezi TEST_RESULTS §13.4).
- `dotnet build`: 0 avertismente, 0 erori; aplicația pornește.

---

## [v2.9.0] — Optimizare care ține cont de măsurători (corecție locală)

Pornind de la o observație din testarea pe date reale („AI-ul tinde să aleagă varianta din mijloc”): după calibrare, căutarea folosea numai modelul, iar abaterile măsurate se pierdeau. Detalii în [BUGLOG.md](BUGLOG.md) (DESIGN-2026-008, BUG-2026-040, NOTE-2026-002), teste în [TEST_RESULTS.md](TEST_RESULTS.md), secțiunea 12.

### Adăugat
- **Corecție locală din măsurători** (pasul 2a, nou `Services/RouterOptimizationService.Correction.cs`):
  - se calculează abaterea modelului calibrat în fiecare punct măsurat, `măsurat − simulat`;
  - abaterea se întinde în jurul punctului (gaussian, σ = 1,5 m), iar 50% din ea se adaugă semnalului simulat pentru orice poziție candidat;
  - excepții: punctele sub 1 m de router; abaterile se limitează la ±15 dB; corecția cere minimum 5 puncte;
  - se aplică doar pe banda măsurată (nu și la transferul pe altă bandă sau în modul WiFi 7 MLO) și nu se aplică legăturilor backhaul dintre nodurile mesh.
- **Explicație nouă în panoul AI**: dacă o zonă e cu ≥ 8 dB mai slabă decât modelul, varianta #1 arată „Măsurătorile arată că zona din stânga-sus are semnal cu 11 dB mai slab decât prezice modelul — poate lipsește din schiță un perete, o ușă sau o mobilă mare.”
- **Bara de stare**: „corecție locală din N măsurători (abatere maximă −X / +Y dB)”.
- **Câștig mic = spus direct**: când varianta #1 are cel mult 3 puncte peste poziția actuală, mesajul e „diferență în marja de eroare a modelului: poziția actuală e practic la fel de bună”.

### Modificat
- **Ponderea „poziție centrală”** scade de la 15% la 5% când corecția e activă. Celelalte criterii cresc proporțional: semnal minim 55,9%, uniformitate 39,1%; cu zone prioritare, toate se scalează × 95/85.
- **Punctele pe care se calculează scorul** (BUG-2026-040):
  - grilă de 1 m pe aceeași arie ca statisticile din panou (punctele + 1 m, inclusiv marginile și colțurile);
  - înainte: grilă de 120 px doar în dreptunghiul punctelor, adică 6 m la 20 px/m.
- `SignalAt` = model + corecție. Noul `ModelSignalAt` = doar modelul, folosit pentru calculul abaterilor și pentru backhaul.

### Verificat
- Datele reale din apartament (18 puncte, 5 GHz): varianta #1 nu mai e mutată 2,3 m în centru cu „+8 puncte”. E la 1,6 m, cu doar +3 puncte, și panoul spune că poziția actuală e practic la fel de bună. Zona stânga-sus e semnalată cu -11 dB față de model.
- Casă sintetică fără obstacole ascunse: rezultate practic identice (-58,4 / -58,5 dBm).
- Aceeași casă cu o cameră ascunsă (pereți de 10 dB nedesenați): cel mai slab punct real urcă de la -69,1 dBm (v2.8) la -67,6 dBm (v2.9) în medie, pe 10 rulări, și nu e mai rău în niciuna.
- Regresie: testele v2.6 (23/23) și v2.7 (11/11) trec. Rezultatele v2.4 și mesh se schimbă doar din cauza grilei noi de evaluare, la valori egale sau mai bune; Simulated Annealing rămâne la nivelul căutării exhaustive.
- `dotnet build`: 0 avertismente, 0 erori; aplicația pornește.

---

## [v2.8.0] — Interfață în stil Visual Studio Code (tema Dark Modern)

Interfața a fost reorganizată după modelul Visual Studio Code: aceleași funcții, așezate altfel, cu tema „Dark Modern”. Codul de calcul (optimizare, heatmap, Doctor, terminal) nu s-a schimbat. Un bug găsit în timpul refacerii e descris în [BUGLOG.md](BUGLOG.md) (BUG-2026-039), iar verificările în [TEST_RESULTS.md](TEST_RESULTS.md), secțiunea 11.

### Adăugat — layout
- **Bară de titlu proprie** (`WindowChrome`): logo, meniu (Fișier / Editare / Vizualizare / Rețea / Analiză / Ajutor), câmp de căutare central („command center”) și butoane minimizare / maximizare / închidere. Fereastra se poate trage, redimensiona și lipi de margini (snap) ca înainte; maximizată, conținutul nu mai iese în afara ecranului (`Window_StateChanged`)
- **Paletă de comenzi** (Ctrl+Shift+P sau F1, ori click pe câmpul din bara de titlu): ~33 de comenzi, căutare fără diacritice, navigare cu ↑ / ↓ / Enter / Esc
- **Activity bar** (stânga): Rețele Wi-Fi, Plan și unelte, Optimizare AI, Proiect; jos Ghid (modul Basic) și Setări (meniu contextual). Click pe iconița activă ascunde bara laterală
- **Bară laterală** (350 px, redimensionabilă; sub 120 px se ascunde): 4 vizualizări cu secțiuni pliabile — SCANARE și REȚELE VIZIBILE (n); PLAN DE ÎNCADRARE și UNELTE; ANALIZĂ ȘI SETĂRI; FIȘIER ȘI ISTORIC
- **Tab-uri de editor**: Hartă / Hartă optimizată (activ după optimizare) / Doctor WiFi, cu linie de accent pe tab-ul activ; acțiuni rapide în dreapta (heatmap, optimizare, panou)
- **Breadcrumbs** sub tab-uri: unealta activă, rețeaua, trendul, alerta și butonul „Zone moarte”
- **Panou jos** (Ctrl+J, redimensionabil, maximizabil): tab-ul TERMINAL (Network Terminal, Ctrl+` îl deschide cu focus în câmpul de comandă) și tab-ul JURNAL — istoricul mesajelor din bara de stare, cu oră (ultimele 500, `MainViewModel.StatusLog`)
- **Panoul AI** rămâne în dreapta, ca „secondary side bar”
- **Status bar** albastră: rețeaua (click → lista de rețele), scanare / auto-scan, numărul de puncte (click → Plan și unelte), alerta, terminal, „Mod: Basic / Expert” (click comută), scara cu indicator de calibrare (click → calibrare), ultimul mesaj (click → Jurnal)
- **Scurtături noi**: Ctrl+B (bara laterală), Ctrl+J (panou), Ctrl+` (terminal), Ctrl+1 / 2 / 3 (tab-uri), Ctrl+S / Ctrl+O (proiect), F5 (scanare), F6 (heatmap). Lista completă: Ajutor → Scurtături tastatură

### Modificat — temă
- `App.xaml` rescris cu paleta Dark Modern: editor #1F1F1F, panouri #181818, accent #0078D4, text #CCCCCC; aceleași chei de resurse, plus `BgInput`, `TextBright`, `BorderStrong`, `MenuBg`, `MenuBorder`
- Stiluri globale noi: MenuItem (bară + submeniu), ContextMenu, Separator, ComboBox, CheckBox, Expander de sidebar, `IconButton`, DataGrid fără rânduri alternante, ScrollBar 10 px ca în VS Code
- Culorile din `DoctorPanelView`, `SysadminTerminalView`, `CalibrationDialog` și `ZoneDialog` au fost trecute pe noua paletă
- Font: Segoe UI peste tot (Consolas rămâne doar la legendă și comenzile rapide ale terminalului), mărimi minime 10–11 px în loc de 8–9 px; `TextFormattingMode=Display` pentru text clar
- Texte actualizate: indicațiile spre unelte („Din Plan și unelte → UNELTE …”), ghidul Basic (F5), mesajele goale cu încadrare pe mai multe rânduri

### Eliminat
- Meniul „Vizualizare” care se deschidea la hover din bara de sus și codul „Options Menu” din `MainWindow.xaml.cs` (înlocuite de meniu, activity bar și paletă)
- `CentralViewMode.Sysadmin`, `IsSysadminViewActive` și `SwitchToSysadminView` — terminalul nu mai ocupă zona centrală, e în panoul de jos

### Comportament
- Alegerea unei unelte de desen (sau „Desenează peste plan” / „Grilă nouă”) comută automat pe tab-ul Hartă, pentru că uneltele sunt acum vizibile din orice tab (DESIGN-2026-006); mesajele din bara de stare rămân în tab-ul JURNAL (DESIGN-2026-007)

### Corectat
- **Butonul „Zone moarte” pornește overlay-ul** (BUG-2026-039): `IsChecked` legat `OneWay`; înainte, binding-ul TwoWay și handler-ul Click inversau amândouă valoarea, așa că overlay-ul nu se aprindea niciodată

### Verificat
- `dotnet build`: 0 avertismente, 0 erori; aplicația pornește fără `errors.log`
- Testele v2.6 (23/23) și v2.7 (11/11) trec în continuare
- Tur automat al interfeței cu capturi de ecran: toate vizualizările, meniul, paleta, fereastra maximizată, un proiect de test complet (heatmap, optimizare, Doctor, Jurnal)

---

## [v2.7.0] — A doua verificare: 6 imperfecțiuni rezolvate

O a doua trecere prin cod după v2.6. Detaliile sunt în [BUGLOG.md](BUGLOG.md) (BUG-2026-033 … 038, NOTE-2026-001), iar testele în [TEST_RESULTS.md](TEST_RESULTS.md), secțiunea 10.

### Corectat
- **Proiectul salvat păstrează planul casei** (BUG-2026-033): `MainWindow.CollectSketchAndSave` salvează planul afișat (`FloorPlan`: imaginea importată sau schița deja setată ca plan). Randarea pe alb a pereților se face doar pentru o schiță care nu e încă plan. `MainViewModel.SaveProjectWithSketch` permite salvarea și fără puncte, dacă există plan sau obstacole. Mesajul de confirmare (`ProjectService`) include „planul casei”
- **O eroare la mesh nu mai anulează optimizarea** (BUG-2026-034): pasul 4b (mesh) din handler-ul „Optimizează” are propriul `try/catch`. Pozițiile pentru un singur router rămân afișate, iar motivul erorii apare într-un mesaj de avertizare
- **Doctor: diagnostic automat la schimbarea rețelei** (BUG-2026-035): `OnSelectedNetworkChanged` rulează `AnalyzeNetwork` când vizualizarea Doctor e activă (nu în timpul unei scanări) și notifică `ShowDoctorNoNetwork`
- **Nume de fișier valide la export** (BUG-2026-036): nou `ReportExportService.SafeFileNamePart(text, fallback)`, folosit de exportul PDF Doctor și de exportul heatmap PNG
- **Avertizare pentru puncte din aceeași scanare** (BUG-2026-037): contor `_scanGeneration` / `_lastRecordedScanGeneration` în `MainViewModel`. `RecordPoint` avertizează în bara de stare când un punct nou repetă valorile punctului anterior
- **Căutare corectă pentru măsurători pe un hol** (BUG-2026-038): `GenerateBoundedCandidateGrid` tratează fiecare axă separat (nou `AxisValues`); o axă îngustă se reduce la linia de mijloc, în loc de un singur candidat pentru toată căutarea

### Notat (fără modificare)
- `DoctorReportWindow` nu mai e folosit (NOTE-2026-001)

### Verificat
- `dotnet build`: 0 avertismente, 0 erori; aplicația pornește fără erori
- 11 verificări noi (TEST_RESULTS §10.1) + cele 23 din v2.6, toate trecute
- Regresie: rezultatele v2.4 (5 seturi) și mesh v2.5 sunt identice numeric cu cele din v2.6

---

## [v2.6.0] — Verificare completă: 17 buguri rezolvate

După cele 4 etape, a fost verificat tot codul aplicației. Detaliile fiecărui bug (simptom → cauză → fix → lecție) sunt în [BUGLOG.md](BUGLOG.md) (BUG-2026-016 … 032), iar testele de confirmare în [TEST_RESULTS.md](TEST_RESULTS.md), secțiunea 9.

### Corectat — calcule și model
- **Obstacolele nu se mai dublează** la mutare sau la click (BUG-2026-016): iconița ține referința la `MapElement`, mutarea trece prin `MainViewModel.MoveMapElement` (cu Undo/Redo)
- **Calibrare corectă pe Windows în română** (BUG-2026-017): „5.0” și „5,0” sunt amândouă 5 m (`CalibrationDialog.TryParseMeters`); înainte „5.0” era citit ca 50 m
- **Pereții nu mai sunt „transparenți” în vârfuri** (BUG-2026-022): `LinesIntersect` folosește intervalul semi-deschis `[0, 1)` pe segmentul de perete
- **Materialul pereților desenați contează** (BUG-2026-023): nou `WallSegment(X1, Y1, X2, Y2, LossFactor)` în `PropagationModel`; factorul vine din culoarea stroke-ului (`WallMaterialFactors`: beton ×2.4, cărămidă ×1.2, ușă ×0.6, frigider ×3, microunde ×1.6, TV ×1); peretele standard rămâne ×1, deci rezultatele vechi nu se schimbă
- **Fără rețele inventate** (BUG-2026-024): scanerul real nu mai returnează date simulate la listă goală sau eroare
- **Doctor** (BUG-2026-027): canalul curent rămâne recomandat la egalitate; canalele 5 GHz 120–132 / 144 / 169–177 sunt analizate; rețeaua nu mai e propriul vecin
- **Praguri afișate = praguri calculate** (BUG-2026-028): PDF, legendele heatmap și tooltip-ul folosesc -55 / -70 / -80 / -90 dBm; creșterea zonelor moarte e roșie în PDF

### Corectat — stabilitate
- **Terminal:** Ctrl+C / Stop nu mai închid aplicația; o singură comandă rulează odată (BUG-2026-018); operatorii shell în argumente sunt respinși, stderr redirecționat (`2>&1`), gateway IPv4 la `router open`, IP validat la `dns set` (BUG-2026-031)
- **Handler global de erori** în `App.xaml.cs` (BUG-2026-019): mesaj + log în `%LocalAppData%\WifiSignalOptimizer\errors.log`, aplicația continuă
- **Proiectele în format vechi se încarcă din nou** (BUG-2026-025): `ProjectService.ParseProjectJson`, folosit de încărcarea manuală și de cea automată

### Corectat — interfață
- Scurtăturile hărții (R, Esc, Ctrl+Z/Y) nu se mai declanșează când scrii într-un câmp de text (BUG-2026-020)
- Undo/Redo pentru pereții trasați cu linie dreaptă și pentru ștergerile cu radiera (BUG-2026-021)
- Raportul Doctor nu mai dispare la fiecare scanare / Auto-Scan (BUG-2026-026)
- Reset complet: zone moarte la plan nou, rezultatele optimizării la „Șterge punctele”, obstacolele la „Plan grilă nou” (BUG-2026-029)
- Fără punct „fantomă” la click înainte de scanare (BUG-2026-030)
- Mărunte (BUG-2026-032): „S-a găsit”, nume pentru cărămidă/ușă/TV, lățimea barelor de distribuție, canalele 5 GHz 169–177, protecție DPI, eticheta peretelui standard „-5 dBm”, mesaj „nicio rețea găsită”

### Eliminat (cod mort)
- `DrawOptimalRouterIndicator`, `AddElementToCanvas` + `AddRouter/Fridge/Microwave/ConcreteWall_Click` (neconectate în XAML), `OptimizedHeatmapReadyMessage`, `WifiScannerService.FormatBssid`

### Verificat
- `dotnet build`: 0 avertismente, 0 erori; aplicația pornește fără erori
- 23 de verificări automate pe codul real, toate trecute (TEST_RESULTS §9.2)
- Regresie: rezultatele v2.4 (5 seturi) și mesh v2.5 sunt identice cu cele dinainte (TEST_RESULTS §9.3)

---

## [v2.5.0] — Planificare mesh cu mai multe noduri: Simulated Annealing + backhaul (Etapa 4)

Ultima etapă din planul de „optimizare AI personalizabilă”: pentru case mari, unde un singur router nu ajunge, AI-ul planifică un sistem mesh (router principal + 1–3 noduri satelit) și explică fiecare legătură dintre noduri.

### Adăugat

#### `Models/MeshPlan.cs` (fișier nou)
- `MeshNode(Position, IsMain, ParentIndex, BackhaulDbm)` — un nod al planului; sateliții au nodul părinte și semnalul legăturii wireless (backhaul)
- `MeshSettings(Nodes, KeepMainFixed)` — numărul total de noduri (routerul principal inclus) și dacă routerul principal rămâne pe loc
- `MeshOption` — chips Fără / 2 / 3 / 4 noduri
- `MeshSearchInfo` — cum a fost găsit planul (iterații SA, mutări acceptate, scor greedy de pornire → scor final; sau numărul de combinații evaluate exhaustiv)

#### `Services/RouterOptimizationService.Mesh.cs` (fișier nou, `partial class`)
- **`OptimizeMesh(settings, currentRouter, measuredPoints, singleResults)`** — rulează după `Optimize()`, pe același model calibrat, aceleași zone și restricții:
  1. **pornire greedy:** routerul principal (fix = routerul actual, altfel cea mai bună poziție unică), apoi fiecare satelit pe punctul din grila de 40 px care crește cel mai mult scorul
  2. **Simulated Annealing:** 3000 iterații; la fiecare pas se mută un nod cu un pas gaussian care scade odată cu temperatura (de la 1/4 din suprafață la 5 px); un plan mai slab e acceptat cu probabilitatea `exp(Δ/T)` (criteriul Metropolis), T scade geometric 0.05 → 0.0005; seed fix (42), deci același proiect dă același plan
  3. **locuri posibile marcate:** toate combinațiile de noduri sunt evaluate exhaustiv (optim exact); limită 200.000 de combinații, cu mesaj clar
- **Modelul clientului:** semnalul într-un punct = maximul dintre noduri (clientul trece pe nodul cel mai puternic) — `BestSignal()`
- **Backhaul:** arbore cu rădăcina în routerul principal, construit ca algoritmul lui Prim pe legăturile cele mai puternice; fiecare satelit primește scor 1 la ≥ -65 dBm și 0 la ≤ -80 dBm; un nod sub -80 dBm e practic deconectat → scorul planului se înjumătățește
- **Scor mesh:** fără zone: semnal minim 50% + uniformitate 30% + backhaul 20%; cu zone: zone 40% + semnal minim 25% + uniformitate 15% + backhaul 20% (backhaul-ul înlocuiește criteriul de poziție: un satelit la margine e normal, o legătură slabă între noduri nu)
- **Performanță:** semnalul fiecărui nod către toate punctele de evaluare e un rând (`double[]`); la mutarea unui nod se recalculează doar rândul lui. Plan cu 2–4 noduri: ~100–130 ms
- **Explicații:** planul (principal fix / mutat + sateliți), scorul pe criterii, comparația în dBm cu cel mai bun router unic și cu routerul actual, zonele prioritare, fiecare legătură („Nodul 3 se leagă de nodul 2: -62 dBm (bună)”), cum a fost găsit planul (SA: scor greedy → scor final), notă onestă când câștigul față de un singur router e sub 2 dB
- `AnnealingSeed` — seed-ul SA, public doar pentru testele de stabilitate

#### `RouterCandidate`
- `MeshNodes`, `BackhaulScore`, `MeshSearch`, `IsMesh`, `Transmitters` (un router sau toate nodurile)
- `MeshRank = 100` — planul mesh e separat de pozițiile 0..N (cheie în cache-ul de heatmap-uri)
- Titlu „Mesh · 3 noduri”, rezumat „67/100 · 100% acoperire · backhaul min -62 dBm”

#### Interfață
- **Sidebar → Analiză avansată → „NODURI MESH”:** chips Fără / 2 / 3 / 4 noduri + checkbox „Routerul principal rămâne pe loc” (activ doar cu mesh)
- **Harta optimizată:** nodurile mesh în cyan (`#22D3EE`) — principal cu icon router, sateliți cu icon access point, numerotați în ordinea lanțului backhaul; liniile backhaul colorate după calitate (verde ≥ -65, chihlimbar ≥ -75, roșu sub) cu valoarea în dBm. Neselectat, planul apare semi-transparent cu insigna „M”; click pe orice nod îl selectează
- Planul mesh apare primul în „POZIȚII RECOMANDATE” (icon cyan) și e selectat automat; cele 5 poziții pentru un singur router rămân pentru comparație
- Heatmap-ul optimizat pentru mesh arată, în fiecare punct, nodul cel mai puternic
- Status: „plan mesh 3 noduri (67/100) + 5 poziții recomandate”; dacă routerul principal trebuia să rămână pe loc, dar nu e cunoscut, e plasat și el optim și utilizatorul e anunțat

### Modificat
- `Simulate`, `SimulateCoverage` și `GenerateOptimizedHeatmap` primesc o listă de emițătoare (un router = listă cu un element); pereții traversați se numără de la nodul care servește punctul
- `BuildReasons`: linia unei zone prioritare e acum în `ZoneReason()`, folosită și de explicațiile mesh
- `RequestOptimalRouterMessage` are în plus `Mesh` (`MeshSettings`)
- Fără mesh (implicit „Fără”), optimizarea e identică cu v2.4

---

## [v2.4.0] — Restricții practice: locuri posibile, rază maximă de mutare, alegerea benzii (Etapa 3)

Etapa 3 din planul de „optimizare AI personalizabilă”: recomandările țin cont de unde **poate** fi pus routerul în realitate (priză, priză de rețea, lungimea cablului) și de banda pentru care se planifică acoperirea.

### Adăugat

#### `Models/OptimizationConstraints.cs` (fișier nou)
- `CandidateSpot` — loc posibil pentru router (nume, X, Y), marcat de utilizator
- `OptimizationConstraints(Spots, MaxRelocationM)` — restricțiile trimise optimizării (`None` = fără restricții)
- `BandOption` — Auto / 2.4 / 5 / 6 GHz (Auto = banda rețelei selectate)
- `RelocationOption` — Oriunde / 2 / 3 / 5 / 8 m
- Locurile posibile se salvează în proiect (`ProjectData.CandidateSpots`); proiectele mai vechi se încarcă fără ele

#### `RouterOptimizationService`
- **Mod „locuri posibile”:** dacă există locuri marcate, AI-ul evaluează **doar** acele locuri (cu același scor multi-criteriu, zone incluse) și le ordonează; locurile din zone interzise sau din afara razei de mutare sunt excluse (mesaj clar dacă nu rămâne niciunul)
- **Rază maximă de mutare** față de routerul actual (marcat sau estimat):
  - orice poziție (grilă coarse, rafinare fine, locuri) trebuie să fie în cerc — `IsAllowed()`
  - cercul primește propria grilă de candidați (`RelocationCandidates`, ~4 pași pe rază + centrul), pentru că grila de 40px e prea rară pentru 1–2 m
  - distanța minimă între variantele Top-5 scade la jumătate din rază (altfel într-un cerc de 2 m ar rămâne o singură variantă)
  - fără router actual cunoscut, limita e ignorată și utilizatorul e anunțat în status
- **`TransferCalibrationTo(band)`** — planificare pe altă bandă decât cea măsurată: calibrarea (offset TX și raport n) învățată pe banda măsurată se aplică profilului benzii alese, la fel ca în modul MLO (ex: TX 17.5 → 20.5 dBm, n 2.61 → 3.07 la 2.4 → 5 GHz)
- `RouterCandidate.SpotName` — titlul devine „#1 · Priză hol” în modul locuri posibile
- Motive noi în explicații: „Locul posibil „Priză hol” marcat de tine — comparat cu celelalte 3 locuri.”, „Respectă limita de mutare: 1.9 m din maximum 2 m față de routerul actual.”

#### Interfață
- **Trusa de unelte → „Loc posibil router”** (icon priză, chihlimbar) — click pe hartă adaugă „Loc 1”, „Loc 2”…
- **Sidebar → Analiză avansată:**
  - „BANDĂ OPTIMIZARE” — chips Auto / 2.4 / 5 / 6 GHz (dezactivate în modul WiFi 7 MLO)
  - „MUTARE MAXIMĂ ROUTER” — chips Oriunde / 2 / 3 / 5 / 8 m
  - „LOCURI POSIBILE ROUTER” — lista locurilor, cu ștergere
- Locurile apar pe ambele hărți; pe harta optimizată se desenează **cercul razei de mutare** în jurul routerului actual
- Status după optimizare: banda folosită, transferul calibrării, numărul de locuri evaluate, limita de mutare (sau faptul că a fost ignorată)

### Modificat
- La planificarea pe altă bandă decât cea măsurată:
  - „Înainte” = routerul actual **simulat pe banda aleasă** (măsurătorile reale sunt pe altă bandă și nu mai sunt o comparație corectă)
  - rezultatele „azi (măsurat)” ale zonelor prioritare nu se mai afișează, din același motiv
- `RequestOptimalRouterMessage` are în plus `TargetBand` și `Constraints`
- Fără restricții, căutarea e identică cu v2.3: `IsAllowed` se reduce la verificarea zonelor interzise și nu se adaugă candidați suplimentari

---

## [v2.3.0] — Optimizare AI personalizabilă: zone, cerințe de semnal, Top-5 poziții explicate (Etapa 2)

Etapa 2 din planul de „optimizare AI personalizabilă” (inspirat din fluxul Ekahau: zone de cerințe + design pe baza lor). Utilizatorul spune AI-ului **unde contează semnalul și cât de mult**, iar AI-ul răspunde cu mai multe variante, fiecare cu motivele concrete ale alegerii.

### Adăugat

#### Zone de optimizare — `Models/OptimizationZone.cs` (fișier nou)
- `ZoneKind`: **Prioritară** (semnal țintă), **Ignorată** (nu contează la acoperire), **Interzisă** (routerul nu poate fi pus acolo)
- `OptimizationZone`: dreptunghi în coordonatele hărții + nume, țintă dBm, preset, importanță 1–3
- `SignalRequirementPresets` — cerințe pe tip de utilizare (praguri uzuale de design WiFi):
  - Gaming / Streaming 4K: ≥ -60 dBm
  - Apeluri video: ≥ -67 dBm
  - Navigare / Email: ≥ -70 dBm
  - Smart home / IoT: ≥ -75 dBm
- Zonele se salvează în proiect (`ProjectData.Zones`); proiectele mai vechi se încarcă fără zone

#### Rezultatul optimizării — `Models/RouterCandidate.cs` (fișier nou)
- `RouterCandidate`: poziție, scor total + componente (semnal minim, uniformitate, poziție, zone), statistici, cel mai slab punct, distanța față de routerul actual, **lista de motive**
- `ZoneResult`: pentru fiecare zonă prioritară — semnal mediu/minim simulat, % din zonă care atinge ținta, valorile măsurate azi (IDW), pereți traversați
- Rank 0 = routerul actual (referință), 1..5 = recomandări

#### `RouterOptimizationService.Optimize()` — Top-N poziții explicate
- Căutare ierarhică neschimbată (coarse 40px → fine 5px), dar păstrează **cele mai bune 5 poziții distincte** (selecție greedy cu distanță minimă `max(1.5 m, 60px)` între ele)
- Zonele **interzise** sunt excluse din candidați (excepție clară dacă toată harta e interzisă)
- Zonele **ignorate** sunt excluse din punctele de evaluare și din statistici
- **Scor cu zone prioritare:** zone 40% + semnal minim 25% + uniformitate 20% + poziție 15% (fără zone rămâne 50/35/15)
  - scor zonă = 0.7 × fracția care atinge ținta + 0.3 × credit parțial `clamp((s − (țintă − 15)) / 15)`, ponderat cu importanța 1–3
- **Motive generate** (în română), de ex.:
  - „✓ Birou: -52 dBm în medie, 100% din zonă ≥ -60 dBm (acum: -64 dBm, 12%).”
  - „Cel mai slab punct din casă: -56 dBm (cu 6 dB mai bun decât acum).”
  - „Cu 3 puncte sub varianta #1, în principal pentru că acoperirea e mai puțin uniformă. Avantaj: e cu 2.8 m mai aproape de routerul actual.”
- `FindOptimalPosition()` păstrat ca wrapper (prima poziție din Top-N)

#### `PropagationModel` — suport pentru zone
- `CoverageSamples(..., zones)` exclude zonele ignorate
- `AreaOfInterest()` — aria măsurată + 1 m, extinsă să includă zonele prioritare desenate în afara ei
- `ZoneSamples()` — eșantionarea unei zone (~25 puncte)

#### Interfață
- **Trusa de unelte → „ZONE OPTIMIZARE AI”:** 3 unelte noi (Zonă prioritară / ignorată / interzisă router) — drag dreptunghi pe hartă, Esc anulează
- **`Views/ZoneDialog.xaml`** (fișier nou) — după desenarea unei zone prioritare: nume, tip de utilizare (preset), importanță (mică / normală / mare); stil identic cu `CalibrationDialog`
- **Sidebar → Analiză avansată:** lista zonelor (culoare după tip, descriere, buton ștergere)
- **Zonele se văd pe ambele hărți** (normal + optimizat): albastru = prioritară, gri = ignorată, roșu = interzisă
- **Hartă optimizată — toate pozițiile deodată:**
  - poziția selectată: opacă, verde, cu inel și eticheta „RECOMANDAT · 86/100”
  - celelalte recomandări: semi-transparente, cu număr (badge) și scor
  - routerul actual: gri, „ACTUAL”
  - linie punctată routerul actual → poziția selectată, cu „mută ~5.7 m”
  - **click pe orice router** → îl selectează: heatmap-ul, statisticile și PDF-ul trec pe acea poziție (heatmap-urile se generează la cerere și se păstrează în cache)
- **Panoul „ANALIZĂ AI OPTIMIZARE”** (lățit la 270px):
  - „POZIȚII RECOMANDATE” — lista variantelor + poziția actuală, sincronizată cu click-ul pe hartă
  - „DE CE ACEASTĂ POZIȚIE” — componentele scorului, motivele concrete, rezultatul fiecărei zone prioritare (simulat vs. măsurat azi; galben dacă < 90% din zonă atinge ținta)
- Mesaje noi: `CandidateSelectedMessage`, `RedrawZonesMessage`

### Modificat
- Pipeline-ul din `MainWindow` folosește `Optimize()` (localizare → calibrare → Top-5); statistica „Înainte” ține cont de zone
- Unealta **Router** redenumită „Router actual”; tooltip-ul spunea că „nu afectează calculele” — din v2.2 e folosit la calibrare
- Tooltip „Perete (liber)” spunea -10 dBm fix — acum explică atenuarea per bandă (5 / 8 / 12 dB)
- Butonul de optimizare menționează zonele și Top-5 în tooltip

### Reparat
- **BUG-2026-014** — heatmap / optimizare decalate pentru planuri cu DPI ≠ 96 (vezi BUGLOG)

---

## [v2.2.0] — Corectare algoritm optimizare + model de propagare unificat (Etapa 1)

Etapa 1 din planul de „optimizare AI personalizabilă”: repararea bazei de calcul înainte de adăugarea opțiunilor noi. Detaliile fiecărui bug sunt în [`BUGLOG.md`](BUGLOG.md), sesiunea v2.2.

### Adăugat

#### `Services/PropagationModel.cs` — model de propagare comun (fișier nou)
- O singură sursă pentru toate calculele de semnal: geometrie (raycasting), atenuare, LDPL, IDW physics-informed
- `BandProfile` (record) cu parametrii fiecărei benzi: frecvență, TX implicit, exponent n, atenuare perete, pierdere în aer, rază maximă
  - 2.4 GHz: n=2.8, perete 5 dB, aer 2.5 dB/m, TX 20 dBm, rază 28 m
  - 5 GHz: n=3.3, perete 8 dB, aer 4.0 dB/m, TX 23 dBm, rază 18 m
  - 6 GHz: n=3.7, perete 12 dB, aer 5.5 dB/m, TX 23 dBm, rază 10 m
- `PathAttenuation()` — returnează atenuarea **și** numărul real de pereți traversați
- `EstimateIdw()` — estimarea IDW per punct, folosită de heatmap, zone moarte și statistica „Înainte”
- `CoverageSamples()` — aria de interes comună pentru statisticile Înainte/După (dreptunghiul punctelor de măsurare + 1 m)
- `BuildStats()` — construiește `CoverageStats` din eșantioane (același cod pentru Înainte și După)
- Înlocuiește 3 copii duplicate ale funcțiilor `LinesIntersect` / `LineIntersectsCircle` / `ExtractWallSegments`

#### `Models/WifiBand.cs` — bandă WiFi din frecvența reală (fișier nou)
- Enum `WifiBand` (Band24 / Band5 / Band6) + `WifiBandHelper.FromFrequency()` / `FromChannel()` (fallback pentru proiecte vechi)
- `WifiNetwork.FrequencyMhz` (nou) și `WifiNetwork.Band` (calculat din frecvență)

#### Optimizare router — pipeline nou în 3 pași (`RouterOptimizationService`)
1. **Localizare router actual** — `LocateCurrentRouter()`: folosește routerul marcat de utilizator cu unealta Router; dacă lipsește, îl estimează din măsurători (grid search grosier 20px + fin 4px care minimizează eroarea medie, independent de TX)
2. **Calibrare mediu** — `CalibrateModel()`: regresie liniară (metoda celor mai mici pătrate) pe modelul LDPL → calibrează **puterea TX și exponentul n** (înainte doar TX). Cu <3 puncte sau distanțe prea apropiate calibrează doar TX. Limite fizice: TX 10–33 dBm, n 2.0–5.0
3. **Optimizare** — `FindOptimalPosition()`: Hierarchical Grid Search pe modelul calibrat; scor = semnal minim 50% + uniformitate 35% + poziție 15%
- Record nou `CalibrationResult` (TX, n, eroare medie model, puncte folosite)
- Bara de status afișează ce a învățat modelul: `TX≈.. dBm · n=.. · eroare model ±.. dB · router actual marcat/estimat`

#### WiFi 7 MLO accesibil din interfață
- `CheckBox` „Simulează router WiFi 7 (MLO)” sub butonul de optimizare (`MainViewModel.UseWifi7Mlo`)
- Calibrarea învățată pe banda selectată (offset TX + raport n) se aplică pe toate cele 3 benzi MLO

#### Proiect salvat
- `ProjectData.SelectedSsid` / `SelectedBand` — rețeaua selectată se restaurează la încărcare

### Modificat

- **Scanare** (`WifiScannerService`): se păstrează **fiecare access point** (un rând per BSSID), nu doar cel mai puternic per SSID+bandă; se salvează frecvența reală
- **Heatmap / zone moarte** (`HeatmapService`): folosesc `PropagationModel`; parametru `WifiBand band` în loc de `int channel`; atenuarea pereților desenați depinde de bandă (5/8/12 dB în loc de 10 dB fix); obstacolele atenuează parțial când raza le atinge doar marginea (minim 50%), la fel ca în optimizare
- **Selecția semnalului per punct**: `SurveyPoint.SignalFor(ssid, band)` — cel mai puternic AP al rețelei pe banda selectată (rețele mesh / extendere); un punct unde rețeaua nu e detectată contează -100 dBm în heatmap, zone moarte și statistici
- **Statistici Înainte/După**: calculate pe aceeași arie, cu același model fizic; `AvgWallCount` = număr real de pereți
- **Doctor WiFi** (`WifiDoctorService`, `DoctorPanelView`): banda din frecvență; listă de canale 6 GHz (1–233, pas 4) și canale recomandate PSC (5, 21 … 229); lățime de bandă Shannon per bandă reală
- **Istoric semnal** (trend ↑/↓ și alertă degradare): per BSSID, nu per SSID
- **Încărcare proiect**: `LoadProjectAsync` și `TryAutoLoadLastProjectAsync` folosesc o singură metodă `ApplyLoadedProjectAsync` (înainte cod duplicat); lista de rețele se reconstruiește per BSSID
- **Generare heatmap / optimizare**: pereții (`StrokeCollection`) sunt copiați (`Clone()`) înainte de calculul pe thread-ul de fundal
- Buton „Poziție Optimă Router (Min-Max)” redenumit „Poziție Optimă Router (AI)”, tooltip actualizat (Min-Max nu mai era algoritmul folosit din v1.0)

### Eliminat
- Criteriul „consistență cu măsurătorile reale (MAE)” din scorul de optimizare (30%) — vezi BUG-2026-001
- `RouterOptimizationService.CalibrateTxPower()` — înlocuit de `CalibrateModel()`
- `RouterOptimizationService.ConfigureWifi7Mlo()` — înlocuit de `Configure(band, useWifi7Mlo)`

---

## [v2.1.0] — AI Improvements + UX Polish + Stability

### Adăugat

#### Algoritmi AI îmbunătățiți
- **`Services/HeatmapService.cs`** — IDW Physics-Informed:
  - Parametru `int channel = 1` la `GenerateHeatmap` și `GenerateDeadZoneOverlay`
  - Atenuare per bandă: 2.5 dBm/m (2.4 GHz), 4.0 dBm/m (5 GHz), 5.5 dBm/m (6 GHz)
  - Pondere IDW Physics-Informed: `wallFactor = exp(wallPenalty/30)` — pereții reduc simultan semnalul și influența interpolării
  - Optimizare performanță: guard `wallPenalty > 0` evită `Math.Exp()` inutil (cazul comun fără pereți)

- **`Services/RouterOptimizationService.cs`** — Grid Search Ierarhic:
  - Înlocuit `GRID_STEP = 10` cu search ierarhic în 2 faze:
    - Faza 1 (Coarse): `COARSE_STEP = 40px` — scanează toată harta, reține Top-8 candidați
    - Faza 2 (Fine): `FINE_STEP = 5px` în raza de `FINE_RADIUS = 60px` în jurul fiecărui candidat
  - Helper `ScoreCandidate()` extras pentru claritate
  - Fixat `GenerateWeightedEvaluationPoints` să folosească `COARSE_STEP * 3` (nu `GRID_STEP`)

- **`Services/WifiDoctorService.cs`** — Algoritmi ML.NET și capacitate Shannon:
  - K-Means: normalizare feature-uri înainte de clustering (`/maxInterf`, `/maxCoCh`, `/maxAdj`)
  - Shannon capacity în loc de viteze hardcodate: `C = B·log₂(1+SNR)·η` (η=0.65 pentru 5/6GHz, 0.55 pentru 2.4GHz)

#### UX & UI
- **Loading overlay** — `IsProcessing`/`ProcessingMessage` cu spinner animat (`PackIconMaterial Kind="Loading"` + `RotateTransform`) vizibil pe tot panoul central în timp ce se generează heatmap sau optimizare
- **Animații view transitions** — `DoubleAnimation` + `CubicEase` fade-in la schimbarea modului central (Normal/Optimized/Doctor/Sysadmin)
- **ToolTips** pe toate cele 11 butoane din toolbox — descriere concisă a fiecărui instrument
- **Indicator simulator** — mesaj de status clar când WiFi-ul este simulat (`[SIMULAT]` prefix)

#### Export PDF Panoul de Optimizare
- **`Services/ReportExportService.cs`** — metodă nouă `ExportOptimizationReport(CoverageStats before, CoverageStats after)`:
  - Raport PDF dedicat optimizării cu scor înainte/după, tabel comparativ complet, distribuție calitate semnal pe categorii
  - Același design dark-theme cu Doctor WiFi PDF
- **`ViewModels/MainViewModel.cs`** — `ExportOptimizationReportCommand` (RelayCommand cu CanExecute = HasCompareStats)
- **`Views/MainWindow.xaml`** — buton PDF în headerul panoului „ANALIZĂ AI OPTIMIZARE" (verde, dezactivat până există statistici)

#### Auto-load ultimă sesiune la startup
- **`Services/ProjectService.cs`** — `SaveLastProjectPath()` / `GetLastProjectPath()` / `LoadProjectFromPath(string)`:
  - Calea ultimului proiect salvată în `%LocalAppData%\WifiSignalOptimizer\lastproject.txt`
  - `SaveProject` și `LoadProject` apelează automat `SaveLastProjectPath` după succes
  - `LoadProjectFromPath(string)` — încarcă fără dialog (pentru restaurare automată)
- **`ViewModels/MainViewModel.cs`** — `TryAutoLoadLastProjectAsync()`: la startup, dacă există o sesiune anterioară, oferă utilizatorului opțiunea Yes/No de restaurare
- **`Views/MainWindow.xaml.cs`** — `Loaded += async (_, _) => await _viewModel.TryAutoLoadLastProjectAsync()`

#### UAC Elevation pentru adapter enable/disable (OPEN-001)
- **`Services/SysadminCommandService.cs`**:
  - Helper `IsAdministrator()` via `WindowsPrincipal` + `WindowsBuiltInRole.Administrator`
  - `adapter enable/disable` detectează dacă aplicația rulează ca admin:
    - Dacă da: execuție directă streamată ca înainte
    - Dacă nu: lansează `cmd.exe` cu `Verb = "runas"` (UAC prompt) + mesaj informativ

### IWifiScannerService.cs / WifiScannerService.cs
- Proprietate `bool IsSimulated { get; }` — true când nu s-a găsit adaptor WiFi la startup

---

## [v2.0.0] — Post-teză Portfolio Release

### Adăugat

#### Network Terminal (Sysadmin View) — modul complet nou
- **`Services/SysadminCommandService.cs`** — motor de comenzi cu:
  - 17 comenzi: `help`, `clear`, `ping`, `tracert`, `ipconfig`, `nslookup`, `netstat`, `arp`, `route`, `wifi`, `adapter`, `dns`, `gateway`, `router`, `whoami`, `hostname`, `sysinfo`
  - Sub-comenzi: `wifi [scan|list|profiles|password <ssid>]`, `adapter [list|enable|disable <name>]`, `dns [show|flush|set <primary> [secondary]]`
  - Streaming live output `IAsyncEnumerable<TerminalLine>` — nu blochează UI-ul
  - Colorare automată output pe tip: verde=succes, roșu=eroare, galben=warning, albastru=info, violet=comandă, gri=muted
  - Dictionary static pentru autocomplete cu sub-comenzi per comandă
  - `[EnumeratorCancellation]` pe toate async iteratoarele pentru `Ctrl+C` corect
  - Cancel comanda în rulare: `CancellationTokenSource` + kill process tree

- **`Views/SysadminTerminalView.xaml`** — terminal UI cu:
  - Info bar: hostname, adaptor WiFi activ, indicator status (verde/roșu)
  - RichTextBox cu FlowDocument — output colorat per linie, paragraf Margin=0
  - ScrollViewer cu scrollbar slim 4px (același design cu cel global)
  - Panou sugestii autocomplete (apare dinamic sub input, max 120px height)
  - Prompt `net ❯` stilizat în albastru
  - Butoane: ↵ Run (albastru), ⏹ Stop (roșu, dezactivat când nu rulează), ✕ Clear
  - Font: Cascadia Code → Consolas → Courier New (fallback stack)

- **`Views/SysadminTerminalView.xaml.cs`** — logică terminal:
  - `Tab` → autocomplete (dacă e un singur match, completare directă; mai multe → afișează lista)
  - `↑/↓` → navigare history cu snapshot al liniei curente
  - `Ctrl+C` → cancel comanda activă
  - `Escape` → ascunde sugestiile
  - `Enter` → execută comanda
  - Delegate `GetNetworks` injectat din MainWindow pentru acces la rețelele scanate
  - `RefreshInfoBar()` la fiecare execuție de comandă (actualizează status WiFi)
  - Mesaj welcome la pornire

#### CentralViewMode.Sysadmin
- **`MainViewModel.cs`**: adăugat `Sysadmin` la enum `CentralViewMode`
- Proprietate `IsSysadminViewActive` + notificare în `OnCentralViewModeChanged`
- Comandă `SwitchToSysadminViewCommand` cu mesaj status

#### Meniu Vizualizare — opțiune Network Terminal
- **`MainWindow.xaml`**: buton „Network Terminal" în popup-ul „Vizualizare ▾"
  - Icon: `PackIconMaterial Kind="Console"`, culoare violet #A78BFA
  - Indicator ✓ activ legat la `IsSysadminViewActive`
  - Separator vizual față de Doctor WiFi

#### Handler și wireing
- **`MainWindow.xaml.cs`**: `OptionsMenuSysadmin_Click` → `SwitchToSysadminViewCommand`
- Injectare `SysadminTerminal.GetNetworks = () => _viewModel.VisibleNetworks` în constructor

### Modificat

#### UI — Eliminare toggle BASIC/EXPERT + adăugare Beginner's Guide
- **`MainWindow.xaml`**:
  - Eliminat `<RowDefinition Height="Auto"/>` (Row 1, pentru toggle)
  - Eliminat Border-ul cu butoanele `SetBasicMode_Click` / `SetExpertMode_Click`
  - Renumérotat `Grid.Row`: ScrollViewer central `2→1`, status bar `3→2`
  - Eliminat `DataTrigger` pentru `IsExpertMode` pe: buton Calibrate, indicator calibrare, grid auto-scan, lista Basic, DataGrid expert, expander ANALIZĂ AVANSATĂ
  - Expander „ANALIZĂ AVANSATĂ" acum mereu vizibil (nu mai depinde de `IsExpertMode`)
  - Adăugat Border „Beginner's Guide" în sidebar stânga (Row 2), cu buton care invocă `SetBasicMode_Click`
  - Header subtitle: `"Proiect Licență · v1.0"` → `"Network Audit Suite · v2.0"`
  - Adăugat intrare MOD 4 (SysadminTerminalView) în zona centrală

#### ViewModel — Expert mode by default
- **`MainViewModel.cs`**: `_isExpertMode = false` → `_isExpertMode = true`
  - Wizardul nu mai apare la pornire; accesibil via butonul „Beginner's Guide"

#### App.xaml — ScrollBar slim global
- **`App.xaml`**: Adăugat `Style TargetType="ScrollBar"` global:
  - Vertical: 6px wide, no arrows (RepeatButtons Opacity=0), thumb CornerRadius=3
  - Horizontal: 6px tall, aceeași logică
  - Culori thumb: default #3A3A52, hover #5A5A72, drag #3B82F6
  - Înlocuiește scrollbar-ul urât default Windows în toate ScrollViewer-ele din aplicație

---

## [v1.0.0] — Versiune finală teză (commit `60ed887`)

### Funcționalități complete la predare

#### Core
- Scanare rețele WiFi prin `ManagedNativeWifi` / `wlanapi.dll`
- Heatmap IDW (β=3.0) + raycasting prin pereți și obstacole
- Optimizare router LDPL + Grid Search + scor multi-criteriu
- Doctor WiFi: K-Means (ML.NET, k=3) + interferență logaritmică
- Calibrare scară Ekahau-style (drag pe hartă)
- Export PDF cu QuestPDF
- Salvare/Încărcare proiect JSON + ISF strokes

#### UI
- 3 moduri centrale: Normal, Optimized, Doctor
- Wizard 7 pași (Beginner mode)
- Toolbox cu 12 instrumente + snap-to-grid
- Undo/Redo (Ctrl+Z/Y)
- Comparație Before/After statistici acoperire
- Zone moarte overlay (threshold configurabil dBm)
- Pan/Zoom hartă (scroll + drag)
- Auto-scan cu interval configurabil
- Signal trend (↑/↓/stabil) + alert degradare

#### Algoritmi implementați (documentați în teză)
- IDW interpolation O(n·p) cu β=3
- Raycasting 2D (line-circle, line-line intersection)
- Log-Distance Path Loss (LDPL) parametrizat per bandă WiFi
- K-Means clustering (ML.NET) pentru clasificare canale
- Grid Search O(g·p) pentru optimizare poziție
- TX Power Calibration (inversarea LDPL din măsurători reale)
- WiFi 7 MLO simulation (max(2.4, 5, 6 GHz) per pixel)
