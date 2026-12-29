// iCal metninden yaklaşan etkinlikler: icsEvents(metin, başlangıç ms, bitiş ms) → [{title, start, end, allDay, link}], başlangıca göre sıralı.
// Tekrarlar (günlük, haftalık, aylık, yıllık; INTERVAL, COUNT, UNTIL, BYDAY, BYMONTHDAY, BYMONTH, BYSETPOS), EXDATE, RDATE ve tek tek değiştirilmiş tekrarlar işlenir.
// Saat dilimleri tarayıcının kendi bilgisinden çözülür. Denemesi: node tests/ics-test.mjs
(() => {
  const DAY = 864e5, WEEK = ['SU', 'MO', 'TU', 'WE', 'TH', 'FR', 'SA'];
  // Outlook'un Windows adları; listede olmayan bilinmeyen dilim bu bilgisayarın saati sayılır
  const WINDOWS = Object.assign(Object.create(null), { 'Turkey Standard Time': 'Europe/Istanbul', 'GTB Standard Time': 'Europe/Bucharest', 'GMT Standard Time': 'Europe/London', 'W. Europe Standard Time': 'Europe/Berlin', 'Central Europe Standard Time': 'Europe/Budapest',
    'Central European Standard Time': 'Europe/Warsaw', 'Romance Standard Time': 'Europe/Paris', 'E. Europe Standard Time': 'Europe/Chisinau', 'FLE Standard Time': 'Europe/Kiev', 'Russian Standard Time': 'Europe/Moscow',
    'Eastern Standard Time': 'America/New_York', 'Central Standard Time': 'America/Chicago', 'Mountain Standard Time': 'America/Denver', 'Pacific Standard Time': 'America/Los_Angeles', 'Tokyo Standard Time': 'Asia/Tokyo', 'India Standard Time': 'Asia/Kolkata' });
  const formats = Object.create(null);
  const format = tz => formats[tz] ??= (() => {
    const o = { year: 'numeric', month: 'numeric', day: 'numeric', hour: 'numeric', minute: 'numeric', second: 'numeric', hourCycle: 'h23' };
    try { return new Intl.DateTimeFormat('en-US', { ...o, timeZone: WINDOWS[tz] || tz }); } catch { return new Intl.DateTimeFormat('en-US', o); }
  })();
  const offset = (tz, ms) => { const p = {}; for (const x of format(tz).formatToParts(ms)) p[x.type] = +x.value; return Date.UTC(p.year, p.month - 1, p.day, p.hour, p.minute, p.second) - Math.floor(ms / 1000) * 1000; };
  // Duvar saati (UTC gibi yazılmış ms) → gerçek an
  const real = (wall, tz) => { if (tz === 'UTC') return wall; const guess = wall - offset(tz, wall); return wall - offset(tz, guess); };

  function when(p) {                                     // {wall, tz, allDay} ya da null
    const m = /^(\d{4})(\d\d)(\d\d)(?:T(\d\d)(\d\d)(\d\d)?(Z)?)?/.exec(p.value.trim());
    if (!m) return null;
    const tz = m[7] ? 'UTC' : (p.TZID || '').replace(/^\/+/, '');
    return { wall: Date.UTC(m[1], m[2] - 1, m[3], m[4] || 0, m[5] || 0, m[6] || 0), allDay: !m[4], tz };
  }
  const at = w => real(w.wall, w.tz);
  const length = s => { const m = /^\+?P(?:(\d+)W)?(?:(\d+)D)?(?:T(?:(\d+)H)?(?:(\d+)M)?(?:(\d+)S)?)?/.exec(s) || []; return ((+m[1] || 0) * 7 + (+m[2] || 0)) * DAY + (+m[3] || 0) * 36e5 + (+m[4] || 0) * 6e4 + (+m[5] || 0) * 1e3; };

  // Kuralın bir ay içindeki günleri
  function monthDays(y, m, by, start) {
    const n = new Date(Date.UTC(y, m + 1, 0)).getUTCDate();
    let md = null;
    if (by.BYMONTHDAY) md = [...new Set(by.BYMONTHDAY.split(',').map(d => +d < 0 ? n + 1 + +d : +d).filter(d => d > 0 && d <= n))].sort((a, b) => a - b);
    let days;
    if (!by.BYDAY) days = md || (start.getUTCDate() <= n ? [start.getUTCDate()] : []);
    else {
      days = [];
      for (const d of by.BYDAY.split(',')) {
        const k = +d.slice(0, -2), first = (WEEK.indexOf(d.slice(-2)) - new Date(Date.UTC(y, m, 1)).getUTCDay() + 7) % 7 + 1, all = [];
        for (let x = first; x <= n; x += 7) all.push(x);
        days.push(...k ? [all.at(k > 0 ? k - 1 : k)] : all);
      }
      days = [...new Set(days.filter(Boolean))].sort((a, b) => a - b);
      if (md) days = days.filter(d => md.includes(d));
    }
    return by.BYSETPOS ? [...new Set(by.BYSETPOS.split(',').map(p => days.at(p > 0 ? p - 1 : +p)).filter(Boolean))].sort((a, b) => a - b) : days;
  }

  function* repeats(start, rule) {                       // duvar saatleri, artarak
    const by = Object.fromEntries(rule.split(';').map(x => x.split('='))), step = Math.max(1, +by.INTERVAL || 1), s = new Date(start), time = ((start % DAY) + DAY) % DAY, day0 = start - time, y0 = s.getUTCFullYear(), m0 = s.getUTCMonth();
    const days = by.BYDAY?.split(',').map(d => WEEK.indexOf(d.slice(-2)));
    if (by.FREQ === 'DAILY') for (let d = day0; d < day0 + 4e4 * DAY; d += step * DAY) { if (!days || days.includes(new Date(d).getUTCDay())) yield d + time; }
    if (by.FREQ === 'WEEKLY') {
      const first = Math.max(0, WEEK.indexOf(by.WKST || 'MO')), monday = day0 - (s.getUTCDay() - first + 7) % 7 * DAY, list = (days || [s.getUTCDay()]).map(d => (d - first + 7) % 7).sort((a, b) => a - b);
      for (let w = monday; w < monday + 4e4 * DAY; w += step * 7 * DAY) for (const d of list) if (w + d * DAY >= day0) yield w + d * DAY + time;
    }
    const months = by.FREQ === 'YEARLY' ? [...new Set((by.BYMONTH?.split(',').map(m => m - 1) || [m0]).filter(m => m >= 0 && m < 12))].sort((a, b) => a - b) : null;
    if (by.FREQ === 'MONTHLY' || months) for (let i = 0; i < 6000; i += step) {
      for (const m of months || [m0 + i]) for (const d of monthDays(months ? y0 + i : y0 + (m / 12 | 0), m % 12, by, s)) {
        const x = Date.UTC(months ? y0 + i : y0 + (m / 12 | 0), m % 12, d) + time;
        if (x >= start && (months || !by.BYMONTH || by.BYMONTH.split(',').includes(m % 12 + 1 + ''))) yield x;
      }
    }
  }

  const LINK = /https:\/\/(?:[\w-]+\.)*(?:zoom\.us|meet\.google\.com|teams\.microsoft\.com|teams\.live\.com|webex\.com)\/[^\s"<>\\]+/i;   // Live.cs'teki MeetingLink ile aynı liste
  const plain = s => s.replace(/\\(.)/g, (_, c) => c === 'n' || c === 'N' ? '\n' : c);

  globalThis.icsEvents = (text, from, to) => {
    const events = [];
    let e = null, skip = 0;
    for (const raw of text.replace(/\r?\n[ \t]/g, '').split(/\r?\n/)) {
      const m = /^([\w-]+)((?:;[\w-]+=(?:"[^"]*"|[^;:"]*))*):(.*)$/.exec(raw);
      if (!m) continue;
      const [, name, params, value] = m;
      if (name === 'BEGIN' && value === 'VEVENT') { e = Object.create(null); skip = 0; continue; }
      if (!e) continue;
      if (name === 'BEGIN') { skip++; continue; }        // etkinliğin içindeki uyarı kendi alanlarını taşır
      if (name === 'END') { if (value === 'VEVENT') { events.push(e); e = null; } else skip--; continue; }
      if (skip) continue;
      const p = { value };
      for (const x of params.matchAll(/;([\w-]+)=(?:"([^"]*)"|([^;:"]*))/g)) p[x[1]] = x[2] ?? x[3];
      (e[name] ??= []).push(p);
    }
    const moved = Object.create(null), out = [];         // uid → tek tek değiştirilmiş tekrarların asıl anları
    for (const x of events) if (x['RECURRENCE-ID']) { const w = when(x['RECURRENCE-ID'][0]); if (w) (moved[x.UID?.[0].value] ??= new Set()).add(at(w)); }
    for (const x of events) {
      const s = x.DTSTART && when(x.DTSTART[0]);
      if (!s || x.STATUS?.[0].value === 'CANCELLED') continue;
      const end = x.DTEND && when(x.DTEND[0]);
      const wallSpan = s.allDay ? (end ? Math.max(0, end.wall - s.wall) : x.DURATION ? length(x.DURATION[0].value) : DAY) : 0;
      const span = end ? Math.max(0, at(end) - at(s)) : x.DURATION ? length(x.DURATION[0].value) : s.allDay ? DAY : 0;
      const add = (start, evEnd) => {
        const e = evEnd ?? start + span;
        if (e < from || start > to) return;
        out.push({ title: plain(x.SUMMARY?.[0].value || ''), start, end: e, allDay: s.allDay, link: ['X-GOOGLE-CONFERENCE', 'URL', 'LOCATION', 'DESCRIPTION'].map(k => LINK.exec(plain(x[k]?.[0].value || ''))?.[0]).find(Boolean) || '' });
      };
      const addWall = wall => add(real(wall, s.tz), s.allDay ? real(wall + wallSpan, s.tz) : undefined);
      const dates = k => (x[k] || []).flatMap(p => p.value.split(',').map(value => when({ ...p, value }))).filter(Boolean).map(at);
      if (!x.RRULE || x['RECURRENCE-ID']) {
        add(at(s));
        if (!x['RECURRENCE-ID']) dates('RDATE').forEach(d => add(d));
        continue;
      }
      const off = new Set(moved[x.UID?.[0].value]);
      dates('EXDATE').forEach(d => off.add(d));
      const rule = x.RRULE[0].value, count = +/COUNT=(\d+)/.exec(rule)?.[1] || Infinity, u = /UNTIL=([^;]+)/.exec(rule), until = u && when({ value: u[1] });
      let n = 0;
      for (const wall of repeats(s.wall, rule)) {
        if (++n > count || n > 20000 || wall > to + 2 * DAY || until && (until.tz === 'UTC' ? real(wall, s.tz) > until.wall : wall > until.wall + (until.allDay ? DAY - 1 : 0))) break;
        if (wall + (s.allDay ? wallSpan : span) < from - 2 * DAY) continue;
        const t = real(wall, s.tz);
        if (!off.has(t)) addWall(wall);
      }
      dates('RDATE').forEach(d => off.has(d) || add(d));
    }
    return out.sort((a, b) => a.start - b.start);
  };
})();
