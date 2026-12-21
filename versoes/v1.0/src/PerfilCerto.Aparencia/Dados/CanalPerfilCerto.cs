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
    // O PerfilCerto publica o que ja mede (perfil, temperaturas, placa NVIDIA) num pipe de mao unica, so do
    // usuario. Com ele aberto, os widgets usam esses dados em vez de medir de novo; sem ele, o MacShell mede
    // sozinho, como antes. Formato: CANAL-DE-ESTADO.md do PerfilCerto. Nada e enviado ao PerfilCerto.
    class EstadoPerfilCerto
    {
        public DateTime Recebido;
        public string Perfil, PerfilNome, Teste, TrocandoPara, GpuEstado;
        public double? CpuTemp, GpuTemp, GpuUso, VramMb, VramTotalMb, LimiteCarga;

        public bool Ocupado { get { return Teste != null || TrocandoPara != null; } }
    }

    static class CanalPerfilCerto
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool WaitNamedPipe(string nome, uint ms);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint pid);

        static EstadoPerfilCerto ultimo;
        static Thread leitor;
        static bool avisouErro;

        // null quando o PerfilCerto esta fechado ou parou de mandar dados ha mais de 6 s
        public static EstadoPerfilCerto Atual
        {
            get
            {
                var e = Volatile.Read(ref ultimo);
                return e != null && (DateTime.Now - e.Recebido).TotalSeconds < 6 ? e : null;
            }
        }

        public static void Iniciar()
        {
            if (leitor != null) return;
            leitor = new Thread(Ouvir) { IsBackground = true, Name = "canal-perfilcerto", Priority = ThreadPriority.BelowNormal };
            leitor.Start();
        }

        static void Ouvir()
        {
            string nome;
            try
            {
                using (var id = System.Security.Principal.WindowsIdentity.GetCurrent())
                    nome = "PerfilCerto.estado." + (id.User != null ? id.User.Value : "sem-usuario");
            }
            catch (Exception ex) { Programa.Log("Canal do PerfilCerto: " + ex.Message); return; }

            bool conectado = false;
            while (true)
            {
                try
                {
                    // WaitNamedPipe responde na hora quando o pipe nao existe (Connect ficaria girando ate o prazo)
                    if (WaitNamedPipe(@"\\.\pipe\" + nome, 1000))
                        using (var pipe = new System.IO.Pipes.NamedPipeClientStream(".", nome, System.IO.Pipes.PipeDirection.In))
                        {
                            pipe.Connect(2000);
                            if (DoPerfilCerto(pipe))
                            {
                                if (!conectado) Programa.Log("Canal do PerfilCerto: conectado");
                                conectado = true;
                                using (var r = new StreamReader(pipe, new UTF8Encoding(false)))
                                {
                                    string linha;
                                    while ((linha = r.ReadLine()) != null)
                                    {
                                        var e = Interpretar(linha);
                                        if (e != null) Volatile.Write(ref ultimo, e);
                                    }
                                }
                            }
                        }
                }
                catch (TimeoutException) { }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (Exception ex) { Programa.Log("Canal do PerfilCerto: " + ex.Message); }
                Volatile.Write(ref ultimo, null);
                Thread.Sleep(10000); // PerfilCerto fechado: tenta de novo a cada 10 s
            }
        }

        // So aceita dados do proprio PerfilCerto (outro programa poderia criar um pipe com o mesmo nome)
        static bool DoPerfilCerto(System.IO.Pipes.NamedPipeClientStream pipe)
        {
            uint pid;
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out pid)) return false;
            string caminho = Native.CaminhoProcesso(pid);
            return caminho != null && Path.GetFileName(caminho).IndexOf("perfilcerto", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        internal static EstadoPerfilCerto Interpretar(string linha)
        {
            try
            {
                var d = JsonSimples.Ler(linha) as Dictionary<string, object>;
                if (d == null || Num(d, "v") == null) return null;
                var cpu = Obj(d, "cpu");
                var gpu = Obj(d, "gpu");
                var energia = Obj(d, "energia");
                // A hora da medicao (e nao a da chegada): ao conectar, a primeira mensagem pode ser antiga
                DateTime hora;
                if (!DateTime.TryParseExact(Txt(d, "hora"), "yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out hora) ||
                    hora > DateTime.Now.AddSeconds(5)) hora = DateTime.Now;
                return new EstadoPerfilCerto
                {
                    Recebido = hora,
                    Perfil = Txt(d, "perfil"),
                    PerfilNome = Txt(d, "perfil_nome"),
                    Teste = Txt(d, "teste"),
                    TrocandoPara = Txt(d, "trocando_para"),
                    GpuEstado = Txt(gpu, "estado"),
                    CpuTemp = Num(cpu, "temp"),
                    GpuTemp = Num(gpu, "temp"),
                    GpuUso = Num(gpu, "uso"),
                    VramMb = Num(gpu, "vram_mb"),
                    VramTotalMb = Num(gpu, "vram_total_mb"),
                    LimiteCarga = Num(energia, "limite")
                };
            }
            catch (Exception ex)
            {
                if (!avisouErro) Programa.Log("Canal do PerfilCerto: mensagem invalida: " + ex.Message);
                avisouErro = true;
                return null;
            }
        }

        static Dictionary<string, object> Obj(Dictionary<string, object> d, string k)
        {
            object v;
            return d != null && d.TryGetValue(k, out v) ? v as Dictionary<string, object> : null;
        }

        static string Txt(Dictionary<string, object> d, string k)
        {
            object v;
            return d != null && d.TryGetValue(k, out v) ? v as string : null;
        }

        static double? Num(Dictionary<string, object> d, string k)
        {
            object v;
            if (d == null || !d.TryGetValue(k, out v) || !(v is double)) return null;
            return (double)v;
        }
    }
}
