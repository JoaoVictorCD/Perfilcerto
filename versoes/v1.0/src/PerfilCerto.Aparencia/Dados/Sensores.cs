using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MacShell
{
    class Sensores
    {
        [StructLayout(LayoutKind.Explicit)]
        struct PDH_VALOR
        {
            [FieldOffset(0)] public uint Status;
            [FieldOffset(8)] public double Valor;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MEMORYSTATUSEX
        {
            public uint dwLength, dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhOpenQuery(string fonte, IntPtr usuario, out IntPtr consulta);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhAddEnglishCounter(IntPtr consulta, string caminho, IntPtr usuario, out IntPtr contador);
        [DllImport("pdh.dll")] static extern int PdhCollectQueryData(IntPtr consulta);
        [DllImport("pdh.dll")] static extern int PdhCloseQuery(IntPtr consulta);
        [DllImport("pdh.dll")] static extern int PdhGetFormattedCounterValue(IntPtr contador, uint formato, IntPtr tipo, out PDH_VALOR valor);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhGetFormattedCounterArray(IntPtr contador, uint formato, ref uint tamanho, out uint quantidade, IntPtr itens);
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);

        const uint DOUBLE = 0x200, SEM_LIMITE = 0x8000;
        // Os contadores da placa de video ficam numa consulta separada: sao os mais pesados (um por motor de
        // cada programa) e nao sao lidos enquanto o PerfilCerto informa a NVIDIA
        IntPtr consulta, consultaGpu, cpuUso, cpuDesempenho, discoOcioso, redeRecebe, redeEnvia, gpuMotores, gpuMemoria;
        readonly double mhzBase;
        public readonly double VramTotalGB;

        public double Cpu, CpuGHz, MemUsadaGB, MemTotalGB, MemPct, Gpu, VramUsadaGB, Disco, RedeDown, RedeUp;

        public Sensores()
        {
            try
            {
                if (PdhOpenQuery(null, IntPtr.Zero, out consulta) != 0) { consulta = IntPtr.Zero; return; }
                cpuUso = Adicionar(@"\Processor Information(_Total)\% Processor Utility");
                cpuDesempenho = Adicionar(@"\Processor Information(_Total)\% Processor Performance");
                discoOcioso = Adicionar(@"\PhysicalDisk(_Total)\% Idle Time");
                redeRecebe = Adicionar(@"\Network Interface(*)\Bytes Received/sec");
                redeEnvia = Adicionar(@"\Network Interface(*)\Bytes Sent/sec");
                PdhCollectQueryData(consulta);
                if (PdhOpenQuery(null, IntPtr.Zero, out consultaGpu) == 0)
                {
                    gpuMotores = Adicionar(consultaGpu, @"\GPU Engine(*)\Utilization Percentage");
                    gpuMemoria = Adicionar(consultaGpu, @"\GPU Adapter Memory(*)\Dedicated Usage");
                    PdhCollectQueryData(consultaGpu);
                }
                else consultaGpu = IntPtr.Zero;
            }
            catch (Exception ex) { Programa.Log("Sensores: " + ex.Message); }

            try
            {
                using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
                    if (k != null) mhzBase = Convert.ToDouble(k.GetValue("~MHz", 0));
            }
            catch { }
            VramTotalGB = LerVramTotal();
        }

        IntPtr Adicionar(string caminho) { return Adicionar(consulta, caminho); }

        static IntPtr Adicionar(IntPtr q, string caminho)
        {
            IntPtr c;
            return PdhAddEnglishCounter(q, caminho, IntPtr.Zero, out c) == 0 ? c : IntPtr.Zero;
        }

        // Tamanho da memoria de video informado pelo driver (fica no registro)
        static double LerVramTotal()
        {
            double maior = 0;
            try
            {
                using (var classe = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"))
                {
                    if (classe == null) return 0;
                    foreach (var nome in classe.GetSubKeyNames())
                    {
                        try
                        {
                            using (var k = classe.OpenSubKey(nome))
                            {
                                if (k == null) continue;
                                object v = k.GetValue("HardwareInformation.qwMemorySize") ?? k.GetValue("HardwareInformation.MemorySize");
                                double bytes = 0;
                                if (v is long) bytes = (long)v;
                                else if (v is int) bytes = (uint)(int)v;
                                else if (v is byte[])
                                {
                                    var b = (byte[])v;
                                    bytes = b.Length >= 8 ? BitConverter.ToUInt64(b, 0) : b.Length >= 4 ? BitConverter.ToUInt32(b, 0) : 0;
                                }
                                maior = Math.Max(maior, bytes / 1073741824.0);
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
            return maior;
        }

        double Valor(IntPtr c, uint formato)
        {
            if (c == IntPtr.Zero) return 0;
            PDH_VALOR v;
            if (PdhGetFormattedCounterValue(c, DOUBLE | formato, IntPtr.Zero, out v) != 0 || v.Status > 1) return 0;
            return v.Valor;
        }

        List<KeyValuePair<string, double>> Lista(IntPtr c)
        {
            var r = new List<KeyValuePair<string, double>>();
            if (c == IntPtr.Zero) return r;
            uint tamanho = 0, n;
            PdhGetFormattedCounterArray(c, DOUBLE | SEM_LIMITE, ref tamanho, out _, IntPtr.Zero);
            if (tamanho == 0) return r;
            IntPtr buf = Marshal.AllocHGlobal((int)tamanho);
            try
            {
                if (PdhGetFormattedCounterArray(c, DOUBLE | SEM_LIMITE, ref tamanho, out n, buf) != 0) return r;
                int passo = IntPtr.Size + 16; // nome + PDH_FMT_COUNTERVALUE
                for (int i = 0; i < n; i++)
                {
                    IntPtr item = IntPtr.Add(buf, i * passo);
                    string nome = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item));
                    int status = Marshal.ReadInt32(item, IntPtr.Size);
                    double valor = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, IntPtr.Size + 8));
                    if (status <= 1 && nome != null) r.Add(new KeyValuePair<string, double>(nome, valor));
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
            return r;
        }

        // VPN, maquinas virtuais e adaptadores internos repetem o trafego da placa de verdade
        static readonly string[] redesVirtuais =
        {
            "virtual", "vethernet", "hyper-v", "vmware", "virtualbox", "loopback", "isatap", "teredo",
            "tap-", "wireguard", "tunnel", "wan miniport", "pseudo", "vpn", "npcap", "kernel debug"
        };

        static bool RedeFisica(string nome)
        {
            string n = (nome ?? "").ToLowerInvariant();
            return !redesVirtuais.Any(v => n.Contains(v));
        }

        static string Entre(string s, string ini, string fim)
        {
            int a = s.IndexOf(ini, StringComparison.Ordinal);
            if (a < 0) return "";
            a += ini.Length;
            int b = fim == null ? s.Length : s.IndexOf(fim, a, StringComparison.Ordinal);
            return b < 0 ? s.Substring(a) : s.Substring(a, b - a);
        }

        public void Ler() { Ler(true); }

        // lerGpu = false: o PerfilCerto ja informou a placa NVIDIA; Gpu e VramUsadaGB ficam como estavam
        public void Ler(bool lerGpu)
        {
            if (consulta != IntPtr.Zero)
            {
                PdhCollectQueryData(consulta);
                Cpu = Math.Min(100, Valor(cpuUso, SEM_LIMITE));
                CpuGHz = mhzBase * Valor(cpuDesempenho, SEM_LIMITE) / 100.0 / 1000.0;
                Disco = Math.Max(0, Math.Min(100, 100 - Valor(discoOcioso, 0)));
                RedeDown = Lista(redeRecebe).Where(x => RedeFisica(x.Key)).Sum(x => x.Value);
                RedeUp = Lista(redeEnvia).Where(x => RedeFisica(x.Key)).Sum(x => x.Value);
            }

            if (lerGpu && consultaGpu != IntPtr.Zero)
            {
                PdhCollectQueryData(consultaGpu);
                // Igual ao Gerenciador: por placa, soma o uso de cada tipo de motor e pega o maior
                var porMotor = new Dictionary<string, double>();
                foreach (var kv in Lista(gpuMotores))
                {
                    string chave = Entre(kv.Key, "luid_", "_phys") + "|" + Entre(kv.Key, "engtype_", null);
                    double atual;
                    porMotor.TryGetValue(chave, out atual);
                    porMotor[chave] = atual + kv.Value;
                }
                Gpu = porMotor.Count > 0 ? Math.Min(100, porMotor.Values.Max()) : 0;
                var mem = Lista(gpuMemoria);
                VramUsadaGB = mem.Count > 0 ? mem.Max(x => x.Value) / 1073741824.0 : 0;
            }

            var m = new MEMORYSTATUSEX();
            m.dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
            if (GlobalMemoryStatusEx(ref m))
            {
                MemTotalGB = m.ullTotalPhys / 1073741824.0;
                MemUsadaGB = (m.ullTotalPhys - m.ullAvailPhys) / 1073741824.0;
                MemPct = m.dwMemoryLoad;
            }
        }

        public void Fechar()
        {
            if (consulta != IntPtr.Zero) PdhCloseQuery(consulta);
            if (consultaGpu != IntPtr.Zero) PdhCloseQuery(consultaGpu);
            consulta = consultaGpu = IntPtr.Zero;
        }
    }
}
