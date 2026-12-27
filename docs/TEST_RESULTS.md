# Rezultate testare și comparații între versiuni — WiFi Signal Optimizer

Rezultatele testelor rulate în timpul dezvoltării: compilare, pornire aplicație, teste sintetice pe algoritmul de optimizare, comparația directă **v2.1 (commit `4f2a7bd`) vs. v2.4** și evaluarea planificării **mesh (v2.5)**, verificarea completă **v2.6**, a doua verificare **v2.7**, interfața nouă **v2.8**, corecția din măsurători **v2.9** (inclusiv pe date reale) și routerul marcat pe hartă / predicția fără măsurători **v2.10**.  
Modificările de cod sunt descrise în [CHANGELOG.md](CHANGELOG.md), bug-urile în [BUGLOG.md](BUGLOG.md).

> Toate cifrele de mai jos provin din rulări reale ale codului (programe de test separate care apelează direct `RouterOptimizationService`), nu din estimări.  
> Testele manuale din interfață pentru v2.3 – v2.10 **nu au fost încă făcute** — vezi secțiunea 7.

---

## 1. Metodologie

### 1.1 Scenariul sintetic (adevărul cunoscut)
Ca să putem spune dacă o recomandare e „mai bună”, avem nevoie de o casă în care știm semnalul real în orice punct:

| Parametru | Valoare |
|---|---|
| Casă | 16 × 12 m (800 × 600 px la 50 px/m) |
| Perete interior | vertical, la x = 450 px (9 m), atenuare reală 5 dB |
| Router real | (200, 150) px — colțul stânga-sus |
| Semnal real | TX 18 dBm, exponent n = 3.0, pierdere fixă -4 dB, zgomot ±1 dB |
| Măsurători | 15 puncte aleatoare în casă, 5 seturi diferite (seed 1–5) |
| Rețea | „Home”, 2.4 GHz, canal 6 |

Fiecare versiune primește doar ce ar primi și în aplicație (cele 15 măsurători, peretele desenat, dimensiunea hărții) și trebuie să recomande o poziție.  
Poziția recomandată e apoi evaluată cu **semnalul real** pe o grilă de 10 px în toată casa:
- **min** — cel mai slab punct din casă (cel mai important pentru utilizator)
- **medie** — semnalul mediu
- **colț birou** — cel mai slab punct din camera îndepărtată (600–750, 420–540 px), de partea cealaltă a peretelui

### 1.2 Limitări (de menționat la prezentare)
- Semnalul „real” e generat cu același tip de model (LDPL + pereți) pe care îl folosește aplicația. Testul verifică dacă algoritmul **învață corect parametrii și caută corect**, nu cât de bine aproximează LDPL o casă adevărată.
- Versiunea v2.1 avea n = 3.0 fix pe 2.4 GHz — exact valoarea reală din scenariu, deci testul o avantajează ușor pe v2.1 la acest parametru.
- O singură geometrie (un perete). Rezultatele pe planuri reale pot diferi.

---

## 2. Comparație v2.1 → v2.4 (același scenariu, aceleași măsurători)

### 2.1 Pe fiecare set de măsurători

| Seed | Versiune | Poziție recomandată | Min real | Medie reală | Colț birou | Distanță de routerul real |
|---|---|---|---|---|---|---|
| 1 | v2.1 | (309, 184) | -63.1 dBm | -48.7 dBm | -62.7 dBm | 2.3 m |
| 1 | **v2.4** | (429, 289) | **-59.0 dBm** | **-47.6 dBm** | **-58.4 dBm** | 5.4 m |
| 2 | v2.1 | (430, 294) | -58.9 dBm | -47.5 dBm | -58.2 dBm | 5.4 m |
| 2 | **v2.4** | (445, 294) | **-58.5 dBm** | -47.6 dBm | **-57.9 dBm** | 5.7 m |
| 3 | v2.1 | (423, 125) | -62.3 dBm | -49.5 dBm | -61.8 dBm | 4.5 m |
| 3 | **v2.4** | (448, 175) | **-60.9 dBm** | **-48.6 dBm** | **-60.3 dBm** | 5.0 m |
| 4 | v2.1 | (425, 221) | -60.4 dBm | -47.9 dBm | -59.8 dBm | 4.7 m |
| 4 | **v2.4** | (445, 306) | **-58.5 dBm** | **-47.6 dBm** | **-57.6 dBm** | 5.8 m |
| 5 | v2.1 | (422, 314) | -59.2 dBm | -47.5 dBm | -58.1 dBm | 5.5 m |
| 5 | **v2.4** | (447, 329) | **-58.9 dBm** | -47.7 dBm | **-57.1 dBm** | 6.1 m |

Referință — routerul lăsat unde este: min -65.3 dBm, medie -50.5 dBm, colț birou -64.9 dBm.

### 2.2 Rezumat

| Metrică | v2.1 | v2.4 | Diferență |
|---|---|---|---|
| Cel mai slab punct din casă (medie pe 5 seturi) | -60.8 dBm | **-59.2 dBm** | **+1.6 dB** (maxim +4.1 dB, seed 1) |
| Semnal mediu în casă | -48.2 dBm | **-47.8 dBm** | +0.4 dB |
| Seturi în care v2.4 dă un punct minim mai bun | — | **5 din 5** | — |
| Puterea TX învățată (real: 18 dBm) | 11.9 – 13.3 dBm | **16.0 – 17.7 dBm** | eroare ~5.6 dB → ~0.7 dB |
| Exponentul n învățat (real: 3.0) | fix 3.0 (nu se învăța) | **2.81 – 3.00** | învățat din măsurători |
| Localizarea routerului actual | nu exista | **eroare 0.1 – 0.4 m** | funcționalitate nouă |
| Eroarea medie a modelului pe măsurători | — | **0.4 – 0.9 dB** | — |
| „După” afișat vs. semnal real la poziția recomandată | 4.7 – 5.9 dB prea pesimist | **0.4 – 0.9 dB** | statistici de încredere |
| Eșantioane „Înainte” / „După” | 7500 / 7500 (toată harta, inclusiv în afara casei) | aceeași arie pentru ambele (5472 – 6624) | comparație pe aceeași suprafață |
| Timp de calcul | 85 – 181 ms | 88 – 195 ms | similar, deși v2.4 calculează 5 variante + localizare + calibrare |

### 2.3 Interpretare
- **Seed 1 arată exact bug-ul BUG-2026-001:** v2.1 a recomandat (309, 184), la doar 2.3 m de routerul real, pentru că scorul vechi premia poziția care „explică” măsurătorile, adică locul unde routerul stă deja. Rezultatul: cel mai slab punct era cu 4.1 dB mai slab decât recomandarea v2.4.
- În celelalte 4 seturi v2.1 a ales o poziție apropiată de cea corectă (lângă perete, spre centrul casei). v2.4 e mai bun în toate cazurile, dar diferența e mică (0.3 – 1.9 dB). **Câștigul principal din v2.2+ nu e doar poziția, ci încrederea în cifre:** TX-ul calibrat era greșit cu ~5.6 dB (BUG-2026-002), iar procentele „După” erau cu ~5 dB departe de realitate (BUG-2026-005).
- Recomandările v2.4 stau toate lângă perete (x ≈ 430–450 px), aproape de mijlocul casei pe verticală — poziția care minimizează pierderea prin perete pentru ambele jumătăți ale casei. E rezultatul așteptat fizic.

---

## 3. Verificări v2.2 (Etapa 1 — corectarea algoritmului)

| Verificare | Rezultat |
|---|---|
| Compilare | 0 erori, 0 avertismente |
| Pornire aplicație | OK |
| Test sintetic (15 măsurători, router real la (200,150)) | poziția optimă iese spre centrul casei (339, 294), nu lângă routerul actual (BUG-2026-001) |
| Calibrare TX + n | TX și n învățate din măsurători, valori în limitele fizice (TX 10–33 dBm, n 2–5) |
| „Înainte” și „După” pe aceeași arie | ambele statistici au 6035 eșantioane în testul sintetic (BUG-2026-005) |
| Detecție 6 GHz | banda se calculează din frecvență (`FrequencyMhz`), nu din canal (BUG-2026-009) |

Comparația completă cu v2.1 e în secțiunea 2.

---

## 4. Verificări v2.3 (Etapa 2 — zone, cerințe de semnal, Top-5 explicat)

Scenariu: același plan, plus zona prioritară „Birou” (cerință -60 dBm, preset Gaming, importanță 3) și zona interzisă „Baie”. Măsurătorile din acest test au fost generate fără atenuarea peretelui, deci cifrele nu se compară direct cu secțiunea 2.

| Verificare | Rezultat |
|---|---|
| Compilare | 0 erori, 0 avertismente |
| Pornire aplicație | OK (proces activ, titlu „WiFi Signal Optimizer”) |
| Top-5 poziții distincte | 5 variante, la cel puțin 1.5 m una de alta |
| Scor routerul actual vs. varianta #1 | 73/100 → **85/100** |
| Variantele #1–#5 | 85, 85, 84, 83, 83 / 100, toate cu 100% acoperire utilizabilă |
| Zona interzisă | nicio variantă nu cade în „Baie” |
| Zona prioritară „Birou” | azi (măsurat): -64 dBm în medie, doar **12%** din zonă ≥ -60 dBm; variantele recomandate: -58 / -59 dBm, **96–100%** din zonă ≥ -60 dBm |
| Explicații („De ce această poziție”) | 6–8 motive concrete per variantă (scor pe criterii, zone, cel mai slab punct, pereți, comparație cu #1) |

Bug-uri găsite și rezolvate în această etapă: BUG-2026-014 (DPI), BUG-2026-015 (tooltip-uri).

---

## 5. Verificări v2.4 (Etapa 3 — locuri posibile, rază maximă, alegerea benzii)

Același scenariu ca la v2.3. Calibrare pe 2.4 GHz: TX 17.5 dBm, n 2.61.

| Scenariu | Rezultat | Timp |
|---|---|---|
| Fără restricții (referință) | #1 la (449, 324): **85/100**, la 6.1 m de routerul actual | 174 ms |
| Rază maximă 2 m | 5 variante distincte: 83, 82, 81, 81, 79 / 100, toate la ≤ 2.0 m (0.8 – 2.0 m) | 70 ms |
| 4 locuri posibile, unul în zona interzisă | „Baie (interzis)” exclus; #1 Priză hol **82**, #2 Priză living 79, #3 Dormitor 71 | 13 ms |
| Locuri + rază 3 m | rămâne doar Priză hol (82/100, 2.0 m) | 5 ms |
| Locuri + rază 1 m | niciun loc valid → mesaj clar: „Niciun loc posibil marcat nu respectă restricțiile...” | — |
| Optimizare pe 5 GHz (măsurat pe 2.4) | calibrare transferată: TX 20.5, n 3.07; routerul actual **36/100** → #1 **75/100** | 112 ms |
| Optimizare pe 6 GHz (măsurat pe 2.4) | TX 20.5, n 3.45; routerul actual **27/100** → #1 **68/100** (99% acoperire) | 109 ms |

Observații:
- Cu raza de 2 m, scorul scade doar de la 85 la 83/100. Mutarea routerului cu 2 m aduce aproape tot câștigul unei mutări de 6 m în acest plan.
- Pe 5/6 GHz poziția actuală devine mult mai slabă (atenuare mai mare prin perete și distanță). Asta arată de ce o rețea care merge bine pe 2.4 GHz poate avea nevoie de altă poziție pentru 5/6 GHz.
- Compilare: 0 erori, 0 avertismente. Pornire aplicație: OK.

Probleme de design evitate în această etapă: DESIGN-2026-001 (rază mică → o singură variantă), DESIGN-2026-002 (Înainte/După pe benzi diferite).

---

## 6. Verificări v2.5 (Etapa 4 — mesh cu Simulated Annealing)

### 6.1 Casă mare, unde un singur router nu ajunge
Scenariu nou: **30 × 12 m** (1500 × 600 px), pereți la x = 10 m și x = 20 m (toată înălțimea) și un perete de hol la y = 6 m (pe primii 20 m). Router real în colțul stânga-sus (150, 150), TX 18 dBm, n = 3.0, 5 dB / perete, 30 de măsurători (seed 7). Modelul învățat: router estimat la (162, 154), TX 17.3 dBm, n 2.96.

Coloana „real” e semnalul adevărat din scenariu (cel mai puternic nod în fiecare punct, grilă de 10 px în toată casa).

| Plan | Noduri | Scor | Cel mai slab punct (real) | Medie (real) | ≥ -67 dBm | Backhaul minim | Timp |
|---|---|---|---|---|---|---|---|
| Router actual | (162,154) | 30/100 | -84.1 dBm | -63.9 dBm | 52% | — | — |
| Cel mai bun router unic | (735,299), mutat 11.8 m | 50/100 | -71.7 dBm | -56.9 dBm | 86% | — | — |
| Mesh 2, principal fix | + (975,279) | 58/100 | -64.1 dBm | -50.3 dBm | **100%** | -68 dBm | 118 ms |
| Mesh 2, principal mobil | (461,298) + (1000,288) | 66/100 | -61.9 dBm | -49.5 dBm | 100% | -62 dBm | 103 ms |
| **Mesh 3, principal fix** | + (501,301) + (1016,301) | 67/100 | **-58.9 dBm** | -46.0 dBm | 100% | -62 dBm | 114 ms |
| Mesh 3, principal mobil | (1047,299) + (692,300) + (256,299) | 72/100 | -56.0 dBm | -44.9 dBm | 100% | -65 dBm | 127 ms |
| Mesh 4, principal fix | + (426,504) + (815,300) + (1151,292) | 73/100 | -54.9 dBm | -42.9 dBm | 100% | -65 dBm | 124 ms |
| Mesh 4, principal mobil | (1137,285) + (819,299) + (428,509) + (82,72) | 73/100 | -54.9 dBm | -43.7 dBm | 100% | -65 dBm | 126 ms |

Observații:
- Cu routerul principal lăsat pe loc, **un singur satelit** ridică cel mai slab punct de la -84 la **-64 dBm** (+20 dB) și acoperirea „bună” (≥ -67 dBm) de la 52% la 100%. Pentru comparație, cel mai bun router unic ajunge doar la -72 dBm, și asta mutându-l 11.8 m.
- Fiecare nod în plus aduce mai puțin: +5 dB de la 2 la 3 noduri, +4 dB de la 3 la 4. Cu 4 noduri și principalul mobil, al patrulea nod ajunge într-un colț (82, 72) și nu mai crește scorul față de varianta cu principalul fix. Explicațiile semnalează explicit când un plan mesh câștigă sub 2 dB față de cel mai bun router unic.
- Sateliții ajung în general pe pereți (x ≈ 500 și 1000) și pe holul de la y ≈ 300, adică între camere, unde servesc ambele părți ale unui perete. E rezultatul așteptat fizic.
- Diferența „model” vs. „real” pentru cel mai slab punct: 0.4 – 1.6 dB, la toate planurile mesh.

Explicațiile afișate pentru „Mesh 3, principal fix”:
> Sistem mesh cu 3 noduri: routerul principal rămâne pe loc + 2 noduri satelit.  
> Scor mesh 67/100 — semnal minim 53%, uniformitate 69%, legături între noduri 100%.  
> Față de cel mai bun router unic (varianta #1): cel mai slab punct -60 dBm în loc de -72 dBm (+12 dB).  
> Față de routerul actual: cel mai slab punct -60 dBm în loc de -84 dBm.  
> Nodul 2 se leagă de routerul principal: -62 dBm (bună).  
> Nodul 3 se leagă de nodul 2: -62 dBm (bună).  
> Găsit cu Simulated Annealing: 3000 iterații, 1696 mutări acceptate; plasarea greedy de pornire avea 63/100, rezultatul final 67/100.

### 6.2 Cât de aproape de optim ajunge Simulated Annealing
Optimul de referință e obținut prin **căutare exhaustivă**: o grilă deasă de „locuri posibile” evaluată de modul locuri (toate combinațiile).

| Test | Exhaustiv | Simulated Annealing |
|---|---|---|
| 2 noduri (1 satelit), grilă 10 px = 6517 locuri | 58.4/100 în 217 ms | **58.4/100** în 101 ms — același optim |
| 3 noduri (2 sateliți), grilă 40 px = 442 locuri, 97.461 combinații | 66.8/100 în 576 ms | **67.3/100** în 106 ms — puțin peste grilă (SA nu e limitat la pasul de 40 px) |
| Stabilitate: 3 noduri, 10 seed-uri diferite | — | scor 67.2 – 67.3 (medie 67.3) |
| Contribuția fazei SA (3 noduri, principal fix) | — | pornire greedy 63/100 → după SA 67/100 |

Concluzie: pe aceste scenarii SA găsește optimul (sau ceva mai bun decât grila exhaustivă) de 2–5 ori mai repede, iar rezultatul nu depinde practic de seed. În aplicație seed-ul e fix (42), deci același proiect dă mereu același plan.

### 6.3 Casa mică și locurile posibile
| Scenariu | Rezultat |
|---|---|
| Casa 16 × 12 m (secțiunea 2, seed 1): router actual / cel mai bun router unic | cel mai slab punct real -65.5 / -59.0 dBm |
| Mesh 2 noduri, principal fix | satelit la (450, 310), lângă perete; real **-54.4 dBm** (+4.6 dB față de routerul unic); backhaul -54 dBm (excelent); 29 ms |
| Mesh 3 noduri pe 4 locuri posibile, unul în zona interzisă „Baie” | „Baie” exclus; aleși Priză living + Dormitor; backhaul minim -56 dBm; evaluare exhaustivă < 1 ms |
| Mesh 4 noduri, principal mobil, doar 3 locuri valide | mesaj clar: „Pentru un mesh cu 4 noduri sunt necesare cel puțin 4 locuri posibile valide (în afara zonelor interzise); acum sunt 3...” |

Compilare: 0 erori, 0 avertismente. Pornire aplicație: OK (proces activ, titlu „WiFi Signal Optimizer”).

Probleme de design rezolvate în această etapă: DESIGN-2026-003 (numerotarea nodurilor), DESIGN-2026-004 (scor mesh vs. router unic), DESIGN-2026-005 („100% în loc de 100%”).

### 6.4 Limitări
- Backhaul-ul e simulat cu același model ca semnalul către clienți (aceeași bandă), cu marja de shadowing σ/2. Sistemele reale folosesc adesea o bandă de 5 GHz dedicată pentru backhaul sau cablu Ethernet.
- Nu se modelează pierderea de viteză pe fiecare salt wireless; e acoperită indirect de pragul de -65 dBm pe legătură.

---

## 7. Teste manuale în interfață — de făcut

Algoritmul e verificat prin testele de mai sus; interfața pentru v2.3 – v2.10 trebuie încă verificată manual:

- [ ] Desenare zonă prioritară → apare dialogul (nume, cerință, importanță) → zona apare în listă și pe hartă
- [ ] Zone ignorate / interzise; ștergere zonă din listă; Esc anulează desenarea
- [ ] Optimizare → 5 iconițe semi-transparente pe harta optimizată + routerul actual gri („ACTUAL”)
- [ ] Click pe o iconiță → devine verde, heatmap-ul și statisticile se schimbă, panoul „De ce această poziție” arată motivele
- [ ] Marcare 3–4 locuri posibile (unealta „Loc posibil router”) → optimizarea le compară doar pe ele
- [ ] „Mutare maximă: 3 m” → cercul punctat apare pe hartă, variantele sunt în cerc
- [ ] „Bandă optimizare: 5 GHz” cu rețea măsurată pe 2.4 GHz → mesaj de transfer calibrare în bara de status
- [ ] WiFi 7 MLO activ → alegerea benzii e dezactivată
- [ ] Salvare și redeschidere proiect → zonele și locurile posibile se păstrează
- [ ] Plan cu DPI ≠ 96 (ex. JPG 72 DPI) → heatmap-ul se suprapune pe punctele de măsurare
- [ ] „Noduri mesh: 3” → planul mesh apare primul în listă, selectat; nodurile cyan numerotate și liniile backhaul cu dBm pe hartă
- [ ] Click pe o variantă cu un singur router → planul mesh devine semi-transparent („M”); click pe un nod mesh îl reselectează
- [ ] Debifare „Routerul principal rămâne pe loc” → routerul principal se mută și apare linia „mută ~X m”
- [ ] Mesh cu locuri posibile marcate → toate nodurile sunt pe locuri; prea puține locuri → mesaj clar

Verificări adăugate de v2.6 (secțiunea 9):

- [ ] Tragere obstacol (ex. frigider) în altă poziție → status „Frigider mutat la …”; Ctrl+Z îl readuce; optimizarea nu mai „vede” poziția veche
- [ ] Calibrare cu „4.5” și cu „4,5” → amândouă dau aceeași scară (mesajul „1 metru = X pixeli”)
- [ ] Terminal: `ping -t 8.8.8.8`, apoi Ctrl+C → comanda se oprește, aplicația rămâne deschisă
- [ ] Terminal: tastare „route print” → harta nu se rotește; Ctrl+Z în câmpul de text nu anulează nimic pe hartă
- [ ] Perete cu „Linie dreaptă” → Ctrl+Z îl șterge; ștergere cu radiera → Ctrl+Z îl readuce
- [ ] Schiță cu „Zid Beton” între router și o cameră → semnalul simulat în cameră scade mai mult decât cu un perete negru
- [ ] Auto-Scan pornit, panoul Doctor deschis → raportul rămâne pe ecran
- [ ] Click pe hartă înainte de scanare → niciun punct desenat, mesaj „Scanați mai întâi”

Verificări adăugate de v2.7 (secțiunea 10):

- [ ] Import plan JPG → câteva puncte → Salvează proiect → Deschide proiect → planul apare sub puncte, heatmap-ul se generează
- [ ] Același test, cu pereți desenați peste planul importat → la redeschidere se vede imaginea (nu o foaie albă), iar pereții sunt deasupra
- [ ] Salvare doar cu plan importat (fără puncte) → salvarea merge, mesajul menționează „planul casei”
- [ ] „Noduri mesh: 4” cu doar 3 locuri posibile → apar pozițiile pentru un singur router + mesaj de avertizare despre mesh
- [ ] În vizualizarea Doctor, alegerea altei rețele → raportul noii rețele apare imediat
- [ ] Rețea cu „/” sau „:” în nume → Export PDF Doctor / Export heatmap PNG propun un nume valid
- [ ] Două click-uri pe hartă fără scanare între ele → al doilea punct afișează avertizarea „aceleași valori ca punctul anterior”

Verificări adăugate de v2.8 (secțiunea 11):

- [ ] Tragerea ferestrei de bara de titlu; dublu-click → maximizare; Win+← / Win+→ (snap); redimensionare din margini
- [ ] Maximizare pe un al doilea monitor și la DPI 125% / 150% → nimic tăiat la margini
- [ ] Ctrl+Shift+P → căutare „heatmap” → Enter rulează comanda; Esc închide paleta
- [ ] Ctrl+` → terminalul primește focus, `ipconfig` rulează; Ctrl+J ascunde panoul
- [ ] Tragere de splitter-ul barei laterale sub ~120 px → bara se ascunde; click pe iconiță → revine la lățimea anterioară
- [ ] „Zone moarte” (bară, meniu Vizualizare, paletă) → overlay-ul pornește și se oprește la fiecare click
- [ ] Alegerea uneltei „Perete” cu tab-ul Doctor deschis → aplicația trece pe tab-ul Hartă
- [ ] Dialogurile Calibrare și Zonă → culori noi, text lizibil

Verificări adăugate de v2.9 (secțiunea 12):

- [ ] Deschidere `Masurare_Completa.json` → rețeaua DIGI-JCn4 (5 GHz) → Optimizează → bara de stare conține „corecție locală din 18 măsurători (abatere maximă -11 / +11 dB)”
- [ ] Click pe „Poziția actuală” → mesajul „doar cu N puncte mai mult — diferență în marja de eroare a modelului”
- [ ] Click pe varianta #1 → motivul „zona din stânga-sus are semnal cu 11 dB mai slab decât prezice modelul”
- [ ] „Bandă optimizare: 2.4 GHz” cu măsurători pe 5 GHz → bara de stare **nu** mai menționează corecția (doar „calibrare transferată”)
- [ ] WiFi 7 MLO activ → fără corecție; heatmap-ul optimizat nu are „pete” în jurul punctelor măsurate

Verificări adăugate de v2.10 (secțiunea 13):

- [ ] Unealta „Router” → click pe hartă → apare dialogul „ROUTERUL TĂU”; DIGI-JCn4 apare o singură dată, cu „2.4G + 5G”; Anulare → routerul nu se plasează
- [ ] Hover pe iconița routerului → tooltip cu rețeaua, benzile și standardul; click dreapta → dialogul se redeschide (fără punct de măsurare nou)
- [ ] Proiect nou: pereți + router legat, 0 puncte → Poziție Optimă Router → heatmap simulat, „PREDICȚIE … ±8 dB” în panou și în bara de stare
- [ ] `Masurare_Completa.json` → DIGI-JCn4 pe 2.4 GHz → Optimizează → MessageBox „Măsurători nesigure” (7 puncte la rând cu -56 dBm); „ACTUAL” apare lângă routerul de 5 GHz, nu în afara casei
- [ ] Același caz cu WiFi 7 MLO activ → același rezultat, fără poziție în afara casei
- [ ] DIGI-JCn4 pe 5 GHz → aria heatmap-ului și a statisticilor se oprește la pereții exteriori
- [ ] Salvare și redeschidere proiect → legătura routerului (rețea, standard) se păstrează; un proiect vechi cu router se deschide fără erori
- [ ] Router legat de altă rețea decât cea optimizată → nu e folosit ca „ACTUAL”

---

## 8. Versiuni mai vechi (v1.0 – v2.1)

Pentru aceste versiuni nu au fost păstrate rezultate numerice de test. Ce există:
- **v2.1** — rezultatele de mai sus (secțiunea 2), obținute acum rulând codul din commit `4f2a7bd` pe scenariul sintetic. Bug-urile din sesiune: BUG-2025-001…003.
- **v2.0** — bug-uri de compilare / avertismente rezolvate: BUG-2024-001…004.
- **v1.0 (teză)** — bug-uri istorice: BUG-HIST-001…010 (heatmap infinit, router mereu în centru, K-Means cu < 3 canale etc.).

Detalii în [BUGLOG.md](BUGLOG.md).

---

## 9. Verificări v2.6 (verificare completă a aplicației)

Toate cele 4 etape s-au încheiat, așa că a fost verificat tot codul (servicii, ViewModel, MainWindow, terminal, Doctor, export PDF, încărcare/salvare). Bugurile găsite și reparate sunt în [BUGLOG.md](BUGLOG.md) (BUG-2026-016 … 032).

### 9.1 Confirmarea bugurilor înainte de fix

Un program separat a reprodus comportamentul vechi înainte de orice modificare:

| Ce s-a testat | Rezultat înainte de fix |
|---|---|
| `double.TryParse` pe setări ro-RO | „5.0” → **50**, „4.5” → **45**, „4,5” → 4,5 |
| Rază orizontală prin vârful (300, 200) al unui perete vertical | **0** pereți numărați |
| Anularea unei citiri `ReadLineAsync(ct)` în timpul unui `ping` | `OperationCanceledException` (neprinsă în terminal → aplicația se închidea) |
| `StrokeCollection.Add` pentru un stroke deja prezent | `ArgumentException` |
| `JsonSerializer.Deserialize<ProjectData>` pe un fișier în format vechi (array) | `JsonException` (ramura de compatibilitate nu era atinsă) |

### 9.2 Testele după fix (pe codul real al aplicației)

23 de verificări automate, toate trecute:

| Zona | Verificare | Rezultat |
|---|---|---|
| Model | Rază prin vârful unui perete desenat liber | 1 perete, 5 dB (înainte 0) |
| Model | Rază între două vârfuri | 1 perete |
| Model | Perete „Zid Beton” desenat pe schiță | 12.0 dB la 2.4 GHz, 19.2 dB la 5 GHz (înainte 5 / 8 dB) |
| Model | Perete standard (negru) | 5.0 dB, neschimbat |
| Calibrare | „5.0”, „4.5”, „4,5”, „ 12 ” pe ro-RO | 5 / 4.5 / 4.5 / 12 m |
| Calibrare | „abc”, „-3”, „0”, „”, „1.000.5” | respinse |
| Proiect | Fișier în format vechi (array de puncte) | se încarcă, marcat „format vechi” |
| Proiect | Fișier în format nou | se încarcă (`PixelsPerMeter` păstrat) |
| Proiect | Fișier vechi gol `[]` | nimic de încărcat |
| Doctor | Canalul 6, toate canalele libere | rămâne 6 (înainte: „schimbă pe 1, ~0%”) |
| Doctor | Doar rețeaua proprie | 0 vecini, congestie 0 (înainte 1 / 10) |
| Doctor | Vecin puternic pe canalul 6 | recomandă alt canal (1), câștig 90% |
| Doctor | Rețea 5 GHz pe canalul 120 cu vecin | canal analizat, câștig 90% (înainte neanalizat, 0%) |
| Terminal | `ping 127.0.0.1 & echo injected` | respinsă cu mesaj de eroare |
| Terminal | `dns set notanip` | „Invalid IP address” |
| Terminal | `ping -n 1 127.0.0.1` | funcționează normal |

### 9.3 Regresie: rezultatele anterioare nu s-au schimbat

| Test | Înainte de v2.6 | După v2.6 |
|---|---|---|
| v2.4, cel mai slab punct real (media celor 5 seturi) | -59.2 dBm | -59.2 dBm (seturi: -59.0 / -58.5 / -60.9 / -58.5 / -58.9) |
| Mesh v2.5, casa mare și casa mică | rezultatele din secțiunea 6 | identice linie cu linie (fără timpi) |

Era de așteptat: pereții din scenariile sintetice sunt linii drepte negre (factor de material 1, fără vârfuri intermediare), deci reparațiile modelului (BUG-2026-022, 023) schimbă rezultatele doar pentru pereți desenați liber sau cu alt material.

### 9.4 Compilare și pornire
- `dotnet build`: 0 avertismente, 0 erori
- Aplicația pornește („WiFi Signal Optimizer”, proces activ după 8 s), fără fișier `errors.log` creat
- Interfața pentru reparațiile v2.6 trebuie verificată manual — lista din secțiunea 7

---

## 10. Verificări v2.7 (a doua verificare)

A doua trecere prin cod, după v2.6. Bugurile găsite și reparate sunt în [BUGLOG.md](BUGLOG.md) (BUG-2026-033 … 038, NOTE-2026-001).

### 10.1 Testele noi (pe codul real al aplicației)

11 verificări automate, toate trecute:

| Zona | Verificare | Rezultat |
|---|---|---|
| Export | SSID „Net/Home:5G?” | `Net_Home_5G_` |
| Export | SSID gol / `null` / „  ...” (rețea ascunsă) | `retea` (numele de rezervă) |
| Export | SSID `Casa "Popescu" <5G>` | `Casa _Popescu_ _5G_` |
| Export | SSID obișnuit „Normal_SSID” | neschimbat |
| Export | SSID de 63 de caractere cu „\|” | tăiat la 40 de caractere, fără „\|” |
| Optimizare | Măsurători pe un hol (8 puncte, y = 300…320, x = 100…800) | **17** candidați de-a lungul holului, x 130…770, y = 310 (înainte: **1** candidat) |
| Optimizare | Măsurători pe toată casa | 153 candidați (17 × 9), la fel ca înainte |
| Optimizare | Un singur punct de măsurare | 1 candidat în centru, la fel ca înainte |
| Proiect | Plan de 300 × 200 px la 72 DPI → PNG → Base64 → încărcare | 300 px la 72 DPI = 400 DIP, aceeași mărime ca originalul (punctele rămân la locul lor) |

Calea de eroare mesh (BUG-2026-034) e acoperită de testul mesh existent: „mesh 4 noduri, principal mobil, 3 locuri valide” aruncă `InvalidOperationException` („Pentru un mesh cu 4 noduri sunt necesare cel puțin 4 locuri posibile valide … acum sunt 3”). Din v2.7, handler-ul „Optimizează” prinde exact această excepție separat, deci pozițiile pentru un singur router, calculate înainte, rămân afișate.

### 10.2 Regresie

| Test | v2.6 | v2.7 |
|---|---|---|
| Cele 23 de verificări din §9.2 | 23 / 23 | 23 / 23 |
| v2.4, cel mai slab punct real (5 seturi) | -59.0 / -58.5 / -60.9 / -58.5 / -58.9 dBm | identice |
| Mesh v2.5 (casa mare + casa mică, SA vs exhaustiv) | rezultatele din secțiunea 6 | identice numeric, linie cu linie |

Timpii de rulare (ms) au fost de 2–4× mai mari la această rulare, inclusiv în căutarea exhaustivă, care nu folosește codul modificat. Cauza a fost încărcarea mașinii: alte aplicații grele rulau în paralel. Grila de candidați e generată o singură dată per optimizare, deci schimbarea nu poate explica diferența.

### 10.3 Compilare și pornire
- `dotnet build`: 0 avertismente, 0 erori
- Aplicația pornește („WiFi Signal Optimizer”, proces activ după 8 s), fără fișier `errors.log` creat
- Interfața pentru reparațiile v2.7 trebuie verificată manual — lista din secțiunea 7

---

## 11. Verificări v2.8 (interfață în stil Visual Studio Code)

v2.8 schimbă doar interfața (XAML, code-behind, `MainViewModel` pentru vizualizări și jurnal). Algoritmii nu s-au modificat.

### 11.1 Confirmarea BUG-2026-039 (butonul „Zone moarte”)
Program de test separat: un `ToggleButton` WPF real legat de o proprietate, cu două click-uri simulate prin `ToggleButton.OnClick` (ce face un click de mouse: întâi `OnToggle`, apoi evenimentul `Click`).

| Varianta | După click 1 | După click 2 | Corect? |
|---|---|---|---|
| Binding TwoWay (implicit) + handler care inversează (codul vechi) | `false` | `false`* | ❌ overlay-ul nu pornește niciodată |
| Binding OneWay + handler care inversează (fix-ul aplicat) | `true` | `false` | ✅ |
| Binding TwoWay fără handler | `true` | `false` | ✅ |

\* binding-ul scrie valoarea, apoi handler-ul o inversează înapoi.

În aplicație, după fix: butonul devine roșu, iar camerele cu semnal slab din planul de test se colorează.

### 11.2 Regresie
- Testele v2.6 (23/23) și v2.7 (11/11): toate trecute
- `dotnet build`: 0 avertismente, 0 erori

### 11.3 Tur automat al interfeței (capturi de ecran)
Un script PowerShell pornește aplicația, trimite taste și face capturi de ecran. Fiecare captură a fost verificată vizual:

| Pas | Rezultat |
|---|---|
| Pornire | bara de titlu, activity bar, bara laterală „Rețele Wi-Fi”, tab-ul Hartă, status bar albastră |
| Ctrl+` | panoul de jos se deschide pe TERMINAL, cu focus în câmpul de comandă |
| Ctrl+Shift+P, „salv” | paleta filtrează la „Fișier: Salvează proiect  Ctrl+S” |
| Plan și unelte / Optimizare AI / Proiect | fiecare vizualizare a barei laterale apare corect |
| Meniul Fișier | submeniul se deschide cu scurtăturile aliniate la dreapta |
| Maximizare | fereastra ocupă 1936×1048 (ecran 1920×1080), conținutul nu iese în afara ecranului |
| Ctrl+B | bara laterală se ascunde, harta se lărgește |
| Mod Basic | apare banner-ul ghidului deasupra hărții |
| Proiect de test (plan 800×600, 16 puncte, rețea „Acasa_5G”) | heatmap generat; optimizare → Varianta #1 55/100, scor rețea 89 (A), Top-5 în panoul AI; Doctor → raport complet |
| Tab-ul JURNAL | 10 mesaje cu oră, în ordinea operațiilor de mai sus |

După tur a fost șters fișierul `%LocalAppData%\WifiSignalOptimizer\lastproject.txt` creat de test (folderul nu exista înainte).

### 11.4 Ce nu s-a verificat automat
Lucrurile care țin de sistem (snap, DPI, monitoare multiple) trebuie verificate manual — lista din secțiunea 7.

---

## 12. Verificări v2.9 (corecția locală din măsurători)

Pornite de la întrebarea utilizatorului: AI-ul alege mereu „varianta din mijloc”; se ia după toate punctele? Toate rulările de mai jos folosesc codul real al aplicației (`RouterOptimizationService`), cu același flux ca `MainWindow`: localizare → calibrare → (corecție) → `Optimize`.

### 12.1 Datele reale din apartament (fișierul `Masurare_Completa.json`)
18 puncte, rețeaua DIGI-JCn4 pe 5 GHz (doar BSSID-ul de pe canalul 36; cel de 2,4 GHz nu se amestecă), scară 20 px/m. Router actual estimat la (306, 230); calibrare TX 22,6 dBm, n = 2,98, eroare medie ±4,2 dB. Rezultatul v2.8 coincide cu captura din aplicație (actual 42, varianta #1 50 la 2,3 m).

Abaterea modelului (măsurat − simulat) în cele 18 puncte: 14 puncte în ±5 dB; abaterile mari sunt **(169, 230): −11,3 dB** (colțul stânga-sus, mai slab decât modelul) și **(250, 330): +11,4 dB**, plus (171, 271): −8,0 dB.

**De unde venea avantajul variantei din centru (v2.8, +8,8 puncte):** semnal minim +2,0, uniformitate +3,5 și „poziție centrală” +3,3, adică aproape 40% din avantaj.

**Analiză preliminară** (căutare simplă după cel mai slab punct, cu abaterea punctului celui mai apropiat):

| Cât din abatere se păstrează | Cea mai bună poziție | Ea dă | Poziția actuală dă |
|---|---|---|---|
| 0% (v2.8) | (319, 275), centrul | −69,3 dBm | −71,4 dBm |
| 50% | (309, 230) | −68,9 dBm | −68,7 dBm |
| 100% | (329, 235) | −67,2 dBm | −69,0 dBm |

**În aplicație, înainte și după:**

| | v2.8 | v2.9 |
|---|---|---|
| Varianta #1 | (319, 275), la 2,3 m | (319, 260), la 1,6 m |
| Scor actual → #1 | 42 → 50 (+8) | 26 → 29 (+3) |
| Cel mai slab punct (panou): actual / #1 | −82 / −80 dBm | −82 / −81 dBm |
| Mesaj la poziția actuală | „Varianta #1 obține cu 8 puncte mai mult.” | „…doar cu 3 puncte mai mult — diferență în marja de eroare a modelului: poziția actuală e practic la fel de bună.” |
| Motiv nou la #1 | — | „Măsurătorile arată că zona din stânga-sus are semnal cu 11 dB mai slab decât prezice modelul…” |

Scorurile v2.9 sunt mai mici în valoare absolută pentru că grila de evaluare include acum colțurile casei (BUG-2026-040). Contează diferența dintre variante, nu valoarea.

### 12.2 Casa sintetică, cu adevărul cunoscut
Casa de 16 × 12 m din secțiunea 1.1 (router real (200, 150), perete la x = 450). Câte 10 rulări: seturile 1–5, cu 15 și 25 de puncte. Calitatea se judecă pe adevăr (cel mai slab punct real din casă).
- **A**: scenariul din secțiunea 1.1, unde modelul și realitatea coincid (zgomot ±1 dB).
- **B**: aceeași casă plus o **cameră ascunsă** (x > 600, y > 400) cu pereți de 10 dB **nedesenați în schiță**, ca o ușă închisă sau un dulap.

| Scenariu | v2.8 (cod vechi) | doar grila nouă | v2.9 complet |
|---|---|---|---|
| A — cel mai slab punct real, medie | −59,2 dBm | −58,4 dBm | −58,5 dBm |
| B — cel mai slab punct real, medie | −69,1 dBm | −68,3 dBm | **−67,6 dBm** |
| B — puncte ≥ −67 dBm, medie | 98% | 99% | 100% |

Pe B, v2.9 e mai bun sau egal în toate cele 10 rulări (cel mai mult +1,6 dB față de grila nouă fără corecție, setul 2 cu 25 de puncte). În rulările unde nu e niciun punct măsurat în camera ascunsă (setul 1 și setul 3, cu 15 puncte), cea mai mare abatere e de circa −1 dB. Corecția nu are ce vedea, iar rezultatul rămâne cel fără corecție. **Limitare: corecția ajută doar dacă există măsurători în zona problematică.**

Pe A, abaterile sunt de 1–2 dB (zgomotul), iar pozițiile se schimbă cu cel mult 15 px, la ±0,2 dB în adevăr.

### 12.3 Regresie
- Testele v2.6 (23/23) și v2.7 (11/11): toate trecute.
- **v2.4, casa mică** (secțiunea 2, fără corecție, se schimbă doar grila de evaluare): cel mai slab punct real pe cele 5 seturi −58,4 / −58,5 / −58,4 / −58,4 / −58,6 dBm, adică −58,5 în medie, față de −59,2 în v2.7. Setul 3: de la −60,9 la −58,4. Recomandările sunt mai stabile: toate în jur de (447, 300).
- **Mesh** (secțiunea 6, casa mare; cel mai slab punct real v2.7 → v2.9):

| Plan | v2.7 | v2.9 |
|---|---|---|
| Router unic | −71,7 dBm | −71,6 dBm |
| Mesh 2, principal fix | −64,1 dBm | **−62,4 dBm** |
| Mesh 2, principal mobil | −61,9 dBm | −61,8 dBm |
| Mesh 3, principal fix | −58,9 dBm | −58,9 dBm |
| Mesh 3, principal mobil | −56,0 dBm | −56,1 dBm |
| Mesh 4, principal fix | −54,9 dBm | −54,4 dBm |
| Mesh 4, principal mobil | −54,9 dBm | −54,0 dBm |

- Simulated Annealing față de căutarea exhaustivă: 2 noduri 56,8 = 56,8; 3 noduri SA 64,7 ≥ exhaustiv 64,4. Stabilitate pe 10 seed-uri: 64,5–64,7. Scorurile mesh sunt mai mici în valoare absolută din același motiv ca la 12.1.

### 12.4 Compilare și pornire
- `dotnet build`: 0 avertismente, 0 erori.
- Aplicația pornește (dialogul „Restaurare Sesiune” al proiectului utilizatorului) și nu creează `errors.log`.

### 12.5 Pereții din schiță, pe datele reale
Schița din `Masurare_Completa.json` are 18 linii drepte, toate „perete standard” (negru, factor 1,0 → 8 dB / perete la 5 GHz). Grosimea liniei (6 px) nu contează în model. Golurile dintre linii sunt tratate ca uși deschise. Pereții traversați pe linia dreaptă router (306, 230) → punct:

| Punct | Măsurat | Pereți | Pierdere pereți | Abatere model |
|---|---|---|---|---|
| (292, 250), (332, 242), (243, 249), (410, 244), (450, 230) | −29 … −51 dBm | 0 | 0 dB | ±5 dB |
| (309, 329) | −53 dBm | 0 (prin golul 300–320 din peretele y = 260) | 0 dB | −4,5 dB |
| (250, 330) | −47 dBm | 1 | 8 dB | **+11,4 dB** |
| (169, 230) | −64 dBm | 0 (pe deasupra peretelui scurt x = 200, y 240–260) | 0 dB | **−11,3 dB** |
| (229, 330), (170, 331), (201, 298) | −63 … −66 dBm | 2 | 16 dB | +2,5 … +5,4 dB |

- (169, 230): modelul vede linie directă, dar semnalul real e cu 11 dB mai slab. Probabil ceva blochează golul de deasupra peretelui scurt: peretele continuă până sus, o ușă închisă sau un dulap.
- (250, 330): semnalul real e cu 11 dB mai bun decât cu un perete întreg. Peretele traversat e probabil mai ușor (ușă, gips-carton) sau ușa era deschisă.
- Aria de evaluare (punctele + 1 m) = x 149–470, y 210–352, iar pereții exteriori sunt la x 160–460, y 220–340. O fâșie de 0,5 m din afara apartamentului intră în statistici și (din v2.9) în scor. Rezolvat în v2.10 (BUG-2026-042), vezi §13.2.

---

## 13. Verificări v2.10 (router pe hartă, predicție, căutare limitată la casă)

Pornite de la testul utilizatorului: DIGI-JCn4 la 2,4 GHz, WiFi 7 MLO → routerul actual la 23 m, în afara apartamentului. Program de test separat pe codul real al aplicației și pe `Masurare_Completa.json` (18 puncte la 5 GHz, 16 la 2,4 GHz, 20 px/m): **toate verificările trecute**.

### 13.1 BUG-2026-041 — localizarea pe 2,4 GHz
**Calitatea măsurătorilor:**

| Bandă | Puncte | Abatere standard | Cele mai multe valori identice la rând | Verdict |
|---|---|---|---|---|
| 2,4 GHz (BSSID …C8:8D) | 16 | 1,7 dB | 7 × −56 dBm | **nesigure** (înghețate + plate) |
| 5 GHz (BSSID …C8:8F) | 18 | 10,8 dB | 1 | sigure |

- BSSID-urile …C8:8D și …C8:8F = același router; DIGI-JCn4 și DIGI-G4cb = routere diferite; bitul „administrat local” e ignorat corect.

**Unde e găsit routerul (locul real: (306, 230), confirmat de 5 GHz):**

| Variantă | Router actual | Observație |
|---|---|---|
| v2.9, doar date 2,4 GHz (cu sau fără MLO) | (274, 742) | 23 m, în afara casei; TX 32,2 dBm |
| v2.10, doar limitarea la casă | (220, 220) | în casă, dar tot greșit: datele nu au informație |
| v2.10, flux complet (banda soră 5 GHz) | **(306, 230)** | calibrare transferată pe 2,4 GHz: TX 19,6 dBm, n 2,53 |

Fluxul complet pe 2,4 GHz: poziția actuală 56/100 (cel mai slab punct −60 dBm), varianta #1 59/100 la 2,2 m. Simularea pe 2,4 GHz acoperă toată casa (niciun punct la −100).

### 13.2 BUG-2026-042 — aria de interes
- Fără pereți: x 149–470, y 210–352 (punctele + 1 m). Cu pereți: **x 160–480, y 220–340**, conturul apartamentului (peretele de jos se întinde până la x = 480).
- Un singur perete interior nu e considerat contur de casă (scenariul sintetic din §1.1 nu se schimbă).
- DIGI-JCn4, 5 GHz, flux complet:

| Rang | Poziție | Scor | Cel mai slab | Acoperire | Distanță |
|---|---|---|---|---|---|
| actual | (306, 230) | 35 | −75 dBm | 100% | — |
| #1 | (309, 225) | 36 | −75 dBm | 100% | 0,3 m |
| #2 | (319, 300) | 25 | −84 dBm | 99% | 3,5 m |
| #3 | (399, 260) | 19 | −88 dBm | 99% | 4,9 m |
| #4 | (239, 260) | 14 | −93 dBm | 86% | 3,7 m |

Mesajul: „Varianta #1 obține doar cu 1 punct mai mult — diferență în marja de eroare a modelului: poziția actuală e practic la fel de bună.” În v2.9 varianta #1 era la 1,6 m (§12.1): diferența venea din fâșia din afara apartamentului.

### 13.3 Predicție fără măsurători
Router marcat la (306, 230), pereții din schiță, 0 puncte:
- Modelul implicit 5 GHz (TX 23 dBm, n 3,3), comparat cu cele 18 puncte reale: **eroare medie 4,5 dB**, bias −1,8 dB.
- `Optimize` cu 0 puncte: 4 poziții; actual 37/100, acoperire 100%, cel mai slab −77 dBm, 656 de puncte de evaluare; #1 (325, 260) 41/100 la 1,8 m. Motivul afișat: „Routerul tău, marcat pe hartă — PREDICȚIE cu parametrii impliciți ai benzii, fără măsurători (precizie tipică ±8 dB). 3–5 puncte de măsurare calibrează modelul.” Heatmap-ul de predicție se generează.

**Câte puncte sunt necesare pentru calibrare** (router cunoscut; eroarea pe punctele nefolosite):

| Puncte folosite | TX | n | Eroare medie | Bias |
|---|---|---|---|---|
| 0 (implicit) | 23,0 | 3,30 | 4,5 dB | −1,8 dB |
| 1 | 24,2 | 3,30 (implicit) | 4,5 dB | −0,7 dB |
| 2 | 20,8 | 3,30 (implicit) | 5,6 dB | −4,5 dB |
| 3 | 23,4 | 3,17 | 4,2 dB | −0,6 dB |
| 5 | 23,5 | 3,05 | 4,5 dB | +0,5 dB |
| toate 18 (aceleași puncte, referință) | — | — | 4,2 dB | — |

Concluzie: pe acest apartament, modelul implicit 5 GHz e deja aproape de cel calibrat. Restul erorii (~4 dB) vine din pereții și obstacolele reale, nu din TX / n. 2 puncte pot strica rezultatul, de aceea recomandarea e 3–5 puncte.

**Gruparea rețelelor în dialog** (scanarea din fișier):

| Card | Benzi | Standard propus | BSSID-uri |
|---|---|---|---|
| DIGI-JCn4 | 2.4G + 5G | WiFi 6 | …C8:8F, …C8:8D |
| DIGI-G4cb | 2.4G + 5G | WiFi 6 | …30:E1, …30:E9 |
| Tehnics | 5G | WiFi 5 | 1 |
| Orange-3102, ACASA, Orange-DaMG | 2.4G | WiFi 6 | 1 fiecare |

- 6 GHz → WiFi 6E propus. Legătura supraviețuiește salvării JSON; un proiect vechi (router fără legătură) se deschide.
- **Limitare**: standardul e doar propus după benzi (biblioteca nu dă tipul PHY). Pentru o rețea doar 2,4 GHz, „WiFi 6” poate fi greșit (poate fi WiFi 4); utilizatorul îl confirmă în dialog.

### 13.4 Regresie
- Testele v2.6 (23/23) și v2.7 (11/11): trecute.
- Casa sintetică (§12.2): A −58,4 / −58,5 dBm, B −68,3 / −67,6 dBm, identic cu v2.9.
- v2.4, casa mică (§2): −58,4 / −58,5 / −58,4 / −58,4 / −58,6 dBm, identic.
- Mesh, casa mică: identic.
- **Mesh, casa mare** (cel mai slab punct real, v2.9 → v2.10):

| Plan | v2.9 | v2.10 |
|---|---|---|
| Router unic | −71,6 dBm (740, 299) | −72,1 dBm (710, 299) |
| Mesh 2, principal fix | −62,4 dBm | −62,8 dBm |
| Mesh 2, principal mobil | −61,8 dBm | −61,8 dBm |
| Mesh 3, principal fix | −58,9 dBm | −58,9 dBm |
| Mesh 3, principal mobil | −56,1 dBm | −56,7 dBm |
| Mesh 4, principal fix | −54,4 dBm | −55,2 dBm |
| Mesh 4, principal mobil | −54,0 dBm | −55,8 dBm |

  Motivul (NOTE-2026-003): casa mare are doar pereți interiori (x 20–1000). Aria devine casa ∪ punctele (~x 20–1440) în loc de punctele + 1 m (~x 0–1490), dar adevărul se evaluează până la x = 1460. Nodurile se mută spre vest (de ex. mesh 4 fix: ultimul nod la x 1109 în loc de 1284), iar fâșia de est contează mai puțin. Pe o schiță cu pereții exteriori desenați, aria e chiar casa.
- Simulated Annealing față de căutarea exhaustivă: 2 noduri, exhaustiv 57,0 / SA 57,1; 3 noduri, exhaustiv 64,6 / SA 64,9. Stabilitate pe 10 seed-uri: 64,8–65,1.

### 13.5 Compilare și pornire
- `dotnet build`: 0 avertismente, 0 erori.
- Aplicația pornește (8 s) și nu creează `errors.log`.
