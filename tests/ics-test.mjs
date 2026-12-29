// Takvim ayrıştırıcısının denemesi: node tests/ics-test.mjs
import assert from 'node:assert/strict';
process.env.TZ = 'Europe/Istanbul';
await import('../prototype/ics.js');
const U = s => Date.parse(s), iso = a => a.map(e => new Date(e.start).toISOString().slice(0, 16));
const cal = (...ev) => 'BEGIN:VCALENDAR\r\n' + ev.map(x => 'BEGIN:VEVENT\r\nUID:a\r\n' + x.join('\r\n') + '\r\nEND:VEVENT\r\n').join('') + 'END:VCALENDAR';
const run = (from, to, ...ev) => icsEvents(cal(...ev), U(from), U(to));

// Haftalık ders: yıllar önce başlamış, bir haftası silinmiş, bir haftası başka saate alınmış
const ders = ['DTSTART;TZID=Europe/Istanbul:20240909T100000', 'DTEND;TZID=Europe/Istanbul:20240909T120000', 'RRULE:FREQ=WEEKLY;BYDAY=MO,WE', 'EXDATE;TZID=Europe/Istanbul:20261209T100000', 'SUMMARY:Ders\\, A'];
const tasinan = ['RECURRENCE-ID;TZID=Europe/Istanbul:20261214T100000', 'DTSTART;TZID=Europe/Istanbul:20261214T140000', 'DTEND;TZID=Europe/Istanbul:20261214T150000', 'SUMMARY:Ders'];
const d = run('2026-12-07T00:00Z', '2026-12-17T00:00Z', ders, tasinan);
assert.deepEqual(iso(d), ['2026-12-07T07:00', '2026-12-14T11:00', '2026-12-16T07:00']);
assert.equal(d[0].title, 'Ders, A'); assert.equal(d[0].end - d[0].start, 72e5);

// Yaz saati: New York 09:00, mart 2027'de UTC 14'ten 13'e kayar; Windows dilim adı da tanınır
for (const tz of ['America/New_York', '"Eastern Standard Time"'])
  assert.deepEqual(iso(run('2027-03-11T00:00Z', '2027-03-16T00:00Z', [`DTSTART;TZID=${tz}:20270101T090000`, 'RRULE:FREQ=DAILY;BYDAY=FR,MO'])), ['2027-03-12T14:00', '2027-03-15T13:00']);

assert.deepEqual(iso(run('2026-01-01', '2027-01-01', ['DTSTART:20260105T080000Z', 'RRULE:FREQ=WEEKLY;INTERVAL=2;COUNT=3'])), ['2026-01-05T08:00', '2026-01-19T08:00', '2026-02-02T08:00']);
assert.deepEqual(iso(run('2026-01-01', '2027-01-01', ['DTSTART:20260105T080000Z', 'RRULE:FREQ=DAILY;UNTIL=20260107T080000Z'])), ['2026-01-05T08:00', '2026-01-06T08:00', '2026-01-07T08:00']);
assert.deepEqual(iso(run('2026-01-01', '2026-04-30', ['DTSTART:20260130T080000Z', 'RRULE:FREQ=MONTHLY;BYDAY=-1FR'])), ['2026-01-30T08:00', '2026-02-27T08:00', '2026-03-27T08:00', '2026-04-24T08:00']);
assert.deepEqual(iso(run('2026-01-01', '2026-05-30', ['DTSTART:20260131T080000Z', 'RRULE:FREQ=MONTHLY'])), ['2026-01-31T08:00', '2026-03-31T08:00']);
assert.deepEqual(iso(run('2026-01-01', '2028-12-30', ['DTSTART:20260315T080000Z', 'RRULE:FREQ=YEARLY'])), ['2026-03-15T08:00', '2027-03-15T08:00', '2028-03-15T08:00']);

// Tüm gün yerel gece yarısı başlar; bölünmüş satır, içteki uyarı ve iptal; bağlantı yalnız bilinen hizmetlerden
const g = run('2026-12-28T00:00Z', '2026-12-31T00:00Z', ['DTSTART;VALUE=DATE:20261229', 'SUMMARY:Bay', ' ram']);
assert.deepEqual([g[0].title, g[0].allDay, iso(g)[0]], ['Bayram', true, '2026-12-28T21:00']);
const l = run('2026-12-28', '2026-12-31', ['DTSTART:20261229T080000Z', 'DURATION:PT1H30M', 'BEGIN:VALARM', 'DESCRIPTION:https://zoom.us/yanlis', 'END:VALARM', 'DESCRIPTION:Gel\\nhttps://uni.zoom.us/j/123?pwd=a\\nson']);
assert.deepEqual([l[0].link, l[0].end - l[0].start], ['https://uni.zoom.us/j/123?pwd=a', 54e5]);
assert.equal(run('2026-12-28', '2026-12-31', ['DTSTART:20261229T080000Z', 'LOCATION:https://evilzoom.us.example.com/x'])[0].link, '');
assert.equal(run('2026-12-28', '2026-12-31', ['DTSTART:20261229T080000Z', 'STATUS:CANCELLED']).length, 0);
assert.equal(run('2026-01-01', '2027-01-01', ['DTSTART:20260105T080000Z', 'RRULE:FREQ=DAILY;INTERVAL=7;BYDAY=TU']).length, 0);   // hiç denk gelmeyen kural sonsuza dek aramaz
assert.deepEqual(icsEvents('bozuk', 0, 1), []);

// Tekrarsız RDATE: asıl an ile birlikte iki etkinlik
assert.deepEqual(iso(run('2026-01-01', '2026-02-01', ['DTSTART:20260105T080000Z', 'RDATE:20260110T080000Z,20260112T080000Z'])), ['2026-01-05T08:00', '2026-01-10T08:00', '2026-01-12T08:00']);
// Aylık BYMONTHDAY + BYDAY ikisine de uymalı (Cuma 13'ü), BYSETPOS BYMONTHDAY'e de uygulanır, aynı gün iki kez çıkmaz
assert.deepEqual(iso(run('2026-01-01', '2026-12-31', ['DTSTART:20260101T080000Z', 'RRULE:FREQ=MONTHLY;BYMONTHDAY=13;BYDAY=FR'])), ['2026-02-13T08:00', '2026-03-13T08:00', '2026-11-13T08:00']);
assert.deepEqual(iso(run('2026-01-01', '2026-03-01', ['DTSTART:20260101T080000Z', 'RRULE:FREQ=MONTHLY;BYMONTHDAY=27,28,29,30,31;BYSETPOS=-1'])), ['2026-01-31T08:00', '2026-02-28T08:00']);
assert.deepEqual(iso(run('2026-01-01', '2026-02-28', ['DTSTART:20260101T080000Z', 'RRULE:FREQ=MONTHLY;BYDAY=-1FR,-1FR'])), ['2026-01-30T08:00', '2026-02-27T08:00']);
// BYMONTH sırasız ve yinelenen yazılsa da sıralı üretilir
assert.deepEqual(iso(run('2026-01-01', '2026-04-01', ['DTSTART:20260101T080000Z', 'RRULE:FREQ=YEARLY;BYMONTH=6,3,3'])), ['2026-01-01T08:00', '2026-03-01T08:00'].slice(1));
// Kaçışlar tek geçişte çözülür: "\\n" bir ters bölü ile n'dir, "\n" satır sonu
assert.deepEqual(run('2026-01-01', '2026-02-01', ['DTSTART:20260105T080000Z', 'SUMMARY:a\\\\nb\\nc']).map(e => e.title), ['a\\nb\nc']);
// TZID başındaki "/" atılır
assert.deepEqual(iso(run('2027-01-01', '2027-01-02', ['DTSTART;TZID=/America/New_York:20270101T090000'])), ['2027-01-01T14:00']);
// 1970 öncesi başlangıçla haftalık tekrar
assert.deepEqual(iso(run('1969-12-30', '1970-01-05', ['DTSTART:19691231T080000Z', 'RRULE:FREQ=WEEKLY;BYDAY=WE,TH;COUNT=2'])), ['1969-12-31T08:00', '1970-01-01T08:00']);
// Tüm gün: yaz saati geçişini içeren ilk örnek 47 saat, sonraki örnek duvar saatiyle 48 saat sürer
const ay = run('2027-03-01', '2027-04-01', ['DTSTART;VALUE=DATE;TZID=America/New_York:20270313', 'DTEND;VALUE=DATE;TZID=America/New_York:20270315', 'RRULE:FREQ=WEEKLY;COUNT=2']);
assert.deepEqual(ay.map(e => (e.end - e.start) / 36e5), [47, 48]);
// Nesne anahtarı olarak tehlikeli adlar çökertmez
assert.equal(icsEvents('BEGIN:VEVENT\r\nUID:__proto__\r\n__proto__:x\r\nDTSTART;TZID=constructor:20260105T080000\r\nEND:VEVENT\r\nBEGIN:VEVENT\r\nUID:__proto__\r\nRECURRENCE-ID:20260105T080000Z\r\nDTSTART:20260105T080000Z\r\nEND:VEVENT', U('2026-01-01'), U('2026-02-01')).length, 2);
console.log('Takvim testleri geçti');
