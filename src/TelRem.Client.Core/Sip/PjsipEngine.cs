#if HAS_PJSUA2
using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using TelRem.Client.Sip.Pjsua2;
using TelRem.Shared;
using PjCallInfo = TelRem.Client.Sip.Pjsua2.CallInfo;

namespace TelRem.Client.Sip;

/// <summary>
/// SIP-/Medien-Engine auf Basis von PJSIP (pjsua2).
/// Alle PJSIP-Aufrufe und -Callbacks laufen auf einem einzigen, eigenen Thread
/// (<c>threadCnt = 0</c> + <c>libHandleEvents</c>). Das vermeidet Probleme mit nicht
/// registrierten Threads und dem .NET-Garbage-Collector.
/// </summary>
public sealed partial class PjsipEngine : ISipEngine
{
    private readonly BlockingCollection<Action> _queue = [];
    private readonly Thread _thread;
    private readonly Dictionary<Guid, PjAccount> _accounts = [];
    private readonly Dictionary<int, PjCall> _calls = [];
    private Endpoint? _endpoint;
    private NetworkConfig _network = new([]);
    private volatile bool _running = true;
    private bool _muted;
    private string? _captureName, _playbackName, _ringName;
    private ToneGenerator? _tone;
    private AudioMedia? _toneSink;
    private ExtraAudioDevice? _ringDevice;

    public event EventHandler<RegistrationChangedEventArgs>? RegistrationChanged;
    public event EventHandler<CallStateChangedEventArgs>? CallStateChanged;
    public event EventHandler<CallInfo>? IncomingRejected;

    private volatile bool _doNotDisturb;
    public bool DoNotDisturb { get => _doNotDisturb; set => _doNotDisturb = value; }
    public bool VerboseLog { get; set; }
    public bool DndExternalOnly { get; set; }
    public int InternalMaxDigits { get; set; } = 4;

    /// <summary>Normalerweise %LOCALAPPDATA%\TelRem; mit eigenem Datenordner (TELREM_DATA_DIR) liegt das Protokoll dort.</summary>
    public static string LogFile { get; } = Environment.GetEnvironmentVariable("TELREM_DATA_DIR") is { Length: > 0 }
        ? Path.Combine(Services.AppPaths.DataDir, "pjsip.log")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TelRem", "pjsip.log");

    public PjsipEngine()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "PJSIP" };
        _thread.Start();
        // Bibliothek sofort laden, damit eine fehlende pjsua2.dll direkt auffällt.
        Invoke(() => { _endpoint = new Endpoint(); _endpoint.libCreate(); });
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
    }

    // ------------------------------------------------------------------ ISipEngine

    public void Start(MediaPolicy media, NetworkConfig network) => Invoke(() =>
    {
        var ep = _endpoint!;
        _network = network;
        var stunServers = network.IceServers.Where(s => s.Url.StartsWith("stun:", StringComparison.OrdinalIgnoreCase))
                                            .Select(s => s.Url[5..]).ToList();

        if (ep.libGetState() == pjsua_state.PJSUA_STATE_CREATED)
        {
            using var cfg = new EpConfig();
            cfg.uaConfig.userAgent = "TelRem/0.1";
            cfg.uaConfig.threadCnt = 0;
            cfg.uaConfig.mainThreadOnly = false;
            cfg.uaConfig.maxCalls = 8;
            foreach (var s in stunServers) cfg.uaConfig.stunServer.Add(s);
            cfg.uaConfig.stunIgnoreFailure = true;

            Directory.CreateDirectory(Path.GetDirectoryName(LogFile)!);
            cfg.logConfig.level = 4;
            // Vollständige SIP-Nachrichten nur auf Wunsch: bei einer wochenlang laufenden App wüchse die Datei sonst
            // allein durch die Anmeldungen alle fünf Minuten um mehrere Megabyte pro Tag.
            cfg.logConfig.msgLogging = VerboseLog ? 1u : 0u;
            cfg.logConfig.consoleLevel = 0;
            cfg.logConfig.filename = LogFile;
            cfg.logConfig.fileFlags = 0; // überschreiben statt anhängen

            cfg.medConfig.ecTailLen = media.EchoCancellation ? 200u : 0u;
            cfg.medConfig.ecOptions = media.NoiseSuppression ? (uint)pjmedia_echo_flag.PJMEDIA_ECHO_USE_NOISE_SUPPRESSOR : 0u;

            ep.libInit(cfg);
            CreateTransport(pjsip_transport_type_e.PJSIP_TRANSPORT_UDP);
            CreateTransport(pjsip_transport_type_e.PJSIP_TRANSPORT_TCP);
            // TLS ist nicht auf jeder Plattform einkompiliert (Android-Build ohne SSL-Bibliothek)
            try { CreateTransport(pjsip_transport_type_e.PJSIP_TRANSPORT_TLS); }
            catch (Exception) { }
            ep.libStart();
        }
        else
        {
            using var servers = new StringVector();
            foreach (var s in stunServers) servers.Add(s);
            ep.natUpdateStunServers(servers, false);
        }

        ApplyAudioDevices();

        // Nur die Codecs der Richtlinie anbieten (hält auch das SDP klein), in deren Reihenfolge
        using (var all = ep.codecEnum2())
            foreach (var codec in all)
                ep.codecSetPriority(codec.codecId, 0);

        byte prio = 255;
        foreach (var codec in media.Codecs)
        {
            try { ep.codecSetPriority(codec, prio--); }
            catch (Exception) { /* Codec nicht einkompiliert (z. B. Opus) */ }
        }
    });

    public void AddOrUpdateAccount(SipAccountConfig account) => Invoke(() =>
    {
        using var cfg = BuildAccountConfig(account, out var localAddress);
        if (_accounts.TryGetValue(account.Id, out var existing))
        {
            existing.Config = account;
            existing.LocalAddress = localAddress;
            existing.modify(cfg);
            return;
        }

        var acc = new PjAccount(this, account) { LocalAddress = localAddress };
        _accounts[account.Id] = acc;
        RaiseRegistration(account.Id, RegistrationState.Registering, null);
        acc.create(cfg);
    });

    public void RemoveAccount(Guid accountId) => Invoke(() =>
    {
        if (!_accounts.Remove(accountId, out var acc)) return;
        foreach (var call in _calls.Values.Where(c => c.Info.AccountId == accountId).ToList())
            TryHangup(call);
        acc.shutdown();
        acc.Dispose();
        RaiseRegistration(accountId, RegistrationState.Unregistered, null);
    });

    public CallInfo MakeCall(Guid accountId, string destination) => Invoke(() =>
    {
        if (!_accounts.TryGetValue(accountId, out var acc))
            throw new InvalidOperationException("Unbekanntes Konto.");

        var uri = BuildTargetUri(destination, acc.Config);
        var call = new PjCall(this, acc, -1, new CallInfo(0, accountId, uri, null, Incoming: false));
        using var prm = NewCallParam();
        try
        {
            call.makeCall(uri, prm);
        }
        catch
        {
            call.Dispose();
            throw;
        }

        call.Info = call.Info with { CallId = call.getId() };
        _calls[call.Info.CallId] = call;
        return call.Info;
    });

    public void Answer(int callId) => Invoke(() =>
    {
        if (!_calls.TryGetValue(callId, out var call)) return;
        using var prm = NewCallParam(pjsip_status_code.PJSIP_SC_OK);
        call.answer(prm);
    });

    public void Hangup(int callId) => Invoke(() =>
    {
        if (_calls.TryGetValue(callId, out var call)) TryHangup(call);
    });

    public void SetHold(int callId, bool hold) => Invoke(() =>
    {
        if (!_calls.TryGetValue(callId, out var call)) return;
        using var prm = NewCallParam();
        if (hold)
        {
            call.setHold(prm);
        }
        else
        {
            prm.opt.flag = (uint)pjsua_call_flag.PJSUA_CALL_UNHOLD;
            call.reinvite(prm);
        }
    });

    public void SetMute(bool mute) => Invoke(() =>
    {
        _muted = mute;
        // adjustTxLevel = Pegel vom Mikrofon in die Konferenzbrücke (adjustRxLevel wäre der Lautsprecher)
        _endpoint!.audDevManager().getCaptureDevMedia().adjustTxLevel(mute ? 0f : 1f);
    });

    public void SendDtmf(int callId, string digits) => Invoke(() =>
    {
        if (_calls.TryGetValue(callId, out var call)) call.dialDtmf(digits);
    });

    public void Transfer(int callId, string destination) => Invoke(() =>
    {
        if (!_calls.TryGetValue(callId, out var call)) return;
        if (!_accounts.TryGetValue(call.Info.AccountId, out var acc))
            throw new InvalidOperationException("Unbekanntes Konto.");
        using var prm = NewCallParam();
        call.xfer(BuildTargetUri(destination, acc.Config), prm);
    });

    public void TransferToCall(int callId, int targetCallId) => Invoke(() =>
    {
        if (!_calls.TryGetValue(callId, out var call) || !_calls.TryGetValue(targetCallId, out var target)) return;
        using var prm = NewCallParam();
        call.xferReplaces(target, prm);
    });

    public IReadOnlyList<AudioDevice> GetAudioDevices() => Invoke<IReadOnlyList<AudioDevice>>(() =>
    {
        if (!IsRunning) return [];
        using var devs = _endpoint!.audDevManager().enumDev2();
        return devs.Select(d => new AudioDevice(d.name, d.inputCount > 0, d.outputCount > 0)).ToList();
    });

    public void SetAudioDevices(string? capture, string? playback, string? ring) => Invoke(() =>
    {
        (_captureName, _playbackName, _ringName) = (capture, playback, ring);
        if (IsRunning) ApplyAudioDevices();
    });

    public void Dispose()
    {
        if (!_running) return;
        NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        _networkDebounce?.Dispose();
        try
        {
            Invoke(() =>
            {
                if (_endpoint is { } ep && ep.libGetState() == pjsua_state.PJSUA_STATE_RUNNING)
                {
                    ep.hangupAllCalls();
                    // BYE-Antworten abwarten und eingeplante Freigaben (Post) ausführen, solange die Bibliothek noch läuft
                    var deadline = Environment.TickCount64 + 1000;
                    while (_calls.Count > 0 && Environment.TickCount64 < deadline)
                        ep.libHandleEvents(20);
                }
                while (_queue.TryTake(out var pending))
                    pending();
                StopTone();
                _tone?.Dispose();
                _tone = null;

                foreach (var c in _calls.Values) c.Dispose();
                _calls.Clear();
                foreach (var a in _accounts.Values) { a.shutdown(); a.Dispose(); }
                _accounts.Clear();
                _endpoint?.libDestroy();
                _endpoint?.Dispose();
                _endpoint = null;
            });
        }
        finally
        {
            _running = false;
            _queue.CompleteAdding();
            _thread.Join(TimeSpan.FromSeconds(3));
        }
    }

    // ------------------------------------------------------------------ SIP-Thread

    private void Run()
    {
        while (_running)
        {
            while (_queue.TryTake(out var action))
                action();

            if (_endpoint is { } ep && ep.libGetState() == pjsua_state.PJSUA_STATE_RUNNING)
                ep.libHandleEvents(10);
            else if (_queue.TryTake(out var next, 10))
                next();
        }
    }

    /// <summary>Führt <paramref name="func"/> auf dem SIP-Thread aus und wartet auf das Ergebnis.</summary>
    private T Invoke<T>(Func<T> func)
    {
        if (Thread.CurrentThread == _thread) return func();

        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _queue.Add(() =>
        {
            try { tcs.SetResult(func()); }
            catch (Exception ex) { tcs.SetException(ex); }
        });
        return tcs.Task.GetAwaiter().GetResult();
    }

    private void Invoke(Action action) => Invoke(() => { action(); return true; });

    /// <summary>Plant eine Aktion für den nächsten Schleifendurchlauf ein (z. B. Objekte nach einem Callback freigeben).</summary>
    private void Post(Action action) => _queue.Add(action);

    // ------------------------------------------------------------------ Hilfsfunktionen

    private bool IsRunning => _endpoint is { } ep && ep.libGetState() == pjsua_state.PJSUA_STATE_RUNNING;

    // ------------------------------------------------------------------ Audiogeräte und Töne

    /// <summary>Geräte-ID zum Namen; -1 = nicht gefunden. Die ID ist der Index in der Geräteliste.</summary>
    private int FindDevice(string? name, bool input)
    {
        if (string.IsNullOrEmpty(name)) return -1;
        using var devs = _endpoint!.audDevManager().enumDev2();
        for (var i = 0; i < devs.Count; i++)
            if (devs[i].name == name && (input ? devs[i].inputCount : devs[i].outputCount) > 0)
                return i;
        return -1;
    }

    private void ApplyAudioDevices()
    {
        const int DefaultCapture = -1, DefaultPlayback = -2; // PJMEDIA_AUD_DEFAULT_*_DEV
        var adm = _endpoint!.audDevManager();
        var capture = FindDevice(_captureName, input: true);
        var playback = FindDevice(_playbackName, input: false);

        if (Services.AppPaths.Quiet)
        {
            adm.setNullDev(); // stiller Testmodus: weder Mikrofon noch Lautsprecher anfassen
            return;
        }

        // Gerät nur merken, nicht sofort öffnen – PJSIP öffnet es beim ersten Anruf/Ton
        adm.setSndDevMode((uint)pjsua_snd_dev_mode.PJSUA_SND_DEV_NO_IMMEDIATE_OPEN);
        adm.setCaptureDev(capture >= 0 ? capture : DefaultCapture);
        adm.setPlaybackDev(playback >= 0 ? playback : DefaultPlayback);
    }

    /// <summary>Spielt einen Ton in Schleife: Klingelton auf dem Klingelgerät, Freizeichen auf dem Lautsprecher.</summary>
    /// <param name="waiting">Anklopfton: kurzer Doppelton im Hörer statt des Klingeltons, weil schon ein Gespräch läuft.</param>
    private void StartTone(bool ring, bool waiting = false)
    {
        StopTone();
        if (ring && !waiting && Services.PlatformHooks.RingsItself) return; // das Handy klingelt mit seinem eigenen Ton
        try
        {
            if (_tone is null)
            {
                _tone = new ToneGenerator();
                _tone.createToneGenerator();
            }

            using var tones = new ToneDescVector();
            if (waiting)
            {
                tones.Add(new ToneDesc { freq1 = 425, freq2 = 0, on_msec = 200, off_msec = 200 });
                tones.Add(new ToneDesc { freq1 = 425, freq2 = 0, on_msec = 200, off_msec = 5000 });
            }
            else if (ring)
            {
                // Klingelton: zwei kurze Zweiklang-Töne, dann Pause
                tones.Add(new ToneDesc { freq1 = 800, freq2 = 640, on_msec = 400, off_msec = 200 });
                tones.Add(new ToneDesc { freq1 = 800, freq2 = 640, on_msec = 400, off_msec = 2000 });
            }
            else
            {
                // Freizeichen (Deutschland): 425 Hz, 1 s an, 4 s aus
                tones.Add(new ToneDesc { freq1 = 425, freq2 = 0, on_msec = 1000, off_msec = 4000 });
            }

            var ringDev = ring && !waiting ? FindDevice(_ringName, input: false) : -1;
            if (ringDev >= 0 && ringDev != FindDevice(_playbackName, input: false))
            {
                _ringDevice = new ExtraAudioDevice(ringDev, -1);
                _ringDevice.open();
                _toneSink = _ringDevice;
            }
            else
            {
                _toneSink = _endpoint!.audDevManager().getPlaybackDevMedia();
            }

            _tone.play(tones, true);
            _tone.startTransmit(_toneSink);
        }
        catch (Exception)
        {
            StopTone(); // ohne Ton weiterarbeiten – der Anruf selbst ist nicht betroffen
        }
    }

    private void StopTone()
    {
        if (_toneSink is null && _ringDevice is null) return;
        try { _tone?.stop(); } catch (Exception) { }
        try { if (_toneSink is not null) _tone?.stopTransmit(_toneSink); } catch (Exception) { }
        try { _ringDevice?.close(); } catch (Exception) { }
        _ringDevice?.Dispose();
        _ringDevice = null;
        _toneSink = null;
    }

    private void CreateTransport(pjsip_transport_type_e type)
    {
        using var tcfg = new TransportConfig { port = 0 }; // zufälliger lokaler Port – kollidiert nicht mit anderen Softphones
        _endpoint!.transportCreate(type, tcfg);
    }

    // ------------------------------------------------------------------ Netzwerkweg je Konto

    /// <summary>
    /// Eigene IP-Adresse der Netzwerkverbindung, über die <paramref name="server"/> erreicht wird – bei einem
    /// VPN die Tunnel-Adresse, nicht die des Heimnetzes. Fragt nur die Routing-Tabelle, sendet nichts.
    /// </summary>
    private static string? LocalAddressFor(string server)
    {
        try
        {
            var host = server.Trim();
            var colon = host.LastIndexOf(':');
            if (colon > 0 && !host.Contains(']')) host = host[..colon]; // "host:port"

            var ip = IPAddress.TryParse(host, out var parsed)
                ? parsed
                : Dns.GetHostAddresses(host, AddressFamily.InterNetwork).FirstOrDefault();
            if (ip is null || ip.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(ip)) return null;

            using var probe = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            probe.Connect(ip, 5060);
            return (probe.LocalEndPoint as IPEndPoint)?.Address.ToString();
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException)
        {
            return null; // Name nicht auflösbar / kein Weg: PJSIP nimmt dann seine Standardadresse
        }
    }

    private Timer? _networkDebounce;

    /// <summary>VPN verbunden/getrennt, WLAN gewechselt …: kurz warten, bis sich die Adressen gesetzt haben.</summary>
    private void OnNetworkChanged(object? sender, EventArgs e)
    {
        _networkDebounce?.Dispose();
        _networkDebounce = new Timer(_ => { if (_running) Post(RefreshLocalAddresses); }, null, 2000, Timeout.Infinite);
    }

    /// <summary>Konten, deren Weg zum Server sich geändert hat, neu einrichten (meldet sie auch neu an).</summary>
    private void RefreshLocalAddresses()
    {
        if (!IsRunning) return;
        foreach (var acc in _accounts.Values)
        {
            // Ein laufendes Gespräch nicht stören – nach dem nächsten Netzwerkwechsel wird erneut geprüft
            if (_calls.Values.Any(c => c.Info.AccountId == acc.Config.Id)) continue;
            try
            {
                using var cfg = BuildAccountConfig(acc.Config, out var localAddress);
                if (localAddress == acc.LocalAddress) continue;
                acc.LocalAddress = localAddress;
                acc.modify(cfg);
            }
            catch (Exception)
            {
                // Konto gerade nicht änderbar: beim nächsten Wechsel erneut versuchen
            }
        }
    }

    private AccountConfig BuildAccountConfig(SipAccountConfig a, out string? localAddress)
    {
        var transport = TransportParam(a.Transport);
        var cfg = new AccountConfig
        {
            idUri = string.IsNullOrWhiteSpace(a.DisplayName)
                ? $"sip:{a.Username}@{a.Domain}"
                : $"\"{a.DisplayName.Replace("\"", "")}\" <sip:{a.Username}@{a.Domain}>",
        };
        cfg.regConfig.registrarUri = $"sip:{a.Domain}{transport}";
        cfg.regConfig.timeoutSec = (uint)Math.Max(60, a.RegisterExpiresSeconds);
        cfg.sipConfig.authCreds.Add(new AuthCredInfo("digest", "*", a.AuthUsername, 0, a.Password));
        if (!string.IsNullOrWhiteSpace(a.Proxy))
            cfg.sipConfig.proxies.Add($"sip:{a.Proxy};lr{transport}");

        cfg.mediaConfig.srtpUse = a.Srtp switch
        {
            SrtpMode.Mandatory => pjmedia_srtp_use.PJMEDIA_SRTP_MANDATORY,
            SrtpMode.Optional => pjmedia_srtp_use.PJMEDIA_SRTP_OPTIONAL,
            _ => pjmedia_srtp_use.PJMEDIA_SRTP_DISABLED,
        };
        cfg.mediaConfig.srtpSecureSignaling = 0;

        // Sprache über dieselbe Netzwerkverbindung anbieten, über die der Server erreicht wird. Ohne das nennt
        // PJSIP die Adresse des Standard-Netzwerks – über ein VPN käme dann kein Ton an.
        localAddress = LocalAddressFor(string.IsNullOrWhiteSpace(a.Proxy) ? a.Domain : a.Proxy);
        if (localAddress is not null)
            cfg.mediaConfig.transportConfig.publicAddress = localAddress;

        // Vorerst nur IPv4: gemischte IPv4/IPv6-Angebote (z. B. durch VPN-Adapter) scheitern an reinen IPv4-Anlagen
        cfg.sipConfig.ipv6Use = pjsua_ipv6_use.PJSUA_IPV6_DISABLED;
        cfg.mediaConfig.ipv6Use = pjsua_ipv6_use.PJSUA_IPV6_DISABLED;

        // NAT-Traversal: ICE + TURN aus dem Provisioning
        cfg.natConfig.iceEnabled = _network.IceServers.Count > 0;
        cfg.natConfig.iceMaxHostCands = 4; // viele (virtuelle) Netzwerkadapter blähen sonst das SDP auf
        if (_network.IceServers.FirstOrDefault(s => s.Url.StartsWith("turn", StringComparison.OrdinalIgnoreCase)) is { } turn)
        {
            var (server, type) = ParseTurnUrl(turn.Url);
            cfg.natConfig.turnEnabled = true;
            cfg.natConfig.turnServer = server;
            cfg.natConfig.turnConnType = type;
            cfg.natConfig.turnUserName = turn.Username ?? "";
            cfg.natConfig.turnPasswordType = 0;
            cfg.natConfig.turnPassword = turn.Credential ?? "";
        }

        return cfg;
    }

    private static (string Server, pj_turn_tp_type Type) ParseTurnUrl(string url)
    {
        // turn:host:port?transport=tcp | turns:host:port
        var secure = url.StartsWith("turns:", StringComparison.OrdinalIgnoreCase);
        var rest = url[(url.IndexOf(':') + 1)..];
        var query = rest.IndexOf('?');
        var server = query >= 0 ? rest[..query] : rest;
        var type = secure ? pj_turn_tp_type.PJ_TURN_TP_TLS
                 : rest.Contains("transport=tcp", StringComparison.OrdinalIgnoreCase) ? pj_turn_tp_type.PJ_TURN_TP_TCP
                 : pj_turn_tp_type.PJ_TURN_TP_UDP;
        return (server, type);
    }

    private static string BuildTargetUri(string destination, SipAccountConfig account)
    {
        destination = destination.Trim();
        if (destination.StartsWith("sip:", StringComparison.OrdinalIgnoreCase) ||
            destination.StartsWith("sips:", StringComparison.OrdinalIgnoreCase))
            return destination;

        var target = destination.Contains('@') ? destination : $"{WhitespaceRegex().Replace(destination, "")}@{account.Domain}";
        return $"sip:{target}{TransportParam(account.Transport)}";
    }

    private static string TransportParam(SipTransport transport) => transport switch
    {
        SipTransport.Tcp => ";transport=tcp",
        SipTransport.Tls or SipTransport.Wss => ";transport=tls", // PJSIP kennt kein WSS – TLS verwenden
        _ => "",
    };

    private static string? ParseDisplayName(string uri)
    {
        var m = DisplayNameRegex().Match(uri);
        return m.Success && m.Groups[1].Value.Length > 0 ? m.Groups[1].Value : null;
    }

    /// <summary>Anruf-Parameter: nur Audio (pjsua2 bietet sonst zusätzlich Echtzeit-Text "m=text" an).</summary>
    private static CallOpParam NewCallParam(pjsip_status_code? statusCode = null)
    {
        var prm = new CallOpParam(true);
        prm.opt.textCount = 0;
        prm.opt.videoCount = 0;
        if (statusCode is { } code) prm.statusCode = code;
        return prm;
    }

    private void TryHangup(PjCall call)
    {
        try
        {
            using var prm = NewCallParam();
            call.hangup(prm);
        }
        catch (Exception) { /* Anruf bereits beendet */ }
    }

    private void RaiseRegistration(Guid accountId, RegistrationState state, string? reason) =>
        RegistrationChanged?.Invoke(this, new(accountId, state, reason));

    /// <summary>Meldet einen Zustandswechsel – pjsua2 liefert denselben Zustand oft mehrfach (z. B. INCOMING + EARLY).</summary>
    private void RaiseCall(PjCall call, CallState state)
    {
        if (call.Silent || call.LastState == state) return;
        call.LastState = state;

        switch (state)
        {
            case CallState.Incoming:
                var inCall = _calls.Values.Any(c => c != call && !c.Silent && c.LastState is not (null or CallState.Ended));
                StartTone(ring: true, waiting: inCall);
                break;
            case CallState.Ringing: StartTone(ring: false); break;
            case CallState.Connected or CallState.OnHold or CallState.Ended: StopTone(); break;
        }
        CallStateChanged?.Invoke(this, new(call.Info, state, state == CallState.Ended ? call.EndReason : null));
    }

    [GeneratedRegex(@"\s|[-/()]")]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex("^\\s*\"?([^\"<]*?)\"?\\s*<")]
    private static partial Regex DisplayNameRegex();

    // ------------------------------------------------------------------ pjsua2-Callbacks

    private sealed class PjAccount(PjsipEngine engine, SipAccountConfig config) : Account
    {
        public SipAccountConfig Config { get; set; } = config;
        /// <summary>Eigene Adresse, die diesem Konto zuletzt für die Sprache mitgegeben wurde.</summary>
        public string? LocalAddress { get; set; }

        public override void onRegState(OnRegStateParam prm)
        {
            using var info = getInfo();
            var code = (int)prm.code;
            var state = code / 100 == 2
                ? (info.regIsActive ? RegistrationState.Registered : RegistrationState.Unregistered)
                : RegistrationState.Failed;
            engine.RaiseRegistration(Config.Id, state, $"{code} {prm.reason}");
        }

        public override void onIncomingCall(OnIncomingCallParam prm)
        {
            var call = new PjCall(engine, this, prm.callId, new CallInfo(prm.callId, Config.Id, "", null, Incoming: true));
            using (var ci = call.getInfo())
                call.Info = call.Info with
                {
                    RemoteUri = ci.remoteUri,
                    RemoteName = ParseDisplayName(ci.remoteUri),
                    CalledNumber = SipText.CalledNumber(prm.rdata.wholeMsg, Config.Username),
                };

            engine._calls[prm.callId] = call;
            if (SipText.RejectedByDnd(engine.DoNotDisturb, engine.DndExternalOnly, engine.InternalMaxDigits, call.Info.RemoteUri))
            {
                // Nicht stören: "besetzt" melden, weder klingeln noch die Oberfläche behelligen
                call.Silent = true;
                using var busy = NewCallParam(pjsip_status_code.PJSIP_SC_BUSY_HERE);
                call.hangup(busy);
                engine.IncomingRejected?.Invoke(engine, call.Info);
                return;
            }

            using var ringing = NewCallParam(pjsip_status_code.PJSIP_SC_RINGING);
            call.answer(ringing);
            engine.RaiseCall(call, CallState.Incoming);
        }
    }

    private sealed class PjCall(PjsipEngine engine, PjAccount account, int callId, CallInfo info) : Call(account, callId)
    {
        public CallInfo Info { get; set; } = info;
        public CallState? LastState { get; set; }
        public string? EndReason { get; private set; }
        /// <summary>Still abgewiesener Anruf: keine Ereignisse, keine Töne.</summary>
        public bool Silent { get; set; }

        public override void onCallState(OnCallStateParam prm)
        {
            using var ci = getInfo();
            var state = ci.state switch
            {
                pjsip_inv_state.PJSIP_INV_STATE_CALLING => CallState.Calling,
                pjsip_inv_state.PJSIP_INV_STATE_INCOMING => CallState.Incoming,
                pjsip_inv_state.PJSIP_INV_STATE_EARLY => Info.Incoming ? CallState.Incoming : CallState.Ringing,
                pjsip_inv_state.PJSIP_INV_STATE_CONNECTING => CallState.Connected,
                pjsip_inv_state.PJSIP_INV_STATE_CONFIRMED => CallState.Connected,
                pjsip_inv_state.PJSIP_INV_STATE_DISCONNECTED => CallState.Ended,
                _ => (CallState?)null,
            };
            if (state is null) return;

            if (Info.RemoteName is null && ParseDisplayName(ci.remoteUri) is { } name)
                Info = Info with { RemoteName = name };

            if (state == CallState.Ended)
            {
                // Nur Fehler melden – normales Auflegen (200) und Abbruch durch uns (487) brauchen keinen Grund
                var code = (int)ci.lastStatusCode;
                if (code is not (200 or 487) && !string.IsNullOrEmpty(ci.lastReason))
                    EndReason = code >= 300 ? $"{code} {ci.lastReason}" : ci.lastReason;
                engine._calls.Remove(Info.CallId);
                engine.Post(Dispose); // Call-Objekt nicht innerhalb seines eigenen Callbacks freigeben
            }

            engine.RaiseCall(this, state.Value);
        }

        /// <summary>Übergabe geglückt: die Gegenstelle spricht jetzt mit dem Ziel, dieses Gespräch hier beenden.</summary>
        public override void onCallTransferStatus(OnCallTransferStatusParam prm)
        {
            if (prm.finalNotify && (int)prm.statusCode / 100 == 2) engine.TryHangup(this);
        }

        public override void onCallMediaState(OnCallMediaStateParam prm)
        {
            using var ci = getInfo();
            var adm = engine._endpoint!.audDevManager();

            for (var i = 0; i < ci.media.Count; i++)
            {
                var media = ci.media[i];
                if (media.type != pjmedia_type.PJMEDIA_TYPE_AUDIO) continue;

                if (media.status is pjsua_call_media_status.PJSUA_CALL_MEDIA_ACTIVE
                                 or pjsua_call_media_status.PJSUA_CALL_MEDIA_REMOTE_HOLD)
                {
                    engine.StopTone(); // Gegenstelle liefert Ton (auch vor dem Abheben: Freizeichen/Ansage vom Netz)
                    using var audio = getAudioMedia(i);
                    adm.getCaptureDevMedia().startTransmit(audio);
                    audio.startTransmit(adm.getPlaybackDevMedia());
                    adm.getCaptureDevMedia().adjustTxLevel(engine._muted ? 0f : 1f);
                }

                var state = media.status == pjsua_call_media_status.PJSUA_CALL_MEDIA_LOCAL_HOLD
                    ? CallState.OnHold
                    : CallState.Connected;
                if (ci.state == pjsip_inv_state.PJSIP_INV_STATE_CONFIRMED)
                    engine.RaiseCall(this, state);
            }
        }
    }
}
#endif
