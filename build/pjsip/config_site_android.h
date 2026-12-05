/*
 * TelRem – PJSIP-Konfiguration für Android (wird von build-pjsip-android.ps1 nach pjlib/include/pj/config_site.h kopiert)
 * Was sich per CMake-Schalter einstellen lässt (Video, TLS, Codecs), steht im Skript.
 */

/* Große SIP-Nachrichten (> 1300 Byte) NICHT automatisch über TCP senden – wie unter Windows */
#define PJSIP_DONT_SWITCH_TO_TCP         1

/* Platz für große INVITEs (ICE-Kandidaten + SRTP-Angebote) */
#define PJSIP_MAX_PKT_LEN                8000

/* Anzahl paralleler Anrufe/Konten */
#define PJSUA_MAX_CALLS                  8
#define PJSUA_MAX_ACC                    8

#define PJ_HAS_IPV6                      1
