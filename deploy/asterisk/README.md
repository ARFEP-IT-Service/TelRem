# Eingebaute PBX (Asterisk) – geplant

Ziel: Nebenstellen werden nicht von Hand konfiguriert, sondern vom Controller verwaltet.

- Asterisk liest Endpoints über **PJSIP Realtime** (`res_config_pgsql`) direkt aus PostgreSQL
  (Tabellen `ps_endpoints`, `ps_auths`, `ps_aors`). Der Controller schreibt diese Tabellen beim Anlegen eines Benutzers.
- Transporte: `transport-wss` (443, für Clients von außen), `transport-tls` (5061), `transport-udp` (5060, nur intern).
- Medien: SRTP (DTLS bei WSS), ICE mit dem coturn-Server.
- Der Controller steuert Asterisk über **ARI** (Presence, aktive Gespräche, Fernabmeldung).

Die Konfigurationsdateien (`pjsip.conf`, `extconfig.conf`, `res_pgsql.conf`, `extensions.conf`) folgen in Phase 3.
