using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;

namespace MacShell
{
    // ------------------------------------------------------------------ Tela bloqueada ou apagada
    // O Windows avisa quando a sessão é bloqueada e quando as telas apagam (por tempo ou pela tampa):
    // não é preciso ficar conferindo. Os avisos chegam a uma janela escondida, na thread da interface.
    sealed class VigiaDaTela : IDisposable
    {
        internal const int WM_POWERBROADCAST = 0x0218, WM_WTSSESSION_CHANGE = 0x02B1;
        internal const int PBT_POWERSETTINGCHANGE = 0x8013, WTS_SESSION_LOCK = 7, WTS_SESSION_UNLOCK = 8;
        // GUID_SESSION_DISPLAY_STATUS, o indicado para programas comuns: 0 apagada, 1 acesa, 2 escurecida
        internal static readonly Guid EstadoDoMonitor = new Guid("2b84c20e-ad23-4ddf-93db-05ffbd7efca5");
        const int MonitorApagado = 0, DeslocamentoTamanho = 16, DeslocamentoDados = 20;   // POWERBROADCAST_SETTING: Guid, DataLength, Data
        const int MaximoDeTentativas = 5;

        [DllImport("user32.dll", SetLastError = true)]
        static extern IntPtr RegisterPowerSettingNotification(IntPtr destino, ref Guid ajuste, int flags);
        [DllImport("user32.dll", SetLastError = true)]
        static extern bool UnregisterPowerSettingNotification(IntPtr registro);
        [DllImport("wtsapi32.dll", SetLastError = true)]
        static extern bool WTSRegisterSessionNotification(IntPtr janela, int flags);
        [DllImport("wtsapi32.dll", SetLastError = true)]
        static extern bool WTSUnRegisterSessionNotification(IntPtr janela);

        readonly HwndSource janela;
        readonly IntPtr registroEnergia;
        readonly DispatcherTimer repetir = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        bool registroSessao;
        int tentativas;

        public bool Bloqueada { get; private set; }
        public bool Apagada { get; private set; }

        /// <summary>A tela foi bloqueada, desbloqueada, apagada ou acesa.</summary>
        public event Action Mudou;

        public VigiaDaTela()
        {
            janela = new HwndSource(new HwndSourceParameters("MacShell Vigia da Tela") { Width = 0, Height = 0, WindowStyle = 0 });
            janela.AddHook(Receber);
            // Sem um dos avisos o papel animado continua funcionando, só não pausa nesse caso
            repetir.Tick += (s, e) => RegistrarSessao();
            RegistrarSessao();
            Guid ajuste = EstadoDoMonitor;
            registroEnergia = RegisterPowerSettingNotification(janela.Handle, ref ajuste, 0);   // DEVICE_NOTIFY_WINDOW_HANDLE
            if (registroEnergia == IntPtr.Zero) Falhou("tela apagada");
        }

        // Logo que o Windows abre, o serviço que dá este aviso pode ainda não ter subido (a documentação
        // cita RPC_S_INVALID_BINDING): tenta de novo em 5, 10, 20 e 40 s
        void RegistrarSessao()
        {
            repetir.Stop();
            registroSessao = WTSRegisterSessionNotification(janela.Handle, 0);       // NOTIFY_FOR_THIS_SESSION
            if (registroSessao) return;
            Falhou("tela bloqueada");
            if (++tentativas >= MaximoDeTentativas) return;
            if (tentativas > 1) repetir.Interval += repetir.Interval;
            repetir.Start();
        }

        static void Falhou(string aviso)
        {
            var erro = new Win32Exception(Marshal.GetLastWin32Error());
            Programa.Log("Vigia da tela: sem o aviso de " + aviso + " (" + erro.NativeErrorCode + ": " + erro.Message + ")");
        }

        IntPtr Receber(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool tratada)
        {
            if (msg == WM_WTSSESSION_CHANGE) AoMudarSessao((int)wParam);
            else if (msg == WM_POWERBROADCAST && (int)wParam == PBT_POWERSETTINGCHANGE && lParam != IntPtr.Zero
                     && Marshal.PtrToStructure<Guid>(lParam) == EstadoDoMonitor
                     && Marshal.ReadInt32(lParam, DeslocamentoTamanho) == sizeof(int))
                Definir(Bloqueada, Marshal.ReadInt32(lParam, DeslocamentoDados) == MonitorApagado);
            return IntPtr.Zero;
        }

        void AoMudarSessao(int motivo)
        {
            if (motivo == WTS_SESSION_LOCK) Definir(true, Apagada);
            else if (motivo == WTS_SESSION_UNLOCK) Definir(false, Apagada);
        }

        void Definir(bool bloqueada, bool apagada)
        {
            if (bloqueada == Bloqueada && apagada == Apagada) return;
            Bloqueada = bloqueada;
            Apagada = apagada;
            Mudou?.Invoke();
        }

        // Para o teste: a janela que recebe os avisos
        internal IntPtr Handle => janela.Handle;

        public void Dispose()
        {
            repetir.Stop();
            if (registroEnergia != IntPtr.Zero) UnregisterPowerSettingNotification(registroEnergia);
            if (registroSessao) WTSUnRegisterSessionNotification(janela.Handle);
            janela.RemoveHook(Receber);
            janela.Dispose();
        }
    }
}
