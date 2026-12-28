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
  while (Buffer.byteLength(JSON.stringify(o)) > 214) o.p = o.p ? [...o.p].slice(0, -4).join('') : (o.n = [...o.n].slice(0, 20).join(''), '');   // RSA-2048 OAEP'nin sığdırdığı
  return crypto.publicEncrypt({ key, padding: crypto.constants.RSA_PKCS1_OAEP_PADDING }, JSON.stringify(o)).toString('base64');
};

if (mode === 'kur') {
  const file = path.join(os.homedir(), '.claude', 'settings.json'), me = path.join(os.homedir(), '.claude', 'islands-bulut.mjs');
  if (!/^[\w-]{32,64}$/.test(topic || '') || !/^[\w-]{300,400}$/.test(n || '')) throw new Error('kanal ya da anahtar eksik');
  const s = fs.existsSync(file) ? JSON.parse(fs.readFileSync(file, 'utf8')) : {}, command = `node "${me}" yolla ${topic} ${n}`;
  s.hooks ??= {};
  for (const [ev, matcher] of [['UserPromptSubmit'], ['PreToolUse', 'AskUserQuestion|ExitPlanMode'], ['PostToolUse'], ['PermissionRequest'], ['Notification', 'permission_prompt|elicitation_dialog|agent_needs_input'], ['Stop'], ['SessionEnd']]) {
    const list = (s.hooks[ev] ?? []).filter(g => !g.hooks?.some(h => h.command?.includes(' yolla ' + topic + ' ')));
    s.hooks[ev] = [...list, { ...matcher && { matcher }, hooks: [{ type: 'command', command, async: true, timeout: 60 }] }];
  }
  fs.writeFileSync(file, JSON.stringify(s, null, 2) + '\n');
} else {
  const m = JSON.parse(fs.readFileSync(0, 'utf8')), t = Date.now();
  if (mode === 'dene') console.log(seal(m));
  else {
    const ev = m.hook_event_name, id = String(m.session_id || '').slice(0, 8), mem = path.join(os.tmpdir(), `islands-${topic.slice(-8)}-${id}.json`);
    let was = {};
    try { was = JSON.parse(fs.readFileSync(mem, 'utf8')); } catch {}
    const s = { Stop: 'done', SessionEnd: 'end', PermissionRequest: 'ask', Notification: 'ask', PreToolUse: 'ask' }[ev] || 'run';
    if (ev === 'PostToolUse' && was.s === 'run' && t - was.t < 6e5) process.exit();   // çalışırken 10 dakikada bir haber yeter
    const cwd = path.basename(m.cwd || ''), o = { i: id, s, t, n: cwd && m.cwd !== path.join('/home', 'user') ? cwd : was.n || '', p: ev === 'UserPromptSubmit' && !/^\s*</.test(m.prompt) ? String(m.prompt).trim().split('\n')[0].slice(0, 90) : was.p || '' };
    fs.writeFileSync(mem, JSON.stringify(o));
    const slot = 'm' + crypto.createHash('sha256').update(id).digest()[0] % 16, body = JSON.stringify({ fields: { [slot]: { stringValue: seal(o) } } });   // shortcut: 16 yuva, aynı yuvaya düşen iki oturumdan sonuncusu görünür
    const url = `https://firestore.googleapis.com/v1/projects/durable-net-b3x0l/databases/flowers-db/documents/claudeStatus/${topic}?updateMask.fieldPaths=${slot}&currentDocument.exists=true`;
    for (const wait of [0, 3e3, 15e3]) {
      await new Promise(r => setTimeout(r, wait));
      try { execFileSync('curl', ['-fsS', '-m', '8', '-X', 'PATCH', '-H', 'Content-Type: application/json', '-d', body, url], { stdio: 'ignore' }); break; } catch (e) { if (e.status === 22) break; }   // 22: kanal kapatılmış, yeniden denemek boşuna. fetch bulutun ağ vekilini kullanmaz
    }
  }
}
