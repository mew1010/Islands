// Adada tek satıra yazılanı anlar (island.html): "25 dk" sayaç, "15:00 ilaç" hatırlatma, "17*3" hesap, "salon ışığı" lamba.
// "yarın 9:00 doktor", "cuma 10:00", "saat 15 ilaç", "yarım saat", "1 buçuk saat", "90 sn" da olur. Türkçe ve İngilizce birlikte tanınır. Sayfaya bağlı değildir (tests/line-test.mjs).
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

const DAYS = ['pazar|sunday', 'pazartesi|monday', 'sali|tuesday', 'carsamba|wednesday', 'persembe|thursday', 'cuma|friday', 'cumartesi|saturday'];
const DAY_RE = new RegExp(`^(?:(bugun|today)|(yarin|tomorrow)|${DAYS.map(d => `(${d})`).join('|')})(?: gunu)?(?= |$)`);
const WORD_NUM = { yarim: .5, 'half an': .5, bir: 1, iki: 2, uc: 3 };
// Yazıda saat, süre ya da gün geçiyor mu: geçiyor ama parseLine anlamadıysa sessizce başka bir şey kaydedilmez
globalThis.lineTimed = raw => { const f = fold(raw.trim()); return /\d/.test(f) || DAY_RE.test(f) || /^(?:her|every|yarim|bir) /.test(f); };

// calc: ifadeyi hesaplayan işlev, olmazsa boş döner. Sonuç: {k: timer, min} | {k: rem, at | every, repeat, text, day?, want?} (want: yazılan aralık, en yakınına yuvarlandıysa) | {k: calc, out} | {k: home, d, on} | null
globalThis.parseLine = (raw, { now = new Date(), devices = [], calc = () => '' } = {}) => {
  let s = raw.normalize('NFC').trim().replace(/\s+/g, ' ').slice(0, 120), f = fold(s), m, repeat = '', day = null;
  if (!s) return null;
  if (/^[\d\s.,()+\-*/x×÷%^]+$/i.test(s) && /\d\s*[+\-*/x×÷%^]/i.test(s)) { const out = calc(s.replace(/x/gi, '*')); return out ? { k: 'calc', out } : null; }
  const cut = () => { s = s.slice(m[0].length); f = f.slice(m[0].length); };
  if (m = /^(?:her gun|every day|daily) /.exec(f)) { repeat = 'daily'; cut(); }
  else if (m = /^(?:hafta ici|weekdays?) /.exec(f)) { repeat = 'weekdays'; cut(); }
  else if (m = DAY_RE.exec(f)) {
    const wd = m.slice(3).findIndex(Boolean);
    day = new Date(now.getFullYear(), now.getMonth(), now.getDate() + (m[2] ? 1 : wd < 0 ? 0 : (wd - now.getDay() + 7) % 7));
    day.again = wd >= 0;
    m[0] += ' '; cut();
  }
  const text = () => s.slice(m[0].length).trim().slice(0, 60);
  m = /^(?:saat |at )?([01]?\d|2[0-3])[:.]([0-5]\d)(?:['’]?[dt][ea])?(?= |$)/.exec(f) || (repeat || day ? /^(?:saat |at )?([01]?\d|2[0-3])()(?:['’]?[dt][ea])?(?= |$)(?! (?:dk|dakika|min|mins|minutes?|sa|saat|h|hours?|sn|saniye|secs?|seconds?|bucuk)(?: |$))/ : /^(?:(?:saat |at )([01]?\d|2[0-3])(?:['’]?[dt][ea])?|([01]?\d|2[0-3])['’][dt][ea])(?= |$)/).exec(f);
  if (m) {
    const bare = !/^\D*\d+[:.]/.test(m[0]), at = bare ? +(m[1] || m[2]) * 60 : +m[1] * 60 + +m[2], x = { k: 'rem', at, every: 0, repeat: repeat || 'once', text: text() };
    if (!x.text) return null;
    if (day) {
      if (at <= now.getHours() * 60 + now.getMinutes() && day <= now) { if (!day.again) return null; day.setDate(day.getDate() + 7); }   // bugünkü saat geçti
      x.day = `${day.getFullYear()}-${String(day.getMonth() + 1).padStart(2, '0')}-${String(day.getDate()).padStart(2, '0')}`;
    }
    return x;
  }
  if (repeat || day) return null;
  const unit = '(dk|dakika|dakikada|min|mins|minutes?|sa|saat|saatte|h|hours?|sn|saniye|sec|secs|seconds?)', num = '(\\d{1,3}|yarim|half an|bir|(?:\\d{1,2}|bir|iki|uc) bucuk)';
  const mins = (n, u) => { const h = / bucuk$/.test(n), v = h ? n.slice(0, -6) : n; return ((WORD_NUM[v] ?? +v) + (h ? .5 : 0)) * (/^(sa$|saat|h)/.test(u) ? 60 : /^s/.test(u) ? 1 / 60 : 1); };
  if (m = new RegExp(`^(?:her|every) (?:${num} ?)?${unit}(?: bir)?(?= )`).exec(f)) {
    const n = mins(m[1] || '1', m[2]), every = REM_EVERY.reduce((a, b) => Math.abs(b - n) < Math.abs(a - n) ? b : a);
    return { k: 'rem', at: 0, every, repeat: 'daily', text: text(), ...(every !== n && { want: n }) };
  }
  if (m = new RegExp(`^${num} ?${unit}(?: (\\d{1,2}) ?(?:dk|dakika|min|mins|minutes?))?(?: sonra| later)?(?= |$)`).exec(f)) {
    const n = mins(m[1], m[2]) + (/^(sa$|saat|h)/.test(m[2]) ? +(m[3] || 0) : 0), rest = text();
    if (!n) return null;
    if (!rest || /^(sayac|zamanlayici|timer)$/.test(fold(rest))) return n <= 180 ? { k: 'timer', min: n } : null;
    if (n < 1 || n >= 1440) return null;
    const at = new Date(now.getTime() + n * 6e4);
    return { k: 'rem', at: at.getHours() * 60 + at.getMinutes(), every: 0, repeat: 'once', text: rest };
  }
  return findDevice(f, devices);
};
