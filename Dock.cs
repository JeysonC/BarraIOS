// BarraIOS - Dock inferior estilo Mac, con el mismo estilo negro de la Isla
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace BarraIOS
{
    class AppDock
    {
        public string Ruta = "", Clave = "", Nombre = "";
        public string Args = "", IconoRes = ""; // argumentos e icono propios (apps con "relanzador", p. ej. Git Bash)
        public Bitmap Icono;
        public bool Fijada, Inicio;
        public readonly List<IntPtr> Ventanas = new List<IntPtr>();
        public bool Activa, Atencion;
        public DateTime LanzadaEn = DateTime.MinValue; // abierta desde el dock   // app en primer plano / pide atención (como el naranja de Windows)
        public float Raya, VRaya;       // indicador: 0 = punto, 1 = rayita de app activa (animado)
        public float Escala = 1, VEscala, X, XA = -1, VX, DX; // DX = posición dibujada (con separación)
        public float PL = float.NaN, PR = float.NaN, PT = float.NaN, PB = float.NaN; // bordes en píxeles enteros (con histéresis)
    }

    // =====================================================================
    //  Medidas y dibujo del dock
    // =====================================================================
    class DockVista
    {
        public readonly float s, icono, pad, gap, sepAncho, cabeza, pillH, margenAbajo, lateral, radio;
        public readonly List<AppDock> fijadas = new List<AppDock>();
        public readonly List<AppDock> abiertas = new List<AppDock>();
        public readonly List<AppDock> todos = new List<AppDock>();
        public readonly AppDock inicio = new AppDock();
        public int ancho = 2, alto = 2;
        public RectangleF pill;
        public PointF raton;
        public float rx, vrx;
        float pL = float.NaN, pR = float.NaN, vL, vR; // bordes de la pastilla (animados)   // X del cursor suavizada: el dock no copia los micro-temblores de la mano

        public void Entrar(float x) { if (!dentro) { rx = x; vrx = 0; } }
        public bool dentro, arrastrando, sinTip;
        public AppDock hover, presionado;
        readonly Font fTip, fLetra;
        // Evita el parpadeo de los bordes al escalar imágenes en GDI+
        static readonly ImageAttributes bordes = Bordes();
        static ImageAttributes Bordes() { ImageAttributes ia = new ImageAttributes(); ia.SetWrapMode(WrapMode.TileFlipXY); return ia; }

        public DockVista(float escala)
        {
            s = escala;
            icono = 46 * s; pad = 9 * s; gap = 8 * s; sepAncho = 15 * s;
            cabeza = Math.Max(64 * s, 50 * E.Dpi); pillH = 64 * s; margenAbajo = 8 * s; lateral = 40 * s; radio = 22 * s;
            inicio.Inicio = true; inicio.Nombre = "Inicio";
            fTip = FuenteTip(12f * E.Dpi); // misma letra y tamaño que la de Windows 11, sin importar el tamaño del dock
            fLetra = Fuente(20 * s, FontStyle.Bold);
        }

        // Windows 11 usa "Segoe UI Variable" en la barra de tareas; si no está, Segoe UI
        static Font FuenteTip(float px)
        {
            foreach (string n in new string[] { "Segoe UI Variable Text", "Segoe UI Variable Display", "Segoe UI" })
                try { using (FontFamily f = new FontFamily(n)) return new Font(f, px, FontStyle.Regular, GraphicsUnit.Pixel); } catch { }
            return Fuente(px, FontStyle.Regular);
        }

        static Font Fuente(float px, FontStyle st)
        {
            try { return new Font(new FontFamily("Segoe UI"), px, st, GraphicsUnit.Pixel); }
            catch { return new Font(FontFamily.GenericSansSerif, px, st, GraphicsUnit.Pixel); }
        }

        public void Ordenar()
        {
            todos.Clear();
            todos.Add(inicio);
            todos.AddRange(fijadas);
            todos.AddRange(abiertas);
        }

        public void Layout()
        {
            float x = lateral + pad;
            foreach (AppDock a in todos)
            {
                if (abiertas.Count > 0 && a == abiertas[0]) x += sepAncho;
                a.X = x + icono / 2;
                if (a.XA < 0) a.XA = a.X;
                x += icono + gap;
            }
            float pw = x - gap + pad - lateral;
            ancho = (int)Math.Ceiling(pw + 2 * lateral);
            alto = (int)Math.Ceiling(cabeza + pillH + margenAbajo);
            pillBase = new RectangleF(lateral, cabeza, pw, pillH);
            pill = pillBase;
        }

        RectangleF pillBase;

        // Los iconos que crecen empujan a sus vecinos (como en el dock de Mac).
        // La escala se calcula con las posiciones de reposo, así no hay realimentación ni temblor.
        public void Espaciar()
        {
            // Anclado al cursor (como el dock de Mac): el icono bajo el ratón se queda quieto,
            // los de la izquierda se abren hacia la izquierda y los de la derecha hacia la derecha.
            float total = 0;
            if (modoMac) foreach (AppDock a in todos) total += icono * (a.Escala - 1);
            float ancla = modoMac ? Acumulado(rx) : 0;
            foreach (AppDock a in todos)
                a.DX = modoMac ? a.XA + Acumulado(a.XA) - ancla : a.XA;
            // La pastilla usa sus bordes animados (resorte propio) y se dibuja con bordes suavizados,
            // sin redondear a píxeles: así se desliza de forma continua al crecer y encoger
            if (float.IsNaN(pL)) { pL = pillBase.X - ancla; pR = pL + pillBase.Width + total; }
            pill = RectangleF.FromLTRB(pL, pillBase.Y, pR, pillBase.Bottom);
        }

        // Espacio extra acumulado a la izquierda de la posición x (continuo, sin saltos)
        float Acumulado(float x)
        {
            float slot = icono + gap, c = 0;
            foreach (AppDock a in todos)
            {
                float e = icono * (a.Escala - 1);
                if (e <= 0) continue;
                float f = (x - (a.XA - slot / 2)) / slot;
                c += e * Math.Max(0, Math.Min(1, f));
            }
            return c;
        }

        // Efecto al pasar el ratón: false = estilo iPad (solo crece el icono señalado, nada más se mueve)
        //                           true  = estilo Mac (efecto lupa: los vecinos crecen y se apartan)
        public bool modoMac = Config.LeerInt("DockEfecto", 0) == 1;
        // Fondo: 0 = negro, 1 = transparente mate oscuro, 2 = transparente mate claro (desenfoque de Windows detrás)
        public int fondo = Config.LeerInt("DockFondo", 0);
        public Action<Graphics, GraphicsPath> PintarVidrio; // fondo desenfocado dentro de la pastilla
        const float ESCALA_IPAD = 1.18f;
        AppDock senalado; // icono señalado en modo iPad (con histéresis entre iconos)

        AppDock Senalado()
        {
            if (!dentro || arrastrando || raton.Y < pill.Y - icono * 0.6f) { senalado = null; return null; }
            float slot = icono + gap;
            // se mantiene el actual hasta alejarse claramente: un temblor en el borde no alterna entre dos iconos
            if (senalado != null && todos.Contains(senalado) && Math.Abs(raton.X - senalado.XA) <= slot / 2 + 4 * s) return senalado;
            senalado = null;
            foreach (AppDock a in todos)
                if (Math.Abs(raton.X - a.XA) <= slot / 2) { senalado = a; break; }
            return senalado;
        }

        float Objetivo(AppDock a)
        {
            if (arrastrando) return a == presionado ? ESCALA_IPAD : 1;
            if (!dentro) return 1;
            if (!modoMac) return a == senalado ? ESCALA_IPAD : 1;
            float d = rx - a.XA;
            return 1 + 0.35f * (float)Math.Exp(-(d * d) / (icono * icono * 1.3f));
        }

        // Cuánto sube el icono al crecer (en iPad "flota" un poco más)
        float Elevacion(AppDock a) { return (a.Escala - 1) * (modoMac ? 6 : 28) * s; }

        // Devuelve true mientras algo se sigue moviendo
        public bool Animar(float dt)
        {
            bool mov = false;
            if (dentro && Resorte(ref rx, ref vrx, raton.X, dt, 0.11f, 1.0f, 0.05f, 2f)) mov = true;
            if (!modoMac) Senalado();
            foreach (AppDock a in todos)
            {
                float t = Objetivo(a);
                // iPad: crece con un leve rebote, como el efecto del puntero en iPadOS. Mac: sin rebote.
                bool ok = modoMac ? Resorte(ref a.Escala, ref a.VEscala, t, dt, 0.15f, 1.0f, 0.0015f, 0.02f)
                                  : Resorte(ref a.Escala, ref a.VEscala, t, dt, 0.26f, 0.72f, 0.0015f, 0.02f);
                if (ok) mov = true;
                if (Resorte(ref a.XA, ref a.VX, a.X, dt, 0.28f, 1.0f, 0.25f, 4f)) mov = true;
                if (Resorte(ref a.Raya, ref a.VRaya, a.Activa ? 1 : 0, dt, 0.22f, 1.0f, 0.004f, 0.05f)) mov = true;
            }
            // Bordes de la pastilla: siguen a los iconos con un resorte suave y sin rebote
            float total = 0;
            if (modoMac) foreach (AppDock a in todos) total += icono * (a.Escala - 1);
            float tL = pillBase.X - (modoMac ? Acumulado(rx) : 0), tR = tL + pillBase.Width + total;
            if (float.IsNaN(pL)) { pL = tL; pR = tR; vL = vR = 0; }
            if (Resorte(ref pL, ref vL, tL, dt, 0.10f, 1.0f, 0.02f, 1f)) mov = true;
            if (Resorte(ref pR, ref vR, tR, dt, 0.10f, 1.0f, 0.02f, 1f)) mov = true;
            return mov;
        }

        // Resorte por tiempo real: "respuesta" en segundos y amortiguación (1 = sin rebote)
        static bool Resorte(ref float c, ref float v, float t, float dt, float respuesta, float amort, float tolPos, float tolVel)
        {
            float w0 = (float)(2 * Math.PI / respuesta);
            float k = w0 * w0, d = 2 * amort * w0;
            int pasos = Math.Max(1, (int)Math.Ceiling(dt / 0.002f));
            float h = dt / pasos;
            for (int i = 0; i < pasos; i++) { v += (k * (t - c) - d * v) * h; c += v * h; }
            if (Math.Abs(t - c) < tolPos && Math.Abs(v) < tolVel) { c = t; v = 0; return false; }
            return true;
        }

        public AppDock Buscar(PointF p)
        {
            if (p.Y < pill.Y - icono * 0.5f || p.Y > pill.Bottom) return null;
            foreach (AppDock a in todos)
                if (Math.Abs(p.X - a.DX) <= (icono * a.Escala + gap) / 2) return a;
            return null;
        }

        // Zona que "atrapa" el ratón: la pastilla y el espacio de arriba hasta donde crecen los iconos
        public RectangleF ZonaRaton()
        {
            float arriba = pill.Y - (icono * 0.4f + 12 * s);
            float x0 = Math.Min(pill.X, pillBase.X), x1 = Math.Max(pill.Right, pillBase.Right);
            return new RectangleF(x0, arriba, x1 - x0, pill.Bottom - arriba);
        }

        public void Dibujar(Graphics g)
        {
            Espaciar();
            // Casi invisible (alfa 1) pero no transparente: así Windows no deja "atravesar"
            // el dock por las esquinas de los iconos y el ratón no entra y sale sin parar
            using (SolidBrush casi = new SolidBrush(Color.FromArgb(1, 0, 0, 0)))
            {
                SmoothingMode sm = g.SmoothingMode;
                g.SmoothingMode = SmoothingMode.None;
                g.FillRectangle(casi, ZonaRaton());
                g.SmoothingMode = sm;
            }
            if (fondo == 0)
            {
                // Sombra suave y pastilla negra (mismo estilo que la isla)
                for (int i = 3; i >= 1; i--)
                    D.Llenar(g, Color.FromArgb(18, 0, 0, 0), new RectangleF(pill.X - i * s, pill.Y - i * s + 2 * s, pill.Width + 2 * i * s, pill.Height + 2 * i * s), radio + i * s);
                D.Llenar(g, Color.FromArgb(232, 12, 12, 14), pill, radio);
            }
            else
            {
                // Vidrio esmerilado: fondo desenfocado dentro de la pastilla (bordes suavizados) y un tinte encima
                for (int i = 2; i >= 1; i--)
                    D.Llenar(g, Color.FromArgb(10, 0, 0, 0), new RectangleF(pill.X - i * s, pill.Y - i * s + 2 * s, pill.Width + 2 * i * s, pill.Height + 2 * i * s), radio + i * s);
                if (PintarVidrio != null)
                    using (GraphicsPath forma = D.Redondo(pill, radio)) PintarVidrio(g, forma);
                D.Llenar(g, fondo == 1 ? Color.FromArgb(120, 22, 22, 26) : Color.FromArgb(110, 245, 245, 250), pill, radio);
            }
            using (Pen borde = new Pen(fondo == 2 ? Color.FromArgb(110, 255, 255, 255) : Color.FromArgb(fondo == 1 ? 55 : 40, 255, 255, 255), 1 * s))
            using (GraphicsPath p = D.Redondo(new RectangleF(pill.X + 0.5f, pill.Y + 0.5f, pill.Width - 1, pill.Height - 1), radio))
                g.DrawPath(borde, p);

            if (abiertas.Count > 0)
            {
                float sx = (float)Math.Round(abiertas[0].DX - icono * abiertas[0].Escala / 2 - (gap + sepAncho) / 2) + 0.5f;
                using (Pen sep = new Pen(fondo == 2 ? Color.FromArgb(55, 0, 0, 0) : Color.FromArgb(60, 255, 255, 255), 1 * s))
                    g.DrawLine(sep, sx, pill.Y + 14 * s, sx, pill.Bottom - 14 * s);
            }

            foreach (AppDock a in todos)
                if (!(arrastrando && a == presionado)) Icono(g, a);
            if (arrastrando && presionado != null) Icono(g, presionado);

            if (hover != null && dentro && !arrastrando && !sinTip)
            {
                // Etiqueta como la de la barra de Windows 11: gris oscuro, esquinas suaves y borde fino
                string n = hover.Nombre;
                float d = E.Dpi;
                float tw = (float)Math.Ceiling(g.MeasureString(n, fTip).Width + 20 * d), th = (float)Math.Round(31 * d);
                float arriba = pill.Y + pad + icono - Elevacion(hover) - icono * hover.Escala;
                if (!float.IsNaN(hover.PT)) arriba = hover.PT;
                float centro = float.IsNaN(hover.PL) ? hover.DX : (hover.PL + hover.PR) / 2;
                float tx = (float)Math.Round(Math.Max(2, Math.Min(ancho - tw - 2, centro - tw / 2)));
                RectangleF tr = new RectangleF(tx, (float)Math.Max(1, Math.Round(arriba - 10 * d - th)), tw, th);
                // Mismo tono que la pastilla del dock (negro, mate oscuro o mate claro)
                Color fondoTip = fondo == 0 ? Color.FromArgb(240, 12, 12, 14)
                               : fondo == 1 ? Color.FromArgb(240, 38, 38, 44)
                               : Color.FromArgb(245, 238, 238, 243);
                Color bordeTip = fondo == 2 ? Color.FromArgb(45, 0, 0, 0) : Color.FromArgb(fondo == 1 ? 55 : 40, 255, 255, 255);
                Color textoTip = fondo == 2 ? Color.FromArgb(28, 28, 32) : Color.White;
                // El texto se dibuja en una imagen aparte, con fondo opaco: así se puede usar ClearType
                // (el suavizado nítido de Windows), que no funciona sobre fondos transparentes
                fondoTip = Color.FromArgb(255, fondoTip);
                int bw = Math.Max(1, (int)tr.Width), bh = Math.Max(1, (int)tr.Height);
                using (Bitmap bmp = new Bitmap(bw, bh, PixelFormat.Format32bppArgb))
                {
                    using (Graphics gb = Graphics.FromImage(bmp))
                    using (SolidBrush tb = new SolidBrush(textoTip))
                    using (StringFormat sf = new StringFormat(StringFormatFlags.NoWrap))
                    {
                        gb.Clear(fondoTip);
                        gb.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                        sf.Alignment = StringAlignment.Center; sf.LineAlignment = StringAlignment.Center;
                        gb.DrawString(n, fTip, tb, new RectangleF(0, -0.5f * d, bw, bh), sf);
                    }
                    using (TextureBrush tex = new TextureBrush(bmp, WrapMode.Clamp))
                    using (GraphicsPath fp = D.Redondo(tr, 6 * d))
                    {
                        tex.TranslateTransform(tr.X, tr.Y);
                        g.FillPath(tex, fp);
                    }
                }
                using (GraphicsPath bp = D.Redondo(new RectangleF(tr.X + 0.5f, tr.Y + 0.5f, tr.Width - 1, tr.Height - 1), 6 * d))
                using (Pen bpen = new Pen(bordeTip, 1)) g.DrawPath(bpen, bp);
            }
        }

        static float Ajustar(float actual, float exacto)
        {
            if (float.IsNaN(actual) || Math.Abs(exacto - actual) >= 0.75f) return (float)Math.Round(exacto);
            return actual;
        }

        void Icono(Graphics g, AppDock a)
        {
            float sz = icono * a.Escala;
            float cx = (arrastrando && a == presionado) ? raton.X : a.DX;
            float fondo = pill.Y + pad + icono - Elevacion(a); // sube un poco al crecer
            // Píxeles enteros: un icono quieto o que se desplaza nunca se redibuja "a medio píxel",
            // así no titila. La histéresis evita que salte entre dos píxeles con movimientos mínimos.
            // Cada borde se ajusta por separado: al crecer, los cuatro lados avanzan de forma pareja
            // y el icono no "cabecea" (antes el tamaño y la posición saltaban en cuadros distintos)
            a.PL = Ajustar(a.PL, cx - sz / 2);
            a.PR = Ajustar(a.PR, cx + sz / 2);
            a.PT = Ajustar(a.PT, fondo - sz);
            a.PB = Ajustar(a.PB, fondo);
            RectangleF r = RectangleF.FromLTRB(a.PL, a.PT, Math.Max(a.PL + 1, a.PR), Math.Max(a.PT + 1, a.PB));
            cx = (r.Left + r.Right) / 2;


            if (!modoMac && a.Escala > 1.005f)
            {
                // Sombra suave bajo el icono que "flota" (estilo iPad)
                float k = Math.Max(0, Math.Min(1, (a.Escala - 1) / (ESCALA_IPAD - 1)));
                for (int i = 3; i >= 1; i--)
                    using (SolidBrush b = new SolidBrush(Color.FromArgb((int)(22 * k), 0, 0, 0)))
                        g.FillEllipse(b, cx - r.Width * (0.30f + 0.06f * i), r.Bottom - 1 * s - i * 1.5f * s, r.Width * (0.60f + 0.12f * i), (4 + 3 * i) * s);
            }
            if (a.Atencion)
            {
                // La app pide atención: fondo naranja suave detrás del icono, como en la barra de Windows
                RectangleF hr = RectangleF.Inflate(r, 4 * s, 4 * s);
                D.Llenar(g, Color.FromArgb(95, 247, 99, 12), hr, hr.Width * 0.26f);
            }
            if (a.Inicio) Logo(g, r);
            else if (a.Icono != null)
                g.DrawImage(a.Icono, new PointF[] { new PointF(r.X, r.Y), new PointF(r.Right, r.Y), new PointF(r.X, r.Bottom) },
                            new RectangleF(0, 0, a.Icono.Width, a.Icono.Height), GraphicsUnit.Pixel, bordes);
            else
            {
                D.Llenar(g, Color.FromArgb(58, 58, 60), r, sz * 0.23f);
                string l = a.Nombre.Length > 0 ? a.Nombre.Substring(0, 1).ToUpper() : "?";
                D.Texto(g, l, fLetra, Color.White, r, StringAlignment.Center, StringAlignment.Center);
            }
            if (a.Ventanas.Count > 0 || a.Atencion)
            {
                // Punto para las apps abiertas; rayita más larga para la que estás usando (como en Windows 11)
                float k = Math.Max(0, Math.Min(1, a.Raya));
                float alto = 4.4f * s, largo = alto + (15 * s - alto) * k;
                int al = (int)(150 + 105 * k);
                Color col = a.Atencion ? Color.FromArgb(255, 247, 99, 12)
                          : fondo == 2 ? Color.FromArgb(al, 30, 30, 34) : Color.FromArgb(al, 255, 255, 255);
                RectangleF ind = new RectangleF(cx - largo / 2, pill.Bottom - 4.5f * s - alto / 2, largo, alto);
                D.Llenar(g, col, ind, alto / 2);
            }
        }

        static void Logo(Graphics g, RectangleF r)
        {
            D.Llenar(g, Color.FromArgb(40, 40, 44), r, r.Width * 0.23f);
            float L = r.Width * 0.44f, sep = L * 0.08f, q = (L - sep) / 2;
            float x0 = r.X + (r.Width - L) / 2, y0 = r.Y + (r.Height - L) / 2;
            using (LinearGradientBrush b = new LinearGradientBrush(new RectangleF(x0, y0, L, L), Color.FromArgb(90, 205, 255), Color.FromArgb(0, 105, 225), 45f))
            {
                g.FillRectangle(b, x0, y0, q, q);
                g.FillRectangle(b, x0 + q + sep, y0, q, q);
                g.FillRectangle(b, x0, y0 + q + sep, q, q);
                g.FillRectangle(b, x0 + q + sep, y0 + q + sep, q, q);
            }
        }
    }

#if !PREVIEW
    // =====================================================================
    //  Ventana del dock
    // =====================================================================
    class Dock : Form
    {
        [StructLayout(LayoutKind.Sequential)] struct PUNTO { public int x, y; }
        [StructLayout(LayoutKind.Sequential)] struct TAM { public int cx, cy; }
        [StructLayout(LayoutKind.Sequential)] struct MEZCLA { public byte op, flags, alfa, formato; }
        [StructLayout(LayoutKind.Sequential)] struct RECT { public int left, top, right, bottom; }
        [StructLayout(LayoutKind.Sequential)]
        struct APPBARDATA { public int cbSize; public IntPtr hWnd; public int uCallbackMessage; public int uEdge; public RECT rc; public IntPtr lParam; }
        [StructLayout(LayoutKind.Sequential)]
        struct ICONINFO { public bool fIcon; public int xHot, yHot; public IntPtr hbmMask, hbmColor; }
        [StructLayout(LayoutKind.Sequential)]
        struct BITMAPINFOHEADER
        {
            public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount;
            public uint biCompression, biSizeImage; public int biXPels, biYPels; public uint biClrUsed, biClrImportant;
        }
        delegate bool EnumProc(IntPtr h, IntPtr l);

        [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref PUNTO pos, ref TAM tam, IntPtr hdcSrc, ref PUNTO src, int key, ref MEZCLA blend, int flags);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")] static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint lines, byte[] bits, ref BITMAPINFOHEADER bi, uint usage);
        [DllImport("shell32.dll")] static extern IntPtr SHAppBarMessage(int msg, ref APPBARDATA d);
        [DllImport("user32.dll")] static extern int RegisterWindowMessage(string s);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll", EntryPoint = "IsWindow")] static extern bool ExisteVentana(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int idx);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextLength(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder sb, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern bool EndTask(IntPtr h, bool apagado, bool forzar);

        // Cerrar una ventana. Las abiertas "como administrador" no aceptan mensajes de un programa normal
        // (protección de Windows): a esas se les pide cerrar con EndTask, como hace el Administrador de tareas
        static void CerrarVentanaSegura(IntPtr h)
        {
            if (!PostMessage(h, 0x10, IntPtr.Zero, IntPtr.Zero)) // WM_CLOSE
                try { EndTask(h, false, false); } catch { }
        }
        [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int val, int size);
        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder sb, ref int size);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint PrivateExtractIcons(string file, int idx, int cx, int cy, IntPtr[] icons, int[] ids, uint n, uint flags);
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
        [DllImport("user32.dll")] static extern bool GetIconInfo(IntPtr h, out ICONINFO ii);

        const int ABM_NEW = 0, ABM_REMOVE = 1, ABM_QUERYPOS = 2, ABM_SETPOS = 3, ABM_GETSTATE = 4, ABM_SETSTATE = 10;
        const int ABE_BOTTOM = 3, ABN_POSCHANGED = 1, ABN_FULLSCREENAPP = 2;

        DockVista v;
        float s;
        static readonly int[] TAMANOS = { 70, 85, 100, 115, 130 };

        static float EscalaDock()
        {
            int t = Config.LeerInt("DockTamano", 100);
            return E.Dpi * Math.Max(60, Math.Min(150, t)) / 100f;
        }
        readonly System.Windows.Forms.Timer refresco, anim;
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        readonly Dictionary<string, Bitmap> cacheIconos = new Dictionary<string, Bitmap>();
        readonly Dictionary<uint, string> cachePid = new Dictionary<uint, string>();
        readonly Dictionary<uint, string> cacheAumid = new Dictionary<uint, string>();
        readonly Dictionary<IntPtr, string[]> cacheRelanzar = new Dictionary<IntPtr, string[]>();
        readonly Dictionary<IntPtr, int> relanzarVisto = new Dictionary<IntPtr, int>();

        // =====================================================================
        //  Apps de la Microsoft Store (WhatsApp, Calculadora, Configuración…)
        //  Se identifican por su AppUserModelID y se abren con shell:AppsFolder
        // =====================================================================
        const string APPS = "shell:AppsFolder\\";

        [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem
        {
            void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
            void GetParent(out IShellItem ppsi);
            void GetDisplayName(uint sigdn, out IntPtr name);
            void GetAttributes(uint mask, out uint attribs);
            void Compare(IShellItem psi, uint hint, out int order);
        }

        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItemImageFactory
        {
            [PreserveSig] int GetImage(TAMANO size, uint flags, out IntPtr hbmp);
        }

        [StructLayout(LayoutKind.Sequential)] struct TAMANO { public int cx, cy; }

        [StructLayout(LayoutKind.Sequential)]
        struct PROPERTYKEY { public Guid fmtid; public uint pid; }

        [StructLayout(LayoutKind.Sequential)]
        struct PROPVARIANT { public ushort vt, r1, r2, r3; public IntPtr p, p2; }

        [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPropertyStore
        {
            void GetCount(out uint c);
            void GetAt(uint i, out PROPERTYKEY k);
            [PreserveSig] int GetValue(ref PROPERTYKEY k, out PROPVARIANT v);
            void SetValue(ref PROPERTYKEY k, ref PROPVARIANT v);
            void Commit();
        }

        [StructLayout(LayoutKind.Sequential)]
        struct BITMAPGDI { public int bmType, bmWidth, bmHeight, bmWidthBytes; public ushort bmPlanes, bmBitsPixel; public IntPtr bmBits; }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        static extern void SHCreateItemFromParsingName(string path, IntPtr pbc, [In] ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItem item);
        [DllImport("shell32.dll")]
        static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);
        [DllImport("ole32.dll")] static extern int PropVariantClear(ref PROPVARIANT pv);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern int GetApplicationUserModelId(IntPtr hProcess, ref uint length, StringBuilder id);
        [DllImport("gdi32.dll")] static extern int GetObject(IntPtr h, int size, ref BITMAPGDI obj);

        // AUMID de un proceso empaquetado (apps de la Tienda); "" si es un programa normal
        string AumidProceso(uint pid)
        {
            string r;
            if (cacheAumid.TryGetValue(pid, out r)) return r;
            r = "";
            IntPtr h = OpenProcess(0x1000, false, pid);
            if (h != IntPtr.Zero)
            {
                try
                {
                    uint n = 512;
                    StringBuilder sb = new StringBuilder((int)n);
                    if (GetApplicationUserModelId(h, ref n, sb) == 0) r = sb.ToString();
                }
                catch { }
                CloseHandle(h);
            }
            cacheAumid[pid] = r;
            return r;
        }

        // AUMID que una ventana declara (lo usan las apps alojadas en ApplicationFrameHost)
        static string AumidVentana(IntPtr hwnd) { return PropiedadesVentana(hwnd, 5)[0]; }

        // Lee propiedades "AppUserModel" de una ventana (las mismas que usa la barra de Windows)
        //  2 = comando para volver a abrirla, 3 = su icono, 4 = su nombre, 5 = AppUserModelID
        static string[] PropiedadesVentana(IntPtr hwnd, params uint[] ids)
        {
            string[] r = new string[ids.Length];
            for (int i = 0; i < r.Length; i++) r[i] = "";
            try
            {
                Guid iid = new Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99");
                IPropertyStore ps;
                if (SHGetPropertyStoreForWindow(hwnd, ref iid, out ps) != 0 || ps == null) return r;
                try
                {
                    for (int i = 0; i < ids.Length; i++)
                    {
                        PROPERTYKEY k = new PROPERTYKEY();
                        k.fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"); k.pid = ids[i];
                        PROPVARIANT v;
                        if (ps.GetValue(ref k, out v) != 0) continue;
                        r[i] = (v.vt == 31 && v.p != IntPtr.Zero ? Marshal.PtrToStringUni(v.p) : "") ?? "";
                        PropVariantClear(ref v);
                    }
                }
                finally { Marshal.ReleaseComObject(ps); }
            }
            catch { }
            return r;
        }

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        static extern int SHLoadIndirectString(string fuente, StringBuilder salida, int tam, IntPtr reservado);

        // "@archivo.dll,-123" -> texto del recurso; texto normal -> igual
        static string TextoIndirecto(string t)
        {
            if (string.IsNullOrEmpty(t) || t[0] != '@') return t ?? "";
            try { StringBuilder sb = new StringBuilder(512); if (SHLoadIndirectString(t, sb, sb.Capacity, IntPtr.Zero) == 0) return sb.ToString(); }
            catch { }
            return "";
        }

        // Separa "\"C:\ruta\app.exe\" --args" en programa y argumentos
        static void SepararComando(string cmd, out string exe, out string args)
        {
            cmd = Environment.ExpandEnvironmentVariables(cmd.Trim());
            exe = cmd; args = "";
            if (cmd.StartsWith("\""))
            {
                int fin = cmd.IndexOf('"', 1);
                if (fin > 0) { exe = cmd.Substring(1, fin - 1); args = cmd.Substring(fin + 1).Trim(); }
                return;
            }
            if (File.Exists(cmd)) return;
            int esp = cmd.IndexOf(' ');
            if (esp > 0) { exe = cmd.Substring(0, esp); args = cmd.Substring(esp + 1).Trim(); }
        }

        static string ClaveComando(string exe, string args)
        {
            return (args.Length > 0 ? exe + " " + args : exe).ToLowerInvariant();
        }

        // Icono desde un recurso "ruta,índice" (índice negativo = id de recurso), como lo guarda Windows
        Bitmap IconoRecurso(string res, string respaldo)
        {
            if (string.IsNullOrEmpty(res)) return Icono(respaldo);
            string k = "res|" + res.ToLowerInvariant();
            Bitmap b;
            if (cacheIconos.TryGetValue(k, out b)) return b ?? Icono(respaldo);
            string ruta = res; int indice = 0;
            int coma = res.LastIndexOf(',');
            if (coma > 0) { int n; if (int.TryParse(res.Substring(coma + 1).Trim(), out n)) { indice = n; ruta = res.Substring(0, coma); } }
            ruta = Environment.ExpandEnvironmentVariables(ruta.Trim().Trim('"'));
            try
            {
                if (File.Exists(ruta))
                {
                    IntPtr[] h = new IntPtr[1]; int[] id = new int[1];
                    uint n = PrivateExtractIcons(ruta, indice, 256, 256, h, id, 1, 0);
                    if (n != 0 && n != 0xFFFFFFFF && h[0] != IntPtr.Zero)
                    {
                        b = DeIcono(h[0], 256);
                        DestroyIcon(h[0]);
                        if (b != null) { Bitmap m = Maestro(b); if (m != b) { b.Dispose(); b = m; } }
                    }
                }
            }
            catch { }
            cacheIconos[k] = b;
            return b ?? Icono(respaldo);
        }

        static IShellItem ItemShell(string ruta)
        {
            try
            {
                Guid iid = new Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe");
                IShellItem it;
                SHCreateItemFromParsingName(ruta, IntPtr.Zero, ref iid, out it);
                return it;
            }
            catch { return null; }
        }

        // Nombre visible ("WhatsApp" en vez de "WhatsApp.Root")
        static string NombreShell(string ruta)
        {
            IShellItem it = ItemShell(ruta);
            if (it == null) return "";
            try
            {
                IntPtr p;
                it.GetDisplayName(0, out p); // SIGDN_NORMALDISPLAY
                string n = Marshal.PtrToStringUni(p);
                Marshal.FreeCoTaskMem(p);
                return n ?? "";
            }
            catch { return ""; }
            finally { Marshal.ReleaseComObject(it); }
        }

        // Icono de la app que reproduce (para el notch cuando no manda portada, p. ej. una llamada de WhatsApp)
        static readonly Dictionary<string, Bitmap> iconosMedios = new Dictionary<string, Bitmap>();
        public static Bitmap IconoDeApp(string aumid, int lado)
        {
            if (string.IsNullOrEmpty(aumid)) return null;
            Bitmap b;
            lock (iconosMedios)
            {
                if (!iconosMedios.TryGetValue(aumid, out b))
                {
                    b = IconoShell(APPS + aumid, lado);
                    if (b == null && aumid.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        // Apps de escritorio: a veces se identifican solo con el nombre del .exe
                        try
                        {
                            foreach (Process pr in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(aumid)))
                            {
                                string ruta = null;
                                try { ruta = pr.MainModule.FileName; } catch { }
                                if (!string.IsNullOrEmpty(ruta)) { b = IconoShell(ruta, lado); if (b != null) break; }
                            }
                        }
                        catch { }
                    }
                    iconosMedios[aumid] = b;
                }
                return b != null ? new Bitmap(b) : null; // copia: la del notch se puede reemplazar sin tocar la guardada
            }
        }

        // Icono tal como lo muestra el menú Inicio, en alta resolución y con transparencia
        static Bitmap IconoShell(string ruta, int lado)
        {
            IShellItem it = ItemShell(ruta);
            if (it == null) return null;
            IntPtr hbmp = IntPtr.Zero;
            try
            {
                IShellItemImageFactory f = it as IShellItemImageFactory;
                if (f == null) return null;
                TAMANO t; t.cx = lado; t.cy = lado;
                if (f.GetImage(t, 0x1 | 0x4, out hbmp) != 0 || hbmp == IntPtr.Zero) return null; // BIGGERSIZEOK | ICONONLY
                BITMAPGDI bm = new BITMAPGDI();
                if (GetObject(hbmp, Marshal.SizeOf(typeof(BITMAPGDI)), ref bm) == 0 || bm.bmWidth <= 0) return null;
                int w = bm.bmWidth, h = Math.Abs(bm.bmHeight);
                byte[] px = new byte[w * h * 4];
                BITMAPINFOHEADER bi = new BITMAPINFOHEADER();
                bi.biSize = 40; bi.biWidth = w; bi.biHeight = -h; bi.biPlanes = 1; bi.biBitCount = 32;
                IntPtr dc = GetDC(IntPtr.Zero);
                try { if (GetDIBits(dc, hbmp, 0, (uint)h, px, ref bi, 0) == 0) return null; }
                finally { ReleaseDC(IntPtr.Zero, dc); }
                bool alfa = false;
                for (int i = 3; i < px.Length; i += 4) if (px[i] != 0) { alfa = true; break; }
                if (!alfa) for (int i = 3; i < px.Length; i += 4) px[i] = 255; // imagen sin canal alfa
                Bitmap b = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
                BitmapData d = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                Marshal.Copy(px, 0, d.Scan0, px.Length);
                b.UnlockBits(d);
                return b;
            }
            catch { return null; }
            finally
            {
                if (hbmp != IntPtr.Zero) DeleteObject(hbmp);
                Marshal.ReleaseComObject(it);
            }
        }

        static bool EsShell(string ruta) { return ruta.StartsWith("shell:", StringComparison.OrdinalIgnoreCase); }
        static string ClaveApp(string aumid) { return "app|" + aumid.ToLowerInvariant(); }
        readonly uint miPid;
        EnumProc enumRef;
        int msg, vx, vy, ticks;
        bool registrada, pantallaCompleta;
        int msgExplorador; // "TaskbarCreated": el Explorador se reinició
        RECT ultimo;
        string firma = "";
        PointF inicioArrastre;

        public Dock()
        {
            s = EscalaDock();
            v = new DockVista(s);
            ConectarVidrio();
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            Text = "Dock";
            AllowDrop = true;
            miPid = (uint)Process.GetCurrentProcess().Id;
            CargarFijadas();

            refresco = new System.Windows.Forms.Timer();
            refresco.Interval = 1000;
            refresco.Tick += delegate { RevisarPantallaCompleta(); Refrescar(false); ultimoFg = new IntPtr(-1); LimpiarAtencion(); SincronizarAnimacion(); Vigilar(); };
            vistas = new Vistas();
            vistas.Elegir = delegate (IntPtr h) { OcultarVistas(); Activar(h); };
            vistas.DockHandle = Handle;
            SinPeek(Handle); SinPeek(vistas.Handle); // siguen visibles durante la vista previa de Windows
            vistas.TodasLasVentanas = delegate
            {
                List<IntPtr> todas = new List<IntPtr>();
                foreach (AppDock ap in v.todos) foreach (IntPtr w in ap.Ventanas) if (!todas.Contains(w)) todas.Add(w);
                return todas;
            };
            vistas.IconoDeVentana = delegate (IntPtr w) { AppDock ap = AppDeVentana(w); return ap != null ? ap.Icono : null; };
            vistas.ElegirGrupo = delegate (List<IntPtr> grupo, IntPtr principal)
            {
                OcultarVistas();
                // primero las demás ventanas del grupo (sin quitarles el lugar), y al final la de esta app con el foco
                // (Windows no deja subir ventanas de otras apps con un simple "al frente": se las pone un instante
                // "siempre encima" y se les quita, así quedan arriba de todo sin activarse)
                List<IntPtr> orden = new List<IntPtr>();
                foreach (IntPtr w in grupo) if (w != principal) orden.Add(w);
                orden.Add(principal);
                foreach (IntPtr w in orden)
                {
                    if (IsIconic(w)) ShowWindow(w, 4); // restaurar sin activar
                    SetWindowPos(w, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); // TOPMOST
                    SetWindowPos(w, new IntPtr(-2), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); // vuelve a normal, ya arriba
                }
                Activar(principal);
            };
            vistas.CerrarVentana = delegate (IntPtr h)
            {
                Vistas.Cerrando(h);
                CerrarVentanaSegura(h);
                // La miniatura se quita al instante, como en Windows
                AppDock ap = vistas.App;
                if (ap == null || Vistas.Abiertas(ap) == 0) OcultarVistas();
                else MostrarVistas(ap);
                // y el punto del dock se actualiza en cuanto la ventana termina de cerrarse
                int vueltas = 0;
                System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
                t.Interval = 120;
                t.Tick += delegate
                {
                    vueltas++;
                    if (!ExisteVentana(h) || vueltas >= 25) { t.Stop(); t.Dispose(); Refrescar(false); Animacion(); }
                };
                t.Start();
            };
            vistasTimer = new System.Windows.Forms.Timer();
            vistasTimer.Interval = 40;
            vistasTimer.Tick += delegate { VigilarVistas(); };
            vistasTimer.Start();
            vidrioTimer = new System.Windows.Forms.Timer();
            vidrioTimer.Interval = 300;
            vidrioTimer.Tick += delegate { RefrescarVidrio(false); };
            vidrioTimer.Start();
            anim = new System.Windows.Forms.Timer();
            anim.Interval = 1;
            anim.Tick += delegate
            {
                double ahora = reloj.Elapsed.TotalSeconds;
                float dt = (float)Math.Min(1.0 / 30, Math.Max(0.0005, ahora - ultimoPaso));
                ultimoPaso = ahora;
                if (v.dentro && !v.arrastrando && !v.ZonaRaton().Contains(PointToClient(Cursor.Position)) && !SobreVistas())
                { v.dentro = false; v.hover = null; }
                bool mov = v.Animar(dt);
                Pintar();
                if (!mov) { anim.Stop(); RelojFino(false); }
                else try { DwmFlush(); } catch { } // un cuadro por refresco del monitor
            };
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x80000 | 0x80 | 0x08000000 | 0x8; // LAYERED | TOOLWINDOW | NOACTIVATE | TOPMOST
                return cp;
            }
        }

        // ---------- Efecto "succión" al minimizar (solo con la barra de Windows oculta) ----------
        delegate void EventoVentana(IntPtr hook, uint ev, IntPtr hwnd, int idObj, int idHijo, uint hilo, uint tiempo);
        [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, EventoVentana cb, uint pid, uint tid, uint flags);
        [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr h);
        [DllImport("user32.dll")] static extern bool GetWindowPlacement(IntPtr h, ref COLOCACION p);
        [DllImport("user32.dll")] static extern bool SystemParametersInfo(uint accion, uint param, ref ANIMACION p, uint ini);

        [StructLayout(LayoutKind.Sequential)] struct RECTW { public int l, t, r, b; }
        [StructLayout(LayoutKind.Sequential)] struct PUNTOW { public int x, y; }
        [StructLayout(LayoutKind.Sequential)]
        struct COLOCACION { public int length, flags, showCmd; public PUNTOW min, max; public RECTW normal; }
        [StructLayout(LayoutKind.Sequential)] struct ANIMACION { public uint cbSize; public int iMinAnimate; }

        EventoVentana cbMin;
        IntPtr hookMin;
        bool animWindowsApagada; // true si fuimos nosotros quienes apagamos la animación de Windows
        int succionesActivas;
        readonly List<Minimizacion> reserva = new List<Minimizacion>();

        static bool AnimacionWindows()
        {
            ANIMACION a = new ANIMACION(); a.cbSize = 8;
            SystemParametersInfo(0x0048, 8, ref a, 0); // SPI_GETANIMATION
            return a.iMinAnimate != 0;
        }

        static void FijarAnimacionWindows(bool on)
        {
            ANIMACION a = new ANIMACION(); a.cbSize = 8; a.iMinAnimate = on ? 1 : 0;
            // Sin SPIF_UPDATEINIFILE: el cambio no se guarda y Windows lo restablece solo al reiniciar sesión
            SystemParametersInfo(0x0049, 8, ref a, 0x2); // SPI_SETANIMATION + SPIF_SENDCHANGE
        }

        // Con la barra oculta, la animación propia de Windows apunta a la barra; se apaga mientras tanto
        void SincronizarAnimacion()
        {
            bool oculta = BarraWindowsOculta();
            if (oculta && !animWindowsApagada && AnimacionWindows()) { FijarAnimacionWindows(false); animWindowsApagada = true; }
            else if (!oculta && animWindowsApagada) { FijarAnimacionWindows(true); animWindowsApagada = false; }
        }

        void AlMinimizar(IntPtr hook, uint ev, IntPtr hwnd, int idObj, int idHijo, uint hilo, uint tiempo)
        {
            try
            {
                if (idObj != 0 || hwnd == IntPtr.Zero || pantallaCompleta || succionesActivas >= 4) return;
                if (!BarraWindowsOculta() || AnimacionWindows()) return;
                uint pid; GetWindowThreadProcessId(hwnd, out pid);
                if (pid == miPid) return;

                // Origen: el rectángulo que tenía la ventana
                COLOCACION c = new COLOCACION(); c.length = Marshal.SizeOf(typeof(COLOCACION));
                if (!GetWindowPlacement(hwnd, ref c)) return;
                Screen pant = Screen.FromHandle(hwnd);
                Rectangle origen;
                if ((c.flags & 2) != 0) origen = pant.WorkingArea; // estaba maximizada
                else
                {
                    int dx = pant.WorkingArea.X - pant.Bounds.X, dy = pant.WorkingArea.Y - pant.Bounds.Y;
                    origen = Rectangle.FromLTRB(c.normal.l + dx, c.normal.t + dy, c.normal.r + dx, c.normal.b + dy);
                }
                if (origen.Width < 40 || origen.Height < 40) return;

                // Destino: el icono de su app en el dock (o el centro del dock si no está)
                AppDock app = null;
                foreach (AppDock a in v.todos) if (a.Ventanas.Contains(hwnd)) { app = a; break; }
                float cx = app != null ? app.DX : v.pill.X + v.pill.Width / 2;
                float cy = v.pill.Y + v.pad + v.icono / 2;
                int lado = (int)Math.Round(v.icono);
                Rectangle destino = new Rectangle(vx + (int)Math.Round(cx) - lado / 2, vy + (int)Math.Round(cy) - lado / 2, lado, lado);
                if (app != null)
                {
                    AppDock destinoApp = app;
                    System.Windows.Forms.Timer tr = new System.Windows.Forms.Timer();
                    tr.Interval = 290; // cuando la ventana termina de entrar
                    tr.Tick += delegate { tr.Stop(); tr.Dispose(); destinoApp.VEscala -= 1.5f; Animacion(); };
                    tr.Start();
                }

                succionesActivas++;
                // Ventana de animación ya creada (sin esperas = sin parpadeo); se reutiliza
                Minimizacion mn = null;
                foreach (Minimizacion x in reserva) if (!x.Ocupada) { mn = x; break; }
                if (mn == null) { mn = new Minimizacion(); mn.Termino += delegate { succionesActivas--; }; reserva.Add(mn); }
                if (!mn.Animar(hwnd, origen, destino, Handle)) succionesActivas--; // sin miniatura: sin animación
            }
            catch { }
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            DockActivo = true;
            EscucharBarra(true);
            if (Config.LeerInt("BarraOculta", 0) == 1 && BarraWindowsOculta()) Revelar(false);
            // Con la barra de Windows escondida, su animación solo desvanece la ventana:
            // se sustituye por una igual a la de Windows 11 que va hacia el icono del dock
            // Se prepara la ventana de animación desde ya, para que al minimizar no haya ni un cuadro de espera
            Minimizacion lista = new Minimizacion();
            lista.Termino += delegate { succionesActivas--; };
            reserva.Add(lista);
            cbMin = AlMinimizar;
            hookMin = SetWinEventHook(0x0016, 0x0016, IntPtr.Zero, cbMin, 0, 0, 0x0000 | 0x0002); // MINIMIZESTART
            SincronizarAnimacion();
            try { msgShell = RegisterWindowMessage("SHELLHOOK"); RegisterShellHookWindow(Handle); } catch { msgShell = 0; }
            msg = RegisterWindowMessage("BarraIOS_Dock");
            msgExplorador = RegisterWindowMessage("TaskbarCreated");
            APPBARDATA a = Datos();
            a.uCallbackMessage = msg;
            SHAppBarMessage(ABM_NEW, ref a);
            registrada = true;
            Refrescar(true);
            refresco.Start();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            anim.Stop(); RelojFino(false);
            refresco.Stop(); anim.Stop();
            if (vistasTimer != null) vistasTimer.Stop();
            if (vistas != null) { try { vistas.Close(); vistas.Dispose(); } catch { } }
            if (hookMin != IntPtr.Zero) { UnhookWinEvent(hookMin); hookMin = IntPtr.Zero; }
            foreach (Minimizacion x in reserva) { try { x.Close(); x.Dispose(); } catch { } }
            if (vidrioTimer != null) vidrioTimer.Stop();
            desenfoque.Liberar();
            reserva.Clear();
            try { DeregisterShellHookWindow(Handle); } catch { }
            if (animWindowsApagada) { FijarAnimacionWindows(true); animWindowsApagada = false; }
            DockActivo = false;
            EscucharBarra(false);
            Revelar(true); // por seguridad: sin dock, la barra de Windows vuelve a estar disponible
            if (registrada)
            {
                APPBARDATA a = Datos();
                SHAppBarMessage(ABM_REMOVE, ref a);
                registrada = false;
            }
            base.OnFormClosing(e);
        }

        APPBARDATA Datos()
        {
            APPBARDATA a = new APPBARDATA();
            a.cbSize = Marshal.SizeOf(typeof(APPBARDATA));
            a.hWnd = Handle;
            return a;
        }

        // Reserva el espacio de abajo para que las ventanas maximizadas no queden detrás del dock
        void Posicionar()
        {
            Rectangle p = Screen.PrimaryScreen.Bounds;
            int reserva = (int)Math.Ceiling(v.pillH + v.margenAbajo + 4 * s);
            int fondo = p.Bottom;
            if (registrada)
            {
                APPBARDATA a = Datos();
                a.uEdge = ABE_BOTTOM;
                a.rc.left = p.Left; a.rc.right = p.Right;
                a.rc.bottom = p.Bottom; a.rc.top = p.Bottom - reserva;
                SHAppBarMessage(ABM_QUERYPOS, ref a);
                a.rc.top = a.rc.bottom - reserva;
                // Solo se avisa a Windows si cambió, para no rebotar avisos con la barra de arriba
                if (a.rc.left != ultimo.left || a.rc.top != ultimo.top || a.rc.right != ultimo.right || a.rc.bottom != ultimo.bottom)
                {
                    SHAppBarMessage(ABM_SETPOS, ref a);
                    ultimo = a.rc;
                }
                fondo = a.rc.bottom;
            }
            // Con la barra de Windows escondida por el dock, el dock va siempre al borde de abajo,
            // aunque Windows todavía le reserve espacio a su barra (p. ej. justo después de Win+P)
            if (OcultaDelTodo) fondo = p.Bottom;
            vx = p.Left + (p.Width - v.ancho) / 2;
            vy = fondo - v.alto;
        }

        [DllImport("user32.dll")] static extern bool RegisterShellHookWindow(IntPtr h);
        [DllImport("user32.dll")] static extern bool DeregisterShellHookWindow(IntPtr h);
        [StructLayout(LayoutKind.Sequential)] struct INFOSHELL { public IntPtr hwnd; public int l, t, r, b; }
        int msgShell;
        static readonly bool USAR_MINRECT = false; // la animación propia de minimizar reemplaza a la de Windows

        AppDock AppDeVentana(IntPtr h)
        {
            if (h == IntPtr.Zero) return null;
            IntPtr dueno = GetWindow(h, 4); // GW_OWNER: diálogos de una app cuentan como de esa app
            foreach (AppDock a in v.todos)
                if (a.Ventanas.Contains(h) || (dueno != IntPtr.Zero && a.Ventanas.Contains(dueno))) return a;
            return null;
        }

        // Una app cerrada no puede seguir pidiendo atención
        void LimpiarAtencion()
        {
            bool cambio = false;
            foreach (AppDock a in v.todos)
                if (a.Atencion && a.Ventanas.Count == 0) { a.Atencion = false; cambio = true; }
            if (cambio) Animacion();
        }

        void PedirAtencion(IntPtr h)
        {
            AppDock a = AppDeVentana(h);
            if (a == null) { Refrescar(false); a = AppDeVentana(h); }
            if (a == null || a.Activa || a.Atencion) return;
            if ((DateTime.Now - a.LanzadaEn).TotalSeconds < 8) return; // recién abierta: es el parpadeo de arranque, no un aviso
            a.Atencion = true;
            a.VEscala -= 3f; // pequeño salto para que se note
            Animacion();
        }

        // App en primer plano: su indicador pasa de punto a rayita, y deja de pedir atención
        IntPtr ultimoFg = new IntPtr(-1);
        void RevisarActiva()
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == ultimoFg) return;
            ultimoFg = fg;
            uint pid; GetWindowThreadProcessId(fg, out pid);
            if (pid == miPid) return; // el dock, las miniaturas o un menú propio: se mantiene la app activa anterior
            AppDock act = AppDeVentana(fg);
            bool cambio = false;
            foreach (AppDock a in v.todos)
            {
                bool es = a == act;
                if (es && a.Atencion) { a.Atencion = false; cambio = true; }
                if (a.Activa != es) { a.Activa = es; cambio = true; }
            }
            if (cambio) Animacion();
        }

        // Rectángulo en pantalla del icono de la app dueña de una ventana (o vacío si no está en el dock)
        bool RectIcono(IntPtr hwnd, out Rectangle r)
        {
            r = Rectangle.Empty;
            if (!Visible || Escondido) return false;
            AppDock app = null;
            foreach (AppDock a in v.todos) if (a.Ventanas.Contains(hwnd)) { app = a; break; }
            if (app == null)
            {
                // Ventana nueva que aún no está en la lista: se busca por su programa
                uint pid; GetWindowThreadProcessId(hwnd, out pid);
                string exe = RutaProceso(pid).ToLowerInvariant();
                foreach (AppDock a in v.todos) if (exe.Length > 0 && a.Clave == exe) { app = a; break; }
            }
            float cx = app != null ? app.DX : v.pill.X + v.pill.Width / 2;
            float cy = v.pill.Y + v.pad + v.icono / 2;
            int lado = (int)Math.Round(v.icono);
            r = new Rectangle(vx + (int)Math.Round(cx) - lado / 2, vy + (int)Math.Round(cy) - lado / 2, lado, lado);
            if (app != null)
            {
                // El icono "recibe" la ventana con un rebote cuando ella llega (~0,25 s)
                AppDock destino = app;
                System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
                t.Interval = 230;
                t.Tick += delegate { t.Stop(); t.Dispose(); destino.VEscala -= 1.5f; Animacion(); };
                t.Start();
            }
            return true;
        }

        protected override void WndProc(ref Message m)
        {
            if (msgExplorador != 0 && m.Msg == msgExplorador)
            {
                // El Explorador se reinició: olvidó el espacio reservado del dock y el auto-ocultar de su barra
                try
                {
                    APPBARDATA a = Datos(); a.uCallbackMessage = msg;
                    SHAppBarMessage(ABM_NEW, ref a);
                    registrada = true; ultimo = new RECT();
                    intentosAuto = 0;
                    RevisarAutoOcultar();
                    Posicionar(); Animacion();
                }
                catch { }
            }
            // registro temporal: mensajes crudos del ratón que llegan a la ventana del dock
            if (REGISTRO_RATON && (m.Msg == 0x201 || m.Msg == 0x202 || m.Msg == 0x21 || m.Msg == 0x215 || m.Msg == 0x2A3 || m.Msg == 0x204 || m.Msg == 0x205))
            {
                string n = m.Msg == 0x201 ? "WM_LDOWN" : m.Msg == 0x202 ? "WM_LUP" : m.Msg == 0x21 ? "WM_MACTIV" : m.Msg == 0x215 ? "WM_CAPTCHG" : m.Msg == 0x2A3 ? "WM_MLEAVE" : m.Msg == 0x204 ? "WM_RDOWN" : "WM_RUP";
                int lp = (int)(m.LParam.ToInt64() & 0xFFFFFFFF);
                Point pt = (m.Msg == 0x201 || m.Msg == 0x202 || m.Msg == 0x204 || m.Msg == 0x205) ? new Point((short)(lp & 0xFFFF), (short)(lp >> 16)) : PointToClient(Cursor.Position);
                Reg(n, pt, MouseButtons.None);
            }
            if (msgShell != 0 && m.Msg == msgShell && m.WParam.ToInt64() == 0x8006) // HSHELL_FLASH: una ventana pide atención
            {
                PedirAtencion(m.LParam);
                return;
            }
            if (USAR_MINRECT && msgShell != 0 && m.Msg == msgShell && (m.WParam.ToInt64() & 0x7FFF) == 5) // HSHELL_GETMINRECT
            {
                try
                {
                    if (BarraWindowsOculta() && m.LParam != IntPtr.Zero)
                    {
                        INFOSHELL info = (INFOSHELL)Marshal.PtrToStructure(m.LParam, typeof(INFOSHELL));
                        Rectangle r;
                        if (RectIcono(info.hwnd, out r))
                        {
                            info.l = r.Left; info.t = r.Top; info.r = r.Right; info.b = r.Bottom;
                            Marshal.StructureToPtr(info, m.LParam, false);
                            m.Result = new IntPtr(1);
                            return;
                        }
                    }
                }
                catch { }
            }
            if (registrada && m.Msg == msg)
            {
                int code = m.WParam.ToInt32();
                if (code == ABN_POSCHANGED) { Posicionar(); Pintar(); }
                else if (code == ABN_FULLSCREENAPP)
                {
                    // En juegos y videos a pantalla completa el dock se quita del camino
                    bool completa = m.LParam != IntPtr.Zero;
                    if (completa && EsCaptura()) return; // captura de pantalla: el dock se queda
                    if (!completa && pantallaCompleta && HayPantallaCompleta(Screen.FromHandle(Handle).Bounds)) return; // aviso falso: sigue a pantalla completa
                    pantallaCompleta = completa;
                    if (completa && Visible && v.ZonaRaton().Contains(PointToClient(Cursor.Position)))
                    { temporal = true; base.WndProc(ref m); return; } // el cursor está en el dock: se queda hasta que se aleje
                    temporal = false;
                    if (pantallaCompleta) Hide();
                    else { Show(); Pintar(); }
                }
            }
            base.WndProc(ref m);
        }

        int sinCompleta; // segundos seguidos sin ninguna app a pantalla completa
        void RevisarPantallaCompleta()
        {
            if (!pantallaCompleta) { sinCompleta = 0; return; }
            if (temporal || HayPantallaCompleta(Screen.FromHandle(Handle).Bounds)) { sinCompleta = 0; return; }
            if (++sinCompleta < 2) return; // 2 s de margen: no parpadea al cambiar de ventana
            sinCompleta = 0;
            pantallaCompleta = false;
            temporal = false;
            Show(); Pintar();
        }

        // ---------- Tecla Windows a pantalla completa: el dock aparece mientras el menú Inicio está abierto ----------
        bool temporal; // dock mostrado por encima de una app a pantalla completa
        bool Escondido { get { return pantallaCompleta && !temporal; } }
        DateTime ultimoCierreInicio = DateTime.MinValue;

        // El menú Inicio de Windows está por encima de todas las ventanas (nada puede taparlo) y se
        // "come" el primer clic fuera de él. Por eso, al llevar el cursor al dock con el Inicio abierto,
        // se cierra el Inicio: así las miniaturas se ven y el clic abre la app a la primera
        void CerrarInicioSiHace()
        {
            if ((DateTime.Now - ultimoCierreInicio).TotalMilliseconds < 400) return;
            // Si el intento anterior fue hace poco y el Inicio sigue abierto, el Esc no bastó: se usa la tecla Windows
            bool reintento = (DateTime.Now - ultimoCierreInicio).TotalMilliseconds < 1500;
            ultimoCierreInicio = DateTime.Now;
            byte tecla = reintento ? (byte)0x5B : (byte)0x1B; // Windows o Esc
            keybd_event(tecla, 0, 0, UIntPtr.Zero);
            keybd_event(tecla, 0, 2, UIntPtr.Zero);
        }

        bool cursorEnDock, inicioConCursor, inicioVisto;
        Point posInicio;
        AppDock candidataInicio;
        double desdeInicio;

        void RevisarInicio()
        {
            // Con el Inicio abierto, Windows le manda a él todos los clics y el dock no recibe ni el
            // movimiento del ratón. Por eso se vigila la posición del cursor: al llegar al dock, se cierra
            // el Inicio y el dock vuelve a responder (pase o no por la pantalla completa)
            Point cur = Cursor.Position;
            cursorEnDock = Visible && v.ZonaRaton().Contains(PointToClient(cur));
            AppDock bajo = cursorEnDock ? v.Buscar(PointToClient(cur)) : null;
            bool abierto = (cursorEnDock || pantallaCompleta) && InicioAbierto();
            if (!abierto) { inicioVisto = false; candidataInicio = null; }
            else if (!inicioVisto) { inicioVisto = true; posInicio = cur; } // dónde estaba el cursor al abrirse el Inicio
            // Se cierra solo si el cursor se movió desde que se abrió el Inicio y se queda un instante
            // sobre una app del dock: no al hacer clic en el icono de Inicio ni con el cursor quieto
            bool movido = Math.Abs(cur.X - posInicio.X) + Math.Abs(cur.Y - posInicio.Y) > 4;
            inicioConCursor = abierto && bajo != null && !bajo.Inicio && movido;
            if (!inicioConCursor) candidataInicio = null;
            else
            {
                double ahora = reloj.Elapsed.TotalSeconds;
                if (bajo != candidataInicio) { candidataInicio = bajo; desdeInicio = ahora; }
                else if (ahora - desdeInicio >= 0.15) CerrarInicioSiHace();
            }

            if (!pantallaCompleta) { temporal = false; return; }
            bool inicio = inicioVisto || InicioAbierto();
            if (inicio)
            {
                if (!temporal)
                {
                    temporal = true;
                    Show();
                    SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 | 0x0040); // encima de todo, sin activar
                    Pintar();
                }
                return;
            }
            if (!temporal) return;
            // El Inicio se cerró: si se abrió otra app (p. ej. desde el dock) el dock se queda;
            // si se volvió al juego o al video a pantalla completa, se esconde otra vez (salvo con el cursor encima)
            uint pid; GetWindowThreadProcessId(GetForegroundWindow(), out pid);
            if (pid == miPid || menu.Visible || (vistas != null && vistas.Visible)) return;
            if (cursorEnDock) return;
            temporal = false;
            if (HayPantallaCompleta(Screen.FromHandle(Handle).Bounds)) { OcultarVistas(); Hide(); }
            else { pantallaCompleta = false; Pintar(); }
        }

        // ---------- Apps fijadas ----------
        void CargarFijadas()
        {
            string guardado = Config.LeerTexto("DockApps");
            List<string> rutas = new List<string>();
            if (Config.LeerInt("DockIniciado", 0) == 0)
            {
                string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                string ad = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                string lad = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string[] cand = {
                    Path.Combine(win, "explorer.exe"),
                    @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
                    @"C:\Program Files\Google\Chrome\Application\chrome.exe",
                    @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe",
                    Path.Combine(ad, @"Spotify\Spotify.exe"),
                    Path.Combine(lad, @"Programs\Microsoft VS Code\Code.exe"),
                    @"C:\Program Files (x86)\Steam\steam.exe",
                };
                foreach (string c in cand) if (File.Exists(c)) rutas.Add(c);
            }
            else if (guardado.Length > 0)
                rutas.AddRange(guardado.Split('|'));

            foreach (string r in rutas)
            {
                AppDock a = CrearFijada(r);
                if (a != null) v.fijadas.Add(a);
            }
            if (Config.LeerInt("DockIniciado", 0) == 0) Guardar();
        }

        void Guardar()
        {
            List<string> r = new List<string>();
            foreach (AppDock a in v.fijadas)
                r.Add(a.Args.Length > 0 || a.IconoRes.Length > 0 && !EsShell(a.Ruta)
                    ? "rl:" + a.Ruta + "\t" + a.Args + "\t" + a.IconoRes + "\t" + a.Nombre
                    : a.Ruta);
            Config.GuardarTexto("DockApps", string.Join("|", r.ToArray()));
            Config.GuardarInt("DockIniciado", 1);
        }

        AppDock CrearFijada(string ruta)
        {
            if (string.IsNullOrEmpty(ruta)) return null;
            if (ruta.StartsWith("rl:"))
            {
                string[] p = ruta.Substring(3).Split('\t');
                if (p.Length < 4 || !File.Exists(p[0])) return null;
                AppDock ar = new AppDock();
                ar.Ruta = p[0]; ar.Args = p[1]; ar.IconoRes = p[2]; ar.Nombre = p[3].Length > 0 ? p[3] : NombreDe(p[0]);
                ar.Fijada = true;
                ar.Clave = ClaveComando(ar.Ruta, ar.Args);
                ar.Icono = ar.IconoRes.Length > 0 ? IconoRecurso(ar.IconoRes, ar.Ruta) : Icono(ar.Ruta);
                return ar;
            }
            if (EsShell(ruta))
            {
                string aumid = ruta.Substring(APPS.Length);
                string nom = NombreShell(ruta);
                if (aumid.Length == 0 || nom.Length == 0) return null; // la app ya no está instalada
                AppDock ap = new AppDock();
                ap.Ruta = ruta; ap.Fijada = true; ap.Nombre = nom;
                ap.Clave = ClaveApp(aumid);
                ap.Icono = Icono(ruta);
                return ap;
            }
            if (!File.Exists(ruta)) return null;
            AppDock a = new AppDock();
            a.Ruta = ruta; a.Fijada = true;
            string objetivo = ruta;
            if (ruta.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                string t = ResolverAcceso(ruta);
                if (t.Length > 0 && File.Exists(t)) objetivo = t;
                a.Nombre = Path.GetFileNameWithoutExtension(ruta);
            }
            else a.Nombre = NombreDe(ruta);
            a.Clave = objetivo.ToLowerInvariant();
            a.Icono = Icono(objetivo);
            return a;
        }

        void AgregarFijada(string ruta)
        {
            foreach (AppDock f in v.fijadas)
                if (string.Equals(f.Ruta, ruta, StringComparison.OrdinalIgnoreCase)) return;
            AppDock a = CrearFijada(ruta);
            if (a == null) return;
            v.abiertas.RemoveAll(delegate (AppDock x) { return x.Clave == a.Clave; });
            v.fijadas.Add(a);
            Guardar();
            Refrescar(true);
        }

        static string ResolverAcceso(string lnk)
        {
            try
            {
                Type t = Type.GetTypeFromProgID("WScript.Shell");
                object sh = Activator.CreateInstance(t);
                object acc = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, sh, new object[] { lnk });
                string r = Convert.ToString(acc.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, acc, null));
                Marshal.ReleaseComObject(acc);
                Marshal.ReleaseComObject(sh);
                return r ?? "";
            }
            catch { return ""; }
        }

        static string NombreDe(string exe)
        {
            try
            {
                string d = FileVersionInfo.GetVersionInfo(exe).FileDescription;
                if (!string.IsNullOrEmpty(d) && d.Trim().Length > 0 && d.Length < 40) return d.Trim();
            }
            catch { }
            string n = Path.GetFileNameWithoutExtension(exe);
            return n.Length > 0 ? char.ToUpper(n[0]) + n.Substring(1) : n;
        }

        // ---------- Iconos en buena calidad (con transparencia) ----------
        Bitmap Icono(string ruta)
        {
            string k = ruta.ToLowerInvariant();
            Bitmap b;
            if (cacheIconos.TryGetValue(k, out b)) return b;
            if (EsShell(ruta))
            {
                b = IconoShell(ruta, 256);
                if (b != null) { Bitmap m2 = Maestro(b); if (m2 != b) { b.Dispose(); b = m2; } }
                cacheIconos[k] = b;
                return b;
            }
            int px = 256; // se extrae en la mejor calidad disponible
            try
            {
                IntPtr[] h = new IntPtr[1]; int[] id = new int[1];
                uint n = PrivateExtractIcons(ruta, 0, px, px, h, id, 1, 0);
                if (n != 0 && n != 0xFFFFFFFF && h[0] != IntPtr.Zero)
                {
                    b = DeIcono(h[0], px);
                    DestroyIcon(h[0]);
                }
            }
            catch { }
            if (b == null)
                try { using (Icon ic = Icon.ExtractAssociatedIcon(ruta)) b = DeIcono(ic.Handle, ic.Width); } catch { }
            if (b != null) { Bitmap m = Maestro(b); if (m != b) { b.Dispose(); b = m; } }
            cacheIconos[k] = b;
            return b;
        }

        // Copia al doble del tamaño máximo en pantalla: al reducir siempre a ~40-50 %,
        // el suavizado es estable entre cuadros y el icono no "vibra" al crecer
        Bitmap Maestro(Bitmap b)
        {
            int lado = Math.Min(256, (int)Math.Ceiling(v.icono * 1.4f * 2));
            if (b.Width == lado) return b;
            Bitmap m = new Bitmap(lado, lado, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(m))
            using (ImageAttributes ia = new ImageAttributes())
            {
                ia.SetWrapMode(WrapMode.TileFlipXY);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                g.DrawImage(b, new Rectangle(0, 0, lado, lado), 0, 0, b.Width, b.Height, GraphicsUnit.Pixel, ia);
            }
            return m;
        }

        Bitmap DeIcono(IntPtr h, int sz)
        {
            ICONINFO ii;
            if (!GetIconInfo(h, out ii)) return null;
            try
            {
                if (ii.hbmColor == IntPtr.Zero) return null;
                byte[] px = new byte[sz * sz * 4];
                IntPtr dc = GetDC(IntPtr.Zero);
                try
                {
                    BITMAPINFOHEADER bi = Cabecera(sz);
                    if (GetDIBits(dc, ii.hbmColor, 0, (uint)sz, px, ref bi, 0) == 0) return null;
                    bool alfa = false;
                    for (int i = 3; i < px.Length; i += 4) if (px[i] != 0) { alfa = true; break; }
                    if (!alfa)
                    {
                        // Icono viejo sin canal alfa: se usa su máscara
                        byte[] m = new byte[sz * sz * 4];
                        BITMAPINFOHEADER bm = Cabecera(sz);
                        bool ok = ii.hbmMask != IntPtr.Zero && GetDIBits(dc, ii.hbmMask, 0, (uint)sz, m, ref bm, 0) != 0;
                        for (int i = 0; i < sz * sz; i++) px[i * 4 + 3] = (!ok || m[i * 4] == 0) ? (byte)255 : (byte)0;
                    }
                }
                finally { ReleaseDC(IntPtr.Zero, dc); }

                Bitmap b = new Bitmap(sz, sz, PixelFormat.Format32bppArgb);
                BitmapData d = b.LockBits(new Rectangle(0, 0, sz, sz), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                Marshal.Copy(px, 0, d.Scan0, px.Length);
                b.UnlockBits(d);
                return b;
            }
            finally
            {
                if (ii.hbmColor != IntPtr.Zero) DeleteObject(ii.hbmColor);
                if (ii.hbmMask != IntPtr.Zero) DeleteObject(ii.hbmMask);
            }
        }

        static BITMAPINFOHEADER Cabecera(int sz)
        {
            BITMAPINFOHEADER bi = new BITMAPINFOHEADER();
            bi.biSize = 40; bi.biWidth = sz; bi.biHeight = -sz; bi.biPlanes = 1; bi.biBitCount = 32;
            return bi;
        }

        // ---------- Ventanas abiertas ----------
        string RutaProceso(uint pid)
        {
            string r;
            if (cachePid.TryGetValue(pid, out r)) return r;
            r = "";
            IntPtr h = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
            if (h != IntPtr.Zero)
            {
                StringBuilder sb = new StringBuilder(1024);
                int n = sb.Capacity;
                if (QueryFullProcessImageName(h, 0, sb, ref n)) r = sb.ToString();
                CloseHandle(h);
            }
            cachePid[pid] = r;
            return r;
        }

        static string Texto(IntPtr h)
        {
            int n = GetWindowTextLength(h);
            StringBuilder sb = new StringBuilder(n + 1);
            GetWindowText(h, sb, sb.Capacity);
            return sb.ToString();
        }

        static string Clase(IntPtr h)
        {
            StringBuilder sb = new StringBuilder(256);
            GetClassName(h, sb, sb.Capacity);
            return sb.ToString();
        }

        bool EsVentanaDeApp(IntPtr h, out uint pid)
        {
            pid = 0;
            if (!IsWindowVisible(h)) return false;
            if (GetWindow(h, 4) != IntPtr.Zero) return false;                 // tiene dueño (diálogo)
            int ex = GetWindowLong(h, -20);
            if ((ex & 0x80) != 0 && (ex & 0x40000) == 0) return false;        // ventana de herramientas
            if (GetWindowTextLength(h) == 0) return false;
            int oculta;
            if (DwmGetWindowAttribute(h, 14, out oculta, 4) == 0 && oculta != 0) return false; // apps suspendidas
            string c = Clase(h);
            if (c == "Progman" || c == "WorkerW" || c == "Shell_TrayWnd" || c == "Shell_SecondaryTrayWnd") return false;
            GetWindowThreadProcessId(h, out pid);
            return pid != miPid;
        }

        void Refrescar(bool forzar)
        {
            if (++ticks % 120 == 0) { cachePid.Clear(); cacheAumid.Clear(); cacheRelanzar.Clear(); relanzarVisto.Clear(); }
            Dictionary<string, List<IntPtr>> mapa = new Dictionary<string, List<IntPtr>>();
            List<string> orden = new List<string>();
            Dictionary<string, string> rutas = new Dictionary<string, string>();
            Dictionary<string, string> nombres = new Dictionary<string, string>();
            Dictionary<string, string> argsDe = new Dictionary<string, string>();
            Dictionary<string, string> iconoDe = new Dictionary<string, string>();
            // Otras claves con las que una ventana puede coincidir con una app anclada
            // (p. ej. Brave/Chrome/Discord: se anclan por su .exe aunque su ventana diga "brave.exe --profile-directory=…")
            Dictionary<string, List<string>> alternativas = new Dictionary<string, List<string>>();

            enumRef = delegate (IntPtr h, IntPtr l)
            {
                uint pid;
                if (!EsVentanaDeApp(h, out pid)) return true;
                string exe = RutaProceso(pid);
                if (exe.Length == 0) return true;
                string clave;
                bool marco = Path.GetFileName(exe).Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase);
                string aumid = marco ? AumidVentana(h) : AumidProceso(pid);
                if (aumid.Length > 0)
                {
                    // App de la Tienda: se identifica por su AUMID y se abre con shell:AppsFolder
                    clave = ClaveApp(aumid);
                    rutas[clave] = APPS + aumid;
                }
                else if (marco)
                {
                    string t = Texto(h);
                    clave = "uwp|" + t;
                    rutas[clave] = ""; nombres[clave] = t;
                }
                else
                {
                    clave = exe.ToLowerInvariant();
                    rutas[clave] = exe;
                    // La ventana dice cómo volver a abrirla, con qué icono y nombre (Git Bash, apps web de Chrome/Edge…)
                    string[] pr;
                    // Se guarda en caché; si aún no las tenía (algunas apps las ponen un instante después
                    // de abrir la ventana), se vuelve a mirar cada pocos segundos
                    int vistoEn;
                    if (!cacheRelanzar.TryGetValue(h, out pr) ||
                        (pr[0].Length == 0 && (!relanzarVisto.TryGetValue(h, out vistoEn) || ticks - vistoEn > 4)))
                    {
                        pr = PropiedadesVentana(h, 2, 3, 4);
                        cacheRelanzar[h] = pr;
                        relanzarVisto[h] = ticks;
                    }
                    if (pr[0].Length > 0)
                    {
                        string rexe, rargs;
                        SepararComando(pr[0], out rexe, out rargs);
                        if (File.Exists(rexe))
                        {
                            clave = ClaveComando(rexe, rargs);
                            rutas[clave] = rexe;
                            argsDe[clave] = rargs;
                            iconoDe[clave] = pr[1];
                            string nom = TextoIndirecto(pr[2]);
                            if (nom.Length > 0) nombres[clave] = nom;
                            // Las apps web instaladas (--app-id) sí son apps aparte; el resto se une a su programa anclado
                            string ra = rargs.ToLowerInvariant();
                            if (!ra.Contains("--app-id") && !ra.Contains("--app="))
                            {
                                List<string> al;
                                if (!alternativas.TryGetValue(clave, out al)) { al = new List<string>(); alternativas[clave] = al; }
                                string e1 = exe.ToLowerInvariant(), e2 = rexe.ToLowerInvariant();
                                if (!al.Contains(e1)) al.Add(e1);
                                if (!al.Contains(e2)) al.Add(e2);
                            }
                        }
                    }
                }
                List<IntPtr> lista;
                if (!mapa.TryGetValue(clave, out lista)) { lista = new List<IntPtr>(); mapa[clave] = lista; orden.Add(clave); }
                lista.Add(h);
                return true;
            };
            EnumWindows(enumRef, IntPtr.Zero);

            // Como en Windows: si la app está anclada, sus ventanas van a ese icono (nada nuevo a la derecha)
            Dictionary<string, bool> usadas = new Dictionary<string, bool>();
            foreach (AppDock a in v.fijadas)
            {
                a.Ventanas.Clear();
                foreach (string c in orden)
                {
                    List<string> al;
                    if (c == a.Clave || (alternativas.TryGetValue(c, out al) && al.Contains(a.Clave)))
                    {
                        a.Ventanas.AddRange(mapa[c]);
                        usadas[c] = true;
                    }
                }
            }
            v.abiertas.RemoveAll(delegate (AppDock a) { return !mapa.ContainsKey(a.Clave) || EsFijada(a.Clave) || usadas.ContainsKey(a.Clave); });
            foreach (AppDock a in v.abiertas) { a.Ventanas.Clear(); a.Ventanas.AddRange(mapa[a.Clave]); }
            foreach (string c in orden)
            {
                if (usadas.ContainsKey(c) || EsFijada(c) || v.abiertas.Exists(delegate (AppDock a) { return a.Clave == c; })) continue;
                AppDock n = new AppDock();
                n.Clave = c; n.Ruta = rutas[c];
                if (nombres.ContainsKey(c)) n.Nombre = nombres[c];
                else if (EsShell(n.Ruta)) { n.Nombre = NombreShell(n.Ruta); if (n.Nombre.Length == 0) n.Nombre = n.Ruta.Substring(APPS.Length); }
                else n.Nombre = NombreDe(n.Ruta);
                if (argsDe.ContainsKey(c)) n.Args = argsDe[c];
                if (iconoDe.ContainsKey(c)) n.IconoRes = iconoDe[c];
                n.Icono = n.Ruta.Length == 0 ? null : n.IconoRes.Length > 0 ? IconoRecurso(n.IconoRes, n.Ruta) : Icono(n.Ruta);
                n.Ventanas.AddRange(mapa[c]);
                v.abiertas.Add(n);
            }

            StringBuilder f = new StringBuilder();
            foreach (AppDock a in v.fijadas) f.Append(a.Clave).Append(':').Append(a.Ventanas.Count).Append(',');
            foreach (AppDock a in v.abiertas) f.Append(a.Clave).Append(':').Append(a.Ventanas.Count).Append(',');
            string nueva = f.ToString();
            if (forzar || nueva != firma)
            {
                firma = nueva;
                v.Ordenar();
                v.Layout();
                Posicionar();
                Animacion();
                Pintar();
            }
        }

        bool EsFijada(string clave)
        {
            return v.fijadas.Exists(delegate (AppDock a) { return a.Clave == clave; });
        }

        // ---------- Dibujo ----------
        void Animacion()
        {
            if (anim.Enabled) return;
            ultimoPaso = reloj.Elapsed.TotalSeconds;
            RelojFino(true);
            anim.Start();
        }

        [DllImport("dwmapi.dll")] static extern int DwmFlush();
        [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint p);
        [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint p);
        readonly Stopwatch reloj = Stopwatch.StartNew();
        double ultimoPaso;
        bool relojFino;

        void RelojFino(bool on)
        {
            if (on == relojFino) return;
            relojFino = on;
            try { if (on) timeBeginPeriod(1); else timeEndPeriod(1); } catch { }
        }

        readonly Desenfoque desenfoque = new Desenfoque();
        System.Windows.Forms.Timer vidrioTimer;

        void ConectarVidrio()
        {
            v.PintarVidrio = delegate (Graphics g, GraphicsPath forma) { desenfoque.Pintar(g, forma, vx, vy); };
        }

        // Fotografía el fondo detrás del dock (sin el dock) de vez en cuando, nunca durante una animación
        void RefrescarVidrio(bool forzar)
        {
            if (v.fondo == 0 || !Visible || Escondido || !IsHandleCreated) return;
            if (anim.Enabled && desenfoque.Listo) return;
            if (desenfoque.Actualizar(new Rectangle(vx, vy, v.ancho, v.alto), new IntPtr[] { Handle }, forzar ? 0 : 600))
                Pintar();
        }

        void CambiarFondo(int f)
        {
            v.fondo = f;
            Config.GuardarInt("DockFondo", f);
            RefrescarVidrio(true);
            Pintar();
        }

        void Pintar()
        {
            if (Escondido || !IsHandleCreated) return;
            using (Bitmap bmp = new Bitmap(v.ancho, v.alto, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = TextRenderingHint.AntiAlias;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.Clear(Color.Transparent);
                    v.Dibujar(g);
                }
                Subir(bmp);
            }
        }

        void Subir(Bitmap bmp)
        {
            IntPtr pantalla = GetDC(IntPtr.Zero);
            IntPtr mem = CreateCompatibleDC(pantalla);
            IntPtr hbmp = bmp.GetHbitmap(Color.FromArgb(0));
            IntPtr viejo = SelectObject(mem, hbmp);
            try
            {
                PUNTO pos; pos.x = vx; pos.y = vy;
                TAM tam; tam.cx = bmp.Width; tam.cy = bmp.Height;
                PUNTO src; src.x = 0; src.y = 0;
                MEZCLA mz; mz.op = 0; mz.flags = 0; mz.alfa = 255; mz.formato = 1;
                UpdateLayeredWindow(Handle, pantalla, ref pos, ref tam, mem, ref src, 0, ref mz, 2);
            }
            finally
            {
                SelectObject(mem, viejo);
                DeleteObject(hbmp);
                DeleteDC(mem);
                ReleaseDC(IntPtr.Zero, pantalla);
            }
        }

        // ---------- Ratón ----------
        protected override void OnMouseMove(MouseEventArgs e)
        {
            Reg("MOVE", e.Location, e.Button);
            base.OnMouseMove(e);
            v.Entrar(e.X);
            v.raton = e.Location;
            v.dentro = true;
            if (v.presionado != null && !v.presionado.Inicio && v.presionado.Ruta.Length > 0 && !v.arrastrando &&
                (Control.MouseButtons & MouseButtons.Left) != 0 &&
                Math.Abs(e.X - inicioArrastre.X) + Math.Abs(e.Y - inicioArrastre.Y) > 6 * s)
            {
                v.arrastrando = true;
                // Una app abierta (no fijada) que se arrastra pasa a estar fijada, como en la barra de Windows
                if (!v.presionado.Fijada)
                {
                    v.abiertas.Remove(v.presionado);
                    v.presionado.Fijada = true;
                    v.fijadas.Add(v.presionado);
                    v.Ordenar();
                    v.Layout();
                }
            }
            if (v.arrastrando) Reordenar(e.X);
            v.hover = v.Buscar(v.raton);
            Animacion();
        }

        // ===== REGISTRO TEMPORAL DEL RATÓN (diagnóstico de clics simulados) =====
        // Archivo: %LOCALAPPDATA%\BarraIOS\dock-raton.txt (se guardan las últimas ~400 líneas)
        const bool REGISTRO_RATON = false; // registro temporal apagado (escribía el archivo en cada movimiento del ratón)
        static readonly List<string> regRaton = new List<string>();
        static readonly Stopwatch relojReg = Stopwatch.StartNew();
        void Reg(string evento, Point loc, MouseButtons boton)
        {
            if (!REGISTRO_RATON) return;
            try
            {
                Point cur = Cursor.Position, cli = PointToClient(cur);
                AppDock b = v.Buscar(loc);
                string linea = string.Format("{0,8}ms {1,-10} e={2},{3} btn={4} cursor={5},{6} cliente={7},{8} dentro={9} zona={10} pill=[{11:0},{12:0} {13:0}x{14:0}] presionado={15} buscar={16} arrastrando={17} fg={18}",
                    relojReg.ElapsedMilliseconds, evento, loc.X, loc.Y, boton, cur.X, cur.Y, cli.X, cli.Y, v.dentro,
                    v.ZonaRaton().Contains(loc), v.pill.X, v.pill.Y, v.pill.Width, v.pill.Height,
                    v.presionado == null ? "null" : v.presionado.Nombre, b == null ? "null" : b.Nombre, v.arrastrando,
                    ProgramaDe(GetForegroundWindow()));
                lock (regRaton)
                {
                    regRaton.Add(linea);
                    if (regRaton.Count > 400) regRaton.RemoveRange(0, 100);
                    string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BarraIOS");
                    Directory.CreateDirectory(dir);
                    File.WriteAllLines(Path.Combine(dir, "dock-raton.txt"), regRaton.ToArray());
                }
            }
            catch { }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            Reg("LEAVE", PointToClient(Cursor.Position), MouseButtons.None);
            base.OnMouseLeave(e);
            if (v.arrastrando) return;
            if (v.ZonaRaton().Contains(PointToClient(Cursor.Position))) return; // sigue encima: no es una salida real
            if (SobreVistas()) return; // pasó a las miniaturas de ventanas
            v.dentro = false;
            v.hover = null;
            Animacion();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Reg("DOWN", e.Location, e.Button);
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            v.presionado = v.Buscar(e.Location);
            inicioArrastre = e.Location;
            Reg("DOWN-fin", e.Location, e.Button);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            Reg("UP", e.Location, e.Button);
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Right) { MostrarMenu(v.Buscar(e.Location), e.Location); return; }
            if (e.Button == MouseButtons.Middle)
            {
                // Clic con la rueda: abre una ventana nueva de la app, como en Windows
                AppDock am = v.Buscar(e.Location);
                if (am != null && !am.Inicio && am.Ruta.Length > 0) { am.VEscala -= 2.5f; OcultarVistas(); Lanzar(am); Animacion(); }
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            if (v.arrastrando)
            {
                v.arrastrando = false;
                Guardar();
                v.Layout();
            }
            else
            {
                AppDock a = v.Buscar(e.Location);
                Reg(a != null && a == v.presionado ? "UP->CLIC" : "UP-sinclic", e.Location, e.Button);
                if (a != null && a == v.presionado) Clic(a);
            }
            v.presionado = null;
            Animacion();
        }

        // Arrastrar para cambiar el orden de las apps fijadas
        void Reordenar(float x)
        {
            // Puede moverse varios puestos de golpe si el cursor va rápido
            for (int vuelta = 0; vuelta < 30; vuelta++)
            {
                int i = v.fijadas.IndexOf(v.presionado);
                if (i < 0) return;
                int j = -1;
                if (i > 0 && x < v.fijadas[i - 1].X) j = i - 1;
                else if (i < v.fijadas.Count - 1 && x > v.fijadas[i + 1].X) j = i + 1;
                if (j < 0) return;
                AppDock t = v.fijadas[i]; v.fijadas[i] = v.fijadas[j]; v.fijadas[j] = t;
                v.Ordenar();
                v.Layout();
            }
        }

        // ---------- Miniaturas de ventanas al pasar el cursor ----------
        Vistas vistas;
        System.Windows.Forms.Timer vistasTimer;
        AppDock vistaCandidata;
        double vistaDesde, vistaUltimaVez;
        const double ESPERA_VISTAS = 0.35;   // lo que hay que quedarse sobre el icono para que aparezcan
        const double GRACIA_VISTAS = 0.30;   // margen al salir (lo justo para subir el cursor hasta las miniaturas)
        const double CAMBIO_VISTAS = 0.50;   // hay que quedarse un momento sobre OTRA app para que cambien sus miniaturas
        bool vistasFijas;                    // abiertas con un clic: se quedan hasta elegir o hacer clic afuera
        AppDock otraCandidata; double otraDesde;
        bool botonAntesV;
        [DllImport("user32.dll", EntryPoint = "GetAsyncKeyState")] static extern short TeclaAsync(int tecla);

        bool SobreVistas()
        {
            return vistas != null && vistas.Visible && vistas.Bounds.Contains(Cursor.Position);
        }

        void MostrarVistas(AppDock a)
        {
            float cx = float.IsNaN(a.PL) ? a.DX : (a.PL + a.PR) / 2;
            float arriba = float.IsNaN(a.PT) ? v.pill.Y : a.PT;
            Rectangle mon = Screen.FromHandle(Handle).Bounds;
            vistas.Mostrar(a, vx + (int)Math.Round(cx), vy + (int)Math.Round(arriba - 6 * s), mon);
            vistaUltimaVez = reloj.Elapsed.TotalSeconds;
            if (!v.sinTip && vistas.Visible) { v.sinTip = true; Pintar(); }
        }

        void OcultarVistas()
        {
            vistaCandidata = null; otraCandidata = null; vistasFijas = false;
            if (vistas == null) return;
            bool estaba = vistas.Visible;
            vistas.Ocultar();
            if (v.sinTip) { v.sinTip = false; if (estaba) Animacion(); }
            // El cursor estaba sobre las miniaturas (fuera del dock): Windows no avisa al dock de que
            // el ratón "salió", así que el icono se quedaba agrandado. Se suelta aquí.
            if (estaba && !v.arrastrando && v.dentro && !v.ZonaRaton().Contains(PointToClient(Cursor.Position)))
            {
                v.dentro = false; v.hover = null; Animacion();
            }
        }

        // Con el cursor en las miniaturas, el dock "señala" la app de esas miniaturas (no la última
        // por la que pasó el cursor, p. ej. Outlook camino a la miniatura de Brave)
        void SenalarAppDeVistas()
        {
            AppDock ap = vistas.App;
            if (ap == null || !v.todos.Contains(ap) || v.arrastrando) return;
            if (v.hover == ap && Math.Abs(v.raton.X - ap.XA) <= 1) return;
            v.raton = new PointF(ap.XA, v.pill.Y + v.pill.Height / 2);
            v.dentro = true;
            v.hover = ap;
            otraCandidata = null;
            Animacion();
        }

        void VigilarVistas()
        {
            RevisarInicio();
            RevisarActiva();
            if (vistas == null) return;
            if (vistas.MenuAbierto) return; // menú de una miniatura abierto: el panel se queda
            if (inicioConCursor) { if (vistas.Visible) OcultarVistas(); return; }
            double ahora = reloj.Elapsed.TotalSeconds;
            if (!Visible || Escondido || v.arrastrando || menu.Visible) { if (vistas.Visible) OcultarVistas(); vistaCandidata = null; return; }

            bool boton = (TeclaAsync(0x01) & 0x8000) != 0 || (TeclaAsync(0x02) & 0x8000) != 0;
            bool clicNuevo = boton && !botonAntesV;
            botonAntesV = boton;
            if (vistas.Visible && vistasFijas)
            {
                // Abiertas con un clic (como en Windows): pasar sobre otras apps no las cierra;
                // se cierran al elegir una, con un clic afuera o con otro clic en el icono
                bool enDock = v.ZonaRaton().Contains(PointToClient(Cursor.Position));
                if (clicNuevo && !SobreVistas() && !enDock) { OcultarVistas(); return; }
                if (SobreVistas()) SenalarAppDeVistas();
                AppDock fa = vistas.App;
                if (fa == null || Vistas.Abiertas(fa) == 0) OcultarVistas();
                else if (Vistas.Firma(fa) != vistas.FirmaActual) MostrarVistas(fa);
                return;
            }

            if (SobreVistas())
            {
                vistaUltimaVez = ahora;
                AppDock ap = vistas.App;
                SenalarAppDeVistas();
                if (ap == null || Vistas.Abiertas(ap) == 0) OcultarVistas();
                else if (Vistas.Firma(ap) != vistas.FirmaActual) MostrarVistas(ap); // se abrió o cerró una ventana
                return;
            }

            AppDock h = (v.dentro && v.presionado == null && arrastreSobreActivo == false) ? v.Buscar(PointToClient(Cursor.Position)) : null;
            if (h != null && !h.Inicio && Vistas.Abiertas(h) >= 1)
            {
                if (vistas.Visible)
                {
                    if (h == vistas.App)
                    {
                        vistaUltimaVez = ahora; otraCandidata = null;
                        if (Vistas.Firma(h) != vistas.FirmaActual) MostrarVistas(h);
                    }
                    else
                    {
                        // Pasar de largo por otra app (camino a la miniatura) no cambia nada: hay que quedarse un momento
                        if (h != otraCandidata) { otraCandidata = h; otraDesde = ahora; }
                        else if (ahora - otraDesde >= CAMBIO_VISTAS) { vistaUltimaVez = ahora; otraCandidata = null; MostrarVistas(h); }
                    }
                }
                else
                {
                    vistaUltimaVez = ahora;
                    if (h != vistaCandidata) { vistaCandidata = h; vistaDesde = ahora; }
                    else if (ahora - vistaDesde >= ESPERA_VISTAS) MostrarVistas(h);
                }
                return;
            }
            vistaCandidata = null; otraCandidata = null;
            if (!vistas.Visible) return;
            // Fuera de la app (otra sin ventanas, espacio vacío o fuera del dock): se espera un momento antes de cerrar
            if (ahora - vistaUltimaVez > GRACIA_VISTAS)
            {
                OcultarVistas();
                if (v.dentro && !v.ZonaRaton().Contains(PointToClient(Cursor.Position))) { v.dentro = false; v.hover = null; Animacion(); }
            }
        }

        void Clic(AppDock a)
        {
            a.VEscala -= 2.5f; // pequeño rebote
            if (vistas.Visible && vistas.App != a) OcultarVistas(); // clic en otra app: se cierran las miniaturas que había
            if (a.Inicio) { Teclas.Tecla(0x5B); return; } // tecla Windows: abre el menú Inicio
            Keys mod = Control.ModifierKeys;
            bool ctrl = (mod & Keys.Control) != 0, shift = (mod & Keys.Shift) != 0;
            if (ctrl && shift) { OcultarVistas(); Lanzar(a, true); return; }  // Ctrl+Shift+clic: como administrador
            if (shift) { OcultarVistas(); Lanzar(a); return; }                 // Shift+clic: ventana nueva
            if (ctrl && a.Ventanas.Count > 1)                                  // Ctrl+clic: pasa a la siguiente ventana
            {
                OcultarVistas();
                int i = a.Ventanas.IndexOf(GetForegroundWindow());
                Activar(a.Ventanas[(i + 1) % a.Ventanas.Count]);
                return;
            }
            if (a.Ventanas.Count == 0) { Lanzar(a); return; }

            if (a.Ventanas.Count > 1)
            {
                // Varias ventanas: se muestran las miniaturas para elegir cuál abrir (como en Windows).
                // Quedan fijas hasta elegir, hacer clic afuera o volver a hacer clic en el icono
                if (vistas.Visible && vistas.App == a)
                {
                    if (vistasFijas) OcultarVistas(); else vistasFijas = true;
                    return;
                }
                MostrarVistas(a);
                vistasFijas = vistas.Visible;
                return;
            }
            OcultarVistas(); // con una sola ventana el clic la abre o la minimiza directamente
            IntPtr fg = GetForegroundWindow();
            if (a.Ventanas.Contains(fg)) ShowWindow(fg, 6); // minimizar
            else Activar(a.Ventanas[0]);
        }

        void Activar(IntPtr h)
        {
            if (IsIconic(h)) ShowWindow(h, 9); // restaurar
            // Ventana de administrador minimizada: Windows no deja que un programa normal la restaure;
            // el cambio de ventana de Alt+Tab sí puede
            if (IsIconic(h)) { SwitchToThisWindow(h, true); return; }
            if (SetForegroundWindow(h) && GetForegroundWindow() == h) return;
            // Windows a veces no deja pasar al frente: se "une" el teclado con la app que tiene el foco.
            // (Antes se simulaba la tecla Alt, pero en apps como Claude o VS Code eso abre el menú
            // Archivo/Edición/Ver…)
            try
            {
                uint pidFg;
                uint hiloFg = GetWindowThreadProcessId(GetForegroundWindow(), out pidFg), yo = GetCurrentThreadId();
                bool unido = hiloFg != yo && AttachThreadInput(hiloFg, yo, true);
                BringWindowToTop(h);
                SetForegroundWindow(h);
                if (unido) AttachThreadInput(hiloFg, yo, false);
                if (GetForegroundWindow() != h) SwitchToThisWindow(h, true); // el mismo cambio que hace Alt+Tab
            }
            catch { }
        }

        static void Lanzar(AppDock a) { Lanzar(a, false); }
        static void Lanzar(AppDock a, bool admin)
        {
            if (a.Ruta.Length == 0) return;
            a.LanzadaEn = DateTime.Now;
            if (EsShell(a.Ruta))
            {
                try { Process.Start("explorer.exe", "\"" + a.Ruta + "\""); } catch { }
                return;
            }
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(a.Ruta, a.Args);
                psi.UseShellExecute = true;
                if (admin) psi.Verb = "runas"; // Windows pide permiso (UAC)
                string dir = Path.GetDirectoryName(a.Ruta);
                if (!string.IsNullOrEmpty(dir)) psi.WorkingDirectory = dir;
                Process.Start(psi);
            }
            catch { }
        }

        // "Finalizar tarea" de Windows 11: cierra a la fuerza una app que no responde
        void FinalizarTarea(AppDock a)
        {
            List<uint> pids = new List<uint>();
            foreach (IntPtr h in a.Ventanas.ToArray())
            {
                uint pid; GetWindowThreadProcessId(h, out pid);
                if (pid == 0 || pid == miPid) continue;
                string prog = ProgramaDe(h);
                // El Explorador y el marco de las apps de la Tienda llevan dentro otras cosas de Windows:
                // a esos solo se les pide cerrar la ventana
                if (prog == "explorer.exe" || prog == "applicationframehost.exe") { CerrarVentanaSegura(h); continue; }
                if (!pids.Contains(pid)) pids.Add(pid);
            }
            foreach (uint pid in pids)
            {
                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo("taskkill", "/pid " + pid + " /t /f");
                    psi.CreateNoWindow = true; psi.UseShellExecute = false;
                    psi.WindowStyle = ProcessWindowStyle.Hidden;
                    Process.Start(psi);
                }
                catch { try { Process.GetProcessById((int)pid).Kill(); } catch { } }
            }
            System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
            t.Interval = 500;
            t.Tick += delegate { t.Stop(); t.Dispose(); Refrescar(false); Animacion(); };
            t.Start();
        }

        // ---------- Menú de clic derecho ----------
        ToolStripMenuItem Opcion(string texto, EventHandler h)
        {
            ToolStripMenuItem i = new ToolStripMenuItem(texto);
            i.Click += h;
            menu.Items.Add(i);
            return i;
        }

        void MostrarMenu(AppDock a, Point p)
        {
            OcultarVistas();
            menu.Items.Clear();
            if (a != null && !a.Inicio)
            {
                ToolStripMenuItem t = new ToolStripMenuItem(a.Nombre);
                t.Enabled = false;
                menu.Items.Add(t);
                menu.Items.Add(new ToolStripSeparator());
                // Anclar / Desanclar, como en la barra de tareas de Windows
                if (a.Fijada)
                    Opcion("Desanclar del dock", delegate { v.fijadas.Remove(a); a.Fijada = false; Guardar(); Refrescar(true); });
                else if (a.Ruta.Length > 0)
                    Opcion("Anclar al dock", delegate { v.abiertas.Remove(a); a.Fijada = true; v.fijadas.Add(a); Guardar(); Refrescar(true); });
                else
                {
                    ToolStripMenuItem no = Opcion("Anclar al dock", delegate { });
                    no.Enabled = false; // esta ventana no tiene un programa que se pueda abrir de nuevo
                }
                if (a.Ruta.Length > 0) Opcion(a.Ventanas.Count > 0 ? "Abrir otra ventana" : "Abrir", delegate { Lanzar(a); });
                if (a.Ventanas.Count > 0)
                    Opcion(a.Ventanas.Count > 1 ? "Cerrar todas las ventanas" : "Cerrar ventana", delegate
                    {
                        foreach (IntPtr h in a.Ventanas.ToArray()) CerrarVentanaSegura(h);
                    });
                if (a.Ventanas.Count > 0) Opcion("Finalizar tarea", delegate { FinalizarTarea(a); });
                menu.Items.Add(new ToolStripSeparator());
            }
            // Tamaño del dock
            ToolStripMenuItem tam = new ToolStripMenuItem("Tamaño del dock");
            int actual = Config.LeerInt("DockTamano", 100);
            string[] nombres = { "Muy pequeño", "Pequeño", "Normal", "Grande", "Muy grande" };
            for (int i = 0; i < TAMANOS.Length; i++)
            {
                int pct = TAMANOS[i];
                ToolStripMenuItem it = new ToolStripMenuItem(nombres[i] + " (" + pct + "%)");
                it.Checked = pct == actual;
                it.Click += delegate { CambiarTamano(pct); };
                tam.DropDownItems.Add(it);
            }
            MenuW11.Radio(Items(tam));
            menu.Items.Add(tam);
            ToolStripMenuItem fon = new ToolStripMenuItem("Fondo del dock");
            string[] fondos = { "Negro", "Transparente mate (oscuro)", "Transparente mate (claro)" };
            for (int i = 0; i < 3; i++)
            {
                int f = i;
                ToolStripMenuItem it = new ToolStripMenuItem(fondos[i]);
                it.Checked = v.fondo == f;
                it.Click += delegate { CambiarFondo(f); };
                fon.DropDownItems.Add(it);
            }
            MenuW11.Radio(Items(fon));
            menu.Items.Add(fon);
            ToolStripMenuItem efIpad = Opcion("Efecto: estilo iPad", delegate { CambiarEfecto(false); });
            efIpad.Checked = !v.modoMac;
            ToolStripMenuItem efMac = Opcion("Efecto: estilo Mac (lupa)", delegate { CambiarEfecto(true); });
            efMac.Checked = v.modoMac;
            MenuW11.Radio(efIpad, efMac);
            menu.Items.Add(new ToolStripSeparator());
            Opcion("Añadir app al dock…", delegate { ElegirApp(); });
            ToolStripMenuItem tb = Opcion("Ocultar la barra de tareas de Windows", delegate { BarraWindows(!BarraWindowsOculta()); });
            tb.Checked = BarraWindowsOculta();
            MenuW11.Fijo(tb, delegate { tb.Checked = BarraWindowsOculta(); });
            Opcion("Quitar el dock", delegate { Config.GuardarInt("Dock2", 0); BarraWindows(false); Close(); }); // la barra de Windows vuelve
            MenuW11.Aplicar(menu);
            menu.Show(this, p);
        }

        static ToolStripMenuItem[] Items(ToolStripMenuItem padre)
        {
            List<ToolStripMenuItem> l = new List<ToolStripMenuItem>();
            foreach (ToolStripItem x in padre.DropDownItems) { ToolStripMenuItem mi = x as ToolStripMenuItem; if (mi != null) l.Add(mi); }
            return l.ToArray();
        }

        // Cambia el tamaño al instante, sin cerrar el dock (no parpadea la barra de Windows)
        void CambiarTamano(int pct)
        {
            if (pct == Config.LeerInt("DockTamano", 100)) return;
            Config.GuardarInt("DockTamano", pct);
            Reconstruir();
        }

        // Cambiaron las pantallas (Win+P, otra resolución o escala): el dock vuelve a su lugar
        public void Reacomodar(bool cambioEscala)
        {
            ultimo = new RECT(); // fuerza a volver a avisar a Windows del espacio del dock
            if (cambioEscala) Reconstruir();
            else { v.Layout(); Refrescar(true); }
            Posicionar();
            Animacion();
        }

        void Reconstruir()
        {
            bool mac = v.modoMac;
            s = EscalaDock();
            int fo = v.fondo;
            v = new DockVista(s);
            v.modoMac = mac;
            v.fondo = fo;
            ConectarVidrio();
            foreach (Bitmap b in cacheIconos.Values) if (b != null) b.Dispose();
            cacheIconos.Clear(); // los iconos se vuelven a preparar en el nuevo tamaño
            CargarFijadas();
            firma = "";
            Refrescar(true);
        }

        void CambiarEfecto(bool mac)
        {
            v.modoMac = mac;
            Config.GuardarInt("DockEfecto", mac ? 1 : 0);
            Animacion();
        }

        void ElegirApp()
        {
            using (OpenFileDialog d = new OpenFileDialog())
            {
                d.Title = "Elige una app para el dock";
                d.Filter = "Apps y accesos directos|*.exe;*.lnk|Todos los archivos|*.*";
                d.DereferenceLinks = false;
                try { d.InitialDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs"); } catch { }
                if (d.ShowDialog() == DialogResult.OK) AgregarFijada(d.FileName);
            }
        }

        // Arrastrar un .exe o un acceso directo encima del dock lo fija
        // ---------- Arrastrar archivos sobre el dock ----------
        // Si mantienes un archivo encima de un icono ~0,6 s, esa app pasa al frente (o se abre)
        // para que lo sueltes dentro, por ejemplo en un chat de WhatsApp.
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr h);
        [DllImport("user32.dll")] static extern bool AttachThreadInput(uint a, uint b, bool unir);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] static extern void SwitchToThisWindow(IntPtr h, bool altTab);

        AppDock arrastreSobre;
        bool arrastreSobreActivo; // hay un archivo siendo arrastrado sobre el dock
        readonly Stopwatch arrastreReloj = new Stopwatch();
        bool arrastreAbierto;
        System.Windows.Forms.Timer muelle;
        const double ESPERA_ARRASTRE = 0.6;

        static bool SonApps(string[] archivos)
        {
            foreach (string f in archivos)
                if (!f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return false;
            return archivos.Length > 0;
        }

        void ArrastreEn(Point pantalla, DragEventArgs e)
        {
            Point c = PointToClient(pantalla);
            v.Entrar(c.X);
            v.raton = c; v.dentro = true;
            AppDock a = v.Buscar(c);
            v.hover = a;
            if (a != arrastreSobre) { arrastreSobre = a; arrastreAbierto = false; arrastreReloj.Restart(); }
            if (e != null)
            {
                string[] archivos = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (archivos != null && SonApps(archivos) && (a == null || a.Inicio)) e.Effect = DragDropEffects.Link; // fijar en el dock
                else if (a != null && !a.Inicio) e.Effect = DragDropEffects.Copy; // la app reacciona (se abre o pasa al frente)
                else e.Effect = DragDropEffects.None; // se suelta dentro de la app, no en el dock
            }
            Animacion();
        }

        void Muelle(object sender, EventArgs e)
        {
            if (arrastreSobre == null || arrastreAbierto || arrastreSobre.Inicio) return;
            if (arrastreReloj.Elapsed.TotalSeconds < ESPERA_ARRASTRE) return;
            arrastreAbierto = true;
            AppDock a = arrastreSobre;
            a.VEscala -= 2.5f; // pequeño rebote, como al hacer clic
            if (a.Ventanas.Count > 0)
            {
                // Si ya tiene una ventana al frente, esa; si no, la primera (la más reciente)
                IntPtr fg = GetForegroundWindow();
                AlFrente(a.Ventanas.Contains(fg) ? fg : a.Ventanas[0]);
            }
            else Lanzar(a);
        }

        // Trae una ventana al frente aunque el foco lo tenga el Explorador (que está arrastrando)
        void AlFrente(IntPtr h)
        {
            try
            {
                if (IsIconic(h)) ShowWindow(h, 9);
                SetWindowPos(h, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); // TOPMOST, sin mover ni activar
                SetWindowPos(h, new IntPtr(-2), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); // vuelve a normal, ya encima
                uint pidFg;
                uint hiloFg = GetWindowThreadProcessId(GetForegroundWindow(), out pidFg), yo = GetCurrentThreadId();
                bool unido = hiloFg != yo && AttachThreadInput(hiloFg, yo, true);
                BringWindowToTop(h);
                SetForegroundWindow(h);
                if (unido) AttachThreadInput(hiloFg, yo, false);
                // Algunas apps (p. ej. Claude, que usa Electron) no aceptan pasar al frente así mientras
                // el Explorador arrastra: se usa el mismo cambio de ventana que hace Alt+Tab
                if (GetForegroundWindow() != h) SwitchToThisWindow(h, true);
            }
            catch { }
        }

        void FinArrastre()
        {
            arrastreSobreActivo = false;
            arrastreSobre = null; arrastreAbierto = false; arrastreReloj.Reset();
            if (muelle != null) muelle.Stop();
        }

        protected override void OnDragEnter(DragEventArgs e)
        {
            base.OnDragEnter(e);
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) { e.Effect = DragDropEffects.None; return; }
            if (muelle == null)
            {
                muelle = new System.Windows.Forms.Timer();
                muelle.Interval = 50;
                muelle.Tick += Muelle;
            }
            arrastreSobre = null;
            arrastreSobreActivo = true;
            OcultarVistas(); // al arrastrar un archivo no se muestran miniaturas: la app pasa al frente directamente
            muelle.Start();
            ArrastreEn(new Point(e.X, e.Y), e);
        }

        protected override void OnDragOver(DragEventArgs e)
        {
            base.OnDragOver(e);
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) { e.Effect = DragDropEffects.None; return; }
            ArrastreEn(new Point(e.X, e.Y), e);
        }

        protected override void OnDragLeave(EventArgs e)
        {
            base.OnDragLeave(e);
            FinArrastre();
            v.dentro = false; v.hover = null;
            Animacion();
        }

        protected override void OnDragDrop(DragEventArgs e)
        {
            base.OnDragDrop(e);
            AppDock sobre = v.Buscar(PointToClient(new Point(e.X, e.Y)));
            FinArrastre();
            string[] archivos = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (archivos == null) return;
            if (SonApps(archivos) && (sobre == null || sobre.Inicio))
            {
                foreach (string f in archivos) AgregarFijada(f); // .exe o acceso directo: se fija en el dock
                return;
            }
            // Soltar archivos sobre el icono de un programa: los abre con ese programa (ej. VS Code)
            if (sobre != null && !sobre.Inicio && sobre.Ruta.Length > 0 && !EsShell(sobre.Ruta))
            {
                try
                {
                    StringBuilder args = new StringBuilder();
                    foreach (string f in archivos) args.Append('"').Append(f).Append("\" ");
                    ProcessStartInfo psi = new ProcessStartInfo(sobre.Ruta, args.ToString().Trim());
                    psi.UseShellExecute = true;
                    Process.Start(psi);
                }
                catch { }
            }
        }

        // ---------- Barra de tareas de Windows ----------
        public static bool BarraWindowsOculta()
        {
            try
            {
                APPBARDATA a = new APPBARDATA();
                a.cbSize = Marshal.SizeOf(typeof(APPBARDATA));
                a.hWnd = FindWindow("Shell_TrayWnd", null);
                return (SHAppBarMessage(ABM_GETSTATE, ref a).ToInt64() & 1) != 0;
            }
            catch { return false; }
        }

        // Al cambiar de pantallas (Win+P) el Explorador a veces pierde el "ocultar automáticamente" de su barra
        // (y muestra el aviso "Una barra de herramientas ya está oculta en este lado…"). Entonces la barra de
        // Windows vuelve a reservar su espacio abajo y empuja el dock hacia arriba. Aquí se le devuelve.
        public static void RevisarAutoOcultar()
        {
            try
            {
                if (Config.LeerInt("BarraOculta", 0) != 1 || BarraWindowsOculta()) return;
                APPBARDATA a = new APPBARDATA();
                a.cbSize = Marshal.SizeOf(typeof(APPBARDATA));
                a.hWnd = FindWindow("Shell_TrayWnd", null);
                if (a.hWnd == IntPtr.Zero) return;
                a.lParam = (IntPtr)1;
                SHAppBarMessage(ABM_SETSTATE, ref a);
                if (DockActivo) Revelar(false);
            }
            catch { }
        }

        public static void BarraWindows(bool ocultar)
        {
            try
            {
                APPBARDATA a = new APPBARDATA();
                a.cbSize = Marshal.SizeOf(typeof(APPBARDATA));
                a.hWnd = FindWindow("Shell_TrayWnd", null);
                a.lParam = (IntPtr)(ocultar ? 1 : 2); // 1 = ocultar automáticamente, 2 = siempre visible
                SHAppBarMessage(ABM_SETSTATE, ref a);
            }
            catch { }
            Config.GuardarInt("BarraOculta", ocultar ? 1 : 0);
            // Con el dock abierto se esconde del todo (ya no asoma al tocar el borde de abajo)
            if (DockActivo) Revelar(!ocultar);
            else Revelar(true);
        }

        // ---------- Barra de Windows escondida del todo ----------
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr padre, IntPtr despues, string cls, string title);

        public static bool DockActivo;     // el dock está abierto
        public static bool Revelada;       // se muestra un momento (p. ej. para abrir los iconos ocultos)

        static List<IntPtr> Barras()
        {
            List<IntPtr> l = new List<IntPtr>();
            IntPtr h = FindWindow("Shell_TrayWnd", null);
            if (h != IntPtr.Zero) l.Add(h);
            IntPtr s2 = IntPtr.Zero;
            while ((s2 = FindWindowEx(IntPtr.Zero, s2, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero) l.Add(s2); // otros monitores
            return l;
        }

        [DllImport("user32.dll", EntryPoint = "GetWindowLong")] static extern int LeerEstilo(IntPtr h, int idx);
        [DllImport("user32.dll", EntryPoint = "SetWindowLong")] static extern int PonerEstilo(IntPtr h, int idx, int val);
        [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr h, int key, byte alfa, int flags);

        // Hace la barra de Windows invisible (o la devuelve a la normalidad) sin quitarla:
        // así se puede abrir el panel de iconos ocultos sin que se vea la barra
        public static bool BarraInvisible;
        public static void Invisible(bool invisible)
        {
            try
            {
                foreach (IntPtr h in Barras())
                {
                    int ex = LeerEstilo(h, -20);
                    if (invisible)
                    {
                        PonerEstilo(h, -20, ex | 0x80000);              // WS_EX_LAYERED
                        SetLayeredWindowAttributes(h, 0, 0, 0x2);       // alfa 0
                    }
                    else if ((ex & 0x80000) != 0)
                    {
                        SetLayeredWindowAttributes(h, 0, 255, 0x2);
                        PonerEstilo(h, -20, ex & ~0x80000);
                    }
                }
                BarraInvisible = invisible;
            }
            catch { }
        }

        public static void Revelar(bool mostrar)
        {
            if (mostrar && !Revelada && BarraInvisible) Invisible(false); // por seguridad: nunca queda invisible
            try { foreach (IntPtr h in Barras()) ShowWindow(h, mostrar ? 8 : 0); } catch { } // SW_SHOWNA / SW_HIDE
        }

        public static bool OcultaDelTodo { get { return DockActivo && Config.LeerInt("BarraOculta", 0) == 1; } }

        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(PUNTOW p);
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint flags);
        static string ProgramaDe(IntPtr hwnd)
        {
            try
            {
                uint pid; GetWindowThreadProcessId(hwnd, out pid);
                IntPtr h = OpenProcess(0x1000, false, pid);
                if (h == IntPtr.Zero) return "";
                try
                {
                    StringBuilder sb = new StringBuilder(512); int n = sb.Capacity;
                    return QueryFullProcessImageName(h, 0, sb, ref n) ? Path.GetFileName(sb.ToString()).ToLowerInvariant() : "";
                }
                finally { CloseHandle(h); }
            }
            catch { return ""; }
        }

        // La capa de "Recortes" (Win+Shift+S, Impr Pant) ocupa toda la pantalla, pero no es un juego ni un video:
        // el dock y el notch se quedan en su sitio (y salen en la captura)
        // ¿Sigue habiendo de verdad una app a pantalla completa? Windows a veces no avisa cuando
        // se cierra (p. ej. el proyector de OBS), y el dock y el notch se quedaban escondidos para siempre
        [DllImport("user32.dll", EntryPoint = "GetWindowRect")] static extern bool RectVentana(IntPtr h, out RECT r);
        [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);
        [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")] static extern int MarcoVentana(IntPtr h, int attr, out RECT r, int size);
        static readonly string[] clasesShell = { "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd" };

        // ¿Hay de verdad una app a pantalla completa en el monitor? Se recorren las ventanas de arriba
        // hacia abajo: si la primera ventana "normal" que se encuentra tapa todo el monitor, sí.
        // No depende de cuál tenga el foco (Windows a veces avisa mal, p. ej. con el proyector de OBS)
        public static bool HayPantallaCompleta() { return HayPantallaCompleta(Screen.PrimaryScreen.Bounds); }
        public static bool HayPantallaCompleta(Rectangle mon)
        {
            try
            {
                uint yo = (uint)Process.GetCurrentProcess().Id;
                bool resultado = false;
                EnumWindows(delegate (IntPtr h, IntPtr l)
                {
                    if (!IsWindowVisible(h) || IsIconic(h)) return true;
                    int ex = GetWindowLong(h, -20);
                    if ((ex & 0x20) != 0 || (ex & 0x80) != 0) return true; // capas transparentes y ventanas de herramientas
                    int oculta;
                    if (DwmGetWindowAttribute(h, 14, out oculta, 4) == 0 && oculta != 0) return true; // ventana "cloaked"
                    uint pid; GetWindowThreadProcessId(h, out pid);
                    if (pid == yo) return true;
                    StringBuilder cl = new StringBuilder(64);
                    GetClassName(h, cl, 64);
                    if (Array.IndexOf(clasesShell, cl.ToString()) >= 0) return true;
                    RECT r;
                    if (MarcoVentana(h, 9, out r, 16) != 0) return true;
                    Rectangle rr = Rectangle.FromLTRB(r.left, r.top, r.right, r.bottom);
                    if (rr.Width < 100 || rr.Height < 100 || !rr.IntersectsWith(mon)) return true;
                    bool tapa = rr.Left <= mon.Left && rr.Top <= mon.Top && rr.Right >= mon.Right && rr.Bottom >= mon.Bottom;
                    bool maximizadaConBarra = IsZoomed(h) && (GetWindowLong(h, -16) & 0x00C00000) == 0x00C00000;
                    if (tapa && !maximizadaConBarra) { resultado = true; return false; }
                    if ((ex & 0x8) == 0) return false; // ventana normal que no tapa todo: no hay pantalla completa
                    return true;                       // ventanita "siempre encima" (p. ej. imagen en imagen): se sigue buscando
                }, IntPtr.Zero);
                return resultado;
            }
            catch { return true; } // ante la duda no se cambia nada
        }

        // ¿Está abierto el menú Inicio (o la búsqueda) de Windows?
        public static bool InicioAbierto()
        {
            string prog = ProgramaDe(GetForegroundWindow());
            return prog == "startmenuexperiencehost.exe" || prog == "searchhost.exe" || prog == "searchapp.exe" || prog == "shellexperiencehost.exe";
        }

        // Que la ventana NO se vuelva transparente durante la vista previa ("Peek") de Windows
        [DllImport("dwmapi.dll", EntryPoint = "DwmSetWindowAttribute")] static extern int AtributoDwm(IntPtr h, int attr, ref int val, int size);
        public static void SinPeek(IntPtr h)
        {
            try { int si = 1; AtributoDwm(h, 12, ref si, 4); } catch { } // DWMWA_EXCLUDED_FROM_PEEK
        }

        public static bool EsCaptura()
        {
            string[] capturas = { "snippingtool.exe", "screenclippinghost.exe", "screensketch.exe" };
            IntPtr fg = GetForegroundWindow();
            Rectangle pant = Screen.PrimaryScreen.Bounds;
            PUNTOW c; c.x = pant.X + pant.Width / 2; c.y = pant.Y + pant.Height / 2;
            IntPtr centro = GetAncestor(WindowFromPoint(c), 2); // GA_ROOT
            foreach (IntPtr h in new IntPtr[] { fg, centro })
            {
                if (h == IntPtr.Zero) continue;
                string prog = ProgramaDe(h);
                if (Array.IndexOf(capturas, prog) >= 0) return true;
            }
            return false;
        }

        // ---------- La barra de Windows se esconde al instante si intenta aparecer ----------
        delegate void EventoMostrar(IntPtr hook, uint ev, IntPtr hwnd, int idObj, int idHijo, uint hilo, uint tiempo);
        [DllImport("user32.dll", EntryPoint = "SetWinEventHook")]
        static extern IntPtr GanchoMostrar(uint min, uint max, IntPtr mod, EventoMostrar cb, uint pid, uint tid, uint flags);
        static EventoMostrar cbMostrar;
        static IntPtr hookMostrar;
        static List<IntPtr> barrasConocidas = new List<IntPtr>();

        static void EscucharBarra(bool on)
        {
            if (on && hookMostrar == IntPtr.Zero)
            {
                cbMostrar = AlMostrarse;
                hookMostrar = GanchoMostrar(0x8002, 0x8002, IntPtr.Zero, cbMostrar, 0, 0, 0x0002); // EVENT_OBJECT_SHOW
                barrasConocidas = Barras();
            }
            else if (!on && hookMostrar != IntPtr.Zero) { UnhookWinEvent(hookMostrar); hookMostrar = IntPtr.Zero; }
        }

        static void AlMostrarse(IntPtr hook, uint ev, IntPtr hwnd, int idObj, int idHijo, uint hilo, uint tiempo)
        {
            if (idObj != 0 || !barrasConocidas.Contains(hwnd)) return;
            if (OcultaDelTodo && !Revelada) ShowWindow(hwnd, 0);
        }

        // Si el Explorador la vuelve a mostrar (al reiniciarse, cambiar de pantalla…), se esconde otra vez
        static int ticksAuto, intentosAuto;
        static void Vigilar()
        {
            // Cada 10 s: si la barra de Windows perdió el "ocultar automáticamente" (le vuelve a reservar
            // su espacio abajo y las ventanas maximizadas no llegan al fondo), se le devuelve.
            // Como mucho 3 intentos seguidos, para no repetir el aviso del Explorador si algo lo impide.
            if (++ticksAuto >= 10)
            {
                ticksAuto = 0;
                if (OcultaDelTodo && !BarraWindowsOculta()) { if (intentosAuto < 3) { intentosAuto++; RevisarAutoOcultar(); } }
                else intentosAuto = 0;
            }
            barrasConocidas = Barras(); // por si el Explorador se reinició (ventanas nuevas)
            if (!OcultaDelTodo || Revelada) return;
            try { foreach (IntPtr h in Barras()) if (IsWindowVisible(h)) ShowWindow(h, 0); } catch { }
        }
    }
    // =====================================================================
    //  Animación de "succión" (tipo genio de Mac) de una ventana hacia el dock.
    //  Usa la miniatura de la ventana que mantiene Windows (DWM), sin capturar pantalla.
    // =====================================================================
    class Succion : Form
    {
        [DllImport("dwmapi.dll")] static extern int DwmRegisterThumbnail(IntPtr destino, IntPtr origen, out IntPtr thumb);
        [DllImport("dwmapi.dll")] static extern int DwmUnregisterThumbnail(IntPtr thumb);
        [DllImport("dwmapi.dll")] static extern int DwmUpdateThumbnailProperties(IntPtr thumb, ref PROPS p);
        [DllImport("dwmapi.dll")] static extern int DwmQueryThumbnailSourceSize(IntPtr thumb, out TAM t);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);
        [DllImport("dwmapi.dll")] static extern int DwmFlush();
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr despues, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
        [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint p);
        [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint p);

        [StructLayout(LayoutKind.Sequential)] struct RECTD { public int l, t, r, b; }
        [StructLayout(LayoutKind.Sequential)] struct TAM { public int cx, cy; }
        [StructLayout(LayoutKind.Sequential)]
        struct PROPS
        {
            public int flags;
            public RECTD destino, origen;
            public byte opacidad;
            [MarshalAs(UnmanagedType.Bool)] public bool visible;
            [MarshalAs(UnmanagedType.Bool)] public bool soloCliente;
        }

        const double DURACION = 0.48;
        readonly IntPtr fuente, dock;
        readonly Rectangle desde, hasta;
        readonly Stopwatch reloj = new Stopwatch();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        IntPtr thumb;
        RECTD recorte;
        bool hayRecorte;

        public Succion(IntPtr ventana, Rectangle origen, Rectangle destino, IntPtr dockHandle)
        {
            fuente = ventana; dock = dockHandle; hasta = destino;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.FromArgb(32, 32, 32);
            // Los bordes invisibles de redimensionar (~8 px) no se ven: se recortan
            int b = GetSystemMetrics(32) + GetSystemMetrics(92); // SM_CXSIZEFRAME + SM_CXPADDEDBORDER
            desde = Rectangle.FromLTRB(origen.Left + b, origen.Top, origen.Right - b, origen.Bottom - b);
            Bounds = desde;
            timer.Interval = 1;
            timer.Tick += Paso;
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x80 | 0x08000000 | 0x8 | 0x20; // TOOLWINDOW | NOACTIVATE | TOPMOST | TRANSPARENT (no bloquea clics)
                return cp;
            }
        }

        public void Iniciar()
        {
            IntPtr h = Handle; // crea la ventana sin mostrarla todavía
            int redondo = 2; try { DwmSetWindowAttribute(h, 33, ref redondo, 4); } catch { } // esquinas como Windows 11
            if (DwmRegisterThumbnail(h, fuente, out thumb) != 0) { Close(); return; }
            TAM t;
            if (DwmQueryThumbnailSourceSize(thumb, out t) == 0 && t.cx > 0)
            {
                int b = GetSystemMetrics(32) + GetSystemMetrics(92);
                if (t.cx > 2 * b + 20 && t.cy > b + 20) { recorte.l = b; recorte.t = 0; recorte.r = t.cx - b; recorte.b = t.cy - b; hayRecorte = true; }
            }
            timeBeginPeriod(1);
            reloj.Start();
            Paso(null, null); // coloca la miniatura antes de mostrar: no se ve ningún cuadro vacío
            Show();
            timer.Start();
        }

        static float Suave(float x) { x = Math.Max(0, Math.Min(1, x)); return x < 0.5f ? 4 * x * x * x : 1 - (float)Math.Pow(-2 * x + 2, 3) / 2; }
        static float Entra(float x) { x = Math.Max(0, Math.Min(1, x)); return x * x * x; }

        void Paso(object sender, EventArgs e)
        {
            float t = (float)(reloj.Elapsed.TotalSeconds / DURACION);
            if (t >= 1) { Terminar(); return; }

            // Efecto genio: el borde de abajo y el ancho llegan primero al icono,
            // el borde de arriba llega al final, así la ventana se "estira" y se cuela en el icono
            float pAbajo = Suave(t / 0.70f);
            float pAncho = Suave(t / 0.80f);
            float pArriba = Entra(t);
            float pCentro = Suave(t / 0.85f);

            float cx = Lerp(desde.Left + desde.Width / 2f, hasta.Left + hasta.Width / 2f, pCentro);
            float w = Lerp(desde.Width, hasta.Width, pAncho);
            float abajo = Lerp(desde.Bottom, hasta.Bottom, pAbajo);
            float arriba = Lerp(desde.Top, hasta.Top, pArriba);
            if (abajo - arriba < 4) arriba = abajo - 4;

            int x = (int)Math.Round(cx - w / 2), y = (int)Math.Round(arriba);
            int ww = Math.Max(2, (int)Math.Round(w)), hh = Math.Max(2, (int)Math.Round(abajo - arriba));

            PROPS p = new PROPS();
            p.flags = 0x1 | 0x4 | 0x8 | 0x10 | (hayRecorte ? 0x2 : 0); // DESTINO | OPACIDAD | VISIBLE | SOLOCLIENTE (| ORIGEN)
            p.destino.l = 0; p.destino.t = 0; p.destino.r = ww; p.destino.b = hh;
            p.origen = recorte;
            p.opacidad = 255;
            p.visible = true;
            p.soloCliente = false;
            DwmUpdateThumbnailProperties(thumb, ref p);
            // Justo debajo del dock: parece que la ventana entra en el icono
            SetWindowPos(Handle, dock, x, y, ww, hh, 0x0010 | 0x0200); // NOACTIVATE | NOOWNERZORDER
            try { DwmFlush(); } catch { }
        }

        static float Lerp(float a, float b, float k) { return a + (b - a) * k; }

        void Terminar()
        {
            timer.Stop();
            reloj.Stop();
            try { timeEndPeriod(1); } catch { }
            if (thumb != IntPtr.Zero) { DwmUnregisterThumbnail(thumb); thumb = IntPtr.Zero; }
            Close();
        }

        protected override void OnPaintBackground(PaintEventArgs e) { } // la miniatura cubre todo
    }

    // =====================================================================
    //  Efecto "genio" real: la ventana se deforma como una tela que se cuela
    //  por un embudo hasta el icono del dock (como en macOS).
    //  La ventana se reparte en franjas horizontales; cada franja es una miniatura
    //  en vivo de Windows (DWM) con su propio ancho y posición. Así lo compone la
    //  tarjeta gráfica: empieza al instante (sin capturas) y va a la frecuencia del monitor.
    // =====================================================================
    class Genio : Form
    {
        [DllImport("dwmapi.dll")] static extern int DwmRegisterThumbnail(IntPtr destino, IntPtr origen, out IntPtr thumb);
        [DllImport("dwmapi.dll")] static extern int DwmUnregisterThumbnail(IntPtr thumb);
        [DllImport("dwmapi.dll")] static extern int DwmUpdateThumbnailProperties(IntPtr thumb, ref PROPS p);
        [DllImport("dwmapi.dll")] static extern int DwmQueryThumbnailSourceSize(IntPtr thumb, out TAM t);
        [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr h, ref MARGENES m);
        [DllImport("dwmapi.dll")] static extern int DwmFlush();
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr despues, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
        [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint p);
        [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint p);

        [StructLayout(LayoutKind.Sequential)] struct RECTD { public int l, t, r, b; }
        [StructLayout(LayoutKind.Sequential)] struct TAM { public int cx, cy; }
        [StructLayout(LayoutKind.Sequential)] struct MARGENES { public int izq, der, arr, aba; }
        [StructLayout(LayoutKind.Sequential)]
        struct PROPS
        {
            public int flags;
            public RECTD destino, origen;
            public byte opacidad;
            [MarshalAs(UnmanagedType.Bool)] public bool visible;
            [MarshalAs(UnmanagedType.Bool)] public bool soloCliente;
        }

        const double DURACION = 0.42; // más ágil: se forma y se cuela casi a la vez
        readonly IntPtr fuente, dock;
        readonly RectangleF ven, ico;  // ventana e icono, relativos a la zona
        readonly Rectangle zona;
        readonly Stopwatch reloj = new Stopwatch();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        IntPtr[] franjas = new IntPtr[0];
        RECTD[] ultimo;        // último rectángulo enviado a cada franja (solo se actualiza si cambia)
        bool[] visibleAntes;
        bool primera = true;
        int[] srcY;                    // límites de cada franja en la miniatura de origen
        int srcIzq, srcDer;
        bool terminado;

        public static Genio Crear(IntPtr ventana, Rectangle origen, Rectangle destino, IntPtr dockHandle)
        {
            int b = GetSystemMetrics(32) + GetSystemMetrics(92); // bordes invisibles de redimensionar
            Rectangle r = Rectangle.FromLTRB(origen.Left + b, origen.Top, origen.Right - b, origen.Bottom - b);
            if (r.Width < 40 || r.Height < 40) return null;
            Genio g = new Genio(ventana, r, destino, dockHandle, b);
            if (g.franjas.Length == 0) { g.Dispose(); return null; }
            return g;
        }

        Genio(IntPtr ventana, Rectangle origen, Rectangle destino, IntPtr dockHandle, int borde)
        {
            fuente = ventana; dock = dockHandle;
            zona = Rectangle.Union(origen, destino);
            zona.Inflate(4, 4);
            ven = new RectangleF(origen.X - zona.X, origen.Y - zona.Y, origen.Width, origen.Height);
            ico = new RectangleF(destino.X - zona.X, destino.Y - zona.Y, destino.Width, destino.Height);
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual;
            BackColor = Color.Black;
            Bounds = zona;
            timer.Interval = 1;
            timer.Tick += delegate { Paso(); };

            IntPtr h = Handle;
            // Fondo transparente: el "cristal" de DWM ocupa toda la ventana y se pinta de negro (= transparente)
            MARGENES m; m.izq = m.der = m.arr = m.aba = -1;
            try { DwmExtendFrameIntoClientArea(h, ref m); } catch { return; }

            // Una miniatura por franja
            IntPtr prueba;
            if (DwmRegisterThumbnail(h, fuente, out prueba) != 0) return;
            TAM t;
            if (DwmQueryThumbnailSourceSize(prueba, out t) != 0 || t.cx < 40 || t.cy < 40) { DwmUnregisterThumbnail(prueba); return; }
            int bh = t.cx > 2 * borde + 40 && t.cy > borde + 40 ? borde : 0;
            srcIzq = bh; srcDer = t.cx - bh;
            int srcArr = 0, srcAba = t.cy - bh;
            // Franjas de ~3 px: los costados curvos salen lisos, sin escalones visibles
            int n = Math.Max(60, Math.Min(360, (srcAba - srcArr) / 3));
            franjas = new IntPtr[n];
            ultimo = new RECTD[n];
            visibleAntes = new bool[n];
            srcY = new int[n + 1];
            for (int i = 0; i <= n; i++) srcY[i] = srcArr + (int)Math.Round((srcAba - srcArr) * (double)i / n);
            franjas[0] = prueba;
            for (int i = 1; i < n; i++)
                if (DwmRegisterThumbnail(h, fuente, out franjas[i]) != 0) { Soltar(); franjas = new IntPtr[0]; return; }
        }

        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get { CreateParams cp = base.CreateParams; cp.ExStyle |= 0x80 | 0x08000000 | 0x8 | 0x20; return cp; } // TOOLWINDOW | NOACTIVATE | TOPMOST | TRANSPARENT
        }
        protected override void OnPaintBackground(PaintEventArgs e) { e.Graphics.Clear(Color.Black); }

        public void Iniciar()
        {
            timeBeginPeriod(1);
            reloj.Start();
            Paso();      // coloca las franjas antes de mostrar: ni un cuadro vacío
            Show();
            SetWindowPos(Handle, dock, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); // justo debajo del dock
            timer.Start();
        }

        static float Clamp(float x) { return Math.Max(0, Math.Min(1, x)); }
        static float Suave(float x) { x = Clamp(x); return x * x * (3 - 2 * x); }
        // Curvas suaves (seno): aceleran y frenan sin tirones
        static float EntraSale(float x) { x = Clamp(x); return (float)(0.5 - 0.5 * Math.Cos(Math.PI * x)); }
        static float Entra(float x) { x = Clamp(x); return (float)(1 - Math.Cos(Math.PI * x / 2)); }
        static float Sale(float x) { x = Clamp(x); return (float)Math.Sin(Math.PI * x / 2); } // arranca rápido y frena suave
        static float Lerp(float a, float b, float k) { return a + (b - a) * k; }

        void Paso()
        {
            if (terminado) return;
            float t = (float)(reloj.Elapsed.TotalSeconds / DURACION);
            if (t >= 1) { Terminar(); return; }

            // 1) El embudo se forma: los lados se curvan hacia el icono
            float curva = Sale(t / 0.38f);
            // 2) La ventana se desliza dentro: abajo entra primero, arriba al final
            float pAbajo = EntraSale(t / 0.62f);
            float pArriba = Entra((t - 0.06f) / 0.94f);
            float fin = ico.Bottom - ico.Height * 0.2f;
            float abajo = Lerp(ven.Bottom, fin, pAbajo);
            float arriba = Lerp(ven.Top, fin, pArriba);
            float alto = Math.Max(1, ico.Top - ven.Top);
            float srcTotal = srcY[srcY.Length - 1] - srcY[0];

            int n = franjas.Length;
            for (int i = 0; i < n; i++)
            {
                float f0 = (srcY[i] - srcY[0]) / srcTotal, f1 = (srcY[i + 1] - srcY[0]) / srcTotal;
                float y0 = Lerp(arriba, abajo, f0), y1 = Lerp(arriba, abajo, f1);
                int iy0 = (int)Math.Round(y0), iy1 = (int)Math.Round(y1);
                PROPS p = new PROPS();
                p.flags = 0x1 | 0x2 | 0x4 | 0x8 | 0x10;
                p.origen.l = srcIzq; p.origen.r = srcDer; p.origen.t = srcY[i]; p.origen.b = srcY[i + 1];
                p.opacidad = 255;
                if (iy1 <= iy0)
                {
                    if (primera || visibleAntes[i]) { p.visible = false; DwmUpdateThumbnailProperties(franjas[i], ref p); visibleAntes[i] = false; }
                    continue;
                }
                float ym = (y0 + y1) / 2;
                float k = Suave((ym - ven.Top) / alto);
                float izq = Lerp(ven.Left, Lerp(ven.Left, ico.Left, k), curva);
                float der = Lerp(ven.Right, Lerp(ven.Right, ico.Right, k), curva);
                p.destino.l = (int)Math.Round(izq); p.destino.r = Math.Max(p.destino.l + 1, (int)Math.Round(der));
                p.destino.t = iy0; p.destino.b = iy1;
                p.visible = true;
                RECTD u = ultimo[i];
                if (primera || !visibleAntes[i] || u.l != p.destino.l || u.r != p.destino.r || u.t != p.destino.t || u.b != p.destino.b)
                {
                    DwmUpdateThumbnailProperties(franjas[i], ref p);
                    ultimo[i] = p.destino;
                    visibleAntes[i] = true;
                }
            }
            primera = false;
            try { DwmFlush(); } catch { }
        }

        void Soltar()
        {
            foreach (IntPtr f in franjas) if (f != IntPtr.Zero) DwmUnregisterThumbnail(f);
        }

        void Terminar()
        {
            if (terminado) return;
            terminado = true;
            timer.Stop();
            reloj.Stop();
            try { timeEndPeriod(1); } catch { }
            Soltar();
            franjas = new IntPtr[0];
            Close();
        }
    }

    // =====================================================================
    //  Animación de minimizar igual a la de Windows 11 (la ventana se encoge
    //  manteniendo su forma, viaja frenando hacia el botón y se desvanece),
    //  pero dirigida al icono del dock. Usa la miniatura en vivo de Windows (DWM).
    // =====================================================================
    // =====================================================================
    //  Miniaturas de las ventanas de una app (como al pasar el cursor por
    //  la barra de Windows): vista en vivo de cada ventana para elegir cuál abrir
    // =====================================================================

    // =====================================================================
    //  Vista previa de una ventana (como "Peek" en Windows): al dejar el cursor sobre
    //  una miniatura, esa ventana se ve al frente en su lugar y lo demás se oscurece
    // =====================================================================
    class Asomar
    {
        [DllImport("dwmapi.dll")] static extern int DwmRegisterThumbnail(IntPtr destino, IntPtr origen, out IntPtr thumb);
        [DllImport("dwmapi.dll")] static extern int DwmUnregisterThumbnail(IntPtr thumb);
        [DllImport("dwmapi.dll")] static extern int DwmUpdateThumbnailProperties(IntPtr thumb, ref PROPS p);
        [DllImport("dwmapi.dll")] static extern int DwmQueryThumbnailSourceSize(IntPtr thumb, out TAM t);
        [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr h, ref MARGENES m);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECTD r, int size);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECTD r);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr despues, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] static extern bool GetWindowPlacement(IntPtr h, ref COLOCACION p);
        [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);

        [StructLayout(LayoutKind.Sequential)] struct RECTD { public int l, t, r, b; }
        [StructLayout(LayoutKind.Sequential)] struct PUNTOC { public int x, y; }
        [StructLayout(LayoutKind.Sequential)] struct COLOCACION { public int length, flags, showCmd; public PUNTOC min, max; public RECTD normal; }
        [StructLayout(LayoutKind.Sequential)] struct TAM { public int cx, cy; }
        [StructLayout(LayoutKind.Sequential)] struct MARGENES { public int izq, der, arr, aba; }
        [StructLayout(LayoutKind.Sequential)]
        struct PROPS
        {
            public int flags;
            public RECTD destino, origen;
            public byte opacidad;
            [MarshalAs(UnmanagedType.Bool)] public bool visible;
            [MarshalAs(UnmanagedType.Bool)] public bool soloCliente;
        }

        class Velo : Form // oscurece la pantalla detrás de la ventana mostrada
        {
            public Velo()
            {
                FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual;
                BackColor = Color.Black; Opacity = 0;
                Bounds = new Rectangle(-32000, -32000, 1, 1);
            }
            protected override bool ShowWithoutActivation { get { return true; } }
            protected override CreateParams CreateParams
            { get { CreateParams cp = base.CreateParams; cp.ExStyle |= 0x80000 | 0x80 | 0x08000000 | 0x20 | 0x8; return cp; } }
        }

        class Lienzo : Form // ventana transparente que muestra la imagen en vivo de la ventana
        {
            public Lienzo()
            {
                FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual;
                BackColor = Color.Black;
                Bounds = new Rectangle(-32000, -32000, 1, 1);
                IntPtr h = Handle;
                MARGENES mg; mg.izq = mg.der = mg.arr = mg.aba = -1; // fondo transparente (cristal de DWM)
                try { DwmExtendFrameIntoClientArea(h, ref mg); } catch { }
            }
            protected override bool ShowWithoutActivation { get { return true; } }
            protected override CreateParams CreateParams
            { get { CreateParams cp = base.CreateParams; cp.ExStyle |= 0x80 | 0x08000000 | 0x20 | 0x8; return cp; } }
            protected override void OnPaintBackground(PaintEventArgs e) { e.Graphics.Clear(Color.Black); }
        }

        const double OSCURO = 0.55, ENTRADA = 0.10; // cuánto se oscurece y en cuánto tiempo aparece
        readonly Velo velo = new Velo();
        readonly Lienzo lienzo = new Lienzo();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        readonly Stopwatch reloj = new Stopwatch();
        IntPtr thumb, ventana;
        RECTD recorte;
        Rectangle zona;
        public IntPtr Actual { get { return ventana; } }

        public Asomar()
        {
            timer.Interval = 15;
            timer.Tick += delegate { Paso(); };
        }

        // arriba = ventanas que deben quedar encima (dock y miniaturas)
        public void Mostrar(IntPtr h, IntPtr[] arriba)
        {
            if (h == ventana && thumb != IntPtr.Zero) return;
            bool yaVisible = thumb != IntPtr.Zero;
            Soltar();
            bool minimizada = IsIconic(h);
            RECTD fr = new RECTD();
            if (!minimizada && DwmGetWindowAttribute(h, 9, out fr, 16) != 0 && !GetWindowRect(h, out fr)) { Quitar(); return; }
            IntPtr t;
            if (DwmRegisterThumbnail(lienzo.Handle, h, out t) != 0) { Quitar(); return; }
            RECTD wr; TAM tam;
            recorte = new RECTD();
            if (minimizada)
            {
                // Minimizada (p. ej. WhatsApp): se muestra donde volvería a aparecer al restaurarla
                COLOCACION pl = new COLOCACION(); pl.length = Marshal.SizeOf(typeof(COLOCACION));
                if (DwmQueryThumbnailSourceSize(t, out tam) != 0 || tam.cx < 120 || tam.cy < 80 || !GetWindowPlacement(h, ref pl))
                { DwmUnregisterThumbnail(t); Quitar(); return; }
                Rectangle pm = Screen.PrimaryScreen.Bounds, pw = Screen.PrimaryScreen.WorkingArea;
                Rectangle normal = Rectangle.FromLTRB(pl.normal.l, pl.normal.t, pl.normal.r, pl.normal.b);
                normal.Offset(pw.Left - pm.Left, pw.Top - pm.Top); // coordenadas de "espacio de trabajo" a pantalla
                int b = GetSystemMetrics(32) + GetSystemMetrics(92);
                Rectangle dest;
                if ((pl.flags & 2) != 0) dest = Screen.FromRectangle(normal).WorkingArea;          // volvería maximizada
                else dest = Rectangle.FromLTRB(normal.Left + b, normal.Top, normal.Right - b, normal.Bottom - b);
                recorte.l = b; recorte.t = (pl.flags & 2) != 0 ? b : 0; recorte.r = tam.cx - b; recorte.b = tam.cy - b;
                if (recorte.r - recorte.l < 40 || recorte.b - recorte.t < 40) { recorte.l = 0; recorte.t = 0; recorte.r = tam.cx; recorte.b = tam.cy; }
                // mismo aspecto que la imagen: se ajusta el alto al ancho
                float asp = (float)(recorte.b - recorte.t) / Math.Max(1, recorte.r - recorte.l);
                if (dest.Width > 0) dest.Height = Math.Max(40, (int)Math.Round(dest.Width * asp));
                fr.l = dest.Left; fr.t = dest.Top; fr.r = dest.Right; fr.b = dest.Bottom;
            }
            else if (GetWindowRect(h, out wr) && DwmQueryThumbnailSourceSize(t, out tam) == 0 && wr.r - wr.l == tam.cx && wr.b - wr.t == tam.cy)
            {
                recorte.l = fr.l - wr.l; recorte.t = fr.t - wr.t;
                recorte.r = tam.cx - (wr.r - fr.r); recorte.b = tam.cy - (wr.b - fr.b);
            }
            else if (DwmQueryThumbnailSourceSize(t, out tam) == 0) { recorte.r = tam.cx; recorte.b = tam.cy; fr.r = fr.l + tam.cx; fr.b = fr.t + tam.cy; }
            thumb = t; ventana = h;
            zona = Rectangle.FromLTRB(fr.l, fr.t, fr.r, fr.b);
            // Píxel por píxel: el destino mide exactamente lo mismo que la parte de la imagen que se usa.
            // Si no coinciden (p. ej. Windows informa otro tamaño para esa ventana), la imagen se estiraría y se vería borrosa
            {
                int rw = recorte.r - recorte.l, rh = recorte.b - recorte.t;
                if (rw > 40 && rh > 40) zona = new Rectangle(fr.l, fr.t, rw, rh);
            }

            Rectangle mon = Screen.FromRectangle(zona).Bounds;
            // 1 px menos que el monitor: así Windows no cree que hay una app a pantalla completa
            Rectangle vb = Rectangle.FromLTRB(mon.Left, mon.Top + 1, mon.Right, mon.Bottom);
            Rectangle lz = zona;
            if (lz.Left <= mon.Left && lz.Top <= mon.Top && lz.Right >= mon.Right && lz.Bottom >= mon.Bottom)
                lz = Rectangle.FromLTRB(lz.Left, lz.Top + 1, lz.Right, lz.Bottom);
            lienzo.Bounds = lz;
            Aplicar(yaVisible ? 1f : 0f, lz);
            // Primero se muestran y DESPUÉS se ordenan: al mostrarse, una ventana sube al frente, y si el velo
            // oscuro quedaba encima de la ventana mostrada, esta se veía apagada y borrosa
            if (!velo.Visible) velo.Show();
            if (!lienzo.Visible) lienzo.Show();
            const uint F = 0x0010 | 0x0040; // sin activar, mostrar
            SetWindowPos(velo.Handle, new IntPtr(-1), vb.X, vb.Y, vb.Width, vb.Height, F);
            SetWindowPos(lienzo.Handle, new IntPtr(-1), lz.X, lz.Y, lz.Width, lz.Height, F);
            foreach (IntPtr a in arriba) if (a != IntPtr.Zero) SetWindowPos(a, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
            if (yaVisible) { velo.Opacity = OSCURO; timer.Stop(); }
            else { reloj.Reset(); reloj.Start(); timer.Start(); }
        }

        void Aplicar(float k, Rectangle lz)
        {
            if (thumb == IntPtr.Zero) return;
            PROPS p = new PROPS();
            p.flags = 0x1 | 0x2 | 0x4 | 0x8 | 0x10;
            int dy = lz.Top - zona.Top; // si se recortó 1 px arriba
            p.destino.l = 0; p.destino.t = -dy; p.destino.r = zona.Width; p.destino.b = zona.Height - dy;
            p.origen = recorte;
            p.opacidad = (byte)Math.Round(255 * Math.Max(0, Math.Min(1, k)));
            p.visible = true; p.soloCliente = false;
            DwmUpdateThumbnailProperties(thumb, ref p);
        }

        void Paso()
        {
            float k = (float)Math.Min(1, reloj.Elapsed.TotalSeconds / ENTRADA);
            k = 1 - (1 - k) * (1 - k);
            try { velo.Opacity = OSCURO * k; } catch { }
            Aplicar(k, lienzo.Bounds);
            if (k >= 1) timer.Stop();
        }

        void Soltar()
        {
            if (thumb != IntPtr.Zero) { DwmUnregisterThumbnail(thumb); thumb = IntPtr.Zero; }
            ventana = IntPtr.Zero;
        }

        public void Quitar()
        {
            timer.Stop();
            Soltar();
            if (lienzo.Visible) lienzo.Hide();
            if (velo.Visible) { velo.Opacity = 0; velo.Hide(); }
        }

        public void Cerrar() { Quitar(); try { velo.Close(); lienzo.Close(); } catch { } }
    }

    class Vistas : Form
    {
        [DllImport("dwmapi.dll")] static extern int DwmRegisterThumbnail(IntPtr destino, IntPtr origen, out IntPtr thumb);
        [DllImport("dwmapi.dll")] static extern int DwmUnregisterThumbnail(IntPtr thumb);
        [DllImport("dwmapi.dll")] static extern int DwmUpdateThumbnailProperties(IntPtr thumb, ref PROPS p);
        [DllImport("dwmapi.dll")] static extern int DwmQueryThumbnailSourceSize(IntPtr thumb, out TAM t);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECTD r, int size);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECTD r);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder sb, int max);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr despues, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);

        [StructLayout(LayoutKind.Sequential)] struct RECTD { public int l, t, r, b; }
        [StructLayout(LayoutKind.Sequential)] struct TAM { public int cx, cy; }
        [StructLayout(LayoutKind.Sequential)]
        struct PROPS
        {
            public int flags;
            public RECTD destino, origen;
            public byte opacidad;
            [MarshalAs(UnmanagedType.Bool)] public bool visible;
            [MarshalAs(UnmanagedType.Bool)] public bool soloCliente;
        }

        class Tarjeta
        {
            public IntPtr Ventana, Thumb;
            public string Titulo = "";
            public Rectangle Caja, Mini, Cerrar;
            public bool SinVista; // minimizada sin imagen: se dibuja el icono de la app
            // Grupo de pantalla dividida (como "Grupo | …" en la barra de Windows 11)
            public List<IntPtr> Grupo;                         // ventanas del grupo (null = tarjeta normal)
            public readonly List<IntPtr> ThumbsG = new List<IntPtr>();
            public readonly List<RECTD> RecsG = new List<RECTD>();
            public readonly List<RectangleF> RelG = new List<RectangleF>(); // posición de cada ventana (0..1) en la pantalla
            public readonly List<Bitmap> IconosG = new List<Bitmap>();
            public bool EsGrupo { get { return Grupo != null; } }
        }

        // ---------- Detección de pantalla dividida ----------
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        public Func<List<IntPtr>> TodasLasVentanas;          // todas las ventanas que conoce el dock
        public Func<IntPtr, Bitmap> IconoDeVentana;          // icono de la app dueña de una ventana
        public Action<List<IntPtr>, IntPtr> ElegirGrupo;     // traer al frente todo el grupo

        static bool Marco(IntPtr h, out Rectangle r)
        {
            RECTD fr; r = Rectangle.Empty;
            if (DwmGetWindowAttribute(h, 9, out fr, 16) != 0 && !GetWindowRect(h, out fr)) return false;
            r = Rectangle.FromLTRB(fr.l, fr.t, fr.r, fr.b);
            return r.Width > 0 && r.Height > 0;
        }

        static long Area(Rectangle r) { return r.Width <= 0 || r.Height <= 0 ? 0 : (long)r.Width * r.Height; }

        // ¿La ventana está "encajada" como en la pantalla dividida? (dentro del área de trabajo,
        // pegada al menos a dos bordes y sin ocuparla toda)
        static bool Encajada(Rectangle r, Rectangle wa, int tol)
        {
            if (!Rectangle.Inflate(wa, tol, tol).Contains(r)) return false;
            int bordes = (Math.Abs(r.Left - wa.Left) <= tol ? 1 : 0) + (Math.Abs(r.Right - wa.Right) <= tol ? 1 : 0)
                       + (Math.Abs(r.Top - wa.Top) <= tol ? 1 : 0) + (Math.Abs(r.Bottom - wa.Bottom) <= tol ? 1 : 0);
            double frac = (double)Area(Rectangle.Intersect(r, wa)) / Math.Max(1, Area(wa));
            return bordes >= 2 && frac >= 0.12 && frac <= 0.88;
        }

        // Windows no dice qué ventanas forman un grupo de pantalla dividida: se deduce por su posición.
        // Si esta ventana y otras, encajadas una al lado de otra y sin taparse, cubren casi toda la pantalla, son un grupo.
        List<IntPtr> GrupoDe(IntPtr h)
        {
            if (TodasLasVentanas == null || !IsWindow(h) || IsIconic(h) || IsZoomed(h)) return null;
            Rectangle r;
            if (!Marco(h, out r)) return null;
            Rectangle wa = Screen.FromHandle(h).WorkingArea;
            int tol = (int)Math.Round(14 * s);
            if (!Encajada(r, wa, tol)) return null;
            List<IntPtr> g = new List<IntPtr>(); g.Add(h);
            List<Rectangle> rs = new List<Rectangle>(); rs.Add(r);
            long cubierto = Area(Rectangle.Intersect(r, wa));
            foreach (IntPtr w in TodasLasVentanas())
            {
                if (w == h || g.Contains(w) || !IsWindow(w) || !IsWindowVisible(w) || IsIconic(w) || IsZoomed(w)) continue;
                Rectangle rw;
                if (!Marco(w, out rw) || Screen.FromHandle(w).WorkingArea != wa || !Encajada(rw, wa, tol)) continue;
                bool tapa = false;
                foreach (Rectangle o in rs)
                    if (Area(Rectangle.Intersect(o, rw)) > 0.04 * Math.Min(Area(o), Area(rw))) { tapa = true; break; }
                if (tapa) continue;
                g.Add(w); rs.Add(rw); cubierto += Area(Rectangle.Intersect(rw, wa));
            }
            if (g.Count < 2 || cubierto < 0.88 * Area(wa)) return null;
            // de izquierda a derecha y de arriba abajo, como se ven en pantalla
            List<int> orden = new List<int>(); for (int i = 0; i < g.Count; i++) orden.Add(i);
            orden.Sort((x1, x2) => rs[x1].Left != rs[x2].Left ? rs[x1].Left.CompareTo(rs[x2].Left) : rs[x1].Top.CompareTo(rs[x2].Top));
            List<IntPtr> res = new List<IntPtr>();
            foreach (int i in orden) res.Add(g[i]);
            return res;
        }

        // Fondo de pantalla actual (para la miniatura del grupo, como en Windows)
        static Bitmap fondoEscritorio; static DateTime fondoFecha;
        static Bitmap FondoEscritorio()
        {
            try
            {
                string f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Themes\TranscodedWallpaper");
                if (!File.Exists(f)) return null;
                DateTime m = File.GetLastWriteTime(f);
                if (fondoEscritorio == null || m != fondoFecha)
                {
                    using (MemoryStream ms = new MemoryStream(File.ReadAllBytes(f)))
                    using (Image im = Image.FromStream(ms))
                    {
                        Bitmap b = new Bitmap(480, (int)Math.Max(1, 480.0 * im.Height / im.Width));
                        using (Graphics gb = Graphics.FromImage(b)) { gb.InterpolationMode = InterpolationMode.HighQualityBicubic; gb.DrawImage(im, 0, 0, b.Width, b.Height); }
                        if (fondoEscritorio != null) fondoEscritorio.Dispose();
                        fondoEscritorio = b; fondoFecha = m;
                    }
                }
                return fondoEscritorio;
            }
            catch { return null; }
        }

        readonly List<Tarjeta> tarjetas = new List<Tarjeta>();
        Bitmap icono;
        float s = 1;
        int sobre = -1;
        bool sobreCerrar;
        Font fTitulo, fGlifo;
        public AppDock App { get; private set; }
        public Action<IntPtr> Elegir, CerrarVentana;
        public IntPtr DockHandle;
        readonly ContextMenuStrip menuV = new ContextMenuStrip();
        public bool MenuAbierto { get { return menuV.Visible; } }
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);

        // Menú de la ventana (como al hacer clic derecho en una miniatura de la barra de Windows)
        void MenuVentana(IntPtr h, Point donde)
        {
            menuV.Items.Clear();
            bool min = IsIconic(h), max = IsZoomed(h);
            ToolStripMenuItem r = new ToolStripMenuItem("Restaurar");
            r.Enabled = min || max;
            r.Click += delegate { ShowWindow(h, 9); if (Elegir != null) Elegir(h); };
            ToolStripMenuItem mi = new ToolStripMenuItem("Minimizar");
            mi.Enabled = !min;
            mi.Click += delegate { ShowWindow(h, 6); };
            ToolStripMenuItem mx = new ToolStripMenuItem("Maximizar");
            mx.Enabled = !max;
            mx.Click += delegate { ShowWindow(h, 3); if (Elegir != null) Elegir(h); };
            ToolStripMenuItem ce = new ToolStripMenuItem("Cerrar ventana");
            ce.Click += delegate { if (CerrarVentana != null) CerrarVentana(h); };
            menuV.Items.Add(r); menuV.Items.Add(mi); menuV.Items.Add(mx);
            menuV.Items.Add(new ToolStripSeparator());
            menuV.Items.Add(ce);
            MenuW11.Aplicar(menuV);
            menuV.Show(donde);
        }
        readonly Asomar asomar = new Asomar();
        readonly System.Windows.Forms.Timer esperaAsomar = new System.Windows.Forms.Timer();
        const int ESPERA_ASOMAR = 250; // ms sobre la miniatura antes de mostrar la ventana

        void ActualizarAsomar()
        {
            if (sobre < 0 || sobre >= tarjetas.Count || tarjetas[sobre].SinVista || tarjetas[sobre].EsGrupo) { esperaAsomar.Stop(); QuitarAsomar(); return; }
            if (asomar.Actual != IntPtr.Zero || peekNativo != IntPtr.Zero) { MostrarAsomar(); return; } // ya había una: cambia al instante
            esperaAsomar.Stop(); esperaAsomar.Start();
        }

        // ---- Vista previa de Windows (Aero Peek) ----
        [DllImport("dwmapi.dll", EntryPoint = "#113")] static extern int DwmpActivateLivePreview(uint activar, IntPtr ventana, IntPtr encima, uint tipo, IntPtr reservado);
        IntPtr peekNativo = IntPtr.Zero;
        static int peekDisponible = -1; // -1 sin probar, 0 no, 1 sí

        bool PeekNativo(IntPtr h)
        {
            if (peekDisponible == 0) return false;
            try
            {
                if (peekDisponible == -1)
                {
                    // Si "Peek" está apagado en Windows (Opciones de rendimiento), se usa la del dock
                    object v = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\DWM", "EnableAeroPeek", 1);
                    if (v is int && (int)v == 0) { peekDisponible = 0; return false; }
                }
                int r = DwmpActivateLivePreview(1, h, Handle, 3, IntPtr.Zero); // 3 = vista previa de una ventana
                if (r != 0) { peekDisponible = 0; return false; }
                peekDisponible = 1; peekNativo = h;
                return true;
            }
            catch { peekDisponible = 0; return false; }
        }

        void QuitarAsomar()
        {
            if (peekNativo != IntPtr.Zero)
            {
                try { DwmpActivateLivePreview(0, peekNativo, Handle, 3, IntPtr.Zero); } catch { }
                peekNativo = IntPtr.Zero;
            }
            asomar.Quitar();
        }

        void MostrarAsomar()
        {
            esperaAsomar.Stop();
            if (sobre < 0 || sobre >= tarjetas.Count) return;
            IntPtr h = tarjetas[sobre].Ventana;
            // Primero la vista previa de Windows (la misma "Peek" de su barra: nítida y con las demás ventanas
            // transparentes); si no está disponible, la propia del dock
            if (PeekNativo(h)) { asomar.Quitar(); return; }
            asomar.Mostrar(h, new IntPtr[] { DockHandle, Handle });
        }

        static readonly Color Fondo = Color.FromArgb(40, 40, 40);
        static readonly Color Hover = Color.FromArgb(62, 62, 62);
        static readonly Color Borde = Color.FromArgb(70, 70, 70);

        public Vistas()
        {
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual;
            BackColor = Fondo;
            DoubleBuffered = true;
            Bounds = new Rectangle(-32000, -32000, 10, 10);
            esperaAsomar.Interval = ESPERA_ASOMAR;
            esperaAsomar.Tick += delegate { MostrarAsomar(); };
            IntPtr h = Handle;
            int v = 2; // esquinas redondeadas de Windows 11
            try { DwmSetWindowAttribute(h, 33, ref v, 4); } catch { }
            int c = 0x00464646; // borde gris oscuro (COLORREF)
            try { DwmSetWindowAttribute(h, 34, ref c, 4); } catch { }
        }

        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get { CreateParams cp = base.CreateParams; cp.ExStyle |= 0x80 | 0x08000000 | 0x8; return cp; } // TOOLWINDOW | NOACTIVATE | TOPMOST
        }

        static Font Fuente(string[] nombres, float px, FontStyle st)
        {
            foreach (string n in nombres)
                try { using (FontFamily f = new FontFamily(n)) return new Font(f, px, st, GraphicsUnit.Pixel); } catch { }
            return new Font(FontFamily.GenericSansSerif, px, st, GraphicsUnit.Pixel);
        }

        // Firma de la lista de ventanas: si cambia, hay que rearmar el panel
        // Ventanas que se acaban de cerrar con la X: desaparecen del panel al instante,
        // sin esperar a que Windows termine de cerrarlas (si no se cierran, vuelven a salir)
        static readonly Dictionary<IntPtr, DateTime> cerrando = new Dictionary<IntPtr, DateTime>();
        public static void Cerrando(IntPtr h) { cerrando[h] = DateTime.Now; }
        static bool Oculta(IntPtr h)
        {
            DateTime t;
            if (!cerrando.TryGetValue(h, out t)) return false;
            if ((DateTime.Now - t).TotalSeconds < 3 && IsWindow(h)) return true;
            if (!IsWindow(h) || (DateTime.Now - t).TotalSeconds >= 3) cerrando.Remove(h);
            return !IsWindow(h);
        }
        public static int Abiertas(AppDock a)
        {
            int n = 0;
            foreach (IntPtr h in a.Ventanas) if (!Oculta(h)) n++;
            return n;
        }
        public static string Firma(AppDock a)
        {
            StringBuilder f = new StringBuilder();
            foreach (IntPtr h in a.Ventanas) if (!Oculta(h)) f.Append(h.ToInt64()).Append(',');
            return f.ToString();
        }
        public string FirmaActual = "";

        // centroX = centro del icono; baseY = borde inferior del panel (en pantalla)
        public void Mostrar(AppDock a, int centroX, int baseY, Rectangle monitor)
        {
            esperaAsomar.Stop(); QuitarAsomar();
            Soltar();
            App = a;
            FirmaActual = Firma(a);
            icono = a.Icono;
            s = E.Dpi;
            if (fTitulo == null)
            {
                fTitulo = Fuente(new string[] { "Segoe UI" }, 12 * s, FontStyle.Regular);
                fGlifo = Fuente(new string[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" }, 10 * s, FontStyle.Regular);
            }
            List<IntPtr> lista = new List<IntPtr>();
            foreach (IntPtr h in a.Ventanas) if (IsWindow(h) && !Oculta(h)) lista.Add(h);
            if (lista.Count == 0) { Ocultar(); return; }
            // Si una ventana está en pantalla dividida, antes de ella va la tarjeta del grupo (como en Windows 11)
            List<IntPtr> entradas = new List<IntPtr>();
            List<List<IntPtr>> grupos = new List<List<IntPtr>>();
            List<string> vistos = new List<string>();
            foreach (IntPtr h in lista)
            {
                List<IntPtr> gr = null;
                try { gr = GrupoDe(h); } catch { gr = null; }
                if (gr != null)
                {
                    List<long> ids = new List<long>(); foreach (IntPtr w in gr) ids.Add(w.ToInt64()); ids.Sort();
                    string clave = string.Join(",", ids.ConvertAll(idv => idv.ToString()).ToArray());
                    if (!vistos.Contains(clave)) { vistos.Add(clave); entradas.Add(h); grupos.Add(gr); }
                }
                entradas.Add(h); grupos.Add(null);
            }

            // Medidas como las de Windows 11: márgenes finos y cada tarjeta del ancho exacto de su miniatura
            int pad = 0, sep = (int)Math.Round(2 * s), lado = (int)Math.Round(7 * s), abajo = (int)Math.Round(8 * s);
            int cab = (int)Math.Round(30 * s), minCard = (int)Math.Round(150 * s);
            float maxW = 214 * s, maxH = 122 * s;
            // Si no entran todas en el monitor, se achican
            float disponible = monitor.Width - 24 * s;
            float porTarjeta = (disponible - sep * (entradas.Count - 1)) / entradas.Count - 2 * lado;
            if (porTarjeta < maxW) { float k = Math.Max(0.45f, porTarjeta / maxW); maxW *= k; maxH *= k; minCard = (int)Math.Min(minCard, porTarjeta + 2 * lado); }

            // 1) Miniatura de cada ventana y su tamaño final
            List<Size> tam2 = new List<Size>();
            List<RECTD> recs = new List<RECTD>();
            int altoMini = 0;
            for (int ei = 0; ei < entradas.Count; ei++)
            {
                IntPtr h = entradas[ei];
                if (grupos[ei] != null)
                {
                    // Tarjeta del grupo: la pantalla en miniatura con cada ventana en su lugar
                    Tarjeta tg = new Tarjeta();
                    tg.Ventana = h; tg.Grupo = grupos[ei];
                    Rectangle wa = Screen.FromHandle(h).WorkingArea;
                    List<string> titulos = new List<string>();
                    foreach (IntPtr w in tg.Grupo)
                    {
                        StringBuilder sbg = new StringBuilder(256);
                        GetWindowText(w, sbg, 256);
                        titulos.Add(sbg.Length > 0 ? sbg.ToString() : "Ventana");
                        Bitmap ic = null;
                        try { if (IconoDeVentana != null) ic = IconoDeVentana(w); } catch { }
                        tg.IconosG.Add(ic);
                        Rectangle rw; Marco(w, out rw);
                        tg.RelG.Add(new RectangleF((rw.Left - wa.Left) / (float)wa.Width, (rw.Top - wa.Top) / (float)wa.Height,
                                                   rw.Width / (float)wa.Width, rw.Height / (float)wa.Height));
                        IntPtr thg; RECTD rg = new RECTD();
                        if (DwmRegisterThumbnail(Handle, w, out thg) == 0)
                        {
                            RECTD wr, fr; TAM tm;
                            if (GetWindowRect(w, out wr) && DwmGetWindowAttribute(w, 9, out fr, 16) == 0 && DwmQueryThumbnailSourceSize(thg, out tm) == 0)
                            { rg.l = fr.l - wr.l; rg.t = fr.t - wr.t; rg.r = tm.cx - (wr.r - fr.r); rg.b = tm.cy - (wr.b - fr.b); }
                        }
                        else thg = IntPtr.Zero;
                        tg.ThumbsG.Add(thg); tg.RecsG.Add(rg);
                    }
                    tg.Titulo = "Grupo | " + string.Join(" - ", titulos.ToArray());
                    float kg = Math.Min(maxW / wa.Width, maxH / wa.Height);
                    Size szg = new Size(Math.Max(1, (int)Math.Round(wa.Width * kg)), Math.Max(1, (int)Math.Round(wa.Height * kg)));
                    altoMini = Math.Max(altoMini, szg.Height);
                    tam2.Add(szg); recs.Add(new RECTD());
                    tarjetas.Add(tg);
                    continue;
                }
                Tarjeta t = new Tarjeta();
                t.Ventana = h;
                StringBuilder sb = new StringBuilder(256);
                GetWindowText(h, sb, 256);
                t.Titulo = sb.Length > 0 ? sb.ToString() : a.Nombre;
                Size sz = new Size((int)Math.Round(maxW), (int)Math.Round(maxH * 0.8f));
                RECTD rec = new RECTD();
                IntPtr th;
                if (DwmRegisterThumbnail(Handle, h, out th) == 0)
                {
                    TAM tam;
                    if (DwmQueryThumbnailSourceSize(th, out tam) == 0 && tam.cx > 120 && tam.cy > 80)
                    {
                        // Recorta los bordes invisibles de la ventana (los 7-8 px que Windows deja alrededor)
                        RECTD wr, fr;
                        if (!IsIconic(h) && GetWindowRect(h, out wr) && DwmGetWindowAttribute(h, 9, out fr, 16) == 0 &&
                            wr.r - wr.l == tam.cx && wr.b - wr.t == tam.cy)
                        {
                            rec.l = fr.l - wr.l; rec.t = fr.t - wr.t;
                            rec.r = tam.cx - (wr.r - fr.r); rec.b = tam.cy - (wr.b - fr.b);
                        }
                        else
                        {
                            int b = GetSystemMetrics(32) + GetSystemMetrics(92);
                            rec.l = b; rec.t = 0; rec.r = tam.cx - b; rec.b = tam.cy - b;
                        }
                        if (rec.r - rec.l < 40 || rec.b - rec.t < 40) { rec.l = 0; rec.t = 0; rec.r = tam.cx; rec.b = tam.cy; }
                        float sw = rec.r - rec.l, sh = rec.b - rec.t;
                        float k = Math.Min(maxW / sw, maxH / sh);
                        sz = new Size(Math.Max(1, (int)Math.Round(sw * k)), Math.Max(1, (int)Math.Round(sh * k)));
                        t.Thumb = th;
                    }
                    else { DwmUnregisterThumbnail(th); t.SinVista = true; }
                }
                else t.SinVista = true;
                altoMini = Math.Max(altoMini, sz.Height);
                tam2.Add(sz); recs.Add(rec);
                tarjetas.Add(t);
            }
            int chh = cab + altoMini + abajo;

            // 2) Colocación
            int x = pad;
            for (int i = 0; i < tarjetas.Count; i++)
            {
                Tarjeta t = tarjetas[i];
                Size sz = tam2[i];
                int cw = Math.Max(minCard, sz.Width + 2 * lado);
                t.Caja = new Rectangle(x, pad, cw, chh);
                int cb = (int)Math.Round(24 * s);
                t.Cerrar = new Rectangle(t.Caja.Right - (int)Math.Round(5 * s) - cb, t.Caja.Y + (cab - cb) / 2, cb, cb);
                t.Mini = new Rectangle(x + (cw - sz.Width) / 2, pad + cab + (altoMini - sz.Height) / 2, sz.Width, sz.Height);
                if (t.Thumb != IntPtr.Zero)
                {
                    PROPS p = new PROPS();
                    p.flags = 0x1 | 0x2 | 0x4 | 0x8 | 0x10;
                    p.destino.l = t.Mini.Left; p.destino.t = t.Mini.Top; p.destino.r = t.Mini.Right; p.destino.b = t.Mini.Bottom;
                    p.origen = recs[i];
                    p.opacidad = 255; p.visible = true; p.soloCliente = false;
                    DwmUpdateThumbnailProperties(t.Thumb, ref p);
                }
                for (int j = 0; t.EsGrupo && j < t.ThumbsG.Count; j++)
                {
                    if (t.ThumbsG[j] == IntPtr.Zero) continue;
                    RectangleF rel = t.RelG[j];
                    PROPS p = new PROPS();
                    p.flags = 0x1 | 0x4 | 0x8 | 0x10 | ((t.RecsG[j].r > t.RecsG[j].l) ? 0x2 : 0);
                    p.destino.l = t.Mini.Left + (int)Math.Round(rel.X * t.Mini.Width);
                    p.destino.t = t.Mini.Top + (int)Math.Round(rel.Y * t.Mini.Height);
                    p.destino.r = t.Mini.Left + (int)Math.Round((rel.X + rel.Width) * t.Mini.Width);
                    p.destino.b = t.Mini.Top + (int)Math.Round((rel.Y + rel.Height) * t.Mini.Height);
                    p.origen = t.RecsG[j];
                    p.opacidad = 255; p.visible = true; p.soloCliente = false;
                    DwmUpdateThumbnailProperties(t.ThumbsG[j], ref p);
                }
                x += cw + sep;
            }

            int ancho = x - sep + pad, alto = chh + 2 * pad;
            int px = centroX - ancho / 2;
            px = Math.Max(monitor.Left + 8, Math.Min(monitor.Right - ancho - 8, px));
            int py = Math.Max(monitor.Top + 8, baseY - alto);
            sobre = -1; sobreCerrar = false;
            Bounds = new Rectangle(px, py, ancho, alto);
            if (!Visible) Show();
            SetWindowPos(Handle, new IntPtr(-1), px, py, ancho, alto, 0x0010 | 0x0040); // encima de todo, sin activar
            Invalidate();
        }

        void Soltar()
        {
            foreach (Tarjeta t in tarjetas)
            {
                if (t.Thumb != IntPtr.Zero) DwmUnregisterThumbnail(t.Thumb);
                foreach (IntPtr tg in t.ThumbsG) if (tg != IntPtr.Zero) DwmUnregisterThumbnail(tg);
            }
            tarjetas.Clear();
        }

        public void Ocultar()
        {
            esperaAsomar.Stop(); QuitarAsomar();
            Soltar();
            App = null;
            FirmaActual = "";
            if (Visible) Hide();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.Clear(Fondo);
            int interior = (int)Math.Round(10 * s), cab = (int)Math.Round(30 * s), isz = (int)Math.Round(16 * s);
            try { Dibujar(g); } catch { } // un icono recién reemplazado no debe tumbar el panel
        }

        static GraphicsPath Esquinas(RectangleF r, float si, float sd, float id, float ii)
        {
            GraphicsPath p = new GraphicsPath();
            p.AddArc(r.X, r.Y, 2 * si, 2 * si, 180, 90);
            p.AddArc(r.Right - 2 * sd, r.Y, 2 * sd, 2 * sd, 270, 90);
            p.AddArc(r.Right - 2 * id, r.Bottom - 2 * id, 2 * id, 2 * id, 0, 90);
            p.AddArc(r.X, r.Bottom - 2 * ii, 2 * ii, 2 * ii, 90, 90);
            p.CloseFigure();
            return p;
        }

        void Dibujar(Graphics g)
        {
            int interior = (int)Math.Round(10 * s), cab = (int)Math.Round(30 * s), isz = (int)Math.Round(16 * s);
            for (int i = 0; i < tarjetas.Count; i++)
            {
                Tarjeta t = tarjetas[i];
                if (i == sobre)
                {
                    // Como en Windows: las esquinas pegadas al borde del panel siguen su curva (8 px);
                    // las que dan hacia otra miniatura casi no se curvan (4 px)
                    float ext = 8 * s, inte = 4 * s;
                    bool izq = t.Caja.Left <= 0, der = t.Caja.Right >= ClientSize.Width;
                    using (GraphicsPath gp = Esquinas(t.Caja, izq ? ext : inte, der ? ext : inte, der ? ext : inte, izq ? ext : inte))
                    using (SolidBrush hb = new SolidBrush(Hover)) g.FillPath(hb, gp);
                }
                int ix = t.Caja.X + interior;
                int tx;
                if (t.EsGrupo)
                {
                    // Iconos de las apps del grupo, uno tras otro
                    int xi = ix;
                    foreach (Bitmap bi in t.IconosG)
                    {
                        if (bi != null) g.DrawImage(bi, new Rectangle(xi, t.Caja.Y + (cab - isz) / 2, isz, isz));
                        xi += isz + (int)Math.Round(3 * s);
                    }
                    tx = xi + (int)Math.Round(5 * s);
                    // Fondo de pantalla detrás de las ventanas (las ventanas las dibuja Windows encima)
                    Bitmap fe = FondoEscritorio();
                    using (GraphicsPath gp = D.Redondo(t.Mini, 4 * s))
                    {
                        if (fe != null) using (TextureBrush tb = new TextureBrush(fe, WrapMode.Clamp))
                        {
                            tb.ScaleTransform((float)t.Mini.Width / fe.Width, (float)t.Mini.Height / fe.Height, MatrixOrder.Append);
                            tb.TranslateTransform(t.Mini.X, t.Mini.Y, MatrixOrder.Append);
                            g.FillPath(tb, gp);
                        }
                        else using (SolidBrush sb2 = new SolidBrush(Color.FromArgb(30, 30, 30))) g.FillPath(sb2, gp);
                    }
                }
                else
                {
                    if (icono != null) g.DrawImage(icono, new Rectangle(ix, t.Caja.Y + (cab - isz) / 2, isz, isz));
                    tx = ix + isz + (int)Math.Round(8 * s);
                }
                int tr = (i == sobre && !t.EsGrupo ? t.Cerrar.Left : t.Caja.Right - interior) - (int)Math.Round(4 * s);
                RectangleF zt = new RectangleF(tx, t.Caja.Y, Math.Max(1, tr - tx), cab);
                using (StringFormat sf = new StringFormat(StringFormatFlags.NoWrap))
                using (SolidBrush b = new SolidBrush(Color.White))
                {
                    sf.Trimming = StringTrimming.EllipsisCharacter;
                    sf.LineAlignment = StringAlignment.Center;
                    g.DrawString(t.Titulo, fTitulo, b, zt, sf);
                }
                if (i == sobre && !t.EsGrupo)
                {
                    if (sobreCerrar) D.Llenar(g, Color.FromArgb(196, 43, 28), t.Cerrar, 4 * s);
                    using (StringFormat sf = new StringFormat())
                    using (SolidBrush b = new SolidBrush(Color.White))
                    {
                        sf.Alignment = StringAlignment.Center; sf.LineAlignment = StringAlignment.Center;
                        g.DrawString("", fGlifo, b, t.Cerrar, sf);
                    }
                }
                if (t.SinVista)
                {
                    // Sin imagen de la ventana (p. ej. minimizada): icono grande centrado
                    Rectangle z = t.Mini;
                    D.Llenar(g, Color.FromArgb(30, 30, 30), z, 4 * s);
                    int g2 = (int)Math.Round(Math.Min(z.Width, z.Height) * 0.45f);
                    if (icono != null) g.DrawImage(icono, new Rectangle(z.X + (z.Width - g2) / 2, z.Y + (z.Height - g2) / 2, g2, g2));
                }
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int n = -1; bool c = false;
            for (int i = 0; i < tarjetas.Count; i++)
                if (tarjetas[i].Caja.Contains(e.Location)) { n = i; c = !tarjetas[i].EsGrupo && tarjetas[i].Cerrar.Contains(e.Location); break; }
            if (n != sobre || c != sobreCerrar) { bool otra = n != sobre; sobre = n; sobreCerrar = c; Invalidate(); if (otra) ActualizarAsomar(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (sobre != -1) { sobre = -1; sobreCerrar = false; Invalidate(); }
            esperaAsomar.Stop(); QuitarAsomar();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            int n = -1;
            for (int i = 0; i < tarjetas.Count; i++) if (tarjetas[i].Caja.Contains(e.Location)) { n = i; break; }
            if (n < 0) return;
            Tarjeta t = tarjetas[n];
            esperaAsomar.Stop(); QuitarAsomar();
            if (t.EsGrupo)
            {
                // Clic en el grupo: vuelven al frente todas sus ventanas, como en Windows
                if (e.Button == MouseButtons.Left && ElegirGrupo != null) ElegirGrupo(t.Grupo, t.Ventana);
                return;
            }
            if (e.Button == MouseButtons.Right) { MenuVentana(t.Ventana, PointToScreen(e.Location)); return; }
            bool cerrar = e.Button == MouseButtons.Middle || (e.Button == MouseButtons.Left && t.Cerrar.Contains(e.Location));
            if (cerrar) { if (CerrarVentana != null) CerrarVentana(t.Ventana); }
            else if (e.Button == MouseButtons.Left && Elegir != null) Elegir(t.Ventana);
        }

        protected override void OnFormClosing(FormClosingEventArgs e) { esperaAsomar.Stop(); QuitarAsomar(); asomar.Cerrar(); Soltar(); base.OnFormClosing(e); }
    }

    class Minimizacion : Form
    {
        [DllImport("dwmapi.dll")] static extern int DwmRegisterThumbnail(IntPtr destino, IntPtr origen, out IntPtr thumb);
        [DllImport("dwmapi.dll")] static extern int DwmUnregisterThumbnail(IntPtr thumb);
        [DllImport("dwmapi.dll")] static extern int DwmUpdateThumbnailProperties(IntPtr thumb, ref PROPS p);
        [DllImport("dwmapi.dll")] static extern int DwmQueryThumbnailSourceSize(IntPtr thumb, out TAM t);
        [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr h, ref MARGENES m);
        [DllImport("dwmapi.dll")] static extern int DwmFlush();
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr despues, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
        [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint p);
        [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint p);

        [StructLayout(LayoutKind.Sequential)] struct RECTD { public int l, t, r, b; }
        [StructLayout(LayoutKind.Sequential)] struct TAM { public int cx, cy; }
        [StructLayout(LayoutKind.Sequential)] struct MARGENES { public int izq, der, arr, aba; }
        [StructLayout(LayoutKind.Sequential)]
        struct PROPS
        {
            public int flags;
            public RECTD destino, origen;
            public byte opacidad;
            [MarshalAs(UnmanagedType.Bool)] public bool visible;
            [MarshalAs(UnmanagedType.Bool)] public bool soloCliente;
        }

        const double DURACION = 0.34; // movimiento y desvanecido terminan juntos
        Rectangle zona;               // solo el recorrido de la animación (nunca la pantalla entera)
        readonly Stopwatch reloj = new Stopwatch();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        IntPtr dock, thumb;
        RectangleF ven, ico;
        RECTD recorte;
        bool hayRecorte;
        public bool Ocupada { get; private set; }
        public event EventHandler Termino;

        // Se crea una sola vez, oculta y lista: al minimizar solo hay que conectar la miniatura y mostrarla
        public Minimizacion()
        {
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual;
            BackColor = Color.Black;
            Bounds = new Rectangle(-32000, -32000, 1, 1); // oculta y fuera de pantalla hasta que se use
            timer.Interval = 1;
            timer.Tick += delegate { Paso(); };
            IntPtr h = Handle;
            MARGENES mg; mg.izq = mg.der = mg.arr = mg.aba = -1; // fondo transparente (cristal de DWM)
            try { DwmExtendFrameIntoClientArea(h, ref mg); } catch { }
        }

        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get { CreateParams cp = base.CreateParams; cp.ExStyle |= 0x80 | 0x08000000 | 0x8 | 0x20; return cp; }
        }
        protected override void OnPaintBackground(PaintEventArgs e) { e.Graphics.Clear(Color.Black); }

        // Empieza la animación; false si no se pudo (entonces se minimiza sin animación)
        public bool Animar(IntPtr ventana, Rectangle origen, Rectangle destino, IntPtr dockHandle)
        {
            if (Ocupada) return false;
            int b = GetSystemMetrics(32) + GetSystemMetrics(92); // bordes invisibles
            Rectangle r = Rectangle.FromLTRB(origen.Left + b, origen.Top, origen.Right - b, origen.Bottom - b);
            if (r.Width < 40 || r.Height < 40) return false;
            IntPtr t;
            if (DwmRegisterThumbnail(Handle, ventana, out t) != 0) return false;
            thumb = t; dock = dockHandle;
            hayRecorte = false;
            TAM tam;
            if (DwmQueryThumbnailSourceSize(thumb, out tam) == 0 && tam.cx > 2 * b + 40 && tam.cy > b + 40)
            {
                recorte.l = b; recorte.t = 0; recorte.r = tam.cx - b; recorte.b = tam.cy - b;
                hayRecorte = true;
            }
            // Zona = recorrido de la ventana hasta el icono. Si tapara el monitor entero, Windows
            // creería que hay una app a pantalla completa y escondería el dock y la barra
            zona = Rectangle.Union(r, destino);
            zona.Inflate(2, 2);
            Rectangle mon = Screen.FromRectangle(r).Bounds;
            zona.Intersect(Rectangle.Union(mon, destino));
            if (zona.Left <= mon.Left && zona.Right >= mon.Right && zona.Top <= mon.Top && zona.Bottom >= mon.Bottom)
                zona = Rectangle.FromLTRB(zona.Left, zona.Top + 1, zona.Right, zona.Bottom); // 1 px menos: ya no es "pantalla completa"
            ven = new RectangleF(r.X - zona.X, r.Y - zona.Y, r.Width, r.Height);
            ico = new RectangleF(destino.X - zona.X, destino.Y - zona.Y, destino.Width, destino.Height);
            Ocupada = true;
            timeBeginPeriod(1);
            reloj.Reset(); reloj.Start();
            Paso(); // la miniatura ya está colocada exactamente donde estaba la ventana
            SetWindowPos(Handle, dock, zona.X, zona.Y, zona.Width, zona.Height, 0x0010 | 0x0040); // colocar y mostrar, debajo del dock
            timer.Start();
            return true;
        }

        static float Clamp(float x) { return Math.Max(0, Math.Min(1, x)); }
        // Arranca suave, va rápido en el medio y frena suave al final (curva seno)
        static float Suave(float x) { x = Clamp(x); return (float)(0.5 - 0.5 * Math.Cos(Math.PI * x)); }
        static float Lerp(float a, float b, float k) { return a + (b - a) * k; }

        void Paso()
        {
            if (!Ocupada) return;
            float t = (float)((reloj.Elapsed.TotalSeconds + 0.008) / DURACION); // +8 ms: el cuadro se verá en el próximo refresco
            if (t >= 1) { Terminar(); return; }

            float k = Suave(t);                          // viaje: suave al arrancar y al llegar
            float ke = 1 - (float)Math.Pow(1 - Clamp(t), 2.2); // escala: se encoge un poco antes de viajar, como en Windows
            float escFinal = Math.Min(1f, ico.Width * 1.15f / Math.Max(ven.Width, ven.Height));
            float esc = Lerp(1f, escFinal, ke);
            float w = ven.Width * esc, h = ven.Height * esc;
            float cx = Lerp(ven.Left + ven.Width / 2, ico.Left + ico.Width / 2, k);
            float cy = Lerp(ven.Top + ven.Height / 2, ico.Top + ico.Height / 2, k);
            float op = 1 - Suave((t - 0.25f) / 0.75f);

            PROPS p = new PROPS();
            p.flags = 0x1 | 0x4 | 0x8 | 0x10 | (hayRecorte ? 0x2 : 0);
            p.destino.l = (int)Math.Round(cx - w / 2); p.destino.t = (int)Math.Round(cy - h / 2);
            p.destino.r = Math.Max(p.destino.l + 1, (int)Math.Round(cx + w / 2));
            p.destino.b = Math.Max(p.destino.t + 1, (int)Math.Round(cy + h / 2));
            p.origen = recorte;
            p.opacidad = (byte)Math.Round(255 * op);
            p.visible = true;
            DwmUpdateThumbnailProperties(thumb, ref p);
            try { DwmFlush(); } catch { }
        }

        void Terminar()
        {
            timer.Stop(); reloj.Stop();
            try { timeEndPeriod(1); } catch { }
            SetWindowPos(Handle, IntPtr.Zero, -32000, -32000, 1, 1, 0x0004 | 0x0010 | 0x0080); // ocultar y apartar
            if (thumb != IntPtr.Zero) { DwmUnregisterThumbnail(thumb); thumb = IntPtr.Zero; }
            Ocupada = false;
            if (Termino != null) Termino(this, EventArgs.Empty);
        }
    }

    // =====================================================================
    //  Vidrio esmerilado detrás de la pastilla del dock: el desenfoque "acrílico"
    //  de Windows (el de los menús de Windows 11), recortado con la forma redondeada.
    // =====================================================================
    class FondoMate : Form
    {
        [DllImport("user32.dll")] static extern int SetWindowCompositionAttribute(IntPtr h, ref DATOS d);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr despues, int x, int y, int cx, int cy, uint flags);

        [StructLayout(LayoutKind.Sequential)] struct ACENTO { public int estado, banderas, color, anim; }
        [StructLayout(LayoutKind.Sequential)] struct DATOS { public int atributo; public IntPtr datos; public int tam; }

        Rectangle actual = Rectangle.Empty;
        bool? claroActual;

        public FondoMate()
        {
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual;
            BackColor = Color.Black; // negro = transparente: deja ver el desenfoque
            Bounds = new Rectangle(-32000, -32000, 10, 10);
            TopMost = true; // vive en la zona de "siempre encima", justo debajo del notch o del dock
        }

        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get { CreateParams cp = base.CreateParams; cp.ExStyle |= 0x80 | 0x08000000 | 0x8 | 0x20; return cp; }
        }
        protected override void OnPaintBackground(PaintEventArgs e) { e.Graphics.Clear(Color.Black); }

        void Acrilico(bool claro)
        {
            ACENTO a = new ACENTO();
            a.estado = 3;                            // ACCENT_ENABLE_BLURBEHIND (sin textura: las piezas encajan sin costuras)
            a.banderas = 0;
            a.color = claro ? 0x18FFFFFF : 0x18000000; // tinte muy suave (AABBGGRR); el resto lo pinta el dock
            int tam = Marshal.SizeOf(a);
            IntPtr p = Marshal.AllocHGlobal(tam);
            try
            {
                Marshal.StructureToPtr(a, p, false);
                DATOS d = new DATOS(); d.atributo = 19; d.datos = p; d.tam = tam; // WCA_ACCENT_POLICY
                SetWindowCompositionAttribute(Handle, ref d);
            }
            catch { }
            finally { Marshal.FreeHGlobal(p); }
        }

        // Coloca esta pieza del vidrio justo debajo de la ventana indicada
        public void Poner(Rectangle r, IntPtr encima, bool claro)
        {
            if (r.Width < 1 || r.Height < 1) { if (Visible) Hide(); return; }
            if (claroActual != claro) { Acrilico(claro); claroActual = claro; }
            if (r != actual)
            {
                SetWindowPos(Handle, encima, r.X, r.Y, r.Width, r.Height, 0x0010);
                actual = r;
            }
            if (!Visible) { Show(); SetWindowPos(Handle, encima, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); }
        }

        public void Bajar(IntPtr encima) { SetWindowPos(Handle, encima, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 | 0x0200); }
    }

    // =====================================================================
    //  Vidrio esmerilado con cualquier redondeo: Windows solo desenfoca rectángulos,
    //  así que la forma se arma con un rectángulo central y, en las curvas,
    //  franjas de 2 px que siguen el borde. Cubre la forma entera: sin marco.
    // =====================================================================
    class Vidrio
    {
        readonly List<FondoMate> piezas = new List<FondoMate>();

        public bool Visible { get { return piezas.Count > 0 && piezas[0].Visible; } }

        // forma en coordenadas de pantalla; radio de las esquinas de arriba y de abajo
        public void Colocar(RectangleF forma, float radioArriba, float radioAbajo, IntPtr encima, bool claro)
        {
            List<Rectangle> rs = Piezas(forma, radioArriba, radioAbajo);
            while (piezas.Count < rs.Count) piezas.Add(new FondoMate());
            for (int i = 0; i < piezas.Count; i++)
                if (i < rs.Count) piezas[i].Poner(rs[i], encima, claro);
                else if (piezas[i].Visible) piezas[i].Hide();
        }

        public void Ocultar() { foreach (FondoMate p in piezas) if (p.Visible) p.Hide(); }

        public void Bajar(IntPtr encima) { foreach (FondoMate p in piezas) if (p.Visible) p.Bajar(encima); }

        public void Cerrar()
        {
            foreach (FondoMate p in piezas) { try { p.Close(); p.Dispose(); } catch { } }
            piezas.Clear();
        }

        static List<Rectangle> Piezas(RectangleF f, float ra, float rb)
        {
            List<Rectangle> l = new List<Rectangle>();
            int L = (int)Math.Round(f.Left), R = (int)Math.Round(f.Right), T = (int)Math.Round(f.Top), B = (int)Math.Round(f.Bottom);
            float r = Math.Max(ra, rb);
            int ri = Math.Min((R - L) / 2, (int)Math.Ceiling(r));
            if (R - L < 2 || B - T < 2) return l;
            if (R - L - 2 * ri > 0) l.Add(Rectangle.FromLTRB(L + ri, T, R - ri, B)); // centro
            for (int i = 0; i < ri; i += 2)
            {
                int w = Math.Min(2, ri - i);
                float xc = i + w / 2f; // distancia al borde
                int t = T + (int)Math.Ceiling(Hueco(ra, xc));
                int b = B - (int)Math.Ceiling(Hueco(rb, xc));
                if (b - t < 1) continue;
                l.Add(Rectangle.FromLTRB(L + i, t, L + i + w, b));        // curva izquierda
                l.Add(Rectangle.FromLTRB(R - i - w, t, R - i, b));        // curva derecha
            }
            return l;
        }

        // Cuánto "entra" la curva de radio r a una distancia x del borde
        static float Hueco(float r, float x)
        {
            if (r <= 0 || x >= r) return 0;
            float d = r - x;
            return r - (float)Math.Sqrt(Math.Max(0, r * r - d * d));
        }
    }

    // =====================================================================
    //  Desenfoque propio (vidrio esmerilado de calidad): se fotografía lo que hay
    //  detrás —excluyendo nuestras propias ventanas de la captura— y se desenfoca
    //  en el programa. Luego se dibuja dentro de la forma con bordes suavizados.
    // =====================================================================
    class Desenfoque
    {
        [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr h, uint afinidad);
        [DllImport("dwmapi.dll")] static extern int DwmFlush();

        Bitmap borroso;               // imagen pequeña ya desenfocada
        Rectangle zona;               // zona de pantalla que representa
        DateTime ultimo = DateTime.MinValue;
        bool soportado = true;
        const int REDUCCION = 8;      // se trabaja a 1/8 del tamaño: rápido y muy suave

        public bool Listo { get { return borroso != null; } }

        // Vuelve a fotografiar el fondo si pasó el tiempo indicado o cambió la zona. true si hay imagen nueva.
        public bool Actualizar(Rectangle z, IntPtr[] propias, int cadaMs)
        {
            if (!soportado || z.Width < 8 || z.Height < 8) return false;
            if (borroso != null && z == zona && (DateTime.Now - ultimo).TotalMilliseconds < cadaMs) return false;
            ultimo = DateTime.Now;
            // Nuestras ventanas se excluyen de la captura (Windows 10 2004 o posterior)
            foreach (IntPtr h in propias)
                if (!SetWindowDisplayAffinity(h, 0x11))
                {
                    foreach (IntPtr h2 in propias) SetWindowDisplayAffinity(h2, 0);
                    soportado = false; // en Windows antiguos no se puede: queda solo el tinte
                    return false;
                }
            Bitmap cap = null;
            try
            {
                DwmFlush();
                cap = new Bitmap(z.Width, z.Height, PixelFormat.Format32bppRgb);
                using (Graphics g = Graphics.FromImage(cap)) g.CopyFromScreen(z.Location, Point.Empty, z.Size);
            }
            catch { if (cap != null) cap.Dispose(); cap = null; }
            finally { foreach (IntPtr h in propias) SetWindowDisplayAffinity(h, 0); }
            if (cap == null) return false;
            Bitmap nuevo = Difuminar(cap);
            cap.Dispose();
            if (borroso != null) borroso.Dispose();
            borroso = nuevo; zona = z;
            return true;
        }

        static Bitmap Difuminar(Bitmap src)
        {
            int w = Math.Max(2, (src.Width + REDUCCION - 1) / REDUCCION), h = Math.Max(2, (src.Height + REDUCCION - 1) / REDUCCION);
            Bitmap peq = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(peq))
            using (ImageAttributes ia = new ImageAttributes())
            {
                ia.SetWrapMode(WrapMode.TileFlipXY);
                g.InterpolationMode = InterpolationMode.HighQualityBilinear; // promedia al reducir
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(src, new Rectangle(0, 0, w, h), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, ia);
            }
            // Dos pasadas de desenfoque de caja (horizontal y vertical) ≈ desenfoque gaussiano
            BitmapData d = peq.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            int[] px = new int[w * h];
            Marshal.Copy(d.Scan0, px, 0, px.Length);
            for (int pasada = 0; pasada < 2; pasada++) { Caja(px, w, h, 2, true); Caja(px, w, h, 2, false); }
            for (int i = 0; i < px.Length; i++) px[i] |= unchecked((int)0xFF000000);
            Marshal.Copy(px, 0, d.Scan0, px.Length);
            peq.UnlockBits(d);
            return peq;
        }

        static void Caja(int[] px, int w, int h, int r, bool horizontal)
        {
            int n = horizontal ? w : h, lineas = horizontal ? h : w;
            int[] tmp = new int[n];
            for (int l = 0; l < lineas; l++)
            {
                for (int i = 0; i < n; i++)
                {
                    int sr = 0, sg = 0, sb = 0, c = 0;
                    for (int k = -r; k <= r; k++)
                    {
                        int j = Math.Max(0, Math.Min(n - 1, i + k));
                        int v = horizontal ? px[l * w + j] : px[j * w + l];
                        sr += (v >> 16) & 255; sg += (v >> 8) & 255; sb += v & 255; c++;
                    }
                    tmp[i] = (255 << 24) | ((sr / c) << 16) | ((sg / c) << 8) | (sb / c);
                }
                for (int i = 0; i < n; i++) { if (horizontal) px[l * w + i] = tmp[i]; else px[i * w + l] = tmp[i]; }
            }
        }

        // Rellena la forma con el fondo desenfocado (bordes suavizados). ventanaX/Y = posición en pantalla de la ventana.
        public void Pintar(Graphics g, GraphicsPath forma, float ventanaX, float ventanaY)
        {
            if (borroso == null) return;
            using (TextureBrush tb = new TextureBrush(borroso, WrapMode.TileFlipXY))
            {
                Matrix m = new Matrix();
                m.Translate(zona.X - ventanaX, zona.Y - ventanaY);
                m.Scale(zona.Width / (float)borroso.Width, zona.Height / (float)borroso.Height);
                tb.Transform = m;
                InterpolationMode im = g.InterpolationMode;
                g.InterpolationMode = InterpolationMode.Bilinear;
                SmoothingMode sm = g.SmoothingMode;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.FillPath(tb, forma);
                g.SmoothingMode = sm;
                g.InterpolationMode = im;
            }
        }

        public void Liberar() { if (borroso != null) { borroso.Dispose(); borroso = null; } }
    }

#endif
}
