/*
 * TelRem – PJSIP-Konfiguration (wird von build-pjsip.ps1 nach pjlib/include/pj/config_site.h kopiert)
 */

/* Kein Video (vorerst) */
#define PJMEDIA_HAS_VIDEO                0

/* TLS über Windows-Schannel – kein OpenSSL nötig */
#define PJ_HAS_SSL_SOCK                  1
#define PJ_SSL_SOCK_IMP                  PJ_SSL_SOCK_IMP_SCHANNEL

/* SRTP (SDES) über die mitgelieferte libsrtp */
#define PJMEDIA_HAS_SRTP                 1

/* Große SIP-Nachrichten (> 1300 Byte) NICHT automatisch über TCP senden – viele
 * Provider/PBX-Konten sind reine UDP-Konten (RFC 3261 §18.1.1 wird von Softphones üblicherweise deaktiviert). */
#define PJSIP_DONT_SWITCH_TO_TCP         1

/* Platz für große INVITEs (ICE-Kandidaten + SRTP-Angebote); Standard 4000 führt sonst zu PJSIP_EMSGTOOLONG */
#define PJSIP_MAX_PKT_LEN                8000

/* Anzahl paralleler Anrufe/Konten */
#define PJSUA_MAX_CALLS                  8
#define PJSUA_MAX_ACC                    8

/* IPv6 vorbereiten */
#define PJ_HAS_IPV6                      1

/* Breitband-Audio */
#define PJMEDIA_HAS_G722_CODEC           1
#define PJMEDIA_HAS_L16_CODEC            0
