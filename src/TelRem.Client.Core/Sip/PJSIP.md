# PJSIP-Integration

Die produktive `ISipEngine`-Implementierung ist `PjsipEngine` (pjsua2 über SWIG-C#-Bindings).
Fehlen die Bindings, baut der Client automatisch mit der `SimulatedSipEngine`.

## Bauen (Windows x64)

Voraussetzungen: Visual Studio / Build Tools mit C++-Workload, Git. SWIG wird bei Bedarf automatisch geladen.

```powershell
./build/pjsip/build-pjsip.ps1          # inkrementell
./build/pjsip/build-pjsip.ps1 -Clean   # komplett neu
```

Ergebnis:
- `native/out/win-x64/pjsua2.dll` – statisch gelinkt (/MT), hängt nur von Windows-System-DLLs ab
- `src/TelRem.Client/Sip/Pjsua2/Generated/*.cs` – C#-Wrapper (nicht im Git)

Danach `dotnet build` – das Symbol `HAS_PJSUA2` wird automatisch gesetzt und die DLL ins Ausgabeverzeichnis kopiert.
`TELREM_SIMULATE=1` erzwingt zur Laufzeit die Simulation.

Konfiguration: `build/pjsip/config_site.h` (TLS über Schannel, SRTP, G.722, kein Video, kein automatischer TCP-Wechsel).

## Threading

Alle PJSIP-Aufrufe und Callbacks laufen auf **einem** eigenen Thread (`threadCnt = 0`, Schleife mit
`libHandleEvents`). Öffentliche Methoden stellen Aufrufe in eine Warteschlange und warten auf das Ergebnis.
Events werden auf dem SIP-Thread ausgelöst – die UI muss per `Dispatcher.UIThread.Post` umschalten.
Call-Objekte werden nach `DISCONNECTED` über die Warteschlange freigegeben (nie im eigenen Callback).

## Einschränkungen / TODO

- **Kein SIP über WebSocket** – PJSIP unterstützt WSS nicht. Für Firewall-Durchgängigkeit SIP über TLS auf Port 443 nutzen.
- Opus fehlt noch (libopus über vcpkg einbinden, `PJMEDIA_HAS_OPUS_CODEC`).
- TLS-Zertifikatsprüfung (`TlsConfig.verifyServer`).
- Nur IPv4 (IPv6 ist pro Konto abgeschaltet), Audio über WMME (Gerätenamen auf 31 Zeichen gekürzt).
- Log: `%LOCALAPPDATA%\TelRem\pjsip.log`

## Test

Mit dem PJSIP-Beispielprogramm als Gegenstelle (wird mit `msbuild /t:pjsua` gebaut):

```bash
pjsua --null-audio --local-port=5070 --auto-answer=200   # Gegenstelle mit Auto-Annahme
```
Im Client ein Konto mit Server `127.0.0.1:5070` anlegen und `200` anrufen.

**Lizenz:** PJSIP ist GPLv2 (oder kommerziell) – der Client muss GPL-kompatibel lizenziert werden.
