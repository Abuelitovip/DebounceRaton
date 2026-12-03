// Prueba automática: observa lo que deja pasar DebounceRaton (modo TEST) y se come los clics para no tocar nada.
// Uso (desde la raíz del repo):
//   csc /target:winexe /define:TEST_MODE /out:pruebas\DebounceTest.exe /resource:idiomas\es.txt,lang.es.txt /resource:idiomas\en.txt,lang.en.txt DebounceRaton.cs
//   csc /target:exe /r:System.Windows.Forms.dll /out:pruebas\Prueba.exe pruebas\Prueba.cs
//   pruebas\Prueba.exe pruebas\DebounceTest.exe
// La versión TEST lee sus tiempos de config_test.ini junto a DebounceTest.exe (p. ej. left_ms=300, left_hold=100).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

class Prueba
{
    delegate IntPtr Proc(int n, IntPtr w, IntPtr l);
    [StructLayout(LayoutKind.Sequential)] struct MS { public int x, y; public uint data, flags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] struct MI { public int dx, dy; public uint data, flags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public MI mi; }
    [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int id, Proc p, IntPtr h, uint t);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int n, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll")] static extern IntPtr GetModuleHandle(string n);
    [DllImport("user32.dll")] static extern uint SendInput(uint n, INPUT[] i, int s);

    static Proc proc; static IntPtr hook;
    static List<string> seen = new List<string>();
    static Stopwatch sw = Stopwatch.StartNew();

    static IntPtr Cb(int n, IntPtr w, IntPtr l)
    {
        if (n >= 0)
        {
            MS d = (MS)Marshal.PtrToStructure(l, typeof(MS));
            long e = d.extra.ToInt64();
            if (e == 0x7E57 || e == 0xDEB0)
            {
                int m = w.ToInt32();
                string what = m == 0x201 ? "PULSAR" : m == 0x202 ? "SOLTAR" : ("0x" + m.ToString("X"));
                lock (seen) seen.Add(string.Format("{0,6} ms  {1}{2}", sw.ElapsedMilliseconds, what, e == 0xDEB0 ? " (enviado por DebounceRaton)" : ""));
                return (IntPtr)1; // comérselo: no llega a ninguna ventana
            }
        }
        return CallNextHookEx(hook, n, w, l);
    }

    static void Send(uint flag)
    {
        INPUT[] i = new INPUT[1];
        i[0].mi.flags = flag; i[0].mi.extra = (IntPtr)0x7E57;
        SendInput(1, i, Marshal.SizeOf(typeof(INPUT)));
    }
    static void D() { Send(2); } static void U() { Send(4); }
    static void Mark(string s) { lock (seen) seen.Add("---- " + s); }

    [STAThread]
    static void Main(string[] args)
    {
        proc = Cb;
        hook = SetWindowsHookEx(14, proc, GetModuleHandle(Process.GetCurrentProcess().MainModule.ModuleName), 0);
        // arrancar el debouncer DESPUÉS: su hook va primero y el nuestro ve lo que deja pasar
        Process deb = Process.Start(args[0], "/tray");
        Thread t = new Thread(delegate ()
        {
            Thread.Sleep(1500);
            Mark("A) clic limpio: cuanto tarda en salir el soltar");
            D(); Thread.Sleep(30); Mark("soltar fisico a " + sw.ElapsedMilliseconds + " ms"); U();
            Thread.Sleep(500);
            Mark("B) tu caso: mantener, soltar falso, pulsar falso 80 ms despues, mantener, soltar real");
            D(); Thread.Sleep(600); U(); Thread.Sleep(80); D(); Thread.Sleep(600); Mark("soltar real a " + sw.ElapsedMilliseconds + " ms"); U();
            Thread.Sleep(500);
            Mark("C) mantener con rebote de 10 ms");
            D(); Thread.Sleep(400); U(); Thread.Sleep(10); D(); Thread.Sleep(400); U();
            Thread.Sleep(1000); // margen para que llegue el último soltar retenido
            Application.Exit();
        });
        t.IsBackground = true; t.Start();
        Application.Run();
        UnhookWindowsHookEx(hook);
        try { deb.Kill(); } catch { }
        foreach (string s in seen) Console.WriteLine(s);
    }
}
