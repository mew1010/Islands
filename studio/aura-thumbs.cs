// Aura kartlarının küçük resimleri (prototype/aura/thumbs): efektin kendi çizimleri, 100 px'lik kartta okunacak kadar yakından ve elle yerleştirilmiş.
// mcs host/AuraFx.cs studio/aura-thumbs.cs -out:/tmp/aura-thumbs.exe && mono /tmp/aura-thumbs.exe <klasör>
// for f in <klasör>/*.ppm; do ffmpeg -y -i $f -vf scale=320:180:flags=area prototype/aura/thumbs/$(basename $f .ppm).png; done
// Kuzey ışıkları ve balonlar burada yok: onlar tests/AuraTest.cs dump çıktısından alınır.
using System;
using System.IO;
using System.Reflection;

static class AuraThumbs
{
    const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    static object Call(object on, Type type, string name, params object[] args) { return type.GetMethod(name, Any).Invoke(on, args); }
    static object Get(Type type, string name) { return type.GetField(name, Any).GetValue(null); }
    static AuraCanvas New(int w) { var q = new AuraCanvas(w, w * 9 / 16, 1280 / w); q.Outline = true; q.Floor = 999; return q; }

    static string dir;
    // x, y, w: tuvalden alınan 16:9 parça (mantıksal)
    static void Save(string id, AuraCanvas q, double x, double y, double w)
    {
        int x0 = (int)(x * q.K), y0 = (int)(y * q.K), pw = (int)(w * q.K) / 32 * 32, ph = pw * 9 / 16;
        var b = new byte[pw * ph * 3];
        for (int py = 0; py < ph; py++)
            for (int px = 0; px < pw; px++)
            {
                int sx = x0 + px, sy = y0 + py, p = sx >= 0 && sy >= 0 && sx < q.PW && sy < q.PH ? q.Buf[sy * q.PW + sx] : 0, a = 255 - ((p >> 24) & 255), i = (py * pw + px) * 3;
                b[i] = (byte)Math.Min(255, ((p >> 16) & 255) + 0x1a * a / 255);
                b[i + 1] = (byte)Math.Min(255, ((p >> 8) & 255) + 0x2a * a / 255);
                b[i + 2] = (byte)Math.Min(255, (p & 255) + 0x40 * a / 255);
            }
        using (var f = File.Create(Path.Combine(dir, id + ".ppm")))
        {
            var head = System.Text.Encoding.ASCII.GetBytes("P6\n" + pw + " " + ph + "\n255\n");
            f.Write(head, 0, head.Length);
            f.Write(b, 0, b.Length);
        }
    }
    static void Save(string id, AuraCanvas q) { Save(id, q, 0, 0, q.W); }

    static void Main(string[] args)
    {
        dir = args[0];
        Directory.CreateDirectory(dir);

        // Kar: x, y, tür, boy, açı, saydamlık
        AuraCanvas q = New(32);
        double[,] snow = { { 8.2, 6.6, 1, 1.7, 0.2, 1 }, { 22.6, 10.6, 0, 2.3, 0.45, 1 }, { 14.6, 14.2, 3, 0.3, 0.1, .95 }, { 29, 3.4, 3, 0, 0.3, .9 }, { 3.2, 14.8, 0, 0, 0.6, .9 }, { 16.2, 3, 2, 0, 0.2, .8 } };
        for (int i = 0; i < 26; i++) q.SoftDisc(AuraMath.Rand(7, i, 1) * 32, AuraMath.Rand(7, i, 2) * 18, .22 + .2 * AuraMath.Rand(7, i, 3), .22 + .2 * AuraMath.Rand(7, i, 3), 0xdce9fc, .55);
        for (int i = 0; i < snow.GetLength(0); i++) Call(null, typeof(SnowFx), "Crystal", q, snow[i, 0], snow[i, 1], (int)snow[i, 2], snow[i, 3], snow[i, 4], 1.0, snow[i, 5]);
        Save("snow", q);

        // Yağmur: yakın damla çizgileri ve alttaki sıçramalar
        q = New(48);
        for (int i = 0; i < 24; i++)
        {
            bool near = i % 3 == 0;
            double x = (i * 0.618034 + .05) % 1 * 50, y = 3 + (i * 0.754878 + .2) % 1 * 21, len = near ? 9.5 : 6, w = near ? .62 : .38, al = near ? 1 : .7;
            q.Seg(x + .19 * len, y - len, x, y, w, 0xa8c6e8, 0.02, al);
            q.Disc(x, y, w * .55, 0xf4f9ff, al);
        }
        double[,] splash = { { 9, 24, .07 }, { 24, 25, .13 }, { 39, 23.6, .09 } };
        for (int i = 0; i < 3; i++) for (int n = 0; n < 3; n++) Call(null, typeof(RainFx), "Crown", q, splash[i, 0], splash[i, 1], splash[i, 2], 1.5, .31 + i * .17);
        Save("rain", q);

        // Yapraklar: x, y, boy, açı, dönüş, biçim, renk
        q = New(48);
        var coats = (int[][])Get(typeof(LeavesFx), "Col");
        double[,] leaves = { { 12, 10, 7.4, 2.2, .95, 1, 0 }, { 33, 16, 7.2, .7, .9, 0, 1 }, { 21.5, 21, 5.4, -.5, .8, 2, 2 }, { 41.5, 6, 5.2, 1.9, .9, 1, 3 }, { 25.5, 5, 4.4, .3, .7, 0, 0 }, { 5, 22.5, 4.6, 1.1, .85, 0, 2 }, { 43.5, 24.5, 3.8, 2.6, .8, 2, 1 } };
        for (int i = 0; i < leaves.GetLength(0); i++) Call(null, typeof(LeavesFx), "Leaf", q, leaves[i, 0], leaves[i, 1], leaves[i, 2], leaves[i, 3], leaves[i, 4], (int)leaves[i, 5], coats[(int)leaves[i, 6] % coats.Length], 1.0);
        Save("leaves", q);

        // Kiraz: bir bütün çiçek ve uçuşan taç yaprakları
        q = New(48);
        for (int k = 0; k < 5; k++)
        {
            double a = k * AuraMath.Tau / 5 - Math.PI / 2;
            Call(null, typeof(BlossomFx), "Petal", q, 16 + Math.Cos(a) * 4.7, 13 + Math.Sin(a) * 4.7, 4.6, a, 1.0, 1.0);
        }
        for (int k = 0; k < 12; k++)
        {
            double a = k * AuraMath.Tau / 12, r = k % 2 == 0 ? 2.9 : 2.1, x = 16 + Math.Cos(a) * r, y = 13 + Math.Sin(a) * r;
            q.Seg(16, 13, x, y, .14, 0xb0567e, .8, .7);
            q.Disc(x, y, .34, 0xffd76a, 1);
        }
        double[,] petals = { { 34, 8, 4.4, .6, .9 }, { 39, 20, 4.2, 2.4, -.8 }, { 28.5, 21.5, 3.4, 1.2, .7 }, { 44.5, 11.5, 2.8, 2, .8 }, { 5, 23.5, 3.2, -.5, .75 }, { 26.5, 3.5, 2.6, 2.8, .8 } };
        for (int i = 0; i < petals.GetLength(0); i++) Call(null, typeof(BlossomFx), "Petal", q, petals[i, 0], petals[i, 1], petals[i, 2], petals[i, 3], petals[i, 4], 1.0);
        Save("blossom", q);

        // Ateş böcekleri: yakın katmanın hâlesi ve çekirdeği
        q = New(64);
        double[,] flies = { { 17, 14, 1 }, { 43, 22, 1 }, { 51, 8, .8 }, { 30, 29, .7 }, { 32, 7, .6 }, { 7, 28, .6 }, { 59, 31, .5 } };
        for (int i = 0; i < flies.GetLength(0); i++)
        {
            double x = flies[i, 0], y = flies[i, 1], s = flies[i, 2];
            q.Glow(x, y, 15 * s, 0xd8be38, .55 * s); q.Glow(x, y, 7 * s, 0xf7e268, .7 * s);
            q.SoftDisc(x, y, 2.6 * s, 2.6 * s, 0xf7e268, .7); q.SoftDisc(x, y, 1.6 * s, 1.6 * s, 0xfffdf0, 1);
        }
        Save("fireflies", q);

        // Karahindiba: x, y, açı, boy
        q = New(32);
        double[,] seeds = { { 9.5, 11.5, .25, 1.75 }, { 22, 12.6, .5, 1.45 }, { 28, 5.8, .1, .95 }, { 16.6, 5.4, .45, .9 }, { 3.6, 5, .3, .75 }, { 15.6, 15.8, .2, .7 } };
        for (int i = 0; i < seeds.GetLength(0); i++) for (int n = 0; n < 2; n++) Call(null, typeof(DandelionFx), "Seed", q, seeds[i, 0], seeds[i, 1], seeds[i, 2], seeds[i, 3], 1.0, false, i);
        Save("dandelion", q);

        // Yıldız kayması: üç iz ve seyrek yıldızlar
        q = New(64);
        for (int i = 0; i < 34; i++)
        {
            double r = i % 6 == 0 ? .5 : .26, x = AuraMath.Rand(5, i, 1) * 64, y = AuraMath.Rand(5, i, 2) * 36;
            q.SoftDisc(x, y, r, r, 0xf4f7ff, .9);
            if (i % 6 == 0) q.Glow(x, y, 2.4, 0xcfe0ff, .5);
        }
        double[,] trails = { { 25, 26, 30, 1 }, { 50, 16, 20, .7 }, { 53, 32, 14, .5 } };
        for (int i = 0; i < 3; i++)
        {
            double x = trails[i, 0], y = trails[i, 1], l = trails[i, 2], s = trails[i, 3], bx = x + l * .82, by = y - l * .57;
            q.Seg(x, y, bx, by, 2.2 * s, 0x9fd8ff, .5, 0);
            q.Seg(x, y, x + l * .55, y - l * .38, 1.1 * s, 0xdff3ff, 1, 0);
            q.Glow(x, y, 6.5 * s, 0x9fd8ff, .8); q.Disc(x, y, 1.1 * s, 0xffffff, 1);
        }
        Save("meteors", q);

        // Kuşlar: sürünün önü
        q = New(200); q.Floor = 111;
        AuraEffect fx = AuraEffect.Create("birds");
        fx.Draw(q, 6.1, 3, 0);
        Save("birds", q, 84, 20, 104);

        // Kelebekler: x, y, boy, yön, kanat açıklığı, renk
        q = New(64);
        fx = AuraEffect.Create("butterflies");
        var wings = (int[][])Get(typeof(ButterfliesFx), "Coats");
        double[,] flutter = { { 18, 19, 12.5, .5, .25, 0 }, { 44, 14, 10.5, -.45, .3, 1 }, { 39, 29, 5.6, .7, .35, 2 }, { 57, 28, 5.6, .2, .3, 4 } };
        for (int i = 0; i < flutter.GetLength(0); i++) Call(fx, typeof(ButterfliesFx), "Fly", q, wings[(int)flutter[i, 5]], flutter[i, 0], flutter[i, 1], flutter[i, 2], flutter[i, 3], flutter[i, 4], 1.0);
        Save("butterflies", q);

        // Köpükler: x, y, yarıçap
        q = New(64);
        double[,] bubbles = { { 19, 20, 11.5 }, { 45, 13, 8.5 }, { 40, 29, 4.6 }, { 57, 27, 5.6 }, { 33, 5.5, 3 }, { 5, 6, 3.6 }, { 59, 5, 2.4 } };
        for (int i = 0; i < bubbles.GetLength(0); i++) for (int n = 0; n < 2; n++) Call(null, typeof(BubblesFx), "Bubble", q, bubbles[i, 0], bubbles[i, 1], bubbles[i, 2], 1.0, 9.0, i + 3);
        Save("bubbles", q);

        // Denizanaları
        q = New(200); q.Floor = 111;
        AuraEffect.Create("jellyfish").Draw(q, 2.3, 3, 0);
        Save("jellyfish", q, 26, 34, 136);

        // Camdaki damlalar: x, y, yarıçap, süzülme hızı
        q = New(48);
        double[,] drops = { { 13, 12, 5, 0 }, { 32, 17, 4.4, 45 }, { 42, 7, 3.2, 0 }, { 23, 22.5, 2.8, 0 }, { 5, 22, 2.6, 0 }, { 24, 5, 2, 0 }, { 43.5, 21.5, 2.4, 0 }, { 37, 25, 1.2, 0 }, { 17.5, 20, 1.1, 0 }, { 4, 5, 1.4, 0 }, { 32, 6, .9, 0 }, { 32.3, 3, .6, 0 }, { 14, 24.5, .8, 0 } };
        Type drop = typeof(RaindropsFx).GetNestedType("Drop", Any);
        for (int i = 0; i < drops.GetLength(0); i++)
        {
            object d = Activator.CreateInstance(drop, true);
            string[] names = { "X", "Y", "R", "V" };
            for (int n = 0; n < 4; n++) drop.GetField(names[n]).SetValue(d, drops[i, n]);
            drop.GetField("Age").SetValue(d, 1.0); drop.GetField("Seed").SetValue(d, i * 37); drop.GetField("Slide").SetValue(d, drops[i, 3] > 0);
            for (int n = 0; n < 2; n++) Call(null, typeof(RaindropsFx), "Paint", q, d);
        }
        Save("raindrops", q);
    }
}
