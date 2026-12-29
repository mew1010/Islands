// Bulutta çalışan Claude Code oturumunun durumunu adaya yollar. Bulut ortamının kurulum betiği "kur" ile çağırır (satırı ada verir):
//   node islands-bulut.mjs kur <kanal> <anahtar>     kancaları ~/.claude/settings.json'a ekler
//   node islands-bulut.mjs yolla <kanal> <anahtar>   kanca: olay stdin'den gelir, eşitleme veritabanındaki kanala (firestore.rules, claudeStatus) şifreli yazılır
//   node islands-bulut.mjs dene <kanal> <anahtar>    stdin'deki özeti şifreleyip yazar (tests/LiveTest.cs)
// Anahtar açık anahtardır: iletiyi yalnız adanın bilgisayarındaki gizli anahtar açar (host/ClaudeCloud.cs). Kanal ve anahtar gizli değildir, gören yalnız sahte durum yollayabilir.
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import crypto from 'node:crypto';
import { execFileSync } from 'node:child_process';

const [mode, topic, n] = process.argv.slice(2);
const seal = o => {
  const key = crypto.createPublicKey({ key: { kty: 'RSA', n, e: 'AQAB' }, format: 'jwk' });
  while (Buffer.byteLength(JSON.stringify(o)) > 214) {   // RSA-2048 OAEP'nin sığdırdığı
    if (o.p) o.p = [...o.p].slice(0, -4).join('');
    else if (o.n) o.n = [...o.n].slice(0, -4).join('');
    else break;
  }
  return crypto.publicEncrypt({ key, padding: crypto.constants.RSA_PKCS1_OAEP_PADDING }, JSON.stringify(o)).toString('base64');
};
const readJson = file => {   // yok ya da boşsa {}, bozuksa hata (kullanıcının ayarını ezmeyelim)
  const text = fs.existsSync(file) ? fs.readFileSync(file, 'utf8').trim() : '';
  const v = text ? JSON.parse(text) : {};
  if (!v || typeof v !== 'object' || Array.isArray(v)) throw new Error(file + ' bir nesne değil');
  return v;
};
// 2xx: gitti. 400/403/404: kanal kapatılmış ya da yok, yeniden denemek boşuna. 429/5xx/ağ hatası: yeniden denenir.
// fetch bulutun ağ vekilini kullanmaz, o yüzden curl.
const post = (body, url, tries, secs) => {
  for (const wait of tries) {
    Atomics.wait(new Int32Array(new SharedArrayBuffer(4)), 0, 0, wait);
    let code = 0;
    try { code = +execFileSync('curl', ['-sS', '-m', String(secs), '-o', '/dev/null', '-w', '%{http_code}', '-X', 'PATCH', '-H', 'Content-Type: application/json', '-d', body, url], { encoding: 'utf8', stdio: ['ignore', 'pipe', 'ignore'] }); } catch {}
    if (code >= 200 && code < 300) return true;
    if ([400, 403, 404].includes(code)) return false;
  }
  return false;
};

if (mode === 'kur') {
  try {
    const dir = path.join(os.homedir(), '.claude'), file = path.join(dir, 'settings.json'), me = path.join(dir, 'islands-bulut.mjs');
    if (!/^[\w-]{32,64}$/.test(topic || '') || !/^[\w-]{300,400}$/.test(n || '')) throw new Error('kanal ya da anahtar eksik');
    fs.mkdirSync(dir, { recursive: true });
    const s = readJson(file), command = `node "${me}" yolla ${topic} ${n}`;
    if (!s.hooks || typeof s.hooks !== 'object' || Array.isArray(s.hooks)) s.hooks = {};
    for (const [ev, matcher] of [['UserPromptSubmit'], ['PreToolUse', 'AskUserQuestion|ExitPlanMode'], ['PostToolUse'], ['PermissionRequest'], ['Notification', 'permission_prompt|elicitation_dialog|agent_needs_input'], ['Stop'], ['SessionEnd']]) {
      // eski kancalar (başka kanal ya da anahtarla kurulmuş) komuttaki betik adından bulunur
      const list = (Array.isArray(s.hooks[ev]) ? s.hooks[ev] : []).filter(g => !(g && Array.isArray(g.hooks) && g.hooks.some(h => h && typeof h.command === 'string' && h.command.includes('islands-bulut.mjs'))));
      s.hooks[ev] = [...list, { ...matcher && { matcher }, hooks: [{ type: 'command', command, async: true, timeout: 60 }] }];
    }
    fs.writeFileSync(file, JSON.stringify(s, null, 2) + '\n');
  } catch (e) { console.error('kurulamadı: ' + e.message); process.exitCode = 1; }
} else if (mode === 'dene') {
  console.log(seal(JSON.parse(fs.readFileSync(0, 'utf8'))));
} else {
  try {
    const m = JSON.parse(fs.readFileSync(0, 'utf8')), t = Date.now();
    const ev = m.hook_event_name, id = String(m.session_id || '').replace(/[^a-zA-Z0-9_-]/g, '').slice(0, 8);
    if (!id || !/^[\w-]{32,64}$/.test(topic || '')) process.exit();
    const mem = path.join(os.tmpdir(), `islands-${topic.slice(-8)}-${id}.json`);
    let was = {};
    try { was = JSON.parse(fs.readFileSync(mem, 'utf8')) || {}; } catch {}
    const s = { Stop: 'done', SessionEnd: 'end', PermissionRequest: 'ask', Notification: 'ask', PreToolUse: 'ask' }[ev] || 'run';
    if (ev === 'PostToolUse' && was.s === 'run' && t - was.t < 6e5) process.exit();   // çalışırken 10 dakikada bir haber yeter
    const cwd = path.basename(String(m.cwd || '')), prompt = ev === 'UserPromptSubmit' && typeof m.prompt === 'string' ? m.prompt.trim() : '';
    const o = { i: id, s, t, n: cwd && m.cwd !== path.join('/home', 'user') ? cwd : was.n || '', p: prompt && !prompt.startsWith('<') ? prompt.split('\n')[0].slice(0, 90) : was.p || '' };
    const slot = 'm' + crypto.createHash('sha256').update(id).digest()[0] % 16, body = JSON.stringify({ fields: { [slot]: { stringValue: seal({ ...o }) } } });   // shortcut: 16 yuva, aynı yuvaya düşen iki oturumdan sonuncusu görünür
    const url = `https://firestore.googleapis.com/v1/projects/durable-net-b3x0l/databases/flowers-db/documents/claudeStatus/${topic}?updateMask.fieldPaths=${slot}&currentDocument.exists=true`;
    const sent = post(body, url, [0, 3e3, 15e3], 8);
    if (ev === 'SessionEnd') fs.rmSync(mem, { force: true });
    else if (sent) fs.writeFileSync(mem, JSON.stringify(o), { mode: 0o600 });   // yalnız gidenin hatırası tutulur: gitmezse sonraki olay yeniden dener
  } catch {}
}
