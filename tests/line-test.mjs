// "Tek satıra yaz" ayrıştırıcısının denemesi: node tests/line-test.mjs
import assert from 'node:assert/strict';
await import('../prototype/line.js');
const devices = [{ id: '1', type: 'light', name: 'Salon', room: 'Salon' }, { id: '2', type: 'light', name: 'Salon Köşe', room: 'Salon' }, { id: '3', type: 'fan', name: 'Mutfak Vantilatörü', room: 'Mutfak' }, { id: 'vac', type: 'vacuum', name: 'Robot Süpürge' }];
const p = s => { const r = parseLine(s, { now: new Date(2026, 11, 30, 23, 55), devices, calc: e => e === '17*3' ? '51' : '' }); return r?.d ? [r.d.id, r.on] : r; };
assert.deepEqual(p('25 dk'), { k: 'timer', min: 25 });
assert.deepEqual(p('1 saat'), { k: 'timer', min: 60 });
assert.deepEqual(p('10 min timer'), { k: 'timer', min: 10 });
assert.equal(p('0 dk'), null); assert.equal(p('500 dk'), null);
assert.deepEqual(p('15:00 İlaç iç'), { k: 'rem', at: 900, every: 0, repeat: 'once', text: 'İlaç iç' });
assert.deepEqual(p("saat 9.30'da ders"), { k: 'rem', at: 570, every: 0, repeat: 'once', text: 'ders' });
assert.deepEqual(p('Her gün 8:05 Vitamin'), { k: 'rem', at: 485, every: 0, repeat: 'daily', text: 'Vitamin' });
assert.deepEqual(p('hafta içi 17:00 çık'), { k: 'rem', at: 1020, every: 0, repeat: 'weekdays', text: 'çık' });
assert.deepEqual(p('her 50 dk gözünü dinlendir'), { k: 'rem', at: 0, every: 45, repeat: 'daily', text: 'gözünü dinlendir' });
assert.deepEqual(p('10 dk çay'), { k: 'rem', at: 5, every: 0, repeat: 'once', text: 'çay' });   // gece yarısını geçer
assert.equal(p('15:00'), null); assert.equal(p('25:00 x'), null);
assert.deepEqual(p('17*3'), { k: 'calc', out: '51' }); assert.deepEqual(p('17x3'), { k: 'calc', out: '51' }); assert.equal(p('17*'), null);
assert.deepEqual(p('salon ışığı'), ['1', undefined]);
assert.deepEqual(p('Salon köşe kapat'), ['2', false]);
assert.deepEqual(p('mutfağı aç'), ['3', true]);
assert.deepEqual(p('SÜPÜRGE'), ['vac', undefined]);
assert.equal(p('merhaba dünya'), null); assert.equal(p('aç'), null); assert.equal(p(''), null);
console.log('Tek satır testi geçti');
