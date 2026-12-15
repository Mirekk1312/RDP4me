# RDP4me – vzdialená správa PC

Jeden malý `RDP4me.exe` (~60 kB) pre Windows 10/11 bez inštalácie (využíva .NET Framework 4.8, ktorý je súčasťou Windows).
Inšpirované AnyDesk / RustDesk: klient nadiktuje svoje **trvalé 7-miestne ID**, technik ho zadá, klient **musí pripojenie potvrdiť**
a technik potom získa **plnú kontrolu** (obrazovka, myš, klávesnica vrátane Win/Alt+Tab, schránka).

## Stiahnutie

Hotové `RDP4me.exe` (pripojené na verejný relay server `rdp.angeltax.sk`) je v [Releases](https://github.com/Mirekk1312/RDP4me/releases)
alebo na stránke https://rdp.angeltax.sk. Vydania sa zostavujú automaticky cez GitHub Actions
([`.github/workflows/build.yml`](.github/workflows/build.yml)) a podpisujú sa podľa [zásad podpisovania](CODE_SIGNING_POLICY.md).

## Ako to funguje

```
 Klient (RDP4me.exe) ──┐                   ┌── Technik (RDP4me.exe)
                        └──► relay server ◄─┘
                         (RDP4me.exe --server)
```

* Oba počítače sa pripájajú **von** na relay server, takže netreba otvárať porty u klienta ani technika.
* Spojenie technik ↔ klient je **šifrované end-to-end** (ECDH P-256 + AES-256 + HMAC-SHA256). Server prenášaný obsah nevidí.
* Obe strany vidia rovnaký **6-miestny kód overenia**. Ak sa zhoduje, nikto spojenie neodpočúva.
* **ID** sa odvodzuje z `MachineGuid` Windowsu, preto sa nemení ani po reštarte či aktualizácii aplikácie (zmení sa iba po preinštalovaní Windows).

## 1. Relay server

Na počítači s verejnou IP adresou (VPS, alebo PC v kancelárii s presmerovaným portom na routeri):

```
RDP4me.exe --server            (predvolený port 21950)
RDP4me.exe --server 443        (iný port)
```

Vo firewalle povoľte prichádzajúce TCP spojenia na zvolený port. Na trvalý beh odporúčame Plánovač úloh (spúšťať pri štarte systému).

## 2. Zostavenie exe s adresou servera

```
.\build.ps1 -Server mojserver.sk:21950
```

Výsledok: `dist\RDP4me.exe`. Ten pošlite klientom, adresa servera je v ňom zabudovaná.
Adresu servera možno prepísať aj bez nového zostavenia: vedľa exe vytvorte `RDP4me.ini` s riadkom `server=adresa:port`.

## 3. Použitie

**Klient:** spustí `RDP4me.exe` a nadiktuje číslo zo sekcie *Toto pracovisko*. Keď sa technik pripája, zobrazí sa mu žiadosť
s kódom overenia a tlačidlami *Povoliť / Odmietnuť* (po 60 s sa žiadosť automaticky odmietne). Počas relácie je navrchu obrazovky
červená lišta s tlačidlom **Ukončiť**.

**Technik:** spustí `RDP4me.exe`, zadá ID klienta, klikne na *Pripojiť* a overí si s klientom kód. Každé úspešné pripojenie sa zapíše do zoznamu **Posledné pripojenia** (uložený v `%APPDATA%\RDP4me\history.txt`). Pripojeniu možno dať názov (*Premenovať…* alebo F2), na opätovné pripojenie stačí dvojklik. Klávesom Del sa položka odstráni. V okne relácie sú tlačidlá
*Celá obrazovka* a *Odpojiť*. Kým je okno relácie aktívne, všetky klávesy (aj Win a Alt+Tab) idú na vzdialené PC.

## Obmedzenia

* Ak klient nespustí aplikáciu **ako správca** (odkaz v pätičke okna), technik nemôže ovládať okná spustené s právami správcu
  (inštalátory, Správca úloh a pod.).
* Výzvy UAC a zamknutú obrazovku nie je vidieť (bežia na zabezpečenej ploche Windows). Ctrl+Alt+Del sa nedá poslať.
* Prenos súborov zatiaľ nie je. Súbory a text sa dajú prenášať cez schránku (iba text).
* Na jednom PC smie bežať iba jedna inštancia.

## Štruktúra

| súbor | účel |
|---|---|
| `src/RelayServer.cs` | sprostredkovateľský server (`--server`) |
| `src/SecureChannel.cs` | šifrovaný kanál, kód overenia |
| `src/HostSession.cs`, `ScreenCapturer.cs`, `Injector.cs` | strana klienta: súhlas, snímanie obrazovky (iba zmenené dlaždice ako JPEG), vkladanie vstupu |
| `src/ViewerForm.cs` | okno technika |
| `src/MainForm.cs`, `ConsentForm.cs` | hlavné okno, dialóg súhlasu, lišta relácie |
| `src/Config.cs` | ID počítača, adresa servera |
| `src/History.cs` | história pripojení technika |
| `relay/` | linuxová zostava relay servera pre Docker |
| `deploy/` | `docker-compose.yml` pre relay a stránku na stiahnutie, obsah stránky |
| `.github/workflows/build.yml`, `.signpath/` | automatické zostavenie a podpisovanie |

## Licencia

[MIT](LICENSE). Podpisovanie kódu zdarma zabezpečuje [SignPath.io](https://about.signpath.io/), certifikát vydáva [SignPath Foundation](https://signpath.org/).
