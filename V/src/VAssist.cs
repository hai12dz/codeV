// =============================================================================
//  VAssist - chuot phai -> CHO dao chem xong -> moi bam V
// -----------------------------------------------------------------------------
//  Cung kien truc voi BhopAssist (..\..\src\BhopAssist.cs), chi khac viec lam:
//
//     BhopAssist : bat trigger -> ban phim nhay theo NHIP lap lai
//     VAssist    : moi cu click chuot phai -> DUNG MOT lan bam V, tre delay_ms
//
//        t = 0           ban bam chuot phai (tay that). Dao bat dau chem.
//        t = delay_ms    tool bam V xuong   <- luc nay dao da chem xong
//        t = + hold_ms   tool nha V
//
//  chain = buffer / hold: tool lo ca cu click KE TIEP, ban khoi phai spam:
//
//        t = delay_ms + next_ms   tool TU click chuot phai -> nhat chem moi
//                                 (neu ban da click trong luc vong truoc dang
//                                 chay, hoac dang giu chuot o che do hold)
//
//     buffer: click trong luc mot vong dang chay duoc NHO lai; toi moc tool click
//     dung luc. Moc V cua vong sau tinh tu click cua chinh tool, nen khong lech
//     nhu khi ban spam. click_through = true: click / giu van vao game NGAY (giu
//     la giu ngay). false: tool nuot toi moc, ban con giu thi tool giu theo.
//     hold: chuot phai bi nuot, game chi thay click cua tool.
//
//  v_button = MOUSE1: chuot trai = go phim V, y nhu ban bam V tren ban phim, khi
//  tool BAT. Moi lan nhan = MOT cu cham V (giu hold_ms roi tu nha). Tach biet hoan
//  toan voi V tu dong sau nhat chem: tool khong doi gi khi ban tu bam V.
//
//  Van la "lam o ngoai": nghe chuot/phim bang low-level hook, bam V bang
//  SendInput. KHONG doc/ghi bo nho game, KHONG inject DLL, KHONG hook ham game.
//  Vi vay tool KHONG BIET dao chem xong luc nao - no chi dem dong ho tu luc
//  ban click. delay_ms la con so ban tune (NUMPLUS / NUMMINUS ngay trong game).
//
//  CANH BAO: game online coi macro la gian lan. Tool nay khong che giau gi ca,
//  dung o dau la tu chiu rui ro khoa tai khoan.
//
//  Nhung cho de sai, da xu ly:
//    * Click o cua so khac (Discord, desktop...) khong sinh ra V.
//    * Alt-tab ra trong luc V dang cho -> huy, khong bam V vao cua so khac.
//    * Click lai giua chung -> dem lai tu click moi nhat (reclick = restart)
//      -> V khong bao gio den SOM hon delay_ms sau click cuoi.
//    * Thread hook KHONG ghi console. Ghi console bi treo khi ban boi den chu
//      trong cua so console, ma hook treo qua ~300 ms la Windows go hook ra.
//      Moi dong log di qua hang doi, mot thread rieng ghi.
//    * Hook chuot bo qua WM_MOUSEMOVE ngay tu ma message: chuot gaming bao vi
//      tri 1000 lan/giay, hook cham la chuot trong game tre theo.
//    * Thoat (F12, Ctrl+C) dung luc dang giu V -> go hook, cho thread ban nha V
//      ra roi moi thoat. Process chet giua chung thi V ket o trang thai giu.
// =============================================================================
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace VAssist
{
    // =========================================================================
    //  PHAN 1: Win32 interop
    // =========================================================================
    internal static class Native
    {
        public const int WH_KEYBOARD_LL = 13;
        public const int WH_MOUSE_LL = 14;

        public const int WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101;
        public const int WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105;
        public const int WM_MOUSEMOVE = 0x0200;
        public const int WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202;
        public const int WM_RBUTTONDOWN = 0x0204, WM_RBUTTONUP = 0x0205;
        public const int WM_MBUTTONDOWN = 0x0207, WM_MBUTTONUP = 0x0208;
        public const int WM_XBUTTONDOWN = 0x020B, WM_XBUTTONUP = 0x020C;
        public const uint WM_QUIT = 0x0012;

        // Bit "input nay do phan mem ban ra". Dung de chi tin click/phim tu tay that.
        public const uint LLKHF_INJECTED = 0x10;
        public const uint LLMHF_INJECTED = 0x01;

        public const uint INPUT_MOUSE = 0;
        public const uint INPUT_KEYBOARD = 1;
        public const uint MOUSEEVENTF_LEFTDOWN = 0x0002, MOUSEEVENTF_LEFTUP = 0x0004;
        public const uint MOUSEEVENTF_RIGHTDOWN = 0x0008, MOUSEEVENTF_RIGHTUP = 0x0010;
        public const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020, MOUSEEVENTF_MIDDLEUP = 0x0040;
        public const uint MOUSEEVENTF_XDOWN = 0x0080, MOUSEEVENTF_XUP = 0x0100;
        public const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
        public const uint KEYEVENTF_KEYUP = 0x0002;
        public const uint KEYEVENTF_SCANCODE = 0x0008;
        public const uint MAPVK_VK_TO_VSC = 0;

        // Chu ky nhet vao dwExtraInfo de nhan ra V do chinh tool ban.
        // KHAC BhopAssist (0x1BADB002) -> chay hai tool cung luc van phan biet duoc.
        public static readonly IntPtr SIGNATURE = new IntPtr(0x56A55E57);

        public delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int x; public int y; }

        [StructLayout(LayoutKind.Sequential)]
        public struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MSLLHOOKSTRUCT
        {
            public POINT pt;
            public uint mouseData;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct HARDWAREINPUT
        {
            public uint uMsg;
            public ushort wParamL;
            public ushort wParamH;
        }

        // MOUSEINPUT phai co mat trong union du ta chi ban phim: no lon nhat, quyet
        // dinh sizeof(INPUT). Thieu no thi cbSize sai va SendInput tu choi het.
        [StructLayout(LayoutKind.Explicit)]
        public struct InputUnion
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
            [FieldOffset(0)] public HARDWAREINPUT hi;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct INPUT
        {
            public uint type;
            public InputUnion U;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public POINT pt;
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll")]
        public static extern uint MapVirtualKey(uint uCode, uint uMapType);

        [DllImport("user32.dll")]
        public static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        public static extern IntPtr WindowFromPoint(POINT pt);

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        public static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

        [DllImport("user32.dll")]
        public static extern bool TranslateMessage(ref MSG lpMsg);

        [DllImport("user32.dll")]
        public static extern IntPtr DispatchMessage(ref MSG lpMsg);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool PostThreadMessage(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll")]
        public static extern uint GetCurrentThreadId();

        [DllImport("kernel32.dll", CharSet = CharSet.Auto)]
        public static extern IntPtr GetModuleHandle(string lpModuleName);

        // Nang do phan giai timer he thong len 1 ms - bat buoc neu muon dem gio chinh xac.
        [DllImport("winmm.dll")] public static extern uint timeBeginPeriod(uint uPeriod);
        [DllImport("winmm.dll")] public static extern uint timeEndPeriod(uint uPeriod);

        // Windows 10/11 "power throttling": tien trinh chay NEN (luc choi thi tool luon o
        // nen, game o truoc) co the bi ha toc do va bi bo qua timeBeginPeriod -> hen gio
        // tre them vai ms. Xin khong bi ap dung.
        public const int ProcessPowerThrottling = 4;
        public const uint PROCESS_POWER_THROTTLING_CURRENT_VERSION = 1;
        public const uint PROCESS_POWER_THROTTLING_EXECUTION_SPEED = 0x1;
        public const uint PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION = 0x4;

        [StructLayout(LayoutKind.Sequential)]
        public struct PROCESS_POWER_THROTTLING_STATE
        {
            public uint Version;
            public uint ControlMask;
            public uint StateMask;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetProcessInformation(IntPtr hProcess, int infoClass,
            ref PROCESS_POWER_THROTTLING_STATE info, int size);

        [DllImport("kernel32.dll")]
        public static extern IntPtr GetCurrentProcess();
    }

    // =========================================================================
    //  PHAN 2: Mot "nut" - phim ban phim hoac nut chuot
    // =========================================================================
    internal enum BindKind { None, Key, MouseButton }

    internal struct Bind
    {
        public BindKind Kind;
        public int Code;      // Key: ma VK | MouseButton: 1..5
        public string Name;

        public bool IsNone { get { return Kind == BindKind.None; } }
        public bool IsMouse { get { return Kind == BindKind.MouseButton; } }

        // Mot ma VK chung cho ca phim lan nut chuot (chuot phai = VK_RBUTTON 0x02).
        // Hook va polling deu quy ve ma nay, nen logic phia sau chi so mot so nguyen.
        public int Vk
        {
            get
            {
                if (Kind == BindKind.Key) return Code;
                if (Kind == BindKind.MouseButton) return Keys.MouseVk(Code);
                return 0;
            }
        }

        public bool Is(int vk) { return Kind != BindKind.None && Vk == vk; }

        public override string ToString() { return IsNone ? "(khong)" : Name; }
    }

    internal static class Keys
    {
        private static readonly Dictionary<string, int> Table = BuildTable();

        private static Dictionary<string, int> BuildTable()
        {
            var d = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            d["SPACE"] = 0x20; d["ENTER"] = 0x0D; d["TAB"] = 0x09; d["ESC"] = 0x1B;
            d["BACKSPACE"] = 0x08; d["CAPSLOCK"] = 0x14; d["PAUSE"] = 0x13; d["SCROLLLOCK"] = 0x91;
            d["SHIFT"] = 0x10; d["CTRL"] = 0x11; d["ALT"] = 0x12;
            d["LSHIFT"] = 0xA0; d["RSHIFT"] = 0xA1;
            d["LCTRL"] = 0xA2; d["RCTRL"] = 0xA3;
            d["LALT"] = 0xA4; d["RALT"] = 0xA5;
            d["LEFT"] = 0x25; d["UP"] = 0x26; d["RIGHT"] = 0x27; d["DOWN"] = 0x28;
            d["INSERT"] = 0x2D; d["DELETE"] = 0x2E; d["HOME"] = 0x24; d["END"] = 0x23;
            d["PAGEUP"] = 0x21; d["PAGEDOWN"] = 0x22;
            d["NUMPLUS"] = 0x6B; d["NUMMINUS"] = 0x6D; d["NUMSTAR"] = 0x6A;
            d["NUMSLASH"] = 0x6F; d["NUMDOT"] = 0x6E;
            d["TILDE"] = 0xC0;                                                   // phim ` ~
            for (int i = 1; i <= 24; i++) d["F" + i] = 0x6F + i;               // F1 = 0x70 .. F24 = 0x87
            for (char c = 'A'; c <= 'Z'; c++) d[c.ToString()] = c;             // 'V' = 0x56
            for (char c = '0'; c <= '9'; c++) d[c.ToString()] = c;
            for (int i = 0; i <= 9; i++) d["NUM" + i] = 0x60 + i;
            return d;
        }

        public static int MouseVk(int button)
        {
            switch (button)
            {
                case 1: return 0x01;   // VK_LBUTTON
                case 2: return 0x02;   // VK_RBUTTON
                case 3: return 0x04;   // VK_MBUTTON
                case 4: return 0x05;   // VK_XBUTTON1
                case 5: return 0x06;   // VK_XBUTTON2
            }
            return 0;
        }

        public static Bind FromVk(int vk, string name)
        {
            var b = new Bind();
            b.Kind = BindKind.Key; b.Code = vk; b.Name = name;
            return b;
        }

        public static Bind Parse(string s)
        {
            var b = new Bind();
            if (s == null) return b;
            s = s.Trim();
            b.Name = s.ToUpperInvariant();
            if (b.Name.Length == 0 || b.Name == "NONE" || b.Name == "-") { b.Kind = BindKind.None; return b; }

            if (b.Name.StartsWith("MOUSE", StringComparison.Ordinal))
            {
                int n;
                if (int.TryParse(b.Name.Substring(5), out n) && n >= 1 && n <= 5)
                { b.Kind = BindKind.MouseButton; b.Code = n; return b; }
            }

            int vk;
            if (Table.TryGetValue(b.Name, out vk)) { b.Kind = BindKind.Key; b.Code = vk; return b; }
            throw new FormatException("Khong hieu ten phim: '" + s + "'");
        }

        public static Bind[] ParseList(string s)
        {
            var list = new List<Bind>();
            if (string.IsNullOrEmpty(s)) return list.ToArray();
            foreach (string part in s.Split(','))
            {
                Bind b = Parse(part);
                if (!b.IsNone) list.Add(b);
            }
            return list.ToArray();
        }

        public static string Names(Bind[] list)
        {
            if (list.Length == 0) return "(khong)";
            var parts = new string[list.Length];
            for (int i = 0; i < list.Length; i++) parts[i] = list[i].Name;
            return string.Join(", ", parts);
        }
    }

    // =========================================================================
    //  PHAN 3: Config
    // =========================================================================
    internal enum StartFrom { Down, Up }
    internal enum ReclickMode { Restart, Ignore }
    internal enum ChainMode { Off, Buffer, Hold }
    internal enum AutoMode { Toggle, Hold }

    internal sealed class Config
    {
        public const int DELAY_MAX = 5000;
        public const int NEXT_MAX = 3000;

        public Bind TriggerKey;        // MOUSE2 = chuot phai
        public Bind TriggerButton;     // phim nay = trigger_key (vd F = chuot phai) khi tool BAT. NONE = khong
        public Bind AutoKey;           // phim AUTO: tool tu chem -> V -> chem... khong can bam tay. NONE = khong
        public AutoMode Auto;          // toggle: an bat / an tat | hold: giu thi chay, buong thi dung
        public StartFrom From;         // dem gio tu luc nhan xuong hay luc nha ra
        public int DelayMs;            // cho dao chem xong (chain bat: nhat do TOOL click)
        public int DelayFirstMs;       // chain bat: nhat do BAN click (mo dau). 0 = dung DelayMs
        public Bind FirstUpKey;
        public Bind FirstDownKey;
        public ReclickMode Reclick;    // click lai trong luc V dang cho (chain = off)

        public ChainMode Chain;        // ai lo cu click KE TIEP: ban (off) hay tool (buffer / hold)
        public bool ClickThrough;      // buffer: chuot phai trong luc vong chay van vao game ngay (giu la giu ngay)
        public int NextMs;             // tu luc V xuong toi luc tool click chem tiep
        public Bind NextUpKey;
        public Bind NextDownKey;
        public Bind VButton;           // nut nay = V khi tool BAT (vd chuot trai). NONE = khong doi
        public int VButtonMs;          // moi cu cham V cua v_button dai bao lau (tach khoi hold_ms)

        public Bind EmitKey;           // V
        public double HoldMs;
        public double ResumeMs;        // AUTO: ban buong chuot phai -> cho bao lau roi tool click lai
        public int PressCount;
        public double PressGapMs;
        public string SendMode;        // scancode | vk | both

        public Bind ToggleKey;
        public bool StartArmed;
        public Bind[] ArmKeys;
        public Bind[] DisarmKeys;
        public Bind PanicKey;

        public Bind DelayUpKey;
        public Bind DelayDownKey;
        public int DelayStepMs;
        public bool SaveTuning;

        public double GameFps;         // fps THAP NHAT trong game - de canh bao va --probe
        public string[] TargetProcess; // rong = moi cua so
        public bool RequireFocus;
        public string TriggerSource;   // auto | hook | poll
        public bool AcceptInjected;
        public bool Verbose;

        public double FrameMs { get { return 1000.0 / GameFps; } }

        // Ca chuoi bam (neu press_count > 1) keo dai bao lau.
        public double BurstMs { get { return PressCount * HoldMs + (PressCount - 1) * PressGapMs; } }

        public static Config Load(string path)
        {
            Dictionary<string, string> raw = ReadIni(path);
            var c = new Config();

            c.TriggerKey = Keys.Parse(Str(raw, "trigger_key", "MOUSE2"));
            if (c.TriggerKey.IsNone) throw new FormatException("trigger_key khong duoc de NONE.");
            c.TriggerButton = Keys.Parse(Str(raw, "trigger_button", "NONE"));
            c.AutoKey = Keys.Parse(Str(raw, "auto_key", "NONE"));
            string am = Str(raw, "auto_mode", "toggle").ToLowerInvariant();
            if (am != "toggle" && am != "hold")
                throw new FormatException("auto_mode chi nhan toggle | hold (dang la '" + am + "').");
            c.Auto = am == "hold" ? AutoMode.Hold : AutoMode.Toggle;
            string sf = Str(raw, "start_from", "down").ToLowerInvariant();
            if (sf != "down" && sf != "up")
                throw new FormatException("start_from chi nhan down | up (dang la '" + sf + "').");
            c.From = sf == "up" ? StartFrom.Up : StartFrom.Down;
            c.DelayMs = (int)Math.Round(Clamp(Num(raw, "delay_ms", 700), 0, DELAY_MAX));
            c.DelayFirstMs = (int)Math.Round(Clamp(Num(raw, "delay_first_ms", 0), 0, DELAY_MAX));
            c.FirstUpKey = Keys.Parse(Str(raw, "first_up_key", "NUM9"));
            c.FirstDownKey = Keys.Parse(Str(raw, "first_down_key", "NUM6"));
            string rc = Str(raw, "reclick", "restart").ToLowerInvariant();
            if (rc != "restart" && rc != "ignore")
                throw new FormatException("reclick chi nhan restart | ignore (dang la '" + rc + "').");
            c.Reclick = rc == "ignore" ? ReclickMode.Ignore : ReclickMode.Restart;

            string ch = Str(raw, "chain", "off").ToLowerInvariant();
            if (ch != "off" && ch != "buffer" && ch != "hold")
                throw new FormatException("chain chi nhan off | buffer | hold (dang la '" + ch + "').");
            c.Chain = ch == "buffer" ? ChainMode.Buffer : (ch == "hold" ? ChainMode.Hold : ChainMode.Off);
            c.ClickThrough = Bool(raw, "click_through", true);
            c.NextMs = (int)Math.Round(Clamp(Num(raw, "next_ms", 200), 0, NEXT_MAX));
            c.NextUpKey = Keys.Parse(Str(raw, "next_up_key", "NUMSTAR"));
            c.NextDownKey = Keys.Parse(Str(raw, "next_down_key", "NUMSLASH"));
            c.VButton = Keys.Parse(Str(raw, "v_button", "NONE"));
            c.VButtonMs = (int)Math.Round(Clamp(Num(raw, "v_button_ms", 40), 5, 1000));

            c.EmitKey = Keys.Parse(Str(raw, "emit_key", "V"));
            if (c.EmitKey.Kind != BindKind.Key)
                throw new FormatException("emit_key phai la phim ban phim (vd V), khong phai nut chuot / NONE.");
            c.HoldMs = Clamp(Num(raw, "hold_ms", 50), 1, 1000);
            // Khong co dong resume_ms (config cu) -> giu hanh vi cu: cho hold_ms.
            double rs = Num(raw, "resume_ms", -1);
            c.ResumeMs = rs < 0 ? c.HoldMs : Clamp(rs, 0, 1000);
            c.PressCount = (int)Clamp(Num(raw, "press_count", 1), 1, 10);
            c.PressGapMs = Clamp(Num(raw, "press_gap_ms", 50), 1, 1000);
            c.SendMode = Str(raw, "send_mode", "scancode").ToLowerInvariant();
            if (c.SendMode != "scancode" && c.SendMode != "vk" && c.SendMode != "both")
                throw new FormatException("send_mode chi nhan scancode | vk | both.");

            c.ToggleKey = Keys.Parse(Str(raw, "toggle_key", "F8"));
            c.StartArmed = Bool(raw, "start_armed", true);
            c.ArmKeys = Keys.ParseList(Str(raw, "arm_keys", ""));
            c.DisarmKeys = Keys.ParseList(Str(raw, "disarm_keys", ""));
            c.PanicKey = Keys.Parse(Str(raw, "panic_key", "F12"));

            c.DelayUpKey = Keys.Parse(Str(raw, "delay_up_key", "NUMPLUS"));
            c.DelayDownKey = Keys.Parse(Str(raw, "delay_down_key", "NUMMINUS"));
            c.DelayStepMs = (int)Clamp(Num(raw, "delay_step_ms", 10), 1, 500);
            c.SaveTuning = Bool(raw, "save_tuning", true);

            c.GameFps = Clamp(Num(raw, "game_fps", 60), 10, 1000);
            c.TargetProcess = ParseTargets(Str(raw, "target_process", ""));
            c.RequireFocus = Bool(raw, "require_focus", true);
            c.TriggerSource = Str(raw, "trigger_source", "auto").ToLowerInvariant();
            if (c.TriggerSource != "auto" && c.TriggerSource != "hook" && c.TriggerSource != "poll")
                throw new FormatException("trigger_source chi nhan auto | hook | poll.");
            c.AcceptInjected = Bool(raw, "accept_injected", false);
            c.Verbose = Bool(raw, "verbose", true);
            return c;
        }

        private static Dictionary<string, string> ReadIni(string path)
        {
            var raw = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (!File.Exists(path)) return raw;
            foreach (string lineRaw in File.ReadAllLines(path))
            {
                string line = StripComment(lineRaw).Trim();
                if (line.Length == 0) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                raw[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
            }
            return raw;
        }

        private static readonly char[] CommentChars = new char[] { '#', ';' };

        private static string StripComment(string line)
        {
            int cut = line.IndexOfAny(CommentChars);
            return cut >= 0 ? line.Substring(0, cut) : line;
        }

        // Ghi lai gia tri cua MOT khoa. Giu nguyen moi dong khac, moi chu thich, ca
        // khoang trang canh cot. Khong co dong do thi them vao cuoi file.
        public static void SaveValue(string path, string key, string value)
        {
            var lines = new List<string>(File.Exists(path) ? File.ReadAllLines(path) : new string[0]);
            bool found = false;
            for (int i = 0; i < lines.Count; i++)
            {
                string l = lines[i];
                int cut = l.IndexOfAny(CommentChars);
                string body = cut >= 0 ? l.Substring(0, cut) : l;
                string comment = cut >= 0 ? l.Substring(cut) : "";
                int eq = body.IndexOf('=');
                if (eq <= 0) continue;
                if (!body.Substring(0, eq).Trim().Equals(key, StringComparison.OrdinalIgnoreCase)) continue;
                lines[i] = body.Substring(0, eq + 1) + " " + value + (comment.Length > 0 ? "   " + comment : "");
                found = true;
            }
            if (!found) lines.Add(key + " = " + value);
            File.WriteAllLines(path, lines.ToArray());
        }

        private static string[] ParseTargets(string s)
        {
            var list = new List<string>();
            foreach (string part in s.Split(','))
            {
                string t = part.Trim();
                if (t.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) t = t.Substring(0, t.Length - 4);
                if (t.Length > 0) list.Add(t);
            }
            return list.ToArray();
        }

        private static string Str(Dictionary<string, string> d, string k, string dflt)
        { string v; return d.TryGetValue(k, out v) && v.Length > 0 ? v : dflt; }

        private static double Num(Dictionary<string, string> d, string k, double dflt)
        {
            string v; double r;
            if (d.TryGetValue(k, out v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out r)) return r;
            return dflt;
        }

        private static bool Bool(Dictionary<string, string> d, string k, bool dflt)
        {
            string v;
            if (!d.TryGetValue(k, out v) || v.Length == 0) return dflt;
            v = v.Trim().ToLowerInvariant();
            return v == "1" || v == "true" || v == "yes" || v == "on";
        }

        private static double Clamp(double v, double lo, double hi)
        { return v < lo ? lo : (v > hi ? hi : v); }
    }

    // =========================================================================
    //  PHAN 4: Log - KHONG BAO GIO block nguoi goi
    // -------------------------------------------------------------------------
    //  Console.WriteLine co the treo: chi can ban boi den chu trong cua so
    //  console (QuickEdit) la moi lenh ghi dung lai cho toi khi bo chon. Neu cai
    //  dang ghi la thread hook, Windows go hook sau ~300 ms; neu la thread ban,
    //  V den tre. Vi vay sau khi khoi dong xong, moi dong log, doi tieu de va ghi
    //  file deu xep hang cho mot thread rieng lam.
    // =========================================================================
    internal static class Log
    {
        private static readonly object _con = new object();
        private static BlockingCollection<Action> _q;
        private static volatile bool _async;

        public static void StartAsync()
        {
            _q = new BlockingCollection<Action>(new ConcurrentQueue<Action>(), 4096);
            var t = new Thread(Pump);
            t.IsBackground = true;
            t.Name = "log";
            t.Start();
            _async = true;
        }

        private static void Pump()
        {
            foreach (Action a in _q.GetConsumingEnumerable())
            {
                try { a(); } catch { }
            }
        }

        public static void Post(Action a)
        {
            if (_async) _q.TryAdd(a);          // hang doi day -> bo, khong bao gio cho
            else { try { a(); } catch { } }
        }

        public static void Say(string s) { Post(delegate { Write(s, null); }); }
        public static void Warn(string s) { Post(delegate { Write("[!] " + s, ConsoleColor.Yellow); }); }
        public static void Title(string s) { Post(delegate { try { Console.Title = s; } catch { } }); }

        private static void Write(string s, ConsoleColor? color)
        {
            lock (_con)
            {
                if (color.HasValue)
                {
                    ConsoleColor old = Console.ForegroundColor;
                    Console.ForegroundColor = color.Value;
                    Console.WriteLine(s);
                    Console.ForegroundColor = old;
                }
                else Console.WriteLine(s);
            }
        }

        // Cho hang doi ghi het (luc thoat).
        public static void Flush(int timeoutMs)
        {
            if (!_async) return;
            var done = new ManualResetEvent(false);
            if (_q.TryAdd(delegate { done.Set(); })) done.WaitOne(timeoutMs);
        }
    }

    // =========================================================================
    //  PHAN 5: Bam phim / nut chuot bang SendInput
    // =========================================================================
    internal interface IPress
    {
        void Down();
        void Up();
    }

    internal static class Injector
    {
        private static readonly int Size = Marshal.SizeOf(typeof(Native.INPUT));

        public static long Failures;
        public static int LastError;

        public static void Send(Native.INPUT[] arr)
        {
            uint n = Native.SendInput(1, arr, Size);
            if (n != 0) return;
            int err = Marshal.GetLastWin32Error();
            long nth = Interlocked.Increment(ref Failures);
            LastError = err;
            // ERROR_ACCESS_DENIED (5) = UIPI: cua so dich chay o muc toan ven cao
            // hon tool. Gan nhu luon la "game chay Administrator".
            if (nth == 1)
                Log.Warn(err == 5
                    ? "SendInput bi UIPI chan (error 5): game dang chay quyen cao hon tool. Chay lai: VAssist.exe --admin"
                    : "SendInput bi tu choi (win32 error " + err + ").");
        }
    }

    internal sealed class KeyEmitter : IPress
    {
        private readonly Bind _key;
        private readonly ushort _scan;
        private readonly Native.INPUT[] _down;
        private readonly Native.INPUT[] _up;

        public KeyEmitter(Bind key, string sendMode)
        {
            _key = key;
            _scan = (ushort)Native.MapVirtualKey((uint)key.Code, Native.MAPVK_VK_TO_VSC);
            int vk = key.Code;
            bool extended = vk == 0x25 || vk == 0x26 || vk == 0x27 || vk == 0x28 ||
                            vk == 0x2D || vk == 0x2E || vk == 0x24 || vk == 0x23 ||
                            vk == 0x21 || vk == 0x22 || vk == 0xA3 || vk == 0xA5 || vk == 0x6F;
            // Dung san hai goi tin, khong cap phat gi moi lan bam.
            _down = new Native.INPUT[] { Make(sendMode, extended, false) };
            _up = new Native.INPUT[] { Make(sendMode, extended, true) };
        }

        public Bind Key { get { return _key; } }
        public ushort ScanCode { get { return _scan; } }

        private Native.INPUT Make(string mode, bool extended, bool up)
        {
            var inp = new Native.INPUT();
            inp.type = Native.INPUT_KEYBOARD;
            // scancode : wVk = 0, Windows tu suy VK tu scancode theo layout.
            //            Bat buoc voi game doc DirectInput / Raw Input.
            // vk       : virtual-key thuan, hop voi game doc WM_KEYDOWN.
            // both     : gui ca hai truong.
            switch (mode)
            {
                case "vk":
                    inp.U.ki.wVk = (ushort)_key.Code;
                    inp.U.ki.wScan = 0;
                    inp.U.ki.dwFlags = 0;
                    break;
                case "both":
                    inp.U.ki.wVk = (ushort)_key.Code;
                    inp.U.ki.wScan = _scan;
                    inp.U.ki.dwFlags = 0;
                    break;
                default:
                    inp.U.ki.wVk = 0;
                    inp.U.ki.wScan = _scan;
                    inp.U.ki.dwFlags = Native.KEYEVENTF_SCANCODE;
                    break;
            }
            if (extended) inp.U.ki.dwFlags |= Native.KEYEVENTF_EXTENDEDKEY;
            if (up) inp.U.ki.dwFlags |= Native.KEYEVENTF_KEYUP;
            inp.U.ki.time = 0;
            inp.U.ki.dwExtraInfo = Native.SIGNATURE;
            return inp;
        }

        public void Down() { Injector.Send(_down); }
        public void Up() { Injector.Send(_up); }
    }

    // Click chuot do tool bam - dung cho chain (tool tu click chem tiep).
    // Khong co MOUSEEVENTF_MOVE: click ngay tai cho con tro, khong lam lech tam.
    internal sealed class MouseEmitter : IPress
    {
        private readonly Native.INPUT[] _down;
        private readonly Native.INPUT[] _up;

        public MouseEmitter(int button)
        {
            uint dn, up, data = 0;
            switch (button)
            {
                case 1: dn = Native.MOUSEEVENTF_LEFTDOWN; up = Native.MOUSEEVENTF_LEFTUP; break;
                case 2: dn = Native.MOUSEEVENTF_RIGHTDOWN; up = Native.MOUSEEVENTF_RIGHTUP; break;
                case 3: dn = Native.MOUSEEVENTF_MIDDLEDOWN; up = Native.MOUSEEVENTF_MIDDLEUP; break;
                case 4: dn = Native.MOUSEEVENTF_XDOWN; up = Native.MOUSEEVENTF_XUP; data = 1; break;   // XBUTTON1
                case 5: dn = Native.MOUSEEVENTF_XDOWN; up = Native.MOUSEEVENTF_XUP; data = 2; break;   // XBUTTON2
                default: throw new ArgumentException("nut chuot 1..5");
            }
            _down = new Native.INPUT[] { Make(dn, data) };
            _up = new Native.INPUT[] { Make(up, data) };
        }

        private static Native.INPUT Make(uint flags, uint data)
        {
            var inp = new Native.INPUT();
            inp.type = Native.INPUT_MOUSE;
            inp.U.mi.dx = 0;
            inp.U.mi.dy = 0;
            inp.U.mi.mouseData = data;
            inp.U.mi.dwFlags = flags;
            inp.U.mi.time = 0;
            inp.U.mi.dwExtraInfo = Native.SIGNATURE;   // hook nhan ra click cua chinh tool -> khong tu kich hoat
            return inp;
        }

        public void Down() { Injector.Send(_down); }
        public void Up() { Injector.Send(_up); }
    }

    internal sealed class FireRec
    {
        public double ClickMs;
        public double DownMs;
        public double UpMs;
        public int Presses;
    }

    // =========================================================================
    //  PHAN 6: Chuong trinh chinh
    // =========================================================================
    internal static class Program
    {
        private static Config _cfg;
        private static string _cfgPath;
        private static KeyEmitter _emit;

        private static IntPtr _hKb = IntPtr.Zero, _hMs = IntPtr.Zero;
        // Delegate hook PHAI giu o field static. De bien cuc bo thi GC don mat,
        // Windows goi vao con tro chet -> crash ngau nhien sau vai phut.
        private static Native.HookProc _kbProc, _msProc;
        private static uint _mainThreadId;
        private static int _selfPid;
        private static Thread _emitThread;
        private static bool _pollKeys, _pollMouse;

        private static volatile bool _running = true;
        private static volatile bool _armed;

        // --- V co hai nguoi bam: tool (lich) va ban (v_button). Chi gui V xuong khi
        //     chua ai giu, chi gui V len khi khong con ai giu -> khong ai nha V giua
        //     chung cua nguoi kia (V cua tool bi cat ngan duoi 1 frame la game bo sot).
        private const int V_TOOL = 1, V_USER = 2;
        private static readonly object _vLock = new object();
        private static int _vHolders;         // chi doc/ghi trong _vLock
        private static bool _vbHeld;          // lan nhan v_button nay da doi thanh V (chi thread hook dung)
        private static bool _tbHeld;          // lan nhan trigger_button (F) nay dang dong vai chuot phai (chi hook)
        private static bool _akHeld;          // lan nhan auto_key nay bi nuot (chi hook)
        private static bool _autoOn;          // AUTO dang chay: tool tu chem tiep moi vong (trong _gate)
        private static bool _selfTesting;     // --selftest: khong in dong AUTO BAT/TAT vao giua bao cao
        private static volatile bool _tbInjected;   // tool da bam chuot phai xuong thay cho F -> phai nha
        // Moi lan nhan v_button = MOT cu cham V: V xuong ngay, tu nha sau v_button_ms, bat ke
        // ban giu nut bao lau. Thread "vbutton" nha V dung toi ms (hen gio cua Windows tre toi
        // ~18 ms -> click nhanh lien tiep thi V cu chua nha, V moi bi gop mat).
        // _vbDownTs, _lastVDownMs chi dung trong _vLock.
        private static long _vbDownTs;
        private static double _lastVDownMs = -1e9;   // lan cuoi V (bat ke ai bam) xuong that
        private static readonly AutoResetEvent _vbWake = new AutoResetEvent(false);
        private static Thread _vbThread;
        private static int _delayMs;          // doc bang Thread.VolatileRead, ghi bang Interlocked
        private static int _delayFirstMs;     // nhu tren. 0 = nhat mo dau dung chung _delayMs
        private static int _nextMs;           // nhu tren

        // --- Chain: tool tu bam trigger_key (chuot phai) de chem tiep.
        private static IPress _trig;
        private static int _trigHeld;             // 1 = tool dang giu trigger_key (Interlocked) -> phai nha khi thoat
        private static int _trigGen;              // tang moi lan tool bam xuong -> hen gio nha khong nha nham lan sau
        private static int _trigDueGen;
        private static double _trigDueMs;
        private static readonly Timer _trigTimer = new Timer(TrigTimerTick, null, Timeout.Infinite, Timeout.Infinite);

        // Toi moc chem tiep ma ban VAN DANG GIU cai click da nho: tool nhan chuot phai va
        // giu theo ban (game thay chuot phai bi giu), ban nha thi tool nha.
        //   Sending = tool sap/dang bam xuong; ban nha luc nay thi chuyen Release, de
        //             chinh thread ban nha sau khi bam xong (khong bao gio nha truoc khi bam).
        private enum Mirror { None, Sending, Down, Release }
        private static Mirror _trigMirror;        // trong _gate
        private static long _trigMirrorTs;        // luc tool bam xuong, trong _gate
        private static string _hardened = "";     // ket qua HardenTiming() de in ra

        // --- Lich: hook ghi vao, thread ban doc ra. Moi thay doi deu tang _seq,
        //     nen thread ban chi can so _seq la biet co gi moi hay khong.
        private static readonly object _gate = new object();
        private static bool _pending;
        private static long _pendingTs;
        private static int _pendingClicks;
        private static bool _pendingFirst;    // V dang cho la cua nhat do BAN click (chain: dung delay_first_ms)
        private static volatile int _seq;
        private static readonly AutoResetEvent _wake = new AutoResetEvent(false);

        // --- Chain (cung khoa _gate). Mot VONG: click -> delay_ms -> V -> next_ms ->
        //     tool click chem tiep (vong moi) hoac het. Trong luc vong dang MO, click
        //     cua ban bi nuot (game khong thay) va duoc nho vao _queued.
        private static bool _cycleOpen;
        private static bool _nextPending;     // V da bam, dang cho moc chem tiep
        private static long _nextVTs;         // luc V xuong - next_ms tinh tu day
        private static bool _nextNow;         // hold: click luc ranh -> tool click ngay, khong cho
        private static bool _nextFirst;       // cu click sap toi la nhat mo dau (AUTO chay tiep sau khi ban buong)
        private static bool _queued;          // co click trong vong -> chem tiep MOT lan
        private static bool _physHeld;        // trigger dang bi giu bang tay (chi hook ghi)
        private static bool _physSwallowed;   // lan nhan dang giu bi nuot -> nuot luon lan nha (chi hook ghi)
        private static bool _physQueued;      // click_through: lan nhan dang giu da vao game VA duoc nho cho vong
        private static bool _physAuto;        // lan nhan dang giu la luc AUTO chay: cua BAN, tool nhuong toi khi nha (chi hook ghi)
        private static volatile uint _gamePid;   // pid game lan cuoi khop: hook so nhanh, khong hoi ten process

        // --- So lieu
        private static long _nClicks, _nFired, _nRestart, _nIgnored, _nOffFocus, _nCanceled;
        private static long _nChained, _nSwallowed, _nUserV, _nTriggerButton;
        private static int _tbDowns, _tbUps;  // self-test: so lan tool bam / nha chuot phai thay cho F

        // --- Self-test ghi lai tung lan ban
        private static volatile bool _record;
        private static readonly List<FireRec> _fires = new List<FireRec>();
        private static readonly List<double> _chains = new List<double>();   // luc tool click chem tiep
        private static readonly List<double> _userVDown = new List<double>(); // luc V cua ban xuong (v_button)
        private static readonly List<double> _userVUp = new List<double>();   // luc V cua ban duoc nha
        private static readonly List<double> _trigUps = new List<double>();   // luc tool nha trigger_key

        // --- Offset cac field trong struct cua hook, tinh mot lan luc khoi dong.
        //     Doc thang bang Marshal.ReadInt32 -> callback khong cap phat gi.
        private static int _kbVkOff, _kbFlagsOff, _kbExtraOff, _msDataOff, _msFlagsOff, _msExtraOff;

        // --- Loc auto-repeat ban phim (chi thread hook dung)
        private static readonly bool[] _physDown = new bool[256];
        private static readonly int[] _physLastMs = new int[256];

        // --- Dong ho chung cho moi thread
        private static readonly long _t0 = Stopwatch.GetTimestamp();
        private static double Ms(long ts) { return (ts - _t0) * 1000.0 / Stopwatch.Frequency; }
        private static double NowMs() { return Ms(Stopwatch.GetTimestamp()); }

        // --- Focus: chi thread ban goi FocusOk(); hook chi doc _gameFocused.
        private static volatile bool _gameFocused;
        private static double _focusAt = -1e9;
        private static uint _fgPid;
        private static double _fgPidAt = -1e9;
        private static string _fgProc = "";

        private static int Main(string[] args)
        {
            try { Console.Title = "VAssist"; } catch { }
            _selfPid = Process.GetCurrentProcess().Id;

            string cfgPath = null;
            bool selftest = false, watch = false, probe = false, admin = false;
            var nums = new List<double>();
            foreach (string a in args)
            {
                string l = a.ToLowerInvariant();
                if (l == "--selftest") selftest = true;
                else if (l == "--watch") watch = true;
                else if (l == "--probe") probe = true;
                else if (l == "--admin") admin = true;
                else if (l == "--help" || l == "-h" || l == "/?") { Usage(); return 0; }
                else
                {
                    double v;
                    if (double.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) nums.Add(v);
                    else if (cfgPath == null) cfgPath = a;
                }
            }

            if (admin && !IsElevated()) return Relaunch(args);

            if (cfgPath == null) cfgPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.ini");
            _cfgPath = Path.GetFullPath(cfgPath);
            try { _cfg = Config.Load(_cfgPath); }
            catch (Exception ex) { Console.Error.WriteLine("Config loi: " + ex.Message); return 2; }

            _delayMs = _cfg.DelayMs;
            _delayFirstMs = _cfg.DelayFirstMs;
            _nextMs = _cfg.NextMs;
            _armed = _cfg.StartArmed;

            if (watch) return Watch();
            if (probe) return Probe(nums.Count > 0 ? nums[0] : _cfg.GameFps, nums.Count > 1 ? nums[1] : 0);
            if (selftest) return SelfTest(nums.Count > 0 ? (int)nums[0] : 6);
            return Run();
        }

        // ---------------------------------------------------------------------
        private static int Run()
        {
            _emit = new KeyEmitter(_cfg.EmitKey, _cfg.SendMode);
            _trig = _cfg.TriggerKey.IsMouse ? (IPress)new MouseEmitter(_cfg.TriggerKey.Code)
                                            : new KeyEmitter(_cfg.TriggerKey, _cfg.SendMode);
            _hardened = HardenTiming();
            Banner();
            Preflight();
            Warmup();
            Log.StartAsync();

            // Hook chay tren thread nay. Game an CPU thi thread hook van phai duoc
            // goi kip, khong thi ca chuot trong game cung tre theo.
            Thread.CurrentThread.Priority = ThreadPriority.AboveNormal;
            _mainThreadId = Native.GetCurrentThreadId();
            ResolveOffsets();
            _kbProc = KeyboardProc;
            _msProc = MouseProc;
            IntPtr hMod = Native.GetModuleHandle(null);

            bool needKb = AnyBind(BindKind.Key), needMs = AnyBind(BindKind.MouseButton);
            if (_cfg.TriggerSource != "poll")
            {
                if (needKb)
                {
                    _hKb = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, _kbProc, hMod, 0);
                    if (_hKb == IntPtr.Zero)
                        Log.Warn("Khong dat duoc keyboard hook (win32 error " + Marshal.GetLastWin32Error() +
                                 ") -> doc phim bang GetAsyncKeyState.");
                }
                if (needMs)
                {
                    _hMs = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, _msProc, hMod, 0);
                    if (_hMs == IntPtr.Zero)
                        Log.Warn("Khong dat duoc mouse hook (win32 error " + Marshal.GetLastWin32Error() +
                                 ") -> doc chuot bang GetAsyncKeyState.");
                }
            }
            _pollKeys = needKb && _hKb == IntPtr.Zero;
            _pollMouse = needMs && _hMs == IntPtr.Zero;

            // Chain phai NUOT duoc click cua ban -> can hook. Polling chi doc duoc,
            // lai con nham click cua chinh tool la click tay -> tu kich hoat mai.
            if (_cfg.Chain != ChainMode.Off && (_cfg.TriggerKey.IsMouse ? _pollMouse : _pollKeys))
            {
                Log.Warn("chain = " + ChainName() + " can hook (de nuot click va nhan ra click cua tool), nhung " +
                         _cfg.TriggerKey + " dang doc bang polling -> tat chain, chay nhu chain = off.");
                _cfg.Chain = ChainMode.Off;
            }
            // trigger_button / v_button / auto_key cung vay: polling khong nuot duoc nut do.
            if (!_cfg.AutoKey.IsNone && (_cfg.AutoKey.IsMouse ? _pollMouse : _pollKeys))
            {
                Log.Warn("auto_key = " + _cfg.AutoKey + " can hook, nhung dang doc bang polling -> tat auto_key.");
                _cfg.AutoKey = new Bind();
            }
            if (!_cfg.TriggerButton.IsNone && (_cfg.TriggerButton.IsMouse ? _pollMouse : _pollKeys))
            {
                Log.Warn("trigger_button = " + _cfg.TriggerButton + " can hook de doi thanh " + _cfg.TriggerKey +
                         ", nhung dang doc bang polling (khong nuot duoc) -> tat trigger_button.");
                _cfg.TriggerButton = new Bind();
            }
            if (!_cfg.VButton.IsNone && (_cfg.VButton.IsMouse ? _pollMouse : _pollKeys))
            {
                Log.Warn("v_button = " + _cfg.VButton + " can hook de doi thanh " + _cfg.EmitKey +
                         ", nhung dang doc bang polling (khong nuot duoc) -> tat v_button.");
                _cfg.VButton = new Bind();
            }

            if (_pollKeys || _pollMouse)
            {
                Log.Say("   (dang doc bang polling: khong phan biet duoc click tay voi click do phan mem sinh ra)");
                var pt = new Thread(PollLoop);
                pt.IsBackground = true;
                pt.Priority = ThreadPriority.AboveNormal;
                pt.Name = "poll";
                pt.Start();
            }

            Console.CancelKeyPress += delegate (object s, ConsoleCancelEventArgs e)
            {
                e.Cancel = true;
                Shutdown("Ctrl+C");
            };

            _emitThread = new Thread(EmitLoop);
            _emitThread.IsBackground = true;
            _emitThread.Priority = ThreadPriority.AboveNormal;
            _emitThread.Name = "emit";
            _emitThread.Start();
            StartVButtonThread();

            UpdateTitle();
            Log.Say(_armed
                ? ">> dang BAT. Vao game, click " + _cfg.TriggerKey + " de thu."
                : "<< dang TAT. Bam " + _cfg.ToggleKey + " de bat.");

            if (_hKb != IntPtr.Zero || _hMs != IntPtr.Zero)
            {
                // Low-level hook chi duoc goi khi thread da dat hook dang bom message.
                Native.MSG msg;
                while (_running && Native.GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
                {
                    Native.TranslateMessage(ref msg);
                    Native.DispatchMessage(ref msg);
                }
            }
            else
            {
                while (_running) Thread.Sleep(50);
            }

            // Thu tu thoat quan trong: go hook TRUOC (de chuot/phim cua he thong
            // khong phai cho thread nay nua), roi moi cho thread ban nha V ra.
            _running = false;
            if (_hKb != IntPtr.Zero) Native.UnhookWindowsHookEx(_hKb);
            if (_hMs != IntPtr.Zero) Native.UnhookWindowsHookEx(_hMs);
            CancelPending(null);
            _wake.Set();
            _emitThread.Join(2000);
            SafeRelease();

            Log.Say("");
            Log.Say(F("Da thoat.  click {0}   {1} da bam {2}   dem lai {3}   bo qua {4}   ngoai game {5}   huy {6}",
                Interlocked.Read(ref _nClicks), _cfg.EmitKey, Interlocked.Read(ref _nFired),
                Interlocked.Read(ref _nRestart), Interlocked.Read(ref _nIgnored),
                Interlocked.Read(ref _nOffFocus), Interlocked.Read(ref _nCanceled)));
            if (_cfg.Chain != ChainMode.Off)
                Log.Say(F("          chem tiep: tool click {0}   click cua ban bi nuot {1}",
                    Interlocked.Read(ref _nChained), Interlocked.Read(ref _nSwallowed)));
            if (!_cfg.VButton.IsNone)
                Log.Say(F("          {0} -> {1}: {2} lan", _cfg.VButton, _cfg.EmitKey, Interlocked.Read(ref _nUserV)));
            if (!_cfg.TriggerButton.IsNone)
                Log.Say(F("          {0} -> {1}: {2} lan", _cfg.TriggerButton, _cfg.TriggerKey,
                    Interlocked.Read(ref _nTriggerButton)));
            int d = Thread.VolatileRead(ref _delayMs);
            if (d != _cfg.DelayMs)
                Log.Say("delay_ms: " + _cfg.DelayMs + " -> " + d +
                        (_cfg.SaveTuning ? "   (da luu vao config)" : "   (CHUA luu: save_tuning = false)"));
            int fd = Thread.VolatileRead(ref _delayFirstMs);
            if (fd != _cfg.DelayFirstMs)
                Log.Say("delay_first_ms: " + _cfg.DelayFirstMs + " -> " + fd +
                        (_cfg.SaveTuning ? "   (da luu vao config)" : "   (CHUA luu: save_tuning = false)"));
            int n = Thread.VolatileRead(ref _nextMs);
            if (n != _cfg.NextMs)
                Log.Say("next_ms: " + _cfg.NextMs + " -> " + n +
                        (_cfg.SaveTuning ? "   (da luu vao config)" : "   (CHUA luu: save_tuning = false)"));
            Log.Flush(1000);
            return 0;
        }

        // Luc choi, tool luon chay NEN. Windows co the coi no la tien trinh nen de tiet
        // kiem dien: ha toc do, lam tho hen gio (bo qua timeBeginPeriod) -> V tre them vai
        // ms, nhat la laptop chay pin. Xin khong bi ap dung, va nang uu tien len mot bac
        // de game an het CPU thi tool van duoc chay dung luc. Windows cu khong co thi thoi.
        // Tra ve mo ta de in ra banner.
        private static string HardenTiming()
        {
            string throttle;
            var st = new Native.PROCESS_POWER_THROTTLING_STATE();
            st.Version = Native.PROCESS_POWER_THROTTLING_CURRENT_VERSION;
            st.ControlMask = Native.PROCESS_POWER_THROTTLING_EXECUTION_SPEED |
                             Native.PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION;
            st.StateMask = 0;                    // 0 = TAT ca hai: khong ha toc do, khong bo qua hen gio
            int size = Marshal.SizeOf(typeof(Native.PROCESS_POWER_THROTTLING_STATE));
            try
            {
                if (Native.SetProcessInformation(Native.GetCurrentProcess(), Native.ProcessPowerThrottling, ref st, size))
                    throttle = "khong bi Windows ha toc do / lam tho hen gio khi chay nen";
                else
                {
                    // Windows 10 chua co co IGNORE_TIMER_RESOLUTION -> chi xin phan toc do.
                    st.ControlMask = Native.PROCESS_POWER_THROTTLING_EXECUTION_SPEED;
                    throttle = Native.SetProcessInformation(Native.GetCurrentProcess(), Native.ProcessPowerThrottling, ref st, size)
                        ? "khong bi Windows ha toc do khi chay nen"
                        : "Windows khong cho tat tiet kiem dien (ban cu?) - van chay";
                }
            }
            catch (EntryPointNotFoundException) { throttle = "Windows qua cu, bo qua"; }

            try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.AboveNormal; }
            catch { }
            return throttle + ", uu tien AboveNormal";
        }

        // Bien dich (JIT) san cac ham nam tren duong ban: lan goi dau tien cua mot ham
        // .NET ton ~1-2 ms de bien dich. Khong lam thi V / cu click chem tiep DAU TIEN
        // sau khi mo tool tre them chut it, va --selftest luc DUNG luc LECH.
        private static void Warmup()
        {
            const BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic |
                                     BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
            foreach (Type t in new Type[] { typeof(Program), typeof(Injector), typeof(KeyEmitter), typeof(MouseEmitter), typeof(Log) })
                foreach (MethodInfo m in t.GetMethods(any))
                {
                    if (m.IsAbstract || m.ContainsGenericParameters) continue;
                    try { RuntimeHelpers.PrepareMethod(m.MethodHandle); } catch { }
                }
        }

        private static void Shutdown(string why)
        {
            if (!_running) return;
            _running = false;
            if (why != null) Log.Say(why + " - dang thoat...");
            CancelPending(null);
            _wake.Set();
            _vbWake.Set();
            if (_mainThreadId != 0)
                Native.PostThreadMessage(_mainThreadId, Native.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        }

        private static IEnumerable<Bind> AllBinds()
        {
            yield return _cfg.TriggerKey;
            yield return _cfg.TriggerButton;
            yield return _cfg.AutoKey;
            yield return _cfg.ToggleKey;
            yield return _cfg.PanicKey;
            yield return _cfg.DelayUpKey;
            yield return _cfg.DelayDownKey;
            yield return _cfg.FirstUpKey;
            yield return _cfg.FirstDownKey;
            yield return _cfg.NextUpKey;
            yield return _cfg.NextDownKey;
            yield return _cfg.VButton;
            foreach (Bind b in _cfg.ArmKeys) yield return b;
            foreach (Bind b in _cfg.DisarmKeys) yield return b;
        }

        private static bool AnyBind(BindKind k)
        {
            foreach (Bind b in AllBinds()) if (b.Kind == k) return true;
            return false;
        }

        private static void ResolveOffsets()
        {
            Type kb = typeof(Native.KBDLLHOOKSTRUCT), ms = typeof(Native.MSLLHOOKSTRUCT);
            _kbVkOff = Marshal.OffsetOf(kb, "vkCode").ToInt32();
            _kbFlagsOff = Marshal.OffsetOf(kb, "flags").ToInt32();
            _kbExtraOff = Marshal.OffsetOf(kb, "dwExtraInfo").ToInt32();
            _msDataOff = Marshal.OffsetOf(ms, "mouseData").ToInt32();
            _msFlagsOff = Marshal.OffsetOf(ms, "flags").ToInt32();
            _msExtraOff = Marshal.OffsetOf(ms, "dwExtraInfo").ToInt32();
        }

        // ---------------------------------------------------------------------
        //  Hook callbacks - chay tren main thread, phai TRA VE THAT NHANH.
        //  Khong ghi console, khong doc file, khong hoi ten process o day.
        // ---------------------------------------------------------------------
        private static IntPtr KeyboardProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            bool eat = false;
            if (nCode >= 0)
            {
                try
                {
                    int m = wParam.ToInt32();
                    bool down = m == Native.WM_KEYDOWN || m == Native.WM_SYSKEYDOWN;
                    bool up = m == Native.WM_KEYUP || m == Native.WM_SYSKEYUP;
                    if ((down || up) && Trusted((uint)Marshal.ReadInt32(lParam, _kbFlagsOff), Native.LLKHF_INJECTED,
                                                Marshal.ReadIntPtr(lParam, _kbExtraOff)))
                    {
                        int vk = Marshal.ReadInt32(lParam, _kbVkOff) & 0xFF;
                        long ts = Stopwatch.GetTimestamp();
                        if (down)
                        {
                            bool fresh = FreshPress(vk);
                            eat = OnInput(vk, true, ts, !fresh);
                        }
                        else
                        {
                            _physDown[vk] = false;
                            eat = OnInput(vk, false, ts, false);
                        }
                    }
                }
                catch { }   // ngoai le lot ra khoi callback native = crash ca process
            }
            // Khac 0 = NUOT: game (va cac hook sau) khong thay su kien nay. Chi chain dung.
            if (eat) return new IntPtr(1);
            return Native.CallNextHookEx(_hKb, nCode, wParam, lParam);
        }

        private static IntPtr MouseProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            bool eat = false;
            if (nCode >= 0)
            {
                int m = wParam.ToInt32();
                // Chuot gaming bao vi tri 1000 lan/giay. Loc ngay tu ma message,
                // khong doc struct, khong cap phat -> hook khong lam chuot tre.
                if (m != Native.WM_MOUSEMOVE)
                {
                    try
                    {
                        int btn = 0;
                        bool down = false;
                        switch (m)
                        {
                            case Native.WM_LBUTTONDOWN: btn = 1; down = true; break;
                            case Native.WM_LBUTTONUP: btn = 1; break;
                            case Native.WM_RBUTTONDOWN: btn = 2; down = true; break;
                            case Native.WM_RBUTTONUP: btn = 2; break;
                            case Native.WM_MBUTTONDOWN: btn = 3; down = true; break;
                            case Native.WM_MBUTTONUP: btn = 3; break;
                            case Native.WM_XBUTTONDOWN:
                            case Native.WM_XBUTTONUP:
                                int x = (Marshal.ReadInt32(lParam, _msDataOff) >> 16) & 0xFFFF;
                                btn = x == 1 ? 4 : (x == 2 ? 5 : 0);
                                down = m == Native.WM_XBUTTONDOWN;
                                break;
                        }
                        if (btn != 0 && Trusted((uint)Marshal.ReadInt32(lParam, _msFlagsOff), Native.LLMHF_INJECTED,
                                                Marshal.ReadIntPtr(lParam, _msExtraOff)))
                            eat = OnInput(Keys.MouseVk(btn), down, Stopwatch.GetTimestamp(), false);
                    }
                    catch { }
                }
            }
            if (eat) return new IntPtr(1);
            return Native.CallNextHookEx(_hMs, nCode, wParam, lParam);
        }

        // V cua chinh tool thi luon bo qua. Input do phan mem khac sinh ra chi
        // duoc tin khi accept_injected = true.
        private static bool Trusted(uint flags, uint injectedBit, IntPtr extra)
        {
            if (extra == Native.SIGNATURE) return false;
            return _cfg.AcceptInjected || (flags & injectedBit) == 0;
        }

        // Low-level hook nhan ca auto-repeat (~30 lan/giay khi giu phim) ma khong
        // co bit repeat de loc -> tu theo doi canh xuong. Chot 1100 ms: lo mat
        // keyup (hook bi treo luc alt-tab, man hinh UAC...) thi sau 1.1 s phim van
        // song lai. Lau hon do tre lap toi da cua Windows (1000 ms) nen khong bao
        // gio nham voi repeat.
        private static bool FreshPress(int vk)
        {
            int now = Environment.TickCount;
            bool fresh = !_physDown[vk] || unchecked(now - _physLastMs[vk]) > 1100;
            _physDown[vk] = true;
            _physLastMs[vk] = now;
            return fresh;
        }

        // ---------------------------------------------------------------------
        //  Doc bang GetAsyncKeyState - loi thoat khi hook bi tu choi.
        //  Chi doc nhung nut ma hook khong lo duoc.
        // ---------------------------------------------------------------------
        private static void PollLoop()
        {
            var vks = new List<int>();
            foreach (Bind b in AllBinds())
            {
                if (b.IsNone) continue;
                bool mine = b.IsMouse ? _pollMouse : _pollKeys;
                if (mine && !vks.Contains(b.Vk)) vks.Add(b.Vk);
            }
            var prev = new bool[256];
            foreach (int vk in vks) prev[vk] = (Native.GetAsyncKeyState(vk) & 0x8000) != 0;

            Native.timeBeginPeriod(1);
            try
            {
                while (_running)
                {
                    long ts = Stopwatch.GetTimestamp();
                    for (int i = 0; i < vks.Count; i++)
                    {
                        int vk = vks[i];
                        bool now = (Native.GetAsyncKeyState(vk) & 0x8000) != 0;
                        if (now != prev[vk]) { prev[vk] = now; OnInput(vk, now, ts, false); }
                    }
                    Thread.Sleep(1);
                }
            }
            finally { Native.timeEndPeriod(1); }
        }

        // ---------------------------------------------------------------------
        //  Moi nguon input (hook phim, hook chuot, polling) deu do vao day.
        //  Tra ve true = hook NUOT su kien nay (chi trigger_key, chi khi chain bat).
        // ---------------------------------------------------------------------
        private static bool OnInput(int vk, bool down, long ts, bool repeat)
        {
            if (repeat)
            {
                // Giu phim ma lan nhan da bi nuot -> nuot luon auto-repeat.
                if (_cfg.TriggerKey.Is(vk)) return _physSwallowed;
                if (_cfg.TriggerButton.Is(vk)) return _tbHeld;   // giu F: nuot auto-repeat, khong bam lai
                if (_cfg.AutoKey.Is(vk)) return _akHeld;         // giu phim auto: khong bat/tat lien tuc
                if (_cfg.VButton.Is(vk)) return _vbHeld;
                // Auto-repeat chi co nghia voi phim tune: giu NUMMINUS cho no chay.
                Tune(vk);
                return false;
            }

            if (down && _cfg.PanicKey.Is(vk)) { Shutdown("PANIC (" + _cfg.PanicKey + ")"); return false; }

            bool eat = false;
            if (_cfg.TriggerKey.Is(vk)) eat = OnTrigger(down, ts);
            else if (_cfg.TriggerButton.Is(vk)) eat = OnTriggerButton(down, ts);
            else if (_cfg.AutoKey.Is(vk)) eat = OnAutoKey(down);
            else if (_cfg.VButton.Is(vk)) eat = OnVButton(down, ts);
            if (!down) return eat;

            if (_cfg.ToggleKey.Is(vk)) SetArmed(!_armed, _cfg.ToggleKey.Name);

            // Phim doi vu khi chi tinh khi dang o trong game: go "2" trong Discord
            // khong duoc tat tool.
            if (!_cfg.RequireFocus || _gameFocused)
            {
                for (int i = 0; i < _cfg.ArmKeys.Length; i++)
                    if (_cfg.ArmKeys[i].Is(vk)) SetArmed(true, _cfg.ArmKeys[i].Name);
                for (int i = 0; i < _cfg.DisarmKeys.Length; i++)
                    if (_cfg.DisarmKeys[i].Is(vk)) SetArmed(false, _cfg.DisarmKeys[i].Name);
            }

            Tune(vk);
            return eat;
        }

        private static void Tune(int vk)
        {
            if (_cfg.DelayUpKey.Is(vk)) AdjustDelay(+_cfg.DelayStepMs);
            else if (_cfg.DelayDownKey.Is(vk)) AdjustDelay(-_cfg.DelayStepMs);
            else if (_cfg.FirstUpKey.Is(vk)) AdjustFirst(+_cfg.DelayStepMs);
            else if (_cfg.FirstDownKey.Is(vk)) AdjustFirst(-_cfg.DelayStepMs);
            else if (_cfg.NextUpKey.Is(vk)) AdjustNext(+_cfg.DelayStepMs);
            else if (_cfg.NextDownKey.Is(vk)) AdjustNext(-_cfg.DelayStepMs);
        }

        // ---------------------------------------------------------------------
        //  trigger_key bam bang TAY. Tra ve true = nuot (game khong thay).
        //
        //    chain = off    : khong nuot gi. Nhu cu: click -> Trigger.
        //    chain = buffer : luc RANH, cu nhan di thang vao game va mo vong moi.
        //                     Luc vong dang MO, cu nhan duoc NHO lai, va:
        //                       click_through = true : van vao game NGAY (giu la game
        //                         thay giu ngay). Toi moc chem tiep ma ban da nha (click)
        //                         thi tool click lai dung luc; con dang giu thi game da co
        //                         cu giu that, tool khong chen gi.
        //                       click_through = false: bi NUOT (game dang chem khong nhan
        //                         them chuot phai). Toi moc tool tu bam; ban con dang giu
        //                         thi tool nhan va giu theo, nha khi ban nha.
        //    chain = hold   : moi cu nhan bi nuot, tool click thay -> game chi thay
        //                     click cua tool; giu chuot thi het vong lai chem tiep.
        //    AUTO dang chay : (moi che do chain) cu nhan la cua BAN, nhu khong co tool:
        //                     vao game ngay, khong nuot, khong nho. Con giu thi tool khong
        //                     V, khong click (AutoYield); nha ra thi AUTO chay tiep.
        //  Lan nha luon theo lan nhan: nhan bi nuot thi nha cung bi nuot, de game
        //  khong bao gio thay mot lan nha le loi.
        // ---------------------------------------------------------------------
        private static bool OnTrigger(bool down, long ts)
        {
            if (_cfg.Chain == ChainMode.Off)
            {
                if (down == (_cfg.From == StartFrom.Down)) Trigger(ts);
                return false;
            }

            if (!down)
            {
                bool wasEaten, wasQueued, wasMine, release = false, resume = false;
                long mirrorTs = 0;
                lock (_gate)
                {
                    wasEaten = _physSwallowed;
                    wasQueued = _physQueued;
                    wasMine = _physAuto;
                    _physSwallowed = false;
                    _physQueued = false;
                    _physAuto = false;
                    _physHeld = false;
                    if (wasEaten)
                    {
                        // Tool dang giu chuot phai theo lan nhan nay -> nha theo.
                        if (_trigMirror == Mirror.Down) { _trigMirror = Mirror.None; release = true; mirrorTs = _trigMirrorTs; }
                        else if (_trigMirror == Mirror.Sending) _trigMirror = Mirror.Release;   // thread ban tu nha
                    }
                    // AUTO dang nhuong cho cu giu cua ban (vong da dung) -> ban buong: chay tiep
                    // NGAY - chi cho resume_ms (WAIT_RESUME) roi tool click, tinh la nhat mo dau.
                    if (_autoOn && !_cycleOpen)
                    {
                        _cycleOpen = true;
                        _queued = false;
                        _nextPending = true;
                        _nextNow = false;
                        _nextFirst = true;
                        _nextVTs = ts;
                        _seq++;
                        resume = true;
                    }
                }
                if (release) TrigUpAfter(mirrorTs);
                if (resume) _wake.Set();
                // Lan nhan da vao game thi lan nha cung vao game; start_from = up thi day la moc -
                // tru khi lan nhan do chi duoc nho cho vong dang chay (click_through) hoac la
                // cua ban luc AUTO chay.
                if (!wasEaten && !wasQueued && !wasMine && !resume && _cfg.From == StartFrom.Up) Trigger(ts);
                return wasEaten;
            }

            // Luoi an toan: tool con dang giu theo mot lan nhan cu ma hook lo mat lan nha
            // (UAC, man hinh khoa...) -> nha ra truoc, khong thi chuot phai ket mai.
            bool stuck = false;
            lock (_gate) { if (_trigMirror == Mirror.Down) { _trigMirror = Mirror.None; stuck = true; } }
            if (stuck) TrigUp();

            bool eat = false, wake = false, first = false, queuedOnly = false, mine = false;
            lock (_gate)
            {
                _physHeld = true;
                _physSwallowed = false;
                _physQueued = false;
                _physAuto = false;
                if (_armed && GameFocusedFast())
                {
                    if (_autoOn)
                    {
                        // AUTO dang chay: chuot phai that la cua BAN, nhu khong co tool - vao game
                        // ngay, khong nuot, khong nho, khong hen V. Con giu thi tool nhuong (AutoYield).
                        _physAuto = true;
                        mine = true;
                    }
                    else if (_cycleOpen)
                    {
                        first = !_queued;
                        _queued = true;
                        // buffer + click_through: vao game NGAY (giu la giu ngay), chi nho lai.
                        if (_cfg.Chain == ChainMode.Buffer && _cfg.ClickThrough) { queuedOnly = true; _physQueued = true; }
                        else eat = true;
                    }
                    else if (_cfg.Chain == ChainMode.Hold)
                    {
                        _cycleOpen = true;
                        _queued = true;
                        _nextPending = true;
                        _nextNow = true;
                        _nextFirst = false;
                        _nextVTs = ts;
                        _seq++;
                        eat = true;
                        wake = true;
                    }
                }
                if (eat) { _nSwallowed++; _physSwallowed = true; }
            }
            if (wake) _wake.Set();
            else if (!eat && !queuedOnly && !mine && _cfg.From == StartFrom.Down) Trigger(ts);
            if (first && _cfg.Verbose) Log.Say("   click -> nho, het vong nay tool tu click chem tiep");
            return eat;
        }

        // ---------------------------------------------------------------------
        //  v_button (vd chuot trai) = phim V, y nhu ban go V tren ban phim, khi tool
        //  BAT va dang o trong game: nut bi NUOT, game nhan V thay vao. Moi lan NHAN =
        //  mot cu cham V (giu hold_ms roi tu nha); giu nut lau cung chi la mot V.
        //  TACH BIET hoan toan voi V tu dong cua tool: bam luc nao cung khong doi lich
        //  V, khong huy chem tiep, khong dung vao gi cua tool.
        //  Tra ve true = nuot. Tool TAT / ngoai game -> nut lam viec cua no nhu thuong.
        //  Lan nha luon theo lan nhan: nhan da bi nuot thi nha cung bi nuot.
        // ---------------------------------------------------------------------
        private static bool OnVButton(bool down, long ts)
        {
            if (!down)
            {
                if (!_vbHeld) return false;
                _vbHeld = false;
                return true;                     // V da tu nha theo hold_ms, nha nut khong lam gi
            }
            if (!_armed || !GameFocusedFast()) return false;
            _vbHeld = true;
            Interlocked.Increment(ref _nUserV);
            double since;
            bool merged = UserVTap(ts, out since);   // V xuong NGAY, ngay trong hook
            if (_cfg.Verbose)
                Log.Say(merged
                    ? F("   {0} -> {1}: {1} dang duoc giu (cu truoc / {1} tu dong) -> gop lam mot lan bam", _cfg.VButton, _cfg.EmitKey)
                    : F("   {0} -> {1}   (cach lan {1} truoc {2})", _cfg.VButton, _cfg.EmitKey,
                        since > 5000 ? "lau" : F("{0:0} ms", since)));
            return true;
        }

        // ---------------------------------------------------------------------
        //  trigger_button (vd F) = trigger_key (chuot phai) khi tool BAT va dang o trong
        //  game: nhan F nhu nhan chuot phai, giu F nhu giu chuot phai, nha F nhu nha.
        //  F bi NUOT (game khong thay F). Moi viec con lai chay DUNG logic cua chuot phai
        //  that (V tu dong, nho chem tiep, click_through, hold...): F chi la "ngon tay"
        //  khac bam vao chuot phai. Chuot phai that van dung song song duoc.
        //  Tool TAT / ngoai game / con tro ngoai cua so game -> F lam viec cua no.
        // ---------------------------------------------------------------------
        private static bool OnTriggerButton(bool down, long ts)
        {
            if (!down)
            {
                if (!_tbHeld) return false;
                _tbHeld = false;
                bool eatUp = OnTrigger(false, ts);       // nhu nha chuot phai that
                if (_tbInjected && !eatUp) TrigButtonUp();
                return true;
            }
            if (!_armed || !GameFocusedFast()) return false;
            if (_cfg.RequireFocus && !CursorOverGame()) return false;   // click se roi ra ngoai game
            _tbHeld = true;
            bool eat = OnTrigger(true, ts);              // nhu nhan chuot phai that
            if (!eat)
            {
                // Chuot phai that luc nay se vao game -> tool bam chuot phai cho game thay F.
                _tbInjected = true;
                _trig.Down();
                if (_record) Interlocked.Increment(ref _tbDowns);
            }
            Interlocked.Increment(ref _nTriggerButton);
            return true;
        }

        // ---------------------------------------------------------------------
        //  auto_key (vd F): AUTO - tool tu click chuot phai -> V -> click chuot phai -> V...
        //  khong can bam tay. toggle: an bat, an lai tat. hold: giu thi chay, buong thi xong
        //  vong dang chay roi dung. Phim bi NUOT khi tool BAT va dang o trong game.
        //  Tu tat khi: tat tool (F8), roi khoi game, con tro ra ngoai cua so game.
        // ---------------------------------------------------------------------
        private static bool OnAutoKey(bool down)
        {
            if (!down)
            {
                if (!_akHeld) return false;
                _akHeld = false;
                if (_cfg.Auto == AutoMode.Hold) SetAuto(false, "buong " + _cfg.AutoKey);
                return true;
            }
            if (!_armed || !GameFocusedFast() || _cfg.Chain == ChainMode.Off) return false;   // phim lam viec cua no
            _akHeld = true;
            bool on;
            lock (_gate) on = _autoOn;
            if (_cfg.Auto == AutoMode.Hold) SetAuto(true, "giu " + _cfg.AutoKey);
            else SetAuto(!on, _cfg.AutoKey.Name);
            return true;
        }

        // Bat / tat AUTO. Bat luc ranh thi tool click ngay (nhat mo dau, delay_first_ms);
        // bat giua vong thi het vong do tool chem tiep. Tat thi xong vong dang chay la dung.
        private static void SetAuto(bool on, string why)
        {
            bool start = false;
            lock (_gate)
            {
                if (_autoOn == on) return;
                _autoOn = on;
                if (on && !_cycleOpen)
                {
                    _cycleOpen = true;
                    _queued = true;
                    _nextPending = true;
                    _nextNow = true;
                    _nextFirst = false;
                    _nextVTs = Stopwatch.GetTimestamp();
                    _seq++;
                    start = true;
                }
            }
            if (start) _wake.Set();
            UpdateTitle();
            AutoSay(on ? ">> AUTO BAT (" + why + "): tool tu " + _cfg.TriggerKey + " -> " + _cfg.EmitKey + " -> " +
                         _cfg.TriggerKey + "..."
                       : "<< AUTO TAT (" + why + ")");
        }

        // Dong bao AUTO BAT/TAT: luon in khi choi that (ke ca verbose = false, giong >> BAT),
        // chi im trong --selftest.
        private static void AutoSay(string s)
        {
            if (!_selfTesting) Log.Say(s);
        }

        private static void TrigButtonUp()
        {
            if (!_tbInjected) return;
            _tbInjected = false;
            _trig.Up();
            if (_record) Interlocked.Increment(ref _tbUps);
        }

        private static void VPress(int who) { lock (_vLock) VPressLocked(who); }
        private static void VRelease(int who) { lock (_vLock) VReleaseLocked(who); }

        private static void VPressLocked(int who)
        {
            if (_vHolders == 0) { _emit.Down(); _lastVDownMs = NowMs(); }
            _vHolders |= who;
        }

        private static void VReleaseLocked(int who)
        {
            if ((_vHolders & who) == 0) return;
            _vHolders &= ~who;
            if (_vHolders == 0) _emit.Up();
            if (who == V_USER && _record) lock (_userVUp) _userVUp.Add(NowMs());
        }

        // Mot cu cham V: xuong ngay; thread vbutton nha dung v_button_ms sau. Tra ve true
        // neu V dang duoc giu san (cu truoc chua nha / V tu dong dang giu) -> game chi thay
        // MOT lan bam, khong co lan bam moi. since = cach lan V xuong that gan nhat (ms).
        private static bool UserVTap(long ts, out double since)
        {
            bool merged;
            lock (_vLock)
            {
                since = NowMs() - _lastVDownMs;
                merged = _vHolders != 0;
                _vbDownTs = ts;
                VPressLocked(V_USER);
            }
            _vbWake.Set();
            if (_record) lock (_userVDown) _userVDown.Add(Ms(ts));
            return merged;
        }

        // Thread rieng nha V cua v_button dung v_button_ms sau lan nhan cuoi. Ngu bang
        // WaitOne, 2 ms cuoi spin -> chinh xac toi ms (hen gio Windows tre toi ~18 ms).
        private static void VButtonLoop()
        {
            Native.timeBeginPeriod(1);
            try
            {
                while (_running)
                {
                    long down;
                    bool held;
                    lock (_vLock) { down = _vbDownTs; held = (_vHolders & V_USER) != 0; }
                    if (!held) { _vbWake.WaitOne(100); continue; }
                    while (_running)
                    {
                        double rem = Ms(down) + _cfg.VButtonMs - NowMs();
                        if (rem <= 0) break;
                        if (rem > 3.0) _vbWake.WaitOne((int)(rem - 2.0));
                        else if (rem > 1.5) Thread.Sleep(1);
                        else Thread.SpinWait(50);
                        long d2;
                        lock (_vLock) d2 = _vbDownTs;
                        if (d2 != down) down = d2;          // vua co cu cham moi -> tinh lai tu no
                    }
                    lock (_vLock)
                    {
                        if (_vbDownTs == down && NowMs() >= Ms(down) + _cfg.VButtonMs) VReleaseLocked(V_USER);
                    }
                }
            }
            finally { Native.timeEndPeriod(1); }
        }

        private static void StartVButtonThread()
        {
            if (_cfg.VButton.IsNone || _vbThread != null) return;
            _vbThread = new Thread(VButtonLoop);
            _vbThread.IsBackground = true;
            _vbThread.Priority = ThreadPriority.AboveNormal;
            _vbThread.Name = "vbutton";
            _vbThread.Start();
        }

        // Hook hoi "game co dang o truoc khong" truoc khi NUOT click. Khong duoc hoi
        // ten process o day (cham) -> so pid voi pid game ma thread ban da xac nhan.
        private static bool GameFocusedFast()
        {
            if (!_cfg.RequireFocus) return true;
            uint game = _gamePid;
            if (game == 0) return false;
            IntPtr hwnd = Native.GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return false;
            uint pid;
            Native.GetWindowThreadProcessId(hwnd, out pid);
            return pid == game;
        }

        // ---------------------------------------------------------------------
        //  Mot cu click duoc nhan. Chi ghi lai thoi diem va danh thuc thread ban;
        //  moi viec con lai (focus, cho, bam) la cua thread ban.
        // ---------------------------------------------------------------------
        private static void Trigger(long ts)
        {
            if (!_armed) return;
            bool restarted = false, ignored = false;
            lock (_gate)
            {
                _nClicks++;
                if (_pending && _cfg.Reclick == ReclickMode.Ignore)
                {
                    _nIgnored++;
                    _pendingClicks++;
                    ignored = true;
                }
                else
                {
                    if (_pending) { _nRestart++; _pendingClicks++; restarted = true; }
                    else _pendingClicks = 1;
                    _pending = true;
                    _pendingTs = ts;
                    _pendingFirst = true;            // nhat do ban click
                    _seq++;
                    if (_cfg.Chain != ChainMode.Off)
                    {
                        // Vong moi tinh tu click nay. Click tiep theo trong vong se bi nuot.
                        _cycleOpen = true;
                        _queued = false;
                        _nextPending = false;
                        _nextNow = false;
                        _nextFirst = false;
                    }
                }
            }
            if (!ignored) _wake.Set();
            if (_cfg.Verbose && (restarted || ignored))
                Log.Say(restarted ? "   click lai -> dem lai tu dau" : "   click lai -> bo qua, giu moc click dau");
        }

        private static void SetArmed(bool on, string why)
        {
            if (_armed == on) return;
            _armed = on;
            if (!on) CancelPending("tat");
            UpdateTitle();
            Log.Say(on ? ">> BAT  (" + why + ")" : "<< TAT  (" + why + ")");
        }

        // Huy V dang cho VA chem tiep dang cho (click dang nho cung bo).
        private static void CancelPending(string why)
        {
            bool had, hadV, wasAuto;
            lock (_gate)
            {
                hadV = _pending;
                had = _pending || _cycleOpen;
                wasAuto = _autoOn;
                _autoOn = false;                     // tat tool / thoat -> AUTO cung dung
                if (had)
                {
                    _pending = false;
                    _cycleOpen = false;
                    _queued = false;
                    _nextPending = false;
                    _nextNow = false;
                    _nextFirst = false;
                    _seq++;
                    _nCanceled++;
                }
            }
            if (wasAuto) { UpdateTitle(); AutoSay("<< AUTO TAT (" + (why ?? "dung") + ")"); }
            if (!had) return;
            _wake.Set();
            if (why != null && _cfg.Verbose)
                Log.Say("   huy " + (hadV ? _cfg.EmitKey + " dang cho" : "chem tiep") + " (" + why + ")");
        }

        private static void AdjustDelay(int delta)
        {
            int old = Thread.VolatileRead(ref _delayMs);
            int v = old + delta;
            if (v < 0) v = 0;
            if (v > Config.DELAY_MAX) v = Config.DELAY_MAX;
            if (v == old) { Log.Say("   delay_ms da cham gioi han: " + v); return; }
            Interlocked.Exchange(ref _delayMs, v);
            _wake.Set();                    // V dang cho -> tinh lai moc ban theo so moi
            UpdateTitle();
            Log.Say(F("   delay_ms = {0}   ({1:0.0} frame o {2:0} fps)", v, v / _cfg.FrameMs, _cfg.GameFps));
            SaveTuned("delay_ms", v);
        }

        // delay_first_ms chua dat (0) thi bat dau tu delay_ms hien tai.
        private static void AdjustFirst(int delta)
        {
            int old = Thread.VolatileRead(ref _delayFirstMs);
            if (old <= 0) old = Thread.VolatileRead(ref _delayMs);
            int v = old + delta;
            if (v < 1) v = 1;
            if (v > Config.DELAY_MAX) v = Config.DELAY_MAX;
            Interlocked.Exchange(ref _delayFirstMs, v);
            _wake.Set();                    // V dang cho -> tinh lai moc theo so moi
            UpdateTitle();
            Log.Say(F("   delay_first_ms = {0}   (nhat ban click; nhat tool click van {1}){2}", v,
                Thread.VolatileRead(ref _delayMs),
                _cfg.Chain == ChainMode.Off ? "   (chain = off: chua dung toi so nay)" : ""));
            SaveTuned("delay_first_ms", v);
        }

        private static void AdjustNext(int delta)
        {
            int old = Thread.VolatileRead(ref _nextMs);
            int v = old + delta;
            if (v < 0) v = 0;
            if (v > Config.NEXT_MAX) v = Config.NEXT_MAX;
            if (v == old) { Log.Say("   next_ms da cham gioi han: " + v); return; }
            Interlocked.Exchange(ref _nextMs, v);
            _wake.Set();                    // dang cho chem tiep -> tinh lai moc theo so moi
            UpdateTitle();
            Log.Say(F("   next_ms = {0}   (mot vong chem -> chem = {1} ms){2}", v, Thread.VolatileRead(ref _delayMs) + v,
                _cfg.Chain == ChainMode.Off ? "   (chain = off: chua dung toi so nay)" : ""));
            SaveTuned("next_ms", v);
        }

        private static void SaveTuned(string key, int v)
        {
            if (!_cfg.SaveTuning) return;
            // Ghi file tren thread log, khong bao gio tren thread hook.
            string path = _cfgPath;
            Log.Post(delegate
            {
                try { Config.SaveValue(path, key, v.ToString(CultureInfo.InvariantCulture)); }
                catch (Exception ex) { Log.Warn("khong luu duoc " + key + " vao config: " + ex.Message); }
            });
        }

        // ---------------------------------------------------------------------
        //  Thread ban - ngu cho toi moc click + delay_ms, roi bam V.
        //  chain bat: bam V xong thi cho them next_ms, roi tool tu click chem tiep.
        // ---------------------------------------------------------------------
        private static void EmitLoop()
        {
            Native.timeBeginPeriod(1);
            try
            {
                int validated = int.MinValue;
                while (_running)
                {
                    bool has, next, nextNow, resume, first; long ts, vts; int seq, clicks;
                    lock (_gate)
                    {
                        has = _pending; ts = _pendingTs; seq = _seq; clicks = _pendingClicks; first = _pendingFirst;
                        next = _nextPending; vts = _nextVTs; nextNow = _nextNow; resume = _nextFirst;
                        // Luoi an toan: thread nay dang ranh ma vong van MO, khong cho V cung
                        // khong cho chem tiep = ket. Dong lai, khong thi click cua ban bi nuot mai.
                        if (!has && !next) _cycleOpen = false;
                    }

                    if (!has && !next)
                    {
                        _wake.WaitOne(100);
                        FocusOk(false);          // giu _gameFocused / _gamePid tuoi cho hook
                        continue;
                    }

                    if (!has)
                    {
                        // Chain: V da bam xong. Cho toi V + next_ms roi moi quyet dinh chem tiep.
                        // AUTO chay tiep sau khi ban buong: chi cho resume_ms (0 = click ngay).
                        if (!nextNow && !WaitUntil(vts, seq, resume ? WAIT_RESUME : WAIT_NEXT)) continue;
                        ChainStep(seq, nextNow ? double.NaN : Ms(vts));
                        continue;
                    }

                    // Click vua toi - thread nay thuc day trong ~1 ms sau click, nen
                    // kiem tra focus luc nay = kiem tra luc click. Click o Discord,
                    // desktop... khong duoc sinh ra V.
                    if (seq != validated)
                    {
                        validated = seq;
                        if (_cfg.RequireFocus && !FocusOk(true))
                        {
                            if (Claim(seq))
                            {
                                CloseCycle(seq);
                                Interlocked.Increment(ref _nOffFocus);
                                if (_cfg.Verbose) Log.Say("   bo qua click: dang focus '" + _fgProc + "', khong phai game");
                            }
                            continue;
                        }
                    }

                    if (!WaitUntil(ts, seq, first ? WAIT_FIRST : WAIT_V)) continue;   // co click moi / bi huy -> tinh lai
                    if (!Claim(seq)) continue;                  // click moi chen vao dung luc nay

                    // Ngay truoc khi bam: van phai dung cua so game. Alt-tab giua chung = huy.
                    if (_cfg.RequireFocus && !FocusOk(true))
                    {
                        CloseCycle(seq);
                        Interlocked.Increment(ref _nOffFocus);
                        Log.Say("   huy " + _cfg.EmitKey + ": da roi khoi game (dang focus '" + _fgProc + "')");
                        continue;
                    }
                    // AUTO ma ban dang giu chuot phai (nhan luc AUTO chay): nhu khong co tool -
                    // V luc nay se cat ngang cu giu cua ban -> bo V, dung vong cho ban buong.
                    bool yielded;
                    lock (_gate) yielded = AutoYieldLocked(true);
                    if (yielded) { AutoYieldSay(true); continue; }
                    long vTs = Fire(ts, clicks, first);
                    if (_cfg.Chain != ChainMode.Off) OpenNext(seq, vTs);
                }
            }
            finally { Native.timeEndPeriod(1); }
        }

        // Ngu toi moc. Tra ve false neu giua chung co click moi hoac bi huy.
        // Moc tinh lai moi vong vi delay_ms / delay_first_ms / next_ms co the vua bi tune
        // nong. Ngu dai bang WaitOne (click moi danh thuc ngay), 2 ms cuoi spin cho chinh xac.
        //  WAIT_RESUME: AUTO chay tiep sau khi ban buong chuot phai - tool click lai sau
        //  resume_ms. 0 = ngay sat lan nha: ca hai roi vao cung mot frame. Game bat su kien
        //  "vua nhan" (GetMouseButtonDown) van thay cu click moi; game chi doc trang thai giu
        //  thi thay chuot phai giu lien mot mach -> cu click mat tac dung, khi do dat ~1 frame.
        private const int WAIT_V = 0, WAIT_FIRST = 1, WAIT_NEXT = 2, WAIT_RESUME = 3;

        private static bool WaitUntil(long baseTs, int seq, int kind)
        {
            while (_running)
            {
                if (_seq != seq) return false;
                double add = kind == WAIT_NEXT ? Thread.VolatileRead(ref _nextMs)
                           : kind == WAIT_RESUME ? _cfg.ResumeMs
                           : DelayFor(kind == WAIT_FIRST);
                double rem = Ms(baseTs) + add - NowMs();
                if (rem <= 0) return true;
                if (rem > 4.0) _wake.WaitOne((int)(rem - 3.0));
                else if (rem > 2.0) Thread.Sleep(1);
                else Thread.SpinWait(100);
            }
            return false;
        }

        // V vua bam xong: vong van MO (click cua ban van bi nuot), chuyen sang cho
        // moc chem tiep.
        private static void OpenNext(int seq, long vTs)
        {
            lock (_gate)
            {
                if (!_cycleOpen || _seq != seq) return;   // bi huy / co click moi trong luc bam V
                _nextPending = true;
                _nextNow = false;
                _nextFirst = false;
                _nextVTs = vTs;
                _seq++;
            }
        }

        // Vong ket thuc som (sai cua so, alt-tab...): bo luon click dang nho.
        // AUTO dang chay cung dung luon (roi game thi khong tu chem tiep khi quay lai).
        private static void CloseCycle(int seq)
        {
            bool wasAuto;
            lock (_gate)
            {
                if (_seq != seq) return;                  // da co vong moi -> khong dong nham
                _cycleOpen = false;
                _queued = false;
                _nextPending = false;
                _nextNow = false;
                _nextFirst = false;
                wasAuto = _autoOn;
                _autoOn = false;
            }
            if (wasAuto) { UpdateTitle(); AutoSay("<< AUTO TAT (roi game / con tro ra ngoai)"); }
        }

        // Moc chem tiep. Co click dang nho (hoac dang giu chuot o che do hold) thi
        // tool tu click trigger_key, va CHINH click do la moc cua vong moi -> V vong
        // sau khong bao gio lech. Khong co thi dong vong, tro ve luc ranh.
        private static void ChainStep(int seq, double vMs)
        {
            bool held = false, resumed, yielded;
            lock (_gate)
            {
                if (_seq != seq || !_nextPending) return;
                resumed = _nextFirst;                     // ban vua buong, AUTO chay tiep -> nhat mo dau
                // AUTO ma ban dang giu chuot phai that (da vao game): click luc nay la nha cu
                // giu cua ban -> khong click, dung vong; ban buong thi AUTO chay tiep.
                yielded = AutoYieldLocked(false);
                if (!yielded)
                {
                    _nextPending = false;
                    _nextNow = false;
                    _nextFirst = false;
                    // "Dang giu" chi tinh khi lan nhan do bi nuot. Lan nhan da lot vao game
                    // (vd vua alt-tab vao, pid game chua kip cap nhat) thi game dang thay
                    // chuot phai bi giu -> click chen vao khong tao ra lan nhan moi.
                    held = !_queued && _cfg.Chain == ChainMode.Hold && _physHeld && _physSwallowed;
                    // click_through: ban VAN DANG GIU cu nhan da nho -> no da vao game tu luc ban
                    // nhan, game dang co cu giu that. Tool khong chen click nao (giu la giu).
                    bool userHolding = _physHeld && _physQueued;
                    bool want = _armed && ((_queued && !userHolding) || held || _autoOn);   // AUTO: luon chem tiep
                    _queued = false;
                    if (!want) { _cycleOpen = false; return; }
                }
            }
            if (yielded) { AutoYieldSay(false); return; }

            // Click chuot gia roi vao cua so DUOI CON TRO, khong phai cua so dang focus.
            // Game FPS khoa con tro trong cua so nen luon dung; con tro dang o ngoai
            // (game de cua so, testbed) thi click do se roi vao desktop -> khong bam.
            if (_cfg.RequireFocus && (!FocusOk(true) || !CursorOverGame()))
            {
                CloseCycle(seq);
                Interlocked.Increment(ref _nOffFocus);
                Log.Say("   huy chem tiep: " + (_gameFocused
                    ? "con tro chuot dang o ngoai cua so game"
                    : "da roi khoi game (dang focus '" + _fgProc + "')"));
                return;
            }

            // Ban van dang giu cai click da nho -> tool nhan chuot phai va giu theo ban. Chi
            // o buffer + start_from = down: hold thi giu = chem lien tuc (tool phai nha ra
            // bam lai), start_from = up thi moc la luc nha.
            bool mirror;
            lock (_gate)
            {
                mirror = _cfg.Chain == ChainMode.Buffer && _cfg.From == StartFrom.Down && _physHeld && _physSwallowed;
                if (mirror) _trigMirror = Mirror.Sending;
            }

            long tsDown = Stopwatch.GetTimestamp();
            TrigDown();
            // start_from = down: nhat moi tinh tu ngay luc nay. Hen V NGAY, khong doi
            // nha nut 50 ms - ban bam V trong 50 ms do thi V cua ban van thay duoc V tool.
            // hold: ban vua nhan luc ranh / AUTO vua bat / AUTO chay tiep sau khi ban buong
            // -> day la nhat mo dau (delay_first_ms).
            bool firstSlash = double.IsNaN(vMs) || resumed;
            bool ok = _cfg.From == StartFrom.Down && StartInjected(seq, tsDown, firstSlash);
            bool handedOver = false;
            if (mirror)
            {
                bool releaseNow;
                lock (_gate)
                {
                    _trigMirrorTs = tsDown;
                    releaseNow = _trigMirror == Mirror.Release;   // ban vua nha dung luc tool bam xuong
                    _trigMirror = releaseNow ? Mirror.None : Mirror.Down;
                }
                if (releaseNow) TrigUpAfter(tsDown);
            }
            else
            {
                SleepUntil(Ms(tsDown) + _cfg.HoldMs);   // khong kiem tra huy: da xuong thi phai nha
                long tsUp = Stopwatch.GetTimestamp();
                // Ban vua nhan chuot phai that trong luc tool dang giu no xuong (cu nhan da vao
                // game): nha luc nay = game thay nha trong khi tay ban con giu -> cat ngang cu
                // giu cua ban. De lai cho ban: ban nha thi game thay nha.
                lock (_gate) handedOver = _physHeld && !_physSwallowed;
                if (handedOver) Interlocked.Exchange(ref _trigHeld, 0);
                else TrigUp();
                if (_cfg.From == StartFrom.Up) ok = StartInjected(seq, tsUp, firstSlash);
            }
            Interlocked.Increment(ref _nChained);
            if (_record) lock (_chains) _chains.Add(Ms(tsDown));
            if (ok && _cfg.Verbose)
                Log.Say(resumed
                    ? F("   chay tiep: tool click {0}  +{1:0.0} ms sau khi ban buong   [nhat dau: delay_first_ms]",
                        _cfg.TriggerKey, Ms(tsDown) - vMs)
                    : double.IsNaN(vMs)
                    ? (_autoOn ? "   AUTO: tool click " + _cfg.TriggerKey + " ngay" : "   " + _cfg.TriggerKey + " (giu) -> tool click ngay")
                    : F("   chem tiep: tool {0} {1}  +{2:0.0} ms sau {3}{4}", mirror ? "nhan va GIU" : "click",
                        _cfg.TriggerKey, Ms(tsDown) - vMs, _cfg.EmitKey,
                        mirror ? "   (ban dang giu -> nha khi ban nha)" : (held ? "   (dang giu)" : "")));
            if (handedOver && _cfg.Verbose)
                Log.Say("   ban nhan " + _cfg.TriggerKey + " dung luc tool dang click -> tool khong nha, cu giu la cua ban");
        }

        // Trong _gate. AUTO dang chay ma ban dang giu chuot phai that (cu nhan da vao game):
        // tool chen V hay click luc nay deu cat ngang cu giu cua ban -> NHUONG: dung vong,
        // AUTO van BAT; ban buong thi OnTrigger cho AUTO chay tiep. atV = sap bam V: chi nhuong
        // khi cu nhan la luc AUTO chay (V cua nhat ban tu click truoc khi bat AUTO van bam).
        private static bool AutoYieldLocked(bool atV)
        {
            if (!_autoOn || !_physHeld || _physSwallowed) return false;
            if (atV && !_physAuto) return false;
            _cycleOpen = false;
            _queued = false;
            _nextPending = false;
            _nextNow = false;
            _nextFirst = false;
            return true;
        }

        private static void AutoYieldSay(bool atV)
        {
            if (_cfg.Verbose)
                Log.Say(F("   AUTO nhuong: ban dang giu {0} -> {1}tool khong click, game nhan dung cu giu cua ban." +
                          " Buong {0} la AUTO chay tiep", _cfg.TriggerKey, atV ? "bo " + _cfg.EmitKey + " nhat nay, " : ""));
        }

        // --- Tool bam / nha trigger_key. Nha luon qua TrigUp: goi lan hai khong lam gi
        //     -> khong bao gio nha hai lan hay ket phim (ke ca khi thoat giua chung).
        private static void TrigDown()
        {
            Interlocked.Increment(ref _trigGen);
            Interlocked.Exchange(ref _trigHeld, 1);
            _trig.Down();
        }

        // Nha chuot phai dang giu theo ban. Giu chua du hold_ms thi hen gio: ngan hon
        // 1 frame thi game co the khong thay cu bam.
        private static void TrigUpAfter(long downTs)
        {
            double due = Ms(downTs) + _cfg.HoldMs;
            double left = due - NowMs();
            if (left <= 0) { TrigUp(); return; }
            lock (_trigTimer)
            {
                _trigDueMs = due;
                _trigDueGen = Thread.VolatileRead(ref _trigGen);
                _trigTimer.Change((int)Math.Ceiling(left) + 1, Timeout.Infinite);
            }
        }

        private static void TrigTimerTick(object state)
        {
            lock (_trigTimer)
            {
                if (_trigDueGen != Thread.VolatileRead(ref _trigGen)) return;   // da co lan bam moi -> khong dong vao
                double left = _trigDueMs - NowMs();
                if (left > 0) { _trigTimer.Change((int)Math.Ceiling(left) + 1, Timeout.Infinite); return; }
            }
            TrigUp();
        }

        private static void TrigUp()
        {
            if (Interlocked.Exchange(ref _trigHeld, 0) == 0) return;
            _trig.Up();
            if (_record) lock (_trigUps) _trigUps.Add(NowMs());
        }

        // Nhat chem do tool click: hen V cua no, tinh tu ts. Thua neu vong vua bi huy.
        // first = nhat mo dau (hold: ban vua nhan luc ranh, tool click thay ngay).
        private static bool StartInjected(int seq, long ts, bool first)
        {
            lock (_gate)
            {
                if (!_cycleOpen || _seq != seq) return false;
                _pending = true;
                _pendingTs = ts;
                _pendingClicks = 1;
                _pendingFirst = first;
                _seq++;
                return true;
            }
        }

        // Cho bao lau roi bam V cho nhat nay. chain bat: nhat do BAN click (mo dau) dung
        // delay_first_ms neu co dat; nhat do TOOL click chem tiep dung delay_ms.
        private static int DelayFor(bool first)
        {
            int f = Thread.VolatileRead(ref _delayFirstMs);
            if (first && f > 0 && _cfg.Chain != ChainMode.Off) return f;
            return Thread.VolatileRead(ref _delayMs);
        }

        private static bool CursorOverGame()
        {
            if (!_cfg.TriggerKey.IsMouse) return true;   // phim ban phim di vao cua so focus
            Native.POINT p;
            if (!Native.GetCursorPos(out p)) return false;
            IntPtr hwnd = Native.WindowFromPoint(p);
            if (hwnd == IntPtr.Zero) return false;
            uint pid;
            Native.GetWindowThreadProcessId(hwnd, out pid);
            return pid != 0 && pid == _gamePid;
        }

        // Nhan lan ban nay ve minh. Thua neu click moi vua chen vao.
        private static bool Claim(int seq)
        {
            lock (_gate)
            {
                if (!_pending || _seq != seq) return false;
                _pending = false;
                return true;
            }
        }

        // Tra ve luc V (lan dau) xuong - chain tinh next_ms tu day.
        private static long Fire(long clickTs, int clicks, bool first)
        {
            double click = Ms(clickTs);
            double firstDown = 0, firstUp = 0, lastUp = 0;
            long firstTs = Stopwatch.GetTimestamp();
            int n = 0;
            for (int i = 0; i < _cfg.PressCount; i++)
            {
                if (i > 0)
                {
                    SleepUntil(lastUp + _cfg.PressGapMs);
                    if (!_running || !_armed || (_cfg.RequireFocus && !FocusOk(true))) break;
                }
                long ts0 = Stopwatch.GetTimestamp();
                double t0 = Ms(ts0);
                VPress(V_TOOL);
                SleepUntil(t0 + _cfg.HoldMs);   // khong kiem tra _running: da xuong thi phai nha
                double t1 = NowMs();            // do TRUOC lenh nha, giong t0 do truoc lenh xuong
                VRelease(V_TOOL);
                if (i == 0) { firstDown = t0; firstUp = t1; firstTs = ts0; }
                lastUp = t1;
                n++;
            }
            Interlocked.Increment(ref _nFired);

            if (_record)
            {
                var r = new FireRec();
                r.ClickMs = click; r.DownMs = firstDown; r.UpMs = firstUp; r.Presses = n;
                lock (_fires) _fires.Add(r);
            }
            if (_cfg.Verbose)
            {
                string from = clicks <= 1 ? "click"
                            : (_cfg.Reclick == ReclickMode.Restart ? "click cuoi" : "click dau");
                // chain: ghi ro nhat mo dau (delay_first_ms) hay nhat noi (delay_ms) de biet dang tune cai nao
                string kind = _cfg.Chain == ChainMode.Off ? ""
                            : (first ? "   [nhat dau: delay_first_ms]" : "   [nhat noi: delay_ms]");
                Log.Say(F("   {0}  +{1:0.0} ms sau {2}   giu {3:0.0} ms{4}{5}{6}",
                    _cfg.EmitKey, firstDown - click, from, firstUp - firstDown,
                    n > 1 ? "   x" + n : "",
                    clicks > 1 ? "   (" + clicks + " click -> 1 lan)" : "", kind));
            }
            return firstTs;
        }

        // Ngu chinh xac: Sleep(1) khi con xa, spin khi gan. Sleep thuan sai +-15 ms.
        private static void SleepUntil(double targetMs)
        {
            while (true)
            {
                double rem = targetMs - NowMs();
                if (rem <= 0) return;
                if (rem > 2.0) Thread.Sleep(1);
                else Thread.SpinWait(150);
            }
        }

        // ---------------------------------------------------------------------
        //  Chot an toan: chi bam V khi dung cua so game dang o truoc.
        // ---------------------------------------------------------------------
        private static bool FocusOk(bool fresh)
        {
            double now = NowMs();
            if (!fresh && now - _focusAt < 100) return _gameFocused;
            _focusAt = now;
            bool ok = CheckForeground(now);
            _gameFocused = ok;
            return ok;
        }

        private static bool CheckForeground(double now)
        {
            IntPtr hwnd = Native.GetForegroundWindow();
            if (hwnd == IntPtr.Zero) { _fgProc = "(khong co cua so)"; return false; }
            uint pid;
            Native.GetWindowThreadProcessId(hwnd, out pid);
            if ((int)pid == _selfPid) { _fgProc = "VAssist"; return false; }   // dung bam vao chinh minh
            // Ten process cache theo pid; lam moi moi 2 s phong khi pid bi tai su dung.
            if (pid != _fgPid || now - _fgPidAt > 2000)
            {
                _fgPid = pid;
                _fgPidAt = now;
                _fgProc = SafeProcName(pid);
            }
            bool match = _cfg.TargetProcess.Length == 0;
            foreach (string t in _cfg.TargetProcess)
                if (_fgProc.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0) { match = true; break; }
            if (match) _gamePid = pid;          // hook dung pid nay de quyet dinh nuot click
            return match;
        }

        private static string SafeProcName(uint pid)
        {
            try { return Process.GetProcessById((int)pid).ProcessName; }
            catch { return ""; }
        }

        // Nha V / trigger neu dang giu - tranh ket phim khi thoat dot ngot.
        private static void SafeRelease()
        {
            try
            {
                if (_emit != null)
                    lock (_vLock)
                    {
                        if (_vHolders != 0) { _emit.Up(); _vHolders = 0; }
                    }
                if (_trig != null)
                {
                    _trigTimer.Change(Timeout.Infinite, Timeout.Infinite);
                    TrigUp();
                    TrigButtonUp();
                }
            }
            catch { }
        }

        // O che do bat/tat, biet dang BAT hay TAT la quan trong nhat. Tieu de cua
        // so thay ngay tren taskbar ma khong can alt-tab ra doc log.
        private static void UpdateTitle()
        {
            string chain = _cfg.Chain == ChainMode.Off ? ""
                : " -> " + Thread.VolatileRead(ref _nextMs) + " ms -> " + _cfg.TriggerKey + " [" + ChainName() + "]";
            // chain + delay_first_ms: "dau/noi" ms
            string delay = DelayFor(true) != DelayFor(false)
                ? DelayFor(true) + "/" + DelayFor(false) : DelayFor(false).ToString(CultureInfo.InvariantCulture);
            Log.Title((_armed ? "[BAT] " : "[tat] ") + (_autoOn ? "[AUTO] " : "") + "VAssist   " + _cfg.TriggerKey + " -> " +
                      delay + " ms -> " + _cfg.EmitKey + chain +
                      (_cfg.ToggleKey.IsNone ? "" : "     (" + _cfg.ToggleKey + " = bat/tat)"));
        }

        private static string ChainName()
        {
            switch (_cfg.Chain)
            {
                case ChainMode.Buffer: return "buffer";
                case ChainMode.Hold: return "hold";
            }
            return "off";
        }

        // ---------------------------------------------------------------------
        private static void Usage()
        {
            Console.WriteLine("VAssist [config.ini] [che do]");
            Console.WriteLine();
            Console.WriteLine("  (khong co gi)        chay: chuot phai -> cho delay_ms -> bam V");
            Console.WriteLine("  --watch              do ten process cua so dang focus (tim ten exe cua game)");
            Console.WriteLine("  --probe [fps] [ms]   game chay o fps nay thay lich the nao;");
            Console.WriteLine("                       them so ms nhat chem de tinh ty le V den som");
            Console.WriteLine("  --selftest [n]       chay bo lich that voi F24 (vo hai), do do chinh xac");
            Console.WriteLine("  --admin              chay lai bang quyen Administrator (khi game chay admin)");
            Console.WriteLine("  --help");
        }

        private static void Banner()
        {
            int d = Thread.VolatileRead(ref _delayMs);
            Console.WriteLine("================================================================");
            Console.WriteLine(" VAssist - chuot phai -> CHO dao chem xong -> moi bam " + _cfg.EmitKey);
            Console.WriteLine("           tang OS: hook + SendInput, khong dung vao game");
            Console.WriteLine("================================================================");
            Console.WriteLine(" config   : " + _cfgPath + (File.Exists(_cfgPath) ? "" : "  (khong thay -> dung mac dinh)"));
            Console.WriteLine(" quyen    : " + (IsElevated() ? "Administrator" : "nguoi dung thuong"));
            Console.WriteLine(" chay nen : " + _hardened);
            Console.WriteLine("----------------------------------------------------------------");
            Console.WriteLine(F(" lich     : {0} {1}  --( {2} ms )-->  {3} xuong, giu {4:0} ms, nha{5}",
                _cfg.TriggerKey, _cfg.From == StartFrom.Down ? "xuong" : "nha ra", d, _cfg.EmitKey, _cfg.HoldMs,
                _cfg.PressCount > 1 ? F("   (x{0}, nghi {1:0} ms)", _cfg.PressCount, _cfg.PressGapMs) : ""));
            Console.WriteLine(F("            {0} ms = {1:0.0} frame o {2:0} fps", d, d / _cfg.FrameMs, _cfg.GameFps));
            if (_cfg.Chain == ChainMode.Off)
            {
                Console.WriteLine(" click lai: " + (_cfg.Reclick == ReclickMode.Restart
                    ? "restart - dem lai tu click MOI NHAT -> V khong bao gio den som"
                    : "ignore  - giu moc click DAU, bo qua click trong luc cho"));
                Console.WriteLine(" chem tiep: off - cu click ke tiep la cua ban (chain = buffer de khoi spam)");
            }
            else
            {
                int nx = Thread.VolatileRead(ref _nextMs);
                Console.WriteLine(" chem tiep: " + (_cfg.Chain == ChainMode.Buffer
                    ? "buffer - click bat ky luc nao trong vong = NHO, tool tu click dung luc"
                    : "hold   - giu " + _cfg.TriggerKey + " = chem lien tuc, buong tay = dung"));
                Console.WriteLine(F("            {0} xuong --( {1} ms )--> tool click {2}     mot vong = {3} ms",
                    _cfg.EmitKey, nx, _cfg.TriggerKey, d + nx));
                int fd = DelayFor(true);
                Console.WriteLine(fd != d
                    ? F(" nhat dau : nhat do BAN click cho {0} ms roi moi {1} (delay_first_ms); nhat tool click {2} ms",
                        fd, _cfg.EmitKey, d)
                    : " nhat dau : nhu nhat noi (" + d + " ms). Nhat dau hay mat dame thi dat delay_first_ms");
            }
            if (!_cfg.AutoKey.IsNone)
            {
                Console.WriteLine(" " + _cfg.AutoKey.Name.PadRight(9) + ": AUTO - " + (_cfg.Auto == AutoMode.Toggle
                    ? "an de BAT, an lai de TAT"
                    : "giu de chay, buong de dung") + ": tool tu " + _cfg.TriggerKey + " -> " + _cfg.EmitKey + " -> " +
                    _cfg.TriggerKey + "...");
                Console.WriteLine("            dang AUTO ma GIU " + _cfg.TriggerKey + " = nhu khong co tool (khong " + _cfg.EmitKey +
                    ", khong click), buong la chay tiep ngay");
            }
            if (!_cfg.TriggerButton.IsNone)
                Console.WriteLine(" " + _cfg.TriggerButton.Name.PadRight(9) + ": = " + _cfg.TriggerKey + " khi tool BAT (nhan = click, giu" +
                                  " = giu, moi thu nhu " + _cfg.TriggerKey + " that). " + _cfg.TriggerKey + " that van dung duoc");
            if (!_cfg.VButton.IsNone)
                Console.WriteLine(" " + _cfg.VButton.Name.PadRight(9) + ": = go phim " + _cfg.EmitKey + " khi tool BAT (game nhan " +
                                  _cfg.EmitKey + ", khong nhan " + _cfg.VButton + "). Tach biet voi " + _cfg.EmitKey +
                                  " tu dong");
            Console.WriteLine(" bat/tat  : " + (_cfg.ToggleKey.IsNone ? "(khong co phim)" : _cfg.ToggleKey.Name) +
                              "    luc khoi dong: " + (_armed ? "BAT" : "TAT"));
            if (_cfg.ArmKeys.Length > 0 || _cfg.DisarmKeys.Length > 0)
                Console.WriteLine(" tu dong  : bam " + Keys.Names(_cfg.ArmKeys) + " -> BAT     bam " +
                                  Keys.Names(_cfg.DisarmKeys) + " -> TAT   (chi khi dang o trong game)");
            if (!_cfg.DelayUpKey.IsNone || !_cfg.DelayDownKey.IsNone)
                Console.WriteLine(F(" tune nong: {0} / {1} = delay_ms +/- {2} ms{3}", _cfg.DelayUpKey, _cfg.DelayDownKey,
                    _cfg.DelayStepMs, _cfg.SaveTuning ? "   (tu luu vao config)" : ""));
            if (_cfg.Chain != ChainMode.Off && (!_cfg.FirstUpKey.IsNone || !_cfg.FirstDownKey.IsNone))
                Console.WriteLine(F("            {0} / {1} = delay_first_ms +/- {2} ms (nhat dau)", _cfg.FirstUpKey,
                    _cfg.FirstDownKey, _cfg.DelayStepMs));
            if (_cfg.Chain != ChainMode.Off && (!_cfg.NextUpKey.IsNone || !_cfg.NextDownKey.IsNone))
                Console.WriteLine(F("            {0} / {1} = next_ms +/- {2} ms", _cfg.NextUpKey, _cfg.NextDownKey,
                    _cfg.DelayStepMs));
            Console.WriteLine(F(" gui      : {0}   ({1}: vk 0x{2:X2}, scancode 0x{3:X2})",
                _cfg.SendMode, _cfg.EmitKey, _cfg.EmitKey.Code, _emit.ScanCode));
            Console.WriteLine(" chi khi  : " + (_cfg.RequireFocus
                ? "cua so focus la " + (_cfg.TargetProcess.Length > 0
                    ? "[" + string.Join(", ", _cfg.TargetProcess) + "]"
                    : "BAT KY (nen dat target_process)")
                : "LUON LUON (require_focus = false)"));
            Console.WriteLine("----------------------------------------------------------------");
            Console.WriteLine(" " + _cfg.PanicKey + " = thoat ngay, nha het phim.");
            Console.WriteLine("----------------------------------------------------------------");
        }

        // Nhung cai khien nguoi ta ngoi ca buoi khong hieu vi sao khong an.
        private static void Preflight()
        {
            double frame = _cfg.FrameMs;
            int d = Thread.VolatileRead(ref _delayMs);

            if (_cfg.HoldMs <= frame)
                Warn(F("hold_ms = {0:0.0} khong vuot 1 frame ({1:0.0} ms o {2:0} fps). Game doc phim MOT lan moi " +
                       "frame (Unity Input.GetKey, DirectInput) se bo sot {3} - dung trieu chung 'tool bam ma game " +
                       "khong nhan'. Dat hold_ms >= {4:0}.",
                       _cfg.HoldMs, frame, _cfg.GameFps, _cfg.EmitKey, Math.Ceiling(frame * 1.5)));

            if (_cfg.PressCount > 1 && _cfg.PressGapMs <= frame)
                Warn(F("press_gap_ms = {0:0.0} khong vuot 1 frame ({1:0.0} ms): game se thay {2} lan bam dinh " +
                       "thanh MOT lan giu dai. Dat press_gap_ms >= {3:0}.",
                       _cfg.PressGapMs, frame, _cfg.PressCount, Math.Ceiling(frame * 1.5)));

            if (d < 100)
                Warn(F("delay_ms = {0}: gan nhu bam {1} ngay luc click, dao chua kip chem. " +
                       "Day dung la cai ban muon tranh.", d, _cfg.EmitKey));

            if (_cfg.RequireFocus && _cfg.TargetProcess.Length == 0)
                Warn("target_process de trong -> tool bam " + _cfg.EmitKey + " vao BAT KY cua so nao dang focus. " +
                     "Chay 'VAssist.exe --watch' lay ten exe cua game roi dien vao.");
            if (!_cfg.RequireFocus)
                Warn("require_focus = false: click " + _cfg.TriggerKey + " o BAT CU DAU (desktop, trinh duyet...) " +
                     "cung sinh ra " + _cfg.EmitKey + ".");

            if (_cfg.TriggerKey.Is(Keys.MouseVk(1)))
                Warn("trigger_key = MOUSE1 (chuot trai): moi phat ban / nhat chem thuong deu sinh ra " + _cfg.EmitKey +
                     ". Chem nang thuong la MOUSE2.");

            if (_emit.ScanCode == 0 && _cfg.SendMode != "vk")
                Warn("emit_key khong co scancode tren layout ban phim nay -> dat send_mode = vk.");

            if (_cfg.Chain != ChainMode.Off)
            {
                if (_cfg.Chain == ChainMode.Hold)
                    Log.Say("   (chain = hold: " + _cfg.TriggerKey + " cua ban bi NUOT, game chi thay click cua tool; giu " +
                            _cfg.TriggerKey + " = chem lien tuc. Cam sung thi TAT tool (" + _cfg.ToggleKey +
                            " / arm_keys), khong thi ngam bi nuot.)");
                else if (_cfg.ClickThrough)
                    Log.Say("   (chain = buffer, click_through: " + _cfg.TriggerKey + " luon vao game ngay, giu la giu" +
                            " ngay. Click trong luc vong chay thi tool click lai dung moc chem tiep.)");
                else
                    Log.Say("   (chain = buffer: trong luc vong dang chay, " + _cfg.TriggerKey + " cua ban bi NUOT de" +
                            " khong cat ngang nhat dang chem; toi moc chem tiep tool tu bam, ban con giu thi tool" +
                            " giu theo. Cam sung thi TAT tool (" + _cfg.ToggleKey + " / arm_keys).)");
                int nx = Thread.VolatileRead(ref _nextMs);
                if (nx < _cfg.BurstMs)
                    Log.Say(F("   (next_ms = {0} ngan hon luc nha {1} ({2:0} ms) -> tool click chem tiep ngay khi nha {1})",
                        nx, _cfg.EmitKey, _cfg.BurstMs));
            }

            if (!_cfg.AutoKey.IsNone && _cfg.Chain == ChainMode.Off)
                Warn("auto_key = " + _cfg.AutoKey + " can chain = buffer (hoac hold) moi tu chem tiep duoc -> dang chain = off," +
                     " phim AUTO se khong lam gi.");
            if (!_cfg.TriggerButton.IsNone)
                Log.Say("   (trigger_button = " + _cfg.TriggerButton + ": khi tool BAT, " + _cfg.TriggerButton + " thanh " +
                        _cfg.TriggerKey + " -> viec " + _cfg.TriggerButton + " van lam trong game (nhat do, tuong tac...) se" +
                        " khong ra. Can thi TAT tool (" + _cfg.ToggleKey + ").)");
            if (!_cfg.VButton.IsNone)
                Warn("v_button = " + _cfg.VButton + ": khi tool BAT, " + _cfg.VButton + " thanh " + _cfg.EmitKey +
                     (_cfg.VButton.Is(Keys.MouseVk(1)) ? " -> KHONG ban, KHONG chem nhe, KHONG click menu trong game duoc" : "") +
                     ". Cam sung / mo menu thi TAT tool (" + _cfg.ToggleKey + ")" +
                     (_cfg.ArmKeys.Length == 0 && _cfg.DisarmKeys.Length == 0
                         ? ", hoac dat arm_keys / disarm_keys cho tool tu tat khi doi sung." : "."));

            // Trung phim: moi nut chi nen lam mot viec.
            var named = new List<KeyValuePair<string, Bind>>();
            named.Add(new KeyValuePair<string, Bind>("trigger_key", _cfg.TriggerKey));
            named.Add(new KeyValuePair<string, Bind>("trigger_button", _cfg.TriggerButton));
            named.Add(new KeyValuePair<string, Bind>("auto_key", _cfg.AutoKey));
            named.Add(new KeyValuePair<string, Bind>("toggle_key", _cfg.ToggleKey));
            named.Add(new KeyValuePair<string, Bind>("panic_key", _cfg.PanicKey));
            named.Add(new KeyValuePair<string, Bind>("delay_up_key", _cfg.DelayUpKey));
            named.Add(new KeyValuePair<string, Bind>("delay_down_key", _cfg.DelayDownKey));
            named.Add(new KeyValuePair<string, Bind>("first_up_key", _cfg.FirstUpKey));
            named.Add(new KeyValuePair<string, Bind>("first_down_key", _cfg.FirstDownKey));
            named.Add(new KeyValuePair<string, Bind>("next_up_key", _cfg.NextUpKey));
            named.Add(new KeyValuePair<string, Bind>("next_down_key", _cfg.NextDownKey));
            named.Add(new KeyValuePair<string, Bind>("v_button", _cfg.VButton));
            foreach (Bind b in _cfg.ArmKeys) named.Add(new KeyValuePair<string, Bind>("arm_keys", b));
            foreach (Bind b in _cfg.DisarmKeys) named.Add(new KeyValuePair<string, Bind>("disarm_keys", b));
            for (int i = 0; i < named.Count; i++)
            {
                Bind a = named[i].Value;
                if (a.IsNone) continue;
                if (a.Kind == BindKind.Key && a.Code == _cfg.EmitKey.Code)
                    Warn(named[i].Key + " = " + a.Name + " trung emit_key. Hook tu loc " + _cfg.EmitKey +
                         " cua chinh tool, nhung o che do poll thi KHONG -> tool tu kich hoat chinh no.");
                for (int j = i + 1; j < named.Count; j++)
                {
                    Bind b = named[j].Value;
                    if (b.IsNone || a.Vk != b.Vk || named[i].Key == named[j].Key) continue;
                    Warn(named[i].Key + " va " + named[j].Key + " cung la " + a.Name + " -> mot cu bam lam hai viec.");
                }
            }

            if (!IsElevated())
                Log.Say("   (chua chay quyen admin. Neu game chay Administrator thi hook khong nghe duoc chuot trong game" +
                        " va SendInput bi chan im lang -> VAssist.exe --admin)");
        }

        // =====================================================================
        //  --watch : tim ten exe cua game. Gan nhu ai cung can buoc nay.
        // =====================================================================
        private static int Watch()
        {
            Console.WriteLine("================================================================");
            Console.WriteLine(" WATCH - alt-tab sang game, ten exe se hien ra o day.");
            Console.WriteLine(" Chep ten do vao  target_process  trong config.ini. Ctrl+C de thoat.");
            Console.WriteLine("================================================================");
            Console.WriteLine(" target_process hien tai: " +
                              (_cfg.TargetProcess.Length > 0 ? string.Join(", ", _cfg.TargetProcess) : "(trong)"));
            string lastKey = "";
            var sb = new StringBuilder(512);
            while (true)
            {
                IntPtr hwnd = Native.GetForegroundWindow();
                uint pid;
                Native.GetWindowThreadProcessId(hwnd, out pid);
                string pname = SafeProcName(pid);
                sb.Length = 0;
                Native.GetWindowTextW(hwnd, sb, sb.Capacity);
                string title = sb.ToString();
                string key = pname + "|" + title;
                if (key != lastKey && pname.Length > 0)
                {
                    lastKey = key;
                    bool match = false;
                    foreach (string t in _cfg.TargetProcess)
                        if (pname.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0) match = true;
                    Console.WriteLine();
                    Console.WriteLine("  process : " + pname + "   (pid " + pid + ")");
                    Console.WriteLine("  tieu de : " + title);
                    Console.WriteLine("  quyen   : " + (CanInspect(pid)
                        ? "doc duoc (cung muc quyen)"
                        : "KHONG doc duoc -> nhieu kha nang chay Administrator, can --admin"));
                    Console.WriteLine("  khop    : " + (match
                        ? "CO - tool se bam " + _cfg.EmitKey + " o cua so nay"
                        : "khong - tool se im o cua so nay"));
                    Console.WriteLine("  config  : target_process = " + pname);
                }
                Thread.Sleep(250);
            }
        }

        private static bool CanInspect(uint pid)
        {
            try
            {
                Process p = Process.GetProcessById((int)pid);
                IntPtr h = p.Handle;      // nem Win32Exception neu khong mo duoc
                return h != IntPtr.Zero;
            }
            catch { return false; }
        }

        // =====================================================================
        //  --probe : game chay N fps thi THAY lich nay the nao.
        //  Tool dem gio chinh xac toi 0.1 ms, nhung game chi nhin dong ho qua
        //  tung frame: click va V deu chi duoc thay o frame ke tiep. Day la sai
        //  so that su, va la ly do delay_ms can them ~1 frame bien an toan.
        // =====================================================================
        private const double PROBE_JITTER = 0.15;   // frame time dao dong +-15 %
        private const int PROBE_N = 20000;

        private static int Probe(double fps, double slashMs)
        {
            if (fps < 10) fps = 10;
            if (fps > 1000) fps = 1000;
            double fr = 1000.0 / fps;
            double D = Thread.VolatileRead(ref _delayMs), H = _cfg.HoldMs;

            Console.WriteLine("================================================================");
            Console.WriteLine(F(" PROBE - game chay {0:0} fps ({1:0.0} ms/frame) thay lich nay the nao?", fps, fr));
            Console.WriteLine("================================================================");
            Console.WriteLine(" LICH CUA TOOL (dong ho that):");
            Console.WriteLine(F("   +{0,7:0.0} ms   {1,-8} {2,-6}  <- ban click, dao bat dau chem",
                0.0, _cfg.TriggerKey, _cfg.From == StartFrom.Down ? "xuong" : "nha"));
            double t = D;
            for (int i = 0; i < _cfg.PressCount; i++)
            {
                if (i > 0) t += _cfg.PressGapMs;
                Console.WriteLine(F("   +{0,7:0.0} ms   {1,-8} xuong {2}", t, _cfg.EmitKey, i == 0 ? "  <- delay_ms" : ""));
                t += H;
                Console.WriteLine(F("   +{0,7:0.0} ms   {1,-8} len   {2}", t, _cfg.EmitKey, i == 0 ? "  <- hold_ms" : ""));
            }
            if (_cfg.From == StartFrom.Up)
                Console.WriteLine("   (start_from = up: dem tu luc NHA chuot. Nhat chem thuong bat dau tu luc NHAN,\n" +
                                  "    nen thuc te V con tre hon bang thoi gian ban giu chuot.)");
            Console.WriteLine("----------------------------------------------------------------");

            Console.WriteLine(" 1) Game co THAY cu bam " + _cfg.EmitKey + " khong?");
            Console.WriteLine("    Game Unity / DirectInput doc phim MOT lan moi frame. Bam xuong roi nha");
            Console.WriteLine("    gon giua hai lan doc = game khong he biet.");
            if (H > fr * (1 + PROBE_JITTER))
                Console.WriteLine(F("    giu {0:0.0} ms = {1:0.0} frame  -> CO, moi lan. Chiu duoc fps tut toi {2:0} fps.",
                    H, H / fr, 1000.0 / H));
            else
                Console.WriteLine(F("    giu {0:0.0} ms ~ 1 frame -> co lan khong thay. Tang hold_ms len >= {1:0}.",
                    H, Math.Ceiling(fr * 1.5)));
            Console.WriteLine("----------------------------------------------------------------");

            // Chia khoang theo ms THAT ma game thay (frame time dao dong nen
            // "so frame x 16.7" khong phai so ms that).
            double bw = Math.Max(1.0, Math.Round(fr / 3.0));
            var rnd = new Random(20261123);
            var hist = new SortedDictionary<int, int>();
            int miss = 0;
            double minI = double.MaxValue, maxI = 0;
            for (int k = 0; k < PROBE_N; k++)
            {
                double tc, tv; int frames;
                if (!SimOnce(rnd, fr, D, H, out tc, out tv, out frames)) { miss++; continue; }
                double iv = tv - tc;
                int bucket = (int)Math.Floor(iv / bw);
                int c;
                hist.TryGetValue(bucket, out c);
                hist[bucket] = c + 1;
                if (iv < minI) minI = iv;
                if (iv > maxI) maxI = iv;
            }
            Console.WriteLine(" 2) Game thay " + _cfg.EmitKey + " cach click bao lau?");
            Console.WriteLine("    Click va " + _cfg.EmitKey + " deu chi duoc thay o frame KE TIEP, nen game khong thay");
            Console.WriteLine(F("    dung {0:0} ms (mo phong {1} lan, frame time dao dong +-{2:0} %):",
                D, PROBE_N, PROBE_JITTER * 100));
            foreach (KeyValuePair<int, int> kv in hist)
            {
                double pct = 100.0 * kv.Value / PROBE_N;
                if (pct < 0.05) continue;
                string range = F("{0:0}..{1:0} ms", kv.Key * bw, (kv.Key + 1) * bw);
                Console.WriteLine(F("       {0,-14} {1,-25} {2,5:0.0} %",
                    range, new string('#', (int)Math.Ceiling(pct / 2)), pct));
            }
            if (miss > 0)
                Console.WriteLine(F("       BO SOT              {0,5:0.0} %   (nha {1} truoc khi frame ke tiep kip doc)",
                    100.0 * miss / PROBE_N, _cfg.EmitKey));
            if (miss < PROBE_N)
                Console.WriteLine(F("    => som nhat {0:0.0} ms, tre nhat {1:0.0} ms: sai so ~ +-1 frame.", minI, maxI));
            Console.WriteLine(F("       Chinh delay_ms tung buoc nho hon 1 frame ({0:0.0} ms) gan nhu khong khac gi.", fr));
            Console.WriteLine("----------------------------------------------------------------");

            if (slashMs > 0)
            {
                int early = 0, lateN = 0, missed = 0;
                double lateSum = 0;
                rnd = new Random(7);
                for (int k = 0; k < PROBE_N; k++)
                {
                    double tc, tv; int frames;
                    if (!SimOnce(rnd, fr, D, H, out tc, out tv, out frames)) { missed++; continue; }
                    if (tv < tc + slashMs) early++;
                    else { lateSum += tv - (tc + slashMs); lateN++; }
                }
                Console.WriteLine(F(" 3) Neu nhat chem dai {0:0} ms:", slashMs));
                Console.WriteLine(F("    {0} den TRUOC khi chem xong : {1,5:0.0} %    <- game nuot mat / cat ngang nhat chem",
                    _cfg.EmitKey, 100.0 * early / PROBE_N));
                if (lateN > 0)
                    Console.WriteLine(F("    {0} den sau, tre trung binh : {1,5:0.0} ms   <- thoi gian phi",
                        _cfg.EmitKey, lateSum / lateN));
                int safe = SafeDelay(fr, H, slashMs);
                Console.WriteLine(F("    => delay_ms an toan nho nhat: ~{0} ms  (= chem + {1:0} ms, ~{2:0.0} frame)",
                    safe, safe - slashMs, (safe - slashMs) / fr));
                if (D < safe)
                    Warn(F("delay_ms hien tai ({0:0}) nho hon muc an toan -> se co lan {1} den som.", D, _cfg.EmitKey));
                else if (D > safe + 2 * fr)
                    Console.WriteLine(F("    (delay_ms hien tai {0:0} con du ~{1:0} ms -> co the ha bot)", D, D - safe));
            }
            else
            {
                Console.WriteLine(" 3) Biet (hoac doan) nhat chem dai bao nhieu ms? Them vao lenh de tinh ty le");
                Console.WriteLine(F("    {0} den som:   VAssist.exe --probe {1:0} {2:0}",
                    _cfg.EmitKey, fps, Math.Max(0, D - 20)));
            }
            return 0;
        }

        // Mot lan mo phong. Frame dau tien sau click = luc game thay click (nhat
        // chem bat dau); frame dau tien sau luc V xuong = luc game thay V. V da nha
        // truoc frame do thi game khong thay (tra ve false).
        private static bool SimOnce(Random rnd, double fr, double D, double H,
                                    out double tc, out double tv, out int frames)
        {
            double t = -rnd.NextDouble() * fr;   // frame gan nhat TRUOC luc click
            tc = double.NaN; tv = double.NaN; frames = 0;
            int ic = -1, i = 0;
            while (true)
            {
                t += fr * (1.0 + (rnd.NextDouble() * 2.0 - 1.0) * PROBE_JITTER);
                i++;
                if (ic < 0 && t >= 0) { ic = i; tc = t; }
                if (t >= D)
                {
                    if (t >= D + H) return false;
                    tv = t;
                    frames = i - ic;
                    return true;
                }
            }
        }

        // delay_ms nho nhat ma 4000 lan mo phong khong co lan nao V den som.
        private static int SafeDelay(double fr, double H, double slash)
        {
            int lo = (int)Math.Floor(slash), hi = (int)Math.Ceiling(slash + 6 * fr);
            for (int d = lo; d <= hi; d++)
            {
                var rnd = new Random(99);
                bool bad = false;
                for (int k = 0; k < 4000 && !bad; k++)
                {
                    double tc, tv; int frames;
                    if (!SimOnce(rnd, fr, d, H, out tc, out tv, out frames)) bad = true;
                    else if (tv < tc + slash) bad = true;
                }
                if (!bad) return d;
            }
            return hi;
        }

        // =====================================================================
        //  --selftest : chay DUNG thread ban that, dung bo lich that, nhung tu
        //  goi Trigger() / OnTrigger() thay cho click, bam F24 (VK 0x87) thay
        //  cho V va F23 (VK 0x86) thay cho cu click chem tiep cua chain.
        //  Khong dat hook, khong dung chuot that, khong ghi config.
        // =====================================================================
        private static int SelfTest(int trials)
        {
            if (trials < 2) trials = 2;
            if (trials > 50) trials = 50;
            _selfTesting = true;
            _cfg.RequireFocus = false;
            _cfg.Verbose = false;
            _cfg.SaveTuning = false;
            _armed = true;
            _emit = new KeyEmitter(Keys.FromVk(0x87, "F24"), _cfg.SendMode);
            _trig = new KeyEmitter(Keys.FromVk(0x86, "F23"), _cfg.SendMode);
            ChainMode keepChain = _cfg.Chain;
            StartFrom keepFrom = _cfg.From;
            _cfg.Chain = ChainMode.Off;          // [1]..[4] thu lich goc; chain thu rieng o [5]..[10]
            int D = Thread.VolatileRead(ref _delayMs);
            double H = _cfg.HoldMs;
            int tail = (int)Math.Ceiling(_cfg.BurstMs) + 150;

            Console.WriteLine("================================================================");
            Console.WriteLine(" SELF-TEST - chay DUNG bo lich that, nhung bam F24 thay cho " + _cfg.EmitKey);
            Console.WriteLine("================================================================");
            Console.WriteLine(F(" lich     : click --( {0} ms )--> F24 giu {1:0} ms{2}", D, H,
                _cfg.PressCount > 1 ? F("   x{0}, nghi {1:0} ms", _cfg.PressCount, _cfg.PressGapMs) : ""));
            Console.WriteLine(" phim     : F24 - vo hai, khong ung dung nao dung");
            Console.WriteLine(" click    : self-test tu goi vao bo lich - khong hook, khong dung chuot that");
            Console.WriteLine(" chain    : tool bam F23 thay cho cu click chem tiep (" + _cfg.TriggerKey + ")");
            Console.WriteLine(" chay nen : " + HardenTiming());
            Console.WriteLine("----------------------------------------------------------------");

            _record = true;
            Warmup();
            _emitThread = new Thread(EmitLoop);
            _emitThread.IsBackground = true;
            _emitThread.Priority = ThreadPriority.AboveNormal;
            _emitThread.Start();
            StartVButtonThread();
            Thread.Sleep(50);

            var rnd = new Random(7);
            bool ok = true;

            // [1] click don
            Console.WriteLine(F(" [1] {0} click don, cach nhau ngau nhien", trials));
            var lat = new List<double>();
            var hold = new List<double>();
            for (int i = 0; i < trials; i++)
            {
                ClearFires();
                long ts = Stopwatch.GetTimestamp();
                Trigger(ts);
                Thread.Sleep(D + tail + rnd.Next(0, 150));
                List<FireRec> f = TakeFires();
                if (f.Count != 1)
                {
                    ok = false;
                    Console.WriteLine(F("     lan {0}: ban {1} lan (phai la 1)  -> SAI", i + 1, f.Count));
                    continue;
                }
                lat.Add(f[0].DownMs - Ms(ts));
                hold.Add(f[0].UpMs - f[0].DownMs);
            }
            if (lat.Count > 0)
            {
                double m, sd, mn, mx, hm, hsd, hmn, hmx;
                Stats(lat, out m, out sd, out mn, out mx);
                Stats(hold, out hm, out hsd, out hmn, out hmx);
                Console.WriteLine(F("     F24 sau click : tb {0:0.00} ms   sd {1:0.00}   min {2:0.00}   max {3:0.00}   (dat {4})",
                    m, sd, mn, mx, D));
                Console.WriteLine(F("     giu F24       : tb {0:0.00} ms   min {1:0.00}   max {2:0.00}   (dat {3:0})",
                    hm, hmn, hmx, H));
                bool good = mn >= D - 0.01 && mx <= D + 2.0 && hmn >= H - 0.01;
                if (!good) ok = false;
                Console.WriteLine(good ? "     -> DUNG: khong lan nao som, tre nhat duoi 2 ms"
                                       : "     -> LECH: co lan som hoac tre qua 2 ms");
            }

            if (D < 60)
            {
                Console.WriteLine(" [2..4] bo qua: delay_ms < 60 ms, qua ngan de thu click lai / tat / tune giua chung.");
            }
            else
            {
                // [2] click lai giua chung, ca hai che do
                ReclickMode keep = _cfg.Reclick;
                ReclickMode[] modes = new ReclickMode[] { ReclickMode.Restart, ReclickMode.Ignore };
                foreach (ReclickMode mode in modes)
                {
                    _cfg.Reclick = mode;
                    ClearFires();
                    long t1 = Stopwatch.GetTimestamp();
                    Trigger(t1);
                    Thread.Sleep(D / 2);
                    long t2 = Stopwatch.GetTimestamp();
                    Trigger(t2);
                    Thread.Sleep(D + tail);
                    List<FireRec> f = TakeFires();
                    long refTs = mode == ReclickMode.Restart ? t2 : t1;
                    double at = f.Count == 1 ? f[0].DownMs - Ms(refTs) : double.NaN;
                    bool good = f.Count == 1 && at >= D - 0.01 && at <= D + 2.0;
                    if (!good) ok = false;
                    Console.WriteLine(F(" [2] click lai sau {0} ms, reclick = {1}", D / 2,
                        mode == ReclickMode.Restart ? "restart" : "ignore"));
                    Console.WriteLine(good
                        ? F("     ban 1 lan, +{0:0.00} ms sau click {1}  -> DUNG", at,
                            mode == ReclickMode.Restart ? "THU HAI" : "DAU TIEN")
                        : F("     ban {0} lan  -> SAI", f.Count));
                }
                _cfg.Reclick = keep;

                // [3] tat tool trong luc dang cho
                {
                    ClearFires();
                    Trigger(Stopwatch.GetTimestamp());
                    Thread.Sleep(D / 3);
                    _armed = false;
                    CancelPending(null);
                    Thread.Sleep(D + tail);
                    List<FireRec> f = TakeFires();
                    _armed = true;
                    bool good = f.Count == 0;
                    if (!good) ok = false;
                    Console.WriteLine(" [3] tat tool trong luc " + _cfg.EmitKey + " dang cho");
                    Console.WriteLine(good ? "     khong ban gi  -> DUNG" : F("     van ban {0} lan  -> SAI", f.Count));
                }

                // [4] tune nong trong luc dang cho
                {
                    int step = Math.Max(_cfg.DelayStepMs, 10) * 3;
                    ClearFires();
                    long ts = Stopwatch.GetTimestamp();
                    Trigger(ts);
                    Thread.Sleep(D / 3);
                    Interlocked.Exchange(ref _delayMs, D + step);
                    _wake.Set();
                    Thread.Sleep(D + step - D / 3 + tail);
                    List<FireRec> f = TakeFires();
                    Interlocked.Exchange(ref _delayMs, D);
                    double at = f.Count == 1 ? f[0].DownMs - Ms(ts) : double.NaN;
                    bool good = f.Count == 1 && at >= D + step - 0.01 && at <= D + step + 2.0;
                    if (!good) ok = false;
                    Console.WriteLine(F(" [4] doi delay_ms {0} -> {1} trong luc dang cho (tune nong)", D, D + step));
                    Console.WriteLine(good
                        ? F("     ban o +{0:0.00} ms  -> DUNG, theo so moi", at)
                        : F("     ban {0} lan{1}  -> SAI", f.Count, f.Count == 1 ? F(" o +{0:0.00} ms", at) : ""));
                }

                // [5]..[10] thu voi nhat dau = nhat noi va click_through = false (nuot);
                // [11] thu rieng delay_first_ms; [12] thu rieng click_through = true.
                int keepFirst = Thread.VolatileRead(ref _delayFirstMs);
                bool keepThrough = _cfg.ClickThrough;
                Interlocked.Exchange(ref _delayFirstMs, 0);
                _cfg.ClickThrough = false;
                if (!ChainTests(D, tail)) ok = false;
                if (!MirrorTests(D, tail)) ok = false;
                Interlocked.Exchange(ref _delayFirstMs, keepFirst);
                if (!FirstTests(D, tail)) ok = false;
                Interlocked.Exchange(ref _delayFirstMs, 0);
                if (!ThroughTests(D, tail)) ok = false;
                if (!TriggerButtonTests(D, tail)) ok = false;
                if (!AutoTests(D, tail)) ok = false;
                if (!AutoHoldTests(D, tail)) ok = false;
                Interlocked.Exchange(ref _delayFirstMs, keepFirst);
                _cfg.ClickThrough = keepThrough;
            }
            _cfg.Chain = keepChain;
            _cfg.From = keepFrom;

            _running = false;
            _wake.Set();
            _emitThread.Join(2000);
            SafeRelease();

            Console.WriteLine("----------------------------------------------------------------");
            Console.WriteLine(F(" SendInput : {0} lan bi tu choi{1}", Injector.Failures,
                Injector.Failures > 0 ? "  (win32 error " + Injector.LastError + ")" : "  - OK"));
            if (Injector.Failures > 0) { Warn("SendInput bi chan. Thu: VAssist.exe --admin"); ok = false; }
            else if (ok) Console.WriteLine(" KET LUAN: lich dung moi truong hop, chinh xac duoi 1 ms.\n" +
                                           "           Sai so con lai nam o frame cua game -> xem --probe.");
            else Warn("Co truong hop SAI/LECH. May dang tai nang? Dong bot ung dung roi chay lai.");
            return ok ? 0 : 1;
        }

        // [5]..[9] chain. Click "tay" o day = goi OnTrigger() / OnInput() y nhu hook
        // goi, nen kiem tra ca chuyen NUOT hay DE QUA. Tool bam F23 thay chuot phai.
        private static bool ChainTests(int D, int tail)
        {
            bool ok = true;
            _cfg.From = StartFrom.Down;
            int N = Thread.VolatileRead(ref _nextMs);
            double gap = Math.Max(N, _cfg.BurstMs);     // tool khong click khi V con dang giu
            int cyc = (int)Math.Ceiling(D + gap);

            // [5] buffer: click, roi click them MOT lan trong luc dang chem
            {
                _cfg.Chain = ChainMode.Buffer;
                ClearFires(); ClearChains();
                long t0 = Stopwatch.GetTimestamp();
                bool e1 = OnTrigger(true, t0);                              // luc ranh -> vao game
                Thread.Sleep(30);
                bool e2 = OnTrigger(false, Stopwatch.GetTimestamp());
                Thread.Sleep(D / 2);
                bool e3 = OnTrigger(true, Stopwatch.GetTimestamp());        // dang chem -> nuot (khong cat nhat dau), nho
                Thread.Sleep(30);
                bool e4 = OnTrigger(false, Stopwatch.GetTimestamp());
                Thread.Sleep(2 * cyc + tail);
                List<FireRec> f = TakeFires();
                List<double> c = TakeChains();
                bool good = !e1 && !e2 && e3 && e4 && f.Count == 2 && c.Count == 1;
                double v1 = 0, nx = 0, v2 = 0;
                if (good)
                {
                    v1 = f[0].DownMs - Ms(t0);
                    nx = c[0] - f[0].DownMs;
                    v2 = f[1].DownMs - c[0];
                    good = Near(v1, D) && Near(nx, gap) && Near(v2, D);
                }
                if (!good) ok = false;
                Console.WriteLine(F(" [5] chain = buffer, next_ms = {0}: click, roi click them 1 lan luc dang chem", N));
                Console.WriteLine(good
                    ? F("     {0} +{1:0.00} -> tool click +{2:0.00} sau {0} -> {0} +{3:0.00} -> het vong  -> DUNG",
                        _cfg.EmitKey, v1, nx, v2)
                    : F("     click luc ranh: {0}   click luc chem: {1}   {2} {3} lan   tool click {4} lan" +
                        "   (phai: de qua / nuot / 2 / 1)   {2} +{5:0.00} -> click +{6:0.00} -> {2} +{7:0.00}" +
                        " (phai {8} / {9:0} / {8}, tre toi da 2 ms)  -> SAI",
                        !e1 && !e2 ? "de qua" : "NUOT", e3 && e4 ? "nuot" : "DE QUA", _cfg.EmitKey, f.Count, c.Count,
                        v1, nx, v2, D, gap));
            }

            // [6] hold: giu 2.5 vong roi buong -> 3 vong, vong dang chay van xong
            {
                _cfg.Chain = ChainMode.Hold;
                ClearFires(); ClearChains();
                long t0 = Stopwatch.GetTimestamp();
                bool h1 = OnTrigger(true, t0);
                Thread.Sleep(cyc * 5 / 2);
                bool h2 = OnTrigger(false, Stopwatch.GetTimestamp());
                Thread.Sleep(cyc + tail);
                List<FireRec> f = TakeFires();
                List<double> c = TakeChains();
                bool good = h1 && h2 && f.Count == 3 && c.Count == 3;
                double first = 0;
                if (good)
                {
                    first = c[0] - Ms(t0);
                    good = first >= 0 && first <= 2.0;
                    for (int i = 0; i < 3 && good; i++)
                    {
                        if (!Near(f[i].DownMs - c[i], D)) good = false;
                        if (i < 2 && !Near(c[i + 1] - f[i].DownMs, gap)) good = false;
                    }
                }
                if (!good) ok = false;
                Console.WriteLine(F(" [6] chain = hold: giu {0} ms (2.5 vong) roi buong", cyc * 5 / 2));
                Console.WriteLine(good
                    ? F("     tool click ngay (+{0:0.00} ms), 3 vong x {1} ms, buong -> xong vong dang chay thi dung  -> DUNG",
                        first, cyc)
                    : F("     nuot nhan/nha: {0}/{1}   {2} {3} lan   tool click {4} lan   (phai: co/co, 3, 3)  -> SAI",
                        h1 ? "co" : "KHONG", h2 ? "co" : "KHONG", _cfg.EmitKey, f.Count, c.Count));
            }

            // [7] tat tool sau V, truoc moc chem tiep -> click dang nho bi bo
            if (gap - _cfg.BurstMs >= 20)
            {
                _cfg.Chain = ChainMode.Buffer;
                ClearFires(); ClearChains();
                long t0 = Stopwatch.GetTimestamp();
                OnTrigger(true, t0);
                OnTrigger(false, t0);
                Thread.Sleep(D / 2);
                OnTrigger(true, Stopwatch.GetTimestamp());
                OnTrigger(false, Stopwatch.GetTimestamp());
                SleepUntil(Ms(t0) + D + (_cfg.BurstMs + gap) / 2);
                _armed = false;
                CancelPending(null);
                Thread.Sleep(cyc + tail);
                _armed = true;
                List<FireRec> f = TakeFires();
                List<double> c = TakeChains();
                bool good = f.Count == 1 && c.Count == 0;
                if (!good) ok = false;
                Console.WriteLine(" [7] tat tool sau " + _cfg.EmitKey + ", truoc moc chem tiep");
                Console.WriteLine(good
                    ? "     " + _cfg.EmitKey + " 1 lan, tool khong click  -> DUNG"
                    : F("     {0} {1} lan, tool click {2} lan (phai 1 / 0)  -> SAI", _cfg.EmitKey, f.Count, c.Count));
            }
            else Console.WriteLine(" [7] bo qua: next_ms qua sat luc nha " + _cfg.EmitKey + ", khong chen lenh tat vao giua duoc.");

            if (_cfg.VButton.IsNone)
            {
                Console.WriteLine(" [8..9] bo qua: v_button = NONE.");
                return ok;
            }
            int vb = _cfg.VButton.Vk;

            // [8] v_button = V (o day F24). Tool TAT: nut de qua. Tool BAT: nut bi nuot,
            //     moi lan nhan = mot cu cham V dai hold_ms, du click nhanh hay giu lau.
            //     Ban tu bam V giua nhat chem -> tool bo V cua no + huy chem tiep; bam sau
            //     V cua tool -> huy chem tiep; bam V roi click phai -> chem tiep dung V
            //     cua ban + next_ms.
            {
                _cfg.Chain = ChainMode.Buffer;
                double H = _cfg.VButtonMs;

                _armed = false;
                ClearUserV();
                bool off = OnInput(vb, true, Stopwatch.GetTimestamp(), false);
                off |= OnInput(vb, false, Stopwatch.GetTimestamp(), false);
                bool offOk = !off && TakeUserVDown().Count == 0;
                _armed = true;

                // click nhanh 5 ms hay giu nut 120 ms -> deu la MOT cu cham V dai v_button_ms
                ClearUserV();
                bool idle = OnInput(vb, true, Stopwatch.GetTimestamp(), false);
                Thread.Sleep(5);
                idle &= OnInput(vb, false, Stopwatch.GetTimestamp(), false);
                Thread.Sleep((int)H + 60);
                OnInput(vb, true, Stopwatch.GetTimestamp(), false);
                Thread.Sleep(120);
                OnInput(vb, false, Stopwatch.GetTimestamp(), false);
                Thread.Sleep(30);
                List<double> ud = TakeUserVDown(), uu = TakeUserVUp();
                double quick = -1, slow = -1;
                if (ud.Count == 2 && uu.Count == 2) { quick = uu[0] - ud[0]; slow = uu[1] - ud[1]; }
                bool idleOk = idle && quick >= H - 0.5 && quick <= H + 2.0 && slow >= H - 0.5 && slow <= H + 2.0;

                // hai click nhanh cach nhau v_button_ms + 20 ms -> HAI lan V rieng (V truoc da nha
                // truoc khi V sau xuong), khong gop.
                ClearUserV();
                long tc1 = Stopwatch.GetTimestamp();
                OnInput(vb, true, tc1, false);
                Thread.Sleep(5);
                OnInput(vb, false, Stopwatch.GetTimestamp(), false);
                SleepUntil(Ms(tc1) + H + 20);
                OnInput(vb, true, Stopwatch.GetTimestamp(), false);
                Thread.Sleep(5);
                OnInput(vb, false, Stopwatch.GetTimestamp(), false);
                Thread.Sleep((int)H + 30);
                List<double> dd = TakeUserVDown(), du = TakeUserVUp();
                bool twoOk = dd.Count == 2 && du.Count == 2 && du[0] < dd[1];
                double twoGap = twoOk ? dd[1] - du[0] : -1;
                idleOk = idleOk && twoOk;

                // a) click, click nho, bam v_button GIUA nhat chem -> V ra NGAY (nhu go phim V),
                //    V tu dong cua tool van dung luc, chem tiep van xay ra: tach biet hoan toan.
                ClearFires(); ClearChains(); ClearUserV();
                long t0 = Stopwatch.GetTimestamp();
                OnTrigger(true, t0);
                OnTrigger(false, t0);
                Thread.Sleep(D / 3);
                OnTrigger(true, Stopwatch.GetTimestamp());
                OnTrigger(false, Stopwatch.GetTimestamp());
                Thread.Sleep(D / 3);
                bool eatA = OnInput(vb, true, Stopwatch.GetTimestamp(), false);
                OnInput(vb, false, Stopwatch.GetTimestamp(), false);
                Thread.Sleep(2 * cyc + tail);
                List<FireRec> fa = TakeFires();
                List<double> ca = TakeChains();
                int userA = TakeUserVDown().Count;
                double atA = fa.Count >= 1 ? fa[0].DownMs - Ms(t0) : -1;
                double nxA = fa.Count >= 1 && ca.Count == 1 ? ca[0] - fa[0].DownMs : -1;
                bool aOk = eatA && userA == 1 && fa.Count == 2 && ca.Count == 1 && Near(atA, D) && Near(nxA, gap);

                // b) nhu a) nhung bam SAU V cua tool, truoc moc chem tiep -> van chem tiep
                bool bOk = true;
                int fbN = -1, cbN = -1, userB = -1;
                if (gap - _cfg.BurstMs >= 20)
                {
                    ClearFires(); ClearChains(); ClearUserV();
                    t0 = Stopwatch.GetTimestamp();
                    OnTrigger(true, t0);
                    OnTrigger(false, t0);
                    Thread.Sleep(D / 3);
                    OnTrigger(true, Stopwatch.GetTimestamp());
                    OnTrigger(false, Stopwatch.GetTimestamp());
                    SleepUntil(Ms(t0) + D + (_cfg.BurstMs + gap) / 2);
                    OnInput(vb, true, Stopwatch.GetTimestamp(), false);
                    OnInput(vb, false, Stopwatch.GetTimestamp(), false);
                    Thread.Sleep(2 * cyc + tail);
                    fbN = TakeFires().Count;
                    cbN = TakeChains().Count;
                    userB = TakeUserVDown().Count;
                    bOk = fbN == 2 && cbN == 1 && userB == 1;
                }

                bool good = offOk && idleOk && aOk && bOk;
                if (!good) ok = false;
                Console.WriteLine(F(" [8] v_button = {0} -> {1}, chain = buffer", _cfg.VButton, _cfg.EmitKey));
                if (good)
                {
                    Console.WriteLine(F("     tool TAT: {0} de qua | tool BAT: {0} bi nuot, game nhan {1}", _cfg.VButton, _cfg.EmitKey));
                    Console.WriteLine(F("     click 5 ms -> {0} cham {1:0.0} ms | giu nut 120 ms -> van mot {0} cham {2:0.0} ms" +
                                        " (v_button_ms {3:0})", _cfg.EmitKey, quick, slow, H));
                    Console.WriteLine(F("     2 click cach {0:0} ms -> 2 lan {1} rieng, nha {2:0.0} ms roi moi xuong lai",
                                        H + 20, _cfg.EmitKey, twoGap));
                    Console.WriteLine(F("     bam giua nhat chem / sau {0} cua tool: {0} ra ngay; {0} tu dong van +{1:0.00}," +
                                        " van chem tiep +{2:0.00} sau {0} (tach biet)  -> DUNG", _cfg.EmitKey, atA, nxA));
                }
                else
                    Console.WriteLine(F("     tool TAT de qua: {0}   {1} cham: click nhanh {2:0.0} / giu nut {3:0.0} ms (phai ~{4:0} / ~{4:0})" +
                                        "   2 click nhanh: {16} lan xuong / {17} lan nha (phai 2/2, nha truoc khi xuong lai)" +
                                        "   a) nuot {5}, {1} tay {6} (phai 1), {1} tool {7} o +{8:0.0} (phai 2 o +{9}), click {10}" +
                                        " o +{11:0.0} (phai 1 o +{12:0})   b) {1} tool {13} / click {14} / {1} tay {15}" +
                                        " (phai 2/1/1)  -> SAI",
                        offOk ? "co" : "KHONG", _cfg.EmitKey, quick, slow, H,
                        eatA ? "co" : "KHONG", userA, fa.Count, atA, D, ca.Count, nxA, gap, fbN, cbN, userB,
                        dd.Count, du.Count));
            }

            // [9] hold: dang giu chuot phai, bam v_button giua vong 2 -> chuoi van chay nhu
            //     khong co gi: 2.5 vong -> 3 vong, 3 V tu dong.
            {
                _cfg.Chain = ChainMode.Hold;
                ClearFires(); ClearChains(); ClearUserV();
                long t0 = Stopwatch.GetTimestamp();
                OnTrigger(true, t0);
                Thread.Sleep(cyc * 3 / 2);                                     // giua vong 2
                OnInput(vb, true, Stopwatch.GetTimestamp(), false);
                OnInput(vb, false, Stopwatch.GetTimestamp(), false);
                Thread.Sleep(cyc);                                             // van giu chuot: tong 2.5 vong
                bool rel = OnTrigger(false, Stopwatch.GetTimestamp());
                Thread.Sleep(cyc + tail);
                List<FireRec> f = TakeFires();
                List<double> c = TakeChains();
                int userV = TakeUserVDown().Count;
                bool good = rel && f.Count == 3 && c.Count == 3 && userV == 1;
                if (!good) ok = false;
                Console.WriteLine(F(" [9] chain = hold: dang giu {0} thi bam {1}", _cfg.TriggerKey, _cfg.VButton));
                Console.WriteLine(good
                    ? F("     {0} tay ra ngay, chuoi van 3 vong / 3 {0} tu dong nhu khong co gi (tach biet)  -> DUNG",
                        _cfg.EmitKey)
                    : F("     {0} tu dong {1} lan, tool click {2} lan (phai 3/3), {0} tay {3} (phai 1)," +
                        " nuot lan nha chuot: {4}  -> SAI", _cfg.EmitKey, f.Count, c.Count, userV, rel ? "co" : "KHONG"));
            }

            return ok;
        }

        // [10] buffer: hai click sat nhau -> click thu hai bi nuot (game khong thay, khong
        //      cat nhat dau). Nhan trong luc vong chay ma VAN GIU qua moc chem tiep -> tool
        //      nhan va giu theo, nha cung luc ban nha (toi thieu hold_ms). Chi click ->
        //      tool click dung moc, dai hold_ms nhu cu.
        private static bool MirrorTests(int D, int tail)
        {
            int N = Thread.VolatileRead(ref _nextMs);
            double gap = Math.Max(N, _cfg.BurstMs);
            int cyc = (int)Math.Ceiling(D + gap);
            double H = _cfg.HoldMs;
            _cfg.Chain = ChainMode.Buffer;
            _cfg.From = StartFrom.Down;

            // a) click, 80 ms sau nhan lai va GIU toi 150 ms sau moc roi nha
            ClearFires(); ClearChains(); ClearTrigUps();
            long t0 = Stopwatch.GetTimestamp();
            OnTrigger(true, t0);
            Thread.Sleep(30);
            OnTrigger(false, Stopwatch.GetTimestamp());
            Thread.Sleep(50);
            bool eat2 = OnTrigger(true, Stopwatch.GetTimestamp());          // cu thu hai sat nut: phai nuot
            SleepUntil(Ms(t0) + D + gap + 150);
            bool heldA = Thread.VolatileRead(ref _trigHeld) == 1;
            long relA = Stopwatch.GetTimestamp();
            bool eatUp = OnTrigger(false, relA);
            Thread.Sleep(20);
            List<double> ca = TakeChains(), ua = TakeTrigUps();
            double holdA = ca.Count == 1 && ua.Count == 1 ? ua[0] - ca[0] : -1;
            double lagA = ua.Count == 1 ? ua[0] - Ms(relA) : -1;
            bool aOk = eat2 && heldA && eatUp && holdA >= 140 && lagA >= 0 && lagA <= 2.0;
            Thread.Sleep(cyc + tail);
            ClearFires(); ClearChains(); ClearTrigUps();

            // b) giu qua moc roi nha ngay 10 ms sau -> tool van giu du hold_ms
            t0 = Stopwatch.GetTimestamp();
            OnTrigger(true, t0);
            OnTrigger(false, t0);
            Thread.Sleep(D / 2);
            OnTrigger(true, Stopwatch.GetTimestamp());
            SleepUntil(Ms(t0) + D + gap + 10);
            OnTrigger(false, Stopwatch.GetTimestamp());
            Thread.Sleep((int)H + 40);
            List<double> cb = TakeChains(), ub = TakeTrigUps();
            double holdB = cb.Count == 1 && ub.Count == 1 ? ub[0] - cb[0] : -1;
            bool bOk = holdB >= H - 0.5 && holdB <= H + 25;
            Thread.Sleep(cyc + tail);
            ClearFires(); ClearChains(); ClearTrigUps();

            // c) chi click (nha truoc moc) -> tool click dung hold_ms nhu cu
            t0 = Stopwatch.GetTimestamp();
            OnTrigger(true, t0);
            OnTrigger(false, t0);
            Thread.Sleep(D / 2);
            OnTrigger(true, Stopwatch.GetTimestamp());
            OnTrigger(false, Stopwatch.GetTimestamp());
            SleepUntil(Ms(t0) + D + gap + H + 30);
            List<double> cc = TakeChains(), uc = TakeTrigUps();
            double holdC = cc.Count == 1 && uc.Count == 1 ? uc[0] - cc[0] : -1;
            bool cOk = holdC >= H - 0.5 && holdC <= H + 2.0;
            Thread.Sleep(cyc + tail);
            ClearFires(); ClearChains(); ClearTrigUps();

            bool good = aOk && bOk && cOk;
            Console.WriteLine(F(" [10] chain = buffer: hai click {0} sat nhau, roi giu qua moc chem tiep", _cfg.TriggerKey));
            Console.WriteLine(good
                ? F("     click thu hai bi nuot (nhat dau khong bi cat) | giu -> tool nhan va giu {0:0} ms, nha cung luc" +
                    " ban (+{1:0.00} ms) | nha ngay sau moc -> tool van giu {2:0.0} ms | chi click -> click {3:0.0} ms" +
                    "  -> DUNG", holdA, lagA, holdB, holdC)
                : F("     nuot click thu hai: {0}   giu qua moc: tool dang giu {1}, nuot lan nha {2}, giu {3:0.0} ms," +
                    " nha tre {4:0.00} ms (phai co/co/co/>=140/<=2)   nha ngay: giu {5:0.0} (phai ~{6:0})" +
                    "   click: {7:0.0} (phai {6:0})  -> SAI",
                    eat2 ? "co" : "KHONG", heldA ? "co" : "KHONG", eatUp ? "co" : "KHONG", holdA, lagA, holdB, H, holdC));
            return good;
        }

        // [11] delay_first_ms: nhat do BAN click cho delay_first_ms, nhat do TOOL click chem
        //      tiep cho delay_ms -> nhat mo dau chac an dame, nhat noi van nhanh.
        private static bool FirstTests(int D, int tail)
        {
            int keep = Thread.VolatileRead(ref _delayFirstMs);
            int DF = keep > 0 ? keep : D + 40;              // config chua dat thi thu voi D + 40
            Interlocked.Exchange(ref _delayFirstMs, DF);
            int N = Thread.VolatileRead(ref _nextMs);
            double gap = Math.Max(N, _cfg.BurstMs);
            _cfg.Chain = ChainMode.Buffer;
            _cfg.From = StartFrom.Down;

            ClearFires(); ClearChains();
            long t0 = Stopwatch.GetTimestamp();
            OnTrigger(true, t0);
            OnTrigger(false, t0);
            Thread.Sleep(D / 2);
            OnTrigger(true, Stopwatch.GetTimestamp());                     // nho chem tiep
            OnTrigger(false, Stopwatch.GetTimestamp());
            Thread.Sleep((int)(DF + D + 2 * gap) + tail);
            List<FireRec> f = TakeFires();
            List<double> c = TakeChains();
            double v1 = f.Count >= 1 ? f[0].DownMs - Ms(t0) : -1;
            double v2 = f.Count == 2 && c.Count == 1 ? f[1].DownMs - c[0] : -1;
            bool good = f.Count == 2 && c.Count == 1 && Near(v1, DF) && Near(v2, D);
            Interlocked.Exchange(ref _delayFirstMs, keep);

            Console.WriteLine(F(" [11] delay_first_ms = {0}, delay_ms = {1}: click roi click them 1 lan", DF, D));
            Console.WriteLine(good
                ? F("     nhat ban click: {0} +{1:0.00} | nhat tool click: {0} +{2:0.00}  -> DUNG", _cfg.EmitKey, v1, v2)
                : F("     {0} {1} lan, tool click {2} lan (phai 2/1)   nhat dau +{3:0.00} (phai {4})   nhat noi +{5:0.00}" +
                    " (phai {6})  -> SAI", _cfg.EmitKey, f.Count, c.Count, v1, DF, v2, D));
            return good;
        }

        // [12] click_through = true: chuot phai trong luc vong chay vao game NGAY (khong nuot).
        //      Click roi nhan GIU ngay -> game thay giu ngay, tool khong chen click nao.
        //      Chi click -> tool click lai dung moc chem tiep, dai hold_ms.
        private static bool ThroughTests(int D, int tail)
        {
            int N = Thread.VolatileRead(ref _nextMs);
            double gap = Math.Max(N, _cfg.BurstMs);
            int cyc = (int)Math.Ceiling(D + gap);
            double H = _cfg.HoldMs;
            _cfg.Chain = ChainMode.Buffer;
            _cfg.From = StartFrom.Down;
            _cfg.ClickThrough = true;

            // a) click, 80 ms sau nhan lai va GIU qua moc chem tiep roi nha
            ClearFires(); ClearChains(); ClearTrigUps();
            long t0 = Stopwatch.GetTimestamp();
            OnTrigger(true, t0);
            Thread.Sleep(30);
            OnTrigger(false, Stopwatch.GetTimestamp());
            Thread.Sleep(50);
            bool eatDown = OnTrigger(true, Stopwatch.GetTimestamp());       // giu ngay: phai vao game
            SleepUntil(Ms(t0) + D + gap + 150);
            bool eatUp = OnTrigger(false, Stopwatch.GetTimestamp());
            Thread.Sleep(20);
            int fa = TakeFires().Count, ca = TakeChains().Count;
            bool aOk = !eatDown && !eatUp && fa == 1 && ca == 0;
            Thread.Sleep(tail);
            ClearFires(); ClearChains(); ClearTrigUps();

            // b) chi click trong luc chem (vao game ngay) -> tool click lai dung moc, dai hold_ms
            t0 = Stopwatch.GetTimestamp();
            OnTrigger(true, t0);
            OnTrigger(false, t0);
            Thread.Sleep(D / 2);
            bool eatClick = OnTrigger(true, Stopwatch.GetTimestamp());
            eatClick |= OnTrigger(false, Stopwatch.GetTimestamp());
            SleepUntil(Ms(t0) + D + gap + H + 30);
            List<double> cb = TakeChains(), ub = TakeTrigUps();
            double holdB = cb.Count == 1 && ub.Count == 1 ? ub[0] - cb[0] : -1;
            bool bOk = !eatClick && holdB >= H - 0.5 && holdB <= H + 2.0;
            Thread.Sleep(cyc + tail);
            ClearFires(); ClearChains(); ClearTrigUps();

            bool good = aOk && bOk;
            Console.WriteLine(F(" [12] chain = buffer, click_through = true: click roi GIU {0} ngay", _cfg.TriggerKey));
            Console.WriteLine(good
                ? F("     giu -> vao game ngay (khong nuot), tool khong chen click | chi click -> vao game ngay," +
                    " tool click lai dung moc, {0:0.0} ms  -> DUNG", holdB)
                : F("     giu: nuot nhan/nha {0}/{1} (phai khong/khong), {2} {3} lan, tool click {4} lan (phai 1/0)" +
                    "   click: nuot {5} (phai khong), tool click {6:0.0} ms (phai {7:0})  -> SAI",
                    eatDown ? "CO" : "khong", eatUp ? "CO" : "khong", _cfg.EmitKey, fa, ca,
                    eatClick ? "CO" : "khong", holdB, H));
            return good;
        }

        // [13] trigger_button (vd F) = chuot phai: tool TAT -> F de qua. Tool BAT: F bi nuot,
        //      tool bam chuot phai thay (o day F23); F luc ranh = chem, F them luc dang chem
        //      = nho chem tiep -> V, tool click chem tiep, V - y het chuot phai that.
        private static bool TriggerButtonTests(int D, int tail)
        {
            Bind keep = _cfg.TriggerButton;
            if (_cfg.TriggerButton.IsNone) _cfg.TriggerButton = Keys.Parse("F");
            int tb = _cfg.TriggerButton.Vk;
            int N = Thread.VolatileRead(ref _nextMs);
            double gap = Math.Max(N, _cfg.BurstMs);
            _cfg.Chain = ChainMode.Buffer;
            _cfg.From = StartFrom.Down;
            _cfg.ClickThrough = true;

            _armed = false;
            bool off = OnInput(tb, true, Stopwatch.GetTimestamp(), false);
            off |= OnInput(tb, false, Stopwatch.GetTimestamp(), false);
            _armed = true;

            ClearFires(); ClearChains();
            int d0 = _tbDowns, u0 = _tbUps;
            long t0 = Stopwatch.GetTimestamp();
            bool e1 = OnInput(tb, true, t0, false);                        // F luc ranh = click phai
            Thread.Sleep(30);
            e1 &= OnInput(tb, false, Stopwatch.GetTimestamp(), false);
            Thread.Sleep(D / 2);
            bool e2 = OnInput(tb, true, Stopwatch.GetTimestamp(), false);  // F luc dang chem = nho
            Thread.Sleep(30);
            e2 &= OnInput(tb, false, Stopwatch.GetTimestamp(), false);
            Thread.Sleep((int)(2 * (D + gap)) + tail);
            List<FireRec> f = TakeFires();
            List<double> c = TakeChains();
            int downs = _tbDowns - d0, ups = _tbUps - u0;
            double v1 = f.Count >= 1 ? f[0].DownMs - Ms(t0) : -1;
            bool good = !off && e1 && e2 && downs == 2 && ups == 2 && f.Count == 2 && c.Count == 1 && Near(v1, D);
            _cfg.TriggerButton = keep;

            Console.WriteLine(F(" [13] trigger_button = {0} -> {1}", keep.IsNone ? "F (thu)" : keep.Name, _cfg.TriggerKey));
            Console.WriteLine(good
                ? F("     tool TAT: F de qua | tool BAT: F bi nuot, tool bam {0} thay ({1} lan xuong/nha) | {2} +{3:0.00}," +
                    " F them luc chem -> van chem tiep  -> DUNG", _cfg.TriggerKey, downs, _cfg.EmitKey, v1)
                : F("     tool TAT de qua: {0}   nuot F: {1}/{2}   tool bam {3} {4} xuong / {5} nha (phai 2/2)   {6} {7} lan" +
                    " o +{8:0.0} (phai 2 o +{9})   tool click chem tiep {10} (phai 1)  -> SAI",
                    off ? "KHONG" : "co", e1 ? "co" : "KHONG", e2 ? "co" : "KHONG", _cfg.TriggerKey, downs, ups,
                    _cfg.EmitKey, f.Count, v1, D, c.Count));
            return good;
        }

        // [14] auto_key: toggle - an phim, tool tu click ngay roi chem -> V -> chem... ; 2.5 vong
        //      sau an lai -> xong vong dang chay thi dung (3 vong). hold - giu 2.5 vong roi buong.
        private static bool AutoTests(int D, int tail)
        {
            Bind keepKey = _cfg.AutoKey, keepTb = _cfg.TriggerButton;
            AutoMode keepMode = _cfg.Auto;
            if (_cfg.AutoKey.IsNone) _cfg.AutoKey = Keys.Parse("F");
            _cfg.TriggerButton = new Bind();                 // khong de F vua la auto vua la chuot phai
            int ak = _cfg.AutoKey.Vk;
            int N = Thread.VolatileRead(ref _nextMs);
            double gap = Math.Max(N, _cfg.BurstMs);
            int cyc = (int)Math.Ceiling(D + gap);
            _cfg.Chain = ChainMode.Buffer;
            _cfg.From = StartFrom.Down;

            // toggle
            _cfg.Auto = AutoMode.Toggle;
            ClearFires(); ClearChains();
            long t0 = Stopwatch.GetTimestamp();
            bool e1 = OnInput(ak, true, t0, false);
            e1 &= OnInput(ak, false, Stopwatch.GetTimestamp(), false);
            SleepUntil(Ms(t0) + cyc * 2.5);
            bool e2 = OnInput(ak, true, Stopwatch.GetTimestamp(), false);
            e2 &= OnInput(ak, false, Stopwatch.GetTimestamp(), false);
            Thread.Sleep(cyc + tail);
            List<FireRec> f = TakeFires();
            List<double> c = TakeChains();
            double first = c.Count >= 1 ? c[0] - Ms(t0) : -1;
            bool tOk = e1 && e2 && c.Count == 3 && f.Count == 3 && first >= 0 && first <= 2.0;
            int tc = c.Count, tf = f.Count;

            // hold
            _cfg.Auto = AutoMode.Hold;
            ClearFires(); ClearChains();
            t0 = Stopwatch.GetTimestamp();
            bool h1 = OnInput(ak, true, t0, false);
            SleepUntil(Ms(t0) + cyc * 2.5);
            bool h2 = OnInput(ak, false, Stopwatch.GetTimestamp(), false);
            Thread.Sleep(cyc + tail);
            f = TakeFires();
            c = TakeChains();
            bool hOk = h1 && h2 && c.Count == 3 && f.Count == 3;
            int hc = c.Count, hf = f.Count;

            _cfg.AutoKey = keepKey;
            _cfg.TriggerButton = keepTb;
            _cfg.Auto = keepMode;
            bool good = tOk && hOk;
            Console.WriteLine(F(" [14] auto_key = {0}: tu {1} -> {2} -> {1}...", keepKey.IsNone ? "F (thu)" : keepKey.Name,
                _cfg.TriggerKey, _cfg.EmitKey));
            Console.WriteLine(good
                ? F("     toggle: an -> tool click ngay (+{0:0.00} ms), 2.5 vong sau an lai -> xong vong do dung (3 vong) |" +
                    " hold: giu 2.5 vong -> 3 vong  -> DUNG", first)
                : F("     toggle: nuot {0}/{1}, tool click {2} lan, {3} {4} lan (phai 3/3), click dau +{5:0.00}" +
                    "   hold: nuot {6}/{7}, tool click {8}, {3} {9} (phai 3/3)  -> SAI",
                    e1 ? "co" : "KHONG", e2 ? "co" : "KHONG", tc, _cfg.EmitKey, tf, first,
                    h1 ? "co" : "KHONG", h2 ? "co" : "KHONG", hc, hf));
            return good;
        }

        // [15] AUTO dang chay + chuot phai that = nhu khong co tool. Click nhanh: AUTO chay tiep
        //      nhu khong co gi. GIU tu truoc luc V: bo V nhat do, khong click toi khi buong. GIU
        //      tu trong khe next_ms: khong click. Nhan DUNG luc tool dang giu chuot phai cua cu
        //      click: tool khong nha (cu giu la cua ban). Buong: tool click lai sau resume_ms
        //      (0 = ngay), nhat do la nhat mo dau (delay_first_ms). Moi cu nhan /
        //      nha deu vao game (khong nuot).
        private static bool AutoHoldTests(int D, int tail)
        {
            Bind keepKey = _cfg.AutoKey, keepTb = _cfg.TriggerButton;
            AutoMode keepMode = _cfg.Auto;
            int keepFirst = Thread.VolatileRead(ref _delayFirstMs);
            int keepNext = Thread.VolatileRead(ref _nextMs);
            if (_cfg.AutoKey.IsNone) _cfg.AutoKey = Keys.Parse("F");
            _cfg.TriggerButton = new Bind();
            _cfg.Auto = AutoMode.Toggle;
            _cfg.Chain = ChainMode.Buffer;
            _cfg.From = StartFrom.Down;
            _cfg.ClickThrough = true;
            int ak = _cfg.AutoKey.Vk;
            int N = Math.Max(keepNext, 40);          // khe next_ms du rong de nhan vao giua
            int D1 = D + 40;                         // nhat mo dau khac nhat noi -> thay ro chay tiep dung delay_first_ms
            Interlocked.Exchange(ref _nextMs, N);
            Interlocked.Exchange(ref _delayFirstMs, D1);
            double H = _cfg.HoldMs;           // do dai cu click cua tool
            double R = _cfg.ResumeMs;         // buong chuot phai -> tool click lai sau chung nay
            double gap = Math.Max(N, _cfg.BurstMs);

            ClearFires(); ClearChains(); ClearTrigUps();
            long t0 = Stopwatch.GetTimestamp();
            double T0 = Ms(t0);
            bool eF1 = OnInput(ak, true, t0, false);                 // AUTO bat -> c1 ngay
            eF1 &= OnInput(ak, false, Stopwatch.GetTimestamp(), false);

            // A) click nhanh 30 ms luc dang chem
            SleepUntil(T0 + 100);
            bool eat = OnTrigger(true, Stopwatch.GetTimestamp());
            SleepUntil(T0 + 130);
            eat |= OnTrigger(false, Stopwatch.GetTimestamp());

            // B) GIU tu giua nhat thu hai (truoc V) qua ca moc V lan moc click
            double c2 = T0 + D1 + gap;
            SleepUntil(c2 + D / 2.0);
            eat |= OnTrigger(true, Stopwatch.GetTimestamp());
            SleepUntil(c2 + D + gap + 100);
            long ts = Stopwatch.GetTimestamp();
            eat |= OnTrigger(false, ts);
            double r1 = Ms(ts);

            // C) GIU tu trong khe next_ms (V da bam, tool chua click)
            double v3 = r1 + R + D1;
            SleepUntil(v3 + N / 2.0);
            double pC = NowMs();
            eat |= OnTrigger(true, Stopwatch.GetTimestamp());
            SleepUntil(v3 + gap + 150);
            ts = Stopwatch.GetTimestamp();
            eat |= OnTrigger(false, ts);
            double r2 = Ms(ts);

            // D) nhan DUNG luc tool dang giu chuot phai cua cu click chem tiep
            double c5 = r2 + R + D1 + gap;
            SleepUntil(c5 - 15);
            while (Thread.VolatileRead(ref _trigHeld) == 0 && NowMs() < c5 + 60) Thread.SpinWait(20);
            double pD = NowMs();
            eat |= OnTrigger(true, Stopwatch.GetTimestamp());
            SleepUntil(pD + D + 100);                                // qua moc V cua nhat do
            ts = Stopwatch.GetTimestamp();
            eat |= OnTrigger(false, ts);
            double r3 = Ms(ts);

            // E) tat AUTO giua nhat chay tiep -> xong nhat do la dung
            double c6 = r3 + R;
            SleepUntil(c6 + D / 2.0);
            bool eF2 = OnInput(ak, true, Stopwatch.GetTimestamp(), false);
            eF2 &= OnInput(ak, false, Stopwatch.GetTimestamp(), false);
            SleepUntil(c6 + D1 + gap + tail);

            List<FireRec> f = TakeFires();
            List<double> c = TakeChains(), u = TakeTrigUps();
            bool autoOff;
            lock (_gate) autoOff = !_autoOn;
            int stuck = Thread.VolatileRead(ref _trigHeld);
            CancelPending(null);                                     // thu hong giua chung: khong de AUTO chay tiep

            bool counts = c.Count == 6 && f.Count == 4 && u.Count == 5;
            bool okA = false, okB = false, okC = false, okD = false;
            if (counts)
            {
                okA = Near(f[0].DownMs - c[0], D1) && Near(c[1] - f[0].DownMs, gap);
                okB = c[2] >= r1 && f[1].DownMs > r1 && Near(c[2] - r1, R) && Near(f[1].DownMs - c[2], D1);
                okC = pC > f[1].DownMs && Near(c[3] - r2, R) && Near(f[2].DownMs - c[3], D1);
                bool noUp = true;
                foreach (double x in u) if (x > c[4] && x < r3) noUp = false;
                okD = pD >= c[4] && pD <= c[4] + H && noUp && Near(c[5] - r3, R) && Near(f[3].DownMs - c[5], D1);
            }
            bool good = counts && !eat && eF1 && eF2 && autoOff && stuck == 0 && okA && okB && okC && okD;

            _cfg.AutoKey = keepKey;
            _cfg.TriggerButton = keepTb;
            _cfg.Auto = keepMode;
            Interlocked.Exchange(ref _nextMs, keepNext);
            Interlocked.Exchange(ref _delayFirstMs, keepFirst);

            Console.WriteLine(F(" [15] AUTO dang chay + {0} that: nhu khong co tool", _cfg.TriggerKey));
            Console.WriteLine(good
                ? F("     click nhanh -> AUTO van {0} +{1:0.00} | giu truoc {0}: bo {0}, khong click | giu sau {0}: khong click |" +
                    " nhan luc tool dang click: tool khong nha | buong -> tool click +{2:0.00} (resume_ms), {0} +{3:0.00} (nhat dau) | khong nuot  -> DUNG",
                    _cfg.EmitKey, f[0].DownMs - c[0], c[2] - r1, f[1].DownMs - c[2])
                : F("     tool click {0} (phai 6), {1} {2} (phai 4), tool nha {3} (phai 5), nuot {4}, AUTO tat {5}, ket {6}{7}  -> SAI",
                    c.Count, _cfg.EmitKey, f.Count, u.Count, eat ? "CO" : "khong", autoOff ? "co" : "KHONG", stuck,
                    counts ? F(", click nhanh/giu truoc/giu sau/nhan luc click: {0}/{1}/{2}/{3}", okA ? "dung" : "SAI",
                        okB ? "dung" : "SAI", okC ? "dung" : "SAI", okD ? "dung" : "SAI") : ""));
            return good;
        }

        private static bool Near(double at, double want) { return at >= want - 0.01 && at <= want + 2.0; }

        private static void ClearTrigUps() { lock (_trigUps) _trigUps.Clear(); }

        private static List<double> TakeTrigUps()
        {
            lock (_trigUps) { var l = new List<double>(_trigUps); _trigUps.Clear(); return l; }
        }

        private static void ClearUserV()
        {
            lock (_userVDown) _userVDown.Clear();
            lock (_userVUp) _userVUp.Clear();
        }

        private static List<double> TakeUserVDown()
        {
            lock (_userVDown) { var l = new List<double>(_userVDown); _userVDown.Clear(); return l; }
        }

        private static List<double> TakeUserVUp()
        {
            lock (_userVUp) { var l = new List<double>(_userVUp); _userVUp.Clear(); return l; }
        }

        private static void ClearChains() { lock (_chains) _chains.Clear(); }

        private static List<double> TakeChains()
        {
            lock (_chains)
            {
                var l = new List<double>(_chains);
                _chains.Clear();
                return l;
            }
        }

        private static void ClearFires() { lock (_fires) _fires.Clear(); }

        private static List<FireRec> TakeFires()
        {
            lock (_fires)
            {
                var l = new List<FireRec>(_fires);
                _fires.Clear();
                return l;
            }
        }

        private static void Stats(List<double> v, out double mean, out double sd, out double min, out double max)
        {
            double s = 0;
            min = double.MaxValue; max = double.MinValue;
            foreach (double x in v) { s += x; if (x < min) min = x; if (x > max) max = x; }
            mean = s / v.Count;
            double q = 0;
            foreach (double x in v) q += (x - mean) * (x - mean);
            sd = Math.Sqrt(q / v.Count);
        }

        // =====================================================================
        //  Quyen han
        // =====================================================================
        private static bool IsElevated()
        {
            try
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                    return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        private static int Relaunch(string[] args)
        {
            // Process chay bang runas co the bat dau o System32 -> doi moi duong
            // dan file sang tuyet doi truoc khi truyen qua.
            var keep = new List<string>();
            foreach (string a in args)
            {
                if (a.Equals("--admin", StringComparison.OrdinalIgnoreCase)) continue;
                string v = File.Exists(a) ? Path.GetFullPath(a) : a;
                keep.Add("\"" + v + "\"");
            }
            try
            {
                var psi = new ProcessStartInfo();
                psi.FileName = Process.GetCurrentProcess().MainModule.FileName;
                psi.Arguments = string.Join(" ", keep.ToArray());
                psi.WorkingDirectory = Environment.CurrentDirectory;
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                Process.Start(psi);
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Khong chay lai bang quyen admin duoc: " + ex.Message);
                return 4;
            }
        }

        private static string F(string fmt, params object[] args)
        {
            return string.Format(CultureInfo.InvariantCulture, fmt, args);
        }

        private static void Warn(string s) { Log.Warn(s); }
    }
}
