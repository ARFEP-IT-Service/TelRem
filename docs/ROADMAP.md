# Roadmap

## Phase 1 – Standalone-Softphone
- [x] pjsua2-Bindings bauen (PJSIP aus Quellen, SWIG → C#), in `PjsipEngine` einbinden
- [x] SIP-Konto anlegen, bearbeiten (Transport, SRTP, Proxy), entfernen
- [x] Anrufen, Annehmen, Ablehnen, Auflegen, Halten, Stumm, Tonwahl (DTMF)
- [x] Gespräch weiterleiten (Blind Transfer)
- [x] Klingelton, Freizeichen, Anruf-Fenster bei eingehenden Anrufen
- [x] Audiogeräte wählen (Mikrofon / Lautsprecher / Klingelgerät getrennt)
- [x] Anrufliste (gespeichert) je SIP-Konto, verpasste Anrufe, Rückruf über das Konto des Eintrags
- [x] Anrufliste der FritzBox als Verlauf eines Kontos (TR-064 über HTTPS, FritzBox-Benutzer je Konto, eigenes Telefon oder alle)
- [x] Tray-Icon (Schließen = in den Infobereich), helles/dunkles Design
- [x] Start mit Windows im Hintergrund (`--background`), nur eine Instanz pro Datenordner
- [x] Wählen per Tastatur ohne Klick ins Feld (Ziffern, Enter, Rücktaste; im Gespräch als Tonwahl)
- [x] Nicht stören: Anrufer hören „besetzt“ (486), Eintrag als verpasst; Schalter im Fenster und im Tray-Menü
- [x] Nicht stören wahlweise nur für externe Anrufe (interne Nebenstellen klingeln weiter)
- [x] Anzeige der gewählten eigenen Rufnummer bei eingehenden Anrufen und im Verlauf (Konten mit mehreren Nummern)
- [x] Kleine Fenster unten rechts für klingelnden Anruf und laufendes Gespräch (Stumm, Halten, Weiterleiten, Auflegen), verschiebbar; nur solange das Hauptfenster nicht im Vordergrund ist
- [x] Verteilbares Paket (`build/publish.ps1`, ZIP ohne .NET-Installation)
- [ ] Opus-Codec (libopus)
- [x] Anklopfen (abschaltbar), Makeln zwischen zwei Gesprächen, Rückfrage und Verbinden beider Gesprächspartner
- [x] Protokoll ohne SIP-Mitschnitt als Standard; ausführliches Protokoll zuschaltbar
- [ ] Dreierkonferenz
- [x] Kontakte: eigene und zentrales Telefonbuch, Suche, Namensanzeige bei Anrufen und im Verlauf
- [x] CardDAV-Adressbuch als Kontaktquelle (nur lesend, Abgleich alle 15 Minuten, Zertifikat per Fingerabdruck bestätigen)
- [ ] CardDAV: Kontakte zurückschreiben, mehrere Adressbücher, Verteilung über den Controller
- [x] Setup-Datei (Inno Setup, `build/installer.ps1`): Installation pro Benutzer, Update, Deinstallation
- [x] Automatische Updates: tägliche Suche bei GitHub nur mit Zustimmung, „Jetzt suchen“; installierte App lädt das
      Setup, prüft die SHA-256-Prüfsumme, installiert still und startet neu (abschaltbar, dann nur Hinweis)
- [ ] Signiertes Setup

## Phase 2 – Controller
- [x] API, JWT-Login, Benutzer, SIP-Konten, Provisioning-Endpunkt
- [x] SQLite als Alternative zu PostgreSQL (`Database:Provider=Sqlite`)
- [x] Web-Admin-Oberfläche (`/admin`): Benutzer und SIP-Konten
- [x] Client: Managed-Modus (Login, Profil laden, Zwischenspeicher für Offline-Start)
- [x] Automatische Wiederanmeldung nach Neustart (Refresh-Token), Profil-Abgleich alle 5 Minuten
- [x] Zentrales Telefonbuch (gemeinsame Kontakte + Kollegen) in der Web-Oberfläche
- [x] Einstellungen für alle Clients (Codecs, STUN/TURN, Richtlinien) in der Web-Oberfläche
- [x] Fehlende Tabellen werden beim Start ergänzt (`SchemaUpgrade`)
- [ ] EF-Core-Migrationen (für Spaltenänderungen)
- [ ] Live-Updates per WebSocket, Fernabmeldung einzelner Geräte
- [ ] Audit-Log

## Phase 3 – Eingebaute PBX
- [ ] Asterisk-Container mit PJSIP-Realtime auf Controller-DB
- [ ] Nebenstellen, Gruppen, Weiterleitungen, Voicemail
- [ ] Trunks zu externen Providern
- [ ] Presence / BLF

## Phase 4 – Konnektivität
- [ ] SIP über TLS (Port 443) + TURN/TLS als Standard im Managed-Modus
- [ ] TLS-Zertifikatsprüfung im Client
- [x] TelRem-Relay: Controller hinter NAT ohne Portfreigabe (Verwaltung und Provisioning)
- [ ] Ende-zu-Ende-Verschlüsselung durch das Relay, mehrere Controller je Relay
- [ ] Optional: eingebettetes WireGuard-Mesh

## Phase 5 – Komfort
- [ ] USB-HID-Headset-Steuerung
- [ ] SSO (OIDC / Entra ID), LDAP-Kontakte
- [ ] Linux-/macOS-Builds

## Android
- [x] Gemeinsamer Kern (`TelRem.Client.Core`) für Windows und Android, PJSIP für arm64-v8a und x86_64
- [x] Vordergrunddienst, Anruf-Benachrichtigung mit Annehmen/Ablehnen, Klingelton des Handys, Sperrbildschirm
- [x] Hörer/Lautsprecher, Bildschirm aus am Ohr, Passwörter im Android-Keystore
- [ ] SIP über TLS (SSL-Bibliothek für PJSIP unter Android)
- [ ] Bluetooth-Headsets auswählen, Start nach dem Einschalten, Hinweis zur Akku-Optimierung in der App
- [ ] Push (damit die App nicht dauerhaft laufen muss), Anbindung an die Telefon-App des Systems (ConnectionService)
- [ ] Oberfläche auf Englisch
- [ ] Video, Chat (SIP MESSAGE)
