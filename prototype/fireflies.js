// Kapalı adanın arkasında süzülen ateş böcekleri (island.html). Fareden kaçarlar ama adadan çıkmazlar.
{
  const seed = i => { const x = Math.sin(i * 127.1 + 3.7) * 43758.5; return x - Math.floor(x); };
  const COLORS = ['111,124,255', '39,211,180', '176,107,255'], NEAR = 90, GAP = 34;
  const still = matchMedia('(prefers-reduced-motion: reduce)'), at = [];
  let timer = 0, last = 0, mouse = null, cv;
  // Farenin çevresini açar: yakındakiler sırasını bozmadan dışa sıkışır, kenarda yer kalmadıysa öbür yana geçer
  const flee = (x, w) => {
    if (mouse === null) return x;
    let side = x < mouse ? -1 : 1;
    if ((side < 0 ? mouse : w - mouse) < GAP + 8) side = -side;
    const d = Math.abs(x - mouse);
    return d < NEAR ? mouse + side * (GAP + d * (NEAR - GAP) / NEAR) : x;
  };
  const paint = () => {
    const w = cv.offsetWidth, h = cv.offsetHeight, r = devicePixelRatio, now = performance.now(), s = now / 1000;
    if (!w || document.hidden) return;
    if (cv.width !== Math.round(w * r) || cv.height !== Math.round(h * r)) { cv.width = Math.round(w * r); cv.height = Math.round(h * r); }
    const c = cv.getContext('2d'), ease = 1 - Math.exp(-Math.min(.1, (now - last) / 1000) * 7), n = Math.round(w / 8.5);
    last = now;
    c.setTransform(r, 0, 0, r, 0, 0); c.clearRect(0, 0, w, h); c.globalCompositeOperation = 'lighter';
    for (let i = 0; i < n; i++) {
      // Her böceğin kendi dilimi var: ada baştan sona eşit dolar
      const home = (i + .5) / n * w + Math.sin(s * (.2 + .15 * seed(i)) + seed(i + 60) * 7) * 14, y = h / 2 + Math.sin(s * (.25 + .2 * seed(i + 20)) + seed(i + 80) * 7) * (h / 2 - 5);
      const to = Math.max(5, Math.min(w - 5, flee(home, w)));
      at[i] = at[i] === undefined ? to : at[i] + (to - at[i]) * ease;
      const x = at[i], a = .22 + .6 * Math.max(0, Math.sin(s * (.6 + .5 * seed(i + 40)) + seed(i + 100) * 7)), R = 6 + 10 * seed(i + 120), rgb = COLORS[i % 3];
      const g = c.createRadialGradient(x, y, 0, x, y, R);
      g.addColorStop(0, `rgba(${rgb},${a * .6})`); g.addColorStop(1, `rgba(${rgb},0)`);
      c.fillStyle = g; c.fillRect(x - R, y - R, 2 * R, 2 * R);
      c.fillStyle = `rgba(${rgb},${a})`; c.beginPath(); c.arc(x, y, 1.1, 0, 7); c.fill();
    }
  };
  const loop = () => { paint(); timer = still.matches ? 0 : setTimeout(loop, mouse === null && performance.now() - left > 900 ? 66 : 33); };   // fare yokken saniyede 15 kare
  let left = -1e9;
  // Fare yeri, hapın solundan px; null: fare gitti
  globalThis.fliesMouse = x => { if (x === null && mouse !== null) left = performance.now(); mouse = x; };
  // Hareket azaltılmışsa tek kare çizilir
  globalThis.setFlies = (canvas, on) => {
    cv = canvas;
    if (cv.hidden === !on) return;
    cv.hidden = !on; clearTimeout(timer); mouse = null;
    if (on) loop();
  };
}
