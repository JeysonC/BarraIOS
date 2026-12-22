// BarraIOS - Barra superior estilo iPhone con Isla Dinámica para Windows 11
// Ligera: sin dependencias, usa el .NET Framework que ya trae Windows.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace BarraIOS
{
    // =====================================================================
    //  Arranque
    // =====================================================================
    static class Program
    {
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr valor);
        [DllImport("shcore.dll")] static extern int SetProcessDpiAwareness(int valor);

#if !PREVIEW
        [STAThread]
        static void Main()
        {
            bool creado;
            using (Mutex m = new Mutex(true, "BarraIOS_InstanciaUnica", out creado))
            {
                if (!creado) return; // ya esta abierta
                // Consciente del DPI de CADA monitor. Antes solo del principal: al extender a otra pantalla con
                // otra escala, Windows estiraba el notch como una imagen (se veía grande y corrido a la mitad)
                bool dpiOk = false;
                try { dpiOk = SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { }      // por monitor v2 (Windows 10 1703+)
                if (!dpiOk) try { dpiOk = SetProcessDpiAwareness(2) == 0; } catch { }        // por monitor (Windows 8.1+)
                if (!dpiOk) try { SetProcessDPIAware(); } catch { }
                try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; } catch { } // TLS 1.2
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Medios.Iniciar();
                Clima.Iniciar();
                Brillo.Iniciar();
                Application.Run(new Barra());
            }
            if (Reiniciar)
                try { Process.Start(Application.ExecutablePath); } catch { }
        }

        public static bool Reiniciar;
#endif
    }

    // =====================================================================
    //  Estado compartido entre hilos
    // =====================================================================
    // =====================================================================
    //  Señal del wifi (API nativa de Windows, sin abrir procesos)
    // =====================================================================
    static class Wlan
    {
        [DllImport("wlanapi.dll")] static extern int WlanOpenHandle(uint version, IntPtr res, out uint negociada, out IntPtr h);
        [DllImport("wlanapi.dll")] static extern int WlanEnumInterfaces(IntPtr h, IntPtr res, out IntPtr lista);
        [DllImport("wlanapi.dll")] static extern int WlanQueryInterface(IntPtr h, ref Guid iface, int opcode, IntPtr res, out int tam, out IntPtr datos, IntPtr tipo);
        [DllImport("wlanapi.dll")] static extern void WlanFreeMemory(IntPtr p);

        static IntPtr h = IntPtr.Zero;

        // Calidad de la señal 0-100 de la red wifi conectada, o -1
        public static int Senal()
        {
            try
            {
                if (h == IntPtr.Zero) { uint n; if (WlanOpenHandle(2, IntPtr.Zero, out n, out h) != 0) { h = IntPtr.Zero; return -1; } }
                IntPtr lista;
                if (WlanEnumInterfaces(h, IntPtr.Zero, out lista) != 0) return -1;
                int mejor = -1;
                try
                {
                    int cuantas = Marshal.ReadInt32(lista, 0);
                    for (int i = 0; i < cuantas; i++)
                    {
                        // WLAN_INTERFACE_INFO: GUID (16) + nombre WCHAR[256] (512) + estado (4) = 532 bytes
                        IntPtr item = new IntPtr(lista.ToInt64() + 8 + i * 532);
                        Guid g = (Guid)Marshal.PtrToStructure(item, typeof(Guid));
                        if (Marshal.ReadInt32(item, 528) != 1) continue; // 1 = conectada
                        int tam; IntPtr datos;
                        if (WlanQueryInterface(h, ref g, 7, IntPtr.Zero, out tam, out datos, IntPtr.Zero) != 0) continue; // conexión actual
                        try { if (tam >= 580) mejor = Math.Max(mejor, Marshal.ReadInt32(datos, 576)); } // wlanSignalQuality
                        finally { WlanFreeMemory(datos); }
                    }
                }
                finally { WlanFreeMemory(lista); }
                return mejor;
            }
            catch { return -1; }
        }
    }

    static class E
    {
        public static readonly object L = new object();
        public static float S = 1f;     // escala del notch (DPI × tamaño elegido para el notch)
        public static float Dpi = 1f;   // solo la escala de la pantalla: para el dock y los menús

        [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(System.Drawing.Point p, int flags);
        [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr mon, int tipo, out uint dpiX, out uint dpiY);

        // Escala de la pantalla principal (100 % = 1, 125 % = 1.25…), leída del monitor y no del sistema
        public static float DpiPrincipal()
        {
            try
            {
                Rectangle b = Screen.PrimaryScreen.Bounds;
                IntPtr mon = MonitorFromPoint(new System.Drawing.Point(b.Left + b.Width / 2, b.Top + b.Height / 2), 1);
                uint dx, dy;
                if (GetDpiForMonitor(mon, 0, out dx, out dy) == 0 && dx > 0) return dx / 96f;
            }
            catch { }
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) return g.DpiX / 96f;
        }

        // Música
        public static bool MediosOk, HayMusica, Sonando;
        public static string Titulo = "", Artista = "", App = "";
        public static Bitmap Portada;
        public static Color Color = Color.FromArgb(255, 55, 95);
        public static double Pos, Dur;
        public static DateTime PosHora = DateTime.Now;
        public static int VersionCancion;

        // Clima
        public static bool HayClima;
        public static string ClimaError = "", Ciudad = "";
        public static double Temp, Max, Min;
        public static int Codigo;
        public static bool EsDia = true;

        // Audio y batería
        public static float Volumen = -1;
        public static bool Silencio;
        public static int Bateria = -1;
        public static bool Cargando;
        public static int Cpu, Ram;

        // Red: 0 sin conexión, 1 cable, 2 wifi. Señal wifi 0-100 (-1 si no se sabe)
        public static int Red, Senal = -1;

        // Estilo notch: la isla cuelga del borde de arriba y no hay barra
        public static bool Notch;
        // Auto-ocultar el notch: se esconde hacia arriba y aparece al llevar el ratón al borde
        public static bool NotchAuto = Config.LeerInt("NotchAuto", 0) == 1;
        // Fondo del notch: 0 = negro, 1 = transparente mate oscuro, 2 = transparente mate claro
        public static int NotchFondo = Config.LeerInt("NotchFondo", 0);

        public static Color ColorNotch()
        {
            if (NotchFondo == 1) return Color.FromArgb(150, 16, 16, 20);
            if (NotchFondo == 2) return Color.FromArgb(140, 120, 120, 128); // claro, pero con contraste para el texto blanco
            return Color.Black;
        }

        public static double PosActual()
        {
            lock (L)
            {
                if (Dur <= 0) return 0;
                double p = Pos;
                if (Sonando) p += (DateTime.Now - PosHora).TotalSeconds;
                return Math.Max(0, Math.Min(Dur, p));
            }
        }
    }

    static class Col
    {
        public static readonly Color Gris = Color.FromArgb(152, 152, 157);
        public static readonly Color GrisOsc = Color.FromArgb(99, 99, 102);
        public static readonly Color Tarjeta = Color.FromArgb(28, 28, 30);
        public static readonly Color Pista = Color.FromArgb(48, 48, 51);
        public static readonly Color Rojo = Color.FromArgb(255, 69, 58);
        public static readonly Color Verde = Color.FromArgb(48, 209, 88);
        public static readonly Color Naranja = Color.FromArgb(255, 159, 10);
        public static readonly Color Amarillo = Color.FromArgb(255, 204, 0);
    }

    // =====================================================================
    //  Configuración (registro de Windows)
    // =====================================================================
    static class Config
    {
        const string CLAVE = @"Software\BarraIOS";

        public static int LeerInt(string n, int d)
        {
            try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(CLAVE)) return k == null ? d : Convert.ToInt32(k.GetValue(n, d)); }
            catch { return d; }
        }
        public static void GuardarInt(string n, int v)
        {
            try { using (RegistryKey k = Registry.CurrentUser.CreateSubKey(CLAVE)) k.SetValue(n, v, RegistryValueKind.DWord); } catch { }
        }
        public static string LeerTexto(string n)
        {
            try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(CLAVE)) return k == null ? "" : Convert.ToString(k.GetValue(n, "")); }
            catch { return ""; }
        }
        public static void GuardarTexto(string n, string v)
        {
            try { using (RegistryKey k = Registry.CurrentUser.CreateSubKey(CLAVE)) k.SetValue(n, v ?? ""); } catch { }
        }
    }

    static class Teclas
    {
        [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        public const byte PLAY = 0xB3, SIGUIENTE = 0xB0, ANTERIOR = 0xB1;

        public static void Tecla(byte vk)
        {
            keybd_event(vk, 0, 0, UIntPtr.Zero);
            keybd_event(vk, 0, 2, UIntPtr.Zero);
        }
        public static void Win(byte tecla)
        {
            const byte WIN = 0x5B;
            keybd_event(WIN, 0, 0, UIntPtr.Zero);
            keybd_event(tecla, 0, 0, UIntPtr.Zero);
            keybd_event(tecla, 0, 2, UIntPtr.Zero);
            keybd_event(WIN, 0, 2, UIntPtr.Zero);
        }
    }

    // =====================================================================
    //  Volumen y medidor de audio (Core Audio por COM)
    // =====================================================================
    // =====================================================================
    //  Salidas de audio: lista los dispositivos y cambia el predeterminado
    //  (usa la misma interfaz interna de Windows que apps como SoundSwitch)
    // =====================================================================
    static class SalidaAudio
    {
        public class Dispositivo { public string Id, Nombre; }

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class EnumeradorCom { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IEnumerador
        {
            [PreserveSig] int EnumAudioEndpoints(int flujo, int estado, out IColeccion devs);
            [PreserveSig] int GetDefaultAudioEndpoint(int flujo, int rol, out IDispositivo dev);
        }

        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IColeccion
        {
            [PreserveSig] int GetCount(out uint n);
            [PreserveSig] int Item(uint i, out IDispositivo dev);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDispositivo
        {
            [PreserveSig] int Activate(ref Guid iid, int ctx, IntPtr p, out IntPtr o);
            [PreserveSig] int OpenPropertyStore(int acceso, out IPropiedades ps);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        }

        [StructLayout(LayoutKind.Sequential)] struct CLAVE { public Guid fmt; public int pid; }
        [StructLayout(LayoutKind.Sequential)] struct VALOR { public short vt, r1, r2, r3; public IntPtr p, p2; }

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPropiedades
        {
            [PreserveSig] int GetCount(out uint n);
            [PreserveSig] int GetAt(uint i, out CLAVE k);
            [PreserveSig] int GetValue(ref CLAVE k, out VALOR v);
        }

        // IPolicyConfig (no documentada): solo se usa SetDefaultEndpoint; los demás métodos ocupan su lugar en la tabla
        [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")] class PoliticaCom { }
        [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPolitica
        {
            [PreserveSig] int GetMixFormat(); [PreserveSig] int GetDeviceFormat(); [PreserveSig] int ResetDeviceFormat();
            [PreserveSig] int SetDeviceFormat(); [PreserveSig] int GetProcessingPeriod(); [PreserveSig] int SetProcessingPeriod();
            [PreserveSig] int GetShareMode(); [PreserveSig] int SetShareMode(); [PreserveSig] int GetPropertyValue();
            [PreserveSig] int SetPropertyValue();
            [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int rol);
        }

        [DllImport("ole32.dll")] static extern int PropVariantClear(ref VALOR v);

        public static List<Dispositivo> Listar()
        {
            List<Dispositivo> l = new List<Dispositivo>();
            try
            {
                IEnumerador en = (IEnumerador)new EnumeradorCom();
                IColeccion col;
                if (en.EnumAudioEndpoints(0, 1, out col) != 0 || col == null) return l; // salida, solo activos
                uint n; col.GetCount(out n);
                CLAVE nombre = new CLAVE { fmt = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), pid = 14 }; // nombre amigable
                for (uint i = 0; i < n; i++)
                {
                    IDispositivo d;
                    if (col.Item(i, out d) != 0 || d == null) continue;
                    Dispositivo x = new Dispositivo();
                    d.GetId(out x.Id);
                    IPropiedades ps;
                    if (d.OpenPropertyStore(0, out ps) == 0 && ps != null)
                    {
                        VALOR v;
                        if (ps.GetValue(ref nombre, out v) == 0)
                        {
                            if (v.vt == 31 && v.p != IntPtr.Zero) x.Nombre = Marshal.PtrToStringUni(v.p);
                            PropVariantClear(ref v);
                        }
                    }
                    if (string.IsNullOrEmpty(x.Nombre)) x.Nombre = "Dispositivo de audio";
                    l.Add(x);
                }
            }
            catch { }
            return l;
        }

        public static string Actual()
        {
            try
            {
                IEnumerador en = (IEnumerador)new EnumeradorCom();
                IDispositivo d; string id;
                if (en.GetDefaultAudioEndpoint(0, 1, out d) == 0 && d != null && d.GetId(out id) == 0) return id;
            }
            catch { }
            return "";
        }

        public static void Elegir(string id)
        {
            try
            {
                IPolitica pol = (IPolitica)new PoliticaCom();
                for (int rol = 0; rol < 3; rol++) pol.SetDefaultEndpoint(id, rol); // consola, multimedia y comunicaciones
            }
            catch { }
        }
    }

    // Paneles del sistema (Configuración rápida, notificaciones…): encontrar el que está a la vista y darle el foco
    static class VentanaShell
    {
        delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECTS r);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] static extern bool AttachThreadInput(uint a, uint b, bool unir);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int v, int size);
        [StructLayout(LayoutKind.Sequential)] struct RECTS { public int l, t, r, b; }

        public static IntPtr PanelVisible()
        {
            List<uint> pids = new List<uint>();
            foreach (string n in new string[] { "ShellExperienceHost", "ShellHost" })
                try { foreach (Process pr in Process.GetProcessesByName(n)) pids.Add((uint)pr.Id); } catch { }
            if (pids.Count == 0) return IntPtr.Zero;
            IntPtr res = IntPtr.Zero;
            EnumWindows(delegate (IntPtr h, IntPtr l)
            {
                if (!IsWindowVisible(h)) return true;
                uint pid; GetWindowThreadProcessId(h, out pid);
                if (!pids.Contains(pid)) return true;
                int oculta;
                if (DwmGetWindowAttribute(h, 14, out oculta, 4) == 0 && oculta != 0) return true; // invisible ("cloaked")
                RECTS r;
                if (!GetWindowRect(h, out r) || r.r - r.l < 150 || r.b - r.t < 150) return true;
                res = h; return false; // la primera de arriba hacia abajo
            }, IntPtr.Zero);
            return res;
        }

        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int tecla);
        public static bool Boton(int vk) { return (GetAsyncKeyState(vk) & 0x8000) != 0; }
        public static bool Contiene(IntPtr h, Point p)
        {
            RECTS r;
            return GetWindowRect(h, out r) && p.X >= r.l && p.X < r.r && p.Y >= r.t && p.Y < r.b;
        }

        public static void Enfocar(IntPtr h)
        {
            if (SetForegroundWindow(h) && GetForegroundWindow() == h) return;
            try
            {
                uint pidFg;
                uint hiloFg = GetWindowThreadProcessId(GetForegroundWindow(), out pidFg), yo = GetCurrentThreadId();
                bool unido = hiloFg != yo && AttachThreadInput(hiloFg, yo, true);
                SetForegroundWindow(h);
                if (unido) AttachThreadInput(hiloFg, yo, false);
            }
            catch { }
        }
    }

    class Audio
    {
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorCom { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            void EnumAudioEndpoints(int flow, int mask, out IntPtr devs);
            void GetDefaultAudioEndpoint(int flow, int role, out IMMDevice dev);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            void Activate(ref Guid iid, int ctx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o);
        }

        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioEndpointVolume
        {
            void RegisterControlChangeNotify(IntPtr n);
            void UnregisterControlChangeNotify(IntPtr n);
            void GetChannelCount(out uint c);
            void SetMasterVolumeLevel(float db, ref Guid ctx);
            void SetMasterVolumeLevelScalar(float v, ref Guid ctx);
            void GetMasterVolumeLevel(out float db);
            void GetMasterVolumeLevelScalar(out float v);
            void SetChannelVolumeLevel(uint ch, float db, ref Guid ctx);
            void SetChannelVolumeLevelScalar(uint ch, float v, ref Guid ctx);
            void GetChannelVolumeLevel(uint ch, out float db);
            void GetChannelVolumeLevelScalar(uint ch, out float v);
            void SetMute([MarshalAs(UnmanagedType.Bool)] bool m, ref Guid ctx);
            void GetMute([MarshalAs(UnmanagedType.Bool)] out bool m);
        }

        [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioMeterInformation
        {
            void GetPeakValue(out float p);
        }

        IAudioEndpointVolume vol;
        IAudioMeterInformation med;
        DateTime cuando = DateTime.MinValue;

        // Vuelve a pedir el dispositivo cada pocos segundos por si cambiaste de bocinas/audífonos
        void Asegurar()
        {
            if (vol != null && (DateTime.Now - cuando).TotalSeconds < 4) return;
            cuando = DateTime.Now;
            try
            {
                IMMDeviceEnumerator en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
                IMMDevice dev;
                en.GetDefaultAudioEndpoint(0, 1, out dev);
                Guid g1 = typeof(IAudioEndpointVolume).GUID; object o1;
                dev.Activate(ref g1, 23, IntPtr.Zero, out o1);
                Guid g2 = typeof(IAudioMeterInformation).GUID; object o2;
                dev.Activate(ref g2, 23, IntPtr.Zero, out o2);
                Liberar();
                vol = (IAudioEndpointVolume)o1;
                med = (IAudioMeterInformation)o2;
                Marshal.ReleaseComObject(dev);
                Marshal.ReleaseComObject(en);
            }
            catch { Liberar(); }
        }

        void Liberar()
        {
            try { if (vol != null) Marshal.ReleaseComObject(vol); } catch { }
            try { if (med != null) Marshal.ReleaseComObject(med); } catch { }
            vol = null; med = null;
        }

        public float Volumen()
        {
            try { Asegurar(); if (vol == null) return -1; float v; vol.GetMasterVolumeLevelScalar(out v); return v; }
            catch { Liberar(); return -1; }
        }

        public void FijarVolumen(float v)
        {
            try
            {
                Asegurar(); if (vol == null) return;
                Guid g = Guid.Empty;
                vol.SetMasterVolumeLevelScalar(Math.Max(0f, Math.Min(1f, v)), ref g);
                if (v > 0 && Mudo()) vol.SetMute(false, ref g);
            }
            catch { Liberar(); }
        }

        public bool Mudo()
        {
            try { Asegurar(); if (vol == null) return false; bool m; vol.GetMute(out m); return m; }
            catch { Liberar(); return false; }
        }

        public void FijarMudo(bool m)
        {
            try { Asegurar(); if (vol == null) return; Guid g = Guid.Empty; vol.SetMute(m, ref g); }
            catch { Liberar(); }
        }

        public float Pico()
        {
            try { Asegurar(); if (med == null) return -1; float p; med.GetPeakValue(out p); return p; }
            catch { Liberar(); return -1; }
        }
    }

    // =====================================================================
    //  Música: lee lo que suena en Windows (Spotify, YouTube, Apple Music...)
    //  usando las APIs de Windows por reflexión, sin instalar nada.
    // =====================================================================
    static class Medios
    {
        static MethodInfo asTask, asStream;
        static Type tMgr, tSes, tProps, tPlay, tTime, tRef, tStreamCT;
        static object mgr;
        static string clave;
        static int lecturas;       // lecturas de la canción actual
        static long huellaPortada;  // para saber si la portada cambió
        static bool portadaReal;    // ya hay una portada de verdad (no el logo del navegador)

        public static void Iniciar()
        {
            Thread t = new Thread(Bucle);
            t.IsBackground = true;
            t.Start();
        }

        static void Bucle()
        {
            for (int i = 0; i < 3 && !Preparar(); i++) Thread.Sleep(5000);
            if (mgr == null) return;
            lock (E.L) E.MediosOk = true;
            while (true)
            {
                try { Leer(); } catch { }
                Thread.Sleep(700);
            }
        }

        static Type T(string nombre, string ns)
        {
            return Type.GetType(nombre + ", " + ns + ", ContentType=WindowsRuntime");
        }

        static bool Preparar()
        {
            try
            {
                Assembly wrt = Assembly.Load("System.Runtime.WindowsRuntime, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089");
                foreach (MethodInfo m in wrt.GetType("System.WindowsRuntimeSystemExtensions").GetMethods())
                {
                    if (m.Name != "AsTask" || !m.IsGenericMethodDefinition) continue;
                    ParameterInfo[] p = m.GetParameters();
                    if (p.Length == 1 && p[0].ParameterType.Name == "IAsyncOperation`1") { asTask = m; break; }
                }
                foreach (MethodInfo m in wrt.GetType("System.IO.WindowsRuntimeStreamExtensions").GetMethods())
                {
                    if (m.Name == "AsStreamForRead" && m.GetParameters().Length == 1) { asStream = m; break; }
                }
                const string MC = "Windows.Media.Control";
                tMgr = T(MC + ".GlobalSystemMediaTransportControlsSessionManager", MC);
                tSes = T(MC + ".GlobalSystemMediaTransportControlsSession", MC);
                tProps = T(MC + ".GlobalSystemMediaTransportControlsSessionMediaProperties", MC);
                tPlay = T(MC + ".GlobalSystemMediaTransportControlsSessionPlaybackInfo", MC);
                tTime = T(MC + ".GlobalSystemMediaTransportControlsSessionTimelineProperties", MC);
                tRef = T("Windows.Storage.Streams.IRandomAccessStreamReference", "Windows.Storage.Streams");
                tStreamCT = T("Windows.Storage.Streams.IRandomAccessStreamWithContentType", "Windows.Storage.Streams");
                if (asTask == null || tMgr == null || tSes == null || tProps == null) return false;
                mgr = Esperar(tMgr.GetMethod("RequestAsync").Invoke(null, null), tMgr);
                return mgr != null;
            }
            catch { return false; }
        }

        static object Esperar(object op, Type t)
        {
            if (op == null || t == null) return null;
            Task task = (Task)asTask.MakeGenericMethod(t).Invoke(null, new object[] { op });
            if (!task.Wait(4000)) return null;
            return task.GetType().GetProperty("Result").GetValue(task, null);
        }

        static object P(Type t, object o, string n)
        {
            if (o == null || t == null) return null;
            PropertyInfo pi = t.GetProperty(n);
            return pi == null ? null : pi.GetValue(o, null);
        }

        static volatile object sesActual; // la sesión que se muestra en el notch (a ella van los botones)

        // Elige qué reproducción mostrar: la "actual" de Windows si está sonando; si no, cualquiera que esté sonando
        // (p. ej. YouTube sonando mientras Spotify está en pausa); si nada suena, la actual de Windows
        static object ElegirSesion()
        {
            object actual = tMgr.GetMethod("GetCurrentSession").Invoke(mgr, null);
            if (actual != null && Estado(actual) == 4) return actual;
            try
            {
                System.Collections.IEnumerable todas = tMgr.GetMethod("GetSessions").Invoke(mgr, null) as System.Collections.IEnumerable;
                if (todas != null) foreach (object s in todas) if (s != null && Estado(s) == 4) return s;
            }
            catch { }
            return actual;
        }

        static int Estado(object ses)
        {
            try { return Convert.ToInt32(P(tPlay, tSes.GetMethod("GetPlaybackInfo").Invoke(ses, null), "PlaybackStatus")); }
            catch { return 0; }
        }

        // Play/pausa, anterior y siguiente van directo a la reproducción que se ve en el notch.
        // Antes se usaban las teclas multimedia, y Windows las mandaba a "su" reproducción actual,
        // que a veces era otra (p. ej. Spotify en pausa en vez de YouTube)
        public static void Ordenar(int cual) // 0 play/pausa, 1 anterior, 2 siguiente
        {
            byte tecla = cual == 0 ? Teclas.PLAY : cual == 1 ? Teclas.ANTERIOR : Teclas.SIGUIENTE;
            object ses = sesActual;
            if (ses == null || mgr == null) { Teclas.Tecla(tecla); return; }
            string metodo = cual == 0 ? "TryTogglePlayPauseAsync" : cual == 1 ? "TrySkipPreviousAsync" : "TrySkipNextAsync";
            ThreadPool.QueueUserWorkItem(delegate
            {
                bool hecho = false;
                try { object r = Esperar(tSes.GetMethod(metodo).Invoke(ses, null), typeof(bool)); hecho = r is bool && (bool)r; }
                catch { }
                if (!hecho && cual == 0) Teclas.Tecla(tecla); // play/pausa: como respaldo, la tecla multimedia
            });
        }

        // Lleva la canción al segundo indicado (Spotify, YouTube y la mayoría de reproductores lo aceptan)
        static DateTime ultimoSalto = DateTime.MinValue;
        public static void IrA(double segundos)
        {
            ultimoSalto = DateTime.Now;
            object ses = sesActual;
            if (ses == null || mgr == null) return;
            long ticks = (long)(Math.Max(0, segundos) * 10000000.0); // la posición va en unidades de 100 ns
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { Esperar(tSes.GetMethod("TryChangePlaybackPositionAsync").Invoke(ses, new object[] { ticks }), typeof(bool)); }
                catch { }
            });
        }

        static void Leer()
        {
            object ses = ElegirSesion();
            sesActual = ses;
            if (ses == null)
            {
                lock (E.L) { E.HayMusica = false; E.Sonando = false; E.Dur = 0; }
                clave = null;
                return;
            }

            int estado = 0;
            try { estado = Convert.ToInt32(P(tPlay, tSes.GetMethod("GetPlaybackInfo").Invoke(ses, null), "PlaybackStatus")); } catch { }

            double pos = 0, dur = 0; DateTime hora = DateTime.Now;
            try
            {
                object tl = tSes.GetMethod("GetTimelineProperties").Invoke(ses, null);
                TimeSpan ini = (TimeSpan)P(tTime, tl, "StartTime");
                TimeSpan fin = (TimeSpan)P(tTime, tl, "EndTime");
                TimeSpan p = (TimeSpan)P(tTime, tl, "Position");
                DateTimeOffset act = (DateTimeOffset)P(tTime, tl, "LastUpdatedTime");
                dur = (fin - ini).TotalSeconds;
                pos = (p - ini).TotalSeconds;
                hora = act.LocalDateTime;
                if (hora > DateTime.Now || (DateTime.Now - hora).TotalHours > 6) hora = DateTime.Now;
            }
            catch { }

            string app = Convert.ToString(P(tSes, ses, "SourceAppUserModelId"));
            object props = Esperar(tSes.GetMethod("TryGetMediaPropertiesAsync").Invoke(ses, null), tProps);
            string tit = Convert.ToString(P(tProps, props, "Title") ?? "");
            string art = Convert.ToString(P(tProps, props, "Artist") ?? "");
            string k = app + "|" + tit + "|" + art;

            bool nueva = k != clave;
            Bitmap portada = null;
            if (nueva) { clave = k; lecturas = 0; huellaPortada = 0; portadaReal = false; }
            // Los navegadores (Brave, Chrome, Edge) mandan primero su propio logo y la portada real
            // llega después: se sigue revisando (seguido al principio, luego cada ~5 s) y se cambia si es otra
            lecturas++;
            if (lecturas <= 20 || lecturas % 7 == 0)
                try { portada = LeerPortada(P(tProps, props, "Thumbnail")); } catch { }
            // El logo del navegador (fondo transparente) nunca reemplaza a una portada real
            if (portada != null && EsLogo(portada) && portadaReal) { portada.Dispose(); portada = null; }
            if (portada != null && !EsLogo(portada)) portadaReal = true;
            long huella = portada != null ? Huella(portada) : 0;
            bool distinta = portada != null && huella != huellaPortada;
            if (portada != null && !distinta) { portada.Dispose(); portada = null; } // la misma de antes: no se toca
            if (distinta) huellaPortada = huella;

            // Sin portada (p. ej. llamadas o audios de WhatsApp): se muestra el logo de la app en vez de la nota musical
            if (nueva && portada == null)
                try { portada = BarraIOS.Dock.IconoDeApp(app, 96); } catch { portada = null; }

            lock (E.L)
            {
                E.HayMusica = tit.Length > 0;
                E.Sonando = estado == 4;
                E.Titulo = tit; E.Artista = art; E.App = app;
                E.Dur = dur > 1 ? dur : 0;
                // justo después de saltar a otro momento, el reproductor aún puede informar la posición vieja
                if ((DateTime.Now - ultimoSalto).TotalSeconds > 1.5 || nueva) { E.Pos = pos; E.PosHora = hora; }
                if (nueva)
                {
                    E.Portada = portada;
                    E.Color = portada != null ? ColorDe(portada) : Color.FromArgb(255, 55, 95);
                    if (tit.Length > 0) E.VersionCancion++;
                }
                else if (portada != null)
                {
                    E.Portada = portada;
                    E.Color = ColorDe(portada);
                }
            }
        }

        // Un logo de app (como el de Brave) tiene fondo transparente; una portada real no
        static bool EsLogo(Bitmap b)
        {
            int transparentes = 0;
            for (int y = 0; y < 8; y++)
                for (int x = 0; x < 8; x++)
                    if (b.GetPixel(b.Width * (2 * x + 1) / 16, b.Height * (2 * y + 1) / 16).A < 200) transparentes++;
            return transparentes >= 6;
        }

        // Huella simple de la imagen (8×8 puntos) para detectar si la portada cambió
        static long Huella(Bitmap b)
        {
            long h = 17;
            for (int y = 0; y < 8; y++)
                for (int x = 0; x < 8; x++)
                {
                    Color c = b.GetPixel(b.Width * (2 * x + 1) / 16, b.Height * (2 * y + 1) / 16);
                    h = h * 31 + ((c.R >> 3) << 10 | (c.G >> 3) << 5 | (c.B >> 3));
                }
            return h;
        }

        static Bitmap LeerPortada(object thumb)
        {
            if (thumb == null || tRef == null || tStreamCT == null || asStream == null) return null;
            object st = Esperar(tRef.GetMethod("OpenReadAsync").Invoke(thumb, null), tStreamCT);
            if (st == null) return null;
            try
            {
                using (Stream s = (Stream)asStream.Invoke(null, new object[] { st }))
                using (MemoryStream ms = new MemoryStream())
                {
                    s.CopyTo(ms);
                    ms.Position = 0;
                    using (Image img = Image.FromStream(ms)) return Cuadrada(img, 160);
                }
            }
            finally
            {
                IDisposable d = st as IDisposable;
                if (d != null) try { d.Dispose(); } catch { }
            }
        }

        // Recorta al centro (las miniaturas de YouTube son 16:9)
        static Bitmap Cuadrada(Image img, int lado)
        {
            int m = Math.Min(img.Width, img.Height);
            Rectangle src = new Rectangle((img.Width - m) / 2, (img.Height - m) / 2, m, m);
            Bitmap b = new Bitmap(lado, lado, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(img, new Rectangle(0, 0, lado, lado), src, GraphicsUnit.Pixel);
            }
            return b;
        }

        // Color principal de la portada, avivado (para el visualizador y la barra de progreso)
        public static Color ColorDe(Bitmap b)
        {
            using (Bitmap p = new Bitmap(8, 8))
            {
                using (Graphics g = Graphics.FromImage(p))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    g.DrawImage(b, 0, 0, 8, 8);
                }
                float mejor = -1; Color c = Color.FromArgb(255, 55, 95);
                double r = 0, gg = 0, bb = 0;
                for (int y = 0; y < 8; y++)
                    for (int x = 0; x < 8; x++)
                    {
                        Color px = p.GetPixel(x, y);
                        r += px.R; gg += px.G; bb += px.B;
                        float sat = px.GetSaturation() * Math.Min(px.GetBrightness() * 2.2f, 1f);
                        if (sat > mejor) { mejor = sat; c = px; }
                    }
                float h = c.GetHue();
                if (mejor < 0.12f) return Color.FromArgb(235, 235, 240); // portada gris -> blanco
                return Hsl(h, Math.Max(0.65f, c.GetSaturation()), 0.62f);
            }
        }

        static Color Hsl(float h, float s, float l)
        {
            float c = (1 - Math.Abs(2 * l - 1)) * s;
            float x = c * (1 - Math.Abs((h / 60f) % 2 - 1));
            float m = l - c / 2;
            float r = 0, g = 0, b = 0;
            if (h < 60) { r = c; g = x; }
            else if (h < 120) { r = x; g = c; }
            else if (h < 180) { g = c; b = x; }
            else if (h < 240) { g = x; b = c; }
            else if (h < 300) { r = x; b = c; }
            else { r = c; b = x; }
            return Color.FromArgb((int)((r + m) * 255), (int)((g + m) * 255), (int)((b + m) * 255));
        }

        public static string NombreApp(string id)
        {
            string a = (id ?? "").ToLowerInvariant();
            if (a.Contains("spotify")) return "Spotify";
            if (a.Contains("chrome")) return "Google Chrome";
            if (a.Contains("msedge") || a.Contains("edge")) return "Microsoft Edge";
            if (a.Contains("firefox") || a.Contains("308046b0af4a39cb")) return "Firefox";
            if (a.Contains("opera")) return "Opera";
            if (a.Contains("brave")) return "Brave";
            if (a.Contains("zune") || a.Contains("media")) return "Reproductor multimedia";
            if (a.Contains("applemusic") || a.Contains("apple")) return "Apple Music";
            if (a.Contains("vlc")) return "VLC";
            string n = id ?? "";
            int i = n.IndexOf('!'); if (i > 0) n = n.Substring(0, i);
            if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) n = n.Substring(0, n.Length - 4);
            return n;
        }
    }

    // Alturas del visualizador (reacciona al volumen real que sale por las bocinas)
    static class Visual
    {
        public static readonly float[] Alt = new float[16];
        static readonly float[] obj = new float[16];
        static readonly Random rnd = new Random();
        static int cuadro;

        public static void Paso(float pico, bool sonando)
        {
            cuadro++;
            float nivel = sonando ? (float)Math.Min(1.0, Math.Sqrt(Math.Max(0f, pico)) * 1.3) : 0f;
            for (int i = 0; i < Alt.Length; i++)
            {
                if (cuadro % 2 == 0 || !sonando)
                    obj[i] = sonando ? nivel * (0.3f + 0.7f * (float)rnd.NextDouble()) : 0f;
                Alt[i] += (obj[i] - Alt[i]) * 0.45f;
            }
        }
    }

    // =====================================================================
    //  Clima (Open-Meteo: gratis y sin cuenta)
    // =====================================================================
    static class Clima
    {
        static readonly AutoResetEvent ev = new AutoResetEvent(false);

        public static void Iniciar()
        {
            Thread t = new Thread(Bucle);
            t.IsBackground = true;
            t.Start();
        }

        public static void Refrescar() { ev.Set(); }

        static void Bucle()
        {
            Thread.Sleep(1500);
            while (true)
            {
                bool ok = false;
                try { ok = Actualizar(); } catch { }
                if (!ok) lock (E.L) E.ClimaError = "Sin conexión";
                ev.WaitOne(ok ? 20 * 60 * 1000 : 2 * 60 * 1000);
            }
        }

        static string Bajar(string url)
        {
            using (WebClient w = new WebClient())
            {
                w.Encoding = Encoding.UTF8;
                w.Headers[HttpRequestHeader.UserAgent] = "BarraIOS/1.0";
                return w.DownloadString(url);
            }
        }

        public class Lugar
        {
            public string Nombre, Region, Pais; public double Lat, Lon;
            public override string ToString()
            {
                string r = Nombre;
                if (!string.IsNullOrEmpty(Region) && Region != Nombre) r += ", " + Region;
                if (!string.IsNullOrEmpty(Pais)) r += " — " + Pais;
                return r;
            }
        }

        // Busca ciudades por nombre (Open-Meteo): devuelve hasta 10 coincidencias
        public static List<Lugar> Buscar(string texto)
        {
            List<Lugar> res = new List<Lugar>();
            string j = Bajar("https://geocoding-api.open-meteo.com/v1/search?count=10&language=es&name=" + Uri.EscapeDataString(texto));
            int i = j.IndexOf("\"results\"", StringComparison.Ordinal);
            if (i < 0) return res;
            foreach (Match m in Regex.Matches(j.Substring(i), "\\{[^{}]*\\}"))
            {
                string o = m.Value;
                try
                {
                    Lugar l = new Lugar();
                    l.Nombre = Txt(o, "name"); l.Region = Txt(o, "admin1"); l.Pais = Txt(o, "country");
                    l.Lat = Num(o, "latitude"); l.Lon = Num(o, "longitude");
                    if (l.Nombre.Length > 0) res.Add(l);
                }
                catch { }
            }
            return res;
        }

        static double Num(string json, string campo)
        {
            Match m = Regex.Match(json, "\"" + campo + "\":\\[?(-?[0-9.]+)");
            if (!m.Success) throw new Exception("falta " + campo);
            return double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        }

        static string Txt(string json, string campo)
        {
            Match m = Regex.Match(json, "\"" + campo + "\":\"((?:[^\"\\\\]|\\\\.)*)\"");
            if (!m.Success) return "";
            try { return Regex.Unescape(m.Groups[1].Value); } catch { return m.Groups[1].Value; }
        }

        static bool Actualizar()
        {
            string ciudad = Config.LeerTexto("Ciudad");
            string coord = Config.LeerTexto("CiudadCoord");
            double lat, lon; string nombre;
            string[] lc = string.IsNullOrEmpty(coord) ? new string[0] : coord.Split(';');
            if (!string.IsNullOrEmpty(ciudad) && lc.Length == 2 &&
                double.TryParse(lc[0], NumberStyles.Float, CultureInfo.InvariantCulture, out lat) &&
                double.TryParse(lc[1], NumberStyles.Float, CultureInfo.InvariantCulture, out lon))
            {
                nombre = ciudad; // elegida de la lista: se usan sus coordenadas exactas
            }
            else if (string.IsNullOrEmpty(ciudad))
            {
                // Ubicación aproximada por internet
                string j = Bajar("http://ip-api.com/json/?fields=status,lat,lon,city");
                lat = Num(j, "lat"); lon = Num(j, "lon"); nombre = Txt(j, "city");
            }
            else
            {
                string j = Bajar("https://geocoding-api.open-meteo.com/v1/search?count=1&language=es&name=" + Uri.EscapeDataString(ciudad));
                if (!j.Contains("\"latitude\""))
                {
                    lock (E.L) { E.HayClima = false; E.ClimaError = "No encontré \"" + ciudad + "\""; E.Ciudad = ciudad; }
                    return true;
                }
                lat = Num(j, "latitude"); lon = Num(j, "longitude"); nombre = Txt(j, "name");
            }

            string url = string.Format(CultureInfo.InvariantCulture,
                "https://api.open-meteo.com/v1/forecast?latitude={0}&longitude={1}" +
                "&current=temperature_2m,weather_code,is_day&daily=temperature_2m_max,temperature_2m_min" +
                "&timezone=auto&forecast_days=1", lat, lon);
            string w = Bajar(url);
            int i = w.IndexOf("\"current\":{", StringComparison.Ordinal);
            if (i < 0) return false;
            string cur = w.Substring(i);
            double t = Num(cur, "temperature_2m");
            int codigo = (int)Num(cur, "weather_code");
            bool dia = Num(cur, "is_day") == 1;
            double mx = Num(w, "temperature_2m_max");
            double mn = Num(w, "temperature_2m_min");

            lock (E.L)
            {
                E.Temp = t; E.Codigo = codigo; E.EsDia = dia; E.Max = mx; E.Min = mn;
                E.Ciudad = nombre; E.HayClima = true; E.ClimaError = "";
            }
            return true;
        }

        // 0 sol, 1 sol con nubes, 2 nublado, 3 niebla, 4 lluvia, 5 nieve, 6 tormenta
        public static int Tipo(int c)
        {
            if (c == 0) return 0;
            if (c <= 2) return 1;
            if (c == 3) return 2;
            if (c == 45 || c == 48) return 3;
            if ((c >= 71 && c <= 77) || c == 85 || c == 86) return 5;
            if (c >= 95) return 6;
            return 4;
        }

        public static string Descripcion(int c)
        {
            switch (c)
            {
                case 0: return "Despejado";
                case 1: return "Mayormente despejado";
                case 2: return "Parcialmente nublado";
                case 3: return "Nublado";
                case 45: case 48: return "Niebla";
                case 51: case 53: case 55: case 56: case 57: return "Llovizna";
                case 61: return "Lluvia ligera";
                case 63: return "Lluvia";
                case 65: return "Lluvia fuerte";
                case 66: case 67: return "Lluvia helada";
                case 71: case 73: case 75: case 77: return "Nieve";
                case 80: case 81: case 82: return "Chubascos";
                case 85: case 86: return "Nevadas";
                case 95: return "Tormenta";
                case 96: case 99: return "Tormenta con granizo";
            }
            return "—";
        }
    }

    // =====================================================================
    //  Cronómetro por proyecto (guarda las horas en un CSV que abre Excel)
    // =====================================================================
    static class Crono
    {
        public static string Proyecto = "";
        public static bool Activo;
        static DateTime inicio;
        static double sesion;               // segundos de tramos anteriores (antes de pausar)
        public static double HoySeg, SemanaSeg; // ya guardado en el archivo, del proyecto actual

        public static string Carpeta { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "BarraIOS"); } }
        public static string Archivo { get { return Path.Combine(Carpeta, "horas-por-proyecto.csv"); } }
        static string Sep { get { string s = CultureInfo.CurrentCulture.TextInfo.ListSeparator; return string.IsNullOrEmpty(s) ? ";" : s; } }

        public static void Cargar()
        {
            Proyecto = Config.LeerTexto("CronoProyecto");
            long t;
            if (long.TryParse(Config.LeerTexto("CronoInicio"), out t) && t > 0)
            {
                // Quedó corriendo cuando se apagó la PC: se guarda hasta el último minuto registrado y queda en pausa
                long l;
                DateTime fin = long.TryParse(Config.LeerTexto("CronoLatido"), out l) && l > t ? new DateTime(l) : new DateTime(t);
                Registrar(new DateTime(t), fin);
                Config.GuardarTexto("CronoInicio", "");
            }
            Totales();
        }

        public static double Transcurrido { get { return sesion + SegmentoActual; } }
        public static double SegmentoActual { get { return Activo ? (DateTime.Now - inicio).TotalSeconds : 0; } }

        public static void Iniciar()
        {
            if (Activo || Proyecto.Length == 0) return;
            inicio = DateTime.Now;
            Activo = true;
            Config.GuardarTexto("CronoInicio", inicio.Ticks.ToString());
            Latido();
        }

        public static void Pausar()
        {
            if (!Activo) return;
            DateTime fin = DateTime.Now;
            sesion += (fin - inicio).TotalSeconds;
            Activo = false;
            Config.GuardarTexto("CronoInicio", "");
            Registrar(inicio, fin);
            Totales();
        }

        public static void Detener() { Pausar(); sesion = 0; }
        public static void Alternar() { if (Activo) Pausar(); else Iniciar(); }

        public static void CambiarProyecto(string p)
        {
            p = (p ?? "").Replace(Sep, " ").Replace(";", " ").Trim();
            if (p.Length == 0) return;
            Detener();
            Proyecto = p;
            Config.GuardarTexto("CronoProyecto", p);
            List<string> l = Recientes();
            l.RemoveAll(delegate (string x) { return string.Equals(x, p, StringComparison.OrdinalIgnoreCase); });
            l.Insert(0, p);
            if (l.Count > 12) l.RemoveRange(12, l.Count - 12);
            Config.GuardarTexto("CronoRecientes", string.Join("|", l.ToArray()));
            Totales();
            Iniciar();
        }

        public static List<string> Recientes()
        {
            List<string> l = new List<string>();
            foreach (string x in Config.LeerTexto("CronoRecientes").Split('|'))
                if (x.Trim().Length > 0) l.Add(x.Trim());
            return l;
        }

        public static void Latido()
        {
            if (Activo) Config.GuardarTexto("CronoLatido", DateTime.Now.Ticks.ToString());
        }

        static void Registrar(DateTime a, DateTime b)
        {
            if ((b - a).TotalSeconds < 30 || Proyecto.Length == 0) return;
            try
            {
                Directory.CreateDirectory(Carpeta);
                string sep = Sep;
                StringBuilder sb = new StringBuilder();
                if (!File.Exists(Archivo)) sb.AppendLine("Fecha" + sep + "Proyecto" + sep + "Inicio" + sep + "Fin" + sep + "Horas");
                sb.AppendLine(a.ToString("yyyy-MM-dd") + sep + Proyecto + sep + a.ToString("HH:mm") + sep + b.ToString("HH:mm") + sep +
                              Math.Round((b - a).TotalHours, 2).ToString(CultureInfo.CurrentCulture));
                File.AppendAllText(Archivo, sb.ToString(), new UTF8Encoding(true));
            }
            catch { }
        }

        static void Totales()
        {
            HoySeg = 0; SemanaSeg = 0;
            try
            {
                if (!File.Exists(Archivo) || Proyecto.Length == 0) return;
                DateTime hoy = DateTime.Today;
                DateTime lunes = hoy.AddDays(-(((int)hoy.DayOfWeek + 6) % 7));
                string[] sep = { Sep };
                foreach (string linea in File.ReadAllLines(Archivo, Encoding.UTF8))
                {
                    string[] c = linea.Split(sep, StringSplitOptions.None);
                    if (c.Length < 5 || !string.Equals(c[1], Proyecto, StringComparison.OrdinalIgnoreCase)) continue;
                    DateTime f; double h;
                    if (!DateTime.TryParseExact(c[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out f)) continue;
                    if (!double.TryParse(c[4], NumberStyles.Float, CultureInfo.CurrentCulture, out h)) continue;
                    if (f >= lunes) SemanaSeg += h * 3600;
                    if (f == hoy) HoySeg += h * 3600;
                }
            }
            catch { }
        }

        public static void AbrirRegistro()
        {
            try
            {
                Directory.CreateDirectory(Carpeta);
                ProcessStartInfo psi = new ProcessStartInfo(File.Exists(Archivo) ? Archivo : Carpeta);
                psi.UseShellExecute = true;
                Process.Start(psi);
            }
            catch { }
        }
    }

    // =====================================================================
    //  Archivos recientes (solo la lista de "Recientes" de Windows)
    //  No recorre carpetas ni lee listas de otros programas.
    // =====================================================================
    static class Planos
    {
        public class Item { public string Nombre = "", Ext = "", Ruta = ""; public DateTime Fecha; }

        // Solo documentos de uso general
        static readonly string[] tipos = {
            ".pdf", ".docx", ".doc", ".xlsx", ".xls", ".csv", ".pptx", ".ppt", ".txt", ".rtf", ".odt", ".ods", ".odp",
            ".jpg", ".jpeg", ".png", ".gif", ".webp", ".heic", ".bmp",
            ".mp3", ".m4a", ".wav", ".mp4", ".mov", ".mkv", ".avi" };

        static List<Item> cache = new List<Item>();
        static DateTime cuando = DateTime.MinValue;
        static volatile bool buscando;
        public static bool Buscando { get { return buscando; } }

        public static List<Item> Lista(int max)
        {
            if (!buscando && (DateTime.Now - cuando).TotalSeconds > 30)
            {
                buscando = true;
                Thread t = new Thread(Buscar);
                t.IsBackground = true;
                t.Priority = ThreadPriority.BelowNormal;
                t.Start();
            }
            List<Item> c = cache;
            return c.Count <= max ? c : c.GetRange(0, max);
        }

        public static void Refrescar() { cuando = DateTime.MinValue; }

        static void Buscar()
        {
            List<Item> l = new List<Item>();
            Dictionary<string, bool> vistos = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            try
            {
                FileInfo[] fs = new DirectoryInfo(Environment.GetFolderPath(Environment.SpecialFolder.Recent)).GetFiles("*.lnk");
                Array.Sort(fs, delegate (FileInfo a, FileInfo b) { return b.LastWriteTime.CompareTo(a.LastWriteTime); });
                int n = 0;
                foreach (FileInfo f in fs)
                {
                    // "informe.pdf.lnk" -> "informe.pdf"
                    string nombre = Path.GetFileNameWithoutExtension(f.Name);
                    string ext = Path.GetExtension(nombre).ToLowerInvariant();
                    if (Array.IndexOf(tipos, ext) >= 0 && !vistos.ContainsKey(nombre))
                    {
                        vistos[nombre] = true;
                        Item it = new Item();
                        it.Nombre = nombre; it.Ext = ext; it.Ruta = f.FullName; it.Fecha = f.LastWriteTime;
                        l.Add(it);
                        if (l.Count >= 30) break;
                    }
                    if (++n > 400) break;
                }
                cache = l;
            }
            catch { }
            finally { cuando = DateTime.Now; buscando = false; }
        }
        public static void Abrir(Item it)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(it.Ruta);
                psi.UseShellExecute = true;
                Process.Start(psi);
            }
            catch { }
        }

        public static Color ColorTipo(string ext)
        {
            switch (ext)
            {
                case ".pdf": return Color.FromArgb(235, 72, 60);
                case ".xlsx": case ".xls": case ".csv": case ".ods": return Color.FromArgb(30, 150, 85);
                case ".docx": case ".doc": case ".odt": case ".rtf": case ".txt": return Color.FromArgb(45, 105, 215);
                case ".pptx": case ".ppt": case ".odp": return Color.FromArgb(220, 95, 45);
                case ".jpg": case ".jpeg": case ".png": case ".gif": case ".webp": case ".heic": case ".bmp": return Color.FromArgb(150, 80, 210);
                case ".mp3": case ".m4a": case ".wav": return Color.FromArgb(230, 60, 130);
                case ".mp4": case ".mov": case ".mkv": case ".avi": return Color.FromArgb(240, 150, 30);
            }
            return Color.FromArgb(99, 99, 102);
        }

        public static string Hace(DateTime f)
        {
            TimeSpan d = DateTime.Now - f;
            if (d.TotalMinutes < 1) return "ahora";
            if (d.TotalMinutes < 60) return "hace " + (int)d.TotalMinutes + " min";
            if (d.TotalHours < 24) return "hace " + (int)d.TotalHours + " h";
            if (d.TotalDays < 7) return "hace " + (int)d.TotalDays + " d";
            return f.ToString("d MMM", CultureInfo.CurrentCulture).Replace(".", "");
        }
    }

    // =====================================================================
    //  Brillo: laptops (WMI) o monitores externos (DDC/CI)
    // =====================================================================
    static class Brillo
    {
        [StructLayout(LayoutKind.Sequential)] struct PUNTO { public int x, y; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct PHYSICAL_MONITOR { public IntPtr h; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string desc; }

        [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(PUNTO pt, uint flags);
        [DllImport("dxva2.dll")] static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMon, out uint n);
        [DllImport("dxva2.dll")] static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMon, uint n, [Out] PHYSICAL_MONITOR[] arr);
        [DllImport("dxva2.dll")] static extern bool GetMonitorBrightness(IntPtr h, out uint min, out uint cur, out uint max);
        [DllImport("dxva2.dll")] static extern bool SetMonitorBrightness(IntPtr h, uint v);
        [DllImport("dxva2.dll")] static extern bool DestroyPhysicalMonitor(IntPtr h);
        // Acceso directo al control de brillo del monitor (código VCP 0x10), como hacen Twinkle Tray o Monitorian.
        // Es más rápido y confiable que GetMonitorBrightness, que antes lee y analiza toda la lista de
        // capacidades del monitor (lento, y algunos monitores la mandan incompleta a ratos)
        [DllImport("dxva2.dll", SetLastError = true)] static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr h, byte codigo, IntPtr tipo, out uint actual, out uint maximo);
        [DllImport("dxva2.dll", SetLastError = true)] static extern bool SetVCPFeature(IntPtr h, byte codigo, uint valor);
        static bool[] vcp = new bool[0]; // por monitor: true = acceso directo, false = API clásica
        static volatile bool redetectar; // cambió la pantalla o la PC volvió de suspensión

        public static volatile bool Soportado;
        public static volatile int Valor = -1;
        static volatile int objetivo = -1;
        static int modo; // 1 = laptop (WMI), 2 = monitor (DDC/CI)
        static IntPtr[] monitores = new IntPtr[0];
        static readonly AutoResetEvent ev = new AutoResetEvent(false);

        public static void Iniciar()
        {
            // Al cambiar de pantalla o despertar la PC, las conexiones con el monitor se renuevan
            try
            {
                Microsoft.Win32.SystemEvents.DisplaySettingsChanged += delegate { redetectar = true; ev.Set(); };
                Microsoft.Win32.SystemEvents.PowerModeChanged += (o, e) => { if (e.Mode == Microsoft.Win32.PowerModes.Resume) { redetectar = true; ev.Set(); } };
            }
            catch { }
            Thread t = new Thread(Bucle);
            t.IsBackground = true;
            t.Priority = ThreadPriority.BelowNormal;
            t.Start();
        }

        public static void Fijar(int v)
        {
            v = Math.Max(0, Math.Min(100, v));
            Valor = v; objetivo = v; ev.Set();
        }

        static uint[] minimos = new uint[0], maximos = new uint[0];
        static readonly System.Diagnostics.Stopwatch desdeOrden = System.Diagnostics.Stopwatch.StartNew();
        const int ESPACIO_DDC = 60;     // ms mínimos entre órdenes al monitor (si llegan más seguidas, algunos las ignoran)

        static void Bucle()
        {
            // Si el monitor no responde (ocupado, recién encendido…), se vuelve a intentar: antes se probaba
            // una sola vez al arrancar y, si fallaba, el brillo no aparecía hasta reiniciar BarraIOS.
            // Un monitor sin DDC/CI nunca responde, así que en ese caso el brillo sigue sin mostrarse.
            int intentos = 0;
            while (!Soportado)
            {
                try { Detectar(); } catch { }
                if (Soportado) break;
                intentos++;
                bool yaVisto = Config.LeerInt("BrilloVisto", 0) == 1; // en esta PC ya funcionó alguna vez
                int espera = intentos <= 5 ? 3000 : yaVisto ? 15000 : 60000;
                ev.WaitOne(espera);
                redetectar = false;
            }
            try { Config.GuardarInt("BrilloVisto", 1); } catch { }
            int aplicado = -1, verificar = 0, fallos = 0;
            while (Soportado)
            {
                if (redetectar) { redetectar = false; Thread.Sleep(1500); try { Detectar(); } catch { } }
                // Tras un cambio se revisa al poco tiempo que el monitor de verdad lo haya aplicado
                bool senal = ev.WaitOne(verificar > 0 ? 400 : 30000);
                try
                {
                    int o = objetivo; objetivo = -1;
                    if (o >= 0)
                    {
                        // Solo se aplica el último valor pedido (al arrastrar llegan muchos): nunca se acumulan
                        int falta = ESPACIO_DDC - (int)desdeOrden.ElapsedMilliseconds;
                        if (modo == 2 && falta > 0) Thread.Sleep(falta);
                        int masNuevo = objetivo; if (masNuevo >= 0) { objetivo = -1; o = masNuevo; }
                        Aplicar(o);
                        aplicado = o; verificar = 3;
                    }
                    else if (verificar > 0 && aplicado >= 0)
                    {
                        int v = Leer();
                        if (v >= 0 && Math.Abs(v - aplicado) > 1) { Aplicar(aplicado); verificar--; } // no se aplicó: se reintenta
                        else verificar = 0;
                    }
                    else if (!senal)
                    {
                        int v = Leer(); // cambios hechos desde los botones del monitor
                        if (v >= 0) { Valor = v; fallos = 0; }
                        else if (++fallos >= 2) { fallos = 0; try { Detectar(); } catch { } } // conexión vencida: se renueva
                    }
                }
                catch { }
            }
        }

        static void Detectar()
        {
            int v = -1;
            try { v = LeerWmi(); } catch { }
            if (v >= 0) { modo = 1; Valor = v; Soportado = true; return; }

            if (modo == 2) foreach (IntPtr viejo in monitores) { try { DestroyPhysicalMonitor(viejo); } catch { } }
            System.Collections.Generic.List<IntPtr> lista = new System.Collections.Generic.List<IntPtr>();
            System.Collections.Generic.List<uint> mins = new System.Collections.Generic.List<uint>(), maxs = new System.Collections.Generic.List<uint>();
            System.Collections.Generic.List<bool> dir = new System.Collections.Generic.List<bool>();
            Diag("--- detectando (" + DateTime.Now.ToString("HH:mm:ss") + ") ---");
            foreach (Screen sc in Screen.AllScreens)
            {
                PUNTO p; p.x = sc.Bounds.X + sc.Bounds.Width / 2; p.y = sc.Bounds.Y + sc.Bounds.Height / 2;
                IntPtr hm = MonitorFromPoint(p, 2);
                uint n;
                if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hm, out n) || n == 0) { Diag("pantalla " + sc.DeviceName + ": Windows no da acceso al monitor físico"); continue; }
                PHYSICAL_MONITOR[] arr = new PHYSICAL_MONITOR[n];
                if (!GetPhysicalMonitorsFromHMONITOR(hm, n, arr)) { Diag("pantalla " + sc.DeviceName + ": no se pudo abrir el monitor físico"); continue; }
                foreach (PHYSICAL_MONITOR pm in arr)
                {
                    // El monitor a veces no contesta a la primera: hasta 3 intentos por cada forma
                    uint mn = 0, cur = 0, mx = 0; bool ok = false, directo = false;
                    for (int k = 0; k < 3 && !ok; k++)
                    {
                        ok = GetVCPFeatureAndVCPFeatureReply(pm.h, 0x10, IntPtr.Zero, out cur, out mx) && mx > 0;
                        if (ok) { directo = true; mn = 0; break; }
                        int err = Marshal.GetLastWin32Error();
                        Diag("monitor \"" + pm.desc + "\": VCP 0x10 sin respuesta (intento " + (k + 1) + ", error 0x" + err.ToString("X") + ")");
                        Thread.Sleep(120);
                    }
                    for (int k = 0; k < 2 && !ok; k++)
                    {
                        ok = GetMonitorBrightness(pm.h, out mn, out cur, out mx) && mx > mn;
                        if (!ok) { Diag("monitor \"" + pm.desc + "\": GetMonitorBrightness falló (error 0x" + Marshal.GetLastWin32Error().ToString("X") + ")"); Thread.Sleep(150); }
                    }
                    if (ok)
                    {
                        lista.Add(pm.h); mins.Add(mn); maxs.Add(mx); dir.Add(directo);
                        Diag("monitor \"" + pm.desc + "\": OK (" + (directo ? "acceso directo" : "API clásica") + ", brillo " + cur + " de " + mx + ")");
                    }
                    else { try { DestroyPhysicalMonitor(pm.h); } catch { } }
                }
            }
            monitores = lista.ToArray(); minimos = mins.ToArray(); maximos = maxs.ToArray(); vcp = dir.ToArray();
            if (monitores.Length == 0) Diag("resultado: ningún monitor permite cambiar el brillo ahora mismo");
            if (monitores.Length > 0)
            {
                modo = 2;
                v = Leer();
                if (v >= 0) { Valor = v; Soportado = true; }
            }
            else if (modo == 2) monitores = new IntPtr[0];
        }

        static int Leer()
        {
            if (modo == 1) return LeerWmi();
            for (int i = 0; i < monitores.Length; i++)
            {
                uint mn = minimos[i], cur, mx;
                bool ok = i < vcp.Length && vcp[i]
                    ? GetVCPFeatureAndVCPFeatureReply(monitores[i], 0x10, IntPtr.Zero, out cur, out mx) && mx > 0
                    : GetMonitorBrightness(monitores[i], out mn, out cur, out mx) && mx > mn;
                if (ok) return (int)Math.Round(100.0 * (cur - mn) / Math.Max(1, mx - mn));
            }
            return -1;
        }

        static void Aplicar(int v)
        {
            if (modo == 1) { FijarWmi(v); return; }
            bool fallo = false;
            for (int i = 0; i < monitores.Length; i++)
            {
                // El rango del monitor se guardó al detectarlo: ya no se pregunta antes de cada cambio (era lo que demoraba)
                uint mn = minimos[i], mx = maximos[i];
                uint val = (uint)(mn + (mx - mn) * v / 100);
                bool directo = i < vcp.Length && vcp[i];
                if (!(directo ? SetVCPFeature(monitores[i], 0x10, val) : SetMonitorBrightness(monitores[i], val)))
                {
                    Thread.Sleep(ESPACIO_DDC);
                    if (!(directo ? SetVCPFeature(monitores[i], 0x10, val) : SetMonitorBrightness(monitores[i], val))) fallo = true;
                }
                desdeOrden.Restart();
            }
            // Tras suspender o reconectar el monitor, sus "manijas" dejan de servir: se vuelve a detectar
            if (fallo) { try { Detectar(); } catch { } }
        }

        // Registro de diagnóstico: %LOCALAPPDATA%\BarraIOS\brillo.txt (solo lo de la última detección)
        static readonly System.Collections.Generic.List<string> diag = new System.Collections.Generic.List<string>();
        static void Diag(string linea)
        {
            try
            {
                if (linea.StartsWith("---")) diag.Clear();
                diag.Add(linea);
                string dirLog = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BarraIOS");
                Directory.CreateDirectory(dirLog);
                File.WriteAllLines(Path.Combine(dirLog, "brillo.txt"), diag.ToArray());
            }
            catch { }
        }

        static int LeerWmi()
        {
            using (ManagementObjectSearcher s = new ManagementObjectSearcher("root\\WMI", "SELECT CurrentBrightness FROM WmiMonitorBrightness"))
                foreach (ManagementObject o in s.Get())
                    return Convert.ToInt32(o["CurrentBrightness"]);
            return -1;
        }

        static void FijarWmi(int v)
        {
            using (ManagementObjectSearcher s = new ManagementObjectSearcher("root\\WMI", "SELECT * FROM WmiMonitorBrightnessMethods"))
                foreach (ManagementObject o in s.Get())
                    o.InvokeMethod("WmiSetBrightness", new object[] { (uint)1, (byte)v });
        }
    }

    // =====================================================================
    //  Dibujo: formas e iconos
    // =====================================================================
    static class D
    {
        public static GraphicsPath Redondo(RectangleF r, float rad)
        {
            GraphicsPath p = new GraphicsPath();
            float d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
            if (d < 1) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        // Forma de notch: arriba recto y pegado al borde, abajo redondeado,
        // con dos "orejitas" cóncavas que lo funden con el borde de la pantalla.
        public static GraphicsPath Notch(RectangleF r, float rad, float oreja)
        {
            GraphicsPath p = new GraphicsPath();
            float L = r.X, R = r.Right, T = r.Y, B = r.Bottom;
            rad = Math.Max(1, Math.Min(rad, Math.Min(r.Width / 2, r.Height - oreja - 1)));
            if (oreja >= 1) p.AddArc(L - 2 * oreja, T, 2 * oreja, 2 * oreja, 270, 90);
            else p.AddLine(L, T, L, T);
            p.AddArc(L, B - 2 * rad, 2 * rad, 2 * rad, 180, -90);
            p.AddArc(R - 2 * rad, B - 2 * rad, 2 * rad, 2 * rad, 90, -90);
            if (oreja >= 1) p.AddArc(R, T, 2 * oreja, 2 * oreja, 180, 90);
            else p.AddLine(R, T, R, T);
            p.CloseFigure();
            return p;
        }

        public static void LlenarNotch(Graphics g, Color c, RectangleF r, float rad, float oreja)
        {
            if (r.Width <= 0 || r.Height <= 0) return;
            using (SolidBrush b = new SolidBrush(c))
            using (GraphicsPath p = Notch(r, rad, oreja))
                g.FillPath(b, p);
        }

        public static void Llenar(Graphics g, Color c, RectangleF r, float rad)
        {
            if (r.Width <= 0 || r.Height <= 0) return;
            using (SolidBrush b = new SolidBrush(c))
            using (GraphicsPath p = Redondo(r, rad))
                g.FillPath(b, p);
        }

        public static void Texto(Graphics g, string t, Font f, Color c, RectangleF r, StringAlignment h, StringAlignment v)
        {
            using (SolidBrush b = new SolidBrush(c))
            using (StringFormat sf = new StringFormat(StringFormatFlags.NoWrap))
            {
                sf.Alignment = h; sf.LineAlignment = v;
                sf.Trimming = StringTrimming.EllipsisCharacter;
                g.DrawString(t ?? "", f, b, r, sf);
            }
        }

        public static void Texto(Graphics g, string t, Font f, Color c, RectangleF r)
        {
            Texto(g, t, f, c, r, StringAlignment.Near, StringAlignment.Center);
        }

        public static float Ancho(Graphics g, string t, Font f) { return g.MeasureString(t ?? "", f).Width; }

        public static void Circulo(Graphics g, Color c, float cx, float cy, float r)
        {
            using (SolidBrush b = new SolidBrush(c)) g.FillEllipse(b, cx - r, cy - r, 2 * r, 2 * r);
        }

        // --- Barra de estado ---
        public static void Wifi(Graphics g, float cx, float by, bool on, float s)
        {
            Color c = on ? Color.White : Color.FromArgb(90, 90, 95);
            using (Pen p = new Pen(c, 1.9f * s))
            {
                p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                foreach (float r in new float[] { 5.5f * s, 9.5f * s })
                    g.DrawArc(p, cx - r, by - r, 2 * r, 2 * r, 225, 90);
            }
            Circulo(g, c, cx, by - 0.5f * s, 1.8f * s);
        }

        // Wifi con intensidad (como en el iPhone): los arcos encendidos indican la señal
        public static void WifiSenal(Graphics g, float cx, float by, int senal, float s)
        {
            int nivel = senal < 0 ? 3 : senal >= 70 ? 3 : senal >= 40 ? 2 : senal >= 15 ? 1 : 0;
            Color on = Color.White, off = Color.FromArgb(85, 85, 90);
            float[] radios = { 6.2f * s, 10.2f * s };
            using (Pen p = new Pen(on, 2f * s))
            {
                p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                for (int i = 0; i < radios.Length; i++)
                {
                    p.Color = nivel >= i + 2 ? on : off;
                    float r = radios[i];
                    g.DrawArc(p, cx - r, by - r, 2 * r, 2 * r, 225, 90);
                }
            }
            // centro: sector relleno (arco interior)
            using (SolidBrush b = new SolidBrush(nivel >= 1 ? on : off))
            using (GraphicsPath gp = new GraphicsPath())
            {
                float r = 3.4f * s;
                gp.AddPie(cx - r, by - r, 2 * r, 2 * r, 225, 90);
                g.FillPath(b, gp);
            }
        }

        // Conexión por cable: puerto de red
        public static void Cable(Graphics g, float cx, float cy, float s)
        {
            float w = 13 * s, h = 10 * s;
            RectangleF r = new RectangleF(cx - w / 2, cy - h / 2, w, h);
            using (Pen p = new Pen(Color.White, 1.7f * s))
            using (GraphicsPath gp = new GraphicsPath())
            {
                p.LineJoin = LineJoin.Round;
                float x0 = r.X, x1 = r.Right, y0 = r.Y + 3 * s, y1 = r.Bottom, m = 3 * s;
                // forma del conector RJ45: más angosto arriba (la pestaña)
                gp.AddLines(new PointF[] {
                    new PointF(cx - m, r.Y), new PointF(cx + m, r.Y), new PointF(cx + m, y0), new PointF(x1, y0),
                    new PointF(x1, y1), new PointF(x0, y1), new PointF(x0, y0), new PointF(cx - m, y0) });
                gp.CloseFigure();
                g.DrawPath(p, gp);
                for (int i = -1; i <= 1; i++)
                    g.DrawLine(p, cx + i * 3 * s, y1 - 3.2f * s, cx + i * 3 * s, y1 - 1.2f * s);
            }
        }

        // Sin conexión: wifi gris tachado
        public static void SinRed(Graphics g, float cx, float by, float s)
        {
            WifiSenal(g, cx, by, 0, s);
            using (Pen p = new Pen(Color.FromArgb(255, 69, 58), 1.8f * s))
            {
                p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                g.DrawLine(p, cx - 7 * s, by - 10 * s, cx + 7 * s, by + 1 * s);
            }
        }

        // Elige el icono según la conexión; devuelve el ancho que ocupa
        public static float IconoRed(Graphics g, float x, float cy, float s)
        {
            float cx = x + 11 * s, by = cy + 5.5f * s;
            if (E.Red == 1) Cable(g, cx, cy, s);
            else if (E.Red == 2) WifiSenal(g, cx, by, E.Senal, s);
            else SinRed(g, cx, by, s);
            return 22 * s;
        }

        public static void Barras(Graphics g, float x, float by, float s)
        {
            for (int i = 0; i < 4; i++)
            {
                float h = (3 + i * 2.3f) * s;
                Llenar(g, Color.White, new RectangleF(x + i * 4.2f * s, by - h, 3 * s, h), 1 * s);
            }
        }

        public static void Bateria(Graphics g, float x, float cy, int pct, bool carga, float s)
        {
            float w = 23 * s, h = 11.5f * s;
            RectangleF cuerpo = new RectangleF(x, cy - h / 2, w, h);
            using (Pen borde = new Pen(Color.FromArgb(150, 150, 155), 1.2f * s))
            using (GraphicsPath p = Redondo(cuerpo, 3.5f * s))
                g.DrawPath(borde, p);

            Color c = carga ? Col.Verde : (pct <= 20 ? Col.Rojo : Color.White);
            float ins = 2 * s;
            float fw = Math.Max(0, (w - 2 * ins) * Math.Min(100, pct) / 100f);
            if (fw > 0.5f) Llenar(g, c, new RectangleF(x + ins, cy - h / 2 + ins, fw, h - 2 * ins), 1.8f * s);
            Llenar(g, Color.FromArgb(150, 150, 155), new RectangleF(x + w + 1 * s, cy - 2 * s, 1.8f * s, 4 * s), 0.9f * s);

            if (carga)
            {
                float mx = x + w / 2, k = s;
                PointF[] rayo = {
                    new PointF(mx + 1.0f * k, cy - 4.6f * k), new PointF(mx - 2.8f * k, cy + 0.6f * k),
                    new PointF(mx - 0.3f * k, cy + 0.6f * k), new PointF(mx - 1.0f * k, cy + 4.6f * k),
                    new PointF(mx + 2.8f * k, cy - 0.6f * k), new PointF(mx + 0.3f * k, cy - 0.6f * k) };
                using (Pen contorno = new Pen(Color.Black, 1.2f * s)) g.DrawPolygon(contorno, rayo);
                g.FillPolygon(Brushes.White, rayo);
            }
        }

        // --- Controles de música ---
        public static void Play(Graphics g, float cx, float cy, float t, Color c)
        {
            PointF[] p = { new PointF(cx - t * 0.32f, cy - t * 0.45f), new PointF(cx - t * 0.32f, cy + t * 0.45f), new PointF(cx + t * 0.48f, cy) };
            using (SolidBrush b = new SolidBrush(c)) g.FillPolygon(b, p);
        }

        public static void Pausa(Graphics g, float cx, float cy, float t, Color c)
        {
            float w = t * 0.27f, h = t * 0.9f, sep = t * 0.13f;
            Llenar(g, c, new RectangleF(cx - sep - w, cy - h / 2, w, h), t * 0.07f);
            Llenar(g, c, new RectangleF(cx + sep, cy - h / 2, w, h), t * 0.07f);
        }

        public static void Saltar(Graphics g, float cx, float cy, float t, Color c, bool adelante)
        {
            float w = t * 0.45f, h = t * 0.62f;
            using (SolidBrush b = new SolidBrush(c))
            {
                for (int i = 0; i < 2; i++)
                {
                    float x0 = adelante ? cx - w + i * w : cx + w - i * w;
                    float x1 = adelante ? x0 + w : x0 - w;
                    g.FillPolygon(b, new PointF[] { new PointF(x0, cy - h / 2), new PointF(x0, cy + h / 2), new PointF(x1, cy) });
                }
            }
        }

        public static void Nota(Graphics g, RectangleF r, Color c)
        {
            float w = r.Width;
            // La figura ocupa de 0,28 a 0,805 a lo ancho y de 0,185 a 0,76 a lo alto:
            // se corre para que su centro quede justo en el centro del cuadro
            float x0 = r.X - w * 0.0425f, y0 = r.Y + w * 0.0275f;
            using (SolidBrush b = new SolidBrush(c))
            using (Pen p = new Pen(c, w * 0.07f))
            {
                g.FillEllipse(b, x0 + w * 0.28f, y0 + w * 0.58f, w * 0.24f, w * 0.18f);
                g.FillEllipse(b, x0 + w * 0.56f, y0 + w * 0.52f, w * 0.24f, w * 0.18f);
                g.DrawLine(p, x0 + w * 0.49f, y0 + w * 0.66f, x0 + w * 0.49f, y0 + w * 0.28f);
                g.DrawLine(p, x0 + w * 0.77f, y0 + w * 0.6f, x0 + w * 0.77f, y0 + w * 0.22f);
                g.DrawLine(p, x0 + w * 0.49f, y0 + w * 0.28f, x0 + w * 0.77f, y0 + w * 0.22f);
            }
        }

        public static void Portada(Graphics g, RectangleF r, float rad, Bitmap img)
        {
            if (img == null)
            {
                Llenar(g, Color.FromArgb(58, 58, 60), r, rad);
                Nota(g, r, Color.FromArgb(150, 150, 155));
                return;
            }
            using (TextureBrush tb = new TextureBrush(img, WrapMode.Clamp))
            using (GraphicsPath p = Redondo(r, rad))
            {
                tb.ScaleTransform(r.Width / img.Width, r.Height / img.Height);
                tb.TranslateTransform(r.X, r.Y, MatrixOrder.Append);
                g.FillPath(tb, p);
            }
        }

        public static void Visualizador(Graphics g, RectangleF r, int n, Color c)
        {
            float paso = r.Width / n, w = paso * 0.58f;
            for (int i = 0; i < n; i++)
            {
                float a = Visual.Alt[(i * 5 + 3) % Visual.Alt.Length];
                float h = Math.Max(w, r.Height * Math.Min(1f, a));
                Llenar(g, c, new RectangleF(r.X + i * paso + (paso - w) / 2, r.Y + (r.Height - h) / 2, w, h), w / 2);
            }
        }

        // --- Volumen y brillo ---
        public static void Altavoz(Graphics g, float x, float cy, float t, float nivel, bool mudo, Color c, float s)
        {
            PointF[] cuerpo = {
                new PointF(x, cy - t * 0.17f), new PointF(x + t * 0.2f, cy - t * 0.17f), new PointF(x + t * 0.46f, cy - t * 0.4f),
                new PointF(x + t * 0.46f, cy + t * 0.4f), new PointF(x + t * 0.2f, cy + t * 0.17f), new PointF(x, cy + t * 0.17f) };
            using (SolidBrush b = new SolidBrush(c)) g.FillPolygon(b, cuerpo);
            using (Pen p = new Pen(c, 1.7f * s))
            {
                p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                float ax = x + t * 0.52f;
                if (mudo || nivel <= 0.001f)
                {
                    float d = t * 0.16f, mx = ax + t * 0.24f;
                    g.DrawLine(p, mx - d, cy - d, mx + d, cy + d);
                    g.DrawLine(p, mx - d, cy + d, mx + d, cy - d);
                    return;
                }
                int ondas = nivel > 0.66f ? 3 : (nivel > 0.33f ? 2 : 1);
                for (int i = 1; i <= ondas; i++)
                {
                    float r = t * (0.13f + 0.17f * i);
                    g.DrawArc(p, ax - r, cy - r, 2 * r, 2 * r, -50, 100);
                }
            }
        }

        public static void Sol(Graphics g, float cx, float cy, float t, Color c, float s)
        {
            float r = t * 0.2f;
            Circulo(g, c, cx, cy, r);
            using (Pen p = new Pen(c, Math.Max(1.4f * s, t * 0.09f)))
            {
                p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                for (int i = 0; i < 8; i++)
                {
                    double a = i * Math.PI / 4;
                    float c1 = (float)Math.Cos(a), s1 = (float)Math.Sin(a);
                    g.DrawLine(p, cx + c1 * r * 1.55f, cy + s1 * r * 1.55f, cx + c1 * r * 2.25f, cy + s1 * r * 2.25f);
                }
            }
        }

        // --- Clima ---
        static void Nube(Graphics g, float cx, float cy, float w, Color c)
        {
            float h = w * 0.55f;
            Llenar(g, c, new RectangleF(cx - w / 2, cy, w, h * 0.5f), h * 0.25f);
            Circulo(g, c, cx - w * 0.17f, cy + h * 0.08f, h * 0.32f);
            Circulo(g, c, cx + w * 0.1f, cy - h * 0.02f, h * 0.45f);
        }

        static void Luna(Graphics g, float cx, float cy, float r, Color fondo)
        {
            Circulo(g, Color.FromArgb(250, 228, 150), cx, cy, r);
            Circulo(g, fondo, cx + r * 0.5f, cy - r * 0.35f, r * 0.82f);
        }

        public static void IconoClima(Graphics g, int codigo, bool dia, float cx, float cy, float t, Color fondo, float s)
        {
            Color nube = Color.FromArgb(235, 235, 240), oscura = Color.FromArgb(150, 150, 158);
            switch (Clima.Tipo(codigo))
            {
                case 0:
                    if (dia) Sol(g, cx, cy, t, Col.Amarillo, s); else Luna(g, cx, cy, t * 0.36f, fondo);
                    break;
                case 1:
                    if (dia) Sol(g, cx - t * 0.14f, cy - t * 0.12f, t * 0.8f, Col.Amarillo, s);
                    else Luna(g, cx - t * 0.1f, cy - t * 0.12f, t * 0.28f, fondo);
                    Nube(g, cx + t * 0.08f, cy + t * 0.02f, t * 0.78f, nube);
                    break;
                case 2:
                    Nube(g, cx, cy - t * 0.1f, t, nube);
                    break;
                case 3:
                    using (Pen p = new Pen(oscura, t * 0.09f))
                    {
                        p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                        for (int i = 0; i < 3; i++)
                        {
                            float y = cy - t * 0.25f + i * t * 0.25f, d = i == 1 ? t * 0.05f : 0;
                            g.DrawLine(p, cx - t * 0.4f + d, y, cx + t * 0.4f - d, y);
                        }
                    }
                    break;
                case 4:
                case 5:
                case 6:
                    int tipo = Clima.Tipo(codigo);
                    Nube(g, cx, cy - t * 0.25f, t * 0.95f, tipo == 6 ? oscura : nube);
                    if (tipo == 4)
                        using (Pen p = new Pen(Color.FromArgb(100, 180, 255), t * 0.07f))
                        {
                            p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                            for (int i = -1; i <= 1; i++)
                                g.DrawLine(p, cx + i * t * 0.22f + t * 0.05f, cy + t * 0.15f, cx + i * t * 0.22f - t * 0.03f, cy + t * 0.36f);
                        }
                    else if (tipo == 5)
                        for (int i = -1; i <= 1; i++)
                            Circulo(g, Color.White, cx + i * t * 0.22f, cy + t * 0.25f + (i == 0 ? t * 0.08f : 0), t * 0.05f);
                    else
                        using (SolidBrush b = new SolidBrush(Col.Amarillo))
                            g.FillPolygon(b, new PointF[] {
                                new PointF(cx + t * 0.04f, cy + t * 0.05f), new PointF(cx - t * 0.12f, cy + t * 0.28f),
                                new PointF(cx, cy + t * 0.28f), new PointF(cx - t * 0.06f, cy + t * 0.46f),
                                new PointF(cx + t * 0.14f, cy + t * 0.2f), new PointF(cx + t * 0.02f, cy + t * 0.2f) });
                    break;
            }
        }
    }

    // =====================================================================
    //  Pintor de la Isla (compacta, avisos y panel abierto)
    // =====================================================================
    class Pintor
    {
        public readonly float s;
        public readonly Font fHora, fChica, fTitulo, fTexto, fPeq, fPeqB, fTemp, fCal, fCalB, fMini, fCrono;
        public RectangleF bPrev, bPlay, bNext, sVol, bMute, sBri, cClima, cCal, bBandeja, bSalida, sProg, bRed;
        public double ProgArrastre = -1; // mientras se arrastra la barra de la canción: segundo elegido
        // Pestañas: 0 = Inicio, 1 = Trabajo
        public int Pestana;
        public RectangleF segInicio, segTrabajo, segControl, bCrono, bStop, cProyecto, bRegistro;
        // Pestaña Control: 4 tarjetas (Wi-Fi, Bluetooth, Modo oscuro, Auto-ocultar) y 6 botones redondos
        public RectangleF[] tarjetas = new RectangleF[4], botones = new RectangleF[6];
        public Font fGlifo, fGlifoG;
        public RectangleF[] filas = new RectangleF[0];
        public List<Planos.Item> filasItems = new List<Planos.Item>();
        public PointF Raton = new PointF(-1, -1);

        public Pintor(float escala)
        {
            s = escala;
            fHora = F("Segoe UI", 14.5f, FontStyle.Bold);
            fChica = F("Segoe UI", 12.5f, FontStyle.Bold);
            fTitulo = F("Segoe UI", 15f, FontStyle.Bold);
            fTexto = F("Segoe UI", 13f, FontStyle.Regular);
            fPeq = F("Segoe UI", 11.5f, FontStyle.Regular);
            fPeqB = F("Segoe UI", 11.5f, FontStyle.Bold);
            fTemp = F("Segoe UI Light", 38f, FontStyle.Regular);
            fCal = F("Segoe UI", 10.5f, FontStyle.Regular);
            fCalB = F("Segoe UI", 10.5f, FontStyle.Bold);
            fMini = F("Segoe UI", 9.5f, FontStyle.Bold);
            fCrono = F("Segoe UI Light", 34f, FontStyle.Regular);
            fGlifo = Glifos(15f);
            fGlifoG = Glifos(17f);
        }

        Font Glifos(float px)
        {
            foreach (string n in new string[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" })
                try { using (FontFamily f = new FontFamily(n)) return new Font(f, px * s, FontStyle.Regular, GraphicsUnit.Pixel); } catch { }
            return F("Segoe UI", px, FontStyle.Regular);
        }

        Font F(string fam, float px, FontStyle st)
        {
            try { return new Font(new FontFamily(fam), px * s, st, GraphicsUnit.Pixel); }
            catch
            {
                try { return new Font(new FontFamily("Segoe UI"), px * s, st, GraphicsUnit.Pixel); }
                catch { return new Font(FontFamily.GenericSansSerif, px * s, st, GraphicsUnit.Pixel); }
            }
        }

        public static string Fecha()
        {
            string f = DateTime.Now.ToString("ddd d MMM", CultureInfo.CurrentCulture).Replace(".", "");
            return f.Length > 0 ? char.ToUpper(f[0]) + f.Substring(1) : f;
        }

        static string Tiempo(double seg)
        {
            int t = (int)Math.Max(0, seg);
            return t >= 3600 ? string.Format("{0}:{1:00}:{2:00}", t / 3600, (t / 60) % 60, t % 60)
                             : string.Format("{0}:{1:00}", t / 60, t % 60);
        }

        static string Grados(double t) { return ((int)Math.Round(t)).ToString() + "°"; }

        // ---------- Isla compacta (dentro de la barra) ----------
        public float AnchoCompacta(Graphics g)
        {
            bool hay; lock (E.L) hay = E.HayMusica;
            if (hay) return 236 * s;
            float w = D.Ancho(g, Fecha(), fChica);
            bool clima; double t; lock (E.L) { clima = E.HayClima; t = E.Temp; }
            if (clima) w += 22 * s + D.Ancho(g, Grados(t), fChica) + 6 * s;
            return Math.Max(130 * s, w + 36 * s);
        }

        public void Compacta(Graphics g, RectangleF r, Color fondo)
        {
            D.Llenar(g, fondo, r, r.Height / 2);
            bool hay, son, clima, dia; Bitmap img; string tit; Color col; double t; int cod;
            lock (E.L)
            {
                hay = E.HayMusica; son = E.Sonando; img = E.Portada; tit = E.Titulo; col = E.Color;
                clima = E.HayClima; t = E.Temp; cod = E.Codigo; dia = E.EsDia;
            }

            if (hay)
            {
                float lado = r.Height - 8 * s;
                RectangleF a = new RectangleF(r.X + 5 * s, r.Y + 4 * s, lado, lado);
                D.Portada(g, a, lado * 0.28f, img);
                RectangleF vis = new RectangleF(r.Right - 32 * s, r.Y + 6 * s, 22 * s, r.Height - 12 * s);
                D.Visualizador(g, vis, 4, son ? col : Col.GrisOsc);
                D.Texto(g, tit, fChica, Color.FromArgb(230, 230, 235),
                        new RectangleF(a.Right + 8 * s, r.Y, vis.X - a.Right - 14 * s, r.Height));
                return;
            }

            string fecha = Fecha();
            Color txt = Color.FromArgb(220, 220, 225);
            if (!clima) { D.Texto(g, fecha, fChica, txt, r, StringAlignment.Center, StringAlignment.Center); return; }

            string temp = Grados(t);
            float wt = D.Ancho(g, temp, fChica), wf = D.Ancho(g, fecha, fChica);
            float total = 22 * s + wt + 6 * s + wf;
            float x = r.X + (r.Width - total) / 2, cy = r.Y + r.Height / 2;
            D.IconoClima(g, cod, dia, x + 9 * s, cy, 16 * s, fondo, s);
            x += 20 * s;
            D.Texto(g, temp, fChica, Color.White, new RectangleF(x, r.Y, wt + 2, r.Height));
            x += wt + 6 * s;
            D.Texto(g, fecha, fChica, txt, new RectangleF(x, r.Y, wf + 2, r.Height));
        }

        // ---------- Notch compacto (estilo sin barra) ----------
        public float Oreja { get { return 9 * s; } }

        public static float RadioNotch(float h, float s) { return Math.Min(h * 0.42f, 30 * s); }

        public float AnchoNotch(Graphics g)
        {
            bool hay, clima; double t;
            lock (E.L) { hay = E.HayMusica; clima = E.HayClima; t = E.Temp; }
            if (hay) return 300 * s;
            float w = D.Ancho(g, DateTime.Now.ToString("H:mm"), fHora) + 26 * s;
            if (Crono.Activo) w += 16 * s + D.Ancho(g, Duracion(Crono.Transcurrido), fChica);
            else w += clima ? 24 * s + D.Ancho(g, Grados(t), fChica) : D.Ancho(g, Fecha(), fChica);
            w += 22 * s + 10 * s; // icono de red
            return Math.Max(190 * s, w + 30 * s);
        }

        // Icono de red centrado en el hueco entre la hora y lo de la derecha
        void Centrar(Graphics g, float izq, float der, float cy)
        {
            D.IconoRed(g, (izq + der) / 2f - 11 * s, cy, s);
        }

        public void CompactaNotch(Graphics g, RectangleF r)
        {
            D.LlenarNotch(g, E.ColorNotch(), r, RadioNotch(r.Height, s), Oreja);
            bool hay, son, clima, dia; Bitmap img; string tit; Color col; double t; int cod;
            lock (E.L)
            {
                hay = E.HayMusica; son = E.Sonando; img = E.Portada; tit = E.Titulo; col = E.Color;
                clima = E.HayClima; t = E.Temp; cod = E.Codigo; dia = E.EsDia;
            }
            float cy = r.Y + r.Height / 2;

            if (hay)
            {
                string h = DateTime.Now.ToString("H:mm");
                float wh = D.Ancho(g, h, fHora);
                D.Texto(g, h, fHora, Color.White, new RectangleF(r.X + 14 * s, r.Y, wh + 2, r.Height));
                float lado = r.Height - 11 * s;
                RectangleF a = new RectangleF(r.X + 14 * s + wh + 6 * s, cy - lado / 2, lado, lado);
                D.Portada(g, a, lado * 0.28f, img);
                RectangleF vis = new RectangleF(r.Right - 36 * s, cy - 8 * s, 22 * s, 16 * s);
                D.Visualizador(g, vis, 4, son ? col : Col.GrisOsc);
                D.Texto(g, tit, fChica, Color.FromArgb(230, 230, 235),
                        new RectangleF(a.Right + 9 * s, r.Y, vis.X - a.Right - 16 * s, r.Height));
                return;
            }

            // Hora a la izquierda; a la derecha el cronómetro si está corriendo, si no el clima (o la fecha)
            string hh = DateTime.Now.ToString("H:mm");
            D.Texto(g, hh, fHora, Color.White, new RectangleF(r.X + 16 * s, r.Y, r.Width / 2, r.Height));
            float finHora = r.X + 16 * s + D.Ancho(g, hh, fHora);
            if (Crono.Activo)
            {
                string d = Duracion(Crono.Transcurrido);
                float wd = D.Ancho(g, d, fChica);
                float x = r.Right - 14 * s - wd;
                D.Texto(g, d, fChica, Col.Verde, new RectangleF(x, r.Y, wd + 2, r.Height));
                D.Circulo(g, Col.Verde, x - 7 * s, cy, 3.5f * s);
                Centrar(g, finHora, x - 10.5f * s, cy);
            }
            else if (clima)
            {
                string temp = Grados(t);
                float wt = D.Ancho(g, temp, fChica);
                float x = r.Right - 14 * s - wt;
                D.Texto(g, temp, fChica, Color.White, new RectangleF(x, r.Y, wt + 2, r.Height));
                D.IconoClima(g, cod, dia, x - 11 * s, cy, 16 * s, Color.Black, s);
                Centrar(g, finHora, x - 19 * s, cy);
            }
            else
            {
                string f = Fecha();
                float wf = D.Ancho(g, f, fChica);
                D.Texto(g, f, fChica, Col.Gris, new RectangleF(r.X, r.Y, r.Width - 14 * s, r.Height),
                        StringAlignment.Far, StringAlignment.Center);
                Centrar(g, finHora, r.Right - 14 * s - wf, cy);
            }
        }

        // Fila de estado arriba del panel (en el estilo notch no hay barra que la muestre)
        void Cabecera(Graphics g, float x0, float y, float cw)
        {
            float h = 22 * s, cy = y + h / 2;
            bool clima, dia; double t; int cod;
            lock (E.L) { clima = E.HayClima; t = E.Temp; cod = E.Codigo; dia = E.EsDia; }
            float x = x0;
            string hora = DateTime.Now.ToString("H:mm");
            D.Texto(g, hora, fPeqB, Color.White, new RectangleF(x, y, 60 * s, h));
            x += D.Ancho(g, hora, fPeqB) + 8 * s;
            if (clima)
            {
                D.IconoClima(g, cod, dia, x + 8 * s, cy, 16 * s, Color.Black, s);
                x += 20 * s;
                string temp = Grados(t);
                D.Texto(g, temp, fPeqB, Color.White, new RectangleF(x, y, 60 * s, h));
                x += D.Ancho(g, temp, fPeqB) + 4 * s;
            }
            D.Texto(g, Fecha(), fPeq, Col.Gris, new RectangleF(x, y, 140 * s, h));

            float xr = x0 + cw;
            // Botón "iconos ocultos" (la flechita de la bandeja de Windows)
            bBandeja = new RectangleF(xr - 24 * s, cy - 11 * s, 24 * s, 22 * s);
            if (bBandeja.Contains(Raton)) D.Llenar(g, Color.FromArgb(60, 60, 64), bBandeja, 6 * s);
            using (Pen pc = new Pen(Color.White, 1.8f * s))
            {
                pc.StartCap = pc.EndCap = LineCap.Round;
                float mx = bBandeja.X + bBandeja.Width / 2;
                g.DrawLines(pc, new PointF[] { new PointF(mx - 5 * s, cy + 2.5f * s), new PointF(mx, cy - 2.5f * s), new PointF(mx + 5 * s, cy + 2.5f * s) });
            }
            xr -= 24 * s + 10 * s;
            if (E.Bateria >= 0)
            {
                xr -= 27 * s;
                D.Bateria(g, xr, cy, E.Bateria, E.Cargando, s);
                string b = E.Bateria + "%";
                float wb = D.Ancho(g, b, fPeqB);
                xr -= wb + 2 * s;
                D.Texto(g, b, fPeqB, E.Cargando ? Col.Verde : Color.White, new RectangleF(xr, y, wb + 2, h));
                xr -= 8 * s;
            }
            string sis = "CPU " + E.Cpu + "%   RAM " + E.Ram + "%";
            float ws = D.Ancho(g, sis, fPeq);
            D.Texto(g, sis, fPeq, Col.Gris, new RectangleF(xr - ws, y, ws + 2, h));
            // Icono de red: al hacer clic abre la Configuración rápida de Windows (Wi-Fi, Bluetooth, volumen…)
            float xRed = xr - ws - 10 * s - 22 * s;
            bRed = new RectangleF(xRed - 2 * s, cy - 11 * s, 26 * s, 22 * s); // el icono mide 22 px desde xRed
            if (bRed.Contains(Raton)) D.Llenar(g, Color.FromArgb(60, 60, 64), bRed, 6 * s);
            D.IconoRed(g, xRed, cy, s);
        }

        // ---------- Avisos cortos (volumen, canción nueva, cargando) ----------
        public const int AVISO_VOLUMEN = 0, AVISO_CANCION = 1, AVISO_CARGA = 2, AVISO_BRILLO = 3;

        public void Aviso(Graphics g, float W, float H, int tipo)
        {
            float p = 16 * s, cy = H / 2;
            if (tipo == AVISO_VOLUMEN || tipo == AVISO_BRILLO)
            {
                float v; bool mudo = false;
                if (tipo == AVISO_VOLUMEN) { v = Math.Max(0, E.Volumen); mudo = E.Silencio; if (mudo) v = 0; D.Altavoz(g, p + 2 * s, cy, 22 * s, v, mudo, Color.White, s); }
                else { v = Math.Max(0, Brillo.Valor) / 100f; D.Sol(g, p + 11 * s, cy, 22 * s, Color.White, s); }
                RectangleF pista = new RectangleF(p + 40 * s, cy - 3.5f * s, W - p * 2 - 40 * s - 48 * s, 7 * s);
                D.Llenar(g, Col.Pista, pista, pista.Height / 2);
                if (v > 0) D.Llenar(g, Color.White, new RectangleF(pista.X, pista.Y, Math.Max(pista.Height, pista.Width * v), pista.Height), pista.Height / 2);
                D.Texto(g, (int)Math.Round(v * 100) + "%", fTexto, Col.Gris, new RectangleF(pista.Right, 0, W - p - pista.Right, H), StringAlignment.Far, StringAlignment.Center);
            }
            else if (tipo == AVISO_CANCION)
            {
                Bitmap img; string tit, art; Color col; bool son;
                lock (E.L) { img = E.Portada; tit = E.Titulo; art = E.Artista; col = E.Color; son = E.Sonando; }
                float lado = H - 18 * s;
                RectangleF a = new RectangleF(p - 4 * s, (H - lado) / 2, lado, lado);
                D.Portada(g, a, 9 * s, img);
                RectangleF vis = new RectangleF(W - p - 28 * s, cy - 10 * s, 28 * s, 20 * s);
                D.Visualizador(g, vis, 5, son ? col : Col.GrisOsc);
                float tx = a.Right + 12 * s, tw = vis.X - 10 * s - tx;
                D.Texto(g, tit, fTitulo, Color.White, new RectangleF(tx, cy - 19 * s, tw, 20 * s));
                D.Texto(g, art, fTexto, Col.Gris, new RectangleF(tx, cy + 1 * s, tw, 18 * s));
            }
            else if (tipo == AVISO_CARGA)
            {
                D.Texto(g, "Cargando", fTitulo, Color.White, new RectangleF(p + 4 * s, 0, W / 2, H));
                string pct = Math.Max(0, E.Bateria) + "%";
                float wp = D.Ancho(g, pct, fTitulo);
                float bx = W - p - 28 * s;
                D.Texto(g, pct, fTitulo, Col.Verde, new RectangleF(bx - 6 * s - wp, 0, wp + 4, H));
                D.Bateria(g, bx, cy, E.Bateria, true, s);
            }
        }

        // ---------- Panel abierto ----------
        public float AltoAbierto()
        {
            float arriba = 18 + (E.Notch ? 32 : 0) + 42;
            if (Pestana == 1)
            {
                int n = Math.Max(1, Planos.Lista(6).Count);
                return (arriba + 104 + 12 + 34 + n * 34 + 10 + 18) * s;
            }
            if (Pestana == 2) return (arriba + 56 + 10 + 56 + 16 + 46 + 18 + 30 + (Brillo.Soportado ? 40 : 0) + 18) * s;
            return (arriba + 64 + 12 + 22 + 34 + 10 + 30 + 10 + (Brillo.Soportado ? 40 : 0) + 4 + 150 + 18) * s;
        }

        public static string Duracion(double seg)
        {
            int t = (int)Math.Max(0, seg);
            return string.Format("{0}:{1:00}:{2:00}", t / 3600, (t / 60) % 60, t % 60);
        }

        static string Horas(double seg)
        {
            int m = (int)Math.Round(Math.Max(0, seg) / 60);
            if (m < 60) return m + " min";
            return (m / 60) + " h " + (m % 60).ToString("00") + " min";
        }

        void Segmento(Graphics g, float x0, float y, float cw)
        {
            float h = 30 * s, m = cw / 3;
            D.Llenar(g, Col.Pista, new RectangleF(x0, y, cw, h), h / 2);
            segInicio = new RectangleF(x0, y, m, h);
            segControl = new RectangleF(x0 + m, y, m, h);
            segTrabajo = new RectangleF(x0 + 2 * m, y, m, h);
            RectangleF sel = Pestana == 0 ? segInicio : Pestana == 2 ? segControl : segTrabajo;
            sel.Inflate(-2.5f * s, -2.5f * s);
            D.Llenar(g, Color.FromArgb(92, 92, 96), sel, sel.Height / 2);
            D.Texto(g, "Inicio", fPeqB, Pestana == 0 ? Color.White : Col.Gris, segInicio, StringAlignment.Center, StringAlignment.Center);
            D.Texto(g, "Control", fPeqB, Pestana == 2 ? Color.White : Col.Gris, segControl, StringAlignment.Center, StringAlignment.Center);
            D.Texto(g, "Trabajo", fPeqB, Pestana == 1 ? Color.White : Col.Gris, segTrabajo, StringAlignment.Center, StringAlignment.Center);
            if (Crono.Activo)
            {
                float wt = D.Ancho(g, "Trabajo", fPeqB);
                D.Circulo(g, Col.Verde, segTrabajo.X + m / 2 - wt / 2 - 6 * s, y + h / 2, 3 * s);
            }
        }

        // ---------- Pestaña Control (estilo Centro de control del iPhone) ----------
        public static readonly Color Azul = Color.FromArgb(10, 132, 255), Morado = Color.FromArgb(94, 92, 230),
                                     Naranja = Color.FromArgb(255, 159, 10), Apagado = Color.FromArgb(72, 72, 76);

        public static bool ModoOscuro()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    return k != null && Convert.ToInt32(k.GetValue("AppsUseLightTheme", 1)) == 0;
            }
            catch { return false; }
        }

        void Control(Graphics g, float x0, float y, float cw)
        {
            // Que los botones de la pestaña Inicio no respondan aquí
            bPrev = bPlay = bNext = sBri = cClima = cCal = RectangleF.Empty;

            float gap = 10 * s, tw = (cw - gap) / 2, th = 56 * s;
            for (int i = 0; i < 4; i++)
                tarjetas[i] = new RectangleF(x0 + (i % 2) * (tw + gap), y + (i / 2) * (th + gap), tw, th);

            string wifiSub = E.Red == 2 ? "Conectado" : E.Red == 1 ? "Por cable" : "Sin conexión";
            Tarjeta(g, tarjetas[0], E.Red == 1 ? "\uE839" : "\uE701", Azul, E.Red != 0, E.Red == 1 ? "Ethernet" : "Wi-Fi", wifiSub);
            Tarjeta(g, tarjetas[1], "\uE702", Azul, true, "Bluetooth", "Ajustes");
            bool oscuro = ModoOscuro();
            Tarjeta(g, tarjetas[2], "\uE708", Morado, oscuro, "Modo oscuro", oscuro ? "Activado" : "Desactivado");
            bool auto = E.NotchAuto;
            Tarjeta(g, tarjetas[3], "\uE898", Naranja, auto, "Auto-ocultar", auto ? "Activado" : "Desactivado");
            y += 2 * th + gap + 16 * s;

            // Botones redondos: captura, archivos, calculadora, notificaciones, configuración, bloquear
            string[] glifos = { "\uE7A8", "\uE8B7", "\uE8EF", "\uEA8F", "\uE713", "\uE72E" };
            float d = 46 * s, sep = (cw - 6 * d) / 5;
            for (int i = 0; i < 6; i++)
            {
                botones[i] = new RectangleF(x0 + i * (d + sep), y, d, d);
                bool enc = botones[i].Contains(Raton);
                using (SolidBrush b = new SolidBrush(enc ? Color.FromArgb(70, 70, 74) : Col.Tarjeta))
                    g.FillEllipse(b, botones[i]);
                GlifoCentrado(g, glifos[i], fGlifoG, Color.White, botones[i]);
            }
            y += d + 18 * s;

            // Volumen: el mismo control que en Inicio (clic silencia, arrastrar, clic derecho = menú de sonido)
            sVol = Deslizador(g, x0, y, cw, true);
            // Brillo: solo si el equipo lo permite (laptops y monitores con DDC/CI); si no, no aparece
            if (Brillo.Soportado) sBri = Deslizador(g, x0, y + 40 * s, cw, false);
        }

        void Tarjeta(Graphics g, RectangleF r, string glifo, Color color, bool activo, string titulo, string sub)
        {
            bool enc = r.Contains(Raton);
            // Fondo de la tarjeta con un borde de luz muy fino (efecto vidrio)
            D.Llenar(g, enc ? Color.FromArgb(50, 50, 55) : Col.Tarjeta, r, r.Height / 2);
            using (GraphicsPath borde = D.Redondo(new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), r.Height / 2))
            using (Pen p = new Pen(Color.FromArgb(enc ? 26 : 16, 255, 255, 255), 1))
                g.DrawPath(p, borde);

            // Círculo a la izquierda, concéntrico con el borde redondeado de la tarjeta
            // (mismo margen a la izquierda, arriba y abajo)
            float dc = 36 * s, sepT = 11 * s;
            float m = (r.Height - dc) / 2;
            RectangleF c = new RectangleF((float)Math.Round(r.X + m), (float)Math.Round(r.Y + m), dc, dc);

            if (activo)
            {
                // Círculo con degradado suave (más claro arriba) y un halo tenue
                using (SolidBrush halo = new SolidBrush(Color.FromArgb(40, color)))
                    g.FillEllipse(halo, RectangleF.Inflate(c, 2.5f * s, 2.5f * s));
                using (LinearGradientBrush b = new LinearGradientBrush(c, Aclarar(color, 38), color, 90f))
                    g.FillEllipse(b, c);
            }
            else
            {
                using (SolidBrush b = new SolidBrush(Apagado)) g.FillEllipse(b, c);
                using (Pen p = new Pen(Color.FromArgb(22, 255, 255, 255), 1)) g.DrawEllipse(p, c.X + 0.5f, c.Y + 0.5f, c.Width - 1, c.Height - 1);
            }
            GlifoCentrado(g, glifo, fGlifo, activo ? Color.White : Color.FromArgb(220, 220, 225), c);

            float tx = c.Right + sepT, tw = Math.Max(10, r.Right - tx - 14 * s);
            float altoT = 18 * s, altoS = 16 * s, top = r.Y + (r.Height - (altoT + altoS)) / 2;
            D.Texto(g, titulo, fPeqB, Color.White, new RectangleF(tx, top, tw, altoT));
            D.Texto(g, sub, fPeq, activo ? Color.FromArgb(185, 185, 192) : Col.Gris, new RectangleF(tx, top + altoT, tw, altoS));
        }

        static Color Aclarar(Color c, int n)
        {
            return Color.FromArgb(c.A, Math.Min(255, c.R + n), Math.Min(255, c.G + n), Math.Min(255, c.B + n));
        }

        // Dibuja un icono de la fuente de símbolos centrado de verdad (según su forma, no su caja de texto)
        static void GlifoCentrado(Graphics g, string glifo, Font f, Color color, RectangleF caja)
        {
            try
            {
                using (GraphicsPath gp = new GraphicsPath())
                {
                    float em = f.SizeInPoints * g.DpiY / 72f;
                    if (f.Unit == GraphicsUnit.Pixel) em = f.Size;
                    gp.AddString(glifo, f.FontFamily, (int)f.Style, em, PointF.Empty, StringFormat.GenericTypographic);
                    RectangleF b = gp.GetBounds();
                    if (b.Width <= 0 || b.Height <= 0) throw new Exception();
                    using (Matrix m = new Matrix())
                    {
                        m.Translate((float)Math.Round(caja.X + (caja.Width - b.Width) / 2 - b.X, 1), (float)Math.Round(caja.Y + (caja.Height - b.Height) / 2 - b.Y, 1));
                        gp.Transform(m);
                    }
                    using (SolidBrush br = new SolidBrush(color)) g.FillPath(br, gp);
                }
            }
            catch { D.Texto(g, glifo, f, color, caja, StringAlignment.Center, StringAlignment.Center); }
        }

        void Trabajo(Graphics g, float x0, float y, float cw)
        {
            float p = 16 * s;

            // --- Cronómetro del proyecto ---
            RectangleF card = new RectangleF(x0, y, cw, 104 * s);
            D.Llenar(g, Col.Tarjeta, card, 18 * s);
            bool hayProyecto = Crono.Proyecto.Length > 0;
            string nombre = hayProyecto ? Crono.Proyecto : "Elige un proyecto";
            float wn = Math.Min(D.Ancho(g, nombre, fTitulo), cw - 2 * p - 120 * s);
            cProyecto = new RectangleF(card.X + p - 6 * s, card.Y + 6 * s, wn + 34 * s, 28 * s);
            if (cProyecto.Contains(Raton)) D.Llenar(g, Color.FromArgb(44, 44, 46), cProyecto, 8 * s);
            D.Texto(g, nombre, fTitulo, hayProyecto ? Color.White : Col.Naranja, new RectangleF(card.X + p, card.Y + 9 * s, wn + 2, 22 * s));
            float fx = card.X + p + wn + 12 * s, fy = card.Y + 20 * s;
            using (SolidBrush b = new SolidBrush(Col.Gris))
                g.FillPolygon(b, new PointF[] { new PointF(fx - 4.5f * s, fy - 2 * s), new PointF(fx + 4.5f * s, fy - 2 * s), new PointF(fx, fy + 3 * s) });

            bRegistro = new RectangleF(card.Right - p - 96 * s, card.Y + 9 * s, 96 * s, 22 * s);
            D.Texto(g, "Ver registro", fPeq, bRegistro.Contains(Raton) ? Color.White : Col.Gris, bRegistro, StringAlignment.Far, StringAlignment.Center);

            D.Texto(g, Duracion(Crono.Transcurrido), fCrono, Crono.Activo ? Color.White : Col.Gris,
                    new RectangleF(card.X + p - 3 * s, card.Y + 32 * s, cw - 2 * p - 100 * s, 46 * s));

            float by = card.Y + 58 * s;
            float cx1 = card.Right - p - 64 * s, cx2 = card.Right - p - 18 * s;
            bCrono = new RectangleF(cx1 - 21 * s, by - 21 * s, 42 * s, 42 * s);
            bStop = new RectangleF(cx2 - 18 * s, by - 18 * s, 36 * s, 36 * s);
            D.Circulo(g, Crono.Activo ? Col.Naranja : Col.Verde, cx1, by, 21 * s);
            if (Crono.Activo) D.Pausa(g, cx1, by, 17 * s, Color.White); else D.Play(g, cx1 + 1.5f * s, by, 17 * s, Color.White);
            D.Circulo(g, Color.FromArgb(58, 58, 60), cx2, by, 18 * s);
            D.Llenar(g, Color.White, new RectangleF(cx2 - 5.5f * s, by - 5.5f * s, 11 * s, 11 * s), 2 * s);

            string pie = hayProyecto
                ? "Hoy " + Horas(Crono.HoySeg + Crono.SegmentoActual) + "   ·   Esta semana " + Horas(Crono.SemanaSeg + Crono.SegmentoActual)
                : "Toca el nombre para crear o elegir un proyecto";
            D.Texto(g, pie, fPeq, Col.Gris, new RectangleF(card.X + p, card.Bottom - 24 * s, cw - 2 * p, 16 * s));
            y += 104 * s + 12 * s;

            // --- Archivos recientes ---
            List<Planos.Item> l = Planos.Lista(6);
            int n = Math.Max(1, l.Count);
            RectangleF c2 = new RectangleF(x0, y, cw, (34 + n * 34 + 10) * s);
            D.Llenar(g, Col.Tarjeta, c2, 18 * s);
            D.Texto(g, "ARCHIVOS RECIENTES", fPeqB, Col.GrisOsc, new RectangleF(c2.X + p, c2.Y + 10 * s, cw - 2 * p, 16 * s));
            filas = new RectangleF[l.Count];
            filasItems = l;
            if (l.Count == 0)
                D.Texto(g, Planos.Buscando ? "Buscando…" : "Aún no hay documentos recientes",
                        fTexto, Col.Gris, new RectangleF(c2.X + p, c2.Y + 34 * s, cw - 2 * p, 34 * s));
            for (int i = 0; i < l.Count; i++)
            {
                Planos.Item it = l[i];
                RectangleF f = new RectangleF(c2.X + 6 * s, c2.Y + (34 + i * 34) * s, cw - 12 * s, 34 * s);
                filas[i] = f;
                if (f.Contains(Raton)) D.Llenar(g, Color.FromArgb(44, 44, 46), f, 10 * s);
                RectangleF b = new RectangleF(f.X + 10 * s, f.Y + 6 * s, 36 * s, 22 * s);
                D.Llenar(g, Planos.ColorTipo(it.Ext), b, 6 * s);
                string et = it.Ext.TrimStart('.').ToUpperInvariant();
                if (et.Length > 4) et = et.Substring(0, 4);
                D.Texto(g, et, fMini, Color.White, b, StringAlignment.Center, StringAlignment.Center);
                D.Texto(g, Path.GetFileNameWithoutExtension(it.Nombre), fTexto, Color.White,
                        new RectangleF(b.Right + 10 * s, f.Y, f.Right - b.Right - 10 * s - 86 * s, f.Height));
                D.Texto(g, Planos.Hace(it.Fecha), fPeq, Col.GrisOsc, new RectangleF(f.Right - 86 * s, f.Y, 76 * s, f.Height),
                        StringAlignment.Far, StringAlignment.Center);
            }
        }

        public void Abierto(Graphics g, float W, float H)
        {
            float P = 18 * s, x0 = P, cw = W - 2 * P, y = P;
            bSalida = RectangleF.Empty; // solo existe en las pestañas que muestran el volumen
            if (E.Notch) { Cabecera(g, x0, y - 6 * s, cw); y += 32 * s; }
            Segmento(g, x0, y, cw);
            y += 42 * s;
            if (Pestana == 1) { Trabajo(g, x0, y, cw); return; }
            if (Pestana == 2) { Control(g, x0, y, cw); return; }
            Bitmap img; string tit, art, app; bool hay, son, ok; Color col; double dur;
            lock (E.L) { img = E.Portada; tit = E.Titulo; art = E.Artista; app = E.App; hay = E.HayMusica; son = E.Sonando; col = E.Color; dur = E.Dur; ok = E.MediosOk; }
            double pos = E.PosActual();

            // --- Música ---
            RectangleF ra = new RectangleF(x0, y, 64 * s, 64 * s);
            D.Portada(g, ra, 13 * s, hay ? img : null);
            float tx = ra.Right + 14 * s;
            RectangleF vis = new RectangleF(x0 + cw - 40 * s, y + 10 * s, 40 * s, 26 * s);
            float tw = vis.X - 10 * s - tx;
            if (hay)
            {
                D.Texto(g, tit, fTitulo, Color.White, new RectangleF(tx, y + 3 * s, tw, 22 * s));
                D.Texto(g, art, fTexto, Col.Gris, new RectangleF(tx, y + 25 * s, tw, 20 * s));
                D.Texto(g, Medios.NombreApp(app), fPeq, Col.GrisOsc, new RectangleF(tx, y + 45 * s, tw, 17 * s));
                D.Visualizador(g, vis, 6, son ? col : Col.GrisOsc);
            }
            else
            {
                D.Texto(g, "Nada reproduciéndose", fTitulo, Color.White, new RectangleF(tx, y + 12 * s, cw - (tx - x0), 22 * s));
                D.Texto(g, ok ? "Pon música en Spotify, YouTube…" : "Los botones controlan tu música",
                        fTexto, Col.Gris, new RectangleF(tx, y + 34 * s, cw - (tx - x0), 20 * s));
            }
            y += 64 * s + 12 * s;

            // Barra de la canción: clic o arrastre para ir a otro momento (se engrosa al señalarla, como en iOS)
            sProg = (hay && dur > 0) ? new RectangleF(x0, y - 8 * s, cw, 21 * s) : RectangleF.Empty;
            bool activa = !sProg.IsEmpty && (sProg.Contains(Raton) || ProgArrastre >= 0);
            if (ProgArrastre >= 0) pos = Math.Min(dur, ProgArrastre);
            float gp = activa ? 8 * s : 5 * s, yp = y + 2.5f * s - gp / 2;
            RectangleF prog = new RectangleF(x0, yp, cw, gp);
            D.Llenar(g, Col.Pista, prog, gp / 2);
            if (hay && dur > 0)
            {
                float f = (float)Math.Min(1, pos / dur);
                D.Llenar(g, son ? col : Color.FromArgb(200, 200, 205), new RectangleF(x0, yp, Math.Max(gp, cw * f), gp), gp / 2);
                if (activa) D.Circulo(g, Color.White, x0 + cw * f, yp + gp / 2, 6.5f * s);
                D.Texto(g, Tiempo(pos), fPeq, Col.GrisOsc, new RectangleF(x0, y + 7 * s, 80 * s, 15 * s), StringAlignment.Near, StringAlignment.Near);
                D.Texto(g, "-" + Tiempo(dur - pos), fPeq, Col.GrisOsc, new RectangleF(x0 + cw - 80 * s, y + 7 * s, 80 * s, 15 * s), StringAlignment.Far, StringAlignment.Near);
            }
            y += 22 * s;

            float cx = x0 + cw / 2, cy = y + 16 * s, sep = 74 * s;
            bPrev = new RectangleF(cx - sep - 22 * s, cy - 17 * s, 44 * s, 34 * s);
            bPlay = new RectangleF(cx - 22 * s, cy - 17 * s, 44 * s, 34 * s);
            bNext = new RectangleF(cx + sep - 22 * s, cy - 17 * s, 44 * s, 34 * s);
            D.Saltar(g, cx - sep, cy, 26 * s, Color.White, false);
            if (son) D.Pausa(g, cx, cy, 26 * s, Color.White); else D.Play(g, cx, cy, 26 * s, Color.White);
            D.Saltar(g, cx + sep, cy, 26 * s, Color.White, true);
            y += 34 * s + 10 * s;

            // --- Volumen y brillo ---
            sVol = Deslizador(g, x0, y, cw, true);
            y += 40 * s;
            if (Brillo.Soportado) { sBri = Deslizador(g, x0, y, cw, false); y += 40 * s; }
            else sBri = RectangleF.Empty;
            y += 4 * s;

            // --- Clima y calendario ---
            float ancho = (cw - 12 * s) / 2;
            cClima = new RectangleF(x0, y, ancho, 150 * s);
            cCal = new RectangleF(x0 + ancho + 12 * s, y, ancho, 150 * s);
            TarjetaClima(g, cClima);
            TarjetaCalendario(g, cCal);
        }

        RectangleF Deslizador(Graphics g, float x0, float y, float cw, bool volumen)
        {
            float h = 30 * s, cy = y + h / 2;
            float v; bool mudo = false;
            if (volumen)
            {
                v = Math.Max(0, E.Volumen); mudo = E.Silencio;
                bMute = new RectangleF(x0, y, 32 * s, h);
                D.Altavoz(g, x0 + 3 * s, cy, 21 * s, mudo ? 0 : v, mudo, Color.White, s);
                if (mudo) v = 0;
            }
            else
            {
                v = Math.Max(0, Brillo.Valor) / 100f;
                D.Sol(g, x0 + 13 * s, cy, 21 * s, Color.White, s);
            }
            // a la derecha queda el porcentaje y el botón de salida de audio (en el brillo, el mismo hueco, para que se alineen)
            float boton = 30 * s, porc = 46 * s;
            RectangleF pista = new RectangleF(x0 + 38 * s, y + 3 * s, cw - 38 * s - porc - boton - 6 * s, h - 6 * s);
            D.Llenar(g, Col.Pista, pista, pista.Height / 2);
            if (v > 0) D.Llenar(g, Color.White, new RectangleF(pista.X, pista.Y, Math.Max(pista.Height, pista.Width * v), pista.Height), pista.Height / 2);
            string txt = (volumen && E.Volumen < 0) ? "--" : (int)Math.Round(v * 100) + "%";
            D.Texto(g, txt, fTexto, Col.Gris, new RectangleF(pista.Right, y, porc, h), StringAlignment.Far, StringAlignment.Center);
            if (volumen)
            {
                // Botón "Seleccionar una salida de sonido" (como en la Configuración rápida de Windows)
                bSalida = new RectangleF(x0 + cw - boton, y, boton, h);
                if (bSalida.Contains(Raton)) D.Llenar(g, Color.FromArgb(60, 60, 64), bSalida, 8 * s);
                GlifoCentrado(g, "\uE7F5", fGlifo, Color.White, bSalida);
            }
            return pista;
        }

        void TarjetaClima(Graphics g, RectangleF r)
        {
            D.Llenar(g, Col.Tarjeta, r, 18 * s);
            float p = 14 * s;
            bool hay, dia; string ciudad, err; double t, mx, mn; int cod;
            lock (E.L) { hay = E.HayClima; ciudad = E.Ciudad; err = E.ClimaError; t = E.Temp; mx = E.Max; mn = E.Min; cod = E.Codigo; dia = E.EsDia; }

            D.Texto(g, string.IsNullOrEmpty(ciudad) ? "Clima" : ciudad, fPeqB, Color.White,
                    new RectangleF(r.X + p, r.Y + p - 2 * s, r.Width - 2 * p, 16 * s));
            if (!hay)
            {
                D.Texto(g, string.IsNullOrEmpty(err) ? "Cargando…" : err, fTexto, Col.Gris,
                        new RectangleF(r.X + p, r.Y + 40 * s, r.Width - 2 * p, 40 * s), StringAlignment.Near, StringAlignment.Near);
                D.Texto(g, "Clic para reintentar", fPeq, Col.GrisOsc, new RectangleF(r.X + p, r.Bottom - 28 * s, r.Width - 2 * p, 16 * s));
                return;
            }
            D.Texto(g, Grados(t), fTemp, Color.White, new RectangleF(r.X + p - 3 * s, r.Y + 22 * s, r.Width, 52 * s));
            D.IconoClima(g, cod, dia, r.Right - p - 18 * s, r.Y + 52 * s, 36 * s, Col.Tarjeta, s);
            D.Texto(g, Clima.Descripcion(cod), fPeq, Color.White, new RectangleF(r.X + p, r.Bottom - 46 * s, r.Width - 2 * p, 17 * s));
            D.Texto(g, "Máx " + Grados(mx) + "  Mín " + Grados(mn), fPeq, Col.Gris, new RectangleF(r.X + p, r.Bottom - 28 * s, r.Width - 2 * p, 17 * s));
        }

        void TarjetaCalendario(Graphics g, RectangleF r)
        {
            D.Llenar(g, Col.Tarjeta, r, 18 * s);
            DateTime hoy = DateTime.Today;
            CultureInfo ci = CultureInfo.CurrentCulture;
            float p = 14 * s;
            D.Texto(g, ci.DateTimeFormat.GetMonthName(hoy.Month).ToUpper(ci) + "  " + hoy.Year, fPeqB, Col.Rojo,
                    new RectangleF(r.X + p, r.Y + p - 2 * s, r.Width - 2 * p, 16 * s));

            string[] dias = { "L", "M", "X", "J", "V", "S", "D" };
            float gx = r.X + 8 * s, celda = (r.Width - 16 * s) / 7, gy = r.Y + 34 * s;
            for (int i = 0; i < 7; i++)
                D.Texto(g, dias[i], fCalB, Col.GrisOsc, new RectangleF(gx + i * celda, gy, celda, 14 * s), StringAlignment.Center, StringAlignment.Center);
            gy += 16 * s;

            DateTime primero = new DateTime(hoy.Year, hoy.Month, 1);
            int desfase = ((int)primero.DayOfWeek + 6) % 7; // lunes primero
            int total = DateTime.DaysInMonth(hoy.Year, hoy.Month);
            int filas = (desfase + total + 6) / 7;
            float fila = (r.Bottom - 8 * s - gy) / filas;
            for (int d = 1; d <= total; d++)
            {
                int idx = desfase + d - 1, c = idx % 7, f = idx / 7;
                RectangleF celdaR = new RectangleF(gx + c * celda, gy + f * fila, celda, fila);
                if (d == hoy.Day)
                {
                    float rad = Math.Min(celda, fila) / 2 - 0.5f * s;
                    D.Circulo(g, Col.Rojo, celdaR.X + celda / 2, celdaR.Y + fila / 2, rad);
                    D.Texto(g, d.ToString(), fCalB, Color.White, celdaR, StringAlignment.Center, StringAlignment.Center);
                }
                else
                    D.Texto(g, d.ToString(), fCal, c >= 5 ? Col.Gris : Color.White, celdaR, StringAlignment.Center, StringAlignment.Center);
            }
        }
    }

#if !PREVIEW
    // =====================================================================
    //  Ventana de la Isla Dinámica (transparencia real con bordes suaves)
    // =====================================================================
    class Isla : Form
    {
        [StructLayout(LayoutKind.Sequential)] struct PUNTO { public int x, y; }
        [StructLayout(LayoutKind.Sequential)] struct TAM { public int cx, cy; }
        [StructLayout(LayoutKind.Sequential)] struct MEZCLA { public byte op, flags, alfa, formato; }

        [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref PUNTO pos, ref TAM tam, IntPtr hdcSrc, ref PUNTO src, int key, ref MEZCLA blend, int flags);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);

        [DllImport("dwmapi.dll")] static extern int DwmFlush();
        [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint p);
        [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint p);

        public enum Modo { Oculto, Aviso, Abierto }

        // Animación por tiempo real (no por tics) y contenido en caché durante el movimiento
        readonly Stopwatch reloj = Stopwatch.StartNew();
        double ultimoPaso;
        bool relojFino, moviendo;
        Bitmap cache; float cacheW, cacheH;

        readonly Barra barra;
        Pintor pin;
        float s;
        readonly System.Windows.Forms.Timer anim;
        Modo modo = Modo.Oculto;
        int tipoAviso;
        DateTime finAviso, ultimoDentro;
        float x, y, w, h, vx, vy, vw, vh;
        int arrastre; // 1 volumen, 2 brillo
        int desplazamiento; // ancho de la orejita del notch

        public Isla(Barra b, Pintor p)
        {
            barra = b; pin = p; s = p.s;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            Text = "Isla";
            anim = new System.Windows.Forms.Timer();
            anim.Interval = 15;
            anim.Tick += Paso;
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

        // Nuevo tamaño del notch: se usa la misma ventana (cerrarla y crear otra hacía que se cerrara el menú)
        public void CambiarEscala(Pintor p)
        {
            pin = p; s = p.s;
            if (cache != null) { cache.Dispose(); cache = null; }
            RectangleF t = Objetivo();
            x = t.X; y = t.Y; w = t.Width; h = t.Height; vx = vy = vw = vh = 0; // salta directo al nuevo tamaño
            if (modo != Modo.Oculto) RenderCache();
            if (Visible || E.Notch) Pintar();
        }

        public Modo ModoActual { get { return modo; } }
        public bool Arrastrando { get { return arrastre != 0; } }

        RectangleF Objetivo()
        {
            Rectangle c = barra.IslaPantalla;
            float centro = c.X + c.Width / 2f, ancho, alto;
            if (modo == Modo.Abierto) { ancho = 460 * s; alto = pin.AltoAbierto(); }
            else if (modo == Modo.Aviso) { ancho = 350 * s; alto = 60 * s; }
            else if (E.Notch && Escondida) return new RectangleF(c.X, c.Y - c.Height - 6 * s, c.Width, c.Height); // fuera de pantalla, arriba
            else return new RectangleF(c.X, c.Y, c.Width, c.Height);
            return new RectangleF(centro - ancho / 2, c.Y, ancho, alto);
        }

        // ---------- Auto-ocultar (solo el notch) ----------
        public bool Escondida { get; private set; }

        public void Esconder(bool esconder)
        {
            if (Escondida == esconder) return;
            Escondida = esconder;
            if (modo != Modo.Oculto || !Visible) return;
            // se desliza con el mismo resorte que el resto de animaciones
            ultimoPaso = reloj.Elapsed.TotalSeconds;
            moviendo = true; RelojFino(true); anim.Interval = 1; anim.Start();
        }

        void Cambiar(Modo m)
        {
            if (m != Modo.Oculto && !Visible)
            {
                Rectangle c = barra.IslaPantalla;
                x = c.X; y = c.Y; w = c.Width; h = c.Height; vx = vy = vw = vh = 0;
                modo = m;
                Pintar();
                Show();
            }
            modo = m;
            ultimoDentro = DateTime.Now;
            if (m != Modo.Oculto) RenderCache();
            ultimoPaso = reloj.Elapsed.TotalSeconds;
            moviendo = true;
            RelojFino(true);
            anim.Interval = 1;
            anim.Start();
            Pintar();
        }

        void RelojFino(bool on)
        {
            if (on == relojFino) return;
            relojFino = on;
            try { if (on) timeBeginPeriod(1); else timeEndPeriod(1); } catch { }
        }

        // Dibuja el contenido al tamaño final; durante la animación solo se escala esta imagen
        // Con el fondo negro el notch es opaco y el texto se puede dibujar con ClearType.
        // Con los fondos mate (semitransparentes) ClearType deja bordes de colores, así que se usa el suavizado normal
        static bool Nitido { get { return E.NotchFondo == 0; } }

        void RenderCache()
        {
            RectangleF t = Objetivo();
            int cw = Math.Max(2, (int)Math.Ceiling(t.Width)), ch = Math.Max(2, (int)Math.Ceiling(t.Height));
            if (cache == null || cache.Width != cw || cache.Height != ch)
            {
                if (cache != null) cache.Dispose();
                cache = new Bitmap(cw, ch, PixelFormat.Format32bppPArgb);
            }
            using (Graphics g = Graphics.FromImage(cache))
            {
                Preparar(g);
                if (Nitido)
                {
                    // Fondo negro sólido: así el texto puede usar ClearType (nítido, como el de Windows)
                    g.Clear(Color.Black);
                    g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                }
                else g.Clear(Color.Transparent);
                Contenido(g, t.Width, t.Height);
                AplicarPresion(g, cache);
            }
            cacheW = t.Width; cacheH = t.Height;
        }

        public void Abrir() { if (modo != Modo.Abierto) Cambiar(Modo.Abierto); }
        public void Alternar() { Cambiar(modo == Modo.Abierto ? Modo.Oculto : Modo.Abierto); }
        public void Cerrar() { if (Visible) Cambiar(Modo.Oculto); }

        // Estilo notch: la isla en reposo (hora, clima, música) también se dibuja en esta ventana,
        // que tiene transparencia real por píxel: los bordes curvos salen suavizados
        public bool Abierta { get { return modo != Modo.Oculto; } }

        // ¿El cursor está sobre la isla tal como se ve ahora (p. ej. el aviso de canción nueva)?
        public bool Contiene(Point pantalla)
        {
            return Visible && new RectangleF(x, y, w, h).Contains(pantalla);
        }

        public void MostrarCompacta()
        {
            if (!E.Notch || modo != Modo.Oculto) return;
            if (barra.PantallaCompleta) { if (Visible) { anim.Stop(); RelojFino(false); Hide(); } return; }
            Rectangle ci = barra.IslaPantalla;
            if (ci.Width <= 0 || ci.Height <= 0) return;
            RectangleF c = Objetivo();
            if (!Visible)
            {
                x = c.X; y = c.Y; w = c.Width; h = c.Height; vx = vy = vw = vh = 0;
                Pintar();
                Show();
                return;
            }
            // Si cambia el ancho (p. ej. empieza una canción) o la posición, se anima hasta el nuevo lugar
            if (!anim.Enabled && (Math.Abs(x - c.X) > 0.5f || Math.Abs(y - c.Y) > 0.5f || Math.Abs(w - c.Width) > 0.5f || Math.Abs(h - c.Height) > 0.5f))
            {
                ultimoPaso = reloj.Elapsed.TotalSeconds;
                moviendo = true; RelojFino(true); anim.Interval = 1; anim.Start();
                return;
            }
            if (!anim.Enabled) Pintar();
        }

        public void Aviso(int tipo)
        {
            if (modo == Modo.Abierto || barra.PantallaCompleta) return;
            tipoAviso = tipo;
            finAviso = DateTime.Now.AddSeconds(tipo == Pintor.AVISO_CANCION ? 3.2 : 1.8);
            Cambiar(Modo.Aviso);
        }

        // Resorte tipo iOS: "respuesta" en segundos y amortiguación (1 = sin rebote)
        static bool Resorte(ref float c, ref float v, float t, float dt, float respuesta, float amort)
        {
            float w0 = (float)(2 * Math.PI / respuesta);
            float k = w0 * w0, d = 2 * amort * w0;
            int pasos = Math.Max(1, (int)Math.Ceiling(dt / 0.002f));
            float h = dt / pasos;
            for (int i = 0; i < pasos; i++)
            {
                v += (k * (t - c) - d * v) * h;
                c += v * h;
            }
            if (Math.Abs(t - c) < 0.25f && Math.Abs(v) < 6f) { c = t; v = 0; return false; }
            return true;
        }

        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int tecla);
        bool botonAntes; // para notar el momento en que se hace clic (no mientras se mantiene apretado)

        void Paso(object sender, EventArgs e)
        {
            RectangleF t = Objetivo();
            double ahoraS = reloj.Elapsed.TotalSeconds;
            float dt = (float)Math.Min(1.0 / 30, Math.Max(0.0005, ahoraS - ultimoPaso));
            ultimoPaso = ahoraS;
            // Abrir: un poquito de rebote. Cerrar: rápido y sin rebote.
            float resp = modo == Modo.Oculto ? 0.30f : 0.42f;
            float amo = modo == Modo.Oculto ? 1.0f : 0.80f;
            bool mov = Resorte(ref x, ref vx, t.X, dt, resp, amo) | Resorte(ref y, ref vy, t.Y, dt, resp, amo)
                     | Resorte(ref w, ref vw, t.Width, dt, resp, amo) | Resorte(ref h, ref vh, t.Height, dt, resp, amo);

            DateTime ahora = DateTime.Now;
            Point m = Cursor.Position;
            bool dentro = new RectangleF(x, y, w, h).Contains(m) || barra.IslaPantalla.Contains(m);
            if (dentro || arrastre != 0 || MenuAbierto) ultimoDentro = ahora;
            // Clic afuera del notch abierto: se cierra al instante (sin esperar la pausa al alejar el cursor)
            bool boton = (GetAsyncKeyState(0x01) & 0x8000) != 0 || (GetAsyncKeyState(0x02) & 0x8000) != 0 || (GetAsyncKeyState(0x04) & 0x8000) != 0;
            bool clicNuevo = boton && !botonAntes;
            botonAntes = boton;
            if (clicNuevo && !dentro && arrastre == 0 && (modo == Modo.Abierto || modo == Modo.Aviso)
                && !(menuVol != null && menuVol.Visible) && !MenuAbierto)
            { modo = Modo.Oculto; mov = true; ultimoDentro = DateTime.MinValue; }
            if (modo == Modo.Abierto && (ahora - ultimoDentro).TotalMilliseconds > 900) { modo = Modo.Oculto; mov = true; }
            if (modo == Modo.Aviso && ahora > finAviso && !dentro) { modo = Modo.Oculto; mov = true; }

            if (modo == Modo.Oculto && !mov)
            {
                anim.Stop();
                RelojFino(false);
                moviendo = false;
                if (E.Notch && !barra.PantallaCompleta) Pintar(); // queda como isla compacta
                else Hide();
                barra.Invalidate();
                return;
            }
            moviendo = mov;
            bool pres = modo == Modo.Abierto && AnimarPresion(dt);
            if (modo != Modo.Abierto && !presRect.IsEmpty) { presRect = RectangleF.Empty; hund = vHund = 0; }
            if (!mov && modo != Modo.Oculto) RenderCache(); // en reposo: contenido fresco (música, visualizador…)
            RelojFino(mov || pres);
            anim.Interval = (mov || pres) ? 1 : 40;
            Pintar();
            if (mov) try { DwmFlush(); } catch { } // sincroniza con la frecuencia del monitor
        }

        void Pintar()
        {
            int iw = Math.Max(2, (int)Math.Ceiling(w)), ih = Math.Max(2, (int)Math.Ceiling(h));
            float alfa = 0;
            if (modo != Modo.Oculto)
            {
                RectangleF t = Objetivo();
                float baseH = barra.IslaPantalla.Height, rango = t.Height - baseH;
                alfa = rango <= 1 ? 1 : (h - baseH - rango * 0.55f) / (rango * 0.45f);
                alfa = Math.Max(0, Math.Min(1, alfa));
            }
            else if (cache != null)
            {
                // Al cerrar, el contenido se desvanece en la primera mitad del encogimiento
                float baseH = barra.IslaPantalla.Height, rango = cacheH - baseH;
                alfa = rango <= 1 ? 0 : (h - baseH - rango * 0.5f) / (rango * 0.5f);
                alfa = Math.Max(0, Math.Min(1, alfa));
            }

            // En modo notch se deja espacio a los lados para las "orejitas"
            int off = E.Notch ? (int)Math.Ceiling(pin.Oreja) : 0;
            int bw = iw + 2 * off;
            using (Bitmap bmp = new Bitmap(bw, ih, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    Preparar(g);
                    g.Clear(Color.Transparent);
                    if (E.Notch)
                    {
                        RectangleF cuerpo = new RectangleF(off, 0, iw, ih);
                        float rad = Pintor.RadioNotch(ih, s);
                        if (E.NotchFondo != 0)
                        {
                            // Fondo desenfocado dentro de la silueta del notch (con sus orejitas), bordes suavizados
                            if (!moviendo) desenfoque.Actualizar(ZonaVidrio(), new IntPtr[] { Handle }, modo == Modo.Oculto ? 700 : 300);
                            using (GraphicsPath forma = D.Notch(cuerpo, rad, off))
                                desenfoque.Pintar(g, forma, (float)Math.Round(x) - off, (float)Math.Round(y));
                        }
                        D.LlenarNotch(g, E.ColorNotch(), cuerpo, rad, off);
                    }
                    else D.Llenar(g, Color.Black, new RectangleF(0, 0, iw, ih), Math.Min(ih / 2f, 30 * s));
                    if (modo == Modo.Oculto && E.Notch)
                    {
                        float baseH = barra.IslaPantalla.Height;
                        if (h <= baseH + 1.5f)
                        {
                            g.TranslateTransform(off, 0);
                            if (Nitido) g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                            pin.CompactaNotch(g, new RectangleF(0, 0, w, h));
                            g.TextRenderingHint = TextRenderingHint.AntiAlias;
                            g.ResetTransform();
                        }
                    }
                    if (alfa > 0.01f && cache != null)
                    {
                        // El contenido crece junto con la isla (escala uniforme, anclado arriba al centro)
                        float esc = Math.Min(1.06f, Math.Max(0.5f, w / cacheW));
                        float dw = cacheW * esc, dh = cacheH * esc;
                        RectangleF dst = new RectangleF(off + (w - dw) / 2f, 0, dw, dh);
                        bool exacto = !moviendo && Math.Abs(esc - 1) < 0.001f;
                        if (exacto) dst = new RectangleF(off + (float)Math.Round((w - cacheW) / 2f), 0, cache.Width, cache.Height);
                        using (GraphicsPath forma = new GraphicsPath())
                        {
                            if (Nitido)
                            {
                                // La imagen del contenido trae fondo negro: se recorta un poco por dentro del borde
                                // redondeado para que sus esquinas no asomen fuera de la silueta
                                float ins = 1.5f, rr = Math.Max(2, (E.Notch ? Pintor.RadioNotch(ih, s) : Math.Min(ih / 2f, 30 * s)) - ins);
                                using (GraphicsPath rp = D.Redondo(new RectangleF(off + ins, -rr, iw - 2 * ins, ih - ins + rr), rr))
                                    forma.AddPath(rp, false);
                            }
                            else forma.AddRectangle(new RectangleF(off, 0, iw, ih));
                            g.SetClip(forma);
                            g.InterpolationMode = exacto ? InterpolationMode.NearestNeighbor : InterpolationMode.Bilinear;
                            if (alfa >= 0.99f) g.DrawImage(cache, dst);
                            else
                                using (ImageAttributes ia = new ImageAttributes())
                                {
                                    ColorMatrix cm = new ColorMatrix();
                                    cm.Matrix33 = alfa;
                                    ia.SetColorMatrix(cm);
                                    g.DrawImage(cache, Rectangle.Round(dst), 0, 0, cache.Width, cache.Height, GraphicsUnit.Pixel, ia);
                                }
                            g.ResetClip();
                        }
                    }
                }
                desplazamiento = off;
                // Lo que sube por encima del borde de esta pantalla se recorta: si hay otra pantalla arriba
                // (p. ej. un televisor), el notch escondido ya no asoma en ella
                int xi = (int)Math.Round(x) - off, yi = (int)Math.Round(y);
                int tope = Screen.FromRectangle(barra.IslaPantalla).Bounds.Top;
                if (yi >= tope) Subir(bmp, xi, yi);
                else
                {
                    int corte = tope - yi;
                    if (corte >= ih) using (Bitmap vacio = new Bitmap(2, 2, PixelFormat.Format32bppArgb)) Subir(vacio, xi, tope);
                    else using (Bitmap parte = bmp.Clone(new Rectangle(0, corte, bw, ih - corte), bmp.PixelFormat)) Subir(parte, xi, tope);
                }
            }
        }

        // ---------- Vidrio esmerilado detrás del notch (misma silueta, sigue cada cuadro de la animación) ----------
        readonly Desenfoque desenfoque = new Desenfoque();

        // Zona fija arriba al centro que cubre el notch abierto en su tamaño máximo:
        // así una sola foto sirve para toda la animación de abrir y cerrar
        Rectangle ZonaVidrio()
        {
            Rectangle c = barra.IslaPantalla;
            int cx = c.X + c.Width / 2;
            int ancho = (int)Math.Ceiling(Math.Max(c.Width, 460 * s) + 2 * pin.Oreja + 24 * s);
            int alto = (int)Math.Ceiling(Math.Max(pin.AltoAbierto(), 360 * s) + 12 * s);
            return new Rectangle(cx - ancho / 2, c.Y, ancho, alto);
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible) desenfoque.Liberar();
        }

        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr despues, int x, int y, int cx, int cy, uint flags);

        public bool MenuAbierto { get { return (menuVol != null && menuVol.Visible) || (menuSal != null && menuSal.Visible); } }

        // Se asegura de que el notch siga por encima de todo (y su vidrio, justo debajo de él)
        public void SiempreEncima()
        {
            if (!Visible || barra.PantallaCompleta) return;
            const uint F = 0x0001 | 0x0002 | 0x0010 | 0x0200; // sin mover, sin redimensionar, sin activar, sin tocar dueños
            SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, F);   // HWND_TOPMOST
        }

        public void CambiarFondo(int f)
        {
            E.NotchFondo = f;
            Config.GuardarInt("NotchFondo", f);
            if (modo != Modo.Oculto) RenderCache();
            if (Visible) Pintar();
            if (f == 0) desenfoque.Liberar();
        }

        static void Preparar(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        }

        void Contenido(Graphics g, float cw, float ch)
        {
            if (modo == Modo.Abierto) pin.Abierto(g, cw, ch);
            else if (modo == Modo.Aviso) pin.Aviso(g, cw, ch, tipoAviso);
        }

        void Subir(Bitmap bmp, int px, int py)
        {
            IntPtr pantalla = GetDC(IntPtr.Zero);
            IntPtr mem = CreateCompatibleDC(pantalla);
            IntPtr hbmp = bmp.GetHbitmap(Color.FromArgb(0));
            IntPtr viejo = SelectObject(mem, hbmp);
            try
            {
                PUNTO pos; pos.x = px; pos.y = py;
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

        // Configuración rápida de Windows (Wi-Fi, Bluetooth, volumen…). Se abre por su dirección interna y no con
        // Win+A: abierta con el teclado, Windows marca la primera opción con un recuadro de selección
        static void AbrirConfigRapida()
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("ms-actioncenter:controlcenter/&showFooter=true");
                psi.UseShellExecute = true;
                Process.Start(psi);
            }
            catch { Teclas.Win(0x41); return; } // respaldo: Win+A
            // Abierto así, Windows no le da el foco y el panel no se entera de los clics afuera.
            // Se vigila el ratón: con un clic fuera del panel, se cierra (Win+A lo abre y lo cierra)
            int vueltas = 0; bool visto = false, antes = true;
            System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
            t.Interval = 40;
            t.Tick += delegate
            {
                vueltas++;
                IntPtr panel = VentanaShell.PanelVisible();
                if (panel == IntPtr.Zero)
                {
                    if (visto || vueltas > 50) { t.Stop(); t.Dispose(); } // ya se cerró (o nunca apareció)
                    return;
                }
                if (!visto) { visto = true; VentanaShell.Enfocar(panel); }
                bool boton = (VentanaShell.Boton(0x01) || VentanaShell.Boton(0x02));
                bool nuevo = boton && !antes; antes = boton;
                if (nuevo && !VentanaShell.Contiene(panel, Cursor.Position))
                {
                    t.Stop(); t.Dispose();
                    Teclas.Win(0x41);
                }
                if (vueltas > 3000) { t.Stop(); t.Dispose(); } // 2 minutos: deja de vigilar
            };
            t.Start();
        }

        // ---------- Efecto de presionar un botón ----------
        // El botón se hunde un poco (se achica y oscurece) mientras se mantiene apretado y vuelve con un
        // pequeño rebote al soltarlo. Se aplica sobre la imagen ya dibujada, así sirve para cualquier botón.
        RectangleF presRect = RectangleF.Empty;
        float hund, vHund, hundObjetivo;

        void Presionar(RectangleF r)
        {
            presRect = r; hundObjetivo = 1;
            if (!anim.Enabled) anim.Start();
            anim.Interval = 1;
        }

        void Soltar() { hundObjetivo = 0; }

        // Avanza la animación; devuelve true mientras se mueve
        bool AnimarPresion(float dt)
        {
            if (presRect.IsEmpty) return false;
            // al hundirse: rápido y sin rebote; al soltar: con un poquito de rebote
            bool m = hundObjetivo > 0 ? Resorte(ref hund, ref vHund, hundObjetivo, dt, 0.07f, 1.0f)
                                      : Resorte(ref hund, ref vHund, 0, dt, 0.22f, 0.55f);
            if (!m && hundObjetivo == 0) { hund = 0; vHund = 0; presRect = RectangleF.Empty; return true; } // último cuadro
            return m;
        }

        void AplicarPresion(Graphics g, Bitmap img)
        {
            if (presRect.IsEmpty || Math.Abs(hund) < 0.002f) return;
            Rectangle ri = Rectangle.Round(RectangleF.Inflate(presRect, 3 * s, 3 * s));
            ri.Intersect(new Rectangle(0, 0, img.Width, img.Height));
            if (ri.Width < 2 || ri.Height < 2) return;
            using (Bitmap sub = img.Clone(ri, img.PixelFormat))
            {
                g.SetClip(ri);
                g.Clear(Nitido ? Color.Black : Color.Transparent);
                g.ResetClip();
                float k = 1 - 0.08f * hund;           // se achica hasta un 8 %
                float luz = 1 - 0.16f * Math.Max(0, hund); // y se oscurece un poco
                float cw = ri.Width * k, ch = ri.Height * k;
                float dx = ri.X + (ri.Width - cw) / 2, dy = ri.Y + (ri.Height - ch) / 2;
                using (ImageAttributes ia = new ImageAttributes())
                {
                    ColorMatrix cm = new ColorMatrix();
                    cm.Matrix00 = luz; cm.Matrix11 = luz; cm.Matrix22 = luz;
                    ia.SetColorMatrix(cm);
                    g.DrawImage(sub, new PointF[] { new PointF(dx, dy), new PointF(dx + cw, dy), new PointF(dx, dy + ch) },
                                new RectangleF(0, 0, sub.Width, sub.Height), GraphicsUnit.Pixel, ia);
                }
            }
        }

        // Para los botones que cierran el notch: primero se ve el botón hundirse y luego se ejecuta
        void Despues(int ms, Action accion)
        {
            System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
            t.Interval = ms;
            t.Tick += delegate { t.Stop(); t.Dispose(); Soltar(); try { accion(); } catch { } };
            t.Start();
        }

        // ---------- Ratón ----------
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            PointF p = new PointF(e.X - desplazamiento, e.Y);
            if (modo == Modo.Aviso || modo == Modo.Oculto) { Cambiar(Modo.Abierto); return; }
            if (modo != Modo.Abierto) return;

            // Efecto de presionar en los botones del notch
            RectangleF boton = RectangleF.Empty;
            foreach (RectangleF r in new RectangleF[] { pin.bPlay, pin.bPrev, pin.bNext, pin.bMute, pin.bBandeja, pin.bSalida, pin.bRed })
                if (!r.IsEmpty && r.Contains(p)) { boton = r; break; }
            if (boton.IsEmpty && pin.Pestana == 2)
            {
                foreach (RectangleF r in pin.tarjetas) if (r.Contains(p)) { boton = r; break; }
                foreach (RectangleF r in pin.botones) if (r.Contains(p)) { boton = r; break; }
            }
            if (!boton.IsEmpty) Presionar(boton);

            if (E.Notch && pin.bBandeja.Contains(p)) { Despues(110, delegate { Cambiar(Modo.Oculto); barra.AbrirBandeja(); }); return; }
            if (E.Notch && pin.bRed.Contains(p)) { Despues(110, delegate { Cambiar(Modo.Oculto); AbrirConfigRapida(); }); return; }
            if (pin.segInicio.Contains(p)) { pin.Pestana = 0; Config.GuardarInt("Pestana", 0); }
            else if (pin.segTrabajo.Contains(p)) { pin.Pestana = 1; Config.GuardarInt("Pestana", 1); }
            else if (pin.segControl.Contains(p)) { pin.Pestana = 2; Config.GuardarInt("Pestana", 2); }
            else if (pin.Pestana == 1) ClicTrabajo(p);
            else if (pin.Pestana == 2 && ClicControl(p)) return;
            else if (pin.bPlay.Contains(p))
            {
                Medios.Ordenar(0);
                double ahora = E.PosActual();
                lock (E.L) { E.Pos = ahora; E.PosHora = DateTime.Now; E.Sonando = !E.Sonando; }
            }
            else if (pin.bPrev.Contains(p)) Medios.Ordenar(1);
            else if (pin.bNext.Contains(p)) Medios.Ordenar(2);
            else if (pin.bSalida.Contains(p))
            {
                // debajo del botón, alineado a su derecha
                Point pt = PointToScreen(new Point((int)(pin.bSalida.Right + desplazamiento), (int)pin.bSalida.Bottom + 4));
                MenuSalida(new Point(pt.X - (int)(230 * s), pt.Y));
                return;
            }
            else if (!pin.sProg.IsEmpty && pin.sProg.Contains(p)) { arrastre = 3; Arrastrar(p); }
            else if (pin.bMute.Contains(p)) barra.AlternarMudo();
            else if (pin.sVol.Contains(p)) { arrastre = 1; Arrastrar(p); }
            else if (!pin.sBri.IsEmpty && pin.sBri.Contains(p)) { arrastre = 2; Arrastrar(p); }
            else if (pin.cCal.Contains(p)) { Cambiar(Modo.Oculto); Teclas.Win(0x4E); }
            else if (pin.cClima.Contains(p)) Clima.Refrescar();
            if (modo != Modo.Oculto) RenderCache();
            Pintar();
        }

        [DllImport("user32.dll")] static extern bool LockWorkStation();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, string l, uint flags, uint ms, out IntPtr res);

        // Devuelve true si el clic fue en una tarjeta o en un botón de la pestaña Control
        bool ClicControl(PointF p)
        {
            for (int i = 0; i < 4; i++)
            {
                if (!pin.tarjetas[i].Contains(p)) continue;
                if (i == 0) Despues(110, delegate { Cambiar(Modo.Oculto); Abrir("ms-availablenetworks:"); });      // lista de redes de Windows
                else if (i == 1) Despues(110, delegate { Cambiar(Modo.Oculto); Abrir("ms-settings:bluetooth"); });
                else if (i == 2) { CambiarModoOscuro(!Pintor.ModoOscuro()); RenderCache(); Pintar(); }
                else
                {
                    // Auto-ocultar el notch (la barra de Windows se maneja desde el menú)
                    E.NotchAuto = !E.NotchAuto;
                    Config.GuardarInt("NotchAuto", E.NotchAuto ? 1 : 0);
                    RenderCache(); Pintar();
                }
                return true;
            }
            for (int i = 0; i < 6; i++)
            {
                if (!pin.botones[i].Contains(p)) continue;
                int cual = i;
                Despues(110, delegate
                {
                    Cambiar(Modo.Oculto);
                    switch (cual)
                    {
                        case 0: Abrir("ms-screenclip:"); break;                 // recorte de pantalla
                        case 1: Abrir("explorer.exe"); break;                    // archivos
                        case 2: Abrir("calc.exe"); break;                        // calculadora
                        case 3: Teclas.Win(0x4E); break;                         // notificaciones (Win+N)
                        case 4: Abrir("ms-settings:"); break;                    // configuración
                        case 5: try { LockWorkStation(); } catch { } break;      // bloquear
                    }
                });
                return true;
            }
            return false;
        }

        static void CambiarModoOscuro(bool oscuro)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    k.SetValue("AppsUseLightTheme", oscuro ? 0 : 1, RegistryValueKind.DWord);
                    k.SetValue("SystemUsesLightTheme", oscuro ? 0 : 1, RegistryValueKind.DWord);
                }
                IntPtr r;
                SendMessageTimeout(new IntPtr(0xFFFF), 0x001A, IntPtr.Zero, "ImmersiveColorSet", 0x0002, 200, out r); // avisa a las apps
            }
            catch { }
        }

        void ClicTrabajo(PointF p)
        {
            if (pin.bCrono.Contains(p))
            {
                if (Crono.Proyecto.Length == 0) { Cambiar(Modo.Oculto); barra.ElegirProyecto(); }
                else Crono.Alternar();
            }
            else if (pin.bStop.Contains(p)) Crono.Detener();
            else if (pin.cProyecto.Contains(p)) { Cambiar(Modo.Oculto); barra.ElegirProyecto(); }
            else if (pin.bRegistro.Contains(p)) { Cambiar(Modo.Oculto); Crono.AbrirRegistro(); }
            else
                for (int i = 0; i < pin.filas.Length && i < pin.filasItems.Count; i++)
                    if (pin.filas[i].Contains(p)) { Cambiar(Modo.Oculto); Planos.Abrir(pin.filasItems[i]); break; }
            barra.Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            pin.Raton = new PointF(e.X - desplazamiento, e.Y);
            if (arrastre != 0) Arrastrar(pin.Raton);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            pin.Raton = new PointF(-1, -1);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (arrastre == 3 && pin.ProgArrastre >= 0)
            {
                double destino = pin.ProgArrastre;
                Medios.IrA(destino);
                // se muestra ya en la nueva posición, sin esperar a que el reproductor lo confirme
                lock (E.L) { E.Pos = destino; E.PosHora = DateTime.Now; }
                pin.ProgArrastre = -1;
                RenderCache(); Pintar();
            }
            arrastre = 0;
            Soltar();
            if (e.Button == MouseButtons.Right)
            {
                PointF p = new PointF(e.X - desplazamiento, e.Y);
                if (modo == Modo.Abierto && (pin.Pestana == 0 || pin.Pestana == 2) && (pin.bMute.Contains(p) || pin.sVol.Contains(p)))
                {
                    MenuVolumen(); // como el menú del icono de volumen de Windows
                    return;
                }
                Cambiar(Modo.Oculto);
                barra.MostrarMenu();
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            barra.CambiarVolumen(e.Delta);
        }

        // ---------- Menú del volumen (mismas opciones que el icono de volumen de Windows) ----------
        ContextMenuStrip menuVol;

        // Lista de salidas de audio (bocinas, audífonos, monitor…) para cambiar con un clic
        ContextMenuStrip menuSal;
        void MenuSalida(Point donde)
        {
            if (menuSal == null)
            {
                menuSal = new ContextMenuStrip();
                menuSal.Closed += delegate { ultimoDentro = DateTime.Now; RenderCache(); Pintar(); };
            }
            menuSal.Items.Clear();
            ToolStripMenuItem tit = new ToolStripMenuItem("Dispositivo de salida");
            tit.Enabled = false;
            menuSal.Items.Add(tit);
            List<SalidaAudio.Dispositivo> lista = SalidaAudio.Listar();
            string actual = SalidaAudio.Actual();
            foreach (SalidaAudio.Dispositivo d in lista)
            {
                ToolStripMenuItem it = new ToolStripMenuItem(d.Nombre);
                it.Checked = d.Id == actual;
                string id = d.Id;
                it.Click += delegate { SalidaAudio.Elegir(id); };
                menuSal.Items.Add(it);
            }
            if (lista.Count == 0) { ToolStripMenuItem n = new ToolStripMenuItem("No se encontraron salidas de audio"); n.Enabled = false; menuSal.Items.Add(n); }
            menuSal.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem mas = new ToolStripMenuItem("Más opciones de configuración del volumen");
            mas.Click += delegate { Cambiar(Modo.Oculto); Abrir("ms-settings:sound"); };
            menuSal.Items.Add(mas);
            MenuW11.Aplicar(menuSal);
            menuSal.Show(donde);
        }

        void MenuVolumen()
        {
            if (menuVol == null)
            {
                menuVol = new ContextMenuStrip();
                ToolStripMenuItem sol = new ToolStripMenuItem("Solucionar problemas de sonido");
                sol.Click += delegate { SolucionarSonido(); };
                ToolStripMenuItem mez = new ToolStripMenuItem("Abrir mezclador de volumen");
                mez.Click += delegate { Abrir("ms-settings:apps-volume"); };
                ToolStripMenuItem cfg = new ToolStripMenuItem("Configuración de sonido");
                cfg.Click += delegate { Abrir("ms-settings:sound"); };
                menuVol.Items.Add(sol);
                menuVol.Items.Add(new ToolStripSeparator());
                menuVol.Items.Add(mez);
                menuVol.Items.Add(cfg);
                menuVol.Closed += delegate { ultimoDentro = DateTime.Now; };
            }
            MenuW11.Aplicar(menuVol);
            menuVol.Show(Cursor.Position);
        }

        static void Abrir(string uri)
        {
            try { ProcessStartInfo psi = new ProcessStartInfo(uri); psi.UseShellExecute = true; Process.Start(psi); } catch { }
        }

        // El solucionador clásico redirige al de "Obtener ayuda"; si ya no existe, se abre Configuración
        static void SolucionarSonido()
        {
            string msdt = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "msdt.exe");
            if (File.Exists(msdt))
            {
                try { Process.Start(msdt, "-id AudioPlaybackDiagnostic"); return; } catch { }
            }
            Abrir("ms-settings:troubleshoot");
        }

        void Arrastrar(PointF p)
        {
            if (arrastre == 3)
            {
                // Barra de la canción: mientras se arrastra solo se mueve el punto; al soltar, la canción salta ahí
                RectangleF rp = pin.sProg;
                double dur; lock (E.L) dur = E.Dur;
                if (rp.Width <= 0 || dur <= 0) return;
                pin.ProgArrastre = Math.Max(0, Math.Min(1, (p.X - rp.X) / rp.Width)) * dur;
                RenderCache(); Pintar();
                return;
            }
            RectangleF r = arrastre == 1 ? pin.sVol : pin.sBri;
            if (r.Width <= 0) return;
            float v = Math.Max(0, Math.Min(1, (p.X - r.X) / r.Width));
            if (arrastre == 1) barra.FijarVolumen(v);
            else Brillo.Fijar((int)Math.Round(v * 100));
            RenderCache();
            Pintar();
        }
    }

    // =====================================================================
    //  Diálogo para escribir la ciudad
    // =====================================================================
    // =====================================================================
    //  Elegir la ciudad del clima: se escribe y se elige de una lista
    //  (así no hay confusiones entre ciudades con nombres parecidos)
    // =====================================================================
    class CiudadDialogo : Form
    {
        readonly TextBox caja = new TextBox();
        readonly ListBox lista = new ListBox();
        readonly Label estado = new Label();
        readonly Button ok = new Button();
        readonly System.Windows.Forms.Timer espera = new System.Windows.Forms.Timer();
        int pedido; // para descartar respuestas de búsquedas viejas
        public Clima.Lugar Elegido { get; private set; }

        public CiudadDialogo(string actual)
        {
            float s = E.S;
            Text = "Ciudad del clima";
            Font = new Font("Segoe UI", 9.5f);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            ClientSize = new Size((int)(400 * s), (int)(330 * s));

            Label l = new Label();
            l.Text = "Escribe tu ciudad y elígela de la lista.";
            l.AutoSize = false;
            l.SetBounds((int)(14 * s), (int)(12 * s), (int)(372 * s), (int)(20 * s));
            caja.Text = actual ?? "";
            caja.SetBounds((int)(14 * s), (int)(36 * s), (int)(372 * s), (int)(26 * s));
            lista.SetBounds((int)(14 * s), (int)(70 * s), (int)(372 * s), (int)(184 * s));
            lista.IntegralHeight = false;
            estado.AutoSize = false; estado.ForeColor = SystemColors.GrayText;
            estado.SetBounds((int)(14 * s), (int)(258 * s), (int)(372 * s), (int)(20 * s));

            Button auto = new Button();
            auto.Text = "Detectar automáticamente";
            auto.SetBounds((int)(14 * s), (int)(288 * s), (int)(170 * s), (int)(30 * s));
            auto.Click += delegate { Elegido = null; DialogResult = DialogResult.OK; Close(); };
            ok.Text = "Guardar";
            ok.SetBounds((int)(206 * s), (int)(288 * s), (int)(86 * s), (int)(30 * s));
            ok.Enabled = false;
            ok.Click += delegate { Confirmar(); };
            Button no = new Button();
            no.Text = "Cancelar"; no.DialogResult = DialogResult.Cancel;
            no.SetBounds((int)(300 * s), (int)(288 * s), (int)(86 * s), (int)(30 * s));
            Controls.AddRange(new Control[] { l, caja, lista, estado, auto, ok, no });
            CancelButton = no;

            espera.Interval = 350; // se busca cuando dejas de escribir un momento
            espera.Tick += delegate { espera.Stop(); Buscar(); };
            caja.TextChanged += delegate { espera.Stop(); espera.Start(); };
            caja.KeyDown += (o, e) =>
            {
                if (e.KeyCode == Keys.Down && lista.Items.Count > 0) { lista.Focus(); if (lista.SelectedIndex < 0) lista.SelectedIndex = 0; e.Handled = true; }
                else if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; if (lista.Items.Count > 0) { if (lista.SelectedIndex < 0) lista.SelectedIndex = 0; Confirmar(); } else Buscar(); }
            };
            lista.SelectedIndexChanged += delegate { ok.Enabled = lista.SelectedItem != null; };
            lista.DoubleClick += delegate { Confirmar(); };
            lista.KeyDown += (o, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Confirmar(); } };
            if (caja.Text.Trim().Length >= 2) Shown += delegate { caja.SelectAll(); Buscar(); };
        }

        void Confirmar()
        {
            Clima.Lugar l = lista.SelectedItem as Clima.Lugar;
            if (l == null) return;
            Elegido = l;
            DialogResult = DialogResult.OK;
            Close();
        }

        void Buscar()
        {
            string t = caja.Text.Trim();
            int n = ++pedido;
            if (t.Length < 2) { lista.Items.Clear(); estado.Text = ""; ok.Enabled = false; return; }
            estado.Text = "Buscando…";
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<Clima.Lugar> r = null; bool error = false;
                try { r = Clima.Buscar(t); } catch { error = true; }
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        if (n != pedido || IsDisposed) return;
                        lista.BeginUpdate();
                        lista.Items.Clear();
                        if (r != null) foreach (Clima.Lugar l in r) lista.Items.Add(l);
                        lista.EndUpdate();
                        if (lista.Items.Count > 0) lista.SelectedIndex = 0;
                        ok.Enabled = lista.SelectedItem != null;
                        estado.Text = error ? "Sin conexión: revisa tu internet e inténtalo de nuevo."
                                    : lista.Items.Count == 0 ? "No encontré \"" + t + "\". Prueba con otro nombre."
                                    : "";
                    });
                }
                catch { }
            });
        }

        protected override void OnFormClosed(FormClosedEventArgs e) { espera.Stop(); espera.Dispose(); base.OnFormClosed(e); }
    }

    class Pregunta : Form
    {
        readonly TextBox caja;
        public string Valor { get { return caja.Text.Trim(); } }

        public Pregunta(string titulo, string texto, string inicial)
        {
            float s = E.S;
            Text = titulo;
            Font = new Font("Segoe UI", 9.5f);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            ClientSize = new Size((int)(380 * s), (int)(136 * s));

            Label l = new Label();
            l.Text = texto; l.AutoSize = false;
            l.SetBounds((int)(14 * s), (int)(12 * s), (int)(352 * s), (int)(38 * s));
            caja = new TextBox();
            caja.Text = inicial;
            caja.SetBounds((int)(14 * s), (int)(54 * s), (int)(352 * s), (int)(26 * s));
            Button ok = new Button();
            ok.Text = "Guardar"; ok.DialogResult = DialogResult.OK;
            ok.SetBounds((int)(186 * s), (int)(94 * s), (int)(86 * s), (int)(30 * s));
            Button no = new Button();
            no.Text = "Cancelar"; no.DialogResult = DialogResult.Cancel;
            no.SetBounds((int)(280 * s), (int)(94 * s), (int)(86 * s), (int)(30 * s));
            Controls.AddRange(new Control[] { l, caja, ok, no });
            AcceptButton = ok; CancelButton = no;
        }
    }

    // =====================================================================
    //  Diálogo para elegir o crear un proyecto
    // =====================================================================
    class ProyectoDialogo : Form
    {
        readonly ComboBox caja;
        public string Valor { get { return caja.Text.Trim(); } }

        public ProyectoDialogo()
        {
            float s = E.S;
            Text = "Proyecto";
            Font = new Font("Segoe UI", 9.5f);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            ClientSize = new Size((int)(380 * s), (int)(136 * s));

            Label l = new Label();
            l.Text = "Escribe el nombre del proyecto o elige uno reciente.\nEl cronómetro empieza al guardar.";
            l.AutoSize = false;
            l.SetBounds((int)(14 * s), (int)(10 * s), (int)(352 * s), (int)(40 * s));
            caja = new ComboBox();
            caja.DropDownStyle = ComboBoxStyle.DropDown;
            foreach (string r in Crono.Recientes()) caja.Items.Add(r);
            caja.Text = Crono.Proyecto;
            caja.SetBounds((int)(14 * s), (int)(54 * s), (int)(352 * s), (int)(26 * s));
            Button ok = new Button();
            ok.Text = "Empezar"; ok.DialogResult = DialogResult.OK;
            ok.SetBounds((int)(186 * s), (int)(94 * s), (int)(86 * s), (int)(30 * s));
            Button no = new Button();
            no.Text = "Cancelar"; no.DialogResult = DialogResult.Cancel;
            no.SetBounds((int)(280 * s), (int)(94 * s), (int)(86 * s), (int)(30 * s));
            Controls.AddRange(new Control[] { l, caja, ok, no });
            AcceptButton = ok; CancelButton = no;
        }
    }

    // =====================================================================
    //  Barra superior
    // =====================================================================
    class Barra : Form
    {
        [StructLayout(LayoutKind.Sequential)] struct RECT { public int left, top, right, bottom; }
        [StructLayout(LayoutKind.Sequential)]
        struct APPBARDATA { public int cbSize; public IntPtr hWnd; public int uCallbackMessage; public int uEdge; public RECT rc; public IntPtr lParam; }
        [StructLayout(LayoutKind.Sequential)] struct FILETIME { public uint lo, hi; }
        [StructLayout(LayoutKind.Sequential)]
        class MEMSTATUS { public uint dwLength = 64; public uint dwMemoryLoad; public ulong totalPhys, availPhys, totalPage, availPage, totalVirt, availVirt, availExt; }

        [DllImport("shell32.dll")] static extern IntPtr SHAppBarMessage(int msg, ref APPBARDATA data);
        [DllImport("user32.dll")] static extern int RegisterWindowMessage(string s);
        [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user);
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx([In, Out] MEMSTATUS m);
        [DllImport("psapi.dll")] static extern bool EmptyWorkingSet(IntPtr h);

        const int ABM_NEW = 0, ABM_REMOVE = 1, ABM_QUERYPOS = 2, ABM_SETPOS = 3;
        const int ABE_TOP = 1, ABN_POSCHANGED = 1, ABN_FULLSCREENAPP = 2;
        const int WM_DISPLAYCHANGE = 0x7E;

        static readonly Color KEY = Color.FromArgb(1, 1, 1);
        static readonly Color ISLA = Color.FromArgb(28, 28, 30);

        int estilo;      // 0 Negro, 1 Semitransparente, 2 Cristal, 3 Notch (sin barra)
        int ticksEncima; // para abrir el notch al pasar el ratón
        bool segundos;
        float s;
        int alto;
        int msgBarra;
        bool barraRegistrada;
        bool pantallaCompleta;

        int cpu, ram, red;
        ulong prevIdle, prevTotal;
        int ticks, ticksRapidos;
        bool iniciado;

        Pintor pin;
        Isla isla;
        readonly Audio audio = new Audio();
        BarraIOS.Dock dock;
        ToolStripMenuItem itemDock, itemTaskbar;
        float ultVol = -2; bool ultMudo; int versionVista = -1;

        Rectangle zonaIzq, zonaCentro, zonaDer;
        readonly System.Windows.Forms.Timer timer, rapido;
        ContextMenuStrip menu;
        System.Windows.Forms.Timer encima;
        ToolStripMenuItem[] itemsEstilo;
        ToolStripMenuItem itemSeg, itemInicio;
        // ===== VERSIÓN: cambia este número cuando publiques una versión nueva =====
        public const string VERSION = "1.0";

        // Fecha de compilación: se toma sola del archivo BarraIOS.exe (cambia cada vez que usas COMPILAR.bat)
        static string Compilado()
        {
            try
            {
                DateTime f = File.GetLastWriteTime(Application.ExecutablePath);
                return f.ToString("d MMM yyyy · HH:mm", new System.Globalization.CultureInfo("es-PE")).Replace(".", "");
            }
            catch { return ""; }
        }

        public Barra()
        {
            s = E.DpiPrincipal();
            E.Dpi = s; // el tamaño del notch no afecta al dock
            s *= Math.Max(100, Math.Min(175, Config.LeerInt("Tamano", 100))) / 100f;
            E.S = s;
            alto = (int)Math.Round(32 * s);

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;
            Text = "BarraIOS";
            BackColor = Color.Black;

            pin = new Pintor(s);
            pin.Pestana = Config.LeerInt("Pestana", 0) == 1 ? 1 : 0;
            isla = new Isla(this, pin);
            BarraIOS.Dock.SinPeek(isla.Handle); BarraIOS.Dock.SinPeek(Handle); // el notch tampoco se desvanece con la vista previa
            Crono.Cargar();

            estilo = Config.LeerInt("Estilo2", 3);
            E.Notch = estilo == 3;
            segundos = Config.LeerInt("Segundos", 0) == 1;
            CrearMenu();
            AplicarEstilo();

            ActualizarCpu(); ActualizarRam(); ActualizarBateria(); ActualizarRed();
            iniciado = true;

            timer = new System.Windows.Forms.Timer();
            timer.Interval = 1000;
            timer.Tick += Tick;
            timer.Start();

            rapido = new System.Windows.Forms.Timer();
            rapido.Interval = 250;
            rapido.Tick += Rapido;
            rapido.Start();

            encima = new System.Windows.Forms.Timer();
            encima.Interval = 30;
            encima.Tick += Encima;
            encima.Start();
        }

        public Rectangle IslaPantalla
        {
            get { return new Rectangle(Left + zonaCentro.X, Top + zonaCentro.Y, zonaCentro.Width, zonaCentro.Height); }
        }
        public bool PantallaCompleta { get { return pantallaCompleta; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x80;        // WS_EX_TOOLWINDOW
                cp.ExStyle |= 0x08000000;  // WS_EX_NOACTIVATE
                return cp;
            }
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            msgBarra = RegisterWindowMessage("BarraIOS_AppBar");
            Registrar();
            // El dock ya no se abre solo. Si una versión anterior escondió la barra de tareas, se devuelve.
            if (Config.LeerInt("DockIniciado", 0) == 1 && Config.LeerInt("BarraTareasDevuelta", 0) == 0)
            {
                BarraIOS.Dock.BarraWindows(false);
                Config.GuardarInt("BarraTareasDevuelta", 1);
            }
            BarraIOS.Dock.Invisible(false); // si quedó invisible por un cierre inesperado, se restablece
            // Primera instalación: el dock viene activado y la barra de Windows oculta (la experiencia completa)
            if (Config.LeerInt("Dock2", 1) == 1)
            {
                AbrirDock();
                if (Config.LeerInt("BarraOculta", -1) == -1) BarraIOS.Dock.BarraWindows(true);
            }
            else BarraIOS.Dock.Revelar(true); // si quedó escondida (p. ej. tras un cierre inesperado), se devuelve
        }

        void AbrirDock()
        {
            if (dock != null && !dock.IsDisposed) return;
            dock = new BarraIOS.Dock();
            dock.Show();
        }

        bool DockAbierto { get { return dock != null && !dock.IsDisposed; } }

        // Se registra de nuevo al cambiar entre barra y notch, para liberar o reservar el espacio de arriba
        void Registrar()
        {
            if (barraRegistrada)
            {
                APPBARDATA viejo = NuevaData();
                SHAppBarMessage(ABM_REMOVE, ref viejo);
            }
            APPBARDATA abd = NuevaData();
            abd.uCallbackMessage = msgBarra;
            SHAppBarMessage(ABM_NEW, ref abd);
            barraRegistrada = true;
            Posicionar();
        }

        APPBARDATA NuevaData()
        {
            APPBARDATA abd = new APPBARDATA();
            abd.cbSize = Marshal.SizeOf(typeof(APPBARDATA));
            abd.hWnd = Handle;
            return abd;
        }

        void Posicionar()
        {
            if (!barraRegistrada) return;
            Rectangle pant = Screen.PrimaryScreen.Bounds;
            if (E.Notch)
            {
                // Sin reservar espacio: solo se ve el notch, el resto de la franja es invisible
                Bounds = new Rectangle(pant.Left, pant.Top, pant.Width, alto);
                return;
            }
            APPBARDATA abd = NuevaData();
            abd.uEdge = ABE_TOP;
            abd.rc.left = pant.Left; abd.rc.right = pant.Right;
            abd.rc.top = pant.Top; abd.rc.bottom = pant.Top + alto;
            SHAppBarMessage(ABM_QUERYPOS, ref abd);
            abd.rc.bottom = abd.rc.top + alto;
            SHAppBarMessage(ABM_SETPOS, ref abd);
            Bounds = Rectangle.FromLTRB(abd.rc.left, abd.rc.top, abd.rc.right, abd.rc.bottom);
        }

        protected override void WndProc(ref Message m)
        {
            if (barraRegistrada && m.Msg == msgBarra)
            {
                int code = m.WParam.ToInt32();
                if (code == ABN_POSCHANGED) Posicionar();
                else if (code == ABN_FULLSCREENAPP)
                {
                    bool completa = m.LParam != IntPtr.Zero;
                    if (completa && BarraIOS.Dock.EsCaptura()) { base.WndProc(ref m); return; } // captura: el notch se queda
                    if (!completa && pantallaCompleta && BarraIOS.Dock.HayPantallaCompleta(Screen.FromHandle(Handle).Bounds)) { base.WndProc(ref m); return; } // aviso falso
                    pantallaCompleta = completa;
                    TopMost = !pantallaCompleta;
                    if (pantallaCompleta) { SendToBack(); isla.Cerrar(); }
                }
            }
            else if (m.Msg == WM_DISPLAYCHANGE || m.Msg == 0x02E0 /* WM_DPICHANGED */)
            {
                // Al extender/duplicar pantallas (Win+P) Windows tarda un momento en asentar todo:
                // se recoloca enseguida y otra vez un poco después
                BeginInvoke(new MethodInvoker(ActualizarPantallas));
                System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
                t.Interval = 1500;
                t.Tick += delegate { t.Stop(); t.Dispose(); ActualizarPantallas(); };
                t.Start();
                // Cuando Windows ya terminó de acomodar las pantallas: si su barra perdió el "ocultar
                // automáticamente", se le devuelve y el dock vuelve a su lugar
                System.Windows.Forms.Timer t2 = new System.Windows.Forms.Timer();
                t2.Interval = 4000;
                t2.Tick += delegate { t2.Stop(); t2.Dispose(); BarraIOS.Dock.RevisarAutoOcultar(); ActualizarPantallas(); };
                t2.Start();
                if (m.Msg == 0x02E0) { m.Result = IntPtr.Zero; return; } // no dejar que WinForms re-escale la ventana
            }
            base.WndProc(ref m);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (DockAbierto) dock.Close();
            Crono.Pausar(); // guarda el tiempo trabajado al cerrar
            if (barraRegistrada)
            {
                APPBARDATA abd = NuevaData();
                SHAppBarMessage(ABM_REMOVE, ref abd);
                barraRegistrada = false;
            }
            base.OnFormClosing(e);
        }

        // ---------- Datos ----------
        void Tick(object sender, EventArgs e)
        {
            ticks++;
            if (ticks % 2 == 0) { ActualizarCpu(); ActualizarRam(); }
            if (ticks % 10 == 0) { ActualizarBateria(); ActualizarRed(); }
            else if (ticks % 3 == 0 && red == 2) E.Senal = Wlan.Senal(); // la señal cambia más seguido
            if (ticks == 5 || ticks % 60 == 0) LiberarRam();
            if (ticks % 60 == 0) Crono.Latido();
            Invalidate();
        }

        // Visualizador, volumen y avisos
        DateTime ultimoEncima = DateTime.MinValue, ultimaRevisionCompleta = DateTime.MinValue;
        int sinCompleta;

        void Rapido(object sender, EventArgs e)
        {
            ticksRapidos++;
            // Si Windows no avisó que terminó la pantalla completa (p. ej. al cerrar OBS), el notch vuelve solo
            if (pantallaCompleta && (DateTime.Now - ultimaRevisionCompleta).TotalMilliseconds >= 1000)
            {
                ultimaRevisionCompleta = DateTime.Now;
                if (BarraIOS.Dock.HayPantallaCompleta()) sinCompleta = 0;
                else if (++sinCompleta >= 2)
                {
                    sinCompleta = 0;
                    pantallaCompleta = false;
                    TopMost = true;
                    isla.MostrarCompacta();
                    isla.SiempreEncima();
                }
            }
            // El notch siempre por encima de todo (salvo con un menú abierto, para no taparlo)
            if (E.Notch && !pantallaCompleta && !menu.Visible && !isla.MenuAbierto && (DateTime.Now - ultimoEncima).TotalMilliseconds >= 250)
            {
                ultimoEncima = DateTime.Now;
                isla.SiempreEncima();
            }
            bool hay, son; int ver;
            lock (E.L) { hay = E.HayMusica; son = E.Sonando; ver = E.VersionCancion; }
            bool animar = (hay && son) || isla.Abierta;
            if (animar)
            {
                float p = audio.Pico();
                Visual.Paso(p < 0 ? 0.45f : p, hay && son);
            }
            else if (Visual.Alt[0] > 0.001f) Visual.Paso(0, false);
            rapido.Interval = animar ? 40 : 250;

            if (!animar || ticksRapidos % 5 == 0)
            {
                float v = audio.Volumen();
                if (v >= 0)
                {
                    bool mu = audio.Mudo();
                    if (ultVol > -1 && (Math.Abs(v - ultVol) > 0.004f || mu != ultMudo) && !isla.Arrastrando)
                        isla.Aviso(Pintor.AVISO_VOLUMEN);
                    E.Volumen = v; E.Silencio = mu; ultVol = v; ultMudo = mu;
                }
            }

            if (ver != versionVista)
            {
                if (versionVista != -1 && hay) isla.Aviso(Pintor.AVISO_CANCION);
                versionVista = ver;
                Invalidate();
            }
            if (hay) Invalidate(zonaCentro);

        }

        DateTime ultimoCerca = DateTime.Now;

        // Auto-ocultar el notch: aparece al llevar el ratón al borde de arriba (a la altura del notch)
        // y se vuelve a esconder ~1 s después de alejarse
        void AutoOcultar()
        {
            if (!E.Notch || !E.NotchAuto || pantallaCompleta) { isla.Esconder(false); return; }
            if (isla.Abierta || menu.Visible) { ultimoCerca = DateTime.Now; isla.Esconder(false); return; }
            Point c = Cursor.Position;
            Rectangle z = IslaPantalla;
            bool cerca = c.X >= z.Left - 24 * s && c.X <= z.Right + 24 * s &&
                         c.Y <= z.Top + (isla.Escondida ? 1 : z.Height + 10 * s);
            if (cerca)
            {
                ultimoCerca = DateTime.Now;
                if (isla.Escondida) { isla.Esconder(false); ticksEncima = -6; } // primero aparece; abrir pide quedarse un poco más
            }
            else if (!isla.Escondida && (DateTime.Now - ultimoCerca).TotalSeconds > 1.0) isla.Esconder(true);
        }

        // Abre el notch tras ~120 ms con el ratón encima (antes dependía de un timer de 250 ms)
        void Encima(object sender, EventArgs e)
        {
            AutoOcultar();
            // Con el aviso de canción nueva en pantalla, pasar el cursor encima abre el notch enseguida
            // (no hay que esperar a que termine la animación para, por ejemplo, bajar el volumen)
            if (E.Notch && isla.ModoActual == Isla.Modo.Aviso && isla.Contiene(Cursor.Position)
                && !menu.Visible && !pantallaCompleta && (Control.MouseButtons & MouseButtons.Right) == 0)
            {
                if (++ticksEncima >= 2) { ticksEncima = 0; isla.Abrir(); }
                return;
            }
            bool sobre = IslaPantalla.Contains(Cursor.Position) && !isla.Escondida;
            if (!sobre) esperarSalida = false;
            if (E.Notch && sobre && !esperarSalida && !menu.Visible && !isla.Abierta && !pantallaCompleta
                && (Control.MouseButtons & MouseButtons.Right) == 0)
            {
                if (++ticksEncima >= 4) { ticksEncima = 0; isla.Abrir(); }
            }
            else ticksEncima = 0;
        }

        public void CambiarVolumen(int delta)
        {
            float v = audio.Volumen();
            if (v >= 0) FijarVolumen(v + 0.02f * delta / 120f);
        }

        public void FijarVolumen(float v)
        {
            v = Math.Max(0, Math.Min(1, v));
            audio.FijarVolumen(v);
            E.Volumen = v;
            if (isla.ModoActual == Isla.Modo.Abierto) { ultVol = v; E.Silencio = audio.Mudo(); ultMudo = E.Silencio; }
        }

        public void AlternarMudo()
        {
            bool m = !audio.Mudo();
            audio.FijarMudo(m);
            E.Silencio = m; ultMudo = m;
        }

        static ulong F(FILETIME f) { return ((ulong)f.hi << 32) | f.lo; }

        void ActualizarCpu()
        {
            FILETIME i, k, u;
            if (!GetSystemTimes(out i, out k, out u)) return;
            ulong idle = F(i), total = F(k) + F(u);
            ulong dIdle = idle - prevIdle, dTotal = total - prevTotal;
            if (prevTotal != 0 && dTotal > 0) cpu = (int)Math.Round(100.0 * (dTotal - dIdle) / dTotal);
            E.Cpu = cpu;
            prevIdle = idle; prevTotal = total;
        }

        void ActualizarRam()
        {
            MEMSTATUS ms = new MEMSTATUS();
            if (GlobalMemoryStatusEx(ms)) ram = (int)ms.dwMemoryLoad;
            E.Ram = ram;
        }

        void ActualizarBateria()
        {
            PowerStatus ps = SystemInformation.PowerStatus;
            if ((ps.BatteryChargeStatus & BatteryChargeStatus.NoSystemBattery) != 0 ||
                ps.BatteryChargeStatus == BatteryChargeStatus.Unknown)
            {
                E.Bateria = -1;
                return;
            }
            bool antes = E.Cargando;
            E.Bateria = (int)Math.Round(ps.BatteryLifePercent * 100);
            E.Cargando = ps.PowerLineStatus == PowerLineStatus.Online;
            if (iniciado && E.Cargando && !antes) isla.Aviso(Pintor.AVISO_CARGA);
        }

        void ActualizarRed()
        {
            int r = 0;
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    string d = (ni.Description + " " + ni.Name).ToLowerInvariant();
                    if (d.Contains("virtual") || d.Contains("hyper-v") || d.Contains("vmware") ||
                        d.Contains("vpn") || d.Contains("loopback") || d.Contains("bluetooth")) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211) { r = 2; break; }
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Ethernet ||
                        ni.NetworkInterfaceType == NetworkInterfaceType.GigabitEthernet) r = 1;
                }
            }
            catch { }
            red = r;
            E.Red = r;
            E.Senal = r == 2 ? Wlan.Senal() : -1;
        }

        static void LiberarRam()
        {
            try { GC.Collect(); EmptyWorkingSet(new IntPtr(-1)); } catch { }
        }

        // ---------- Dibujo ----------
        protected override void OnPaintBackground(PaintEventArgs e) { }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            int W = ClientSize.Width, H = ClientSize.Height;
            bool cristal = estilo == 2;
            g.Clear(cristal || E.Notch ? KEY : Color.Black);

            if (E.Notch)
            {
                float nw = pin.AnchoNotch(g);
                RectangleF n = new RectangleF((W - nw) / 2f, 0, nw, H);
                // La isla (ventana con transparencia real) dibuja el notch: aquí solo se calcula su zona
                zonaCentro = Rectangle.Round(n);
                zonaIzq = Rectangle.Empty; zonaDer = Rectangle.Empty;
                isla.MostrarCompacta();
                return;
            }

            float pad = 16 * s, pillY = 3 * s, pillH = H - 6 * s, cy = H / 2f;

            // Izquierda: hora
            string hora = DateTime.Now.ToString(segundos ? "H:mm:ss" : "H:mm");
            SizeF th = g.MeasureString(hora, pin.fHora);
            RectangleF izq = new RectangleF(pad, pillY, th.Width + 22 * s, pillH);
            if (cristal) D.Llenar(g, Color.Black, izq, pillH / 2);
            D.Texto(g, hora, pin.fHora, Color.White, izq, StringAlignment.Center, StringAlignment.Center);
            zonaIzq = Rectangle.Round(izq);

            // Centro: Isla Dinámica compacta
            float iw = pin.AnchoCompacta(g);
            RectangleF centro = new RectangleF((W - iw) / 2f, pillY, iw, pillH);
            if (!isla.Visible) pin.Compacta(g, centro, cristal ? Color.Black : ISLA);
            else D.Llenar(g, Color.Black, centro, pillH / 2);
            zonaCentro = Rectangle.Round(centro);

            // Derecha: CPU, RAM, red, batería
            string sCpu = "CPU " + cpu + "%", sRam = "RAM " + ram + "%";
            int bat = E.Bateria; bool carga = E.Cargando;
            string sBat = bat >= 0 ? bat + "%" : "";
            float gap = 10 * s;
            float wCpu = g.MeasureString(sCpu, pin.fChica).Width, wRam = g.MeasureString(sRam, pin.fChica).Width;
            float wNet = 18 * s;
            float wBatT = bat >= 0 ? g.MeasureString(sBat, pin.fChica).Width : 0;
            float wBatI = bat >= 0 ? 27 * s : 0;
            float total = wCpu + gap + wRam + gap + wNet;
            if (bat >= 0) total += gap + wBatT + 2 * s + wBatI;

            float interior = cristal ? 12 * s : 0;
            RectangleF der = new RectangleF(W - pad - total - 2 * interior, pillY, total + 2 * interior, pillH);
            if (cristal) D.Llenar(g, Color.Black, der, pillH / 2);
            zonaDer = Rectangle.Round(der);

            float x = der.X + interior;
            Etiqueta(g, sCpu, Nivel(cpu), x, cy); x += wCpu + gap;
            Etiqueta(g, sRam, Nivel(ram), x, cy); x += wRam + gap;
            if (red == 1) D.Barras(g, x + 1 * s, cy + 5 * s, s);
            else D.Wifi(g, x + wNet / 2, cy + 5 * s, red == 2, s);
            x += wNet;
            if (bat >= 0)
            {
                x += gap;
                Etiqueta(g, sBat, Color.White, x, cy); x += wBatT + 2 * s;
                D.Bateria(g, x, cy, bat, carga, s);
            }
        }

        static Color Nivel(int v)
        {
            if (v >= 90) return Col.Rojo;
            if (v >= 70) return Col.Naranja;
            return Color.White;
        }

        void Etiqueta(Graphics g, string t, Color c, float x, float cy)
        {
            SizeF sz = g.MeasureString(t, pin.fChica);
            using (SolidBrush b = new SolidBrush(c)) g.DrawString(t, pin.fChica, b, x, cy - sz.Height / 2f);
        }

        // ---------- Clics ----------
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Right) { isla.Cerrar(); MostrarMenu(); return; }
            if (e.Button != MouseButtons.Left) return;
            if (zonaIzq.Contains(e.Location)) Teclas.Win(0x4E);        // Win+N: calendario y notificaciones
            else if (zonaDer.Contains(e.Location)) Teclas.Win(0x41);   // Win+A: wifi, volumen, brillo
            else if (zonaCentro.Contains(e.Location)) isla.Alternar(); // abre la Isla
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            CambiarVolumen(e.Delta);
        }

        static void AbrirTareas()
        {
            try { Process.Start("taskmgr.exe"); } catch { }
        }

        // ---------- Menú ----------
        bool esperarSalida; // tras cerrar el menú, no reabrir la isla hasta que el ratón salga

        // Abre los "iconos ocultos" de la bandeja: Win+B enfoca la flechita y Enter la abre
        public void AbrirBandeja()
        {
            bool escondida = BarraIOS.Dock.OcultaDelTodo;
            Point donde = Cursor.Position;
            if (escondida)
            {
                // La barra se "muestra" pero totalmente transparente: solo se ve el panel de iconos
                BarraIOS.Dock.Revelada = true;
                BarraIOS.Dock.Invisible(true);
                BarraIOS.Dock.Revelar(true);
            }
            PrepararPanelIconos(donde);
            Teclas.Win(0x42);
            System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
            t.Interval = 250;
            t.Tick += delegate
            {
                t.Stop(); t.Dispose();
                Teclas.Tecla(0x0D);
                if (escondida) EsconderAlCerrarBandeja();
            };
            t.Start();
        }

        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder sb, int n);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECTV r);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr despues, int x, int y, int cx, int cy, uint flags);
        [StructLayout(LayoutKind.Sequential)] struct RECTV { public int l, t, r, b; }

        // ---------- Panel de iconos ocultos debajo del notch, sin destello ----------
        delegate void EventoVentana(IntPtr hook, uint ev, IntPtr hwnd, int idObj, int idHijo, uint hilo, uint tiempo);
        [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, EventoVentana cb, uint pid, uint tid, uint flags);
        [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr h);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll", EntryPoint = "GetWindowLong")] static extern int LeerEstiloV(IntPtr h, int idx);
        [DllImport("user32.dll", EntryPoint = "SetWindowLong")] static extern int PonerEstiloV(IntPtr h, int idx, int val);
        [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr h, int key, byte alfa, int flags);
        [DllImport("dwmapi.dll")] static extern int DwmFlush();

        EventoVentana cbPanel;
        IntPtr hookPanel;
        Point destinoPanel;
        bool panelColocado;
        readonly List<IntPtr> panelesOcultos = new List<IntPtr>();

        static bool EsPanelIconos(IntPtr h)
        {
            StringBuilder sb = new StringBuilder(64);
            GetClassName(h, sb, sb.Capacity);
            string c = sb.ToString();
            return c == "TopLevelWindowForOverflowXamlIsland" || c == "NotifyIconOverflowWindow";
        }

        void Transparente(IntPtr h, bool invisible)
        {
            try
            {
                int ex = LeerEstiloV(h, -20);
                if (invisible)
                {
                    PonerEstiloV(h, -20, ex | 0x80000);
                    SetLayeredWindowAttributes(h, 0, 0, 0x2);
                    if (!panelesOcultos.Contains(h)) panelesOcultos.Add(h);
                }
                else if ((ex & 0x80000) != 0)
                {
                    SetLayeredWindowAttributes(h, 0, 255, 0x2);
                    PonerEstiloV(h, -20, ex & ~0x80000);
                    panelesOcultos.Remove(h);
                }
            }
            catch { }
        }

        // Antes de abrirlo: el panel (si ya existe) se vuelve invisible, y se escucha a Windows
        // para colocarlo debajo del notch en el mismo instante en que aparece
        void PrepararPanelIconos(Point donde)
        {
            destinoPanel = donde;
            panelColocado = false;
            foreach (string cls in new string[] { "TopLevelWindowForOverflowXamlIsland", "NotifyIconOverflowWindow" })
            {
                IntPtr h = FindWindow(cls, null);
                if (h != IntPtr.Zero) Transparente(h, true);
            }
            if (hookPanel != IntPtr.Zero) UnhookWinEvent(hookPanel);
            uint pid = 0;
            IntPtr tray = FindWindow("Shell_TrayWnd", null);
            if (tray != IntPtr.Zero) GetWindowThreadProcessId(tray, out pid);
            cbPanel = AlMoverPanel;
            hookPanel = SetWinEventHook(0x8002, 0x800B, IntPtr.Zero, cbPanel, pid, 0, 0x0002); // mostrar … cambio de posición (Explorador)

            // Pase lo que pase, a los 2 s se deja de escuchar y el panel vuelve a ser visible
            System.Windows.Forms.Timer fin = new System.Windows.Forms.Timer();
            fin.Interval = 2000;
            fin.Tick += delegate { fin.Stop(); fin.Dispose(); TerminarPanel(); };
            fin.Start();
        }

        void AlMoverPanel(IntPtr hook, uint ev, IntPtr hwnd, int idObj, int idHijo, uint hilo, uint tiempo)
        {
            if (idObj != 0 || hwnd == IntPtr.Zero || (ev != 0x8002 && ev != 0x800B) || !EsPanelIconos(hwnd)) return;
            RECTV r;
            if (!GetWindowRect(hwnd, out r) || r.r - r.l < 20) return;
            if (!panelColocado) Transparente(hwnd, true); // por si se creó recién: invisible hasta estar en su sitio
            int w = r.r - r.l;
            Rectangle pant = Screen.FromPoint(destinoPanel).WorkingArea;
            // Centrado justo debajo del notch (que se achica al abrir el panel)
            Rectangle isl = IslaPantalla;
            int centro = isl.Width > 0 ? isl.Left + isl.Width / 2 : pant.Left + pant.Width / 2;
            int x = Math.Max(pant.Left + 8, Math.Min(pant.Right - w - 8, centro - w / 2));
            int y = IslaPantalla.Bottom + (int)(10 * s);
            if (r.l != x || r.t != y) SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, 0x0001 | 0x0004 | 0x0010);
            if (!panelColocado)
            {
                panelColocado = true;
                // Ya está en su sitio: se hace visible en el siguiente cuadro
                IntPtr h = hwnd;
                BeginInvoke((MethodInvoker)delegate { try { DwmFlush(); } catch { } Transparente(h, false); });
            }
        }

        void TerminarPanel()
        {
            if (hookPanel != IntPtr.Zero) { UnhookWinEvent(hookPanel); hookPanel = IntPtr.Zero; }
            foreach (IntPtr h in panelesOcultos.ToArray()) Transparente(h, false); // nunca se queda invisible
        }

        // Cuando se cierra el panel de iconos ocultos, la barra de Windows vuelve a esconderse
        void EsconderAlCerrarBandeja()
        {
            DateTime inicio = DateTime.Now;
            int fuera = 0;
            System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
            t.Interval = 300;
            t.Tick += delegate
            {
                StringBuilder sb = new StringBuilder(128);
                GetClassName(GetForegroundWindow(), sb, sb.Capacity);
                string c = sb.ToString();
                bool bandeja = c == "Shell_TrayWnd" || c == "TopLevelWindowForOverflowXamlIsland" ||
                               c == "NotifyIconOverflowWindow" || c == "Xaml_WindowedPopupClass";
                fuera = bandeja ? 0 : fuera + 1;
                if ((fuera >= 2 && (DateTime.Now - inicio).TotalSeconds > 1.5) || (DateTime.Now - inicio).TotalSeconds > 60)
                {
                    t.Stop(); t.Dispose();
                    BarraIOS.Dock.Revelada = false;
                    if (BarraIOS.Dock.OcultaDelTodo) BarraIOS.Dock.Revelar(false);
                    BarraIOS.Dock.Invisible(false); // la barra vuelve a ser normal (sigue escondida)
                }
            };
            t.Start();
        }

        public void MostrarMenu()
        {
            ticksEncima = 0;
            esperarSalida = true;
            MenuW11.Aplicar(menu);
            menu.Show(Cursor.Position);
        }

        void CrearMenu()
        {
            menu = new ContextMenuStrip();
            menu.Closed += delegate { esperarSalida = true; };
            ToolStripMenuItem est = new ToolStripMenuItem("Estilo");
            string[] nombres = { "Barra negra", "Barra semitransparente", "Cristal (solo pastillas)", "Notch (solo la isla, sin barra)" };
            itemsEstilo = new ToolStripMenuItem[nombres.Length];
            for (int i = 0; i < nombres.Length; i++)
            {
                int idx = i;
                itemsEstilo[i] = new ToolStripMenuItem(nombres[i]);
                itemsEstilo[i].Click += delegate { estilo = idx; AplicarEstilo(); Config.GuardarInt("Estilo2", estilo); };
                est.DropDownItems.Add(itemsEstilo[i]);
            }
            MenuW11.Radio(itemsEstilo);
            menu.Items.Add(est);

            ToolStripMenuItem fondoN = new ToolStripMenuItem("Fondo del notch");
            string[] fondos = { "Negro", "Transparente mate (oscuro)", "Transparente mate (claro)" };
            for (int i = 0; i < fondos.Length; i++)
            {
                int f = i;
                ToolStripMenuItem it = new ToolStripMenuItem(fondos[i]);
                it.Click += delegate { isla.CambiarFondo(f); };
                fondoN.DropDownItems.Add(it);
            }
            List<ToolStripMenuItem> grupoFondo = new List<ToolStripMenuItem>();
            foreach (ToolStripItem x in fondoN.DropDownItems) grupoFondo.Add((ToolStripMenuItem)x);
            MenuW11.Radio(grupoFondo.ToArray());
            fondoN.DropDownOpening += delegate
            {
                for (int i = 0; i < fondoN.DropDownItems.Count; i++)
                    ((ToolStripMenuItem)fondoN.DropDownItems[i]).Checked = i == E.NotchFondo;
            };
            menu.Items.Add(fondoN);

            ToolStripMenuItem tamano = new ToolStripMenuItem("Tamaño");
            int actual = Config.LeerInt("Tamano", 100);
            foreach (int t in new int[] { 100, 115, 125, 150, 175 })
            {
                int v = t;
                ToolStripMenuItem it = new ToolStripMenuItem(v == 100 ? "Normal (100%)" : v + "%");
                it.Checked = v == actual;
                it.Click += delegate
                {
                    if (v == Config.LeerInt("Tamano", 100)) return;
                    Config.GuardarInt("Tamano", v);
                    CambiarTamanoNotch(v);
                };
                tamano.DropDownItems.Add(it);
            }
            List<ToolStripMenuItem> grupoTam = new List<ToolStripMenuItem>();
            foreach (ToolStripItem x in tamano.DropDownItems) grupoTam.Add((ToolStripMenuItem)x);
            MenuW11.Radio(grupoTam.ToArray());
            menu.Items.Add(tamano);

            itemSeg = new ToolStripMenuItem("Mostrar segundos");
            itemSeg.Checked = segundos;
            itemSeg.Click += delegate { segundos = !segundos; itemSeg.Checked = segundos; Config.GuardarInt("Segundos", segundos ? 1 : 0); Invalidate(); };
            MenuW11.Fijo(itemSeg, null);
            menu.Items.Add(itemSeg);

            ToolStripMenuItem bandeja = new ToolStripMenuItem("Iconos ocultos (bandeja)");
            bandeja.Click += delegate { AbrirBandeja(); };
            menu.Items.Add(bandeja);

            ToolStripMenuItem proyecto = new ToolStripMenuItem("Proyecto / cronómetro…");
            proyecto.Click += delegate { ElegirProyecto(); };
            menu.Items.Add(proyecto);

            ToolStripMenuItem registro = new ToolStripMenuItem("Abrir registro de horas");
            registro.Click += delegate { Crono.AbrirRegistro(); };
            menu.Items.Add(registro);
            menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem ciudad = new ToolStripMenuItem("Ciudad del clima…");
            ciudad.Click += delegate { PedirCiudad(); };
            menu.Items.Add(ciudad);

            ToolStripMenuItem refrescar = new ToolStripMenuItem("Actualizar clima");
            refrescar.Click += delegate { Clima.Refrescar(); };
            menu.Items.Add(refrescar);

            itemInicio = new ToolStripMenuItem("Iniciar con Windows");
            itemInicio.Checked = InicioActivo();
            itemInicio.Click += delegate { CambiarInicio(!InicioActivo()); itemInicio.Checked = InicioActivo(); };
            MenuW11.Fijo(itemInicio, delegate { itemInicio.Checked = InicioActivo(); });
            menu.Items.Add(itemInicio);

            menu.Items.Add(new ToolStripSeparator());
            itemDock = new ToolStripMenuItem("Mostrar el dock");
            itemDock.Click += delegate
            {
                // Activar el dock oculta la barra de Windows; quitarlo la devuelve
                if (DockAbierto) { Config.GuardarInt("Dock2", 0); BarraIOS.Dock.BarraWindows(false); dock.Close(); }
                else { Config.GuardarInt("Dock2", 1); AbrirDock(); BarraIOS.Dock.BarraWindows(true); }
            };
            menu.Items.Add(itemDock);

            itemTaskbar = new ToolStripMenuItem("Ocultar la barra de tareas de Windows");
            itemTaskbar.Click += delegate { BarraIOS.Dock.BarraWindows(!BarraIOS.Dock.BarraWindowsOculta()); };
            menu.Items.Add(itemTaskbar);
            Action marcas = delegate
            {
                itemDock.Checked = DockAbierto;
                itemTaskbar.Checked = BarraIOS.Dock.BarraWindowsOculta();
                itemInicio.Checked = InicioActivo();
                itemSeg.Checked = segundos;
            };
            MenuW11.Fijo(itemDock, marcas);     // activar el dock también cambia la barra de Windows
            MenuW11.Fijo(itemTaskbar, marcas);
            menu.Opening += delegate { marcas(); };

            menu.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem tm = new ToolStripMenuItem("Administrador de tareas");
            tm.Click += delegate { AbrirTareas(); };
            menu.Items.Add(tm);
            ToolStripMenuItem salir = new ToolStripMenuItem("Salir");
            salir.Click += delegate { Close(); };
            menu.Items.Add(salir);

            // Versión (para saber qué compilación está corriendo)
            string comp = Compilado();
            ToolStripMenuItem version = new ToolStripMenuItem("BarraIOS v" + VERSION + (comp.Length > 0 ? " · " + comp : ""));
            version.Enabled = false;
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(version);
        }

        // Pantallas o escala cambiaron: el notch y el dock vuelven a su lugar en la pantalla principal
        void ActualizarPantallas()
        {
            try
            {
                float nuevo = E.DpiPrincipal();
                bool cambioEscala = Math.Abs(nuevo - E.Dpi) > 0.01f;
                E.Dpi = nuevo;
                CambiarTamanoNotch(Config.LeerInt("Tamano", 100)); // recalcula tamaño y posición del notch
                if (DockAbierto) dock.Reacomodar(cambioEscala);
            }
            catch { }
        }

        // Cambia el tamaño del notch al instante, sin reiniciar el programa (el dock no se toca)
        void CambiarTamanoNotch(int pct)
        {
            s = E.Dpi * Math.Max(100, Math.Min(175, pct)) / 100f;
            E.S = s;
            alto = (int)Math.Round(32 * s);
            int pestana = pin.Pestana;
            pin = new Pintor(s);
            pin.Pestana = pestana;
            MenuW11.Mantener(800); // los cambios de ventana de abajo no deben cerrar el menú
            if (IsHandleCreated) Posicionar();   // recoloca la barra / el notch con el nuevo alto
            Invalidate(); Update();              // recalcula las zonas (dónde va el notch) con el nuevo tamaño
            isla.CambiarEscala(pin);
            if (E.Notch && !pantallaCompleta && !isla.Visible) isla.MostrarCompacta();
            Invalidate();
        }

        public void ElegirProyecto()
        {
            using (ProyectoDialogo d = new ProyectoDialogo())
            {
                if (d.ShowDialog() != DialogResult.OK || d.Valor.Length == 0) return;
                if (string.Equals(d.Valor, Crono.Proyecto, StringComparison.OrdinalIgnoreCase) && !Crono.Activo) Crono.Iniciar();
                else if (!string.Equals(d.Valor, Crono.Proyecto, StringComparison.OrdinalIgnoreCase)) Crono.CambiarProyecto(d.Valor);
                Invalidate();
            }
        }

        void PedirCiudad()
        {
            using (CiudadDialogo p = new CiudadDialogo(Config.LeerTexto("Ciudad")))
            {
                if (p.ShowDialog() != DialogResult.OK) return;
                if (p.Elegido == null)
                {
                    // Detectar automáticamente por internet
                    Config.GuardarTexto("Ciudad", ""); Config.GuardarTexto("CiudadCoord", "");
                }
                else
                {
                    Config.GuardarTexto("Ciudad", p.Elegido.Nombre);
                    Config.GuardarTexto("CiudadCoord", p.Elegido.Lat.ToString(CultureInfo.InvariantCulture) + ";" + p.Elegido.Lon.ToString(CultureInfo.InvariantCulture));
                }
                lock (E.L) { E.HayClima = false; E.ClimaError = ""; E.Ciudad = p.Elegido != null ? p.Elegido.Nombre : ""; }
                Clima.Refrescar();
                Invalidate();
            }
        }

        void AplicarEstilo()
        {
            if (estilo < 0 || estilo > 3) estilo = 3;
            bool eraNotch = E.Notch;
            E.Notch = estilo == 3;
            if (estilo == 3) { BackColor = KEY; TransparencyKey = KEY; Opacity = 1.0; }
            else if (estilo == 2) { BackColor = KEY; TransparencyKey = KEY; Opacity = 0.92; }
            else { TransparencyKey = Color.Empty; BackColor = Color.Black; Opacity = estilo == 1 ? 0.72 : 1.0; }
            for (int i = 0; i < itemsEstilo.Length; i++) itemsEstilo[i].Checked = i == estilo;
            if (eraNotch != E.Notch && IsHandleCreated) { isla.Cerrar(); Registrar(); }
            Invalidate();
        }

        const string RUN = @"Software\Microsoft\Windows\CurrentVersion\Run";

        static bool InicioActivo()
        {
            try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RUN)) return k != null && k.GetValue("BarraIOS") != null; }
            catch { return false; }
        }

        static void CambiarInicio(bool activar)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RUN))
                {
                    if (activar) k.SetValue("BarraIOS", "\"" + Application.ExecutablePath + "\"");
                    else k.DeleteValue("BarraIOS", false);
                }
            }
            catch { }
        }
    }
    // =====================================================================
    //  Menú contextual con el estilo de Windows 11 (oscuro, esquinas
    //  redondeadas, iconos Fluent) y que se cierra al hacer clic fuera
    // =====================================================================
    static class MenuW11
    {
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);

        static readonly Color Fondo = Color.FromArgb(44, 44, 44);
        static readonly Color Hover = Color.FromArgb(61, 61, 61);
        static readonly Color Linea = Color.FromArgb(64, 64, 64);
        static readonly Color Texto = Color.FromArgb(255, 255, 255);
        static readonly Color TextoOff = Color.FromArgb(140, 140, 140);
        static readonly Color Acento = Color.FromArgb(96, 205, 255);

        // Iconos de la fuente Segoe Fluent Icons / Segoe MDL2 Assets
        static readonly Dictionary<string, string> glifos = new Dictionary<string, string>
        {
            { "Estilo", "" }, { "Tamaño", "" }, { "Mostrar segundos", "" },
            { "Iconos ocultos (bandeja)", "" }, { "Proyecto / cronómetro…", "" },
            { "Abrir registro de horas", "" }, { "Ciudad del clima…", "" },
            { "Actualizar clima", "" }, { "Iniciar con Windows", "" },
            { "Mostrar el dock", "" }, { "Ocultar la barra de tareas de Windows", "" },
            { "Administrador de tareas", "" }, { "Salir", "" },
            { "Abrir", "" }, { "Abrir otra ventana", "" }, { "Quitar del dock", "" },
            { "Anclar al dock", "" }, { "Desanclar del dock", "" }, { "Cerrar ventana", "" }, { "Cerrar todas las ventanas", "" }, { "Finalizar tarea", "" }, { "Restaurar", "" }, { "Minimizar", "" }, { "Maximizar", "" },
            { "Abrir mezclador de volumen", "" }, { "Configuración de sonido", "" },
            { "Tamaño del dock", "" }, { "Fondo del dock", "" }, { "Fondo del notch", "" }, { "Añadir app al dock…", "" }, { "Quitar el dock", "" },
        };

        static Font fIconos, fTexto;
        static float s = 1;

        static Font Fuente(string[] nombres, float pt)
        {
            foreach (string n in nombres)
                try { using (FontFamily f = new FontFamily(n)) return new Font(n, pt); } catch { }
            return new Font("Segoe UI", pt);
        }

        public static void Aplicar(ToolStripDropDown m)
        {
            s = E.Dpi;
            if (fTexto == null)
            {
                fTexto = Fuente(new string[] { "Segoe UI Variable Text", "Segoe UI" }, 10f);
                fIconos = Fuente(new string[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" }, 11f);
            }
            if (!(m.Renderer is Pintor)) m.Renderer = new Pintor();
            m.Font = fTexto;
            m.BackColor = Fondo;
            m.ForeColor = Texto;
            m.DropShadowEnabled = false; // la sombra la pone Windows (DWM)
            m.Padding = new Padding(0, (int)(4 * s), 0, (int)(4 * s));
            ToolStripDropDownMenu dm = m as ToolStripDropDownMenu;
            if (dm != null) { dm.ShowImageMargin = true; dm.ShowCheckMargin = false; dm.ImageScalingSize = new Size((int)(20 * s), (int)(20 * s)); }
            foreach (ToolStripItem it in m.Items)
            {
                it.ForeColor = Texto;
                ToolStripMenuItem mi = it as ToolStripMenuItem;
                if (mi == null) continue;
                mi.Padding = new Padding(0, (int)(5 * s), (int)(40 * s), (int)(5 * s)); // espacio para la marca y la flecha
                string g;
                mi.Tag = glifos.TryGetValue(mi.Text, out g) ? g : null;
                if (mi.HasDropDownItems)
                {
                    Aplicar(mi.DropDown);
                    if (!Pegados.Contains(mi)) { Pegados.Add(mi); ToolStripMenuItem padre = mi; mi.DropDownOpened += delegate { Pegar(padre); }; }
                }
            }
            if (!Preparados.Contains(m))
            {
                Preparados.Add(m);
                m.ItemClicked += (o, e) =>
                {
                    Action despues;
                    if (e.ClickedItem == null || !fijos.TryGetValue(e.ClickedItem, out despues)) return;
                    mantenerHasta = DateTime.Now.AddMilliseconds(500);
                    try { m.BeginInvoke((MethodInvoker)delegate { try { despues(); m.Invalidate(); } catch { } }); } catch { }
                };
                m.Closing += (o, e) =>
                {
                    // Clic en una opción "fija": el menú (y su submenú) se queda abierto
                    if (e.CloseReason == ToolStripDropDownCloseReason.ItemClicked && DateTime.Now < mantenerHasta) e.Cancel = true;
                    else if (DateTime.Now < protegerHasta && e.CloseReason != ToolStripDropDownCloseReason.Keyboard
                             && e.CloseReason != ToolStripDropDownCloseReason.CloseCalled) e.Cancel = true;
                };
                m.Opened += delegate { Redondear(m); if (!(m.OwnerItem != null)) { try { SetForegroundWindow(m.Handle); } catch { } Vigilar(m); } };
            }
        }

        static readonly List<ToolStripDropDown> Preparados = new List<ToolStripDropDown>();
        static readonly List<ToolStripMenuItem> Pegados = new List<ToolStripMenuItem>();

        // Windows deja un hueco grande entre el menú y su submenú: se pega al lado, como en Windows 11
        // (separación mínima y la primera opción a la altura de la opción señalada)
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECTM r);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr despues, int x, int y, int cx, int cy, uint flags);
        [StructLayout(LayoutKind.Sequential)] struct RECTM { public int l, t, r, b; }

        static void Pegar(ToolStripMenuItem mi)
        {
            ToolStripDropDown sub = mi.DropDown, padre = mi.Owner as ToolStripDropDown;
            if (sub == null || padre == null || !sub.IsHandleCreated) return;
            Colocar(mi, sub, padre);
            // WinForms a veces vuelve a ubicarlo justo después de mostrarlo: se corrige otra vez en el siguiente ciclo
            try { sub.BeginInvoke((MethodInvoker)delegate { Colocar(mi, sub, padre); }); } catch { }
        }

        static void Colocar(ToolStripMenuItem mi, ToolStripDropDown sub, ToolStripDropDown padre)
        {
            try
            {
                if (!sub.Visible) return;
                RECTM pr, sr;
                if (!GetWindowRect(padre.Handle, out pr) || !GetWindowRect(sub.Handle, out sr)) return;
                int sw = sr.r - sr.l, sh = sr.b - sr.t;
                Rectangle item = padre.RectangleToScreen(mi.Bounds);
                int sep = (int)Math.Round(3 * s);
                Rectangle pant = Screen.FromHandle(padre.Handle).WorkingArea;
                bool derecha = sr.l >= (pr.l + pr.r) / 2;
                int x = derecha ? pr.r + sep : pr.l - sw - sep;
                if (x + sw > pant.Right) x = pr.l - sw - sep;   // no cabe a la derecha
                if (x < pant.Left) x = pr.r + sep;
                int y = item.Top - sub.Padding.Top;
                y = Math.Max(pant.Top, Math.Min(pant.Bottom - sh, y));
                if (x != sr.l || y != sr.t)
                    SetWindowPos(sub.Handle, IntPtr.Zero, x, y, 0, 0, 0x0001 | 0x0004 | 0x0010); // sin cambiar tamaño, orden ni foco
            }
            catch { }
        }

        // Opciones que, al hacer clic, NO cierran el menú (activar/desactivar o elegir entre varias),
        // para poder seguir configurando. Lo demás (abrir algo, salir…) lo cierra como siempre.
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ToolStripItem, Action> fijos =
            new System.Runtime.CompilerServices.ConditionalWeakTable<ToolStripItem, Action>();
        static DateTime mantenerHasta = DateTime.MinValue, protegerHasta = DateTime.MinValue;

        // Durante un instante, ningún cierre automático del menú (p. ej. al reacomodar ventanas por un cambio de tamaño)
        public static void Mantener(int ms) { protegerHasta = DateTime.Now.AddMilliseconds(ms); }

        // despues: se ejecuta tras el clic para actualizar las marcas del menú
        public static T Fijo<T>(T it, Action despues) where T : ToolStripItem
        {
            fijos.Remove(it);
            fijos.Add(it, despues ?? delegate { });
            return it;
        }

        // Grupo de opciones donde solo una está marcada (estilo, fondo, tamaño…)
        public static void Radio(params ToolStripMenuItem[] grupo)
        {
            foreach (ToolStripMenuItem it in grupo)
            {
                ToolStripMenuItem este = it;
                Fijo(este, delegate { foreach (ToolStripMenuItem g in grupo) g.Checked = g == este; });
            }
        }

        static void Redondear(ToolStripDropDown m)
        {
            try
            {
                int v = 2; DwmSetWindowAttribute(m.Handle, 33, ref v, 4);       // esquinas redondeadas (Win 11)
                int borde = ColorTranslator.ToWin32(Linea); DwmSetWindowAttribute(m.Handle, 34, ref borde, 4); // borde
            }
            catch { }
        }

        // Cierra el menú si se hace clic en cualquier otro lugar de la pantalla
        static void Vigilar(ToolStripDropDown m)
        {
            System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
            t.Interval = 30;
            bool soltado = false;
            t.Tick += delegate
            {
                if (!m.Visible) { t.Stop(); t.Dispose(); return; }
                bool boton = (Control.MouseButtons & (MouseButtons.Left | MouseButtons.Right | MouseButtons.Middle)) != 0;
                if (!boton) { soltado = true; return; }
                if (!soltado) return; // ignora el clic que abrió el menú
                if (!Dentro(m, Cursor.Position)) { t.Stop(); t.Dispose(); m.Close(ToolStripDropDownCloseReason.AppClicked); }
            };
            t.Start();
        }

        static bool Dentro(ToolStripDropDown m, Point p)
        {
            if (m.Visible && m.Bounds.Contains(p)) return true;
            foreach (ToolStripItem it in m.Items)
            {
                ToolStripMenuItem mi = it as ToolStripMenuItem;
                if (mi != null && mi.HasDropDownItems && mi.DropDown.Visible && Dentro(mi.DropDown, p)) return true;
            }
            return false;
        }

        class Pintor : ToolStripRenderer
        {
            protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
            {
                using (SolidBrush b = new SolidBrush(Fondo)) e.Graphics.FillRectangle(b, e.AffectedBounds);
            }

            protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e) { }
            protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }

            protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                if (e.Item.Selected && e.Item.Enabled)
                {
                    RectangleF r = new RectangleF(4 * s, 1 * s, e.Item.Width - 8 * s, e.Item.Height - 2 * s);
                    D.Llenar(g, Hover, r, 4 * s);
                }
                // Opciones con icono que están activas: marca azul a la derecha (aquí se ve en todo el ancho)
                ToolStripMenuItem mi = e.Item as ToolStripMenuItem;
                if (mi != null && mi.Checked && mi.Tag is string && !mi.HasDropDownItems)
                    Marca(g, e.Item.Width - 26 * s, e.Item.Height / 2f, mi.Enabled ? Acento : TextoOff);
            }

            // Marca de verificación dibujada (no depende de ninguna fuente)
            static void Marca(Graphics g, float cx, float cy, Color c)
            {
                using (Pen p = new Pen(c, 1.8f * s))
                {
                    p.StartCap = p.EndCap = LineCap.Round;
                    p.LineJoin = LineJoin.Round;
                    g.DrawLines(p, new PointF[] {
                        new PointF(cx - 5.5f * s, cy + 0.2f * s),
                        new PointF(cx - 1.8f * s, cy + 3.8f * s),
                        new PointF(cx + 5.5f * s, cy - 4f * s) });
                }
            }

            protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
            {
                int y = e.Item.Height / 2;
                using (Pen p = new Pen(Linea, 1)) e.Graphics.DrawLine(p, 0, y, e.Item.Width, y);
            }

            protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e) { }

            protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
            {
                Graphics g = e.Graphics;
                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                using (Font f = new Font(fIconos.FontFamily, 8f))
                using (SolidBrush b = new SolidBrush(e.Item.Enabled ? Texto : TextoOff))
                using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString("", f, b, new RectangleF(e.ArrowRectangle.X - 6 * s, 0, e.ArrowRectangle.Width, e.Item.Height), sf);
            }

            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                Graphics g = e.Graphics;
                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                ToolStripMenuItem mi = e.Item as ToolStripMenuItem;
                Color c = e.Item.Enabled ? Texto : TextoOff;
                float alto = e.Item.Height;
                string glifo = mi != null ? mi.Tag as string : null;
                using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    RectangleF zonaIcono = new RectangleF(8 * s, 0, 24 * s, alto);
                    // Activas: el icono se pinta de azul (además de la marca de la derecha)
                    if (glifo != null)
                        using (SolidBrush b = new SolidBrush(mi != null && mi.Checked && mi.Enabled ? Acento : c))
                            g.DrawString(glifo, fIconos, b, zonaIcono, sf);
                    // Sin icono (opciones de Estilo, Tamaño, Fondo…): la marca va a la izquierda, en lugar del icono.
                    // Con icono, la dibuja OnRenderMenuItemBackground a la derecha.
                    if (mi != null && mi.Checked && glifo == null)
                        Marca(g, zonaIcono.X + zonaIcono.Width / 2, alto / 2, Acento);
                }
                Rectangle tr = e.TextRectangle;
                int tx = Math.Max(tr.X, (int)(42 * s)); // el texto empieza después del icono, como en Windows 11
                TextRenderer.DrawText(g, e.Text, fTexto, new Rectangle(tx, 0, tr.Width + (int)(40 * s), (int)alto), c,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            }
        }
    }

#endif
}
