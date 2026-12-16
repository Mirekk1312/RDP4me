# RDP4me – vzdialená správa PC

[English](README.md) | **Slovensky**

Jeden malý `RDP4me.exe` (~60 kB) pre Windows 10/11 bez inštalácie (využíva .NET Framework 4.8, ktorý je súčasťou Windows).
Inšpirované AnyDesk / RustDesk: klient nadiktuje svoje **trvalé 7-miestne ID**, technik ho zadá, klient **musí pripojenie potvrdiť**
a technik potom získa **plnú kontrolu** (obrazovka, myš, klávesnica vrátane Win/Alt+Tab, schránka).

## Stiahnutie a vlastný server

Hotové `RDP4me.exe` v [Releases](https://github.com/Mirekk1312/RDP4me/releases) je napojené na relay server autora a slúži
**iba jeho zákazníkom**. Ako klient ho môže spustiť ktokoľvek, reláciu však smú začať len technici povolení na tom serveri.

**Na vlastné použitie si spustite vlastný relay server** (nižšie) a zostavte si exe s jeho adresou.
Vydania sa zostavujú automaticky cez GitHub Actions ([`.github/workflows/build.yml`](.github/workflows/build.yml))
a podpisujú sa podľa [zásad podpisovania](CODE_SIGNING_POLICY.md).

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
RDP4me.exe --server 21950 C:\rdp4me\technici.txt   (vlastná cesta k zoznamu technikov)
```

Vo firewalle povoľte prichádzajúce TCP spojenia na zvolený port. Na trvalý beh odporúčame Plánovač úloh (spúšťať pri štarte systému).

### Kto smie ovládať iné PC (zoznam technikov)

Bez súboru technikov je server otvorený: reláciu môže začať ktokoľvek, kto pozná ID klienta (klient ju aj tak musí potvrdiť).
Ak chcete server obmedziť na svojich technikov, vytvorte vedľa exe súbor `technici.txt`
(v Dockeri `deploy/config/technici.txt`, pripojený ako `/config/technici.txt`):

```
# ID kľúč poznámka
1234567 0123456789abcdef0123456789abcdef Notebook technika
```

Kľúč technika sa nikde nezobrazuje. Keď sa nepovolený technik pokúsi pripojiť, server ho odmietne a do logu zapíše riadok
`ODMIETNUTÝ technik <ID> kľúč <kľúč>`. Odtiaľ ho prepíšte do `technici.txt`. Zmeny platia hneď, bez reštartu.
Klienti, ktorí sa len nechávajú ovládať, v zozname byť nemusia.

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

**Nečinnosť:** ak technik 10 minút nepohne myšou ani nestlačí kláves, relácia sa automaticky ukončí. Poslednú minútu
vidí na lište odpočítavanie a po odpojení hlásenie s dôvodom.

## Obmedzenia

* Ak klient nespustí aplikáciu **ako správca** (odkaz v pätičke okna), technik nemôže ovládať okná spustené s právami správcu
  (inštalátory, Správca úloh a pod.).
* Výzvy UAC a zamknutú obrazovku nie je vidieť (bežia na zabezpečenej ploche Windows). Ctrl+Alt+Del sa nedá poslať.
* Súbory sa prenášajú len cez schránku (Kopírovať/Vystrihnúť a na druhom PC Prilepiť), naraz najviac 2 GB. Odosielajú sa hneď
  po skopírovaní – vložte ich, až keď lišta technika ukáže, že sú pripravené. Vystrihnúť pôvodný súbor na zdrojovom PC nezmaže.
* Na jednom PC smie bežať iba jedna inštancia.
* Kľúč technika ide na relay server nešifrovane (samotná relácia je šifrovaná end-to-end). Kto odpočúva sieť medzi technikom
  a serverom, mohol by sa vydávať za technika. Klient by však reláciu stále musel potvrdiť.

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
