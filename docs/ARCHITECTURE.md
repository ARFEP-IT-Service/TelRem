# Architektur

## Überblick

```
                          ┌───────────────────────────── Controller-Host ─────────────────────────────┐
┌──────────────┐  HTTPS   │  ┌──────────────────┐   ┌────────────┐   ┌──────────────┐  ┌───────────┐  │
│ Softphone    │─────────►│  │ TelRem.Controller│──►│ PostgreSQL │   │ PBX (Asterisk│  │  coturn   │  │
│ (Client)     │  WSS/TLS │  │ REST-API + Admin │   └────────────┘   │ via PJSIP-   │  │ TURN/TLS  │  │
│              │─────────►│  │                  │──── Realtime-Konfig│ Realtime/ARI)│  │  :443     │  │
│              │  TURN/TLS│  └──────────────────┘                    └──────────────┘  └───────────┘  │
│              │─────────►│                                                                           │
└──────┬───────┘          └───────────────────────────────────────────────────────────────────────────┘
       │ Standalone: SIP UDP/TCP/TLS direkt
       ▼
  Beliebiger SIP-Provider / PBX (FritzBox, 3CX, sipgate, ...)
```

## 1. Client (`TelRem.Client`)

| Schicht | Aufgabe |
|---|---|
| UI (Avalonia, MVVM) | Wählfeld, Gesprächsansicht, Anrufliste, Einstellungen, Tray-Icon, Anruf-Fenster; Farben und Symbole zentral in `App.axaml` (hell/dunkel) |
| `ISipEngine` | Abstraktion über die SIP-/Medien-Engine (Registrieren, Anrufen, Annehmen, Halten, Transfer, DTMF) |
| `PjsipEngine` | Implementierung über pjsua2 (C#-SWIG-Bindings, eigener SIP-Thread); AEC, G.722/G.711, SRTP, TLS (Schannel), ICE/TURN – siehe `src/TelRem.Client/Sip/PJSIP.md` |
| Headset | USB-HID-Telephony-Page (Hook-Switch, Mute, Ring) für Jabra/Poly/EPOS u. a. |
| Profile | `Standalone`: lokale JSON-Konfiguration in `%APPDATA%\TelRem`. `Managed`: vom Controller gezogenes `ProvisioningProfile` |

Passwörter werden lokal mit DPAPI (Windows) bzw. dem OS-Keychain verschlüsselt.

### Betriebsmodi

- **Standalone:** Kein Controller. Der Benutzer pflegt SIP-Konten selbst.
- **Managed:** Login am Controller (Benutzer/Passwort, später SSO/OIDC). Der Client holt
  `GET /api/provisioning/me`, speichert das Profil für den Offline-Start und gleicht es alle 5 Minuten ab
  (nie während eines Gesprächs). Nach einem Neustart meldet er sich mit einem Refresh-Token selbst wieder an;
  das Token ist an das Passwort gebunden und wird nach Passwortänderung oder Sperrung abgelehnt.
  Verwaltete Konten sind im Client nicht änderbar. Geplant: Live-Updates per WebSocket.

## 2. Controller (`TelRem.Controller`)

- **API** (ASP.NET Core Minimal API, JWT-Auth)
  - `POST /api/auth/login` – Client-/Admin-Login
  - `POST /api/auth/refresh` – Wiederanmeldung ohne Passwort
  - `GET  /api/provisioning/me` – Provisioning-Profil des angemeldeten Benutzers
  - `/api/admin/users`, `/api/admin/accounts`, `/api/admin/contacts`, `/api/admin/settings` – Verwaltung (Rolle `Admin`)
- **Web-Admin** – statische Seite ohne Framework unter `/admin` (`wwwroot/admin`), spricht direkt mit der API
- **Relay-Agent** – optional: ausgehender Tunnel zum `TelRem.Relay`, siehe [CONNECTIVITY.md](CONNECTIVITY.md)
- **Datenbank** – PostgreSQL oder SQLite über EF Core
- **PBX-Integration** (optional)
  - *Eigene PBX:* Mitgelieferter Asterisk-Container; Nebenstellen werden über die
    PJSIP-Realtime-Tabellen (`ps_endpoints`, `ps_auths`, `ps_aors`) direkt aus der Controller-DB erzeugt.
  - *Externe PBX/Provider:* Der Controller verteilt nur Zugangsdaten (reines Provisioning).

## 3. Datenmodell (Kern)

```
User 1 ── n SipAccount ── n ── 1 PbxTarget (intern | extern)
User n ── 1 Policy (Codecs, SRTP-Pflicht, Aufnahme, erlaubte Modi)
```

## 4. Sicherheit

- TLS überall (SIP über TLS/WSS, SRTP für Medien).
- Controller gibt SIP-Passwörter nur an authentifizierte Clients aus; alternativ kurzlebige Tokens.
- Admin-Rollen, Audit-Log, Brute-Force-Schutz (fail2ban-ähnlich im Controller und in Asterisk).
