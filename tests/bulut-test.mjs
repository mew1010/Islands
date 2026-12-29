// Bulut yardımcı betikleri (claude-bulut.mjs, agy-bulut.mjs) için geçici HOME ile temel kurulum ve yenileme testi.
import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';

const home = fs.mkdtempSync(path.join(os.tmpdir(), 'islands-bulut-test-'));
const env = { ...process.env, HOME: home, USERPROFILE: home };
const topic1 = 'a'.repeat(32);
const topic2 = 'c'.repeat(32);
const key = 'b'.repeat(342);

try {
  // Boş ayar dosyasıyla kurulum patlamamalı ve eski kanca yeni kanalla değiştirilmeli
  fs.mkdirSync(path.join(home, '.claude'), { recursive: true });
  fs.writeFileSync(path.join(home, '.claude', 'settings.json'), '');
  execFileSync('node', ['tools/claude-bulut.mjs', 'kur', topic1, key], { env });
  const c1 = JSON.parse(fs.readFileSync(path.join(home, '.claude', 'settings.json'), 'utf8'));
  assert.ok(c1.hooks.Stop.some(g => g.hooks.some(h => h.command.includes(topic1))));

  execFileSync('node', ['tools/claude-bulut.mjs', 'kur', topic2, key], { env });
  const c2 = JSON.parse(fs.readFileSync(path.join(home, '.claude', 'settings.json'), 'utf8'));
  assert.equal(c2.hooks.Stop.length, 1);
  assert.ok(c2.hooks.Stop[0].hooks[0].command.includes(topic2));

  // Bozuk/olmayan kanal ile yolla sessizce çıkmalı
  execFileSync('node', ['tools/claude-bulut.mjs', 'yolla', 'kisa', key], { env, input: '{}' });

  // Antigravity kurulumu ve yolla stdout'a her zaman "{}" basması
  execFileSync('node', ['tools/agy-bulut.mjs', 'kur', topic2, key], { env });
  const a1 = JSON.parse(fs.readFileSync(path.join(home, '.gemini', 'config', 'hooks.json'), 'utf8'));
  assert.equal(Object.keys(a1['islands-agy-bulut']).length, 6);
  const out = execFileSync('node', ['tools/agy-bulut.mjs', 'yolla', 'kisa', key], { env, input: '{}', encoding: 'utf8' });
  assert.equal(out.trim(), '{}');

  console.log('Bulut betik testleri geçti');
} finally {
  fs.rmSync(home, { recursive: true, force: true });
}
