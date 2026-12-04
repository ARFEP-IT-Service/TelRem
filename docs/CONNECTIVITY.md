# Konnektivität ohne Portfreigabe

Ziel: Clients sollen von überall (Homeoffice, Hotel-WLAN, Mobilfunk) funktionieren, **ohne** dass
beim Client oder im Büro eine Portfreigabe oder ein klassischer VPN-Client nötig ist.

## Was wohin spricht

| Verkehr | Wer mit wem | Stand |
|---|---|---|
| Verwaltung und Provisioning (HTTPS) | Client / Browser → Controller | **umgesetzt**, auch über das Relay |
| SIP-Signalisierung | Client → Telefonanlage / Anbieter (SIP über UDP, TCP oder TLS) | direkt; PJSIP unterstützt kein WebSocket |
| Sprache (RTP/SRTP) | Client ↔ Telefonanlage / Anbieter, bei Bedarf über TURN | TURN-Server im Controller einstellbar |

Der Controller verteilt nur Einstellungen – telefoniert wird direkt mit der Telefonanlage bzw. dem Anbieter.
Liegt die Anlage im Büro hinter NAT, braucht **sie** weiterhin einen erreichbaren Zugang (Anbieter-Trunk,
VPN oder die geplante eingebaute Anlage, siehe unten).

## Szenarien

### A) Controller hat eine öffentliche Adresse
Am einfachsten: am Server Port 443 öffnen, einen TLS-Reverse-Proxy (Caddy, Traefik) davorsetzen.
Clients brauchen nichts.

### B) Controller steht hinter NAT ohne Portfreigabe → TelRem-Relay

Ganz ohne einen öffentlich erreichbaren Punkt geht es technisch nicht. Dieser Punkt ist das **Relay**
auf einem kleinen Server (VPS). Der Controller baut selbst eine **ausgehende** Verbindung dorthin auf;
im Büro muss nichts geöffnet werden.

```
Client / Browser ──HTTPS 443──►  Relay (VPS)  ◄══ ausgehender Tunnel (WebSocket) ══  Controller im Büro
```

**Einrichten**

1. Auf dem Server: `deploy/relay/` – `.env` anlegen (Domain und Schlüssel), `docker compose up -d`.
   Caddy holt das TLS-Zertifikat selbst. Ohne Docker: `dotnet TelRem.Relay.dll` hinter einem eigenen TLS-Proxy.
2. Beim Controller dieselben Werte setzen (Umgebungsvariablen oder `appsettings.json`):
   ```
   Relay__Url=https://telefon.example.com
   Relay__Key=<derselbe Schlüssel, mindestens 32 Zeichen>
   ```
3. In der App und im Browser die Adresse des Relays verwenden: `https://telefon.example.com`.
   Prüfen: `https://telefon.example.com/_relay/health` zeigt `"controllerConnected": true`.

**Verhalten**

- Der Controller verbindet sich nach Unterbrechungen von selbst neu (1 s bis 30 s Wartezeit).
- Ist der Controller nicht verbunden, antwortet das Relay mit 502; die App arbeitet mit dem gespeicherten Profil weiter.
- Die Begrenzung der Login-Versuche gilt je Client-Adresse, auch durch das Relay hindurch.
- Anfragen und Antworten bis 8 MB.

**Sicherheit – bitte beachten**

- Das Relay entschlüsselt HTTPS und sieht deshalb **alle Inhalte im Klartext**, auch Passwörter und SIP-Zugangsdaten.
  Betreibe es nur auf einem Server, dem du vertraust. (Ende-zu-Ende-Verschlüsselung durch das Relay ist nicht umgesetzt.)
- Wer den Relay-Schlüssel kennt, kann sich als Controller ausgeben. Schlüssel zufällig erzeugen
  (`openssl rand -base64 36`) und nur an diesen beiden Stellen hinterlegen.
- Zwischen Relay und Controller unbedingt `https://` verwenden; `http://` nur zum Testen auf einem Rechner.
- `Relay__TrustForwardedHeaders=true` nur setzen, wenn ein TLS-Proxy davorsteht und das Relay selbst nicht
  direkt erreichbar ist (im mitgelieferten Compose der Fall).
- Ein Relay bedient genau einen Controller.

### C) Bestehendes VPN / Site-to-Site
Wer bereits Tailscale, NetBird, WireGuard oder IPsec einsetzt, erreicht den Controller einfach über die
interne Adresse – TelRem braucht dann keine Sonderkonfiguration.

## Sprache hinter strengen Firewalls: TURN

In der Verwaltung unter **Einstellungen → STUN- und TURN-Server** eintragen, z. B. `turns:turn.example.com:443`.
Die Clients übernehmen das automatisch. Ein passender coturn liegt in `deploy/coturn/`.

## Noch nicht umgesetzt

- **Eingebaute Telefonanlage** (Asterisk) am Controller, die ebenfalls ohne Portfreigabe erreichbar ist.
- **Eingebettetes WireGuard-Mesh** für Site-to-Site ohne zusätzliche VPN-Software.
- Mehrere Controller an einem Relay.
