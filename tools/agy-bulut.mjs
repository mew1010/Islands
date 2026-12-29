// Bulutta çalışan Antigravity oturumunun durumunu adaya yollar. Kurulum satırını ada verir:
//   node islands-agy-bulut.mjs kur <kanal> <anahtar>     "islands-agy-bulut" kancasını ~/.gemini/config/hooks.json'a ekler
//   node islands-agy-bulut.mjs yolla <kanal> <anahtar>   kanca: olay stdin'den gelir, şifreli yazılır ve stdout'a her zaman "{}" basılır
//   node islands-agy-bulut.mjs dene <kanal> <anahtar>    stdin'deki özeti şifreleyip yazar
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
  const dir = path.join(os.homedir(), '.gemini', 'config');
  const file = path.join(dir, 'hooks.json'), me = path.join(dir, 'islands-agy-bulut.mjs');
  if (!/^[\w-]{32,64}$/.test(topic || '') || !/^[\w-]{300,400}$/.test(n || '')) throw new Error('kanal ya da anahtar eksik');
  fs.mkdirSync(dir, { recursive: true });
  const s = fs.existsSync(file) ? JSON.parse(fs.readFileSync(file, 'utf8')) : {};
  const handler = { type: 'command', command: `node "${me}" yolla ${topic} ${n}`, timeout: 60 };
  s['islands-agy-bulut'] = {
    SessionStart: [handler],
    PreInvocation: [handler],
    PreToolUse: [{ matcher: 'ask_question', hooks: [handler] }],
    PostToolUse: [{ matcher: '*', hooks: [handler] }],
    PostInvocation: [handler],
    Stop: [handler],
  };
  fs.writeFileSync(file, JSON.stringify(s, null, 2) + '\n');
} else if (mode === 'dene') {
  const m = JSON.parse(fs.readFileSync(0, 'utf8'));
  console.log(seal(m));
} else {
  try {
    const m = JSON.parse(fs.readFileSync(0, 'utf8')), t = Date.now();
    const ev = m.hookEventName, id = String(m.conversationId || '').slice(0, 8);
    if (id) {
      const mem = path.join(os.tmpdir(), `islands-agy-${topic.slice(-8)}-${id}.json`);
      let was = {};
      try { was = JSON.parse(fs.readFileSync(mem, 'utf8')); } catch {}
      const tool = (m.toolCall && m.toolCall.name) || m.toolName || '';
      const s = ev === 'Stop' ? 'done' : ev === 'PreToolUse' && (!tool || tool === 'ask_question') ? 'ask' : 'run';
      if (!(ev === 'PostToolUse' && was.s === 'run' && t - was.t < 6e5)) {
        const cwd = path.basename(m.cwd || '');
        const rawInput = typeof m.lastUserInput === 'string' ? m.lastUserInput.trim() : '';
        const p = rawInput && !/^\s*</.test(rawInput) ? rawInput.split('\n')[0].trim().slice(0, 90) : was.p || '';
        const o = { i: id, s, t, n: cwd && m.cwd !== path.join('/home', 'user') ? cwd : was.n || 'Antigravity', p };
        fs.writeFileSync(mem, JSON.stringify(o));
        const slot = 'm' + crypto.createHash('sha256').update(id).digest()[0] % 16, body = JSON.stringify({ fields: { [slot]: { stringValue: seal(o) } } });
        const url = `https://firestore.googleapis.com/v1/projects/durable-net-b3x0l/databases/flowers-db/documents/claudeStatus/${topic}?updateMask.fieldPaths=${slot}&currentDocument.exists=true`;
        for (const wait of [0, 1500]) {
          await new Promise(r => setTimeout(r, wait));
          try { execFileSync('curl', ['-fsS', '-m', '5', '-X', 'PATCH', '-H', 'Content-Type: application/json', '-d', body, url], { stdio: 'ignore' }); break; } catch (e) { if (e.status === 22) break; }
        }
      }
    }
  } catch {}
  console.log('{}');
}
