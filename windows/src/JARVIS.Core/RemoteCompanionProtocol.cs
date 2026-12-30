using System.Security.Cryptography;
using System.Text;

namespace JARVIS.Core;

public sealed record HttpRequestHead(
    string Method,
    string Path,
    Dictionary<string, string> Query,
    Dictionary<string, string> Headers);

public enum TelegramCommandKind { Directive, Pair, Status, Screen, Stop, Approve, Deny, Workflows, Telemetry }

public sealed record TelegramParsedCommand(TelegramCommandKind Kind, string Argument);

/// <summary>
/// Pure protocol helpers for the opt-in Remote Phone Companion (Stark Mobile Web PWA &amp; Telegram Bot):
/// CSPRNG PIN/token generation, constant-time auth comparison, PCM16/Float32 WAV decoder,
/// lightweight HTTP header parser, Telegram command parser, and zero-CDN embedded mobile PWA UI.
/// </summary>
public static class RemoteCompanionProtocol
{
    public static string GeneratePairingPin() =>
        RandomNumberGenerator.GetInt32(100000, 1000000).ToString();

    public static string GenerateAuthToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public static bool ConstantTimeEquals(string? a, string? b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
        var ba = Encoding.UTF8.GetBytes(a);
        var bb = Encoding.UTF8.GetBytes(b);
        return ba.Length == bb.Length && CryptographicOperations.FixedTimeEquals(ba, bb);
    }

    public static HttpRequestHead? ParseHttpRequestHead(string headerBlock)
    {
        if (string.IsNullOrWhiteSpace(headerBlock)) return null;
        var lines = headerBlock.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) return null;
        var reqParts = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (reqParts.Length < 2) return null;

        var method = reqParts[0].ToUpperInvariant();
        var rawTarget = reqParts[1];
        var qIdx = rawTarget.IndexOf('?');
        var path = qIdx >= 0 ? rawTarget[..qIdx] : rawTarget;
        var query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (qIdx >= 0 && qIdx + 1 < rawTarget.Length)
        {
            foreach (var pair in rawTarget[(qIdx + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = pair.IndexOf('=');
                if (eq > 0)
                    query[Uri.UnescapeDataString(pair[..eq])] = Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' '));
            }
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < lines.Length; i++)
        {
            var colon = lines[i].IndexOf(':');
            if (colon <= 0) continue;
            headers[lines[i][..colon].Trim()] = lines[i][(colon + 1)..].Trim();
        }
        return new HttpRequestHead(method, path, query, headers);
    }

    public static TelegramParsedCommand ParseTelegramCommand(string? rawText)
    {
        var text = (rawText ?? "").Trim();
        if (text.Length == 0) return new TelegramParsedCommand(TelegramCommandKind.Status, "");
        if (!text.StartsWith('/'))
            return new TelegramParsedCommand(TelegramCommandKind.Directive, text);

        var sp = text.IndexOf(' ');
        var cmd = (sp > 0 ? text[..sp] : text).ToLowerInvariant();
        var arg = sp > 0 ? text[(sp + 1)..].Trim() : "";
        var at = cmd.IndexOf('@');
        if (at > 0) cmd = cmd[..at];

        return cmd switch
        {
            "/pair" or "/start" => new TelegramParsedCommand(TelegramCommandKind.Pair, arg),
            "/status" => new TelegramParsedCommand(TelegramCommandKind.Status, arg),
            "/screen" or "/screenshot" => new TelegramParsedCommand(TelegramCommandKind.Screen, arg),
            "/stop" or "/halt" => new TelegramParsedCommand(TelegramCommandKind.Stop, arg),
            "/approve" or "/yes" => new TelegramParsedCommand(TelegramCommandKind.Approve, arg),
            "/deny" or "/no" => new TelegramParsedCommand(TelegramCommandKind.Deny, arg),
            "/workflows" => new TelegramParsedCommand(TelegramCommandKind.Workflows, arg),
            "/telemetry" or "/sys" => new TelegramParsedCommand(TelegramCommandKind.Telemetry, arg),
            _ => new TelegramParsedCommand(TelegramCommandKind.Directive, text),
        };
    }

    /// <summary>
    /// Decodes a RIFF/WAVE payload (PCM 16-bit or IEEE Float32) into 16 kHz mono float samples for Parakeet v3.
    /// </summary>
    public static bool TryDecodeWavPcm16k(byte[] wavBytes, out float[] pcm16k)
    {
        pcm16k = Array.Empty<float>();
        if (wavBytes is null || wavBytes.Length < 44) return false;
        if (Encoding.ASCII.GetString(wavBytes, 0, 4) != "RIFF" || Encoding.ASCII.GetString(wavBytes, 8, 4) != "WAVE")
            return false;

        int pos = 12;
        ushort audioFormat = 0, channels = 0, bitsPerSample = 0;
        int sampleRate = 0;
        int dataOffset = -1, dataLen = 0;

        while (pos + 8 <= wavBytes.Length)
        {
            var chunkId = Encoding.ASCII.GetString(wavBytes, pos, 4);
            var chunkSize = BitConverter.ToInt32(wavBytes, pos + 4);
            if (chunkSize < 0 || pos + 8 + chunkSize > wavBytes.Length) break;
            var body = pos + 8;

            if (chunkId == "fmt " && chunkSize >= 16)
            {
                audioFormat = BitConverter.ToUInt16(wavBytes, body);
                channels = BitConverter.ToUInt16(wavBytes, body + 2);
                sampleRate = BitConverter.ToInt32(wavBytes, body + 4);
                bitsPerSample = BitConverter.ToUInt16(wavBytes, body + 14);
            }
            else if (chunkId == "data")
            {
                dataOffset = body;
                dataLen = chunkSize;
                break;
            }
            pos = body + chunkSize + (chunkSize % 2);
        }

        if (dataOffset < 0 || dataLen <= 0 || channels == 0 || sampleRate <= 0) return false;
        SampleKind kind;
        if (audioFormat == 1 && bitsPerSample == 16) kind = SampleKind.Int16;
        else if (audioFormat == 3 && bitsPerSample == 32) kind = SampleKind.Float32;
        else return false;

        var mono = new List<float>(dataLen / Math.Max(2, channels * 2));
        AudioMath.AppendMono(wavBytes.AsSpan(dataOffset, dataLen), kind, channels, mono);
        if (mono.Count == 0) return false;
        pcm16k = sampleRate == AudioMath.SpeechRate
            ? mono.ToArray()
            : AudioMath.Resample(mono, sampleRate, AudioMath.SpeechRate);
        return pcm16k.Length > 0;
    }

    /// <summary>Web App Manifest served at <c>/manifest.json</c> for home-screen PWA install.</summary>
    public static string BuildManifestJson() => """
    {
      "name": "J.A.R.V.I.S Companion",
      "short_name": "J.A.R.V.I.S",
      "description": "Stark Mobile Companion for J.A.R.V.I.S PC Assistant",
      "start_url": "/",
      "display": "standalone",
      "orientation": "portrait",
      "background_color": "#050b14",
      "theme_color": "#050b14",
      "icons": [
        {
          "src": "/icon.svg",
          "sizes": "any",
          "type": "image/svg+xml",
          "purpose": "any maskable"
        }
      ]
    }
    """;

    /// <summary>Arc-Reactor SVG app icon served at <c>/icon.svg</c>.</summary>
    public static string BuildIconSvg() => """
    <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 512 512">
      <defs>
        <radialGradient id="bg" cx="50%" cy="45%" r="65%">
          <stop offset="0%" stop-color="#0d2a45"/>
          <stop offset="100%" stop-color="#050b14"/>
        </radialGradient>
        <radialGradient id="core" cx="50%" cy="50%" r="50%">
          <stop offset="0%" stop-color="#e8ffff"/>
          <stop offset="55%" stop-color="#1aebff"/>
          <stop offset="100%" stop-color="#04597a" stop-opacity="0"/>
        </radialGradient>
      </defs>
      <rect width="512" height="512" rx="112" fill="url(#bg)"/>
      <circle cx="256" cy="256" r="176" fill="none" stroke="#1aebff" stroke-width="10" stroke-opacity="0.35"/>
      <circle cx="256" cy="256" r="142" fill="none" stroke="#1aebff" stroke-width="14" stroke-dasharray="48 24" stroke-linecap="round"/>
      <circle cx="256" cy="256" r="98" fill="none" stroke="#2ce59b" stroke-width="8" stroke-opacity="0.75"/>
      <circle cx="256" cy="256" r="72" fill="url(#core)"/>
      <circle cx="256" cy="256" r="28" fill="#ffffff"/>
    </svg>
    """;

    /// <summary>Zero-CDN self-contained bilingual (EN + UA) Stark Mobile Web PWA served by <c>RemoteWebServer</c>.</summary>
    public static string BuildMobileHtml(string? lang = "en")
    {
        var initialLang = string.Equals(lang, "uk", StringComparison.OrdinalIgnoreCase)
            || (lang?.StartsWith("uk", StringComparison.OrdinalIgnoreCase) == true)
            ? "uk"
            : "en";

        return """
    <!DOCTYPE html>
    <html lang="__INIT_LANG__">
    <head>
    <meta charset="utf-8">
    <meta name="viewport" content="width=device-width,initial-scale=1,maximum-scale=1,user-scalable=no">
    <meta name="theme-color" content="#050b14">
    <meta name="apple-mobile-web-app-capable" content="yes">
    <meta name="apple-mobile-web-app-status-bar-style" content="black-translucent">
    <link rel="manifest" href="/manifest.json">
    <link rel="icon" href="/icon.svg" type="image/svg+xml">
    <title>J.A.R.V.I.S Mobile</title>
    <style>
      :root{--bg:#050b14;--card:rgba(12,24,42,.84);--line:rgba(0,229,255,.32);--cyan:#1aebff;--good:#2ce59b;--warn:#ffb020;--err:#ff4d6d;--ink:#fff;--soft:#a8cce4}
      *{box-sizing:border-box;font-family:-apple-system,BlinkMacSystemFont,"Segoe UI",Roboto,sans-serif}
      body{margin:0;padding:14px;background:radial-gradient(circle at top,#0d2238,#050b14 68%);color:var(--ink);min-height:100vh}
      .wrap{max-width:480px;margin:0 auto}
      .hdr{display:flex;justify-content:space-between;align-items:center;margin-bottom:12px;gap:8px}
      .brand{font-family:ui-monospace,Consolas,monospace;font-weight:800;letter-spacing:3px;color:var(--cyan);font-size:18px}
      .hdr-r{display:flex;align-items:center;gap:6px}
      .pill{font-family:ui-monospace,Consolas,monospace;font-size:11px;padding:4px 10px;border-radius:999px;border:1px solid var(--line);color:var(--good)}
      .langbtn{font-family:ui-monospace,Consolas,monospace;font-size:11px;padding:4px 9px;border-radius:999px;border:1px solid var(--line);background:#071324;color:var(--cyan);cursor:pointer}
      .card{background:var(--card);border:1px solid var(--line);border-radius:14px;padding:13px;margin-bottom:11px;backdrop-filter:blur(16px)}
      .mono{font-family:ui-monospace,Consolas,monospace;font-size:11px;color:var(--soft)}
      input,button{border-radius:10px;border:1px solid var(--line);background:#071324;color:#fff;font-size:14px;padding:10px 12px}
      input{width:100%;margin-bottom:8px}
      button{cursor:pointer;background:rgba(9,62,88,.82);font-weight:600;transition:transform .08s ease,border-color .15s ease}
      button:active{transform:scale(.97)}
      .row{display:flex;gap:7px;flex-wrap:wrap}
      .row button{flex:1;min-width:84px}
      .qgrid{display:grid;grid-template-columns:repeat(4,1fr);gap:6px}
      .qgrid button{font-size:12px;padding:9px 6px;min-width:0}
      .mic{width:100%;padding:15px;font-size:16px;border:2px solid var(--cyan);border-radius:14px;background:linear-gradient(135deg,#07334b,#0b506c);box-shadow:0 0 20px rgba(26,235,255,.2)}
      .mic.rec{background:linear-gradient(135deg,#4f121f,#8f1d32);border-color:var(--err)}
      .intercom{width:100%;padding:13px;font-size:15px;border:1.5px solid var(--good);border-radius:14px;background:linear-gradient(135deg,#062b26,#0b4d40);margin-top:8px}
      .intercom.live{background:linear-gradient(135deg,#4c1220,#8c1b34);border-color:var(--err)}
      .warn{border-color:var(--warn);background:rgba(50,32,6,.85)}
      .hint{font-size:12px;line-height:1.4;color:#cbe5f7;background:rgba(7,19,36,.75);border:1px solid rgba(255,176,32,.35);border-radius:10px;padding:9px 11px;margin-top:8px}
      img.shot{width:100%;border-radius:10px;border:1px solid var(--line);margin-top:8px;display:none}
      .chip{font-size:12px;padding:7px 11px;border-radius:8px;margin:2px}
      .hidden{display:none}
      .feed{font-size:13px;line-height:1.45;white-space:pre-wrap;color:#e6f6ff}
    </style>
    </head>
    <body>
    <div class="wrap">
      <div class="hdr">
        <div class="brand">J.A.R.V.I.S</div>
        <div class="hdr-r">
          <button id="langBtn" class="langbtn" onclick="toggleLang()">__INIT_LANG_BTN__</button>
          <div id="pill" class="pill">OFFLINE</div>
        </div>
      </div>

      <div id="pairView" class="card">
        <div id="pairTitle" class="mono" style="margin-bottom:8px"></div>
        <input id="pinIn" type="tel" inputmode="numeric" maxlength="6" placeholder="000000" onkeydown="if(event.key==='Enter')doPair()">
        <button id="pairBtn" style="width:100%" onclick="doPair()"></button>
        <div id="pairErr" class="mono" style="color:var(--err);margin-top:8px"></div>
      </div>

      <div id="appView" class="hidden">
        <div class="card">
          <div id="tel" class="mono"></div>
          <div id="status" class="feed" style="margin-top:6px"></div>
        </div>

        <div id="confirmCard" class="card warn hidden">
          <div id="confirmHdr" class="mono" style="color:#ffb020;margin-bottom:6px"></div>
          <div id="qText" class="feed" style="margin-bottom:10px"></div>
          <div class="row">
            <button id="approveBtn" onclick="doConfirm(true)" style="border-color:var(--good)"></button>
            <button id="denyBtn" onclick="doConfirm(false)" style="border-color:var(--err)"></button>
          </div>
        </div>

        <div class="card">
          <button id="micBtn" class="mic" onclick="toggleMic()"></button>
          <button id="intercomBtn" class="intercom" onclick="toggleIntercom()"></button>
          <div id="camRow" class="row hidden" style="margin-top:8px">
            <button id="icCamBtn" onclick="toggleIntercomCam()"></button>
            <button id="icFlipBtn" onclick="flipIntercomCam()"></button>
            <button id="icSnapBtn" onclick="snapAndAsk()" style="border-color:var(--cyan)"></button>
          </div>
          <video id="icCam" playsinline muted autoplay style="display:none;width:100%;border-radius:10px;margin-top:8px;border:1px solid var(--line)"></video>
          <canvas id="icCanvas" style="display:none"></canvas>
          <div id="secureHint" class="hint hidden"></div>
          <div class="row" style="margin-top:10px">
            <input id="cmdIn" style="margin:0;flex:2" onkeydown="if(event.key==='Enter')sendCmd()">
            <button id="sendBtn" onclick="sendCmd()" style="flex:0 0 78px"></button>
          </div>
          <div class="row" style="margin-top:8px">
            <button id="shotBtn" onclick="loadShot()"></button>
            <button id="liveScreenBtn" onclick="toggleLivePcScreen()"></button>
            <button id="dropBtn" onclick="pickDropFile()" style="border-color:var(--cyan)"></button>
            <button id="stopBtn" onclick="sendStop()" style="border-color:var(--err)"></button>
          </div>
          <audio id="icPlayer" playsinline preload="none" style="display:none"></audio>
          <input id="fileIn" type="file" class="hidden" onchange="uploadDropFile(this)">
          <img id="shotImg" class="shot" alt="PC Screenshot">
        </div>

        <div class="card">
          <div id="quickHdr" class="mono" style="margin-bottom:8px"></div>
          <div class="qgrid">
            <button id="qVolDown" onclick="quickAct('vol_down')"></button>
            <button id="qVolUp" onclick="quickAct('vol_up')"></button>
            <button id="qMute" onclick="quickAct('vol_mute')"></button>
            <button id="qMedia" onclick="quickAct('media_toggle')"></button>
            <button id="qUndo" onclick="quickAct('undo_last')"></button>
            <button id="qSubs" onclick="quickAct('subtitles_toggle')"></button>
            <button id="qMeet" onclick="quickAct('meeting_toggle')" style="grid-column:span 2"></button>
          </div>
        </div>

        <div id="wfCard" class="card hidden">
          <div id="wfHdr" class="mono" style="margin-bottom:6px"></div>
          <div id="wfList" class="row"></div>
        </div>

        <div class="card">
          <div id="replyHdr" class="mono" style="margin-bottom:6px"></div>
          <div id="missions" class="mono" style="color:var(--cyan);margin-bottom:6px"></div>
          <div id="reply" class="feed"></div>
        </div>
      </div>
    </div>
    <script>
    const I18N={
      en:{
        offline:'OFFLINE',online:'ONLINE',syncing:'SYNCING',
        pairTitle:'PAIRING // ENTER 6-DIGIT PIN FROM PC',pairBtn:'Connect to PC',pairErr:'Invalid or expired PIN',pairNet:'Cannot reach PC.',
        connecting:'Connecting...',ready:'Ready.',idle:'Idle',
        confirmHdr:'CONFIRMATION REQUIRED',approve:'Approve',deny:'Deny',
        micIdle:'Tap to Speak (PC Parakeet)',micRec:'Listening... Tap to Send',micBusy:'Transcribing...',
        intercomIdle:'Stark Intercom (Live Voice Call)',intercomLive:'Intercom Live — Tap to Hang Up',intercomWait:'Connecting Intercom...',
        camOff:'Cam On',camOn:'Cam Off',camFlip:'Flip Cam',snapAsk:'Snap & Ask',camErr:'Camera unavailable.',
        intercomUnavail:'Stark Intercom requires Tailscale HTTPS or is not enabled on PC yet.',
        httpHint:'Browser microphone is blocked on plain HTTP LAN. For live voice calls, enable Tailscale Serve HTTPS (Settings → 06 Connectors) — or tap here to dictate instantly with your phone keyboard mic.',
        cmdPh:'Type or dictate command for PC...',send:'Send',shot:'Screenshot',liveScreenOff:'📺 Live PC',liveScreenOn:'🔴 Live PC',drop:'Photo / File Drop',stop:'Stop',
        quickHdr:'QUICK CONTROLS',volDown:'Vol −',volUp:'Vol +',mute:'Mute',media:'Play/Pause',undo:'Undo Last',subs:'Subtitles',meet:'Meeting Start/Stop',
        wfHdr:'SAVED WORKFLOWS',replyHdr:'LATEST REPLY & MISSIONS',noReplies:'(no replies yet)',
        shotBlocked:'Screenshot blocked (sensitive app or unavailable).',netErr:'Connection error with PC.',
        heard:'Heard: ',uploading:'Uploading to PC...',uploaded:'Sent to PC: ',tooBig:'File exceeds 50 MB limit.',
        quickSent:'Quick action sent.'
      },
      uk:{
        offline:'ОФЛАЙН',online:'ОНЛАЙН',syncing:'СИНХР.',
        pairTitle:'ПІДКЛЮЧЕННЯ // ВВЕДІТЬ 6-ЗНАЧНИЙ PIN З ПК',pairBtn:'Підключитися до ПК',pairErr:'Невірний або прострочений PIN',pairNet:'Немає звʼязку з ПК.',
        connecting:'Підключення...',ready:'Готово.',idle:'Очікування',
        confirmHdr:'ПОТРІБНЕ ПІДТВЕРДЖЕННЯ',approve:'Дозволити',deny:'Відхилити',
        micIdle:'Натисніть, щоб сказати (Parakeet ПК)',micRec:'Слухаю... Натисніть для відправки',micBusy:'Розпізнавання...',
        intercomIdle:'Stark Intercom (Голосовий дзвінок)',intercomLive:'Intercom активний — Завершити',intercomWait:'Підключення Intercom...',
        camOff:'Камера',camOn:'Вимк. кам.',camFlip:'Повернути',snapAsk:'Знімок + Запит',camErr:'Камера недоступна.',
        intercomUnavail:'Stark Intercom потребує Tailscale HTTPS або ще не активований на ПК.',
        httpHint:'Браузер блокує мікрофон по звичайному HTTP у LAN. Для живого дзвінка увімкніть Tailscale Serve HTTPS (Налаштування → 06) — або натисніть тут для миттєвого диктування клавіатурою телефону.',
        cmdPh:'Введіть або продиктуйте команду...',send:'Надіслати',shot:'Скріншот',liveScreenOff:'📺 Екран Live',liveScreenOn:'🔴 Екран Live',drop:'Фото / Файл на ПК',stop:'Стоп',
        quickHdr:'ШВИДКЕ КЕРУВАННЯ',volDown:'Гучн. −',volUp:'Гучн. +',mute:'Тиша',media:'Пауза/Пуск',undo:'Скасувати',subs:'Субтитри',meet:'Зустріч Старт/Стоп',
        wfHdr:'ЗБЕРЕЖЕНІ СЦЕНАРІЇ',replyHdr:'ОСТАННЯ ВІДПОВІДЬ ТА МІСІЇ',noReplies:'(відповідей ще немає)',
        shotBlocked:'Скріншот заблоковано (захищена програма або недоступно).',netErr:'Помилка зʼєднання з ПК.',
        heard:'Почуто: ',uploading:'Надсилання на ПК...',uploaded:'Надіслано на ПК: ',tooBig:'Файл перевищує ліміт 50 МБ.',
        quickSent:'Швидку дію виконано.'
      }
    };
    let lang='__INIT_LANG__',manualLang=false;
    let token=localStorage.getItem('jarvis_token')||'';
    let pollTimer=null,pollInFlight=false,lastShotUrl=null,liveScreenOn=false,liveScreenTimer=null,liveScreenInFlight=false;
    let audioCtx=null,stream=null,proc=null,chunks=[],recording=false;
    let icWs=null,icCtx=null,icStream=null,icProc=null,icActive=false,icAudioMime='audio/mpeg',icAudioUrl=null;
    let icCamStream=null,icCamOn=false,icFacing='environment',icFrameTimer=null;

    function t(k){return (I18N[lang]||I18N.en)[k]||I18N.en[k]||k;}
    function applyLocale(){
      document.documentElement.lang=lang;
      document.getElementById('langBtn').textContent=lang==='uk'?'UA':'EN';
      document.getElementById('pairTitle').textContent=t('pairTitle');
      document.getElementById('pairBtn').textContent=t('pairBtn');
      document.getElementById('confirmHdr').textContent=t('confirmHdr');
      document.getElementById('approveBtn').textContent=t('approve');
      document.getElementById('denyBtn').textContent=t('deny');
      document.getElementById('micBtn').textContent=recording?t('micRec'):t('micIdle');
      document.getElementById('intercomBtn').textContent=icActive?t('intercomLive'):t('intercomIdle');
      const cb=document.getElementById('icCamBtn');if(cb)cb.textContent=icCamOn?t('camOn'):t('camOff');
      const fb=document.getElementById('icFlipBtn');if(fb)fb.textContent=t('camFlip');
      const sb=document.getElementById('icSnapBtn');if(sb)sb.textContent=t('snapAsk');
      document.getElementById('cmdIn').placeholder=t('cmdPh');
      document.getElementById('sendBtn').textContent=t('send');
      document.getElementById('shotBtn').textContent=t('shot');
      const lsb=document.getElementById('liveScreenBtn');if(lsb){lsb.textContent=liveScreenOn?t('liveScreenOn'):t('liveScreenOff');lsb.style.borderColor=liveScreenOn?'var(--err)':'';}
      document.getElementById('dropBtn').textContent=t('drop');
      document.getElementById('stopBtn').textContent=t('stop');
      document.getElementById('quickHdr').textContent=t('quickHdr');
      document.getElementById('qVolDown').textContent=t('volDown');
      document.getElementById('qVolUp').textContent=t('volUp');
      document.getElementById('qMute').textContent=t('mute');
      document.getElementById('qMedia').textContent=t('media');
      document.getElementById('qUndo').textContent=t('undo');
      document.getElementById('qSubs').textContent=t('subs');
      document.getElementById('qMeet').textContent=t('meet');
      document.getElementById('wfHdr').textContent=t('wfHdr');
      document.getElementById('replyHdr').textContent=t('replyHdr');
      const sh=document.getElementById('secureHint');
      if(!window.isSecureContext){
        sh.classList.remove('hidden');
        sh.textContent=t('httpHint');
        sh.onclick=()=>focusDictation();
      }else{
        sh.classList.add('hidden');
      }
    }
    function toggleLang(){manualLang=true;lang=lang==='uk'?'en':'uk';applyLocale();}
    function focusDictation(){const inp=document.getElementById('cmdIn');inp.focus();inp.scrollIntoView({behavior:'smooth',block:'center'});}
    function setStatus(msg){document.getElementById('status').textContent=msg;}
    function hdrs(ct='application/json'){return {'Content-Type':ct,'X-Jarvis-Token':token};}

    async function post(url,body){
      try{
        const r=await fetch(url,{method:'POST',headers:hdrs(),body:JSON.stringify(body)});
        if(r.status===401){resetAuth();return null;}
        return await r.json();
      }catch{
        setStatus(t('netErr'));
        return null;
      }
    }

    function stopPolling(){if(pollTimer){clearTimeout(pollTimer);pollTimer=null;}}
    function schedulePoll(){stopPolling();if(token)pollTimer=setTimeout(poll,2500);}
    function clearShotBlob(){
      if(lastShotUrl){try{URL.revokeObjectURL(lastShotUrl);}catch{}lastShotUrl=null;}
      const img=document.getElementById('shotImg');
      if(img){img.removeAttribute('src');img.style.display='none';}
    }
    function stopLivePcScreen(){
      liveScreenOn=false;
      if(liveScreenTimer){clearTimeout(liveScreenTimer);liveScreenTimer=null;}
      const lsb=document.getElementById('liveScreenBtn');
      if(lsb){lsb.textContent=t('liveScreenOff');lsb.style.borderColor='';}
    }
    function scheduleNextPcScreen(delayMs){
      if(liveScreenTimer){clearTimeout(liveScreenTimer);liveScreenTimer=null;}
      if(!liveScreenOn||document.hidden)return;
      liveScreenTimer=setTimeout(async()=>{
        liveScreenTimer=null;
        if(!liveScreenOn||document.hidden)return;
        if(!liveScreenInFlight){
          liveScreenInFlight=true;
          try{await loadShot();}finally{liveScreenInFlight=false;}
        }
        scheduleNextPcScreen(650);
      },delayMs);
    }
    function toggleLivePcScreen(){
      if(liveScreenOn){stopLivePcScreen();return;}
      liveScreenOn=true;
      const lsb=document.getElementById('liveScreenBtn');
      if(lsb){lsb.textContent=t('liveScreenOn');lsb.style.borderColor='var(--err)';}
      loadShot().finally(()=>scheduleNextPcScreen(650));
    }
    document.addEventListener('visibilitychange',()=>{
      if(document.hidden){if(liveScreenTimer){clearTimeout(liveScreenTimer);liveScreenTimer=null;}}
      else if(liveScreenOn){scheduleNextPcScreen(120);}
    });

    function resetAuth(){
      stopPolling();
      stopIntercom();
      clearShotBlob();
      token='';
      localStorage.removeItem('jarvis_token');
      document.getElementById('pill').textContent=t('offline');
      document.getElementById('pairView').classList.remove('hidden');
      document.getElementById('appView').classList.add('hidden');
    }

    async function doPair(autoPin){
      const pin=(autoPin||document.getElementById('pinIn').value||'').trim();
      if(!pin)return;
      document.getElementById('pairErr').textContent='';
      try{
        const r=await fetch('/api/pair',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({pin})});
        const d=await r.json();
        if(d.ok&&d.token){
          token=d.token;
          localStorage.setItem('jarvis_token',token);
          if(location.search)try{history.replaceState({}, '', '/');}catch{}
          startApp();
        }else{
          document.getElementById('pairErr').textContent=d.error||t('pairErr');
        }
      }catch{
        document.getElementById('pairErr').textContent=t('pairNet');
      }
    }

    function startApp(){
      document.getElementById('pairView').classList.add('hidden');
      document.getElementById('appView').classList.remove('hidden');
      document.getElementById('tel').textContent=t('connecting');
      setStatus(t('ready'));
      stopPolling();
      poll();
    }

    async function poll(){
      if(!token||pollInFlight)return;
      pollInFlight=true;
      try{
        const r=await fetch('/api/status',{headers:{'X-Jarvis-Token':token}});
        if(r.status===401){resetAuth();return;}
        const s=await r.json();
        if(!manualLang&&s.lang&&(s.lang==='uk'||s.lang==='en')&&s.lang!==lang){lang=s.lang;applyLocale();}
        document.getElementById('pill').textContent=s.brainReady?t('online'):t('syncing');
        document.getElementById('tel').textContent=s.telemetry||'';
        setStatus(s.status||t('idle'));
        document.getElementById('reply').textContent=s.latestAnswer||t('noReplies');
        document.getElementById('missions').textContent=(s.missions||[]).join(' | ');
        const cc=document.getElementById('confirmCard');
        if(s.pendingQuestion){cc.classList.remove('hidden');document.getElementById('qText').textContent=s.pendingQuestion;}else cc.classList.add('hidden');
        const wfs=s.workflows||[];const wc=document.getElementById('wfCard');
        if(wfs.length){
          wc.classList.remove('hidden');
          const wl=document.getElementById('wfList');wl.innerHTML='';
          wfs.forEach(w=>{const b=document.createElement('button');b.className='chip';b.textContent=w;b.onclick=()=>post('/api/workflow',{name:w});wl.appendChild(b);});
        }else wc.classList.add('hidden');
      }catch{
        document.getElementById('pill').textContent=t('offline');
      }finally{
        pollInFlight=false;
        schedulePoll();
      }
    }

    async function sendCmd(){
      const inp=document.getElementById('cmdIn');
      const txt=inp.value.trim();if(!txt)return;
      inp.value='';
      await post('/api/command',{text:txt});
      poll();
    }
    async function sendStop(){await post('/api/stop',{});poll();}
    async function doConfirm(yes){await post('/api/confirm',{yes});poll();}
    async function quickAct(action){
      const d=await post('/api/quick',{action});
      if(d&&d.ok)setStatus(d.message||t('quickSent'));
      poll();
    }

    async function loadShot(){
      const img=document.getElementById('shotImg');
      try{
        const r=await fetch('/api/screenshot?t='+Date.now(),{headers:{'X-Jarvis-Token':token}});
        if(r.status===401){resetAuth();return;}
        if(!r.ok){setStatus(t('shotBlocked'));return;}
        const blob=await r.blob();
        if(lastShotUrl){try{URL.revokeObjectURL(lastShotUrl);}catch{}}
        lastShotUrl=URL.createObjectURL(blob);
        img.src=lastShotUrl;
        img.style.display='block';
      }catch{
        setStatus(t('netErr'));
      }
    }

    function pickDropFile(){document.getElementById('fileIn').click();}
    async function uploadDropFile(input){
      const file=input.files&&input.files[0];
      input.value='';
      if(!file)return;
      if(file.size>50*1024*1024){setStatus(t('tooBig'));return;}
      setStatus(t('uploading'));
      try{
        const r=await fetch('/api/upload',{
          method:'POST',
          headers:{
            'Content-Type':file.type||'application/octet-stream',
            'X-Jarvis-Token':token,
            'X-Jarvis-Filename':encodeURIComponent(file.name||'drop.bin')
          },
          body:file
        });
        if(r.status===401){resetAuth();return;}
        const d=await r.json();
        setStatus(d.ok?(t('uploaded')+(d.fileName||file.name)):(d.error||t('netErr')));
      }catch{
        setStatus(t('netErr'));
      }
    }

    function encodeWav(samples,rate){
      const buf=new ArrayBuffer(44+samples.length*2),v=new DataView(buf);
      const w=(o,s)=>{for(let i=0;i<s.length;i++)v.setUint8(o+i,s.charCodeAt(i));};
      w(0,'RIFF');v.setUint32(4,36+samples.length*2,true);w(8,'WAVE');w(12,'fmt ');
      v.setUint32(16,16,true);v.setUint16(20,1,true);v.setUint16(22,1,true);v.setUint32(24,rate,true);
      v.setUint32(28,rate*2,true);v.setUint16(32,2,true);v.setUint16(34,16,true);w(36,'data');v.setUint32(40,samples.length*2,true);
      for(let i=0;i<samples.length;i++){const s=Math.max(-1,Math.min(1,samples[i]));v.setInt16(44+i*2,s<0?s*0x8000:s*0x7fff,true);}
      return buf;
    }

    async function toggleMic(){
      const btn=document.getElementById('micBtn');
      if(!window.isSecureContext||!navigator.mediaDevices||!navigator.mediaDevices.getUserMedia){
        setStatus(t('httpHint'));
        focusDictation();
        return;
      }
      if(!recording){
        try{
          stream=await navigator.mediaDevices.getUserMedia({audio:true});
          audioCtx=new (window.AudioContext||window.webkitAudioContext)();
          const src=audioCtx.createMediaStreamSource(stream);
          proc=audioCtx.createScriptProcessor(4096,1,1);chunks=[];
          proc.onaudioprocess=e=>{chunks.push(new Float32Array(e.inputBuffer.getChannelData(0)));};
          src.connect(proc);proc.connect(audioCtx.destination);
          recording=true;btn.classList.add('rec');btn.textContent=t('micRec');
        }catch{setStatus(t('httpHint'));}
      }else{
        recording=false;btn.classList.remove('rec');btn.textContent=t('micBusy');
        try{
          const rate=audioCtx.sampleRate;
          proc.disconnect();stream.getTracks().forEach(tr=>tr.stop());await audioCtx.close();
          let len=0;chunks.forEach(c=>len+=c.length);const all=new Float32Array(len);let o=0;chunks.forEach(c=>{all.set(c,o);o+=c.length;});
          const wav=encodeWav(all,rate);
          const r=await fetch('/api/voice',{method:'POST',headers:{'Content-Type':'audio/wav','X-Jarvis-Token':token},body:wav});
          if(r.status===401){resetAuth();return;}
          const d=await r.json();
          if(d.transcript)setStatus(t('heard')+d.transcript);
          poll();
        }catch{
          setStatus(t('netErr'));
        }finally{
          btn.textContent=t('micIdle');
        }
      }
    }

    function stopIntercomCam(){
      icCamOn=false;
      if(icFrameTimer){clearTimeout(icFrameTimer);icFrameTimer=null;}
      try{if(icCamStream)icCamStream.getTracks().forEach(tr=>tr.stop());}catch{}icCamStream=null;
      const vid=document.getElementById('icCam');if(vid){vid.srcObject=null;vid.style.display='none';}
      const cb=document.getElementById('icCamBtn');if(cb)cb.textContent=t('camOff');
    }
    function scheduleNextCameraFrame(delayMs){
      if(icFrameTimer){clearTimeout(icFrameTimer);icFrameTimer=null;}
      if(!icCamOn)return;
      icFrameTimer=setTimeout(()=>{
        icFrameTimer=null;
        if(!icCamOn)return;
        sendCameraFrame();
        scheduleNextCameraFrame(2500);
      },delayMs);
    }
    function sendCameraFrame(){
      if(!icCamOn||!icWs||icWs.readyState!==1)return;
      const vid=document.getElementById('icCam'),cvs=document.getElementById('icCanvas');
      if(!vid||!cvs||!vid.videoWidth||!vid.videoHeight)return;
      const tw=Math.min(960,vid.videoWidth),th=Math.round(tw*vid.videoHeight/vid.videoWidth);
      cvs.width=tw;cvs.height=th;
      const ctx=cvs.getContext('2d');if(!ctx)return;
      ctx.drawImage(vid,0,0,tw,th);
      const dataUrl=cvs.toDataURL('image/jpeg',0.72);
      const comma=dataUrl.indexOf(',');
      if(comma>0)icWs.send(JSON.stringify({type:'frame',mime:'image/jpeg',data:dataUrl.slice(comma+1)}));
    }
    async function toggleIntercomCam(){
      if(icCamOn){stopIntercomCam();return;}
      if(!window.isSecureContext||!navigator.mediaDevices||!navigator.mediaDevices.getUserMedia){setStatus(t('httpHint'));return;}
      try{
        icCamStream=await navigator.mediaDevices.getUserMedia({video:{facingMode:{ideal:icFacing},width:{ideal:960},height:{ideal:540}}});
        const vid=document.getElementById('icCam');
        vid.srcObject=icCamStream;vid.style.display='block';
        icCamOn=true;
        const cb=document.getElementById('icCamBtn');if(cb)cb.textContent=t('camOn');
        scheduleNextCameraFrame(400);
      }catch{setStatus(t('camErr'));}
    }
    async function flipIntercomCam(){
      icFacing=icFacing==='environment'?'user':'environment';
      if(icCamOn){stopIntercomCam();await toggleIntercomCam();}
    }
    function snapAndAsk(){
      if(!icWs||icWs.readyState!==1)return;
      if(icCamOn)sendCameraFrame();
      const q=(document.getElementById('cmdIn').value||'').trim();
      icWs.send(JSON.stringify({type:'snap_ask',text:q}));
    }
    function stopIntercom(){
      icActive=false;
      stopIntercomCam();
      const cr=document.getElementById('camRow');if(cr)cr.classList.add('hidden');
      const btn=document.getElementById('intercomBtn');
      if(btn){btn.classList.remove('live');btn.textContent=t('intercomIdle');}
      try{if(icProc)icProc.disconnect();}catch{}icProc=null;
      try{if(icStream)icStream.getTracks().forEach(tr=>tr.stop());}catch{}icStream=null;
      try{if(icCtx)icCtx.close();}catch{}icCtx=null;
      try{if(icWs&&icWs.readyState<=1)icWs.close();}catch{}icWs=null;
    }

    function unlockPhoneAudio(){
      try{
        if(!icCtx)icCtx=new (window.AudioContext||window.webkitAudioContext)();
        if(icCtx.state==='suspended')icCtx.resume().catch(()=>{});
      }catch{}
      try{
        const pl=document.getElementById('icPlayer');
        if(pl){
          pl.muted=false;
          pl.volume=1.0;
          if(!pl.src){
            pl.src='data:audio/wav;base64,UklGRiQAAABXQVZFZm10IBAAAAABAAEAQB8AAEAfAAABAAgAZGF0YQAAAAA=';
            pl.play().catch(()=>{});
          }
        }
      }catch{}
    }
    async function playIntercomAudioBytes(buf){
      const pl=document.getElementById('icPlayer');
      if(pl){
        try{
          if(icAudioUrl){try{URL.revokeObjectURL(icAudioUrl);}catch{}icAudioUrl=null;}
          const blob=new Blob([buf],{type:icAudioMime||'audio/mpeg'});
          icAudioUrl=URL.createObjectURL(blob);
          pl.src=icAudioUrl;
          pl.muted=false;
          pl.volume=1.0;
          await pl.play();
          return;
        }catch{}
      }
      if(icCtx){
        try{
          if(icCtx.state==='suspended')await icCtx.resume();
          const decoded=await icCtx.decodeAudioData(buf.slice(0));
          const src=icCtx.createBufferSource();src.buffer=decoded;src.connect(icCtx.destination);src.start();
        }catch{}
      }
    }

    async function toggleIntercom(){
      if(icActive){stopIntercom();return;}
      if(!window.isSecureContext||!navigator.mediaDevices||!navigator.mediaDevices.getUserMedia){
        setStatus(t('httpHint'));
        focusDictation();
        return;
      }
      // Must unlock iOS Safari audio synchronously inside the tap gesture before any await!
      unlockPhoneAudio();
      const btn=document.getElementById('intercomBtn');
      btn.textContent=t('intercomWait');
      try{
        const tk=await post('/api/ws-ticket',{});
        if(!tk||!tk.ok||!tk.ticket){btn.textContent=t('intercomIdle');setStatus(t('intercomUnavail'));return;}
        const proto=location.protocol==='https:'?'wss:':'ws:';
        icStream=await navigator.mediaDevices.getUserMedia({audio:{echoCancellation:true,noiseSuppression:true,autoGainControl:true}});
        if(!icCtx)icCtx=new (window.AudioContext||window.webkitAudioContext)();
        if(icCtx.state==='suspended')icCtx.resume().catch(()=>{});
        const ws=new WebSocket(proto+'//'+location.host+'/ws/intercom',['jarvis-intercom','jarvis-ticket.'+tk.ticket]);
        ws.binaryType='arraybuffer';
        icWs=ws;
        ws.onopen=()=>{
          icActive=true;btn.classList.add('live');btn.textContent=t('intercomLive');
          const cr=document.getElementById('camRow');if(cr)cr.classList.remove('hidden');
          const src=icCtx.createMediaStreamSource(icStream);
          icProc=icCtx.createScriptProcessor(4096,1,1);
          icProc.onaudioprocess=e=>{
            if(!icWs||icWs.readyState!==1)return;
            const f=e.inputBuffer.getChannelData(0);
            const pcm=new Int16Array(f.length);
            for(let i=0;i<f.length;i++){const s=Math.max(-1,Math.min(1,f[i]));pcm[i]=s<0?s*0x8000:s*0x7fff;}
            icWs.send(pcm.buffer);
          };
          src.connect(icProc);icProc.connect(icCtx.destination);
        };
        ws.onmessage=async ev=>{
          if(ev.data instanceof ArrayBuffer){
            await playIntercomAudioBytes(ev.data);
          }else if(typeof ev.data==='string'){
            try{
              const m=JSON.parse(ev.data);
              if(m.type==='audio_start'&&m.mime)icAudioMime=m.mime;
              else if(m.text)setStatus(m.text);
            }catch{}
          }
        };
        ws.onerror=()=>{setStatus(t('intercomUnavail'));stopIntercom();};
        ws.onclose=()=>stopIntercom();
      }catch{
        setStatus(t('intercomUnavail'));
        stopIntercom();
      }
    }

    applyLocale();
    (async()=>{
      const params=new URLSearchParams(location.search);
      const qLang=params.get('lang');
      if(qLang==='uk'||qLang==='en'){lang=qLang;manualLang=true;applyLocale();}
      const pairPin=params.get('pair');
      if(pairPin){
        try{history.replaceState({}, '', '/');}catch{}
        document.getElementById('pinIn').value=pairPin;
        await doPair(pairPin);
        return;
      }
      if(token)startApp();
    })();
    </script>
    </body>
    </html>
    """
        .Replace("__INIT_LANG__", initialLang, StringComparison.Ordinal)
        .Replace("__INIT_LANG_BTN__", initialLang == "uk" ? "UA" : "EN", StringComparison.Ordinal);
    }
}
