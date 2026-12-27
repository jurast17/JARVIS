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

    /// <summary>Zero-CDN self-contained Stark Mobile Web PWA served by <c>RemoteWebServer</c>.</summary>
    public static string BuildMobileHtml() => """
    <!DOCTYPE html>
    <html lang="en">
    <head>
    <meta charset="utf-8">
    <meta name="viewport" content="width=device-width,initial-scale=1,maximum-scale=1,user-scalable=no">
    <meta name="theme-color" content="#050b14">
    <meta name="apple-mobile-web-app-capable" content="yes">
    <title>J.A.R.V.I.S Mobile</title>
    <style>
      :root{--bg:#050b14;--card:rgba(12,24,42,.82);--line:rgba(0,229,255,.32);--cyan:#1aebff;--good:#2ce59b;--warn:#ffb020;--ink:#fff;--soft:#a8cce4}
      *{box-sizing:border-box;font-family:-apple-system,BlinkMacSystemFont,"Segoe UI",Roboto,sans-serif}
      body{margin:0;padding:16px;background:radial-gradient(circle at top,#0d2238,#050b14 65%);color:var(--ink);min-height:100vh}
      .wrap{max-width:480px;margin:0 auto}
      .hdr{display:flex;justify-content:space-between;align-items:center;margin-bottom:14px}
      .brand{font-family:ui-monospace,Consolas,monospace;font-weight:800;letter-spacing:3px;color:var(--cyan);font-size:18px}
      .pill{font-family:ui-monospace,Consolas,monospace;font-size:11px;padding:4px 10px;border-radius:999px;border:1px solid var(--line);color:var(--good)}
      .card{background:var(--card);border:1px solid var(--line);border-radius:14px;padding:14px;margin-bottom:12px;backdrop-filter:blur(16px)}
      .mono{font-family:ui-monospace,Consolas,monospace;font-size:11px;color:var(--soft)}
      input,button{border-radius:10px;border:1px solid var(--line);background:#071324;color:#fff;font-size:15px;padding:11px 14px}
      input{width:100%;margin-bottom:8px}
      button{cursor:pointer;background:rgba(9,62,88,.82);font-weight:600}
      button:active{transform:scale(.98)}
      .row{display:flex;gap:8px;flex-wrap:wrap}
      .row button{flex:1;min-width:90px}
      .mic{width:100%;padding:18px;font-size:17px;border:2px solid var(--cyan);border-radius:16px;background:linear-gradient(135deg,#07334b,#0b506c);box-shadow:0 0 22px rgba(26,235,255,.22)}
      .mic.rec{background:linear-gradient(135deg,#4f121f,#8f1d32);border-color:#ff4d6d}
      .warn{border-color:var(--warn);background:rgba(50,32,6,.85)}
      img.shot{width:100%;border-radius:10px;border:1px solid var(--line);margin-top:8px;display:none}
      .chip{font-size:12px;padding:7px 11px;border-radius:8px;margin:2px}
      .hidden{display:none}
      .feed{font-size:13px;line-height:1.45;white-space:pre-wrap;color:#e6f6ff}
    </style>
    </head>
    <body>
    <div class="wrap">
      <div class="hdr"><div class="brand">J.A.R.V.I.S</div><div id="pill" class="pill">OFFLINE</div></div>

      <div id="pairView" class="card">
        <div class="mono" style="margin-bottom:8px">PAIRING // ENTER 6-DIGIT PIN FROM PC</div>
        <input id="pinIn" type="tel" maxlength="6" placeholder="000000">
        <button style="width:100%" onclick="doPair()">Connect to PC</button>
        <div id="pairErr" class="mono" style="color:#ff4d6d;margin-top:8px"></div>
      </div>

      <div id="appView" class="hidden">
        <div class="card">
          <div id="tel" class="mono">Connecting...</div>
          <div id="status" class="feed" style="margin-top:6px">Ready.</div>
        </div>

        <div id="confirmCard" class="card warn hidden">
          <div class="mono" style="color:#ffb020;margin-bottom:6px">CONFIRMATION REQUIRED</div>
          <div id="qText" class="feed" style="margin-bottom:10px"></div>
          <div class="row">
            <button onclick="doConfirm(true)" style="border-color:var(--good)">Approve</button>
            <button onclick="doConfirm(false)" style="border-color:#ff4d6d">Deny</button>
          </div>
        </div>

        <div class="card">
          <button id="micBtn" class="mic" onclick="toggleMic()">Tap to Speak (PC Parakeet)</button>
          <div class="row" style="margin-top:10px">
            <input id="cmdIn" placeholder="Type command for PC..." style="margin:0;flex:2" onkeydown="if(event.key==='Enter')sendCmd()">
            <button onclick="sendCmd()" style="flex:0 0 74px">Send</button>
          </div>
          <div class="row" style="margin-top:8px">
            <button onclick="loadShot()">Screenshot</button>
            <button onclick="post('/api/stop',{})" style="border-color:#ff4d6d">Stop</button>
          </div>
          <img id="shotImg" class="shot" alt="PC Screenshot">
        </div>

        <div id="wfCard" class="card hidden">
          <div class="mono" style="margin-bottom:6px">SAVED WORKFLOWS</div>
          <div id="wfList" class="row"></div>
        </div>

        <div class="card">
          <div class="mono" style="margin-bottom:6px">LATEST REPLY &amp; MISSIONS</div>
          <div id="missions" class="mono" style="color:var(--cyan);margin-bottom:6px"></div>
          <div id="reply" class="feed"></div>
        </div>
      </div>
    </div>
    <script>
    let token=localStorage.getItem('jarvis_token')||'';
    let audioCtx=null,stream=null,proc=null,chunks=[],recording=false;
    function hdrs(ct='application/json'){return {'Content-Type':ct,'X-Jarvis-Token':token};}
    async function post(url,body){const r=await fetch(url,{method:'POST',headers:hdrs(),body:JSON.stringify(body)});if(r.status===401)resetAuth();return r.json();}
    function resetAuth(){token='';localStorage.removeItem('jarvis_token');document.getElementById('pairView').classList.remove('hidden');document.getElementById('appView').classList.add('hidden');}
    async function doPair(){
      const pin=document.getElementById('pinIn').value.trim();
      const r=await fetch('/api/pair',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({pin})});
      const d=await r.json();
      if(d.ok&&d.token){token=d.token;localStorage.setItem('jarvis_token',token);startApp();}
      else document.getElementById('pairErr').textContent=d.error||'Invalid PIN';
    }
    function startApp(){document.getElementById('pairView').classList.add('hidden');document.getElementById('appView').classList.remove('hidden');poll();setInterval(poll,2500);}
    async function poll(){
      if(!token)return;
      try{
        const r=await fetch('/api/status',{headers:{'X-Jarvis-Token':token}});
        if(r.status===401){resetAuth();return;}
        const s=await r.json();
        document.getElementById('pill').textContent=s.brainReady?'ONLINE':'SYNCING';
        document.getElementById('tel').textContent=s.telemetry||'';
        document.getElementById('status').textContent=s.status||'Idle';
        document.getElementById('reply').textContent=s.latestAnswer||'(no replies yet)';
        document.getElementById('missions').textContent=(s.missions||[]).join(' | ');
        const cc=document.getElementById('confirmCard');
        if(s.pendingQuestion){cc.classList.remove('hidden');document.getElementById('qText').textContent=s.pendingQuestion;}else cc.classList.add('hidden');
        const wfs=s.workflows||[];const wc=document.getElementById('wfCard');
        if(wfs.length){wc.classList.remove('hidden');const wl=document.getElementById('wfList');wl.innerHTML='';wfs.forEach(w=>{const b=document.createElement('button');b.className='chip';b.textContent=w;b.onclick=()=>post('/api/workflow',{name:w});wl.appendChild(b);});}else wc.classList.add('hidden');
      }catch{}
    }
    async function sendCmd(){const inp=document.getElementById('cmdIn');const t=inp.value.trim();if(!t)return;inp.value='';await post('/api/command',{text:t});poll();}
    async function doConfirm(yes){await post('/api/confirm',{yes});poll();}
    async function loadShot(){const img=document.getElementById('shotImg');const r=await fetch('/api/screenshot?t='+Date.now(),{headers:{'X-Jarvis-Token':token}});if(!r.ok){document.getElementById('status').textContent='Screenshot blocked (password app or unavailable).';return;}const blob=await r.blob();img.src=URL.createObjectURL(blob);img.style.display='block';}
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
      if(!recording){
        try{
          stream=await navigator.mediaDevices.getUserMedia({audio:true});
          audioCtx=new (window.AudioContext||window.webkitAudioContext)();
          const src=audioCtx.createMediaStreamSource(stream);
          proc=audioCtx.createScriptProcessor(4096,1,1);chunks=[];
          proc.onaudioprocess=e=>{chunks.push(new Float32Array(e.inputBuffer.getChannelData(0)));};
          src.connect(proc);proc.connect(audioCtx.destination);
          recording=true;btn.classList.add('rec');btn.textContent='Listening... Tap to Send';
        }catch(e){document.getElementById('status').textContent='Mic denied (HTTPS or localhost required on some phones).';}
      }else{
        recording=false;btn.classList.remove('rec');btn.textContent='Transcribing...';
        const rate=audioCtx.sampleRate;proc.disconnect();stream.getTracks().forEach(t=>t.stop());await audioCtx.close();
        let len=0;chunks.forEach(c=>len+=c.length);const all=new Float32Array(len);let o=0;chunks.forEach(c=>{all.set(c,o);o+=c.length;});
        const wav=encodeWav(all,rate);
        const r=await fetch('/api/voice',{method:'POST',headers:{'Content-Type':'audio/wav','X-Jarvis-Token':token},body:wav});
        const d=await r.json();btn.textContent='Tap to Speak (PC Parakeet)';
        if(d.transcript)document.getElementById('status').textContent='Heard: '+d.transcript;
        poll();
      }
    }
    if(token)startApp();
    </script>
    </body>
    </html>
    """;
}
