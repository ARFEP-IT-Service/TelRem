# TelRem

Open-Source-Softphone für Windows (später Linux/macOS) mit optionalem zentralem **Controller**
für Benutzerverwaltung, Provisioning und eingebauter Telefonanlage.

- **Standalone-Modus:** wie MicroSIP – SIP-Konten lokal eintragen und direkt mit jedem SIP-Provider / jeder PBX telefonieren.
- **Managed-Modus:** am Controller anmelden, alle Einstellungen (Konten, Codecs, Sicherheit, TURN) werden zentral verwaltet und automatisch übernommen.
- **Ohne Portfreigabe:** Clients bauen ausschließlich ausgehende Verbindungen auf (TLS/443). Siehe [docs/CONNECTIVITY.md](docs/CONNECTIVITY.md).

## Komponenten

| Pfad | Beschreibung |
|---|---|
| `src/TelRem.Client` | Softphone für Windows (Start, Infobereich, Setup) |
| `src/TelRem.Android` | Softphone für Android (Dienst für eingehende Anrufe, Benachrichtigungen, Audio) |
| `src/TelRem.Client.Core` | Gemeinsamer Kern beider Apps: Oberfläche (.NET + Avalonia), Logik, SIP-Engine (PJSIP) |
| `src/TelRem.Controller` | Server: Web-Admin + REST-API (ASP.NET Core + PostgreSQL) |
| `src/TelRem.Relay` | Relay: macht einen Controller hinter NAT ohne Portfreigabe erreichbar |
| `src/TelRem.Shared` | Gemeinsame API-Verträge (Provisioning-Profile, DTOs, Relay-Protokoll) |
| `deploy/` | Docker-Compose: Controller, PostgreSQL, coturn; `deploy/relay/` für das Relay |
| `docs/` | Architektur, Konnektivität, Roadmap |

## Schnellstart (Entwicklung)

Voraussetzungen: [.NET 10 SDK](https://dotnet.microsoft.com/download); für echte Anrufe Visual Studio Build Tools (C++).

```powershell
# 1. PJSIP bauen (einmalig, ~5 Min.) – ohne diesen Schritt läuft der Client im Simulationsmodus
./build/pjsip/build-pjsip.ps1

# 2. Controller starten -> http://localhost:5080
#    ohne Datenbankserver (SQLite):
$env:Database__Provider = "Sqlite"; dotnet run --project src/TelRem.Controller
#    oder mit PostgreSQL:  docker compose -f deploy/docker-compose.yml up -d postgres coturn

#    Verwaltung im Browser: http://localhost:5080/admin  (erster Start: admin / admin – sofort ändern)

# 3. Client starten
dotnet run --project src/TelRem.Client
```

Standard-Admin beim ersten Start: siehe `src/TelRem.Controller/appsettings.json` (`Bootstrap:AdminUser`) – **sofort ändern**.

## Verteilen

```powershell
./build/publish.ps1     # erzeugt artifacts/TelRem-<Version>-win-x64.zip (Client) und das Controller-Paket
./build/installer.ps1   # erzeugt artifacts/TelRem-Setup-<Version>.exe (benötigt Inno Setup 6)
```

Das Setup installiert ohne Administratorrechte, legt einen Startmenü-Eintrag an und richtet auf Wunsch den Start
mit Windows ein; eine neuere Version aktualisiert die vorhandene Installation. Alternativ das ZIP entpacken und
`TelRem.Client.exe` starten – beides läuft ohne installiertes .NET.

Fertige Pakete stehen unter [Releases](https://github.com/ARFEP-IT-Service/TelRem/releases).

**Updates:** TelRem kann einmal täglich bei GitHub (`api.github.com`) nachsehen, ob es eine neue Version gibt – nur
nach ausdrücklicher Zustimmung (einmalige Frage beim ersten Start, jederzeit änderbar unter *Einstellungen*, dort auch
„Jetzt suchen“). Eine per Setup installierte App aktualisiert sich dann selbst: Sie lädt das Setup aus den Releases
dieses Repositorys, vergleicht es mit der SHA-256-Prüfsumme, die GitHub für die Datei angibt, installiert still und
startet neu – nie während eines Gesprächs. Mit ausgeschaltetem „Updates automatisch installieren“ erscheint stattdessen
ein Hinweis (Aktualisieren · Was ist neu · Später · Überspringen). Die entpackte ZIP-Variante zeigt immer nur den
Hinweis und öffnet die Release-Seite im Browser.

Einstellungen und Anrufliste liegen in `%APPDATA%\TelRem` (mit `TELREM_DATA_DIR` änderbar, z. B. für portablen Betrieb).

## Android

Die Handy-App ist dieselbe App mit derselben Oberfläche: Konten, Kontakte (auch CardDAV), Verlauf (auch aus der
FRITZ!Box), Controller-Anmeldung, Halten, Weiterleiten, Anklopfen, „Nicht stören“.

```powershell
./build/pjsip/build-pjsip.ps1           # C#-Bindings (einmalig)
./build/pjsip/build-pjsip-android.ps1   # libpjsua2.so für arm64-v8a und x86_64 (Android-NDK, CMake, Ninja)
./build/android.ps1                     # erzeugt artifacts/TelRem-<Version>-android-debugkey.apk
```

Voraussetzungen: .NET-Workload `android`, Android-SDK mit NDK, JDK 17 oder 21. Zum Verteilen mit eigenem Schlüssel:
`./build/android.ps1 -Keystore <Datei>` (Passwort in `TELREM_KEYSTORE_PASSWORD`). Ab Android 8.

- **Erreichbar im Hintergrund:** Ein Dienst mit dauerhafter Benachrichtigung („TelRem ist bereit“) hält die Anmeldung
  am SIP-Server. Klingelt es, erscheint die Anruf-Benachrichtigung des Systems mit Annehmen/Ablehnen – auch über dem
  Sperrbildschirm. Es gibt keinen Push-Dienst: TelRem muss einmal geöffnet worden sein und wird über „Beenden“ in der
  Benachrichtigung geschlossen. Manche Hersteller beenden Apps im Hintergrund trotzdem – dann TelRem in den
  Akku-Einstellungen des Handys von der Optimierung ausnehmen.
- **Unterwegs:** Eine Telefonanlage im eigenen Netz (z. B. FRITZ!Box) ist über Mobilfunk nur per VPN erreichbar.
- **Noch nicht enthalten:** SIP über TLS, Bluetooth-Headset-Auswahl, Start nach dem Einschalten des Handys.

## Kontakte

Drei Quellen, zusammen in einer Liste: eigene Kontakte (`contacts.json`), das zentrale Telefonbuch des Controllers
und optional ein **CardDAV-Adressbuch** (Nextcloud, Radicale, …) unter *Einstellungen → CardDAV-Adressbuch*.
CardDAV wird nur gelesen. Bei einem selbst ausgestellten Zertifikat zeigt TelRem den Fingerabdruck und fragt einmal nach.

## Entwickeln und Testen

- `TELREM_SIMULATE=1` startet den Client ohne echte Telefonie. Die Nummer `*1` löst einen eingehenden Anruf aus, `*2` einen verpassten.
- `TELREM_TEST_QUIET=1` für automatisierte Tests: Fenster liegen außerhalb des Bildschirms, nehmen keinen Fokus, kein Ton.
- `TELREM_DATA_DIR` trennt Einstellungen, Verlauf und Protokoll einer Testinstanz von der eigenen Installation.
- Oberflächen im Client sind per UI Automation bedienbar (alle Schaltflächen und Felder haben Namen für Screenreader).

## Dokumentation

- [Architektur](docs/ARCHITECTURE.md)
- [Konnektivität ohne Portfreigabe](docs/CONNECTIVITY.md)
- [Roadmap](docs/ROADMAP.md)

## Lizenz

[MIT](LICENSE) – Copyright (c) 2026 Halil Ayberk Bulut (ARFEP IT-Service) and TelRem contributors.

Drittkomponenten siehe [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md). Wichtig: Das Softphone nutzt **PJSIP (GPL)**.
PJSIP ist nicht Teil dieses Repositorys, aber ein gebauter Client enthält es – wer ein solches Paket oder Setup
weitergibt, muss das zu den Bedingungen der GPL tun. Controller und Relay sind davon nicht betroffen.

by **ARFEP IT-Service**, Göttingen – https://arfep.de
