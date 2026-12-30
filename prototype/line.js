// Adada tek satıra yazılanı anlar (island.html): "25 dk" sayaç, "15:00 ilaç" hatırlatma, "17*3" hesap, "salon ışığı" lamba.
// Türkçe ve İngilizce birlikte tanınır. Sayfaya bağlı değildir (tests/line-test.mjs).
const REM_EVERY = [20, 30, 45, 60, 90, 120, 180, 240];   // host/Reminders.cs Intervals ile aynı
const fold = s => s.normalize('NFC').toLocaleLowerCase('tr').normalize('NFD').replace(/[\u0300-\u036f]/g, '').replace(/ı/g, 'i');
const KIND_WORDS = { light: 'isik lamba light lamp', fan: 'vantilator pervane fan', vacuum: 'supurge robot vacuum' };
const ON_WORDS = new Set(['ac', 'yak', 'calistir', 'on', 'start']), OFF_WORDS = new Set(['kapat', 'sondur', 'durdur', 'off', 'stop']);

// Her sözcük aygıtın adında, odasında ya da türünde geçmeli; ekler ("ışığı", "mutfağı") ortak başlangıçla tanınır
function findDevice(f, devices) {
  let on;
  const words = f.split(' ').filter(w => ON_WORDS.has(w) ? (on = true, false) : OFF_WORDS.has(w) ? (on = false, false) : w);
  if (!words.length) return null;
  const like = (w, n) => { let i = 0; while (i < w.length && w[i] === n[i]) i++; return w === n || i >= 3 && i >= Math.min(w.length, n.length - 2); };
  let best = null;
  for (const d of devices) {
    const own = fold(d.name || '').split(/\s+/), all = [...own, ...fold(d.room || '').split(/\s+/), ...(KIND_WORDS[d.type] || '').split(' ')];
    if (!words.every(w => all.some(n => like(w, n)))) continue;
    const extra = own.filter(n => !words.some(w => like(w, n))).length;   // adı yazılana en yakın olan kazanır
    if (!best || extra < best.extra) best = { d, extra };
  }
  return best && { k: 'home', d: best.d, on };
}

// calc: ifadeyi hesaplayan işlev, olmazsa boş döner. Sonuç: {k: timer, min} | {k: rem, at | every, repeat, text} | {k: calc, out} | {k: home, d, on} | null
globalThis.parseLine = (raw, { now = new Date(), devices = [], calc = () => '' } = {}) => {
  let s = raw.normalize('NFC').trim().replace(/\s+/g, ' ').slice(0, 120), f = fold(s), m, repeat = '';
  if (!s) return null;
  if (/^[\d\s.,()+\-*/x×÷%^]+$/i.test(s) && /\d\s*[+\-*/x×÷%^]/i.test(s)) { const out = calc(s.replace(/x/gi, '*')); return out ? { k: 'calc', out } : null; }
  const cut = () => { s = s.slice(m[0].length); f = f.slice(m[0].length); };
  if (m = /^(?:her gun|every day|daily) /.exec(f)) { repeat = 'daily'; cut(); }
  else if (m = /^(?:hafta ici|weekdays?) /.exec(f)) { repeat = 'weekdays'; cut(); }
  const text = () => s.slice(m[0].length).trim().slice(0, 60);
  if (m = /^(?:saat |at )?([01]?\d|2[0-3])[:.]([0-5]\d)(?:'?[dt][ea])?(?= |$)/.exec(f)) return text() ? { k: 'rem', at: +m[1] * 60 + +m[2], every: 0, repeat: repeat || 'once', text: text() } : null;
  if (repeat) return null;
  const unit = '(dk|dakika|dakikada|min|mins|minutes?|sa|saat|saatte|h|hours?)', mins = (n, u) => +n * (/^(sa|h)/.test(u) ? 60 : 1);
  if (m = new RegExp(`^(?:her|every) (\\d{1,3}) ?${unit}(?: bir)?(?= )`).exec(f)) {
    const n = mins(m[1], m[2]);
    return { k: 'rem', at: 0, every: REM_EVERY.reduce((a, b) => Math.abs(b - n) < Math.abs(a - n) ? b : a), repeat: 'daily', text: text() };
  }
  if (m = new RegExp(`^(\\d{1,3}) ?${unit}(?: sonra| later)?(?= |$)`).exec(f)) {
    const n = mins(m[1], m[2]), rest = text();
    if (n < 1) return null;
    if (!rest || /^(sayac|zamanlayici|timer)$/.test(fold(rest))) return n <= 180 ? { k: 'timer', min: n } : null;
    if (n >= 1440) return null;
    const at = new Date(now.getTime() + n * 6e4);
    return { k: 'rem', at: at.getHours() * 60 + at.getMinutes(), every: 0, repeat: 'once', text: rest };
  }
  return findDevice(f, devices);
};
