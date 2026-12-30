// Kapalı adadaki hava: yazının arkasında yağan yağmur, kar, geçen bulut (island.html). Saniyede en çok 15 kare çizilir.
{
  const seed = i => { const x = Math.sin(i * 127.1 + 3.7) * 43758.5; return x - Math.floor(x); };
  const glow = (c, x, y, r, rgb, a) => { const g = c.createRadialGradient(x, y, 0, x, y, r); g.addColorStop(0, `rgba(${rgb},${a})`); g.addColorStop(1, `rgba(${rgb},0)`); c.fillStyle = g; c.fillRect(x - r, y - r, 2 * r, 2 * r); };
  const rain = (c, w, h, s) => {
    c.strokeStyle = 'rgba(140,190,255,.55)'; c.lineWidth = 1; c.beginPath();
    for (let i = 0; i < w / 11; i++) { const y = (seed(i) + s * (1.5 + seed(i + 50))) % 1 * (h + 10) - 8, x = (i + seed(i + 9)) * 11 - y * .18; c.moveTo(x, y); c.lineTo(x - 1.2, y + 6); }
    c.stroke();
  };
  const clouds = (c, w, h, s, a) => { for (let i = 0; i < 4; i++) { const x = ((i / 4 + seed(i) * .15) * (w + 120) + s * (3 + i)) % (w + 120) - 60; glow(c, x, h * (.2 + .5 * seed(i + 4)), 38, '190,205,225', a); glow(c, x + 24, h * (.35 + .4 * seed(i + 7)), 30, '190,205,225', a * .8); } };
  const draw = {
    sun: (c, w, h, s) => glow(c, 22, h / 2, 62 + 6 * Math.sin(s * .8), '255,190,70', .3 + .05 * Math.sin(s * .8)),
    moon: (c, w, h, s) => { glow(c, 22, h / 2, 46, '170,190,255', .22); for (let i = 0; i < w / 22; i++) { c.fillStyle = `rgba(255,255,255,${.25 + .35 * Math.abs(Math.sin(s * (.4 + seed(i)) + i))})`; c.fillRect((i + seed(i)) * 22, 4 + seed(i + 30) * (h - 12), 1.3, 1.3); } },
    part: (c, w, h, s) => { draw.sun(c, w, h, s); clouds(c, w, h, s, .17); },
    partN: (c, w, h, s) => { draw.moon(c, w, h, s); clouds(c, w, h, s, .15); },
    cloud: (c, w, h, s) => clouds(c, w, h, s, .26),
    fog: (c, w, h, s) => { for (let i = 0; i < 3; i++) { const x = Math.sin(s * .25 + i * 2) * 26, y = h * (.25 + i * .27), g = c.createLinearGradient(0, 0, w, 0); g.addColorStop(0, 'rgba(210,220,230,0)'); g.addColorStop(.5, 'rgba(210,220,230,.17)'); g.addColorStop(1, 'rgba(210,220,230,0)'); c.fillStyle = g; c.fillRect(x, y - 3, w, 6); } },
    rain: (c, w, h, s) => { clouds(c, w, h * .5, s, .14); rain(c, w, h, s); },
    snow: (c, w, h, s) => { c.fillStyle = 'rgba(255,255,255,.7)'; for (let i = 0; i < w / 10; i++) { const y = (seed(i) + s * (.16 + .12 * seed(i + 50))) % 1 * (h + 6) - 3; c.beginPath(); c.arc((i + seed(i + 9)) * 10 + 3 * Math.sin(s + i), y, .8 + .7 * seed(i + 20), 0, 7); c.fill(); } },
    storm: (c, w, h, s) => { const f = s % 7; if (f < .12 || f > .25 && f < .4) { c.fillStyle = 'rgba(200,215,255,.28)'; c.fillRect(0, 0, w, h); } clouds(c, w, h, s, .16); rain(c, w, h, s); },
  };
  const slow = new Set(['sun', 'part', 'cloud', 'fog', 'moon', 'partN']), still = matchMedia('(prefers-reduced-motion: reduce)');
  let timer = 0, now = '';
  // kind boşsa durur; hareket azaltılmışsa tek kare çizilir
  globalThis.setSky = (cv, kind) => {
    if (!draw[kind]) kind = '';
    if (kind === now) return;
    now = kind; clearInterval(timer); cv.hidden = !kind;
    if (!kind) return;
    const paint = () => {
      const w = cv.offsetWidth, h = cv.offsetHeight, r = devicePixelRatio, c = cv.getContext('2d');
      if (!w || document.hidden) return;
      if (cv.width !== Math.round(w * r) || cv.height !== Math.round(h * r)) { cv.width = Math.round(w * r); cv.height = Math.round(h * r); }
      c.setTransform(r, 0, 0, r, 0, 0); c.clearRect(0, 0, w, h);
      draw[kind](c, w, h, performance.now() / 1000);
    };
    paint();
    if (!still.matches) timer = setInterval(paint, slow.has(kind) ? 160 : 66);
  };
}
