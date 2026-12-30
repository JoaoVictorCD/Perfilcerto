using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using PerfilCerto.Core;

namespace PerfilCerto.Hardware;

/// <summary>De onde vêm os quadros de um programa (FrameTrace no agente; simulada nos testes).</summary>
public interface IFrameSource : IDisposable
{
    int Pid { get; }
    bool Running { get; }
    /// <summary>As horas dos quadros desde a última chamada, em unidades de 100 ns.</summary>
    long[] Drain();
}

/// <summary>
/// Os quadros que um programa entrega à tela, pelos avisos do próprio Windows (ETW), sem entrar no jogo. Vale
/// para DirectX 9 a 12; Vulkan e OpenGL só quando o driver os entrega por DXGI. Exige administrador, então roda
/// no agente. Os números dos eventos vêm da ficha dos provedores no Windows 11 (lida em 29/12/2026) e as
/// estruturas, de evntrace.h, evntcons.h e evntprov.h (SDK 10.0.26100).
/// </summary>
public sealed unsafe class FrameTrace : IFrameSource
{
    /// <summary>Nome fixo: se o agente cair, a sessão fica no Windows, e o próximo a encontra e encerra.</summary>
    public const string SessionName = "PerfilCerto-quadros";

    private static readonly Guid Dxgi = new("ca11c036-0102-4a2d-a6ad-f03cfed5d3c9");
    private static readonly Guid D3d9 = new("783aca0a-790e-4d7f-8451-aa850511c6b9");
    private const ulong EventsKeyword = 0x2;                  // "Events", o mesmo nos dois provedores
    private const ushort DxgiPresent = 42, DxgiPresentOverlay = 55, D3d9Present = 1;
    private const uint PresentTest = 0x1;                     // DXGI_PRESENT_TEST: só pergunta, não desenha
    private static readonly TimeSpan CloseWait = TimeSpan.FromSeconds(5);

    private readonly FrameLog _log = new();
    private readonly Native.EventCallback _onEvent;           // em campo: o Windows guarda o ponteiro
    private readonly ulong _session;
    private readonly ulong _reader;
    private readonly Thread _thread;
    private bool _disposed;

    public int Pid { get; }

    /// <summary>Win32Exception se o Windows recusar.</summary>
    public FrameTrace(int pid)
    {
        Pid = pid;
        _onEvent = OnEvent;
        _session = StartSession();
        try
        {
            Enable(Dxgi);
            Enable(D3d9);
            _reader = Open();
        }
        catch
        {
            StopSession();
            throw;
        }
        _thread = new Thread(() =>
        {
            int code = Native.ProcessTrace([_reader], 1, IntPtr.Zero, IntPtr.Zero);      // só volta quando a sessão termina
            if (code != 0 && code != Native.ErrorCancelled) Log.Info($"Quadros do jogo: a leitura terminou com o código {code}");
        }) { IsBackground = true, Name = "quadros-do-jogo" };
        _thread.Start();
    }

    /// <summary>A leitura ainda está de pé (outro programa com administrador pode encerrar a sessão).</summary>
    public bool Running => _thread.IsAlive;

    public long[] Drain() => _log.Drain();

    private static ulong StartSession()
    {
        int code = 0;
        for (int attempt = 1; attempt <= 2; attempt++)
        {
            byte[] properties = Properties();
            code = Native.StartTraceW(out ulong session, SessionName, properties);
            if (code == 0) return session;
            if (code != Native.ErrorAlreadyExists) break;
            StopSession();                                    // sobrou de um agente que caiu
        }
        throw new Win32Exception(code, $"O Windows não abriu a leitura de quadros (código {code}).");
    }

    /// <summary>Encerra pelo nome, exista ou não. false = o Windows recusou, e ela pode continuar aberta.</summary>
    public static bool StopSession()
    {
        int code = Native.ControlTraceW(0, SessionName, Properties(), Native.ControlStop);
        if (code is 0 or Native.ErrorSessionNotFound) return true;
        Log.Info($"Quadros do jogo: a sessão não foi encerrada (código {code})");
        return false;
    }

    private static byte[] Properties()
    {
        var p = new Native.TraceProperties
        {
            ClientContext = 1,                                // relógio de alta precisão (QPC)
            WnodeFlags = 0x00020000,                          // WNODE_FLAG_TRACED_GUID
            BufferKb = 64,
            LogFileMode = 0x100,                              // EVENT_TRACE_REAL_TIME_MODE: nada vai para o disco
            FlushSeconds = 1,
            LoggerNameOffset = (uint)Marshal.SizeOf<Native.TraceProperties>(),
        };
        int size = Marshal.SizeOf<Native.TraceProperties>() + (SessionName.Length + 1) * sizeof(char);
        p.WnodeSize = (uint)size;
        var bytes = new byte[size];                           // o Windows escreve o nome no espaço que sobra
        MemoryMarshal.Write(bytes, in p);
        return bytes;
    }

    /// <summary>Só os eventos deste processo chegam: o resto do Windows nem gera trabalho.</summary>
    private void Enable(Guid provider)
    {
        uint pid = (uint)Pid;
        var filter = new Native.FilterDescriptor { Data = (ulong)&pid, Size = sizeof(uint), Type = 0x80000004 };   // EVENT_FILTER_TYPE_PID
        var parameters = new Native.EnableParameters { Version = 2, Filters = &filter, FilterCount = 1 };
        int code = Native.EnableTraceEx2(_session, in provider, 1, 0, EventsKeyword, 0, 0, in parameters);
        if (code != 0) throw new Win32Exception(code, $"O Windows não ligou os avisos de quadro (código {code}).");
    }

    private ulong Open()
    {
        IntPtr name = Marshal.StringToHGlobalUni(SessionName);
        try
        {
            var log = new Native.TraceLogFile
            {
                LoggerName = name,
                Mode = 0x100 | 0x10000000,                    // PROCESS_TRACE_MODE_REAL_TIME | EVENT_RECORD
                Callback = Marshal.GetFunctionPointerForDelegate(_onEvent),
            };
            ulong reader = Native.OpenTraceW(ref log);
            if (reader == ulong.MaxValue)
            {
                int code = Marshal.GetLastPInvokeError();
                throw new Win32Exception(code, $"O Windows não leu os avisos de quadro (código {code}).");
            }
            return reader;
        }
        finally { Marshal.FreeHGlobal(name); }
    }

    /// <summary>Chamado pelo Windows: uma exceção aqui derrubaria o agente, então só contas sobre os dados recebidos.</summary>
    private void OnEvent(Native.EventRecord* e)
    {
        if (e->ProcessId != (uint)Pid || e->UserData == null) return;
        if (Surface(e->Provider, e->Id, e->Flags, new ReadOnlySpan<byte>(e->UserData, e->UserDataLength)) is ulong surface)
            _log.Add(surface, e->TimeStamp);
    }

    /// <summary>A superfície que recebeu o quadro; null = não é um quadro.</summary>
    public static ulong? Surface(Guid provider, ushort id, ushort headerFlags, ReadOnlySpan<byte> data)
    {
        bool dxgi = provider == Dxgi && (id is DxgiPresent or DxgiPresentOverlay);
        if (!dxgi && !(provider == D3d9 && id == D3d9Present)) return null;
        int pointer = (headerFlags & 0x20) != 0 ? 4 : 8;      // EVENT_HEADER_FLAG_32_BIT_HEADER: jogo de 32 bits
        if (data.Length < pointer + sizeof(uint)) return null;
        ulong surface = pointer == 4 ? MemoryMarshal.Read<uint>(data) : MemoryMarshal.Read<ulong>(data);
        uint flags = MemoryMarshal.Read<uint>(data[pointer..]);
        return dxgi && (flags & PresentTest) != 0 ? null : surface;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopSession();
        Native.CloseTrace(_reader);                           // com a sessão encerrada, ProcessTrace volta
        if (!_thread.Join(CloseWait)) Log.Info("Quadros do jogo: a leitura não terminou a tempo");
        GC.KeepAlive(_onEvent);
    }

    /// <summary>Tamanhos em 64 bits, conferidos nos testes: 120, 448, 112 e 48 bytes.</summary>
    public static (int Properties, int LogFile, int Record, int Parameters) Sizes =>
        (Marshal.SizeOf<Native.TraceProperties>(), Marshal.SizeOf<Native.TraceLogFile>(),
         Marshal.SizeOf<Native.EventRecord>(), Marshal.SizeOf<Native.EnableParameters>());

    private static unsafe class Native
    {
        public const int ErrorAlreadyExists = 183, ErrorSessionNotFound = 4201, ErrorCancelled = 1223;
        public const uint ControlStop = 1;

        public delegate void EventCallback(EventRecord* record);

        [StructLayout(LayoutKind.Sequential)]
        public struct TraceProperties
        {
            public uint WnodeSize, WnodeProvider;
            public ulong WnodeContext;
            public long WnodeTime;
            public Guid WnodeGuid;
            public uint ClientContext, WnodeFlags;
            public uint BufferKb, MinBuffers, MaxBuffers, MaxFileMb, LogFileMode, FlushSeconds, EnableFlags;
            public int AgeLimit;
            public uint Buffers, FreeBuffers, EventsLost, BuffersWritten, LogBuffersLost, RealTimeBuffersLost;
            public IntPtr LoggerThread;
            public uint LogFileNameOffset, LoggerNameOffset;
        }

        /// <summary>EVENT_TRACE_LOGFILEW: só os campos usados; o resto é preenchido pelo Windows.</summary>
        [StructLayout(LayoutKind.Explicit, Size = 448)]
        public struct TraceLogFile
        {
            [FieldOffset(8)] public IntPtr LoggerName;
            [FieldOffset(28)] public uint Mode;
            [FieldOffset(424)] public IntPtr Callback;
        }

        [StructLayout(LayoutKind.Explicit, Size = 112)]
        public struct EventRecord
        {
            [FieldOffset(4)] public ushort Flags;
            [FieldOffset(12)] public uint ProcessId;
            [FieldOffset(16)] public long TimeStamp;
            [FieldOffset(24)] public Guid Provider;
            [FieldOffset(40)] public ushort Id;
            [FieldOffset(86)] public ushort UserDataLength;
            [FieldOffset(96)] public byte* UserData;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct FilterDescriptor { public ulong Data; public uint Size, Type; }

        [StructLayout(LayoutKind.Sequential)]
        public struct EnableParameters
        {
            public uint Version, EnableProperty, ControlFlags;
            public Guid SourceId;
            public FilterDescriptor* Filters;
            public uint FilterCount;
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        public static extern int StartTraceW(out ulong session, string name, [In, Out] byte[] properties);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        public static extern int ControlTraceW(ulong session, string name, [In, Out] byte[] properties, uint control);
        [DllImport("advapi32.dll")]
        public static extern int EnableTraceEx2(ulong session, in Guid provider, uint control, byte level, ulong matchAny,
            ulong matchAll, uint timeoutMs, in EnableParameters parameters);
        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern ulong OpenTraceW(ref TraceLogFile log);
        [DllImport("advapi32.dll")]
        public static extern int ProcessTrace(ulong[] readers, uint count, IntPtr start, IntPtr end);
        [DllImport("advapi32.dll")]
        public static extern int CloseTrace(ulong reader);
    }
}
