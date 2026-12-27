# Bug Log — WiFi Signal Optimizer

Istoricul bug-urilor întâlnite în dezvoltare și modul de rezolvare.  
Format: **[Sesiune/Commit]** — Simptom → Cauză → Fix

---

## Sesiunea v2.10 — Routerul marcat pe hartă și predicție fără măsurători

Pornită de la testarea utilizatorului pe datele reale (`Masurare_Completa.json`): pe DIGI-JCn4 la 2,4 GHz, cu WiFi 7 MLO, routerul actual apărea complet în afara apartamentului. Plus două întrebări: ce se schimbă dacă limităm analiza la pereți și dacă routerul se poate marca pe hartă, ca să ai o simulare fără puncte măsurate. Teste în [TEST_RESULTS.md](TEST_RESULTS.md), secțiunea 13.

### BUG-2026-041 🔴 — Routerul actual localizat la 23 m de locul real (2,4 GHz, valori „înghețate”)
**Simptom:** Pe rețeaua DIGI-JCn4 la 2,4 GHz (16 puncte), panoul arăta „ACTUAL” la (274, 742), în afara apartamentului, la 23 m de router. Pe 5 GHz, același router era găsit corect la (306, 230). Se întâmpla și fără MLO  
**Cauza:** Două probleme, una peste alta:
1. Măsurătorile de 2,4 GHz nu conțin informație despre distanță: toate între −52 și −59 dBm, abatere standard 1,7 dB, 7 puncte la rând cu exact −56 dBm. Windows ține în cache valorile BSSID-urilor la care nu ești conectat și le raportează neschimbate de la un punct la altul. Pe date atât de plate, localizarea găsește cel mai bun „acord” cu routerul departe de toate punctele (scade puțin peste tot), iar calibrarea compensează cu TX 32,2 dBm, iar n nu se mai potrivește.
2. Localizarea căuta pe toată harta, deci nimic nu o oprea să iasă din casă.

**Fix:**
1. `LocateCurrentRouter` caută doar în `LocateBounds`: dreptunghiul pereților ∪ punctele sau, fără pereți, punctele ± 3 m.
2. Nou `MeasurementQuality.Assess`: de la 5 puncte în sus, datele sunt „nesigure” dacă abaterea standard e sub 2,5 dB sau dacă 5 valori identice apar la rând (sub 5 puncte nu se judecă). Apare un MessageBox „Măsurători nesigure” cu motivul, iar punctele nu mai sunt folosite la localizare și calibrare.
3. Dacă aceeași rețea are măsurători bune pe altă bandă și BSSID-urile dominante sunt ale aceluiași dispozitiv (`WifiNetwork.IsSameDevice`: se ignoră bitul „administrat local” 0x02 din primul octet, iar octeții 2–6, citiți ca un singur număr, diferă cu cel mult 16), routerul se localizează și se calibrează pe acea bandă. Calibrarea se transferă apoi pe banda cerută (ca în v2.4).

**Rezultat pe datele reale:** doar limitarea la casă dă (220, 220): în casă, dar tot greșit (de aceea au fost necesari pașii 2 și 3). Cu banda soră de 5 GHz: (306, 230), TX 19,6 dBm, n 2,53 pe 2,4 GHz  
**Lecție:** Un algoritm de potrivire dă un răspuns și pe date fără informație. Înainte de a-l folosi, verifică dacă datele pot susține răspunsul și limitează-l la zona fizic posibilă

---

### BUG-2026-042 🟡 — Aria analizată ieșea în afara pereților exteriori
**Simptom:** Pe datele reale, aria scorului și a statisticilor era x 149–470, y 210–352, iar pereții exteriori sunt la x 160–460, y 220–340: o fâșie de 0,5 m din afara apartamentului conta la „cel mai slab punct” (vezi NOTE-2026-002, punctul (149, 242))  
**Cauza:** `AreaOfInterest` era „dreptunghiul punctelor + 1 m”, fără să țină cont de pereți. Marginea de 1 m acoperă colțurile nemăsurate, dar iese din casă când măsurătorile sunt făcute aproape de pereți  
**Fix:** Nou `PropagationModel.HouseBounds` (dreptunghiul tuturor segmentelor de perete; ignorat dacă are sub 2 m pe o latură). Cu pereți: aria = casa ∪ dreptunghiul punctelor (puncte măsurate pe balcon sau în curte rămân incluse). Fără pereți, „+ 1 m” rămâne ca înainte. Zonele prioritare se adaugă în ambele cazuri  
**Efect pe datele reale (5 GHz):** varianta #1 ajunge la 0,3 m de routerul actual (35 vs 36 de puncte, același cel mai slab punct, −75 dBm). Mesajul spune că poziția actuală e practic la fel de bună  
**Lecție:** Aria pe care se calculează scorul trebuie să fie casa, nu o aproximare a ei din puncte

---

### DESIGN-2026-009 — Router pe hartă legat de rețea + predicție fără măsurători
**Context:** Iconița „Router” era doar un desen, fără legătură cu rețelele scanate, iar optimizarea cerea cel puțin 2 puncte de măsurare  
**Ce s-a făcut:**
- `RouterLink` (SSID, BSSID-uri, benzi, standard WiFi) se salvează pe iconița routerului. `RouterLinkDialog` grupează rețelele scanate pe dispozitiv (`GroupDevices`), ca un router dual-band să apară o singură dată.
- La optimizare: SSID-ul vine din rețeaua aleasă sau din legătură; routerele legate de alte rețele sunt ignorate; fără măsurători (sau cu măsurători nesigure), routerul marcat e poziția actuală și se folosesc parametrii impliciți ai benzii (`IsCalibrated = false` → `IsPrediction`).
- Standardul WiFi se **propune** după benzi, pentru că ManagedNativeWifi (`BssNetworkPack`) nu expune tipul PHY. O variantă viitoare: P/Invoke `WlanGetNetworkBssList` și citirea elementelor HT/VHT/HE/EHT din beacon.

**Precizie măsurată:** modelul implicit 5 GHz (TX 23, n 3,3) față de cele 18 puncte reale: eroare medie 4,5 dB, bias −1,8 dB. În interfață apare „±8 dB” (abaterea standard de umbrire din model), ca estimare prudentă  
**Câte puncte pentru calibrare:** 1 punct 4,5 dB; 2 puncte 5,6 dB (mai rău, bias −4,5); 3 puncte 4,2 dB; 5 puncte 4,5 dB; toate 18: 4,2 dB pe aceleași puncte, ca referință (celelalte: eroarea pe punctele nefolosite la calibrare). De aici recomandarea „3–5 puncte”: cu 2 puncte, n nu se poate estima sigur

---

### NOTE-2026-003 — Testul mesh pe casa mare s-a schimbat (fără pereți exteriori)
Casa sintetică mare (30 × 12 m) are doar pereți interiori (x = 500, x = 1000, y = 300 pe x 0–1000), deci `HouseBounds` = x 20–1000. Aria devine casa ∪ dreptunghiul punctelor (până la ultimul punct, ~x 1440), în loc de punctele + 1 m (până la ~x 1490). Adevărul se evaluează însă până la x = 1460, așa că o fâșie de la est nu mai e optimizată. Rezultatele se mută cu 0–1,8 dB (TEST_RESULTS §13.4); casa mică, care are pereți pe tot conturul, nu se schimbă. Pe o schiță reală, cu pereții exteriori desenați, aria e chiar casa. E un efect al scenariului de test, nu o regresie. Recomandare de menționat în interfață/documentație: pereții exteriori trebuie desenați

---

## Sesiunea v2.9 — Optimizare care ține cont de măsurători

Pornită de la testarea utilizatorului pe datele reale din apartament (18 puncte, rețeaua DIGI-JCn4 pe 5 GHz): „AI-ul tinde să se ducă pe varianta din mijloc”. Teste în [TEST_RESULTS.md](TEST_RESULTS.md), secțiunea 12.

### DESIGN-2026-008 🟠 — Optimizarea vedea doar geometria casei, nu și ce s-a măsurat
**Simptom:** Varianta #1 ieșea aproape mereu în centrul suprafeței măsurate, chiar când datele arătau altceva. Pe datele reale, routerul era mutat 2,3 m spre centru, cu „+8 puncte” față de poziția actuală  
**Cauza:** Măsurătorile se foloseau doar ca să găsească routerul actual și să calibreze modelul (TX și n, valori pentru toată casa). După asta, căutarea evalua pozițiile numai pe model. Pentru o singură sursă, un model uniform dă mereu cel mai bun rezultat aproape de centru. Abaterile locale se pierdeau, de exemplu punctul (169, 230): măsurat -64 dBm, iar modelul -53, deci cu 11 dB mai slab decât crede modelul. În plus, regula „poziție centrală” (15%) aducea aproape 40% din avantajul variantei #1 (+3,3 din +8,8 puncte)  
**Fix:** Corecție locală din măsurători (pasul 2a): abaterea modelului în fiecare punct măsurat se întinde în jurul lui (gaussian, σ = 1,5 m) și 50% din ea se adaugă semnalului simulat, pentru orice poziție candidat. Ponderea „poziție centrală” scade la 5% cât timp corecția e activă. Când o zonă e cu ≥ 8 dB mai slabă decât modelul, varianta #1 primește o explicație despre asta. Un câștig de cel mult 3 puncte e prezentat ca „în marja de eroare a modelului”  
**De ce nu e vechiul termen eliminat în v2.2:** acela (BUG-2026-001) recompensa poziția care explică cel mai bine măsurătorile, adică exact locul routerului actual. Corecția nu favorizează nicio poziție: schimbă semnalul prezis într-un loc din casă, oricare ar fi poziția routerului. Pe casa sintetică fără obstacole ascunse, rezultatul rămâne practic același  
**De ce doar 50%:** o parte din abatere ține de drumul semnalului de la routerul actual (de ex. un perete între router și punct) și nu se mută odată cu routerul. În analiza pe datele reale (căutare simplă după cel mai slab punct), 50% și 100% dau poziții la ~1 m una de alta, ambele lângă routerul actual, iar 0% dă centrul (319, 275). Am ales valoarea prudentă  
**Lecție:** Datele măsurate trebuie să influențeze și decizia, nu doar parametrii modelului. Când modelul și realitatea diferă local, utilizatorul trebuie să afle unde

---

### BUG-2026-040 🟠 — Scorul și statisticile din panou descriau zone diferite
**Simptom:** O variantă recomandată putea arăta în panou „Cel mai slab punct din casă: … (cu 3 dB mai slab decât acum)”, deși avea un scor mai mare decât poziția actuală. Observat în testele v2.9, după activarea corecției: varianta #1 avea -85 dBm față de -82 acum  
**Cauza:** Scorul (semnal minim, uniformitate) se calcula pe o grilă de 120 px doar în dreptunghiul punctelor măsurate, plus punctele însele. La 20 px/m, asta înseamnă un pas de 6 m: pe datele reale, 3 puncte de grilă. Statisticile din panou folosesc în schimb dreptunghiul + 1 m, cu pas de 8 px. Colțurile casei, care contau în panou, nu contau în scor. Pasul în pixeli făcea grila să depindă de scara planului  
**Fix:** Grilă de 1 m (în metri, după scară) pe aceeași arie ca statisticile (`PropagationModel.AreaOfInterest`). Ultimul rând și ultima coloană cad pe margine, deci colțurile sunt mereu evaluate. Pe casa sintetică, recomandările devin mai stabile între seturile de măsurători (setul 3: de la -60,9 la -58,4 dBm, cel mai slab punct real)  
**Lecție:** Criteriul de optimizare și cifrele arătate utilizatorului trebuie calculate pe aceeași suprafață

---

### NOTE-2026-002 — Umbre înguste în spatele capetelor de perete
Modelul nu simulează difracția: imediat în spatele capătului unui perete apare o „umbră” de câțiva pixeli, cu 7–8 dB mai slabă decât în jur. Pe datele reale, fără corecție, a apărut un punct la (149, 242), cu -87,5 dBm, între puncte de -80 dBm. Raza spre el trece și prin capătul peretelui scurt de la x = 200 (3 pereți în loc de 2). Punctul e de fapt **în afara apartamentului**, dincolo de peretele exterior de la x = 160: aria de evaluare (punctele + 1 m) iese din casă când măsurătorile sunt făcute aproape de pereți (vezi analiza pereților din TEST_RESULTS §12.5). Statisticile (pas 8 px) o prind, grila scorului (1 m) de obicei nu. Nu s-a schimbat nimic: o grilă de 0,5 m ar costa de 4× mai mult timp pentru un artefact al modelului. E de menționat la limitări

---

## Sesiunea v2.8 — Interfață în stil Visual Studio Code

Refacerea interfeței (layout VS Code, tema Dark Modern). Fiecare buton mutat a fost reverificat, iar un bug vechi a ieșit la iveală. Teste în [TEST_RESULTS.md](TEST_RESULTS.md), secțiunea 11.

### BUG-2026-039 🟠 — Butonul „Zone moarte” nu pornea niciodată overlay-ul (confirmat prin test)
**Simptom:** Click pe „Zone moarte” din bara de sus → butonul nu se colora și zonele slabe nu apăreau pe hartă. Problema exista din v2.1 (commit `340f4b8`)  
**Cauza:** `ToggleButton` avea `IsChecked="{Binding IsDeadZoneOverlayActive}"` (TwoWay, implicit pentru `IsChecked`) **și** un handler `Click` care inversa și el `IsDeadZoneOverlayActive`. La click, WPF schimbă `IsChecked` → binding-ul scrie `true` în ViewModel → handler-ul îl inversează înapoi la `false`. Un program de test separat (`ToggleButton` WPF real, două click-uri simulate prin `OnClick`) a confirmat: TwoWay + inversare în handler → `false` după primul click; OneWay + inversare → `true`, apoi `false` (corect); TwoWay fără inversare → corect  
**Fix:** Binding-ul e acum `Mode=OneWay`: butonul doar afișează starea, iar singura sursă a schimbării e handler-ul. Meniul Vizualizare → „Zone moarte (overlay)” și comanda din paleta de comenzi folosesc același handler. Verificat în aplicație: butonul devine roșu, camerele cu semnal slab se colorează  
**Lecție:** Un control nu trebuie să aibă două căi care scriu aceeași valoare (binding TwoWay + handler). Se alege una: fie binding TwoWay, fie OneWay + handler

---

### DESIGN-2026-006 — Uneltele de desen sunt vizibile din orice tab
**Simptom (potențial):** În noul layout, bara laterală „Plan și unelte” rămâne deschisă și când tab-ul activ e „Hartă optimizată” sau „Doctor WiFi”. Alegerea unei unelte (ex. „Perete”) ar fi activat o unealtă pentru o hartă care nu se vede  
**Cauza:** Înainte, uneltele erau doar în vizualizarea Normal; acum bara laterală e independentă de tab-uri  
**Fix:** `UpdateActiveToolLabel` comută pe tab-ul Hartă când se alege o unealtă dintr-un alt tab; „Desenează peste plan” și „Grilă nouă” deschid și bara „Plan și unelte”  
**Lecție:** Când un control devine accesibil din mai multe locuri, trebuie verificat ce face în fiecare context

---

### DESIGN-2026-007 — Mesajele lungi din bara de stare se pierdeau
**Simptom:** Mesajele de status (ex. detaliile optimizării) erau tăiate sau înlocuite de următorul mesaj înainte de a putea fi citite  
**Fix:** Tab-ul JURNAL din panoul de jos păstrează ultimele 500 de mesaje cu oră (`MainViewModel.StatusLog`, adăugare sigură din orice thread prin Dispatcher); click pe mesajul din status bar deschide jurnalul  
**Lecție:** Bara de stare arată doar ultimul mesaj; un istoric e necesar pentru operațiile cu mai mulți pași

---

## Sesiunea v2.7 — A doua verificare (imperfecțiuni rămase)

A doua trecere prin cod după v2.6, concentrată pe ce n-a acoperit prima: salvarea proiectului, optimizarea mesh în fluxul complet, motorul de căutare al pozițiilor, Doctor și exporturile. Teste în [TEST_RESULTS.md](TEST_RESULTS.md), secțiunea 10. Severitate: 🔴 mare · 🟠 medie · 🟡 mică.

### BUG-2026-033 🔴 — Proiectul salvat pierdea planul casei importat
**Simptom:** Un proiect început dintr-un plan JPG/PNG importat, salvat și apoi redeschis, apărea fără plan: punctele de măsurare erau acolo, dar harta era goală și heatmap-ul nu se mai putea genera. Dacă desenaseși și pereți peste plan, la redeschidere apărea o foaie albă cu pereții în locul imaginii  
**Cauza:** `CollectSketchAndSave` salva ca „plan” doar o randare pe alb a pereților desenați (`EditorCanvas` + `ObjectsCanvas`). Imaginea importată (`FloorPlan`) nu ajungea niciodată în fișier. Fără pereți desenați, nu se salva niciun plan. În plus, `SaveProjectWithSketch` refuza salvarea când nu existau puncte și nici pereți, chiar dacă existau un plan sau obstacole  
**Fix:** Se salvează planul afișat, așa cum este: imaginea importată sau schița deja setată ca plan. Randarea pe alb a pereților se face doar pentru o schiță pe grilă care nu a fost încă setată ca plan. Salvarea e permisă dacă există orice: puncte, pereți, plan sau obstacole. Mesajul de confirmare menționează și „planul casei”. DPI-ul imaginii se păstrează la conversia în PNG: un plan de 72 DPI are aceeași mărime în DIP după redeschidere, deci punctele rămân la locul lor (testat)  
**Notă:** Fișierul de proiect crește cu mărimea planului (Base64, ~4/3 din PNG). O fotografie mare a planului înseamnă un JSON de câțiva MB  
**Lecție:** Testul de salvare se face pe fluxul principal (plan importat → măsurători → salvare → redeschidere), nu doar pe cel cu schiță desenată

---

### BUG-2026-034 🟠 — O eroare la planul mesh anula toată optimizarea
**Simptom:** Cu mesh activat și prea puține locuri posibile (de ex. 4 noduri, dar doar 3 locuri valide), apăsarea „Optimizează” afișa doar eroarea. Pozițiile pentru un singur router, calculate deja cu succes, nu mai apăreau deloc  
**Cauza:** Pasul mesh (4b) rula în același `try` ca restul optimizării. `InvalidOperationException` venit din `OptimizeMesh` sărea peste afișarea rezultatelor deja calculate  
**Fix:** Pasul mesh are propriul `try/catch`. Eroarea lui se reține (`meshError`), rezultatele pentru un singur router se afișează normal, bara de stare notează „planul mesh nu a putut fi calculat (vezi mesajul)”, iar un mesaj de avertizare explică motivul și ce se poate face  
**Lecție:** Un pas opțional nu trebuie să poată anula rezultatul pasului obligatoriu dinaintea lui

---

### BUG-2026-035 🟠 — Doctor: ecran gol la schimbarea rețelei
**Simptom:** În vizualizarea Doctor, la alegerea altei rețele din listă, panoul central rămânea complet gol: nici raport, nici mesajul „selectează o rețea”. Trebuia apăsat din nou butonul Doctor  
**Cauza:** `OnSelectedNetworkChanged` ștergea raportul (corect, era al altei rețele), dar nu pornea un diagnostic nou. `ShowDoctorNoNetwork` era fals pentru că exista o rețea selectată  
**Fix:** În vizualizarea Doctor, rețeaua nou aleasă e diagnosticată imediat (`AnalyzeNetwork`). Excepție: în timpul unei scanări, când lista se reîmprospătează și aceeași rețea e reselectată (raportul ei e păstrat din v2.6). Se notifică și `ShowDoctorNoNetwork`  
**Lecție:** Când o acțiune golește conținutul unei vizualizări active, trebuie să-l și refacă, sau să afișeze de ce e gol

---

### BUG-2026-036 🟡 — Nume de fișier invalide la export pentru unele SSID-uri (confirmat prin test)
**Simptom:** Pentru o rețea numită de ex. „Net/Home:5G?” sau „Casa "Popescu"”, numele propus la exportul PDF Doctor (`WiFi_Raport_{SSID}`) și la exportul heatmap PNG conținea caractere interzise de Windows. Dialogul de salvare refuza numele sau tăia calea. O rețea ascunsă (SSID gol) dădea „WiFi_Raport__…”  
**Cauza:** SSID-ul era pus direct în `SaveFileDialog.FileName`. Un SSID poate conține orice caracter  
**Fix:** `ReportExportService.SafeFileNamePart` înlocuiește caracterele interzise cu „_”, elimină „.” și spațiile de la final, folosește un nume de rezervă pentru SSID gol („retea” / „wifi”) și limitează lungimea la 40 de caractere. Ambele exporturi îl folosesc  
**Lecție:** Orice text venit din exterior (aici: din aer) care devine nume de fișier trebuie curățat

---

### BUG-2026-037 🟡 — Puncte de măsurare cu valori identice în camere diferite
**Simptom:** Dacă înregistrai mai multe puncte fără o scanare între ele (te muți în altă cameră și dai click), toate punctele primeau exact aceleași valori ale semnalului, iar heatmap-ul și optimizarea lucrau cu date false  
**Cauza:** Un punct copiază rezultatele ultimei scanări (`VisibleNetworks`), oricât de veche ar fi. Nimic nu semnala că punctul anterior folosise aceeași scanare  
**Fix:** Fiecare scanare încheiată crește un contor (`_scanGeneration`). Dacă un punct nou folosește aceeași scanare ca punctul anterior, bara de stare avertizează: „aceleași valori ca punctul anterior (nu s-a scanat între ele) — scanează din nou după ce te muți sau pornește Auto-Scan”. Punctul se înregistrează oricum (utilizatorul poate vrea asta intenționat)  
**Lecție:** Când datele pot fi învechite fără ca utilizatorul să-și dea seama, aplicația trebuie să i-o spună

---

### BUG-2026-038 🟡 — Măsurători pe un hol: căutarea testa o singură poziție (confirmat prin test)
**Simptom:** Când punctele de măsurare erau aproape pe o linie (un hol, un apartament „vagon” măsurat pe mijloc), optimizarea pornea de la o singură poziție candidat, centrul. Rafinarea locală o mișca puțin, dar restul holului nu era explorat  
**Cauza:** `GenerateBoundedCandidateGrid` scade o margine de 30 px pe fiecare parte. Dacă pe **o singură** axă întinderea era ≤ 60 px, returna un singur punct pentru toată căutarea, deși cealaltă axă avea sute de pixeli  
**Fix:** Fiecare axă e tratată separat (`AxisValues`). Axa îngustă se reduce la linia ei de mijloc, cealaltă păstrează toți pașii. Pentru un hol de 800 px: 17 candidați de-a lungul holului în loc de 1. Grilele normale rămân identice (153 = 17 × 9 înainte și după), la fel rezultatele comparației și ale testului mesh  
**Lecție:** O condiție de „caz degenerat” trebuie aplicată doar dimensiunii care e degenerată

---

### NOTE-2026-001 — `DoctorReportWindow` nu mai e folosit
`Views/DoctorReportWindow.xaml(.cs)` nu mai e deschis de nicăieri: raportul Doctor se afișează în panoul central (`DoctorPanelView`). Am păstrat fișierul, doar am notat. Poate fi șters la o curățenie viitoare  
**Neverificat / sugestii:** (1) exportul PNG al heatmap-ului nu a fost testat cu harta rotită sau mărită; (2) la închiderea aplicației nu se cere confirmare pentru măsurătorile nesalvate. Ar fi o îmbunătățire, nu un bug

---

## Sesiunea v2.6 — Verificare completă a aplicației (bug hunt)

Verificare a întregului cod după cele 4 etape (servicii, ViewModel, MainWindow, terminal, Doctor, export PDF, încărcare/salvare). Bugurile marcate **confirmat prin test** au fost reproduse cu un program separat înainte de fix (vezi [TEST_RESULTS.md](TEST_RESULTS.md), secțiunea 9). Severitate: 🔴 mare · 🟠 medie · 🟡 mică.

### BUG-2026-016 🔴 — Obstacolele se dublau în model la mutare sau la un simplu click
**Simptom:** După ce trăgeai un obstacol (frigider, zid, router) în altă poziție, calculele îl foloseau de două ori: o dată în poziția veche (invizibil) și o dată în cea nouă. Un simplu click pe obstacol, fără mișcare, îi dubla atenuarea  
**Cauza:** `Element_MouseUp` înregistra mereu un `MapElement` **nou** la poziția finală, fără să-l scoată pe cel vechi. Iconița păstra în `Tag` doar tipul, nu elementul din model  
**Fix:** `Tag` păstrează chiar `MapElement`-ul; la eliberarea mouse-ului, dacă poziția s-a schimbat, `MainViewModel.MoveMapElement` mută elementul existent (cu Undo/Redo). Un click fără mișcare nu mai schimbă nimic. Codul mort `AddElementToCanvas` / `Add*_Click` (iconițe neînregistrate) a fost eliminat  
**Lecție:** Un element vizual trebuie să țină referința la obiectul din model pe care îl reprezintă, nu doar o copie a datelor lui

---

### BUG-2026-017 🔴 — Calibrarea citea „5.0 m” ca 50 m pe Windows în limba română (confirmat prin test)
**Simptom:** Pe setări regionale românești, valoarea implicită „5.0” sau „4.5” din dialogul de calibrare era citită ca 50 m / 45 m → scara de 10× prea mică, toate distanțele și semnalele simulate greșite  
**Cauza:** `double.TryParse` folosea cultura curentă (ro-RO), unde „.” e separator de mii, iar zecimalele se scriu cu „,”  
**Fix:** `CalibrationDialog.TryParseMeters` acceptă atât „.” cât și „,” ca separator zecimal (cultură invariantă) și respinge valori ≤ 0 sau invalide  
**Lecție:** Orice număr tastat de utilizator se parsează explicit, nu cu cultura implicită — mai ales într-o aplicație folosită în română

---

### BUG-2026-018 🔴 — Oprirea unei comenzi din terminal închidea aplicația (confirmat prin test)
**Simptom:** `ping -t ...` urmat de Ctrl+C sau butonul Stop → aplicația se închidea brusc  
**Cauza:** Anularea face ca `ReadLineAsync(ct)` să arunce `OperationCanceledException`; excepția ieșea din `ExecuteInput` (un handler `async void`) și, fără handler global, oprea procesul. În plus, Enter pornea o a doua comandă cât timp prima rula (doar butonul Run era dezactivat), iar a doua prelua tokenul de anulare al primei  
**Fix:** `ExecuteInput` prinde `OperationCanceledException` (anulare normală) și orice altă excepție (afișată ca linie de eroare); o singură comandă poate rula odată  
**Lecție:** Orice `async void` trebuie să-și prindă singur excepțiile; anularea e un caz normal, nu o eroare

---

### BUG-2026-019 🟠 — Lipsea un handler global de erori
**Simptom:** Orice excepție neprevăzută pe thread-ul UI închidea aplicația fără mesaj, iar măsurătorile nesalvate se pierdeau  
**Cauza:** `App` nu trata `DispatcherUnhandledException`  
**Fix:** `App.OnStartup` înregistrează `DispatcherUnhandledException` (mesaj + log, aplicația continuă) și `TaskScheduler.UnobservedTaskException` (doar log). Log-ul: `%LocalAppData%\WifiSignalOptimizer\errors.log`  
**Lecție:** O plasă de siguranță globală nu înlocuiește tratarea locală, dar previne pierderea datelor utilizatorului

---

### BUG-2026-020 🟠 — Scurtăturile hărții se declanșau în timp ce scriai în terminal
**Simptom:** Tastând „route print” în terminal, harta (ascunsă) se rotea cu 15° la fiecare „r”; Esc reseta harta sau anula schița; Ctrl+Z în câmpul de text anula ultimul punct/perete de pe hartă în loc de text  
**Cauza:** `Window_KeyDown` primea tastele care „urcă” din TextBox (literele nu sunt marcate Handled), iar `PreviewKeyDown` pentru Ctrl+Z/Y intercepta tastele înaintea câmpului de text  
**Fix:** Ambele handlere ignoră tastele când focusul e într-un câmp de text (`TextBoxBase`)  
**Lecție:** Scurtăturile globale de o literă trebuie dezactivate când utilizatorul scrie

---

### BUG-2026-021 🟠 — Pereții desenați cu linie dreaptă și ștergerile cu radiera nu se puteau anula
**Simptom:** Ctrl+Z după un perete trasat cu „Linie dreaptă” (unealta implicită din ghid) anula altceva, nu peretele; ștergerile cu radiera nu se puteau anula deloc  
**Cauza:** Undo era înregistrat doar în `StrokeCollected`, eveniment pe care InkCanvas îl declanșează doar pentru cerneala desenată liber, nu pentru stroke-urile adăugate din cod; radiera nu avea niciun handler. Redo putea arunca `ArgumentException` pentru un stroke deja prezent  
**Fix:** `PushStrokeAddedUndo` e apelat și de unealta de linie; `StrokeErasing` înregistrează ștergerea; undo/redo verifică dacă stroke-ul e în colecție înainte de `Add`/`Remove`  
**Lecție:** Undo trebuie legat de toate căile prin care se modifică datele, nu doar de cea mai vizibilă

---

### BUG-2026-022 🟠 — O rază care trecea exact printr-un vârf al peretelui nu pierdea semnal (confirmat prin test)
**Simptom:** La pereți desenați liber, pe anumite rânduri/coloane heatmap-ul și simularea „vedeau” prin perete; o rază orizontală prin vârful (300, 200) al unui perete vertical număra 0 pereți  
**Cauza:** `LinesIntersect` cerea intersecție strict în interiorul ambelor segmente (`0 < u < 1`). Un perete desenat liber e o polilinie cu vârfuri pe pixeli întregi; raza care trece exact printr-un vârf are `u = 1` pe un segment și `u = 0` pe următorul, deci era exclusă de ambele  
**Fix:** Pe segmentul de perete intervalul e semi-deschis `[0, 1)`: vârful comun e numărat o singură dată. Raza rămâne strict interioară  
**Lecție:** Testele de intersecție pe polilinii au nevoie de o convenție clară pentru capete, altfel apar „găuri” exact în punctele comune

---

### BUG-2026-023 🟠 — Materialul pereților desenați pe schiță era ignorat
**Simptom:** În modul schiță, unealta „Zid Beton” afișa „-12 dBm”, dar peretele desenat atenua tot 5 dB (2.4 GHz), ca orice perete; la fel cărămida, ușa, frigiderul  
**Cauza:** `ExtractWallSegments` trata toate stroke-urile la fel; culoarea (materialul) nu ajungea în calcul. Eticheta peretelui standard mai spunea „-10 dBm”, valoare depășită din v2.2  
**Fix:** `WallSegment` are un `LossFactor` după culoarea stroke-ului (beton ×2.4, cărămidă ×1.2, ușă ×0.6, frigider ×3, microunde ×1.6, TV ×1), aplicat peste atenuarea benzii. La 2.4 GHz valorile coincid cu etichetele; pe 5/6 GHz cresc proporțional (beton: 12 → 19 → 29 dB). Funcționează și pentru proiecte vechi, pentru că ISF păstrează culorile. Peretele standard: „-5 dBm”  
**Lecție:** Dacă UI-ul promite o valoare, testul trebuie să verifice că valoarea ajunge efectiv în calcul

---

### BUG-2026-024 🔴 — Scanerul returna rețele inventate ca și cum ar fi reale
**Simptom:** Cu adaptorul WiFi pornit dar fără rețele găsite (sau la o eroare de scanare), lista se umplea cu rețele aleatorii („CorporateNetwork”, „GuestWiFi” ...) cu mesajul „Scanare completă”, iar punctele de măsurare înregistrau aceste valori false  
**Cauza:** `ScanRealNetworksAsync` cădea pe `ScanSimulatedNetworksAsync` la listă goală sau excepție, dar `IsSimulated` rămânea `false`  
**Fix:** Lista goală e returnată ca atare („nu s-a găsit nicio rețea, verifică dacă WiFi-ul e pornit”); excepția ajunge în ViewModel („Eroare la scanare: …”). Simularea rămâne doar când nu există adaptor, cu eticheta [SIMULARE]  
**Lecție:** Într-un instrument de măsură, date false prezentate ca reale sunt mai grave decât lipsa datelor

---

### BUG-2026-025 🟠 — Proiectele în format vechi nu se mai încărcau (confirmat prin test)
**Simptom:** Un fișier salvat în formatul inițial (doar lista de puncte) dădea „Eroare la încărcare”, deși codul avea o ramură de compatibilitate  
**Cauza:** Fișierul era deserializat întâi ca `ProjectData`; pe un array JSON, `JsonSerializer` aruncă `JsonException`, așa că ramura pentru `List<SurveyPoint>` nu era atinsă niciodată  
**Fix:** `ProjectService.ParseProjectJson` alege formatul după tipul rădăcinii JSON (obiect = proiect complet, array = format vechi); încărcarea manuală și cea automată folosesc aceeași funcție (înainte erau două copii)  
**Lecție:** Codul de compatibilitate trebuie testat cu un fișier real în formatul vechi

---

### BUG-2026-026 🟠 — Raportul Doctor dispărea la fiecare scanare
**Simptom:** Cu Auto-Scan pornit, panoul Doctor se golea la fiecare 5 secunde; la fel după orice scanare manuală  
**Cauza:** Reîmprospătarea listei deselecta și apoi reselecta rețeaua, iar `OnSelectedNetworkChanged` ștergea raportul de fiecare dată  
**Fix:** `ScanAsync` păstrează raportul dacă după scanare e selectat același access point (același BSSID)  
**Lecție:** Evenimentele „selecția s-a schimbat” se declanșează și la reîmprospătări, nu doar la alegerea utilizatorului

---

### BUG-2026-027 🟠 — Doctor: recomandări de canal greșite
**Simptom:** (1) Cu toate canalele 2.4 GHz libere, raportul spunea „Schimbă pe Canalul 1 pentru îmbunătățire de ~0%” unei rețele de pe canalul 6; (2) o rețea 5 GHz pe canalele 120–132, 144 sau 169–177 nu primea nicio penalizare de interferență și niciun calcul de câștig; (3) rețeaua analizată se număra ca propriul vecin (+10 congestie dacă avea semnal bun)  
**Cauza:** (1) La egalitate câștiga primul canal din listă; (2) canalul curent nu era în lista analizată; (3) lista de vecini includea access point-ul analizat  
**Fix:** Canalul curent rămâne recomandat dacă niciun altul nu e clar mai bun (marjă 5%); canalul curent e adăugat mereu în analiză; access point-ul analizat e exclus din vecini și din detecția „spectru supraaglomerat” (confirmat prin test: canal 6 liber → rămâne 6, congestie 0)  
**Lecție:** Regulile de decizie trebuie verificate și pe cazul „totul e deja bine”

---

### BUG-2026-028 🟠 — Praguri de semnal afișate diferit de cele calculate
**Simptom:** PDF-ul de optimizare și legenda heatmap-ului arătau „Excelent > -50 / Bun -50…-65 / Zonă moartă < -85”, dar statisticile folosesc -55 / -70 / -80 / -90 dBm. În PDF, o creștere a zonelor moarte era colorată verde („mai bine”)  
**Cauza:** Etichetele scrise manual nu au urmat pragurile din `PropagationModel.BuildStats`; culoarea deltei considera orice creștere ca bună  
**Fix:** Etichetele din PDF, legendele „SEMNAL WiFi” / „SEMNAL SIMULAT” și tooltip-ul „Generează heatmap” folosesc pragurile reale; la „Slab” și „Zonă moartă”, creșterea e roșie  
**Lecție:** Pragurile afișate trebuie să vină din aceeași sursă ca pragurile calculate

---

### BUG-2026-029 🟠 — Stare rămasă de la datele anterioare
**Simptom:** (1) După încărcarea unui plan nou, suprapunerea „Zone moarte” a planului vechi rămânea pe ecran; (2) după „Șterge punctele”, pozițiile recomandate, heatmap-ul optimizat și comparația Înainte/După rămâneau, deși fuseseră calculate din punctele șterse; (3) „Plan grilă nou” scotea obstacolele de pe ecran, dar ele rămâneau în model și atenuau semnalul în continuare  
**Cauza:** Fiecare acțiune de reset curăța doar o parte din stare  
**Fix:** `LoadMapAsync` șterge și `DeadZoneOverlay`; `ClearSurveyPoints` șterge rezultatele optimizării și revine la vizualizarea normală; `StartNewGridCanvas` apelează `ClearMapElements` (care golește și Undo, ce indica stroke-uri șterse)  
**Lecție:** Orice reset trebuie să ia în calcul tot ce a fost calculat din datele șterse

---

### BUG-2026-030 🟡 — Punct de măsurare „fantomă” fără date WiFi
**Simptom:** Click pe hartă înainte de scanare → apărea un punct roșu, dar mesajul spunea „Scanați mai întâi” și punctul nu era salvat (dispărea la redesenare)  
**Cauza:** Punctul era desenat înainte ca ViewModel-ul să verifice dacă există rețele  
**Fix:** `RecordSurveyPointAt` desenează punctul doar dacă există date WiFi (click stânga și click dreapta)  
**Lecție:** Interfața desenează rezultatul unei acțiuni după validare, nu înainte

---

### BUG-2026-031 🟡 — Terminal: întărire la comenzile trimise către cmd.exe
**Simptom (potențial):** `ping x & altă_comandă` rula și a doua comandă (prin `adapter enable/disable`, chiar ca administrator); comenzile cu mult output pe stderr puteau bloca terminalul; `router open` putea deschide o adresă IPv6 invalidă (`http://fe80::1%12`); `dns set` accepta orice text  
**Cauza:** Argumentele erau concatenate direct în `cmd.exe /c …`; stdout era citit complet înainte de stderr (blocaj clasic când bufferul stderr se umple); primul gateway putea fi IPv6  
**Fix:** Argumentele cu operatori shell (`& | < > ^ " %`) sunt respinse; stderr e redirecționat în stdout (`2>&1`); `router open` alege gateway-ul IPv4; `dns set` acceptă doar adrese IP valide  
**Lecție:** Textul tastat de utilizator nu se concatenează nevalidat într-o comandă shell, chiar dacă utilizatorul e chiar proprietarul calculatorului

---

### BUG-2026-032 🟡 — Probleme mărunte
- Mesajul de restaurare spunea „Se găsit ultimul proiect” → „S-a găsit”
- Cărămida, ușa și televizorul apăreau ca „Obiect” în mesajele de status și la Undo
- Barele de distribuție din panoul AI foloseau o lățime fixă de 90 px când bara „Excelent” era 0%
- Canalele 5 GHz 169–177 (UNII-4, până la 5885 MHz) primeau canalul 0
- `ResetImageTransformations` / `SetOptimizedMapSize` împărțeau la `DpiX` fără protecția din `MapWidthDip`
- Cod mort eliminat: `DrawOptimalRouterIndicator` (nefolosit din v2.3), `OptimizedHeatmapReadyMessage`, `FormatBssid`

---

## Sesiunea v2.5 — Planificare mesh cu Simulated Annealing (Etapa 4)

Nu s-au găsit bug-uri noi în codul existent. Trei probleme observate în timpul testelor sintetice, rezolvate înainte de integrarea în interfață:

### DESIGN-2026-003 — Numerotarea nodurilor nu urma lanțul backhaul
**Simptom:** În explicații apărea „Nodul 2 se leagă de nodul 3” înainte de legătura nodului 3 cu routerul principal — greu de urmărit pe hartă  
**Cauza:** Nodurile păstrau ordinea din Simulated Annealing (ordinea în care au fost adăugate de pornirea greedy), nu ordinea din arborele backhaul  
**Fix:** `BackhaulTree` întoarce și ordinea în care nodurile intră în arbore; planul final e renumerotat după ea, deci fiecare nod se leagă de un nod cu număr mai mic  
**Lecție:** Numerotarea afișată trebuie să urmeze structura pe care o explicăm, nu ordinea internă a algoritmului

---

### DESIGN-2026-004 — Scorul mesh și scorul unui singur router nu se pot compara direct
**Simptom (potențial):** „Mesh 58/100” lângă „Varianta #1 50/100” ar sugera un câștig de 8 puncte, deși criteriile diferă (backhaul în loc de poziție)  
**Cauza:** Pentru un satelit, criteriul de poziție (centru, fără margini) nu are sens, iar calitatea legăturii dintre noduri e esențială; scorurile au aceleași componente de semnal, dar a treia componentă e alta  
**Fix:** Explicațiile planului mesh compară în **dBm** (cel mai slab punct, acoperire) cu cel mai bun router unic și cu routerul actual, nu în puncte de scor; documentația menționează diferența  
**Lecție:** O comparație între variante construite cu funcții obiectiv diferite se face pe mărimi fizice comune

---

### DESIGN-2026-005 — „acoperire 100% în loc de 100%”
**Simptom:** Explicația comparației cu routerul unic repeta aceeași valoare când acoperirea era deja completă  
**Cauza:** Linia includea acoperirea necondiționat  
**Fix:** Acoperirea apare doar dacă diferă cu cel puțin 1%  
**Lecție:** Explicațiile automate trebuie testate pe cazurile în care diferența e zero

---

## Sesiunea v2.4 — Restricții practice + alegerea benzii (Etapa 3)

Nu s-au găsit bug-uri noi în codul existent. Două probleme de design au fost observate în timpul implementării și evitate înainte să ajungă în aplicație:

### DESIGN-2026-001 — Rază de mutare mică → o singură variantă recomandată
**Simptom (potențial):** Cu limita de 2 m, Top-5 ar fi returnat o singură poziție  
**Cauza:** Distanța minimă între variante era fixă (`max(1.5 m, 60px)`), aproape cât diametrul cercului permis; în plus grila coarse de 40px avea prea puține puncte în cerc  
**Fix:** Separarea scade la `R/2` când există limită; cercul primește grila proprie (`RelocationCandidates`). Testat: 5 variante distincte, toate ≤ 2 m  
**Lecție:** Parametrii gândiți pentru toată casa trebuie revăzuți când spațiul de căutare se micșorează

---

### DESIGN-2026-002 — Comparație „Înainte/După” pe benzi diferite
**Simptom (potențial):** Măsurători pe 2.4 GHz, optimizare pe 5 GHz → „Înainte” (IDW 2.4 GHz) vs „După” (simulare 5 GHz) ar fi arătat o scădere falsă de acoperire, iar zonele ar fi afișat valori „azi” de pe altă bandă  
**Cauza:** Statistica „Înainte” și valorile „azi” ale zonelor vin din măsurători, care există doar pe banda măsurată  
**Fix:** Pe altă bandă, „Înainte” = routerul actual simulat pe banda aleasă (rank 0); valorile „azi (măsurat)” ale zonelor se omit  
**Lecție:** O comparație e corectă doar dacă ambele părți descriu aceeași bandă și aceeași arie

---

## Sesiunea v2.3 — Optimizare AI personalizabilă (Etapa 2)

### BUG-2026-014 — Heatmap și optimizare decalate pentru planuri cu DPI ≠ 96
**Simptom:** Pe planuri JPG de 72 DPI sau pe schițe salvate pe ecrane cu scalare (ex. 144 DPI), heatmap-ul nu se suprapunea pe punctele de măsurare, iar poziția optimă putea ieși în afara casei  
**Cauza:** Heatmap-ul, zonele moarte și optimizarea foloseau `FloorPlan.PixelWidth/PixelHeight` (pixeli reali ai imaginii), dar punctele de măsurare, obstacolele și pereții sunt în unități WPF (DIP, 1/96 inch), pentru că imaginea e afișată cu `Stretch=None`. La 144 DPI, o imagine de 1500 px are pe ecran 1000 DIP → calculul se făcea pe un spațiu de 1.5× mai mare decât cel al punctelor. Fix-ul din BUG-2026-012 folosea tot pixelii reali  
**Fix:** `MainViewModel.MapWidthDip/MapHeightDip` (`PixelWidth × 96 / DpiX`), folosite la heatmap, zone moarte și optimizare — același calcul ca `SetOptimizedMapSize` / `ResetImageTransformations`  
**Lecție:** O singură convenție de coordonate (DIP) pentru tot ce se calculează pe hartă; pixelii reali contează doar la randare

---

### BUG-2026-015 — Tooltip-uri depășite după v2.2
**Simptom:** Unealta Router spunea „Nu afectează calculele de optimizare”, iar „Perete (liber)” promitea -10 dBm fix  
**Cauza:** Din v2.2 routerul marcat e folosit la calibrarea modelului, iar atenuarea pereților depinde de bandă (5 / 8 / 12 dB); textele nu au fost actualizate  
**Fix:** Tooltip-uri rescrise; unealta redenumită „Router actual”  
**Lecție:** La schimbarea unui algoritm, căutarea textelor din UI care îl descriu face parte din fix

---

## Sesiunea v2.2 — Corectare algoritm optimizare (Etapa 1)

Bug-uri găsite la analiza codului de optimizare, înainte de adăugarea opțiunilor personalizabile.

### BUG-2026-001 — Poziția „optimă” era trasă spre locul unde stă deja routerul
**Simptom:** Recomandarea AI ieșea frecvent aproape de poziția actuală a routerului, chiar dacă acoperirea ar fi fost mai bună în altă parte  
**Cauza:** Scorul multi-criteriu conținea „consistență cu măsurătorile” (30%): candidatul care *explică* cel mai bine semnalele măsurate primea punctaj mare. Asta e **localizarea routerului actual**, nu optimizarea — cu cât poziția e mai aproape de cea reală, cu atât simularea seamănă mai bine cu măsurătorile  
**Fix:** Măsurătorile sunt folosite doar ca să **învețe modelul** (pas 1: localizare router actual, pas 2: calibrare TX + n); scorul de optimizare conține doar semnal minim (50%), uniformitate (35%) și poziție (15%)  
**Verificare:** Test sintetic (router real la (200,150), 15 măsurători) — poziția optimă iese în centrul zonei (339,294), nu lângă routerul actual  
**Lecție:** Nu amesteca „unde este X” cu „unde ar trebui să fie X” în aceeași funcție obiectiv

---

### BUG-2026-002 — Puterea TX era calibrată la poziția optimă, nu la routerul real
**Simptom:** TX-ul calibrat (afișat în status) varia nerealist între rulări; heatmap-ul optimizat era prea optimist sau prea pesimist  
**Cauza:** `CalibrateTxPower(optimalPosition, ...)` inversa modelul LDPL presupunând că semnalele măsurate au fost emise din poziția **recomandată** — dar ele au fost emise de routerul actual, din altă parte  
**Fix:** Calibrarea se face față de routerul actual (marcat de utilizator sau estimat din măsurători) în `CalibrateModel()`  
**Lecție:** Inversarea unui model fizic are sens doar cu sursa reală a datelor

---

### BUG-2026-003 — Căutarea poziției folosea TX-ul necalibrat
**Simptom:** Calibrarea nu influența deloc poziția recomandată  
**Cauza:** În `MainWindow`, `FindOptimalPosition` rula **înainte** de `CalibrateTxPower`, pe o instanță separată de serviciu, cu TX implicit 20/23 dBm  
**Fix:** Un singur pipeline pe aceeași instanță: localizare → calibrare → căutare → heatmap → statistici

---

### BUG-2026-004 — Routerul plasat de utilizator pe hartă era ignorat
**Simptom:** Unealta Router din toolbox nu avea niciun efect asupra optimizării  
**Cauza:** `ElementType.Router` era tratat doar ca obstacol cu penalizare 0  
**Fix:** `LocateCurrentRouter()` folosește routerul marcat (centrul iconiței: `X + 20`, `Y + 20`); dacă sunt mai multe, îl alege pe cel care explică cel mai bine măsurătorile

---

### BUG-2026-005 — Comparația Înainte/După folosea două modele fizice diferite
**Simptom:** Procentele de îmbunătățire din panoul „ANALIZĂ AI OPTIMIZARE” și din PDF nu erau de încredere  
**Cauza:**
- „Înainte” (`CalculateRealStats`): 10 dB/perete, 2.5 dB/m pe orice bandă, fără factorul IDW physics-informed din v2.1 (deci altă hartă decât cea afișată), puncte fără rețea excluse
- „După” (`CalculateOptimizedStats`): 5/8/12 dB/perete per bandă
- Arii diferite: „Înainte” număra pixelii peste -95 dBm, „După” tot cercul de acoperire, inclusiv în afara casei

**Fix:** `PropagationModel` comun; ambele statistici pe aceeași arie (`CoverageSamples`: dreptunghiul punctelor + 1 m); „Înainte” folosește exact funcția cu care se desenează heatmap-ul (`EstimateIdw`)  
**Verificare:** În testul sintetic ambele statistici au 6035 eșantioane  
**Lecție:** O comparație e validă doar cu aceeași metodă de măsură și aceeași populație

---

### BUG-2026-006 — `AvgWallCount` (pereți traversați) calculat greșit
**Simptom:** Numărul mediu de pereți afișat nu corespundea planului  
**Cauza:** `wallCount = atenuare / _wallPenaltyDbm` — atenuarea era calculată cu 10 dB/perete **plus** obstacolele (frigider, TV...), apoi împărțită la 5/8/12 dB  
**Fix:** `PathAttenuation()` numără direct pereții intersectați (pereți desenați + ștampile ConcreteWall/BrickWall)

---

### BUG-2026-007 — Obstacolele atenuau diferit în căutare față de statistici
**Simptom:** Inconsecvență între poziția aleasă și statisticile ei  
**Cauza:** Căutarea folosea atenuare parțială (minim 50%, după cât de central trece raza prin obstacol); statisticile și heatmap-ul real foloseau penalizarea întreagă  
**Fix:** Toate calculele folosesc `PropagationModel.PathAttenuation` (atenuare parțială)

---

### BUG-2026-008 — WiFi 7 MLO inaccesibil și ignorat de căutare
**Simptom:** Simularea WiFi 7 descrisă în documentație nu putea fi folosită  
**Cauza:** `ConfigureWifi7Mlo()` nu era apelată nicăieri; chiar activată, `FindOptimalPosition` folosea modelul pe o singură bandă (MLO exista doar în desenarea heatmap-ului)  
**Fix:** `CheckBox` în interfață; `SignalAt()` aplică MLO (max pe 3 benzi) în căutare, heatmap și statistici

---

### BUG-2026-009 — Rețelele de 6 GHz erau detectate ca 2.4 GHz sau 5 GHz
**Simptom:** O rețea WiFi 6E/7 pe 6 GHz apărea cu eticheta „2.4G” sau „5G”, cu parametri fizici greșiți în heatmap, optimizare și Doctor  
**Cauza:** Banda se deducea doar din numărul canalului (`>177 → 6 GHz, >14 → 5 GHz`). Canalele 6 GHz sunt numerotate tot 1–233 (ex: canal 5 = 5975 MHz), deci se suprapun cu numerele de canal 2.4/5 GHz  
**Fix:** Scanerul salvează frecvența reală (`FrequencyMhz`); banda se calculează din frecvență (`WifiBandHelper.FromFrequency`), cu fallback pe canal pentru proiectele vechi; Doctor are listă de canale 6 GHz + PSC  
**Lecție:** Numărul canalului nu e unic între benzi; frecvența este

---

### BUG-2026-010 — Mai multe routere cu același SSID: se vedea doar unul (+ alerta Multi-AP falsă/absentă)
**Simptom:** În clădiri cu mai multe routere / extendere cu același nume apărea un singur rând; „Sistem Multi-AP detectat” nu apărea niciodată pentru routere reale  
**Cauza:** Scanerul grupa după SSID (+bandă) și păstra doar cel mai puternic AP; în Doctor `sameSSIDCount` număra doar intrările din aceeași bandă, care după grupare erau mereu 1  
**Fix:** Un rând per BSSID; heatmap-ul folosește cel mai puternic AP al rețelei în fiecare punct (`SurveyPoint.SignalFor`); Doctor numără BSSID-uri distincte pe aceeași bandă

---

### BUG-2026-011 — Trend semnal amestecat între routere
**Simptom:** Trendul ↑/↓ și alerta de degradare oscilau fără motiv în rețele cu mai multe AP-uri  
**Cauza:** Istoricul (`_signalHistory`) era indexat după SSID → valorile de la AP-uri diferite intrau în aceeași coadă  
**Fix:** Istoric indexat după BSSID

---

### BUG-2026-012 — Suprapunerea „Zone moarte” decalată / scalată greșit la activare din buton
**Simptom:** La activarea zonelor moarte din header, masca roșie nu se suprapunea exact pe heatmap  
**Cauza:** `ToggleDeadZone` folosea `FloorPlanImage.ActualWidth/ActualHeight` (dimensiunea **afișată**) în loc de dimensiunea în pixeli a planului; folosea `PixelsPerMeter` chiar dacă harta nu era calibrată (heatmap-ul folosea 50 px/m); puncte fără rețea excluse (heatmap-ul le includea ca -100)  
**Fix:** `FloorPlan.PixelWidth/PixelHeight`, aceeași scară ca heatmap-ul, aceeași funcție `BuildHeatmapPoints`  
**Notă v2.3:** dimensiunea corectă e cea în DIP, nu în pixeli reali — completat în BUG-2026-014

---

### BUG-2026-013 — Thread-safety: pereții citiți de pe thread-ul de fundal în timp ce utilizatorul desenează
**Simptom:** Risc de `InvalidOperationException` („collection was modified”) dacă utilizatorul desenează în timpul generării heatmap / optimizării  
**Cauza:** `EditorCanvas.Strokes` era trimis direct în `Task.Run`  
**Fix:** `EditorCanvas.Strokes.Clone()` pe thread-ul UI înainte de calcul

---

### Închise din lista OPEN
- **OPEN-002** (canal inconsistent la reload) — **REZOLVAT**: rețeaua selectată (SSID + bandă) se salvează în proiect
- **OPEN-003** (race condition auto-load) — **PARȚIAL**: pereții sunt copiați înainte de calcul; restul rămâne protejat de overlay-ul `IsProcessing`
- **OPEN-004** (`GoodPercent`/`FairPercent`/`PoorPercent` lipsă) — **NU ERA BUG**: `CalculateRealStats` popula toate câmpurile; acum ambele statistici folosesc `PropagationModel.BuildStats`

---

## Sesiunea v2.1 — AI Improvements + UX Polish

### BUG-2025-001 — CS0103: 'GRID_STEP' does not exist după refactorizare ierarhică
**Simptom:** Build fail — `error CS0103: The name 'GRID_STEP' does not exist in the current context` în `RouterOptimizationService.cs` linia 502  
**Cauza:** Constanta `GRID_STEP = 10` a fost înlocuită cu `COARSE_STEP / FINE_STEP`, dar metoda `GenerateWeightedEvaluationPoints` folosea încă `GRID_STEP * 3` — necapturat de Find & Replace deoarece era într-un loc diferit  
**Fix:** Înlocuit `GRID_STEP * 3` cu `COARSE_STEP * 3` în `GenerateWeightedEvaluationPoints`  
**Lecție:** La redenumirea constantelor, verifică **toate** locurile de utilizare cu Grep, nu doar zona modificată

---

### BUG-2025-002 — Regresie performanță heatmap după IDW physics-informed
**Simptom:** Generarea heatmap-ului durează vizibil mai mult față de versiunea anterioară  
**Cauza:** `Math.Exp(wallPenalty / 30.0)` era apelat pentru fiecare pereche pixel-punct, inclusiv când `wallPenalty == 0` (cazul cel mai frecvent — fără pereți sau obiecte între punct și pixel)  
**Fix:** Guard de performanță: `double wallFactor = wallPenalty > 0.0 ? Math.Exp(wallPenalty / 30.0) : 1.0;`  
**Efect:** Performanța revine la nivelul original pentru proiecte fără pereți desenați; proiectele cu mulți pereți sunt puțin mai lente (acceptabil — calculul este fizic mai corect)  
**Lecție:** Funcțiile matematice transcendente (`exp`, `log`, `sqrt`) în inner loop-uri de milioane de iterații pot degrada semnificativ performanța; early-exit pentru cazul neutru (factor=1) este o optimizare sigură

---

### BUG-2025-003 — CS1626/CS1631: yield return în try-catch (adapter UAC elevation)
**Simptom:** Build fail — `error CS1626: Cannot yield a value in the body of a try block with a catch clause` și `error CS1631: Cannot yield a value in the body of a catch clause`  
**Cauza:** Prima implementare a UAC elevation folosea `yield return` direct în interiorul blocului `try-catch` — interzis în C# pentru async iteratoare  
**Fix:** Rezultatele (success/error) colectate în variabile locale (`elevOk`, `elevErrMsg`) în afara try-catch; `yield return` apelat după blocul try-catch  
**Lecție:** C# nu permite `yield return` / `yield break` în interiorul blocurilor `try-catch`; extrage rezultatele în variabile locale și fă yield după

---

### Potențiale Bug-uri Viitoare (OPEN)

#### OPEN-002 — Heatmap channel mismatch la reload proiect
**Risc:** La auto-load sesiune (v2.1), heatmap-ul este regenerat automat cu `SelectedNetwork.Channel`. Dacă proiectul salvat a avut un canal diferit de cel curent al rețelei (re-scanare după reload), parametrul `airLossPerMeter` poate fi inconsistent cu datele salvate.  
**Severitate:** Scăzută — nu afectează funcționalitatea, doar acuratețea vizuală a heatmap-ului  
**Status:** OPEN — de monitorizat; fix posibil prin salvarea `Channel` în `ProjectData`

#### OPEN-003 — Auto-load race condition la GenerateHeatmap pe startup
**Risc:** `TryAutoLoadLastProjectAsync` apelează `GenerateHeatmap()` la final dacă există date suficiente. Dacă utilizatorul interacționează cu UI-ul în timpul acestei generări asincrone (apasă un buton, schimbă rețeaua), starea poate deveni inconsistentă.  
**Severitate:** Scăzută — protejat parțial de `IsProcessing` overlay; generarea heatmap este single-threaded pe thread-ul UI  
**Status:** OPEN — de investigat dacă se manifestă în practică

#### OPEN-004 — QuestPDF export optimization: `GoodPercent`/`FairPercent`/`PoorPercent` pot lipsi din `CoverageStats`
**Risc:** `ExportOptimizationReport` accesează `before.GoodPercent`, `before.FairPercent`, `before.PoorPercent`. Dacă `CoverageStats` este generat de `CalculateRealStats` (varianta IDW din survey points), aceste câmpuri pot fi 0 dacă nu sunt calculați explicit.  
**Severitate:** Medie — PDF-ul ar arăta date incorecte (0%) fără eroare vizibilă  
**Status:** OPEN — de verificat că `RouterOptimizationService.CalculateRealStats` populează toate câmpurile din `CoverageStats`

#### OPEN-005 — Memory leak potențial în `TryAutoLoadLastProjectAsync` la apel repetat
**Risc:** `TryAutoLoadLastProjectAsync` trimite `WeakReferenceMessenger` messages și înregistrează strokes noi fără să curețe explicit listeners vechi. La un reload manual urmat de auto-load, ar putea exista duplicate listeners.  
**Severitate:** Scăzută — `WeakReferenceMessenger` folosește weak references, GC curăță automat  
**Status:** MONITORIZAT

---

## Sesiunea Post-Teză (v2.0)

### BUG-2024-001 — Build fail după eliminarea toggle-ului BASIC/EXPERT
**Simptom:** `XamlParseException` la pornire — `Grid.Row` cu valoare invalidă  
**Cauza:** Prima încercare de ștergere a row-ului toggle a marcat `Grid.Row="999_REMOVED"` (invalid în XAML)  
**Fix:** Citit blocul complet cu delimitatoarele corecte, înlocuire atomică a întregii secțiuni incluzând `<ScrollViewer Grid.Row="2"` → `Grid.Row="1"`  
**Lecție:** XAML nu permite atribute invalide; orice modificare structurală trebuie să fie completă și consistentă

---

### BUG-2024-002 — Tag-uri XAML neînchise după adăugare Beginner's Guide
**Simptom:** Build fail — `XamlParseException: unexpected end of element 'Grid'`  
**Cauza:** La adăugarea Border-ului „Beginner's Guide", StackPanel-ul interior și Border-ul exterior nu au fost închise corect (`</StackPanel></Border>` lipseau)  
**Fix:** `Read` pentru zona afectată → Edit cu structura completă corect închisă  
**Lecție:** La adăugare de containere WPF imbricate, verifică întotdeauna că fiecare element deschis are perechea de închidere

---

### BUG-2024-003 — CS8425 Warnings: `[EnumeratorCancellation]` lipsă
**Simptom:** 4× `warning CS8425: Async-iterator has CancellationToken parameter not decorated with [EnumeratorCancellation]`  
**Cauza:** Metodele `ShellStreamAsync`, `WifiCommandAsync`, `AdapterCommandAsync`, `DnsCommandAsync` — toateasync iteratoare cu `CancellationToken ct` fără atribut  
**Fix:** Adăugat `using System.Runtime.CompilerServices;` + `[EnumeratorCancellation]` pe fiecare parametru `ct`  
**Lecție:** Orice async iterator care expune `CancellationToken` ca parametru trebuie decorat cu `[EnumeratorCancellation]` pentru ca token-ul din `GetAsyncEnumerator()` să fie propagat corect

---

### BUG-2024-004 — CA2024: `EndOfStream` în async method
**Simptom:** `warning CA2024: Do not use proc.StandardOutput.EndOfStream in an async method`  
**Cauza:** Pattern clasic `while (!stream.EndOfStream)` blochează sincron thread-ul în context async  
**Fix:** Schimbat la `while ((line = await stream.ReadLineAsync(ct)) is not null)` — `ReadLineAsync` returnează `null` la EOF  
**Lecție:** În `async` context, folosește mereu variantele `Async` ale operațiunilor de I/O; `EndOfStream` e sincron și poate crea deadlock-uri cu `ConfigureAwait(false)`

---

## Sesiunea de Teză (v1.0 — commits istorice)

### BUG-HIST-001 — Heatmap verde se extinde infinit în afara casei
**Simptom:** Chiar și colțuri fără nicio măsurătoare apăreau verde intens  
**Cauza:** IDW pur fără penalizare distanță → puncte cu semnal bun dominau toată harta  
**Fix:** Adăugat `airLoss = distMeters * 2.5` (Free Space Path Loss simplificat 2.5 dBm/m)  
**Efect:** Heatmap se „contractă" natural în jurul punctelor de măsurare

---

### BUG-HIST-002 — Routerul sugerat mereu în centrul geometric al hărții
**Simptom:** Indiferent de survey points, optimizatorul recomanda centrul exact al imaginii  
**Cauza:** Scorul de uniformitate folosea valori dBm negative (ex: -65) ridicate la putere → valori enorme care dominau scorul; punctele bune și proaste aveau aceeași greutate  
**Fix:** Normalizat semnalul la `(signal + 90) / 60` → [0, 1] înainte de calcul scor; scor compus cu ponderi distincte pentru semnal minim, uniformitate, poziție

---

### BUG-HIST-003 — OptimizedHeatmapImage nu afișa nimic (dimensiune 0×0)
**Simptom:** View-ul Optimized era gol chiar și după optimizare reușită  
**Cauza:** `Image` din Optimized view nu avea `x:Name` → `SetOptimizedMapSize()` căuta `OptimizedFloorPlanImage` prin `FindName()` și returna null  
**Fix:** Adăugat `x:Name="OptimizedFloorPlanImage"` pe elementul `Image` din Optimized view  
**Lecție:** WPF `FindName()` necesită `x:Name` explicit; binding-ul la `Source` funcționează fără, dar manipularea prin cod-behind necesită name

---

### BUG-HIST-004 — Plan vechi rămânea vizibil după încărcarea unui plan nou
**Simptom:** Survey points, obstacole și strokes din sesiunea anterioară rămâneau pe canvas la `LoadMapAsync`  
**Cauza:** `LoadMapAsync` seta `FloorPlan = bitmap` fără a curăța starea vizuală  
**Fix:** Reset complet în `LoadMapAsync` înainte de a seta noul plan: `_surveyPoints.Clear()`, `_mapElements.Clear()`, `SurveyPointCount = 0`, `WeakReferenceMessenger.Send(new ClearSurveyPointsMessage())`, `WeakReferenceMessenger.Send(new ResetMapCanvasMessage())`

---

### BUG-HIST-005 — K-Means crash cu <3 canale disponibile
**Simptom:** `InvalidOperationException` în `ApplyKMeansClustering` pe rețele cu puțini vecini  
**Cauza:** K-Means cu `numberOfClusters: 3` pe mai puțin de 3 sample-uri  
**Fix:** Try/catch în jurul întregii logici ML; fallback la `Status = "⚪ Necunoscut"` dacă ML.NET eșuează  
**Lecție:** ML.NET nu validează că numărul de sample-uri ≥ k; validarea trebuie făcută manual sau învelită în try/catch

---

### BUG-HIST-006 — `DistanceToLineSegment` returna distanță greșită pentru segmente punctuale
**Simptom:** Obstacole cu X=Y=0 aveau atenuare aplicată eronat pe toată harta  
**Cauza:** Segment cu `lenSq=0` → împărțire la 0 la calculul lui `t`  
**Fix:** `if (lenSq == 0) return Distance(point, lineStart)` — segment punctual tratat ca punct simplu

---

### BUG-HIST-007 — Undo/Redo nu funcționa după `LoadProjectAsync`
**Simptom:** Ctrl+Z după încărcarea unui proiect salvat ducea la stare inconsistentă  
**Cauza:** `LoadProjectAsync` popula `_surveyPoints` direct fără să curețe `_undoStack` și `_redoStack`  
**Fix:** Reset explicit: `_undoStack.Clear(); _redoStack.Clear(); OnPropertyChanged(nameof(CanUndo)); OnPropertyChanged(nameof(CanRedo));` la începutul `LoadProjectAsync`

---

### BUG-HIST-008 — Calibrare activată involuntar la click pe hartă
**Simptom:** Uneori, click-ul normal pe hartă declanșa modul calibrare  
**Cauza:** `_isCalibrating = true` rămânea setat dacă utilizatorul apăsa Escape după un StartCalibration inițiat din wizard dar nu finaliza  
**Fix:** `_isCalibrating = false; Mouse.OverrideCursor = null;` în handler-ul `Escape` din `Window_KeyDown`

---

### BUG-HIST-009 — InkCanvas captura mouse-ul și bloca pan/zoom harta
**Simptom:** Harta nu putea fi pan-uită dacă InkCanvas era vizibil (chiar și în mod None)  
**Cauza:** `InkCanvas.IsHitTestVisible = true` rămânea setat după dezactivarea drawing mode  
**Fix:** La orice schimbare de tool non-draw: `EditorCanvas.IsHitTestVisible = false` eliberează harta  
**Lecție:** WPF hit-testing se propagă prin layere; un element invizibil-logic dar cu `IsHitTestVisible=true` consumă toate event-urile mouse

---

### BUG-HIST-010 — Heatmap generat incorect după schimbarea rețelei selectate
**Simptom:** Heatmap-ul afișa semnalul rețelei precedente, nu al celei nou selectate  
**Cauza:** `GenerateHeatmap()` folosea `SelectedNetwork.SSID` snapshot-at la momentul apelului, dar binding-ul UI se actualiza asincron  
**Fix:** `RequestHeatmapGenerationMessage` transportă `TargetSSID` explicit — valoarea corectă e capturată la momentul declanșării comenzii, nu la execuție  
**Lecție:** În WPF async, nu te baza pe `SelectedNetwork` în closure-uri; capturează valorile relevante înainte de `await`

---

## Bugs Known / Nerezolvate

### OPEN-001 — Terminal: comenzile `adapter enable/disable` necesită UAC
**Simptom:** `netsh interface set interface ... enable` eșuează silențios dacă app-ul nu rulează ca Administrator  
**Status:** REZOLVAT în v2.1 — UAC elevation (`Verb = "runas"`) când aplicația nu rulează ca Administrator  
**Plan:** La o versiune viitoare: detect privilege level la startup și solicita UAC elevation selectiv

---

### OPEN-002 — Heatmap `airLoss` nu este calibrat per bandă
**Simptom:** Pe rețele 5 GHz, heatmap-ul Normal supraestimează raza de acoperire (2.5 dBm/m e corect pentru 2.4 GHz, dar 5 GHz ar trebui ~4.0 dBm/m)  
**Status:** REZOLVAT în v2.1 (pierdere în aer per bandă) și extins în v2.2 (atenuare pereți per bandă, bandă detectată din frecvență)
**Plan:** Detecta banda din `SelectedNetwork.Channel` și scala `airLoss` corespunzător
