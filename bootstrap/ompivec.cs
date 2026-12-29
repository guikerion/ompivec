using System;
using System.IO;
using System.Text;
using System.Collections.Generic;
using System.Globalization;
using System.Diagnostics;

class VarInfo {
    public string Name, BaseType; public bool IsUnit; public int Rva;
    public VarInfo(string n, string t, bool u, int r) { Name = n; BaseType = t; IsUnit = u; Rva = r; }
}
class BlockInfo {
    public string Kind; public int StartOrPatch, ExitPatch; public long Limit;
    public List<int> BreakPatches = new List<int>(), ContinuePatches = new List<int>();
    public BlockInfo(string k, int s, int e, long l) { Kind = k; StartOrPatch = s; ExitPatch = e; Limit = l; }
}
class WorkerSpec {
    public List<int> LeaPatches = new List<int>();
    public VarInfo Va, Vb, Vn; public int LineNum;
    public WorkerSpec(VarInfo a, VarInfo b, VarInfo n, int ln) { Va = a; Vb = b; Vn = n; LineNum = ln; }
}
class DllImportSpec {
    public string DllName; public List<string> Funcs = new List<string>();
    public int IltOff, IatOff, NameOff;
    public DllImportSpec(string name, params string[] fs) { DllName = name; Funcs.AddRange(fs); }
}
class ModelLayer {
    public string Kind, Arg1, Arg2;
    public ModelLayer(string k, string a1, string a2) { Kind = k; Arg1 = a1; Arg2 = a2; }
}
class ModelDef {
    public string Name;
    public Dictionary<string, long> Props = new Dictionary<string, long>();
    public List<ModelLayer> Layers = new List<ModelLayer>();
    public long TotalParams;
}

class NativeConfig {
    public string Subsystem = "auto", Vsync = "off", Autoreload = "on", IatTrim = "on", CompactPe = "on";
    public int HudBg = 0x0A0E14, FpsIntervalMs = 250, FrameBudgetMs = 0, DefaultThreads = 4;
    public float RtScale = 1.0f;

    public static Dictionary<string, string> Defaults() {
        Dictionary<string, string> d = new Dictionary<string, string>();
        d["subsystem"] = "auto";
        d["vsync"] = "off";
        d["accent"] = "0x58A6FF";
        d["font"] = Path.Combine("assets", "fonts", "round.omf");
        d["hud_bg"] = "0x0A0E14";
        d["fps_interval_ms"] = "250";
        d["autoreload"] = "on";
        d["frame_budget_ms"] = "0";
        d["rt_scale"] = "1.0";
        d["iat_trim"] = "on";
        d["compact_pe"] = "on";
        d["default_threads"] = "4";
        return d;
    }
    public static string CfgPath() {
        return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "modules", "session_natives.cfg");
    }
    public static Dictionary<string, string> LoadDict() {
        Dictionary<string, string> d = Defaults();
        string p = CfgPath();
        if (File.Exists(p)) {
            string[] ls = File.ReadAllLines(p);
            for (int i = 0; i < ls.Length; i++) {
                string l = ls[i].Trim();
                if (l.Length == 0 || l.StartsWith("#")) continue;
                int eq = l.IndexOf('=');
                if (eq > 0) {
                    string k = l.Substring(0, eq).Trim().ToLowerInvariant(), v = l.Substring(eq + 1).Trim();
                    if (d.ContainsKey(k)) d[k] = v;
                }
            }
        }
        return d;
    }
    public static void SaveDict(Dictionary<string, string> d) {
        string dir = Path.GetDirectoryName(CfgPath());
        if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
        List<string> lines = new List<string>();
        lines.Add("# ompivec 1.9 session natives (editable & restorable)");
        foreach (KeyValuePair<string, string> kv in d) lines.Add(kv.Key + "=" + kv.Value);
        File.WriteAllLines(CfgPath(), lines.ToArray(), new UTF8Encoding(false));
    }
    public static NativeConfig FromDict(Dictionary<string, string> d) {
        NativeConfig c = new NativeConfig();
        c.Subsystem = d["subsystem"].ToLowerInvariant();
        c.Vsync = d["vsync"].ToLowerInvariant();
        string hb = d["hud_bg"].Trim();
        c.HudBg = (hb.StartsWith("0x") || hb.StartsWith("0X")) ? Convert.ToInt32(hb.Substring(2), 16) : int.Parse(hb);
        c.FpsIntervalMs = int.Parse(d["fps_interval_ms"]);
        c.Autoreload = d["autoreload"].ToLowerInvariant();
        c.FrameBudgetMs = int.Parse(d["frame_budget_ms"]);
        c.RtScale = float.Parse(d["rt_scale"], CultureInfo.InvariantCulture);
        c.IatTrim = d["iat_trim"].ToLowerInvariant();
        c.CompactPe = d["compact_pe"].ToLowerInvariant();
        int dt = int.Parse(d["default_threads"]); int p2 = 1; while (p2 * 2 <= dt && p2 * 2 <= 16) p2 *= 2; c.DefaultThreads = p2;
        return c;
    }
}

class AddonEngine {
    public static string AddonsDir() { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "addons"); }
    public static string CfgPath() { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "modules", "addons.cfg"); }
    public static HashSet<string> LoadEnabled() {
        HashSet<string> s = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (File.Exists(CfgPath())) foreach (string l in File.ReadAllLines(CfgPath())) { string t = l.Trim(); if (t.Length > 0 && !t.StartsWith("#")) s.Add(t); }
        return s;
    }
    public static void SaveEnabled(HashSet<string> s) {
        string dir = Path.GetDirectoryName(CfgPath()); if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
        List<string> ls = new List<string>(); ls.Add("# enabled ompivec addons (.oma)");
        foreach (string n in s) ls.Add(n);
        File.WriteAllLines(CfgPath(), ls.ToArray(), new UTF8Encoding(false));
    }
    public static string Expand(string source, string baseDir, List<string> notes) {
        source = source.TrimStart('\uFEFF');
        HashSet<string> enabled = LoadEnabled();
        List<string> files = new List<string>();
        foreach (string name in enabled) { string p = Path.Combine(AddonsDir(), name.EndsWith(".oma") ? name : name + ".oma"); if (File.Exists(p)) files.Add(p); }
        List<string> cleaned = new List<string>();
        foreach (string raw in source.Replace("\r\n", "\n").Split('\n')) {
            string t = raw.Trim();
            if (t.StartsWith("use ") && t.Contains("\"")) {
                int q1 = t.IndexOf('"'), q2 = t.LastIndexOf('"');
                if (q2 > q1) {
                    string rel = t.Substring(q1 + 1, q2 - q1 - 1).Replace("\\\\", "\\");
                    string p = Path.IsPathRooted(rel) ? rel : Path.Combine(baseDir, rel);
                    if (!File.Exists(p)) p = Path.Combine(AddonsDir(), Path.GetFileName(rel));
                    if (File.Exists(p) && !files.Contains(p)) files.Add(p);
                    continue;
                }
            }
            cleaned.Add(raw);
        }
        if (files.Count == 0) return string.Join("\n", cleaned.ToArray());
        Dictionary<string, string[]> macros = new Dictionary<string, string[]>();
        List<string[]> rewrites = new List<string[]>();
        List<string> extraCode = new List<string>();
        foreach (string f in files) {
            notes.Add("addon: loaded " + Path.GetFileName(f));
            foreach (string raw in File.ReadAllLines(f)) {
                string t = raw.Trim();
                if (t.Length == 0 || t.StartsWith("#") || t.StartsWith("@addon") || t.StartsWith("@desc")) continue;
                if (t.StartsWith("rewrite ") && t.Contains("=>")) {
                    int ra = t.IndexOf("=>");
                    rewrites.Add(new string[] { t.Substring(8, ra - 8).Trim(), t.Substring(ra + 2).Trim() });
                } else if (t.StartsWith("macro ") && t.Contains("=>")) {
                    int op = t.IndexOf('('), cp = t.IndexOf(')'), ar = t.IndexOf("=>");
                    if (op > 6 && cp > op && ar > cp) {
                        macros[t.Substring(6, op - 6).Trim()] = new string[] {
                            t.Substring(op + 1, cp - op - 1).Trim(),
                            t.Substring(ar + 2).Trim()
                        };
                    }
                } else extraCode.Add(raw);
            }
        }
        for (int i = 0; i < cleaned.Count; i++) {
            string line = cleaned[i];
            if (line.TrimStart().StartsWith("//")) continue;
            foreach (string[] rw in rewrites) {
                if (rw[0].Length > 0) line = ReplaceOutsideStrings(line, rw[0], rw[1]);
            }
            foreach (KeyValuePair<string, string[]> kv in macros) {
                string callPat = kv.Key + "(";
                int searchFrom = 0, mguard = 0;
                while (mguard++ < 64) {
                    int st = FindOutsideStrings(line, callPat, searchFrom);
                    if (st < 0) break;
                    if (st > 0 && (char.IsLetterOrDigit(line[st - 1]) || line[st - 1] == '_')) {
                        searchFrom = st + callPat.Length; continue;
                    }
                    int en = FindMatchingParen(line, st + callPat.Length - 1);
                    if (en < 0) break;
                    string[] pNames = kv.Value[0].Length > 0 ? kv.Value[0].Split(',') : new string[0];
                    string[] pVals = SplitCsvSimple(line.Substring(st + callPat.Length, en - st - callPat.Length));
                    string rep = kv.Value[1];
                    for (int pi = 0; pi < pNames.Length && pi < pVals.Length; pi++)
                        rep = rep.Replace("$" + pNames[pi].Trim(), pVals[pi].Trim());
                    int tail = (en + 1 < line.Length && line[en + 1] == ';') ? en + 2 : en + 1;
                    line = line.Substring(0, st) + rep + line.Substring(tail);
                    searchFrom = st + rep.Length;
                }
            }
            cleaned[i] = line;
        }
        if (extraCode.Count > 0) return string.Join("\n", extraCode.ToArray()) + "\n" + string.Join("\n", cleaned.ToArray());
        return string.Join("\n", cleaned.ToArray());
    }
    static int FindMatchingParen(string s, int openIdx) {
        int depth = 0; bool inQ = false;
        for (int i = openIdx; i < s.Length; i++) {
            char ch = s[i];
            if (ch == '"' && (i == 0 || s[i - 1] != '\\')) inQ = !inQ;
            else if (!inQ) {
                if (ch == '(') depth++;
                else if (ch == ')') { depth--; if (depth == 0) return i; }
            }
        }
        return -1;
    }
    static int FindOutsideStrings(string line, string pat, int start) {
        bool inQ = false;
        for (int i = 0; i < line.Length; i++) {
            char ch = line[i];
            if (ch == '"' && (i == 0 || line[i - 1] != '\\')) { inQ = !inQ; continue; }
            if (!inQ && ch == '/' && i + 1 < line.Length && line[i + 1] == '/') return -1;
            if (!inQ && i >= start && i + pat.Length <= line.Length && string.CompareOrdinal(line, i, pat, 0, pat.Length) == 0)
                return i;
        }
        return -1;
    }
    static string ReplaceOutsideStrings(string line, string oldVal, string newVal) {
        StringBuilder sb = new StringBuilder(); bool inQ = false; int i = 0;
        while (i < line.Length) {
            char ch = line[i];
            if (ch == '"' && (i == 0 || line[i - 1] != '\\')) { inQ = !inQ; sb.Append(ch); i++; continue; }
            if (!inQ && ch == '/' && i + 1 < line.Length && line[i + 1] == '/') { sb.Append(line.Substring(i)); break; }
            if (!inQ && i + oldVal.Length <= line.Length && string.CompareOrdinal(line, i, oldVal, 0, oldVal.Length) == 0) {
                sb.Append(newVal); i += oldVal.Length; continue;
            }
            sb.Append(ch); i++;
        }
        return sb.ToString();
    }
    static string[] SplitCsvSimple(string s) {
        List<string> r = new List<string>(); bool q = false; int st = 0;
        for (int i = 0; i < s.Length; i++) { if (s[i] == '"') q = !q; else if (s[i] == ',' && !q) { r.Add(s.Substring(st, i - st).Trim()); st = i + 1; } }
        if (st < s.Length) r.Add(s.Substring(st).Trim()); return r.ToArray();
    }
}
partial class OmpivecCompiler {
    const int TEXT_RVA       = 0x1000,   TEXT_SIZE      = 0x20000;
    const int RDATA_RVA      = 0x21000,  RDATA_SIZE     = 0x10000;
    const int DATA_RVA       = 0x31000,  DATA_SIZE      = 0x8000;
    const int RSRC_RVA       = 0x39000;
    const int FB_RVA         = 0x3A000;
    const int GL_VERT_RVA    = 0x43A000;
    const int GL_COL_RVA     = 0x63A000;
    const int SHADER_BUF_RVA = 0x83A000;
    const int AI_A_RVA       = 0x84A000;
    const int AI_B_RVA       = 0x85A000;
    const int AI_C_RVA       = 0x86A000;
    const int SHADER_LOG_RVA = 0x87A000;
    const int RAM_BUF_RVA    = 0x889000;
    const int AUDIO_BUF_RVA  = 0xA89000;
    const int FONT_BUF_RVA   = 0xB09000;
    const int TXT_VERT_RVA   = 0xB12000;
    const int TXT_UV_RVA     = 0xB52000;
    const int TXT_COL_RVA    = 0xB92000;
    const int HTTP_BUF_RVA   = 0xBA9000;
    const int EVENT_RING_RVA = 0xBB9000;
    const int FILE_BUF_RVA   = 0xBC9000;
    const int NET_BUF_RVA    = 0xC09000;
    const int ENV_BUF_RVA    = 0xC19000;
    const int SNAP_META_RVA  = 0xC20000;
    const int SNAP_DATA_RVA  = 0xC21000;
    const int WATCH_META_RVA = 0xD21000;
    const int WATCH_DATA_RVA = 0xD22000;
    const int PATCH_META_RVA = 0xD62000;
    const int PATCH_DATA_RVA = 0xD63000;
    const int MIN_BSS_SIZE   = 0xD80000;
    int BSS_SIZE = 0xD80000;

    const int HSTDOUT_RVA         = DATA_RVA + 0x00, HSTDIN_RVA          = DATA_RVA + 0x08;
    const int WRITTEN_RVA         = DATA_RVA + 0x10, TICK0_RVA           = DATA_RVA + 0x18;
    const int MS_RVA              = DATA_RVA + 0x20, CYC0_RVA            = DATA_RVA + 0x28;
    const int CYC_RVA             = DATA_RVA + 0x30, RNG_RVA             = DATA_RVA + 0x38;
    const int HWND_RVA            = DATA_RVA + 0x40, HDC_RVA             = DATA_RVA + 0x48;
    const int WINOPEN_RVA         = DATA_RVA + 0x50, WNDCLS_RVA          = DATA_RVA + 0x60;
    const int MSG_RVA             = DATA_RVA + 0xB0, BMI_RVA             = DATA_RVA + 0xF0;
    const int RECT_X0_RVA         = DATA_RVA + 0x120, RECT_Y0_RVA        = DATA_RVA + 0x124;
    const int RECT_W_RVA          = DATA_RVA + 0x128, RECT_H_RVA         = DATA_RVA + 0x12C;
    const int RECT_C_RVA          = DATA_RVA + 0x130;
    const int PRINTBUF_RVA        = DATA_RVA + 0x140, PRINTTMP_RVA       = DATA_RVA + 0x1C0;
    const int HANDLES_RVA         = DATA_RVA + 0x210, PAR_ITERS_RVA      = DATA_RVA + 0x290;
    const int PT_RVA              = DATA_RVA + 0x2A0, HGLRC_RVA          = DATA_RVA + 0x2A8;
    const int GL_VCOUNT_RVA       = DATA_RVA + 0x2B0, GL_VBO_RVA         = DATA_RVA + 0x2B4;
    const int FPS_T0_RVA          = DATA_RVA + 0x2C0, FPS_FRAMES_RVA     = DATA_RVA + 0x2C8;
    const int FPS_RVA             = DATA_RVA + 0x2D0, APP_T0_RVA         = DATA_RVA + 0x2D8;
    const int GL_PROG_RVA         = DATA_RVA + 0x2E0, GL_LOC_TIME_RVA    = DATA_RVA + 0x2E8;
    const int GL_LOC_RES_RVA      = DATA_RVA + 0x2EC, GL_LOC_MOUSE_RVA   = DATA_RVA + 0x2F0;
    const int GL_LOC_PARAM_RVA    = DATA_RVA + 0x2F4, GL_SRC_PTR_RVA     = DATA_RVA + 0x2F8;
    const int GL_PROCS_RVA        = DATA_RVA + 0x300; // 24 * 8B (0x300..0x3BF)
    const int HUD_X_RVA           = DATA_RVA + 0x3C0, HUD_Y_RVA          = DATA_RVA + 0x3C4;
    const int HUD_S_RVA           = DATA_RVA + 0x3C8, HUD_C_RVA          = DATA_RVA + 0x3CC;
    const int HUD_CI_RVA          = DATA_RVA + 0x3D0, HUD_ROW_RVA        = DATA_RVA + 0x3D4;
    const int HUD_COL_RVA         = DATA_RVA + 0x3D8, HUD_BITS_RVA       = DATA_RVA + 0x3DC;
    const int HUD_PTR_RVA         = DATA_RVA + 0x3E0, HUD_BYTES_RVA      = DATA_RVA + 0x3F0; // 32B
    const int TMP_LEN_RVA         = DATA_RVA + 0x410, LAST_GFLOPS_RVA    = DATA_RVA + 0x418;
    const int P_BOUNCES_RVA       = DATA_RVA + 0x420, P_FOV_RVA          = DATA_RVA + 0x424;
    const int P_SPEED_RVA         = DATA_RVA + 0x428, P_SCALE_RVA        = DATA_RVA + 0x42C;
    const int AI_ITERS_RVA        = DATA_RVA + 0x430, SHADER_MTIME_RVA   = DATA_RVA + 0x438;
    const int RELOAD_TICK_RVA     = DATA_RVA + 0x440, FRAME_BUDGET_T0_RVA= DATA_RVA + 0x448;
    const int FILE_ATTR_RVA       = DATA_RVA + 0x450, ERR_SHOWN_RVA      = DATA_RVA + 0x480;
    const int FBO_ID_RVA          = DATA_RVA + 0x484, FBO_TEX_RVA        = DATA_RVA + 0x488;
    const int FBO_W_RVA           = DATA_RVA + 0x48C, FBO_H_RVA          = DATA_RVA + 0x490;
    const int BLIT_PROG_RVA       = DATA_RVA + 0x498, BLIT_LOC_RES_RVA   = DATA_RVA + 0x4A0;
    const int QPC_FREQ_RVA        = DATA_RVA + 0x4A8, QPC_T0_RVA         = DATA_RVA + 0x4B0, US_RVA = DATA_RVA + 0x4B8;
    const int SWAP_PROC_RVA       = DATA_RVA + 0x4C0, LAST_RAMBW_RVA     = DATA_RVA + 0x4C8, LAST_OMC_US_RVA = DATA_RVA + 0x4D0;
    const int LAST_OMC_RATIO_RVA  = DATA_RVA + 0x4D8, FRAME_US_RVA       = DATA_RVA + 0x4E0, FRAME_QPC0_RVA  = DATA_RVA + 0x4E8, FONT_STYLE_RVA = DATA_RVA + 0x4F0, TXT_VCOUNT_RVA = DATA_RVA + 0x4F4, FONT_TEX_RVA = DATA_RVA + 0x4F8, FONT_READY_RVA = DATA_RVA + 0x4FC;
    const int TEXT_PROG_RVA       = DATA_RVA + 0x500, TEXT_LOC_RES_RVA   = DATA_RVA + 0x508, TXT_CURX_RVA = DATA_RVA + 0x50C, TXT_IDX_RVA = DATA_RVA + 0x510;
    const int ARENA_PTR_RVA       = DATA_RVA + 0x518, ARENA_USED_RVA     = DATA_RVA + 0x520, LAST_RAMCPY_RVA = DATA_RVA + 0x528;
    const int TMP_F64_RVA         = DATA_RVA + 0x530, HWAVEOUT_RVA       = DATA_RVA + 0x538, WAVEHDR_RVA = DATA_RVA + 0x540, LAST_CRC_RVA = DATA_RVA + 0x570;
    const int HTTP_COUNT_RVA      = DATA_RVA + 0x578, HTTP_BYTES_RVA     = DATA_RVA + 0x580, HTTP_STATUS_RVA = DATA_RVA + 0x588, HTTP_US_RVA = DATA_RVA + 0x590;
    const int HTTP_HINET_RVA      = DATA_RVA + 0x598, HTTP_HURL_RVA      = DATA_RVA + 0x5A0, HTTP_CRC_RVA = DATA_RVA + 0x5A8, MEGA_SCORE_RVA = DATA_RVA + 0x5B0;
    const int HTTP_URL_PTR_RVA    = DATA_RVA + 0x5B8, HTTP_UA_PTR_RVA    = DATA_RVA + 0x5C0, AUDIO_FREQ_RVA = DATA_RVA + 0x5C8, AUDIO_MS_RVA = DATA_RVA + 0x5D0;
    const int AUDIO_WAVE_RVA      = DATA_RVA + 0x5D4, DISK_BYTES_RVA     = DATA_RVA + 0x5D8, LAST_DISK_MBPS_RVA = DATA_RVA + 0x5E0;
    const int EVENT_COUNT_RVA     = DATA_RVA + 0x5E8, LAST_EV_HASH_RVA   = DATA_RVA + 0x5F0, LAST_EV_VAL_RVA = DATA_RVA + 0x5F8, API_RET_RVA = DATA_RVA + 0x600, AI_THREADS_RVA = DATA_RVA + 0x608;
    const int NET_SOCK_RVA        = DATA_RVA + 0x610, NET_PORT_RVA       = DATA_RVA + 0x618, NET_ADDR_RVA = DATA_RVA + 0x620, NET_TMP_RVA = DATA_RVA + 0x630, OLD_PROT_RVA = DATA_RVA + 0x638;

    const int GP_CREATESHADER=0, GP_SHADERSRC=1, GP_COMPILESHADER=2, GP_CREATEPROG=3;
    const int GP_ATTACH=4, GP_LINK=5, GP_USEPROG=6, GP_GETUNILOC=7;
    const int GP_UNI1F=8, GP_UNI2F=9, GP_UNI4F=10, GP_DELPROG=11;
    const int GP_GETSHADERIV=12, GP_GETSHADERLOG=13, GP_GENBUFFERS=14, GP_BINDBUFFER=15;
    const int GP_BUFFERDATA=16, GP_GENFB=17, GP_BINDFB=18, GP_FBTEX2D=19;

    int const1mRva, constTwoRva, constOneRva, constTwo4Rva, constTwo8fRva;
    int const255fRva, const1000fRva, const1fRva, const4fRva, constHalfFva, const025fRva;
    int wfxRva, defUaRva, const14000Rva, const2PiSrRva, diskTmpRva, mciStopRva, mciPauseRva, pfdRva, iconRva, iconSize, fontRva, asciiMapRva, fsQuadRva, vsSrcRva, vsSrcPtrRva;
    int blitFsSrcRva, blitFsPtrRva, txtVsPtrRva, txtFsPtrRva, smoothPathRva, c16fRva, c21fRva, c128fRva, absMaskRva, errTitleRva, missingShaderRva, importDirSize, iatStartRva, iatTotalSize;
    int lastShaderPathRva = 0, uTRva = 0, uRRva = 0, uMRva = 0, uPRva = 0;

    List<int> gpuRectCalls = new List<int>(), gpuTextCalls = new List<int>(), fpsHudCalls = new List<int>(), fastCopyCalls = new List<int>(), fastFillCalls = new List<int>(), fastSwapCalls = new List<int>(), scanCalls = new List<int>();
    List<int> aiMatmulCalls = new List<int>(), aiWorkerPatches = new List<int>(), shaderReloadCalls = new List<int>(), httpGetCalls = new List<int>(), megaPipeCalls = new List<int>(), audioToneCalls = new List<int>(), hexDumpCalls = new List<int>(), diffCalls = new List<int>(), watchPollCalls = new List<int>(), gemmCalls = new List<int>(), rmsNormCalls = new List<int>(), softmaxCalls = new List<int>(), siluCalls = new List<int>(), gemmI8Calls = new List<int>();
    bool needWin = true, needNet = true, needHttp = true, needAudio = true, needMemProt = true;
    Dictionary<string, OmvStructDef> structs = new Dictionary<string, OmvStructDef>();
    Dictionary<string, long> consts = new Dictionary<string, long>();
    Dictionary<string, List<long>> constTables = new Dictionary<string, List<long>>();
    Dictionary<string, int> constTableRvas = new Dictionary<string, int>();
    List<byte> text = new List<byte>();
    byte[] rdata = new byte[RDATA_SIZE];
    int rdataPos = 0, dataPos = 0x640, customBssSize = 0; HashSet<string> declaredFns = new HashSet<string>();
    List<DllImportSpec> customDlls = new List<DllImportSpec>();

    Dictionary<string, int> iat = new Dictionary<string, int>();
    Dictionary<string, VarInfo> vars = new Dictionary<string, VarInfo>();
    Dictionary<string, ModelDef> models = new Dictionary<string, ModelDef>();
    Dictionary<string, int> fnOffsets = new Dictionary<string, int>();
    Dictionary<string, List<int>> fnPatches = new Dictionary<string, List<int>>(); Dictionary<string,List<int>> fnParamRvas=new Dictionary<string,List<int>>(); List<string> benchNames=new List<string>(); Stack<Dictionary<string,VarInfo>> fnSavedVars=new Stack<Dictionary<string,VarInfo>>();
    Stack<BlockInfo> blocks = new Stack<BlockInfo>();
    List<WorkerSpec> workers = new List<WorkerSpec>();
    List<string> notes = new List<string>(), warnings = new List<string>(), asmDump = new List<string>();
    List<string> cBlocks = new List<string>(), cppBlocks = new List<string>();
    HashSet<string> usedVars = new HashSet<string>();
    int cachedRaxRva = -1, optCount = 0;
    bool usedAvx = false, hasWindow = false;
    string srcFile = "", srcDirHint = "", forceSubsystem = ""; string[] srcLines = new string[0]; bool forceNoIatTrim = false;
    int winW = 640, winH = 360, curLn = 0;
    NativeConfig natCfg;

    void B(params byte[] bs) { text.AddRange(bs); }
    void U32(uint v) { text.AddRange(BitConverter.GetBytes(v)); }
    void U64(ulong v) { text.AddRange(BitConverter.GetBytes(v)); }
    void Rip(int targetRva) { text.AddRange(BitConverter.GetBytes(targetRva - (TEXT_RVA + text.Count + 4))); }
    void RipImm(int targetRva, int imm) { text.AddRange(BitConverter.GetBytes(targetRva - (TEXT_RVA + text.Count + 4 + imm))); }
    void AlignText(int align) { while ((text.Count & (align - 1)) != 0) B(0x90); }
    void PatchRel32(int p, int t) { byte[] rb = BitConverter.GetBytes(t - (p + 4)); for (int k = 0; k < 4; k++) text[p + k] = rb[k]; }
    void JmpRel32Back(int t) { B(0xE9); text.AddRange(BitConverter.GetBytes(t - (text.Count + 4))); }
    void JnzRel32Back(int t) { B(0x0F, 0x85); text.AddRange(BitConverter.GetBytes(t - (text.Count + 4))); }
    void JlRel32Back(int t)  { B(0x0F, 0x8C); text.AddRange(BitConverter.GetBytes(t - (text.Count + 4))); }

    void LogAsm(int s, string m) {
        StringBuilder sb = new StringBuilder();
        for (int k = s; k < text.Count; k++) { if (k > s) sb.Append(' '); sb.Append(text[k].ToString("x2")); }
        asmDump.Add(string.Format("  0x{0:x4}: {1,-30} ; {2}", TEXT_RVA + s, m, sb.ToString()));
    }

    void BuildFont3x5() {
        Dictionary<string, string> nd = NativeConfig.LoadDict();
        string fp = nd.ContainsKey("font") ? nd["font"] : Path.Combine("assets", "fonts", "round.omf");
        if (!Path.IsPathRooted(fp)) fp = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, fp);
        byte[] glyphs = new byte[44 * 7];
        string order = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ :./-+[]";
        if (File.Exists(fp)) {
            string[] ls = File.ReadAllLines(fp);
            for (int i = 0; i < ls.Length; i++) {
                string t = ls[i].Trim();
                if (t.Length == 3 && t[0] == '[' && t[2] == ']') {
                    int gi = order.IndexOf(t[1]);
                    if (gi >= 0 && i + 7 < ls.Length) {
                        for (int r = 0; r < 7; r++) {
                            string row = ls[i + 1 + r].Trim(); byte bits = 0;
                            for (int col = 0; col < 5 && col < row.Length; col++) if (row[col] == '#') bits |= (byte)(1 << (4 - col));
                            glyphs[gi * 7 + r] = bits;
                        }
                        i += 7;
                    }
                }
            }
        }
        fontRva = RDATA_RVA + rdataPos;
        for (int k = 0; k < glyphs.Length; k++) rdata[rdataPos++] = glyphs[k];
        asciiMapRva = RDATA_RVA + rdataPos;
        for (int a = 0; a < 128; a++) {
            byte idx = 36;
            if (a >= '0' && a <= '9') idx = (byte)(a - '0');
            else if (a >= 'A' && a <= 'Z') idx = (byte)(10 + (a - 'A'));
            else if (a >= 'a' && a <= 'z') idx = (byte)(10 + (a - 'a'));
            else if (a == ':') idx = 37; else if (a == '.') idx = 38; else if (a == '/') idx = 39;
            else if (a == '-') idx = 40; else if (a == '+') idx = 41; else if (a == '[') idx = 42; else if (a == ']') idx = 43;
            rdata[rdataPos++] = idx;
        }
    }

    void BuildOmpivecIcon() {
        int w = 16, h = 16, imgSize = w * h * 4, maskSize = h * 4;
        iconSize = 40 + imgSize + maskSize;
        if ((rdataPos & 3) != 0) rdataPos = (rdataPos + 3) & ~3;
        iconRva = RDATA_RVA + rdataPos;
        BitConverter.GetBytes((uint)40).CopyTo(rdata, rdataPos);
        BitConverter.GetBytes((int)w).CopyTo(rdata, rdataPos + 4);
        BitConverter.GetBytes((int)(h * 2)).CopyTo(rdata, rdataPos + 8);
        BitConverter.GetBytes((ushort)1).CopyTo(rdata, rdataPos + 12);
        BitConverter.GetBytes((ushort)32).CopyTo(rdata, rdataPos + 14);
        BitConverter.GetBytes((uint)(imgSize + maskSize)).CopyTo(rdata, rdataPos + 20);
        int pixOff = rdataPos + 40;
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) {
            bool corner = ((x == 0 || x == 15) && (y == 0 || y == 15));
            byte b = 0, g = 0, r = 0, a = 0;
            if (!corner) {
                b = 0x1F; g = 0x14; r = 0x0E; a = 0xFF;
                double dx = x - 7.5, dy = y - 7.5, d = Math.Sqrt(dx * dx + dy * dy);
                if (d >= 3.3 && d <= 5.6) { b = 0xF7; g = 0xC3; r = 0x4F; a = 0xFF; }
                if (x >= 11 && x <= 13 && y >= 11 && y <= 13) { b = 0x43; g = 0x70; r = 0xFF; a = 0xFF; }
            }
            int idx = pixOff + ((h - 1 - y) * w + x) * 4;
            rdata[idx] = b; rdata[idx + 1] = g; rdata[idx + 2] = r; rdata[idx + 3] = a;
        }
        rdataPos += iconSize;
    }

    void ScanUsedDlls(List<string> lines) {
        needWin = false; needNet = false; needHttp = false; needAudio = false; needMemProt = false;
        bool needAll = (forceNoIatTrim || (natCfg != null && natCfg.IatTrim == "off"));
        for (int i = 0; i < lines.Count; i++) {
            string l = lines[i];
            if (l.Contains("api_call")) needAll = true;
            if (l.Contains("window(") || l.Contains("gpu_") || l.Contains("omvtrace_") || l.Contains("fps_") || l.Contains("present(") || l.Contains("mouse_") || l.Contains("key(") || l.Contains("clear(") || l.Contains("rect(")) needWin = true;
            if (l.Contains("ws_") || l.Contains("tcp_")) needNet = true;
            if (l.Contains("http_")) needHttp = true;
            if (l.Contains("audio_")) needAudio = true;
            if (l.Contains("mem_patch(") || l.Contains("mem_unpatch(") || l.Contains("mem_protect(")) needMemProt = true;
        }
        if (needAll) { needWin = true; needNet = true; needHttp = true; needAudio = true; needMemProt = true; }
    }
    void BuildImports() {
        List<DllImportSpec> dlls = new List<DllImportSpec>();
        DllImportSpec k32 = new DllImportSpec("kernel32.dll",
            "GetStdHandle","WriteFile","ReadFile","CreateFileA","DeleteFileA","ExitProcess","GetTickCount64","QueryPerformanceCounter","QueryPerformanceFrequency",
            "CreateThread","WaitForMultipleObjects","CloseHandle","Sleep","GetFileAttributesExA","CreateFileMappingA","MapViewOfFile","UnmapViewOfFile","VirtualAlloc","VirtualFree","FlushInstructionCache","GetCurrentProcess","GetEnvironmentVariableA","GetCommandLineA");
        if (needMemProt) k32.Funcs.Add("VirtualProtect");
        dlls.Add(k32);
        if (needNet) dlls.Add(new DllImportSpec("ws2_32.dll",
            "WSAStartup","WSACleanup","socket","bind","listen","accept","recv","send","closesocket","htons"));
        if (needWin) {
            dlls.Add(new DllImportSpec("user32.dll",
                "RegisterClassExA","CreateWindowExA","DefWindowProcA","PeekMessageA","TranslateMessage","DispatchMessageA",
                "GetDC","IsWindow","GetAsyncKeyState","GetForegroundWindow","MessageBoxA","LoadCursorA","CreateIconFromResourceEx","GetCursorPos","ScreenToClient"));
            dlls.Add(new DllImportSpec("gdi32.dll", "StretchDIBits","ChoosePixelFormat","SetPixelFormat","SwapBuffers"));
            dlls.Add(new DllImportSpec("opengl32.dll",
                "wglCreateContext","wglMakeCurrent","wglGetProcAddress","glViewport","glClearColor","glClear","glGetString",
                "glEnableClientState","glDisableClientState","glVertexPointer","glColorPointer","glDrawArrays","glMatrixMode","glLoadIdentity","glOrtho",
                "glGenTextures","glBindTexture","glTexImage2D","glTexParameteri","glTexCoordPointer","glEnable","glDisable","glBlendFunc"));
        }
        if (needAudio) dlls.Add(new DllImportSpec("winmm.dll", "waveOutOpen","waveOutPrepareHeader","waveOutWrite","waveOutUnprepareHeader","waveOutClose","mciSendStringA"));
        if (needHttp) dlls.Add(new DllImportSpec("wininet.dll", "InternetOpenA","InternetOpenUrlA","InternetConnectA","HttpOpenRequestA","HttpSendRequestA","InternetReadFile","InternetCloseHandle","HttpQueryInfoA"));

        for (int ai = 0; ai < customDlls.Count; ai++) {
            DllImportSpec cd = customDlls[ai]; DllImportSpec target = null;
            for (int di = 0; di < dlls.Count; di++) { if (string.Equals(dlls[di].DllName, cd.DllName, StringComparison.OrdinalIgnoreCase)) { target = dlls[di]; break; } }
            if (target != null) { for (int fi = 0; fi < cd.Funcs.Count; fi++) { if (!target.Funcs.Contains(cd.Funcs[fi])) target.Funcs.Add(cd.Funcs[fi]); } }
            else dlls.Add(cd);
        }
        importDirSize = (dlls.Count + 1) * 20;
        int pos = (importDirSize + 7) & ~7;
        for (int i = 0; i < dlls.Count; i++) { dlls[i].IltOff = pos; pos += (dlls[i].Funcs.Count + 1) * 8; }
        iatStartRva = RDATA_RVA + pos; int iatBegin = pos;
        for (int i = 0; i < dlls.Count; i++) {
            dlls[i].IatOff = pos;
            for (int j = 0; j < dlls[i].Funcs.Count; j++) iat[dlls[i].Funcs[j]] = RDATA_RVA + pos + j * 8;
            pos += (dlls[i].Funcs.Count + 1) * 8;
        }
        iatTotalSize = pos - iatBegin;
        for (int i = 0; i < dlls.Count; i++) {
            dlls[i].NameOff = pos; byte[] nb = Encoding.ASCII.GetBytes(dlls[i].DllName);
            Array.Copy(nb, 0, rdata, pos, nb.Length); pos += nb.Length + 1;
        }
        for (int i = 0; i < dlls.Count; i++) {
            DllImportSpec d = dlls[i]; int idt = i * 20;
            BitConverter.GetBytes((uint)(RDATA_RVA + d.IltOff)).CopyTo(rdata, idt);
            BitConverter.GetBytes((uint)(RDATA_RVA + d.NameOff)).CopyTo(rdata, idt + 12);
            BitConverter.GetBytes((uint)(RDATA_RVA + d.IatOff)).CopyTo(rdata, idt + 16);
            for (int j = 0; j < d.Funcs.Count; j++) {
                if ((pos & 1) != 0) pos++; int hnRva = RDATA_RVA + pos;
                byte[] fb = Encoding.ASCII.GetBytes(d.Funcs[j]); pos += 2;
                Array.Copy(fb, 0, rdata, pos, fb.Length); pos += fb.Length + 1;
                BitConverter.GetBytes((ulong)hnRva).CopyTo(rdata, d.IltOff + j * 8);
                BitConverter.GetBytes((ulong)hnRva).CopyTo(rdata, d.IatOff + j * 8);
            }
        }
        rdataPos = (pos + 31) & ~31;
        const1mRva = AddConstF64(1000000.0); constTwoRva = AddConstF64(2.0); constOneRva = AddConstF64(1.0);
        constTwo4Rva = AddConstF64x4(2.0); constTwo8fRva = AddConstF32x8(2.0f);
        const255fRva = AddConstF32(255.0f); const1000fRva = AddConstF32(1000.0f);
        const1fRva = AddConstF32(1.0f); const4fRva = AddConstF32(4.0f);
        constHalfFva = AddConstF32(0.5f); const025fRva = AddConstF32(0.25f);

        if ((rdataPos & 15) != 0) rdataPos = (rdataPos + 15) & ~15;
        fsQuadRva = RDATA_RVA + rdataPos;
        float[] quad = new float[] { -1f,-1f, 1f,-1f, 1f,1f, -1f,-1f, 1f,1f, -1f,1f };
        for (int i = 0; i < quad.Length; i++) { Array.Copy(BitConverter.GetBytes(quad[i]), 0, rdata, rdataPos, 4); rdataPos += 4; }

        int vsLen; vsSrcRva = AddString("#version 120\nvoid main(){ gl_Position = gl_Vertex; }\n", out vsLen, true);
        if ((rdataPos & 7) != 0) rdataPos = (rdataPos + 7) & ~7;
        vsSrcPtrRva = RDATA_RVA + rdataPos;
        BitConverter.GetBytes((ulong)(0x140000000UL + (ulong)vsSrcRva)).CopyTo(rdata, rdataPos); rdataPos += 8;

        int bsLen; blitFsSrcRva = AddString("#version 120\nuniform sampler2D u_tex;\nuniform vec2 u_res;\nvoid main(){ gl_FragColor = texture2D(u_tex, gl_FragCoord.xy / u_res); }\n", out bsLen, true);
        if ((rdataPos & 7) != 0) rdataPos = (rdataPos + 7) & ~7;
        blitFsPtrRva = RDATA_RVA + rdataPos;
        BitConverter.GetBytes((ulong)(0x140000000UL + (ulong)blitFsSrcRva)).CopyTo(rdata, rdataPos); rdataPos += 8;

        int t1, t2; int tVs = AddString("#version 120\nuniform vec2 u_res;\nvoid main(){ vec2 p=(gl_Vertex.xy/u_res)*2.0-1.0; p.y=-p.y; gl_Position=vec4(p,0.0,1.0); gl_TexCoord[0]=gl_MultiTexCoord0; gl_FrontColor=gl_Color; }\n", out t1, true);
        if ((rdataPos & 7) != 0) rdataPos = (rdataPos + 7) & ~7; txtVsPtrRva = RDATA_RVA + rdataPos; BitConverter.GetBytes((ulong)(0x140000000UL + (ulong)tVs)).CopyTo(rdata, rdataPos); rdataPos += 8;
        int tFs = AddString("#version 120\nuniform sampler2D u_tex;\nvoid main(){ gl_FragColor=vec4(gl_Color.rgb, texture2D(u_tex, gl_TexCoord[0].xy).a); }\n", out t2, true);
        if ((rdataPos & 7) != 0) rdataPos = (rdataPos + 7) & ~7; txtFsPtrRva = RDATA_RVA + rdataPos; BitConverter.GetBytes((ulong)(0x140000000UL + (ulong)tFs)).CopyTo(rdata, rdataPos); rdataPos += 8;
        smoothPathRva = AddString("assets\\fonts\\smooth.bin", out t1, true);
        c16fRva = AddConstF32(16.0f); c21fRva = AddConstF32(21.0f); c128fRva = AddConstF32(128.0f);
        if ((rdataPos & 15) != 0) rdataPos = (rdataPos + 15) & ~15; absMaskRva = RDATA_RVA + rdataPos; BitConverter.GetBytes(0x7FFFFFFFFFFFFFFFUL).CopyTo(rdata, rdataPos); BitConverter.GetBytes(0x7FFFFFFFFFFFFFFFUL).CopyTo(rdata, rdataPos + 8); rdataPos += 16;
        int dummy;
        errTitleRva = AddString("ompivec / omvtrace shader error", out dummy, true);
        missingShaderRva = AddString("Shader file not found!", out dummy, true);

        if ((rdataPos & 3) != 0) rdataPos = (rdataPos + 3) & ~3;
        const14000Rva = AddConstF64(14000.0); const2PiSrRva = AddConstF64(2.0 * Math.PI / 44100.0);
        int dTmp; diskTmpRva = AddString("_omv_disk.tmp", out dTmp, true);
        defUaRva = AddString("ompivec/3.0.0", out dTmp, true);
        mciStopRva = AddString("stop omvmp3", out dTmp, true);
        mciPauseRva = AddString("pause omvmp3", out dTmp, true);
        if ((rdataPos & 3) != 0) rdataPos = (rdataPos + 3) & ~3;
        wfxRva = RDATA_RVA + rdataPos;
        BitConverter.GetBytes((ushort)1).CopyTo(rdata, rdataPos);
        BitConverter.GetBytes((ushort)1).CopyTo(rdata, rdataPos + 2);
        BitConverter.GetBytes((uint)44100).CopyTo(rdata, rdataPos + 4);
        BitConverter.GetBytes((uint)88200).CopyTo(rdata, rdataPos + 8);
        BitConverter.GetBytes((ushort)2).CopyTo(rdata, rdataPos + 12);
        BitConverter.GetBytes((ushort)16).CopyTo(rdata, rdataPos + 14);
        rdataPos += 20;
        if ((rdataPos & 3) != 0) rdataPos = (rdataPos + 3) & ~3;
        pfdRva = RDATA_RVA + rdataPos;
        BitConverter.GetBytes((ushort)40).CopyTo(rdata, rdataPos); BitConverter.GetBytes((ushort)1).CopyTo(rdata, rdataPos + 2);
        BitConverter.GetBytes((uint)0x25).CopyTo(rdata, rdataPos + 4); rdata[rdataPos + 9] = 32; rdata[rdataPos + 23] = 24; rdataPos += 40;
        BuildFont3x5(); BuildOmpivecIcon();
    }
    int AddConstF32(float v) { if ((rdataPos & 3) != 0) rdataPos = (rdataPos + 3) & ~3; Array.Copy(BitConverter.GetBytes(v), 0, rdata, rdataPos, 4); int r = RDATA_RVA + rdataPos; rdataPos += 4; return r; }
    int AddConstF64(double v) { if ((rdataPos & 7) != 0) rdataPos = (rdataPos + 7) & ~7; Array.Copy(BitConverter.GetBytes(v), 0, rdata, rdataPos, 8); int r = RDATA_RVA + rdataPos; rdataPos += 8; return r; }
    int AddConstF64x4(double v) { if ((rdataPos & 31) != 0) rdataPos = (rdataPos + 31) & ~31; byte[] bs = BitConverter.GetBytes(v); int r = RDATA_RVA + rdataPos; for (int i = 0; i < 4; i++) { Array.Copy(bs, 0, rdata, rdataPos, 8); rdataPos += 8; } return r; }
    int AddConstF32x8(float v) { if ((rdataPos & 31) != 0) rdataPos = (rdataPos + 31) & ~31; byte[] bs = BitConverter.GetBytes(v); int r = RDATA_RVA + rdataPos; for (int i = 0; i < 8; i++) { Array.Copy(bs, 0, rdata, rdataPos, 4); rdataPos += 4; } return r; }
    int AddString(string s, out int len, bool nt) { byte[] bs = Encoding.UTF8.GetBytes(s); if (rdataPos + bs.Length + (nt ? 1 : 0) > RDATA_SIZE) throw new Exception("ompivec: .rdata full"); Array.Copy(bs, 0, rdata, rdataPos, bs.Length); int r = RDATA_RVA + rdataPos; rdataPos += bs.Length + (nt ? 1 : 0); len = bs.Length; return r; }

    void Vex3(int mm, int w, int l, int pp, int dst, int src1, int src2, int op, int modrm) {
        byte b1 = (byte)(((dst < 8 ? 1 : 0) << 7) | (1 << 6) | ((src2 < 8 ? 1 : 0) << 5) | mm);
        byte b2 = (byte)((w << 7) | (((~src1) & 0xF) << 3) | (l << 2) | pp);
        B(0xC4, b1, b2, (byte)op, (byte)modrm);
    }
    void MovsdLoad(int xmm, int rva) { B(0xF2, 0x0F, 0x10, (byte)(0x05 | (xmm << 3))); Rip(rva); }
    void MovsdStore(int xmm, int rva) { B(0xF2, 0x0F, 0x11, (byte)(0x05 | (xmm << 3))); Rip(rva); }
    void Cvtss2sdLoad(int xmm, int rva) { B(0xF3, 0x0F, 0x5A, (byte)(0x05 | (xmm << 3))); Rip(rva); }
    void AddSd(int d, int s) { B(0xF2, 0x0F, 0x58, (byte)(0xC0 | (d << 3) | s)); }
    void SubSd(int d, int s) { B(0xF2, 0x0F, 0x5C, (byte)(0xC0 | (d << 3) | s)); }
    void MulSd(int d, int s) { B(0xF2, 0x0F, 0x59, (byte)(0xC0 | (d << 3) | s)); }
    void DivSd(int d, int s) { B(0xF2, 0x0F, 0x5E, (byte)(0xC0 | (d << 3) | s)); }
    void SqrtSd(int d, int s) { B(0xF2, 0x0F, 0x51, (byte)(0xC0 | (d << 3) | s)); }
    void MovApd(int d, int s) { B(0x66, 0x0F, 0x28, (byte)(0xC0 | (d << 3) | s)); }
    void Vxorps(int r) { Vex3(1,0,1,0,r,r,r,0x57,0xC0|((r&7)<<3)|(r&7)); }
    void Vmulsd(int d, int s1, int s2, bool rec) { int o=text.Count; Vex3(1,0,0,3,d,s1,s2,0x59,0xC0|((d&7)<<3)|(s2&7)); if(rec)LogAsm(o,"vmulsd xmm"+d+", xmm"+s1+", xmm"+s2); }
    void Vfmadd231sd(int d, int s1, int s2, bool rec) { int o=text.Count; Vex3(2,1,0,1,d,s1,s2,0xB9,0xC0|((d&7)<<3)|(s2&7)); if(rec)LogAsm(o,"vfmadd231sd xmm"+d+", xmm"+s1+", xmm"+s2); }
    void Vfnmadd231sd(int d, int s1, int s2, bool rec) { int o=text.Count; Vex3(2,1,0,1,d,s1,s2,0xBD,0xC0|((d&7)<<3)|(s2&7)); if(rec)LogAsm(o,"vfnmadd231sd xmm"+d+", xmm"+s1+", xmm"+s2); }
    void VmovupsLoad(int d, int rva) { Vex3(1,0,1,0,d,0,0,0x10,0x05|((d&7)<<3)); Rip(rva); }
    void VmovupsStore(int s, int rva) { Vex3(1,0,1,0,s,0,0,0x11,0x05|((s&7)<<3)); Rip(rva); }
    void Vmulps(int d, int s1, int s2, bool rec) { int o=text.Count; Vex3(1,0,1,0,d,s1,s2,0x59,0xC0|((d&7)<<3)|(s2&7)); if(rec)LogAsm(o,"vmulps ymm"+d+", ymm"+s1+", ymm"+s2); }
    void Vfmadd231ps(int d, int s1, int s2, bool rec) { int o=text.Count; Vex3(2,0,1,1,d,s1,s2,0xB8,0xC0|((d&7)<<3)|(s2&7)); if(rec)LogAsm(o,"vfmadd231ps ymm"+d+", ymm"+s1+", ymm"+s2); }
    void Vfnmadd231ps(int d, int s1, int s2, bool rec) { int o=text.Count; Vex3(2,0,1,1,d,s1,s2,0xBC,0xC0|((d&7)<<3)|(s2&7)); if(rec)LogAsm(o,"vfnmadd231ps ymm"+d+", ymm"+s1+", ymm"+s2); }
    void Vzeroupper() { B(0xC5, 0xF8, 0x77); }
    void CallApi(string name) { cachedRaxRva = -1; if (!iat.ContainsKey(name)) throw RichErr(curLn, "E005", "API function '" + name + "' not imported", name, "add '@import \"dll_name\" " + name + "' in your addon or script"); B(0xFF, 0x15); Rip(iat[name]); }
    void CallGlProc(int idx) { cachedRaxRva = -1; B(0xFF, 0x15); Rip(GL_PROCS_RVA + idx * 8); }
    void EmitCrc32ByteLoop() {
        B(0x31, 0xD0, 0x41, 0xB9, 8, 0, 0, 0);
        int bitL = text.Count;
        B(0xD1, 0xE8, 0x73, 0x05, 0x35); U32(0xEDB88320u);
        B(0x41, 0xFF, 0xC9); JnzRel32Back(bitL);
    }
    void EmitCheckGlProcValid(out int sk1, out int sk2) {
        B(0x48, 0x83, 0xF8, 0xFF, 0x0F, 0x84); sk1 = text.Count; U32(0);
        B(0x48, 0x3D); U32(0x10000); B(0x0F, 0x82); sk2 = text.Count; U32(0);
    }

    long ParseIntLit(string s) { s = s.Trim(); if (s.StartsWith("0x") || s.StartsWith("0X")) return Convert.ToInt64(s.Substring(2), 16); long v; if (long.TryParse(s, out v)) return v; throw RichErr(curLn, "E001", "undeclared variable or invalid int '" + s + "'", s, "declare '" + s + "' first or run: omv fix " + srcFile); }
    int ParseVk(string key) {
        key = key.Trim().Replace("\"", "").ToUpperInvariant();
        if (key == "LBUTTON") return 1; if (key == "RBUTTON") return 2;
        if (key == "UP") return 0x26; if (key == "DOWN") return 0x28; if (key == "LEFT") return 0x25; if (key == "RIGHT") return 0x27;
        if (key == "SPACE") return 0x20; if (key == "ESC") return 0x1B; if (key == "ENTER") return 0x0D;
        if (key.Length == 1) return (int)key[0]; return (int)ParseIntLit(key);
    }
    string[] SplitArgs(string s) {
        List<string> res = new List<string>(); bool inQ = false; int st = 0, depth = 0;
        for (int i = 0; i < s.Length; i++) {
            char c = s[i];
            if (c == '"' && (i == 0 || s[i - 1] != '\\')) inQ = !inQ;
            else if (!inQ) {
                if (c == '(') depth++;
                else if (c == ')') depth--;
                else if (c == ',' && depth == 0) { res.Add(s.Substring(st, i - st).Trim()); st = i + 1; }
            }
        }
        if (st < s.Length) res.Add(s.Substring(st).Trim()); return res.ToArray();
    }

    public static string AutoFixSource(string src, List<string> fixLog) {
        src = src.TrimStart('\uFEFF'); string[] raw = src.Replace("\r\n", "\n").Split('\n');
        Dictionary<string, string> typos = new Dictionary<string, string>();
        typos["emti "] = "emit "; typos["whlie "] = "while "; typos["iff "] = "if ";
        typos["gpu_initt("] = "gpu_init("; typos["gpu_presnt("] = "gpu_present(";
        typos["omvtrace_darw("] = "omvtrace_draw("; typos["gpu_rt_darw("] = "gpu_rt_draw(";
        typos["fps_sav("] = "fps_save("; typos["windw("] = "window(";
        List<string> outLines = new List<string>(); HashSet<string> declared = new HashSet<string>(new string[] { "ms", "cycles", "win_open", "fps", "last_gflops" });
        int braceDepth = 0; bool inModel = false, inRawC = false, inBlkCmt = false; int rawCDepth = 0;
        for (int i = 0; i < raw.Length; i++) {
            string line = raw[i], trim = line.Trim();
            if (inBlkCmt) { outLines.Add(line); if (trim.Contains("*/")) inBlkCmt = false; continue; }
            if (trim.StartsWith("/*")) { outLines.Add(line); if (!trim.Contains("*/")) inBlkCmt = true; continue; }
            if (inRawC) {
                outLines.Add(line);
                for (int cc = 0; cc < trim.Length; cc++) { if (trim[cc] == '{') rawCDepth++; else if (trim[cc] == '}') rawCDepth--; }
                if (rawCDepth <= 0) { inRawC = false; rawCDepth = 0; }
                continue;
            }
            if ((trim.StartsWith("c ") || trim.StartsWith("cpp ") || trim.StartsWith("asm ") || trim.StartsWith("struct ") || trim == "c{" || trim == "cpp{" || trim == "asm{") && trim.Contains("{")) {
                outLines.Add(line);
                for (int cc = 0; cc < trim.Length; cc++) { if (trim[cc] == '{') rawCDepth++; else if (trim[cc] == '}') rawCDepth--; }
                if (rawCDepth > 0) inRawC = true;
                continue;
            }
            if (trim.Length == 0 || trim.StartsWith("//")) { outLines.Add(line); continue; }
            foreach (KeyValuePair<string, string> kv in typos) {
                if (trim.StartsWith(kv.Key)) {
                    int idx = line.IndexOf(kv.Key); line = line.Substring(0, idx) + kv.Value + line.Substring(idx + kv.Key.Length);
                    trim = line.Trim(); fixLog.Add("line " + (i + 1) + ": fixed typo '" + kv.Key.Trim() + "' -> '" + kv.Value.Trim() + "'");
                }
            }
            if (trim.StartsWith("model ")) inModel = true;
            for (int c = 0; c < trim.Length; c++) { if (trim[c] == '{') braceDepth++; else if (trim[c] == '}') { braceDepth--; if (braceDepth == 0) inModel = false; } }
            string[] tps = new string[] { "unit v3x8f ", "unit v3x4 ", "unit v3 ", "v3x8f ", "v3x4 ", "v3 ", "f64 ", "i64 " };
            bool hasType = false;
            for (int ti = 0; ti < tps.Length; ti++) {
                if (trim.StartsWith(tps[ti])) { hasType = true; string rest = trim.Substring(tps[ti].Length).Trim(); int eq = rest.IndexOf('='); if (eq > 0) declared.Add(rest.Substring(0, eq).Trim()); break; }
            }
            if (!inModel && !hasType && !trim.StartsWith("#") && !trim.StartsWith("@") && !trim.StartsWith("if ") && !trim.StartsWith("while ") && !trim.StartsWith("fn ") && !trim.StartsWith("export fn ") && !trim.StartsWith("const ") && !trim.StartsWith("const_table ") && trim.IndexOf('=') > 0 && !trim.Contains("==") && !trim.Contains("!=") && !trim.Contains("<=") && !trim.Contains(">=") && !trim.Contains("+=") && !trim.Contains("-=") && !trim.Contains("*=") && !trim.Contains("/=") && !trim.Contains("%=")) {
                int eq = trim.IndexOf('='); string vn = trim.Substring(0, eq).Trim();
                if (vn.Length > 0 && !vn.Contains(" ") && !vn.Contains("(") && !vn.Contains("\"") && !trim.StartsWith("print ") && !trim.StartsWith("emit ") && !trim.StartsWith("http_") && !trim.StartsWith("gpu_") && !declared.Contains(vn)) {
                    string rhs = trim.Substring(eq + 1).Trim().TrimEnd(';'), tp = (rhs.Contains(".") && !rhs.Contains("(")) ? "f64 " : "i64 ";
                    int indent = line.Length - line.TrimStart().Length;
                    line = line.Substring(0, indent) + tp + line.TrimStart(); trim = line.Trim(); declared.Add(vn);
                    fixLog.Add("line " + (i + 1) + ": added missing declaration '" + tp.Trim() + " " + vn + "'");
                }
            }
            if (!inModel && !trim.EndsWith("{") && !trim.EndsWith("}") && !trim.EndsWith(";")) {
                if (!trim.StartsWith("if ") && !trim.StartsWith("while ") && !trim.StartsWith("fn ") && !trim.StartsWith("export fn ") && !trim.StartsWith("const ") && !trim.StartsWith("#[") && !trim.StartsWith("@") && !trim.StartsWith("loop ") && !trim.StartsWith("parallel ") && !trim.StartsWith("budget ") && !trim.StartsWith("else") && !trim.StartsWith("repeat ") && !trim.StartsWith("bench ")) {
                    line = line.TrimEnd() + ";"; fixLog.Add("line " + (i + 1) + ": added missing ';'");
                }
            }
            outLines.Add(line);
        }
        while (braceDepth > 0) { outLines.Add("}"); braceDepth--; fixLog.Add("eof: added missing '}'"); }
        return string.Join(Environment.NewLine, outLines.ToArray()) + Environment.NewLine;
    }

    string ExtractInlineCBlocks(string src) {
        src = src.TrimStart('\uFEFF').Replace("\r\n", "\n");
        StringBuilder sb = new StringBuilder();
        int i = 0, n = src.Length; bool lineStart = true;
        while (i < n) {
            bool isCpp = lineStart && (i + 3 < n && src[i] == 'c' && src[i + 1] == 'p' && src[i + 2] == 'p' && (src[i + 3] == ' ' || src[i + 3] == '\t' || src[i + 3] == '{'));
            bool isC   = lineStart && (!isCpp && i + 1 < n && src[i] == 'c' && (src[i + 1] == ' ' || src[i + 1] == '\t' || src[i + 1] == '{'));
            if (isC || isCpp) {
                int j = i + (isCpp ? 3 : 1);
                while (j < n && (src[j] == ' ' || src[j] == '\t')) j++;
                if (j < n && src[j] == '{') {
                    int depth = 1, bStart = j + 1; j++;
                    while (j < n && depth > 0) {
                        if (src[j] == '/' && j + 1 < n && src[j + 1] == '/') { while (j < n && src[j] != '\n') j++; continue; }
                        if (src[j] == '/' && j + 1 < n && src[j + 1] == '*') { j += 2; while (j + 1 < n && !(src[j] == '*' && src[j + 1] == '/')) j++; j += 2; continue; }
                        if (src[j] == '"' || src[j] == '\'') { char q = src[j++]; while (j < n && src[j] != q) { if (src[j] == '\\') j++; j++; } }
                        else if (src[j] == '{') depth++;
                        else if (src[j] == '}') depth--;
                        j++;
                    }
                    string inner = src.Substring(bStart, Math.Max(0, j - bStart - 1)).Trim();
                    if (isCpp) { int id = cppBlocks.Count; cppBlocks.Add(inner); sb.Append("@cppblock(" + id + ");"); }
                    else { int id = cBlocks.Count; cBlocks.Add(inner); sb.Append("@cblock(" + id + ");"); }
                    i = j; lineStart = true; continue;
                }
            }
            char ch = src[i];
            if (ch == '\n' || ch == ';' || ch == '}') lineStart = true;
            else if (ch != ' ' && ch != '\t' && ch != '\r') lineStart = false;
            sb.Append(ch); i++;
        }
        return sb.ToString();
    }    static bool IsSimpleIdent(string s) {
        if (string.IsNullOrEmpty(s) || !(char.IsLetter(s[0]) || s[0] == '_')) return false;
        for (int i = 1; i < s.Length; i++) if (!(char.IsLetterOrDigit(s[i]) || s[i] == '_')) return false;
        return true;
    }
    static string UnescapeStr(string s, bool crlf) {
        StringBuilder sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++) {
            if (s[i] == '\\' && i + 1 < s.Length) {
                char n = s[++i];
                if (n == 'n') sb.Append(crlf ? "\r\n" : "\n");
                else if (n == 'r') sb.Append('\r');
                else if (n == 't') sb.Append('\t');
                else if (n == '"') sb.Append('"');
                else if (n == '\\') sb.Append('\\');
                else if (n == '0') sb.Append('\0');
                else { sb.Append('\\'); sb.Append(n); }
            } else sb.Append(s[i]);
        }
        return sb.ToString();
    }
    static bool IsF64CondSide(string s) {
        if (s.Contains(".") && !s.Contains("\"")) return true;
        return s.Contains("mem_rf32(") || s.Contains("mem_rf64(") || s.Contains("sqrt(") || s.Contains("invsqrt(") ||
               s.Contains("abs(") || s.Contains("sin(") || s.Contains("cos(") || s.Contains("nn_relu(") ||
               s.Contains("nn_sigmoid(") || s.Contains("nn_tanh(") || s.Contains("min(") || s.Contains("max(") ||
               s.Contains("clamp(") || s.Contains("lerp(") || s.Contains("dot(") || s.Contains("len(");
    }
    bool LooksF64Expr(string s) {
        if (IsF64CondSide(s)) return true;
        int i = 0;
        while (i < s.Length) {
            if (char.IsLetter(s[i]) || s[i] == '_') {
                int st = i; while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '_')) i++;
                string tk = s.Substring(st, i - st);
                if (vars.ContainsKey(tk) && vars[tk].BaseType == "f64") return true;
            } else i++;
        }
        return false;
    }
    public static int FindCmpOp(string cd, out string op) {
        string[] cops = new string[] { ">=", "<=", "==", "!=", ">", "<" };
        for (int k = 0; k < cops.Length; k++) {
            string cand = cops[k]; int from = 0;
            while (from < cd.Length) {
                int ix = cd.IndexOf(cand, from);
                if (ix < 0) break;
                if (cand.Length == 1) {
                    char ch = cand[0];
                    if ((ix > 0 && cd[ix - 1] == ch) || (ix + 1 < cd.Length && cd[ix + 1] == ch)) { from = ix + 1; continue; }
                }
                if (ix > 0) { op = cand; return ix; }
                from = ix + 1;
            }
        }
        op = ""; return -1;
    }
    public static string DesugarStmt(string s) {
        s = s.Trim();
        if (s.StartsWith("print ")) return "emit " + s.Substring(6).Trim();
        if (s.EndsWith("++") && IsSimpleIdent(s.Substring(0, s.Length - 2).Trim())) {
            string v = s.Substring(0, s.Length - 2).Trim(); return v + " = " + v + " + 1";
        }
        if (s.EndsWith("--") && IsSimpleIdent(s.Substring(0, s.Length - 2).Trim())) {
            string v = s.Substring(0, s.Length - 2).Trim(); return v + " = " + v + " - 1";
        }
        string[] cops = new string[] { "+=", "-=", "*=", "/=", "%=" };
        for (int ci = 0; ci < cops.Length; ci++) {
            int idx = -1; bool inQ = false;
            for (int k = 0; k < s.Length - 1; k++) {
                if (s[k] == '"' && (k == 0 || s[k - 1] != '\\')) inQ = !inQ;
                else if (!inQ && s[k] == cops[ci][0] && s[k + 1] == '=') { idx = k; break; }
            }
            if (idx > 0) {
                string lhs = s.Substring(0, idx).Trim();
                if (!IsSimpleIdent(lhs)) continue;
                string rhs = s.Substring(idx + 2).Trim();
                string op = cops[ci].Substring(0, 1);
                bool hasOp = rhs.IndexOfAny(new char[] { '+', '-', '*', '/', '%', '&', '|', '^', '<', '>' }) >= 0;
                return lhs + " = " + lhs + " " + op + " " + (hasOp ? ("(" + rhs + ")") : rhs);
            }
        }
        return s;
    }
    void PreprocessLines(string source, List<string> lines, List<int> lineNums) {
        source = ExtractInlineCBlocks(source);
        source = source.TrimStart('\uFEFF'); string[] raw = source.Split('\n');
        for (int i = 0; i < raw.Length; i++) {
            string l = raw[i].Replace("\r", ""); int cmt = -1; bool inQ = false;
            for (int c = 0; c < l.Length - 1; c++) { if (l[c] == '"' && (c == 0 || l[c - 1] != '\\')) inQ = !inQ; else if (!inQ && l[c] == '/' && l[c + 1] == '/') { cmt = c; break; } }
            if (cmt >= 0) l = l.Substring(0, cmt);
            StringBuilder cur = new StringBuilder(); inQ = false;
            for (int c = 0; c < l.Length; c++) {
                char ch = l[c];
                if (ch == '"' && (c == 0 || l[c - 1] != '\\')) { inQ = !inQ; cur.Append(ch); }
                else if (!inQ && ch == '{') { cur.Append('{'); string s = cur.ToString().Trim(); if (s.Length > 0) { lines.Add(s); lineNums.Add(i + 1); } cur.Length = 0; }
                else if (!inQ && ch == '}') { string s = cur.ToString().Trim(); if (s.Length > 0) { lines.Add(s); lineNums.Add(i + 1); } lines.Add("}"); lineNums.Add(i + 1); cur.Length = 0; }
                else if (!inQ && ch == ';') { string s = cur.ToString().Trim(); if (s.Length > 0) { lines.Add(s); lineNums.Add(i + 1); } cur.Length = 0; }
                else cur.Append(ch);
            }
            string tail = cur.ToString().Trim(); if (tail.Length > 0) { lines.Add(tail); lineNums.Add(i + 1); }
        }
    }

    long ResolveModelVal(ModelDef m, string tok) { tok = tok.Trim(); if (m.Props.ContainsKey(tok)) return m.Props[tok]; return ParseIntLit(tok); }
    void ParseModelsAndPragmas(List<string> lines, List<int> lineNums, List<string> outLines, List<int> outNums, Dictionary<string, string> natDict) {
        for (int i = 0; i < lines.Count; i++) {
            
            
            string l = lines[i];
            if (l.StartsWith("@bss_size ")) {
                customBssSize = (int)ParseIntLit(l.Substring(10));
                notes.Add(srcFile + ":" + lineNums[i] + ": note: dynamic BSS size = " + customBssSize + " bytes");
            } else if (l.StartsWith("@import ")) {
                string[] parts = l.Substring(8).Trim().Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2) {
                    string dName = parts[0].Trim('"');
                    List<string> fNames = new List<string>();
                    for (int pi = 1; pi < parts.Length; pi++) fNames.Add(parts[pi].Trim());
                    customDlls.Add(new DllImportSpec(dName, fNames.ToArray()));
                    notes.Add(srcFile + ":" + lineNums[i] + ": note: addon imported " + dName + " (" + string.Join(", ", fNames.ToArray()) + ")");
                }
            } else if (l.StartsWith("@") && !l.StartsWith("@cblock(") && !l.StartsWith("@cppblock(")) { notes.Add(srcFile + ":" + lineNums[i] + ": attribute: " + l); }
            else if (l.StartsWith("#native ")) {
                string rest = l.Substring(8).Trim(); int eq = rest.IndexOf('=');
                if (eq > 0) {
                    string k = rest.Substring(0, eq).Trim().ToLowerInvariant(), v = rest.Substring(eq + 1).Trim();
                    if (natDict.ContainsKey(k)) { natDict[k] = v; notes.Add(srcFile + ":" + lineNums[i] + ": note: inline native override '" + k + "=" + v + "'"); }
                }
            } else if (l.StartsWith("model ")) {
                string name = l.Substring(6).Replace("{", "").Trim(); ModelDef m = new ModelDef(); m.Name = name; i++;
                while (i < lines.Count && lines[i] != "}") {
                    string ml = lines[i].Trim();
                    if (ml.StartsWith("layer ")) {
                        string spec = ml.Substring(6).Trim(); int op = spec.IndexOf('('), cp = spec.LastIndexOf(')');
                        if (op < 0 || cp <= op) throw new Exception(srcFile + ":" + lineNums[i] + ": error: invalid layer syntax '" + ml + "'");
                        string kind = spec.Substring(0, op).Trim();
                        string[] ps = SplitArgs(spec.Substring(op + 1, cp - op - 1));
                        m.Layers.Add(new ModelLayer(kind, ps[0], ps.Length > 1 ? ps[1] : ""));
                    } else if (ml.IndexOf('=') > 0) { int eq = ml.IndexOf('='); m.Props[ml.Substring(0, eq).Trim()] = ParseIntLit(ml.Substring(eq + 1)); }
                    i++;
                }
                if (i >= lines.Count) throw new Exception(srcFile + ": error: unclosed model block '" + name + "'");
                long layersMul = m.Props.ContainsKey("layers") ? m.Props["layers"] : 1; long total = 0;
                for (int li = 0; li < m.Layers.Count; li++) {
                    ModelLayer lay = m.Layers[li]; long a = ResolveModelVal(m, lay.Arg1);
                    long b = lay.Arg2.Length > 0 ? ResolveModelVal(m, lay.Arg2) : a;
                    if (lay.Kind == "embedding") total += a * b; else if (lay.Kind == "linear") total += a * b + b;
                    else if (lay.Kind == "attention") total += (4 * a * a + 4 * a) * layersMul;
                    else if (lay.Kind == "ffn") total += (2 * a * b + a + b) * layersMul;
                }
                m.TotalParams = total; models[name] = m;
                notes.Add(srcFile + ":" + lineNums[i] + ": note: model '" + name + "' parsed (" + total + " params)");
            } else { outLines.Add(l); outNums.Add(lineNums[i]); }
        }
    }

    string ToPascal(string s) {
        StringBuilder sb = new StringBuilder(); bool cap = true;
        for (int i = 0; i < s.Length; i++) { if (s[i] == '_') { cap = true; continue; } sb.Append(cap ? char.ToUpperInvariant(s[i]) : s[i]); cap = false; }
        return sb.ToString();
    }
    string EmitPyTorch() {
        StringBuilder sb = new StringBuilder();
        sb.AppendLine("");
        sb.AppendLine("import torch"); sb.AppendLine("import torch.nn as nn"); sb.AppendLine();
        sb.AppendLine("class RMSNorm(nn.Module):");
        sb.AppendLine("    def __init__(self, dim, eps=1e-6):");
        sb.AppendLine("        super().__init__()");
        sb.AppendLine("        self.weight = nn.Parameter(torch.ones(dim))");
        sb.AppendLine("        self.eps = eps");
        sb.AppendLine("    def forward(self, x):");
        sb.AppendLine("        return x * torch.rsqrt(x.pow(2).mean(-1, keepdim=True) + self.eps) * self.weight\n");
        foreach (KeyValuePair<string, ModelDef> kv in models) {
            ModelDef m = kv.Value; string cls = ToPascal(m.Name);
            long vocab = m.Props.ContainsKey("vocab") ? m.Props["vocab"] : 10000, dim = m.Props.ContainsKey("dim") ? m.Props["dim"] : 128;
            long heads = m.Props.ContainsKey("heads") ? m.Props["heads"] : 4, nlay = m.Props.ContainsKey("layers") ? m.Props["layers"] : 1;
            sb.AppendLine("class " + cls + "(nn.Module):");
            sb.AppendLine("    def __init__(self, vocab_size=" + vocab + ", dimension=" + dim + ", num_heads=" + heads + ", layers=" + nlay + "):");
            sb.AppendLine("        super().__init__()");
            foreach (ModelLayer lay in m.Layers) {
                if (lay.Kind == "embedding") sb.AppendLine("        self.embedding = nn.Embedding(vocab_size, dimension)");
                else if (lay.Kind == "attention") sb.AppendLine("        self.attention = nn.MultiheadAttention(dimension, num_heads=num_heads, batch_first=True)");
                else if (lay.Kind == "ffn") { long hid = ResolveModelVal(m, lay.Arg2); sb.AppendLine("        self.ffn = nn.Sequential(nn.Linear(dimension, " + hid + "), nn.GELU(), nn.Linear(" + hid + ", dimension))"); }
                else if (lay.Kind == "linear") sb.AppendLine("        self.output = nn.Linear(dimension, vocab_size)");
            }
            sb.AppendLine(); sb.AppendLine("    def forward(self, tokens):");
            sb.AppendLine("        x = self.embedding(tokens)");
            foreach (ModelLayer lay in m.Layers) {
                if (lay.Kind == "attention") sb.AppendLine("        attended, _ = self.attention(x, x, x); x = x + attended");
                else if (lay.Kind == "ffn") sb.AppendLine("        x = x + self.ffn(x)");
                else if (lay.Kind == "linear") sb.AppendLine("        x = self.output(x)");
            }
            sb.AppendLine("        return x"); sb.AppendLine();
            sb.AppendLine("if __name__ == '__main__':");
            sb.AppendLine("    m = " + cls + "()");
            sb.AppendLine("    print('" + cls + " params:', sum(p.numel() for p in m.parameters()))");
        }
        return sb.ToString();
    }
    string EmitCHeader() {
        StringBuilder sb = new StringBuilder();
        sb.AppendLine("#pragma once\n#include <stdint.h>\n#include <stddef.h>");
        sb.AppendLine("typedef struct { uint8_t *base; size_t cap, used; } omv_arena_t;");
        sb.AppendLine("typedef struct { uint32_t hash; uint32_t pad; int64_t val; uint64_t rdtsc; } omv_event_t;");
        sb.AppendLine("static inline void *omv_arena_alloc(omv_arena_t *a, size_t n) { n=(n+63u)&~63u; if(a->used+n>a->cap) return NULL; void *p=a->base+a->used; a->used+=n; return p; }");
        sb.AppendLine("static inline void omv_arena_reset(omv_arena_t *a) { a->used = 0; }");
        sb.AppendLine("static inline void omv_omc_crypt(uint8_t *b, size_t n, uint64_t k) { for(size_t i=0;i<n;i++) b[i]^=(uint8_t)((k>>((i&7)*8))&0xFFu); }");
        sb.AppendLine("static inline uint32_t omv_crc32(const uint8_t *d, size_t n) { uint32_t c=0xFFFFFFFFu; for(size_t i=0;i<n;i++){ c^=d[i]; for(int k=0;k<8;k++) c=(c&1)?((c>>1)^0xEDB88320u):(c>>1); } return ~c; }");
        foreach (KeyValuePair<string, ModelDef> kv in models) {
            ModelDef m = kv.Value;
            long v=m.Props.ContainsKey("vocab")?m.Props["vocab"]:0, d=m.Props.ContainsKey("dim")?m.Props["dim"]:0, h=m.Props.ContainsKey("heads")?m.Props["heads"]:0, l=m.Props.ContainsKey("layers")?m.Props["layers"]:0;
            sb.AppendLine("typedef struct { int vocab, dim, heads, layers; } omv_" + m.Name + "_t;");
            sb.AppendLine("#define OMV_" + m.Name.ToUpperInvariant() + "_INIT { " + v + ", " + d + ", " + h + ", " + l + " }");
        }
        return sb.ToString();
    }
    string TranslateCLike(List<string> oLines, bool isCpp) {
        StringBuilder hdr = new StringBuilder(), fns = new StringBuilder(), body = new StringBuilder();
        HashSet<string> globals = new HashSet<string>();
        bool inFn = false; int fnDepth = 0;
        hdr.AppendLine(isCpp ? "#include <iostream>\n#include <cstdint>\n#include <cmath>\n#include <vector>" : "#include <stdio.h>\n#include <stdlib.h>\n#include <stdint.h>\n#include <math.h>");
        hdr.AppendLine("static uint8_t omv_ram[2097152]; static size_t omv_ap = 0;");
        hdr.AppendLine("static inline int64_t arena_alloc(int64_t n){ n=(n+63)&~63LL; int64_t p=(int64_t)(omv_ram+omv_ap); omv_ap+=(size_t)n; return p; }");
        hdr.AppendLine("static inline double clamp(double x,double lo,double hi){ return x<lo?lo:(x>hi?hi:x); }");
        hdr.AppendLine("static inline double lerp(double a,double b,double t){ return a+(b-a)*t; }");
        hdr.AppendLine("static inline double invsqrt(double x){ return 1.0/sqrt(x); }");
        hdr.AppendLine("static inline void mem_w16(int64_t a,int64_t v){ *(int16_t*)(uintptr_t)a=(int16_t)v; }");
        hdr.AppendLine("static inline int64_t mem_r16(int64_t a){ return *(int16_t*)(uintptr_t)a; }");
        hdr.AppendLine("static inline void gemm_f32(int64_t A,int64_t B,int64_t C,int64_t M,int64_t N,int64_t K){ const float*a=(const float*)(uintptr_t)A,*b=(const float*)(uintptr_t)B; float*c=(float*)(uintptr_t)C; for(int64_t i=0;i<M;i++){ for(int64_t j=0;j<N;j++) c[i*N+j]=0.0f; for(int64_t k=0;k<K;k++){ float v=a[i*K+k]; for(int64_t j=0;j<N;j++) c[i*N+j]+=v*b[k*N+j]; } } }");
        hdr.AppendLine("static inline void rmsnorm_f32(int64_t X,int64_t W,int64_t O,int64_t n){ const float*x=(const float*)(uintptr_t)X,*w=(const float*)(uintptr_t)W; float*o=(float*)(uintptr_t)O; if(!x||!w||!o||n<=0)return; double s=0; for(int64_t i=0;i<n;i++)s+=(double)x[i]*x[i]; double inv=1.0/sqrt(s/n+1e-6); for(int64_t i=0;i<n;i++)o[i]=(float)(x[i]*inv*w[i]); }");
        hdr.AppendLine("static inline void softmax_f32(int64_t X,int64_t O,int64_t n){ const float*x=(const float*)(uintptr_t)X; float*o=(float*)(uintptr_t)O; if(!x||!o||n<=0)return; double m=x[0],s=0; for(int64_t i=1;i<n;i++)if(x[i]>m)m=x[i]; for(int64_t i=0;i<n;i++){ double e=exp((double)x[i]-m); o[i]=(float)e; s+=e; } for(int64_t i=0;i<n;i++)o[i]=(float)(o[i]/s); }");
        hdr.AppendLine("static inline void silu_f32(int64_t X,int64_t O,int64_t n){ const float*x=(const float*)(uintptr_t)X; float*o=(float*)(uintptr_t)O; if(!x||!o||n<=0)return; for(int64_t i=0;i<n;i++){ double v=x[i]; o[i]=(float)(v/(1.0+exp(-v))); } }");
        hdr.AppendLine("static inline void gemm_i8_f32(int64_t A,int64_t B,int64_t S,int64_t C,int64_t M,int64_t N,int64_t K){ const float*a=(const float*)(uintptr_t)A,*sc=(const float*)(uintptr_t)S; const int8_t*b=(const int8_t*)(uintptr_t)B; float*c=(float*)(uintptr_t)C; if(!a||!b||!sc||!c||M<=0||N<=0||K<=0)return; for(int64_t i=0;i<M;i++){ for(int64_t j=0;j<N;j++)c[i*N+j]=0.0f; for(int64_t k=0;k<K;k++){ float v=a[i*K+k]; for(int64_t j=0;j<N;j++)c[i*N+j]+=v*(float)b[k*N+j]*sc[j]; } } }");
        hdr.AppendLine("static inline void omv_crypt(uint8_t* p,size_t n,uint64_t k){ for(size_t i=0;i<n;i++) p[i]^=(uint8_t)((k>>((i&7)*8))&0xFF); }");
        hdr.AppendLine(isCpp ? "static void omv_on_event(const char* name,int64_t val){ std::cout<<\"[event] \"<<name<<\"=\"<<val<<\"\\n\"; }" : "static void omv_on_event(const char* name,int64_t val){ printf(\"[event] %s=%lld\\n\",name,(long long)val); }");
        for (int i = 0; i < oLines.Count; i++) {
            string l = DesugarStmt(oLines[i].Trim());
            StringBuilder dst = inFn ? fns : body;
            if (l.StartsWith("fn ") || l.StartsWith("export fn ")) { string fnHdr = (l.StartsWith("export fn ") ? l.Substring(10) : l.Substring(3)).Replace("{","").Trim(); int op = fnHdr.IndexOf("("), cp = fnHdr.LastIndexOf(")"); string nm = (op > 0 ? fnHdr.Substring(0, op) : fnHdr).Trim(); string pRaw = (op > 0 && cp > op + 1) ? fnHdr.Substring(op + 1, cp - op - 1).Trim() : ""; string cParams = "void"; if (pRaw.Length > 0) { string[] pArr = SplitArgs(pRaw); List<string> cpl = new List<string>(); for (int pi = 0; pi < pArr.Length; pi++) cpl.Add("int64_t " + pArr[pi].Trim()); cParams = string.Join(", ", cpl.ToArray()); } fns.AppendLine("static int64_t " + nm + "(" + cParams + ") {"); inFn = true; fnDepth = 1; continue; }
            if (inFn) {
                if (l.EndsWith("{")) fnDepth++; else if (l == "}") { fnDepth--; if (fnDepth == 0) { fns.AppendLine("}"); inFn = false; continue; } }
            }
            if (l.StartsWith("@cblock(")) { int id = int.Parse(l.Substring(8, l.Length - 9)); dst.AppendLine("    " + cBlocks[id]); continue; }
            if (l.StartsWith("@cppblock(")) { if (isCpp) { int id = int.Parse(l.Substring(10, l.Length - 11)); dst.AppendLine("    " + cppBlocks[id]); } continue; }
            if (l.StartsWith("c_event(")) { string[] ps = SplitArgs(l.Substring(8, l.Length - 9)); dst.AppendLine("    omv_on_event(" + ps[0] + ", (int64_t)(" + ps[1] + "));"); continue; }
            if (l.StartsWith("call ")) { dst.AppendLine("    " + l.Substring(5).Replace("(","").Replace(")","").Trim() + "();"); continue; }
            if (l.StartsWith("window(") || l.StartsWith("gpu_") || l.StartsWith("omvtrace_") || l.StartsWith("fps_") || l.StartsWith("audio_") || l.StartsWith("http_") || l.StartsWith("mega_") || l.StartsWith("sleep(") || l.StartsWith("ai_bench(") || l.StartsWith("ram_") || l.StartsWith("omc_") || l.StartsWith("disk_") || l.StartsWith("ws_") || l.StartsWith("tcp_") || l.StartsWith("env_") || l.StartsWith("file_")) continue;
            if (l == "arena_init()" || l == "arena_reset()") { dst.AppendLine("    omv_ap = 0;"); continue; }
            if (l.StartsWith("emit ")) { string a = l.Substring(5).Trim(); dst.AppendLine(isCpp ? "    std::cout << " + a + " << '\\n';" : (a.StartsWith("\"") ? "    printf(\"%s\", " + a + ");" : "    printf(\"%g\\n\", (double)" + a + ");")); continue; }
            if (!inFn && (l.StartsWith("i64 ") || l.StartsWith("f64 "))) {
                string tp = l.StartsWith("i64 ") ? "int64_t" : "double"; string rest = l.Substring(4).Trim(); int eq = rest.IndexOf('=');
                if (eq > 0) { string vn = rest.Substring(0, eq).Trim(); if (globals.Add(vn)) hdr.AppendLine("static " + tp + " " + vn + " = 0;"); dst.AppendLine("    " + rest + ";"); continue; }
            }
            if (l.StartsWith("i64 ")) l = "int64_t " + l.Substring(4);
            else if (l.StartsWith("f64 ")) l = "double " + l.Substring(4);
            else if (l.StartsWith("while ")) l = "while (" + l.Substring(6).Replace("{","").Trim() + ") {";
            else if (l.StartsWith("if ")) l = "if (" + l.Substring(3).Replace("{","").Trim() + ") {";
            dst.AppendLine((l == "}" || l.EndsWith("{")) ? ("    " + l) : ("    " + l + ";"));
        }
        return hdr.ToString() + fns.ToString() + "int main(void) {\n" + body.ToString() + "    return 0;\n}\n";
    }
    string EmitCpp17(List<string> oLines) { return TranslateCLike(oLines, true); }
    string EmitRust(List<string> oLines) {
        StringBuilder sb = new StringBuilder();
        sb.AppendLine("");
        sb.AppendLine("fn omv_on_event(name: &str, val: i64) { println!(\"[Rust Bridge] {} = {}\", name, val); }");
        sb.AppendLine("fn main() {");
        for (int i = 0; i < oLines.Count; i++) {
            string l = oLines[i].Trim();
            if (l.StartsWith("c_event(")) { string[] ps = SplitArgs(l.Substring(8, l.Length - 9)); sb.AppendLine("    omv_on_event(" + ps[0] + ", (" + ps[1] + ") as i64);"); continue; }
            if (l.StartsWith("emit ")) { string a = l.Substring(5).Trim(); sb.AppendLine(a.StartsWith("\"") ? "    print!(\"{}\", " + a + ");" : "    println!(\"{}\", " + a + ");"); continue; }
            if (l.StartsWith("i64 ")) sb.AppendLine("    let mut " + l.Substring(4).Replace("=", ": i64 =") + ";");
            else if (l.StartsWith("f64 ")) sb.AppendLine("    let mut " + l.Substring(4).Replace("=", ": f64 =") + ";");
            else if (l.StartsWith("while ")) sb.AppendLine("    while " + l.Substring(6).Replace("{", "").Trim() + " {");
            else if (l.StartsWith("if ")) sb.AppendLine("    if " + l.Substring(3).Replace("{", "").Trim() + " {");
            else if (l == "}" || l.EndsWith("{")) sb.AppendLine("    " + l);
        }
        sb.AppendLine("}");
        return sb.ToString();
    }
    string EmitJavaScript(List<string> oLines) {
        StringBuilder sb = new StringBuilder();
        sb.AppendLine("");
        sb.AppendLine("function omv_on_event(name, val) { console.log('[JS Bridge]', name, val); }");
        for (int i = 0; i < oLines.Count; i++) {
            string l = oLines[i].Trim();
            if (l.StartsWith("c_event(")) { string[] ps = SplitArgs(l.Substring(8, l.Length - 9)); sb.AppendLine("omv_on_event(" + ps[0] + ", " + ps[1] + ");"); continue; }
            if (l.StartsWith("emit ")) { sb.AppendLine("console.log(" + l.Substring(5).Trim() + ");"); continue; }
            if (l.StartsWith("i64 ") || l.StartsWith("f64 ")) sb.AppendLine("let " + l.Substring(4) + ";");
            else if (l.StartsWith("while ")) sb.AppendLine("while (" + l.Substring(6).Replace("{", "").Trim() + ") {");
            else if (l.StartsWith("if ")) sb.AppendLine("if (" + l.Substring(3).Replace("{", "").Trim() + ") {");
            else if (l == "}" || l.EndsWith("{")) sb.AppendLine(l);
        }
        return sb.ToString();
    }
    static uint SoftCrc32(byte[] data, int off, int len) {
        uint crc = 0xFFFFFFFFu;
        for (int i = 0; i < len; i++) {
            crc ^= data[off + i];
            for (int b = 0; b < 8; b++) crc = ((crc & 1) != 0) ? ((crc >> 1) ^ 0xEDB88320u) : (crc >> 1);
        }
        return ~crc;
    }
    static int EncodeFileToWav(string inPath, string outWav) {
        byte[] raw = File.ReadAllBytes(inPath);
        uint crc = SoftCrc32(raw, 0, raw.Length);
        byte[] pkt = new byte[12 + raw.Length];
        pkt[0]=(byte)'O'; pkt[1]=(byte)'M'; pkt[2]=(byte)'V'; pkt[3]=(byte)'A';
        BitConverter.GetBytes((uint)raw.Length).CopyTo(pkt, 4);
        Array.Copy(raw, 0, pkt, 8, raw.Length);
        BitConverter.GetBytes(crc).CopyTo(pkt, 8 + raw.Length);
        int spb = 44, nSamples = pkt.Length * 8 * spb;
        byte[] wav = new byte[44 + nSamples * 2];
        Encoding.ASCII.GetBytes("RIFF").CopyTo(wav, 0); BitConverter.GetBytes((uint)(36 + nSamples * 2)).CopyTo(wav, 4);
        Encoding.ASCII.GetBytes("WAVEfmt ").CopyTo(wav, 8); BitConverter.GetBytes((uint)16).CopyTo(wav, 16);
        BitConverter.GetBytes((ushort)1).CopyTo(wav, 20); BitConverter.GetBytes((ushort)1).CopyTo(wav, 22);
        BitConverter.GetBytes((uint)44100).CopyTo(wav, 24); BitConverter.GetBytes((uint)88200).CopyTo(wav, 28);
        BitConverter.GetBytes((ushort)2).CopyTo(wav, 32); BitConverter.GetBytes((ushort)16).CopyTo(wav, 34);
        Encoding.ASCII.GetBytes("data").CopyTo(wav, 36); BitConverter.GetBytes((uint)(nSamples * 2)).CopyTo(wav, 40);
        int wi = 44;
        for (int bi = 0; bi < pkt.Length; bi++) {
            for (int bit = 0; bit < 8; bit++) {
                int cyc = ((pkt[bi] >> bit) & 1) + 1;
                for (int k = 0; k < spb; k++) {
                    short s = (short)(Math.Sin(2.0 * Math.PI * cyc * k / spb) * 16000.0);
                    wav[wi++] = (byte)(s & 0xFF); wav[wi++] = (byte)((s >> 8) & 0xFF);
                }
            }
        }
        File.WriteAllBytes(outWav, wav);
        Console.WriteLine("ompivec: encoded " + inPath + " (" + raw.Length + "B, CRC32=0x" + crc.ToString("X8") + ") -> " + outWav + " (" + (nSamples / 44100.0).ToString("F2", CultureInfo.InvariantCulture) + "s WAV audio)");
        return 0;
    }
    static int DecodeWavToFile(string inWav, string outPath) {
        byte[] wav = File.ReadAllBytes(inWav);
        if (wav.Length < 44 + 12 * 8 * 44) { Console.Error.WriteLine("Invalid OMVA audio file"); return 1; }
        int spb = 44, nBits = (wav.Length - 44) / (2 * spb);
        byte[] pkt = new byte[nBits / 8];
        for (int bi = 0; bi < pkt.Length; bi++) {
            byte bval = 0;
            for (int bit = 0; bit < 8; bit++) {
                int baseIdx = 44 + (bi * 8 + bit) * spb * 2;
                double s1 = 0, c1 = 0, s2 = 0, c2 = 0;
                for (int k = 0; k < spb; k++) {
                    short smp = BitConverter.ToInt16(wav, baseIdx + k * 2);
                    double a1 = 2.0 * Math.PI * 1.0 * k / spb, a2 = 2.0 * Math.PI * 2.0 * k / spb;
                    s1 += smp * Math.Sin(a1); c1 += smp * Math.Cos(a1);
                    s2 += smp * Math.Sin(a2); c2 += smp * Math.Cos(a2);
                }
                if ((s2 * s2 + c2 * c2) > (s1 * s1 + c1 * c1)) bval |= (byte)(1 << bit);
            }
            pkt[bi] = bval;
        }
        if (Encoding.ASCII.GetString(pkt, 0, 4) != "OMVA") { Console.Error.WriteLine("Audio stream missing OMVA header"); return 1; }
        int len = (int)BitConverter.ToUInt32(pkt, 4);
        uint expectedCrc = BitConverter.ToUInt32(pkt, 8 + len);
        uint actualCrc = SoftCrc32(pkt, 8, len);
        if (expectedCrc != actualCrc) { Console.Error.WriteLine("Audio CRC32 mismatch!"); return 1; }
        byte[] outData = new byte[len]; Array.Copy(pkt, 8, outData, 0, len);
        File.WriteAllBytes(outPath, outData);
        Console.WriteLine("ompivec: decoded " + inWav + " -> " + outPath + " (" + len + "B, CRC32=0x" + actualCrc.ToString("X8") + " OK)");
        return 0;
    }
    string EmitC99(List<string> oLines) { return TranslateCLike(oLines, false); }
    static void InspectBinary(string path) {
        byte[] d = File.ReadAllBytes(path);
        if (d.Length >= 4 && Encoding.ASCII.GetString(d, 0, 4) == "OMCV") {
            Console.WriteLine("OMCV v" + BitConverter.ToUInt32(d, 4) + ((BitConverter.ToUInt32(d, 8) & 0x10) != 0 ? " [ENCRYPTED]" : "") + ": " + path + " (" + d.Length + " B) CRC32=0x" + (d.Length>=44?BitConverter.ToUInt32(d,40).ToString("X8"):"0"));
            Console.WriteLine("  Cover Art:  offset=" + BitConverter.ToUInt32(d, 12) + " size=" + BitConverter.ToUInt32(d, 16) + " bytes (16x16 RGBA)");
            uint orig = BitConverter.ToUInt32(d, 20), comp = BitConverter.ToUInt32(d, 28);
            Console.WriteLine("  OMLZ GPU:   orig=" + orig + "B -> compressed=" + comp + "B (" + (comp * 100 / Math.Max(1U, orig)) + "%)");
            Console.WriteLine("  AI Tensors: offset=" + BitConverter.ToUInt32(d, 32) + " (64B aligned) size=" + BitConverter.ToUInt32(d, 36) + " bytes");
        } else if (d.Length >= 0x150 && d[0] == 'M' && d[1] == 'Z') {
            int pe = BitConverter.ToInt32(d, 0x3C);
            ushort nsec = BitConverter.ToUInt16(d, pe + 6), sub = BitConverter.ToUInt16(d, pe + 0x5C);
            uint ep = BitConverter.ToUInt32(d, pe + 0x28), imgSz = BitConverter.ToUInt32(d, pe + 0x50);
            Console.WriteLine("PE64 Windows Binary: " + path + " (" + d.Length + " bytes)");
            Console.WriteLine("  Subsystem: " + (sub == 2 ? "GUI" : "Console") + " | EntryRVA: 0x" + ep.ToString("X") + " | ImageSize: 0x" + imgSz.ToString("X"));
            int secOff = pe + 0x108;
            for (int i = 0; i < nsec; i++) {
                string nm = Encoding.ASCII.GetString(d, secOff + i * 40, 8).TrimEnd('\0');
                uint vs = BitConverter.ToUInt32(d, secOff + i * 40 + 8), va = BitConverter.ToUInt32(d, secOff + i * 40 + 12), rs = BitConverter.ToUInt32(d, secOff + i * 40 + 16);
                Console.WriteLine("  Section {0,-8} VA=0x{1:X6} VSize=0x{2:X6} Raw={3}B", nm, va, vs, rs);
            }
            bool hasAvx = false, hasCrc = false, hasRd = false;
            int tRaw = (nsec > 0) ? (int)BitConverter.ToUInt32(d, secOff + 20) : 0x400; int tSz = (nsec > 0) ? (int)BitConverter.ToUInt32(d, secOff + 16) : 0xA000; for (int i = tRaw; i < Math.Min(d.Length - 4, tRaw + tSz); i++) {
                if (d[i] == 0xC5 || d[i] == 0xC4) hasAvx = true;
                if (d[i] == 0xF2 && (d[i+1] == 0x48 || d[i+1] == 0x0F) && d[i+2] == 0x0F) hasCrc = true;
                if (d[i] == 0x48 && d[i+1] == 0x0F && d[i+2] == 0xC7 && d[i+3] == 0xF0) hasRd = true;
            }
            Console.WriteLine("  ISA Audit: AVX2/FMA=" + hasAvx + " | SSE4.2_CRC32=" + hasCrc + " | HW_RDRAND=" + hasRd);
        } else if (d.Length >= 64 && d[0] == 0x7F && d[1] == 'E' && d[2] == 'L' && d[3] == 'F') {
            ulong ep = BitConverter.ToUInt64(d, 24);
            Console.WriteLine("ELF64 Linux Binary: " + path + " (" + d.Length + " bytes, Entry=0x" + ep.ToString("X") + ", x86-64 static no-libc)");
        } else Console.WriteLine("Unknown format: " + path);
    }
    static int RunEmulate(string source, string name) {
        OmpivecCompiler ec = new OmpivecCompiler(); ec.srcFile = name;
        List<string> rL = new List<string>(), oL = new List<string>(); List<int> rN = new List<int>(), oN = new List<int>();
        ec.PreprocessLines(source, rL, rN); ec.ParseModelsAndPragmas(rL, rN, oL, oN, NativeConfig.LoadDict());
        Dictionary<string, double> ev = new Dictionary<string, double>();
        long steps = 0, arena = 0; int pc = 0;
        Stack<int> loopPc = new Stack<int>();
        Func<string, double> gv = delegate(string t) {
            t = t.Trim(); double d; if (ev.ContainsKey(t)) return ev[t];
            if (t.StartsWith("0x") || t.StartsWith("0X")) return (double)Convert.ToInt64(t.Substring(2), 16);
            return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? d : 0.0;
        };
        Func<string, double> evalE = delegate(string ex) {
            ex = ex.Trim();
            if (ex.StartsWith("sqrt(")) return Math.Sqrt(gv(ex.Substring(5, ex.Length - 6)));
            if (ex.StartsWith("sin(")) return Math.Sin(gv(ex.Substring(4, ex.Length - 5)));
            if (ex.StartsWith("cos(")) return Math.Cos(gv(ex.Substring(4, ex.Length - 5)));
            if (ex.StartsWith("abs(")) return Math.Abs(gv(ex.Substring(4, ex.Length - 5)));
            if (ex.StartsWith("invsqrt(")) return 1.0 / Math.Sqrt(gv(ex.Substring(8, ex.Length - 9)));
            if (ex.StartsWith("arena_alloc(")) { long sz = (long)gv(ex.Substring(12, ex.Length - 13)); sz = (sz + 63) & ~63L; long p = arena; arena += sz; ev["arena_used"] = arena; return p; }
            string[] ops = new string[] { "+", "-", "*", "/", "%" };
            foreach (string op in ops) { int ix = ex.IndexOf(op); if (ix > 0) { double a = gv(ex.Substring(0, ix)), b = gv(ex.Substring(ix + 1)); return op=="+"?a+b:op=="-"?a-b:op=="*"?a*b:op=="/"?(b!=0?a/b:0):(b!=0?(long)a%(long)b:0); } }
            return gv(ex);
        };
        while (pc < oL.Count && steps < 2000000) {
            string l = oL[pc].Trim(); steps++;
            if (l == "arena_init()" || l == "arena_reset()") { arena = 0; ev["arena_used"] = 0; pc++; continue; }
            if (l.StartsWith("emit ")) { string a = l.Substring(5).Trim(); if (a.StartsWith("\"")) Console.Write(a.Trim('"')); else Console.WriteLine(gv(a)); pc++; continue; }
            if (l.StartsWith("while ")) { loopPc.Push(pc); string cd = l.Substring(6).Replace("{", "").Trim(); string[] ops = new string[]{">=","<=","==","!=",">","<"}; bool ok = false; foreach (string op in ops){ int ix=cd.IndexOf(op); if(ix>0){ double a=gv(cd.Substring(0,ix)), b=gv(cd.Substring(ix+op.Length)); ok=op==">="?a>=b:op=="<="?a<=b:op=="=="?a==b:op=="!="?a!=b:op==">"?a>b:a<b; break; } } if (!ok) { loopPc.Pop(); int dp=1; while(dp>0 && ++pc<oL.Count){ if(oL[pc].EndsWith("{")) dp++; else if(oL[pc]=="}") dp--; } } pc++; continue; }
            if (l == "}") { if (loopPc.Count > 0) pc = loopPc.Pop(); else pc++; continue; }
            if (l.StartsWith("i64 ") || l.StartsWith("f64 ")) l = l.Substring(4).Trim();
            int eq = l.IndexOf('=');
            if (eq > 0 && !l.StartsWith("if ")) { ev[l.Substring(0, eq).Trim()] = evalE(l.Substring(eq + 1)); }
            pc++;
        }
        Console.WriteLine("\n[emulate] " + name + " finished in " + steps + " VM steps (arena_used=" + arena + "B)");
        return 0;
    }

    bool IsWholeCall(string expr, string prefix) {
        if (!expr.StartsWith(prefix)) return false;
        int op = prefix.Length - 1, d = 0; bool inQ = false;
        for (int i = op; i < expr.Length; i++) {
            if (expr[i] == '"' && (i == 0 || expr[i - 1] != '\\')) inQ = !inQ;
            else if (!inQ) { if (expr[i] == '(') d++; else if (expr[i] == ')') { d--; if (d == 0) return i == expr.Length - 1; } }
        }
        return false;
    }
    void SkipWs(string s,ref int p){while(p<s.Length&&(s[p]==' '||s[p]=='\t'))p++;}
    void EmitFnCall(string name, string argRaw) {
        string[] cas = (argRaw != null && argRaw.Trim().Length > 0) ? SplitArgs(argRaw) : new string[0];
        List<int> prvas = fnParamRvas.ContainsKey(name) ? fnParamRvas[name] : new List<int>();
        int m = prvas.Count;
        int k = Math.Min(cas.Length, m);
        int alloc = ((k + m + 1) & ~1) * 8;
        if (alloc > 0) {
            B(0x48, 0x81, 0xEC); U32((uint)alloc);
            for (int ci = 0; ci < m; ci++) {
                B(0x48, 0x8B, 0x05); Rip(prvas[ci]);
                B(0x48, 0x89, 0x84, 0x24); U32((uint)((k + ci) * 8));
            }
            for (int ci = 0; ci < k; ci++) {
                int cep = 0; EmitI64Expr(cas[ci], ref cep, 0);
                B(0x48, 0x89, 0x84, 0x24); U32((uint)(ci * 8));
            }
            for (int ci = 0; ci < k; ci++) {
                B(0x48, 0x8B, 0x84, 0x24); U32((uint)(ci * 8));
                B(0x48, 0x89, 0x05); Rip(prvas[ci]);
            }
        }
        B(0xE8);
        if (fnOffsets.ContainsKey(name)) text.AddRange(BitConverter.GetBytes(fnOffsets[name] - (text.Count + 4)));
        else { if (!fnPatches.ContainsKey(name)) fnPatches[name] = new List<int>(); fnPatches[name].Add(text.Count); U32(0); }
        if (alloc > 0) {
            B(0x49, 0x89, 0xC3); // save return in r11
            for (int ci = 0; ci < m; ci++) {
                B(0x48, 0x8B, 0x84, 0x24); U32((uint)((k + ci) * 8));
                B(0x48, 0x89, 0x05); Rip(prvas[ci]);
            }
            B(0x4C, 0x89, 0xD8); // restore return to rax
            B(0x48, 0x81, 0xC4); U32((uint)alloc);
        }
        cachedRaxRva = -1;
    }
    void EmitI64Expr(string s,ref int p,int mp){
        SkipWs(s,ref p);
        if(p<s.Length&&s[p]=='('){p++;EmitI64Expr(s,ref p,0);SkipWs(s,ref p);if(p<s.Length&&s[p]==')')p++;}
        else if(p<s.Length&&s[p]=='-'){p++;EmitI64Expr(s,ref p,10);B(0x48,0xF7,0xD8);}
        else if(p<s.Length&&s[p]=='~'){p++;EmitI64Expr(s,ref p,10);B(0x48,0xF7,0xD0);}
        else{
            int st=p;while(p<s.Length&&(char.IsLetterOrDigit(s[p])||s[p]=='_'))p++;
            string tok=s.Substring(st,p-st); SkipWs(s,ref p);
            if(p<s.Length&&s[p]=='('){
                p++; int ast=p, d=1; bool iq=false; while(p<s.Length&&d>0){if(s[p]=='"'&&(p==0||s[p-1]!='\\'))iq=!iq;else if(!iq){if(s[p]=='(')d++;else if(s[p]==')')d--;}if(d>0)p++;}
                string argRaw=s.Substring(ast,p-ast).Trim(); if(p<s.Length&&s[p]==')')p++;
                if(tok=="mem_r8"||tok=="mem_r16"||tok=="mem_r32"||tok=="mem_r64"||tok=="mem_ri8"||tok=="mem_ri16"||tok=="mem_ri32"){
                    int aep=0; EmitI64Expr(argRaw,ref aep,0);
                    if(tok=="mem_r8") B(0x48,0x0F,0xB6,0x00);
                    else if(tok=="mem_r16") B(0x48,0x0F,0xB7,0x00);
                    else if(tok=="mem_r32") B(0x8B,0x00);
                    else if(tok=="mem_ri8") B(0x48,0x0F,0xBE,0x00);
                    else if(tok=="mem_ri16") B(0x48,0x0F,0xBF,0x00);
                    else if(tok=="mem_ri32") B(0x48,0x63,0x00);
                    else B(0x48,0x8B,0x00);
                }else if(tok=="addr"){
                    if(!vars.ContainsKey(argRaw)) throw RichErr(curLn,"E001","unknown var '"+argRaw+"' in addr()",argRaw,"declare '"+argRaw+"'");
                    usedVars.Add(argRaw); B(0x48,0x8D,0x05); Rip(vars[argRaw].Rva);
                }else if(tok=="table_ptr"){
                    if(!constTableRvas.ContainsKey(argRaw)) throw RichErr(curLn,"E001","unknown const_table '"+argRaw+"'",argRaw,"");
                    B(0x48,0x8D,0x05); Rip(constTableRvas[argRaw]);
                }else if(tok=="ptr_chain"){
                    string[] ps=SplitArgs(argRaw); int ep0=0; EmitI64Expr(ps[0],ref ep0,0);
                    List<int> zJ=new List<int>();
                    for(int pi=1;pi<ps.Length;pi++){
                        B(0x48,0x85,0xC0,0x0F,0x84);zJ.Add(text.Count);U32(0);
                        B(0x50);int epo=0;EmitI64Expr(ps[pi],ref epo,0);B(0x59,0x48,0x01,0xC8);
                        if(pi<ps.Length-1) B(0x48,0x8B,0x00);
                    }
                    B(0xE9);int pcOk=text.Count;U32(0);for(int z=0;z<zJ.Count;z++)PatchRel32(zJ[z],text.Count);
                    B(0x31,0xC0);PatchRel32(pcOk,text.Count);
                }else if(tok=="mem_rip_rel"){string[] ps=SplitArgs(argRaw);int ep0=0,ep1=0;EmitI64Expr(ps[0],ref ep0,0);B(0x50);EmitI64Expr(ps[1],ref ep1,0);B(0x59,0x48,0x01,0xC8,0x48,0x63,0x08,0x48,0x83,0xC0,4,0x48,0x01,0xC8);}else if(tok=="mem_scan_pattern"){string[] ps=SplitArgs(argRaw);int dRva=EmitPatDesc(ps[2],curLn);int ep0=0,ep1=0;EmitI64Expr(ps[0],ref ep0,0);B(0x50);EmitI64Expr(ps[1],ref ep1,0);B(0x48,0x89,0xC2,0x59,0x45,0x31,0xC0,0x4C,0x8D,0x0D);Rip(dRva);B(0xE8);scanCalls.Add(text.Count);U32(0);}else if(tok=="mem_scan_next"){string[] ps=SplitArgs(argRaw);int dRva=EmitPatDesc(ps[3],curLn);int ep0=0,ep1=0,ep2=0;EmitI64Expr(ps[0],ref ep0,0);B(0x50);EmitI64Expr(ps[1],ref ep1,0);B(0x50);EmitI64Expr(ps[2],ref ep2,0);B(0x49,0x89,0xC0,0x5A,0x59,0x4C,0x8D,0x0D);Rip(dRva);B(0xE8);scanCalls.Add(text.Count);U32(0);}else if(tok=="mem_find_i32"||tok=="mem_find_i64"){bool is64=(tok=="mem_find_i64");string[] ps=SplitArgs(argRaw);int ep0=0,ep1=0,ep2=0;EmitI64Expr(ps[0],ref ep0,0);B(0x50);EmitI64Expr(ps[1],ref ep1,0);B(0x50);EmitI64Expr(ps[2],ref ep2,0);B(0x49,0x89,0xC0,0x5A,0x59,0x48,0x85,0xC9,0x0F,0x84);int ff0=text.Count;U32(0);B(0x48,0x83,0xFA,(byte)(is64?8:4),0x0F,0x8C);int ff1=text.Count;U32(0);B(0x48,0x83,0xEA,(byte)(is64?8:4),0x45,0x31,0xC9);int ffL=text.Count;B(0x4C,0x39,0xCA,0x0F,0x82);int ff2=text.Count;U32(0);if(is64)B(0x4E,0x39,0x04,0x09,0x0F,0x84);else B(0x46,0x39,0x04,0x09,0x0F,0x84);int ffHit=text.Count;U32(0);B(0x49,0xFF,0xC1);JmpRel32Back(ffL);PatchRel32(ffHit,text.Count);B(0x4C,0x89,0xC8,0xE9);int ffEnd=text.Count;U32(0);int ffFail=text.Count;PatchRel32(ff0,ffFail);PatchRel32(ff1,ffFail);PatchRel32(ff2,ffFail);B(0x48,0xC7,0xC0);U32(0xFFFFFFFFu);PatchRel32(ffEnd,text.Count);}else if(fnOffsets.ContainsKey(tok)||declaredFns.Contains(tok)){
                    EmitFnCall(tok, argRaw);
                }else throw RichErr(curLn,"E002","unsupported call '"+tok+"' in i64 expression",tok,"assign "+tok+"(...) to a variable first");
            }else LoadI64Rax(tok);
        }
        cachedRaxRva=-1;
        while(true){
            SkipWs(s,ref p);if(p>=s.Length)break;string op="";int pr=0;
            if(p+1<s.Length&&s[p]=='<'&&s[p+1]=='<'){op="<<";pr=4;}
            else if(p+1<s.Length&&s[p]=='>'&&s[p+1]=='>'){op=">>";pr=4;}
            else{char c=s[p];if(c=='|'){op="|";pr=1;}else if(c=='^'){op="^";pr=2;}else if(c=='&'){op="&";pr=3;}else if(c=='+'||c=='-'){op=c.ToString();pr=5;}else if(c=='*'||c=='/'||c=='%'){op=c.ToString();pr=6;}else break;}
            if(pr<mp)break;p+=op.Length;B(0x50);EmitI64Expr(s,ref p,pr+1);B(0x59);
            if(op=="+")B(0x48,0x01,0xC8);else if(op=="*")B(0x48,0x0F,0xAF,0xC1);else if(op=="&")B(0x48,0x21,0xC8);else if(op=="|")B(0x48,0x09,0xC8);else if(op=="^")B(0x48,0x31,0xC8);
            else{B(0x48,0x91);if(op=="-")B(0x48,0x29,0xC8);else if(op=="/")B(0x48,0x99,0x48,0xF7,0xF9);else if(op=="%")B(0x48,0x99,0x48,0xF7,0xF9,0x48,0x89,0xD0);else if(op=="<<")B(0x48,0xD3,0xE0);else if(op==">>")B(0x48,0xD3,0xF8);}
            cachedRaxRva=-1;
        }
    } void EmitF64Expr(string s, ref int p, int mp) {
        SkipWs(s, ref p);
        if (p < s.Length && s[p] == 40) { p++; EmitF64Expr(s, ref p, 0); SkipWs(s, ref p); if (p < s.Length && s[p] == 41) p++; }
        else if (p < s.Length && s[p] == 45) { p++; EmitF64Expr(s, ref p, 10); B(0x66, 0x0F, 0x57, 0xC9); SubSd(1, 0); MovApd(0, 1); }
        else {
            int st = p;
            while (p < s.Length && (char.IsLetterOrDigit(s[p]) || s[p] == 95 || s[p] == 46)) p++;
            if (p > st && char.IsDigit(s[st]) && (s[p - 1] == 'e' || s[p - 1] == 'E') && p < s.Length && (s[p] == '+' || s[p] == '-')) {
                p++; while (p < s.Length && char.IsDigit(s[p])) p++;
            }
            string tok = s.Substring(st, p - st);
            SkipWs(s, ref p);
            if (p < s.Length && s[p] == '(') {
                p++; int ast = p, d = 1; bool iq = false;
                while (p < s.Length && d > 0) { if (s[p] == '"' && (p == 0 || s[p - 1] != '\\')) iq = !iq; else if (!iq) { if (s[p] == '(') d++; else if (s[p] == ')') d--; } if (d > 0) p++; }
                string argRaw = s.Substring(ast, p - ast).Trim(); if (p < s.Length && s[p] == ')') p++;
                int aep = 0;
                if (tok == "mem_rf32") { EmitI64Expr(argRaw, ref aep, 0); B(0xF3, 0x0F, 0x5A, 0x00); }
                else if (tok == "mem_rf64") { EmitI64Expr(argRaw, ref aep, 0); B(0xF2, 0x0F, 0x10, 0x00); }
                else if (tok == "sqrt") { EmitF64Expr(argRaw, ref aep, 0); SqrtSd(0, 0); }
                else if (tok == "invsqrt") { EmitF64Expr(argRaw, ref aep, 0); B(0xF2, 0x0F, 0x5A, 0xC0, 0xF3, 0x0F, 0x52, 0xC0, 0xF3, 0x0F, 0x5A, 0xC0); }
                else if (tok == "abs") { EmitF64Expr(argRaw, ref aep, 0); B(0x66, 0x0F, 0x54, 0x05); Rip(absMaskRva); }
                else if (tok == "sin" || tok == "cos") {
                    EmitF64Expr(argRaw, ref aep, 0); MovsdStore(0, TMP_F64_RVA);
                    B(0xDD, 0x05); Rip(TMP_F64_RVA); B(0xD9, (byte)(tok == "sin" ? 0xFE : 0xFF));
                    B(0xDD, 0x1D); Rip(TMP_F64_RVA); MovsdLoad(0, TMP_F64_RVA);
                } else if (tok == "nn_relu") { EmitF64Expr(argRaw, ref aep, 0); B(0x66, 0x0F, 0x57, 0xC9, 0xF2, 0x0F, 0x5F, 0xC1); }
                else if (tok == "nn_sigmoid") {
                    EmitF64Expr(argRaw, ref aep, 0); MovApd(1, 0);
                    B(0x66, 0x0F, 0x54, 0x0D); Rip(absMaskRva); MovsdLoad(2, constOneRva); AddSd(1, 2); DivSd(0, 1);
                    MovsdLoad(2, AddConstF64(0.5)); MulSd(0, 2); AddSd(0, 2);
                } else if (tok == "nn_tanh") {
                    EmitF64Expr(argRaw, ref aep, 0); MovApd(1, 0); MulSd(1, 1);
                    MovsdLoad(2, AddConstF64(27.0)); AddSd(2, 1); MulSd(0, 2);
                    MovsdLoad(3, AddConstF64(9.0)); MulSd(3, 1); MovsdLoad(2, AddConstF64(27.0)); AddSd(2, 3); DivSd(0, 2);
                    MovsdLoad(1, AddConstF64(-1.0)); B(0xF2, 0x0F, 0x5F, 0xC1); MovsdLoad(1, constOneRva); B(0xF2, 0x0F, 0x5D, 0xC1);
                } else if (tok == "min" || tok == "max") {
                    string[] fps = SplitArgs(argRaw);
                    EmitF64Expr(fps[0], ref aep, 0); B(0x48, 0x83, 0xEC, 8, 0xF2, 0x0F, 0x11, 0x04, 0x24);
                    aep = 0; EmitF64Expr(fps[1], ref aep, 0); B(0xF2, 0x0F, 0x10, 0x0C, 0x24, 0x48, 0x83, 0xC4, 8);
                    B(0xF2, 0x0F, (byte)(tok == "min" ? 0x5D : 0x5F), 0xC1);
                } else if (tok == "clamp") {
                    string[] fps = SplitArgs(argRaw);
                    EmitF64Expr(fps[0], ref aep, 0); B(0x48, 0x83, 0xEC, 8, 0xF2, 0x0F, 0x11, 0x04, 0x24);
                    aep = 0; EmitF64Expr(fps[1], ref aep, 0); B(0xF2, 0x0F, 0x10, 0x0C, 0x24, 0x48, 0x83, 0xC4, 8);
                    B(0xF2, 0x0F, 0x5F, 0xC1);
                    B(0x48, 0x83, 0xEC, 8, 0xF2, 0x0F, 0x11, 0x04, 0x24);
                    aep = 0; EmitF64Expr(fps[2], ref aep, 0); B(0xF2, 0x0F, 0x10, 0x0C, 0x24, 0x48, 0x83, 0xC4, 8);
                    B(0xF2, 0x0F, 0x5D, 0xC1);
                } else if (tok == "lerp") {
                    string[] fps = SplitArgs(argRaw);
                    EmitF64Expr(fps[0], ref aep, 0); B(0x48, 0x83, 0xEC, 8, 0xF2, 0x0F, 0x11, 0x04, 0x24);
                    aep = 0; EmitF64Expr(fps[1], ref aep, 0); B(0x48, 0x83, 0xEC, 8, 0xF2, 0x0F, 0x11, 0x04, 0x24);
                    aep = 0; EmitF64Expr(fps[2], ref aep, 0);
                    B(0xF2, 0x0F, 0x10, 0x0C, 0x24, 0xF2, 0x0F, 0x10, 0x54, 0x24, 0x08, 0x48, 0x83, 0xC4, 16);
                    SubSd(1, 2); MulSd(1, 0); AddSd(2, 1); MovApd(0, 2);
                } else if (tok == "dot") {
                    string[] fps = SplitArgs(argRaw);
                    if (fps.Length != 2 || !vars.ContainsKey(fps[0]) || !vars.ContainsKey(fps[1]) || vars[fps[0]].BaseType != "v3" || vars[fps[1]].BaseType != "v3")
                        throw RichErr(curLn, "E004", "dot() requires two v3 variables", argRaw, "declare both vectors as v3 or unit v3");
                    LoadV3(0, 1, 2, vars[fps[0]]); LoadV3(3, 4, 5, vars[fps[1]]);
                    MulSd(0, 3); MulSd(1, 4); MulSd(2, 5); AddSd(0, 1); AddSd(0, 2);
                } else if (tok == "len") {
                    if (!vars.ContainsKey(argRaw) || vars[argRaw].BaseType != "v3")
                        throw RichErr(curLn, "E004", "len() requires a v3 variable", argRaw, "declare '" + argRaw + "' as v3");
                    LoadV3(0, 1, 2, vars[argRaw]); MulSd(0, 0); MulSd(1, 1); MulSd(2, 2); AddSd(0, 1); AddSd(0, 2); SqrtSd(0, 0);
                } else throw RichErr(curLn, "E003", "unsupported call '" + tok + "' in f64 expression", tok, "assign " + tok + "(...) to a variable first");
            } else LoadF64Op(0, tok);
        }
        while (true) {
            SkipWs(s, ref p); if (p >= s.Length) break; char c = s[p]; int pr = 0;
            if (c == 43 || c == 45) pr = 1; else if (c == 42 || c == 47) pr = 2; else break;
            if (pr < mp) break; p++;
            B(0x48, 0x83, 0xEC, 8, 0xF2, 0x0F, 0x11, 0x04, 0x24);
            EmitF64Expr(s, ref p, pr + 1);
            B(0xF2, 0x0F, 0x10, 0x0C, 0x24, 0x48, 0x83, 0xC4, 8);
            if (c == 43) AddSd(0, 1); else if (c == 42) MulSd(0, 1);
            else { MovApd(2, 0); MovApd(0, 1); MovApd(1, 2); if (c == 45) SubSd(0, 1); else DivSd(0, 1); }
        }
    } void EmitImm64Rax(long val) { if (val == 0) B(0x31, 0xC0); else if (val > 0 && val <= 0x7FFFFFFFL) { B(0xB8); U32((uint)val); } else { B(0x48, 0xB8); U64((ulong)val); } }
    void LoadI64Rax(string tok) { tok = tok.Trim(); if (vars.ContainsKey(tok)) { usedVars.Add(tok); int r = vars[tok].Rva; if (cachedRaxRva == r) { optCount++; return; } B(0x48, 0x8B, 0x05); Rip(r); cachedRaxRva = r; } else { EmitImm64Rax(ParseIntLit(tok)); cachedRaxRva = -1; } }
    void LoadI64Rcx(string tok) { tok = tok.Trim(); if (vars.ContainsKey(tok)) { usedVars.Add(tok); B(0x48, 0x8B, 0x0D); Rip(vars[tok].Rva); } else { B(0x48, 0xB9); U64((ulong)ParseIntLit(tok)); } }
    void LoadI32Eax(string tok) { tok = tok.Trim(); cachedRaxRva = -1; if (vars.ContainsKey(tok)) { usedVars.Add(tok); B(0x8B, 0x05); Rip(vars[tok].Rva); } else { B(0xB8); U32((uint)ParseIntLit(tok)); } }
    void LoadF64Op(int xmm, string tok) {
        tok = tok.Trim();
        if (vars.ContainsKey(tok)) {
            usedVars.Add(tok);
            if (vars[tok].BaseType == "i64") { B(0xF2, 0x48, 0x0F, 0x2A, (byte)(0x05 | (xmm << 3))); Rip(vars[tok].Rva); }
            else MovsdLoad(xmm, vars[tok].Rva);
        } else { double dv; if (!double.TryParse(tok, NumberStyles.Float, CultureInfo.InvariantCulture, out dv)) throw RichErr(curLn, "E003", "undeclared f64 variable or invalid float '" + tok + "'", tok, "check spelling or declare as f64"); MovsdLoad(xmm, AddConstF64(dv)); }
    }
    void LoadV3(int x0, int x1, int x2, VarInfo v) { MovsdLoad(x0, v.Rva); MovsdLoad(x1, v.Rva + 8); MovsdLoad(x2, v.Rva + 16); }
    void StoreV3(int x0, int x1, int x2, VarInfo v) { MovsdStore(x0, v.Rva); MovsdStore(x1, v.Rva + 8); MovsdStore(x2, v.Rva + 16); }

    void EmitWriteStr(string s) {
        int len; int rva = AddString(s, out len, false);
        B(0x48, 0x8B, 0x0D); Rip(HSTDOUT_RVA); B(0x48, 0x85, 0xC9, 0x0F, 0x84); int sk = text.Count; U32(0);
        B(0x48, 0x8D, 0x15); Rip(rva); B(0x41, 0xB8); U32((uint)len); B(0x4C, 0x8D, 0x0D); Rip(WRITTEN_RVA);
        B(0x48, 0xC7, 0x44, 0x24, 0x20, 0, 0, 0, 0); CallApi("WriteFile"); PatchRel32(sk, text.Count);
    }
    void EmitAppendU64() {
        B(0x48, 0x85, 0xC0, 0x79, 0x09, 0xC6, 0x07, 0x2D, 0x48, 0xFF, 0xC7, 0x48, 0xF7, 0xD8);
        B(0x48, 0x8D, 0x35); Rip(PRINTTMP_RVA + 32); B(0x48, 0xC7, 0xC1, 0x0A, 0, 0, 0, 0x45, 0x31, 0xD2);
        int divL = text.Count; B(0x31, 0xD2, 0x48, 0xF7, 0xF1, 0x80, 0xC2, 0x30, 0x48, 0xFF, 0xCE, 0x88, 0x16, 0x41, 0xFF, 0xC2, 0x48, 0x85, 0xC0); JnzRel32Back(divL);
        int cpL = text.Count; B(0x8A, 0x06, 0x88, 0x07, 0x48, 0xFF, 0xC6, 0x48, 0xFF, 0xC7, 0x41, 0xFF, 0xCA); JnzRel32Back(cpL);
    }
    void EmitAppendF64() {
        B(0x66, 0x0F, 0x57, 0xC9, 0x66, 0x0F, 0x2F, 0xC1, 0x73, 0x0E);
        B(0xC6, 0x07, 0x2D, 0x48, 0xFF, 0xC7, 0xF2, 0x0F, 0x5C, 0xC8); MovApd(0, 1);
        B(0xF2, 0x48, 0x0F, 0x2C, 0xC0, 0xF2, 0x48, 0x0F, 0x2A, 0xC8, 0xF2, 0x0F, 0x5C, 0xC1);
        MovsdLoad(2, const1mRva); MulSd(0, 2); B(0xF2, 0x4C, 0x0F, 0x2C, 0xD8); EmitAppendU64();
        B(0xC6, 0x07, 0x2E, 0x48, 0xFF, 0xC7, 0x4C, 0x89, 0xD8);
        B(0x48, 0x8D, 0x35); Rip(PRINTTMP_RVA + 32); B(0x48, 0xC7, 0xC1, 0x0A, 0, 0, 0, 0x41, 0xBA, 0x06, 0, 0, 0);
        int fdiv = text.Count; B(0x31, 0xD2, 0x48, 0xF7, 0xF1, 0x80, 0xC2, 0x30, 0x48, 0xFF, 0xCE, 0x88, 0x16, 0x41, 0xFF, 0xCA); JnzRel32Back(fdiv);
        B(0x41, 0xBA, 0x06, 0, 0, 0);
        int fcp = text.Count; B(0x8A, 0x06, 0x88, 0x07, 0x48, 0xFF, 0xC6, 0x48, 0xFF, 0xC7, 0x41, 0xFF, 0xCA); JnzRel32Back(fcp);
    }
    void EmitFlushPrintBuf() {
        B(0x48, 0x8B, 0x0D); Rip(HSTDOUT_RVA); B(0x48, 0x85, 0xC9, 0x0F, 0x84); int sk = text.Count; U32(0);
        B(0x48, 0x8D, 0x15); Rip(PRINTBUF_RVA); B(0x49, 0x89, 0xF8, 0x49, 0x29, 0xD0);
        B(0x4C, 0x8D, 0x0D); Rip(WRITTEN_RVA); B(0x48, 0xC7, 0x44, 0x24, 0x20, 0, 0, 0, 0); CallApi("WriteFile");
        PatchRel32(sk, text.Count);
    }
    void EmitUpdateFps() {
        B(0x48, 0xFF, 0x05); Rip(FPS_FRAMES_RVA); CallApi("GetTickCount64"); B(0x49, 0x89, 0xC2); B(0x48, 0x2B, 0x05); Rip(FPS_T0_RVA);
        B(0x48, 0x3D); U32((uint)natCfg.FpsIntervalMs); B(0x0F, 0x8C); int sk = text.Count; U32(0);
        B(0x48, 0x89, 0xC1); B(0x48, 0x8B, 0x05); Rip(FPS_FRAMES_RVA);
        B(0x48, 0x69, 0xC0, 0xE8, 0x03, 0x00, 0x00, 0x31, 0xD2, 0x48, 0xF7, 0xF1, 0x48, 0x89, 0x05); Rip(FPS_RVA);
        B(0x48, 0xC7, 0x05); RipImm(FPS_FRAMES_RVA, 4); U32(0); B(0x4C, 0x89, 0x15); Rip(FPS_T0_RVA);
        PatchRel32(sk, text.Count);
    }
    void EmitFrameBudgetAdjust() {
        if (natCfg.FrameBudgetMs <= 0) return;
        CallApi("GetTickCount64"); B(0x49, 0x89, 0xC2);
        B(0x48, 0x8B, 0x0D); Rip(FRAME_BUDGET_T0_RVA); B(0x48, 0x85, 0xC9, 0x0F, 0x84); int firstP = text.Count; U32(0);
        B(0x48, 0x29, 0xC8); B(0x4C, 0x89, 0x15); Rip(FRAME_BUDGET_T0_RVA);
        B(0x48, 0x3D); U32((uint)natCfg.FrameBudgetMs); B(0x0F, 0x86); int notOver = text.Count; U32(0);
        B(0xF3, 0x0F, 0x10, 0x05); Rip(P_SCALE_RVA); B(0x0F, 0x2E, 0x05); Rip(constHalfFva);
        B(0x0F, 0x86); int done1 = text.Count; U32(0);
        B(0xF3, 0x0F, 0x5C, 0x05); Rip(const025fRva); B(0xF3, 0x0F, 0x11, 0x05); Rip(P_SCALE_RVA);
        B(0xE9); int doneAll = text.Count; U32(0);
        PatchRel32(notOver, text.Count);
        int halfB = Math.Max(1, natCfg.FrameBudgetMs / 2);
        B(0x48, 0x3D); U32((uint)halfB); B(0x0F, 0x83); int done2 = text.Count; U32(0);
        B(0xF3, 0x0F, 0x10, 0x05); Rip(P_SCALE_RVA); B(0x0F, 0x2E, 0x05); Rip(const1fRva);
        B(0x0F, 0x83); int done3 = text.Count; U32(0);
        B(0xF3, 0x0F, 0x58, 0x05); Rip(const025fRva); B(0xF3, 0x0F, 0x11, 0x05); Rip(P_SCALE_RVA);
        B(0xE9); int done4 = text.Count; U32(0);
        PatchRel32(firstP, text.Count); B(0x4C, 0x89, 0x15); Rip(FRAME_BUDGET_T0_RVA);
        int endOff = text.Count;
        PatchRel32(done1, endOff); PatchRel32(doneAll, endOff); PatchRel32(done2, endOff); PatchRel32(done3, endOff); PatchRel32(done4, endOff);
    }
    void EmitPumpMessages() {
        int pumpL = text.Count;
        B(0x48, 0x8D, 0x0D); Rip(MSG_RVA); B(0x31, 0xD2, 0x45, 0x31, 0xC0, 0x45, 0x31, 0xC9, 0x48, 0xC7, 0x44, 0x24, 0x20, 1, 0, 0, 0);
        CallApi("PeekMessageA"); B(0x85, 0xC0, 0x0F, 0x84); int doneP = text.Count; U32(0);
        B(0x48, 0x8D, 0x0D); Rip(MSG_RVA); CallApi("TranslateMessage");
        B(0x48, 0x8D, 0x0D); Rip(MSG_RVA); CallApi("DispatchMessageA");
        JmpRel32Back(pumpL); PatchRel32(doneP, text.Count);
        B(0x48, 0x8B, 0x0D); Rip(HWND_RVA); CallApi("IsWindow"); B(0x48, 0x89, 0x05); Rip(WINOPEN_RVA);
    }
    string[] SplitTopCond(string s, string sep) {
        List<string> r = new List<string>(); int d = 0, st = 0; bool inQ = false;
        for (int i = 0; i < s.Length; i++) {
            if (s[i] == '"' && (i == 0 || s[i - 1] != '\\')) inQ = !inQ;
            else if (!inQ) {
                if (s[i] == '(') d++; else if (s[i] == ')') d--;
                else if (d == 0 && i + sep.Length <= s.Length && string.CompareOrdinal(s, i, sep, 0, sep.Length) == 0) {
                    r.Add(s.Substring(st, i - st).Trim()); i += sep.Length - 1; st = i + 1;
                }
            }
        }
        r.Add(s.Substring(st).Trim()); return r.ToArray();
    }
    string StripOuterParens(string s) {
        s = s.Trim();
        while (s.StartsWith("(") && s.EndsWith(")")) {
            int d = 0; bool wraps = true;
            for (int i = 0; i < s.Length; i++) {
                if (s[i] == '(') d++; else if (s[i] == ')') { d--; if (d == 0 && i < s.Length - 1) { wraps = false; break; } }
            }
            if (!wraps) break;
            s = s.Substring(1, s.Length - 2).Trim();
        }
        return s;
    }
    void EmitCondJumpFalse(string cond, out int patch) {
        cachedRaxRva = -1; cond = StripOuterParens(cond);
        if (cond.StartsWith("!(") && cond.EndsWith(")")) {
            int dInv = 0; bool wInv = true;
            for (int ii = 1; ii < cond.Length; ii++) { if (cond[ii] == '(') dInv++; else if (cond[ii] == ')') { dInv--; if (dInv == 0 && ii < cond.Length - 1) { wInv = false; break; } } }
            if (wInv) { int invP; EmitCondJumpFalse(cond.Substring(1), out invP); B(0xE9); patch = text.Count; U32(0); PatchRel32(invP, text.Count); cachedRaxRva = -1; return; }
        }
        string[] ors = SplitTopCond(cond, "||");
        if (ors.Length > 1) {
            List<int> tt = new List<int>();
            for (int k = 0; k < ors.Length; k++) {
                int f; EmitCondJumpFalse(ors[k], out f);
                if (k < ors.Length - 1) { B(0xE9); tt.Add(text.Count); U32(0); PatchRel32(f, text.Count); }
                else { patch = f; for (int j = 0; j < tt.Count; j++) PatchRel32(tt[j], text.Count); cachedRaxRva = -1; return; }
            }
        }
        string[] ands = SplitTopCond(cond, "&&");
        if (ands.Length > 1) {
            List<int> tf = new List<int>();
            for (int k = 0; k < ands.Length; k++) { int f; EmitCondJumpFalse(ands[k], out f); tf.Add(f); }
            B(0xE9); int ok = text.Count; U32(0);
            for (int j = 0; j < tf.Count; j++) PatchRel32(tf[j], text.Count);
            B(0xE9); patch = text.Count; U32(0); PatchRel32(ok, text.Count); cachedRaxRva = -1; return;
        }
        EmitSingleCondFalse(cond, out patch); cachedRaxRva = -1;
    } void EmitSingleCondFalse(string cond, out int patch) {
        string op; int oi = FindCmpOp(cond, out op);
        if (oi <= 0) {
            int ept = 0; EmitI64Expr(cond.Trim(), ref ept, 0);
            B(0x48, 0x85, 0xC0, 0x0F, 0x84); patch = text.Count; U32(0); return;
        }
        string lhs = cond.Substring(0, oi).Trim(), rhs = cond.Substring(oi + op.Length).Trim();
        if ((vars.ContainsKey(lhs) && vars[lhs].BaseType == "f64") || (vars.ContainsKey(rhs) && vars[rhs].BaseType == "f64") || IsF64CondSide(lhs) || IsF64CondSide(rhs)) {
            int fpl = 0, fpr = 0;
            if (op == "<" || op == "<=") {
                EmitF64Expr(rhs, ref fpr, 0); B(0x48, 0x83, 0xEC, 8, 0xF2, 0x0F, 0x11, 0x04, 0x24);
                EmitF64Expr(lhs, ref fpl, 0); MovApd(1, 0); B(0xF2, 0x0F, 0x10, 0x04, 0x24, 0x48, 0x83, 0xC4, 8);
                B(0x66, 0x0F, 0x2E, 0xC1, 0x0F);
                B((byte)(op == "<" ? 0x86 : 0x82)); patch = text.Count; U32(0);
            } else {
                EmitF64Expr(lhs, ref fpl, 0); B(0x48, 0x83, 0xEC, 8, 0xF2, 0x0F, 0x11, 0x04, 0x24);
                EmitF64Expr(rhs, ref fpr, 0); MovApd(1, 0); B(0xF2, 0x0F, 0x10, 0x04, 0x24, 0x48, 0x83, 0xC4, 8);
                if (op == "==") {
                    B(0x66, 0x0F, 0x2E, 0xC1);
                    B(0x0F, 0x8A); int nanP = text.Count; U32(0);
                    B(0x0F, 0x85); int neP = text.Count; U32(0);
                    B(0xE9); int okP = text.Count; U32(0);
                    PatchRel32(nanP, text.Count); PatchRel32(neP, text.Count);
                    B(0xE9); patch = text.Count; U32(0); PatchRel32(okP, text.Count);
                } else if (op == "!=") {
                    B(0x66, 0x0F, 0x2E, 0xC1);
                    B(0x0F, 0x8A); int nanOk = text.Count; U32(0);
                    B(0x0F, 0x84); patch = text.Count; U32(0); PatchRel32(nanOk, text.Count);
                } else {
                    B(0x66, 0x0F, 0x2E, 0xC1, 0x0F);
                    B((byte)(op == ">" ? 0x86 : 0x82)); patch = text.Count; U32(0);
                }
            }
        } else {
            int epl = 0, epr = 0; EmitI64Expr(lhs, ref epl, 0); B(0x50); EmitI64Expr(rhs, ref epr, 0); B(0x48, 0x89, 0xC1, 0x58);
            B(0x48, 0x39, 0xC8, 0x0F);
            B((byte)(op == ">" ? 0x8E : op == "<" ? 0x8D : op == ">=" ? 0x8C : op == "<=" ? 0x8F : op == "==" ? 0x85 : 0x84));
            patch = text.Count; U32(0);
        }
    }
    VarInfo AllocVar(string name, string baseType, bool isUnit) {
        if (vars.ContainsKey(name)) return vars[name];
        int size = (baseType == "v3") ? 24 : ((baseType == "v3x4" || baseType == "v3x8f") ? 96 : 8);
        if ((baseType == "v3x4" || baseType == "v3x8f") && (dataPos & 31) != 0) dataPos = (dataPos + 31) & ~31;
        if (dataPos + size > DATA_SIZE) throw new Exception("ompivec: .data full"); int rva = DATA_RVA + dataPos; dataPos += size; VarInfo v = new VarInfo(name, baseType, isUnit, rva); vars[name] = v; return v;
    }
    void CheckUnitVec(double x, double y, double z, int ln) {
        double len = Math.Sqrt(x * x + y * y + z * z);
        if (Math.Abs(len - 1.0) > 1e-5) throw new Exception(srcFile + ":" + ln + ": error: vector is not unit length (len = " + len.ToString("F6", CultureInfo.InvariantCulture) + ")");
        notes.Add(srcFile + ":" + ln + ": note: unit proof passed (len = " + len.ToString("F6", CultureInfo.InvariantCulture) + ")");
    }
    void RequireUnit(string vn, int ln) {
        if (!vars.ContainsKey(vn)) throw new Exception(srcFile + ":" + ln + ": error: unknown variable '" + vn + "'");
        if (!vars[vn].IsUnit) throw new Exception(srcFile + ":" + ln + ": error: normal '" + vn + "' must be 'unit " + vars[vn].BaseType + "'");
    }
    bool TryParseRefl(string line, string fnName, out string arg1, out string arg2) {
        arg1 = ""; arg2 = ""; string s = line.Trim(); int eq = s.IndexOf('='); if (eq <= 0) return false;
        string lhs = s.Substring(0, eq).Trim(), rhs = s.Substring(eq + 1).Trim();
        if (!rhs.StartsWith(fnName + "(") || !rhs.EndsWith(")")) return false;
        string[] ps = SplitArgs(rhs.Substring(fnName.Length + 1, rhs.Length - fnName.Length - 2));
        if (ps.Length != 2 || ps[0] != lhs) return false; arg1 = ps[0]; arg2 = ps[1]; return true;
    }
    void EmitRect(string[] ps) {
        LoadI32Eax(ps[0]); B(0x89, 0x05); Rip(RECT_X0_RVA); LoadI32Eax(ps[1]); B(0x89, 0x05); Rip(RECT_Y0_RVA);
        LoadI32Eax(ps[2]); B(0x89, 0x05); Rip(RECT_W_RVA);  LoadI32Eax(ps[3]); B(0x89, 0x05); Rip(RECT_H_RVA);
        LoadI32Eax(ps[4]); B(0x89, 0x05); Rip(RECT_C_RVA); B(0x45, 0x31, 0xC0); int yL = text.Count;
        B(0x44, 0x3B, 0x05); Rip(RECT_H_RVA); B(0x0F, 0x8D); int yEnd = text.Count; U32(0);
        B(0x44, 0x89, 0xC2, 0x03, 0x15); Rip(RECT_Y0_RVA); B(0x81, 0xFA); U32((uint)winH); B(0x0F, 0x83); int ySk = text.Count; U32(0);
        B(0x45, 0x31, 0xC9); int xL = text.Count;
        B(0x44, 0x3B, 0x0D); Rip(RECT_W_RVA); B(0x0F, 0x8D); int xEnd = text.Count; U32(0);
        B(0x44, 0x89, 0xC8, 0x03, 0x05); Rip(RECT_X0_RVA); B(0x3D); U32((uint)winW); B(0x0F, 0x83); int xSk = text.Count; U32(0);
        B(0x48, 0x69, 0xF2); U32((uint)winW); B(0x48, 0x01, 0xC6);
        B(0x48, 0x8D, 0x3D); Rip(FB_RVA); B(0x8B, 0x1D); Rip(RECT_C_RVA); B(0x89, 0x1C, 0xB7);
        PatchRel32(xSk, text.Count); B(0x41, 0xFF, 0xC1); JmpRel32Back(xL);
        PatchRel32(xEnd, text.Count); PatchRel32(ySk, text.Count); B(0x41, 0xFF, 0xC0); JmpRel32Back(yL);
        PatchRel32(yEnd, text.Count);
    }
    void EmitAssignExpr(VarInfo dst, string expr, int ln) {
        expr = expr.Trim();
        if (dst.BaseType == "i64") {
            if (IsWholeCall(expr, "arena_alloc(")) {
                int epAl = 0; EmitI64Expr(expr.Substring(12, expr.Length - 13), ref epAl, 0);
                B(0x48, 0x83, 0xC0, 63, 0x48, 0x83, 0xE0, 0xC0); // 64B align
                B(0x48, 0x8B, 0x0D); Rip(ARENA_PTR_RVA);
                B(0x48, 0x89, 0x0D); Rip(dst.Rva);
                B(0x48, 0x01, 0x05); Rip(ARENA_PTR_RVA);
                B(0x48, 0x01, 0x05); Rip(ARENA_USED_RVA); cachedRaxRva = -1;
                return;
            }
            if (IsWholeCall(expr, "select(")) {
                string[] ps = SplitArgs(expr.Substring(7, expr.Length - 8));
                LoadI64Rcx(ps[1]); LoadI64Rax(ps[2]);
                if (vars.ContainsKey(ps[0].Trim())) { usedVars.Add(ps[0].Trim()); B(0x48, 0x83, 0x3D); RipImm(vars[ps[0].Trim()].Rva, 1); B(0); }
                else { long cv = ParseIntLit(ps[0]); if (cv > 0) { B(0x48, 0x89, 0xC8); } }
                if (vars.ContainsKey(ps[0].Trim())) B(0x48, 0x0F, 0x4F, 0xC1); // cmovg rax, rcx (branchless!)
                B(0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; return;
            }
            if (expr == "rdtsc()") {
                B(0x0F, 0x31, 0x48, 0xC1, 0xE2, 0x20, 0x48, 0x09, 0xD0); B(0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; return;
            }
            if (expr == "cpuid_avx2()") {
                B(0x53, 0xB8, 7, 0, 0, 0, 0x31, 0xC9, 0x0F, 0xA2, 0xC1, 0xEB, 5, 0x83, 0xE3, 1, 0x89, 0xD8, 0x5B);
                B(0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; return;
            }
            if (IsWholeCall(expr, "bswap(")) { int ep=0; EmitI64Expr(expr.Substring(6, expr.Length - 7), ref ep, 0); B(0x48, 0x0F, 0xC8, 0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; optCount++; return; }
            if (IsWholeCall(expr, "tzcnt(")) { int ep=0; EmitI64Expr(expr.Substring(6, expr.Length - 7), ref ep, 0); B(0xF3, 0x48, 0x0F, 0xBC, 0xC0, 0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; optCount++; return; }
            if (IsWholeCall(expr, "lzcnt(")) { int ep=0; EmitI64Expr(expr.Substring(6, expr.Length - 7), ref ep, 0); B(0xF3, 0x48, 0x0F, 0xBD, 0xC0, 0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; optCount++; return; }
            if (IsWholeCall(expr, "blsr("))  { int ep=0; EmitI64Expr(expr.Substring(5, expr.Length - 6), ref ep, 0); B(0xC4, 0xE2, 0xF8, 0xF3, 0xC8, 0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; optCount++; return; }
            if (IsWholeCall(expr, "popcnt(")) {
                int ep=0; EmitI64Expr(expr.Substring(7, expr.Length - 8), ref ep, 0);
                B(0xF3, 0x48, 0x0F, 0xB8, 0xC0); B(0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; return;
            }
            if (expr == "rdrand()") {
                B(0x48, 0x0F, 0xC7, 0xF0, 0x73, 0xFA); B(0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; return;
            }
            if (IsWholeCall(expr, "crc32(")) {
                int ep=0; EmitI64Expr(expr.Substring(6, expr.Length - 7), ref ep, 0); B(0x48, 0x89, 0xC1);
                B(0xB8); U32(0xFFFFFFFFu); B(0x41, 0xB8, 8, 0, 0, 0);
                int cByteL = text.Count; B(0x0F, 0xB6, 0xD1); EmitCrc32ByteLoop();
                B(0x48, 0xC1, 0xE9, 8, 0x41, 0xFF, 0xC8); JnzRel32Back(cByteL);
                B(0xF7, 0xD0, 0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; return;
            }
            if (expr == "net_buf_ptr()")  { B(0x48, 0x8D, 0x05); Rip(NET_BUF_RVA);  B(0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; return; }
            if (expr == "file_buf_ptr()") { B(0x48, 0x8D, 0x05); Rip(FILE_BUF_RVA); B(0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; return; }
            if (expr == "http_buf_ptr()") { B(0x48, 0x8D, 0x05); Rip(HTTP_BUF_RVA); B(0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; return; }
            if (expr == "env_buf_ptr()")  { B(0x48, 0x8D, 0x05); Rip(ENV_BUF_RVA);  B(0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; return; }
            if (expr == "arena_mark()")   { B(0x48, 0x8B, 0x05); Rip(ARENA_USED_RVA); B(0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; return; }
            if (IsWholeCall(expr, "addr(")) {
                string vn = expr.Substring(5, expr.Length - 6).Trim();
                if (!vars.ContainsKey(vn)) throw RichErr(ln, "E001", "unknown var '" + vn + "' in addr()", vn, "declare '" + vn + "' first");
                usedVars.Add(vn); B(0x48, 0x8D, 0x05); Rip(vars[vn].Rva); B(0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; return;
            }
            if (IsWholeCall(expr, "table_ptr(")) {
                string tn = expr.Substring(10, expr.Length - 11).Trim();
                if (!constTableRvas.ContainsKey(tn)) throw RichErr(ln, "E001", "unknown const_table '" + tn + "'", tn, "define const_table " + tn + " = [...]");
                B(0x48, 0x8D, 0x05); Rip(constTableRvas[tn]); B(0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; return;
            }
            if (TryEmitAiI64Expr(dst, expr, ln)) return; if (TryEmitSysI64Expr(dst, expr, ln)) return; if (IsWholeCall(expr, "mem_r8("))  { int ep=0; EmitI64Expr(expr.Substring(7,expr.Length-8).Trim(),ref ep,0); B(0x48,0x0F,0xB6,0x00,0x48,0x89,0x05); Rip(dst.Rva); cachedRaxRva=dst.Rva; return; }
            if (IsWholeCall(expr, "mem_r32(")) { int ep=0; EmitI64Expr(expr.Substring(8,expr.Length-9).Trim(),ref ep,0); B(0x8B,0x00,0x48,0x89,0x05); Rip(dst.Rva); cachedRaxRva=dst.Rva; return; }
            if (IsWholeCall(expr, "ptr_chain(")) {
                string[] ps = SplitArgs(expr.Substring(10, expr.Length - 11));
                int ep0 = 0; EmitI64Expr(ps[0], ref ep0, 0);
                List<int> zJ = new List<int>();
                for (int pi = 1; pi < ps.Length; pi++) {
                    B(0x48, 0x85, 0xC0, 0x0F, 0x84); zJ.Add(text.Count); U32(0);
                    B(0x50); int epo = 0; EmitI64Expr(ps[pi], ref epo, 0); B(0x59, 0x48, 0x01, 0xC8);
                    if (pi < ps.Length - 1) B(0x48, 0x8B, 0x00);
                }
                B(0xE9); int pcOk = text.Count; U32(0);
                for (int z = 0; z < zJ.Count; z++) PatchRel32(zJ[z], text.Count);
                B(0x31, 0xC0); PatchRel32(pcOk, text.Count);
                B(0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; return;
            }
            if (IsWholeCall(expr, "call_ptr(")) {
                string[] ps = SplitArgs(expr.Substring(9, expr.Length - 10));
                B(0x48, 0x83, 0xEC, 0x50);
                for (int pi = 0; pi < ps.Length && pi < 5; pi++) {
                    int epc = 0; EmitI64Expr(ps[pi], ref epc, 0);
                    B(0x48, 0x89, 0x44, 0x24, (byte)(0x20 + pi * 8));
                }
                if (ps.Length >= 2) B(0x48, 0x8B, 0x4C, 0x24, 0x28);
                if (ps.Length >= 3) B(0x48, 0x8B, 0x54, 0x24, 0x30);
                if (ps.Length >= 4) B(0x4C, 0x8B, 0x44, 0x24, 0x38);
                if (ps.Length >= 5) B(0x4C, 0x8B, 0x4C, 0x24, 0x40);
                B(0x48, 0x8B, 0x44, 0x24, 0x20, 0xFF, 0xD0, 0x48, 0x83, 0xC4, 0x50);
                B(0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; return;
            }
            if (IsWholeCall(expr, "mem_protect(")) {
                string[] ps = SplitArgs(expr.Substring(12, expr.Length - 13));
                int ep0=0,ep1=0,ep2=0; EmitI64Expr(ps[0],ref ep0,0); B(0x50); EmitI64Expr(ps[1],ref ep1,0); B(0x50); EmitI64Expr(ps[2],ref ep2,0); B(0x41,0x89,0xC0,0x5A,0x59);
                B(0x4C, 0x8D, 0x0D); Rip(OLD_PROT_RVA); CallApi("VirtualProtect");
                B(0x89, 0xC0, 0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; return;
            }
            if (IsWholeCall(expr, "spawn_thread(")) {
                string[] ps = SplitArgs(expr.Substring(13, expr.Length - 14));
                int ep0=0; EmitI64Expr(ps[0],ref ep0,0); B(0x50);
                if (ps.Length >= 2) { int ep1=0; EmitI64Expr(ps[1],ref ep1,0); B(0x49,0x89,0xC1); } else B(0x45, 0x31, 0xC9);
                B(0x41, 0x58, 0x31, 0xC9, 0x31, 0xD2);
                B(0x48, 0xC7, 0x44, 0x24, 0x20, 0, 0, 0, 0, 0x48, 0xC7, 0x44, 0x24, 0x28, 0, 0, 0, 0);
                CallApi("CreateThread"); B(0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; return;
            }
            if (IsWholeCall(expr, "mem_diff(")) {
                string[] ps = SplitArgs(expr.Substring(9, expr.Length - 10));
                int ep0=0,ep1=0,ep2=0; EmitI64Expr(ps[0],ref ep0,0); B(0x50); EmitI64Expr(ps[1],ref ep1,0); B(0x50); EmitI64Expr(ps[2],ref ep2,0); B(0x49,0x89,0xC0,0x5A,0x59);
                B(0xE8); diffCalls.Add(text.Count); U32(0); B(0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; return;
            }
            if (IsWholeCall(expr, "mem_watch_poll(")) {
                LoadI32Eax(expr.Substring(15, expr.Length - 16)); B(0x89, 0xC1);
                B(0xE8); watchPollCalls.Add(text.Count); U32(0); B(0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; return;
            }
            if (IsWholeCall(expr, "mem_alloc(")) {
                int ep0 = 0; EmitI64Expr(expr.Substring(10, expr.Length - 11), ref ep0, 0);
                B(0x48, 0x89, 0xC2, 0x31, 0xC9, 0x41, 0xB8); U32(0x3000); B(0x41, 0xB9, 4, 0, 0, 0);
                CallApi("VirtualAlloc"); B(0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; return;
            }
            if (IsWholeCall(expr, "mem_rip_rel(")) {
                string[] ps = SplitArgs(expr.Substring(12, expr.Length - 13));
                int ep0 = 0, ep1 = 0; EmitI64Expr(ps[0], ref ep0, 0); B(0x50); EmitI64Expr(ps[1], ref ep1, 0);
                B(0x59, 0x48, 0x01, 0xC8, 0x48, 0x63, 0x08, 0x48, 0x83, 0xC0, 4, 0x48, 0x01, 0xC8, 0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; return;
            }
            if (IsWholeCall(expr, "mem_scan_next(")) {
                string[] ps = SplitArgs(expr.Substring(14, expr.Length - 15));
                int dRva = EmitPatDesc(ps[3], ln);
                int ep0 = 0, ep1 = 0, ep2 = 0; EmitI64Expr(ps[0], ref ep0, 0); B(0x50); EmitI64Expr(ps[1], ref ep1, 0); B(0x50); EmitI64Expr(ps[2], ref ep2, 0);
                B(0x49, 0x89, 0xC0, 0x5A, 0x59, 0x4C, 0x8D, 0x0D); Rip(dRva); B(0xE8); scanCalls.Add(text.Count); U32(0);
                B(0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; return;
            }
            if (IsWholeCall(expr, "mem_find_i32(") || IsWholeCall(expr, "mem_find_i64(")) {
                bool is64 = expr.StartsWith("mem_find_i64(");
                string[] ps = SplitArgs(expr.Substring(13, expr.Length - 14));
                int ep0 = 0, ep1 = 0, ep2 = 0; EmitI64Expr(ps[0], ref ep0, 0); B(0x50); EmitI64Expr(ps[1], ref ep1, 0); B(0x50); EmitI64Expr(ps[2], ref ep2, 0);
                B(0x49, 0x89, 0xC0, 0x5A, 0x59);
                B(0x48, 0x85, 0xC9, 0x0F, 0x84); int ff0 = text.Count; U32(0);
                B(0x48, 0x83, 0xFA, (byte)(is64 ? 8 : 4), 0x0F, 0x8C); int ff1 = text.Count; U32(0);
                B(0x48, 0x83, 0xEA, (byte)(is64 ? 8 : 4), 0x45, 0x31, 0xC9);
                int ffL = text.Count; B(0x4C, 0x39, 0xCA, 0x0F, 0x82); int ff2 = text.Count; U32(0);
                if (is64) B(0x4E, 0x39, 0x04, 0x09, 0x0F, 0x84); else B(0x46, 0x39, 0x04, 0x09, 0x0F, 0x84);
                int ffHit = text.Count; U32(0);
                B(0x49, 0xFF, 0xC1); JmpRel32Back(ffL);
                PatchRel32(ffHit, text.Count); B(0x4C, 0x89, 0xC8, 0xE9); int ffEnd = text.Count; U32(0);
                int ffFail = text.Count; PatchRel32(ff0, ffFail); PatchRel32(ff1, ffFail); PatchRel32(ff2, ffFail); B(0x48, 0xC7, 0xC0); U32(0xFFFFFFFFu);
                PatchRel32(ffEnd, text.Count); B(0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; return;
            }
            if (IsWholeCall(expr, "mem_scan_pattern(")) {
                string[] ps = SplitArgs(expr.Substring(17, expr.Length - 18));
                int dRva = EmitPatDesc(ps[2], ln);
                int ep0 = 0, ep1 = 0; EmitI64Expr(ps[0], ref ep0, 0); B(0x50); EmitI64Expr(ps[1], ref ep1, 0);
                B(0x48, 0x89, 0xC2, 0x59, 0x45, 0x31, 0xC0, 0x4C, 0x8D, 0x0D); Rip(dRva); B(0xE8); scanCalls.Add(text.Count); U32(0);
                B(0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; return;
            }
            if (expr == "ws_init()") {
                B(0xB9); U32(0x0202); B(0x48, 0x8D, 0x15); Rip(NET_BUF_RVA); CallApi("WSAStartup");
                B(0x48, 0x63, 0xC0, 0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; return;
            }
            if (expr == "tcp_socket()") {
                B(0xB9, 2, 0, 0, 0, 0xBA, 1, 0, 0, 0, 0x41, 0xB8, 6, 0, 0, 0); CallApi("socket");
                B(0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; return;
            }
            if (IsWholeCall(expr, "tcp_listen(")) {
                LoadI32Eax(expr.Substring(11, expr.Length - 12)); B(0x89, 0xC1); CallApi("htons");
                B(0x66, 0xC7, 0x05); RipImm(NET_ADDR_RVA, 2); B(2, 0);
                B(0x66, 0x89, 0x05); Rip(NET_ADDR_RVA + 2);
                B(0xC7, 0x05); RipImm(NET_ADDR_RVA + 4, 4); U32(0);
                B(0x48, 0xC7, 0x05); RipImm(NET_ADDR_RVA + 8, 4); U32(0);
                B(0xB9, 2, 0, 0, 0, 0xBA, 1, 0, 0, 0, 0x41, 0xB8, 6, 0, 0, 0); CallApi("socket");
                B(0x48, 0x89, 0x05); Rip(NET_SOCK_RVA);
                B(0x48, 0x83, 0xF8, 0xFF, 0x0F, 0x84); int lFail1 = text.Count; U32(0);
                B(0x48, 0x89, 0xC1); B(0x48, 0x8D, 0x15); Rip(NET_ADDR_RVA); B(0x41, 0xB8, 16, 0, 0, 0); CallApi("bind");
                B(0x85, 0xC0, 0x0F, 0x85); int lFail2 = text.Count; U32(0);
                B(0x48, 0x8B, 0x0D); Rip(NET_SOCK_RVA); B(0xBA, 16, 0, 0, 0); CallApi("listen");
                B(0x85, 0xC0, 0x0F, 0x85); int lFail3 = text.Count; U32(0);
                B(0x48, 0x8B, 0x05); Rip(NET_SOCK_RVA); B(0xE9); int lOk = text.Count; U32(0);
                PatchRel32(lFail2, text.Count); PatchRel32(lFail3, text.Count);
                B(0x48, 0x8B, 0x0D); Rip(NET_SOCK_RVA); CallApi("closesocket");
                PatchRel32(lFail1, text.Count); B(0x48, 0xC7, 0xC0); U32(0xFFFFFFFFu);
                PatchRel32(lOk, text.Count); B(0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; return;
            }
            if (IsWholeCall(expr, "tcp_accept(")) {
                LoadI64Rcx(expr.Substring(11, expr.Length - 12)); B(0x31, 0xD2, 0x45, 0x31, 0xC0); CallApi("accept");
                B(0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; return;
            }
            if (IsWholeCall(expr, "tcp_send(")) {
                string[] ps = SplitArgs(expr.Substring(9, expr.Length - 10));
                LoadI64Rcx(ps[0]); LoadI64Rax(ps[1]); B(0x48, 0x89, 0xC2); LoadI32Eax(ps[2]); B(0x41, 0x89, 0xC0, 0x45, 0x31, 0xC9);
                CallApi("send"); B(0x48, 0x63, 0xC0, 0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; return;
            }
            if (IsWholeCall(expr, "tcp_recv(")) {
                string[] ps = SplitArgs(expr.Substring(9, expr.Length - 10));
                LoadI64Rcx(ps[0]); LoadI64Rax(ps[1]); B(0x48, 0x89, 0xC2); LoadI32Eax(ps[2]); B(0x41, 0x89, 0xC0, 0x45, 0x31, 0xC9);
                CallApi("recv"); B(0x48, 0x63, 0xC0, 0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; return;
            }
            if (IsWholeCall(expr, "env_get(")) {
                string[] ps = SplitArgs(expr.Substring(8, expr.Length - 9)); int dm;
                int nRva = AddString(ps[0].Trim().Trim('"'), out dm, true);
                B(0x48, 0x8D, 0x0D); Rip(nRva);
                if (ps.Length >= 3) { LoadI64Rax(ps[1]); B(0x48, 0x89, 0xC2); LoadI32Eax(ps[2]); B(0x41, 0x89, 0xC0); }
                else { B(0x48, 0x8D, 0x15); Rip(ENV_BUF_RVA); B(0x41, 0xB8); U32(4095); }
                CallApi("GetEnvironmentVariableA"); B(0x89, 0xC0, 0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; return;
            }
            if (IsWholeCall(expr, "file_exists(")) {
                int dm; int pRva = AddString(expr.Substring(12, expr.Length - 13).Trim().Trim('"').Replace("\\\\", "\\"), out dm, true);
                B(0x48, 0x8D, 0x0D); Rip(pRva); B(0x31, 0xD2); B(0x4C, 0x8D, 0x05); Rip(FILE_ATTR_RVA);
                CallApi("GetFileAttributesExA"); B(0x85, 0xC0, 0x0F, 0x95, 0xC0, 0x0F, 0xB6, 0xC0, 0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; return;
            }
            if (IsWholeCall(expr, "file_size(")) {
                int dm; int pRva = AddString(expr.Substring(10, expr.Length - 11).Trim().Trim('"').Replace("\\\\", "\\"), out dm, true);
                B(0x48, 0x8D, 0x0D); Rip(pRva); B(0x31, 0xD2); B(0x4C, 0x8D, 0x05); Rip(FILE_ATTR_RVA);
                CallApi("GetFileAttributesExA"); B(0x85, 0xC0, 0x0F, 0x84); int fsFail = text.Count; U32(0);
                B(0x8B, 0x05); Rip(FILE_ATTR_RVA + 28); B(0x48, 0xC1, 0xE0, 32);
                B(0x8B, 0x0D); Rip(FILE_ATTR_RVA + 32); B(0x48, 0x09, 0xC8); B(0xE9); int fsOk = text.Count; U32(0);
                PatchRel32(fsFail, text.Count); B(0x48, 0xC7, 0xC0); U32(0xFFFFFFFFu);
                PatchRel32(fsOk, text.Count); B(0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; return;
            }
            if (IsWholeCall(expr, "hash64(")) {
                int ep=0; EmitI64Expr(expr.Substring(7, expr.Length - 8), ref ep, 0);
                B(0x48, 0x89, 0xC1, 0x48, 0xC1, 0xE9, 30, 0x48, 0x31, 0xC8);
                B(0x48, 0xB9); U64(0xBF58476D1CE4E5B9UL); B(0x48, 0x0F, 0xAF, 0xC1);
                B(0x48, 0x89, 0xC1, 0x48, 0xC1, 0xE9, 27, 0x48, 0x31, 0xC8);
                B(0x48, 0xB9); U64(0x94D049BB133111EBUL); B(0x48, 0x0F, 0xAF, 0xC1);
                B(0x48, 0x89, 0xC1, 0x48, 0xC1, 0xE9, 31, 0x48, 0x31, 0xC8);
                B(0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; return;
            }
            if (IsWholeCall(expr, "mem_r16("))  { int ep=0; EmitI64Expr(expr.Substring(8,expr.Length-9).Trim(),ref ep,0); B(0x48,0x0F,0xB7,0x00,0x48,0x89,0x05); Rip(dst.Rva); cachedRaxRva=dst.Rva; return; }
            if (IsWholeCall(expr, "mem_ri8("))  { int ep=0; EmitI64Expr(expr.Substring(8,expr.Length-9).Trim(),ref ep,0); B(0x48,0x0F,0xBE,0x00,0x48,0x89,0x05); Rip(dst.Rva); cachedRaxRva=dst.Rva; return; }
            if (IsWholeCall(expr, "mem_ri16(")) { int ep=0; EmitI64Expr(expr.Substring(9,expr.Length-10).Trim(),ref ep,0); B(0x48,0x0F,0xBF,0x00,0x48,0x89,0x05); Rip(dst.Rva); cachedRaxRva=dst.Rva; return; }
            if (IsWholeCall(expr, "mem_ri32(")) { int ep=0; EmitI64Expr(expr.Substring(9,expr.Length-10).Trim(),ref ep,0); B(0x48,0x63,0x00,0x48,0x89,0x05); Rip(dst.Rva); cachedRaxRva=dst.Rva; return; }
            if (IsWholeCall(expr, "mem_r64(")) { int ep=0; EmitI64Expr(expr.Substring(8,expr.Length-9).Trim(),ref ep,0); B(0x48,0x8B,0x00,0x48,0x89,0x05); Rip(dst.Rva); cachedRaxRva=dst.Rva; return; }
            if (expr == "rand()") {
                B(0x48, 0x8B, 0x05); Rip(RNG_RVA); B(0x48, 0x89, 0xC1, 0x48, 0xC1, 0xE9, 0x0C, 0x48, 0x31, 0xC8);
                B(0x48, 0x89, 0xC1, 0x48, 0xC1, 0xE1, 0x19, 0x48, 0x31, 0xC8); B(0x48, 0x89, 0xC1, 0x48, 0xC1, 0xE9, 0x1B, 0x48, 0x31, 0xC8);
                B(0x48, 0x89, 0x05); Rip(RNG_RVA); B(0x48, 0x25, 0xFF, 0xFF, 0xFF, 0x7F, 0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; return;
            }
            if (expr == "mouse_x()" || expr == "mouse_y()") {
                B(0x48, 0x8D, 0x0D); Rip(PT_RVA); CallApi("GetCursorPos");
                B(0x48, 0x8B, 0x0D); Rip(HWND_RVA); B(0x48, 0x8D, 0x15); Rip(PT_RVA); CallApi("ScreenToClient");
                B(0x48, 0x63, 0x05); Rip(expr == "mouse_x()" ? PT_RVA : PT_RVA + 4); B(0x48, 0x89, 0x05); Rip(dst.Rva); return;
            }
            if (expr == "mouse_down()") {
                CallApi("GetForegroundWindow"); B(0x48, 0x3B, 0x05); Rip(HWND_RVA); B(0x0F, 0x84); int okM = text.Count; U32(0);
                B(0x48, 0xC7, 0x05); RipImm(dst.Rva, 4); U32(0); B(0xE9); int endM = text.Count; U32(0);
                PatchRel32(okM, text.Count); B(0xB9, 1, 0, 0, 0); CallApi("GetAsyncKeyState");
                B(0x0F, 0xB7, 0xC0, 0xC1, 0xE8, 0x0F, 0x48, 0x89, 0x05); Rip(dst.Rva); PatchRel32(endM, text.Count); return;
            }
            if (expr.StartsWith("key(")) {
                CallApi("GetForegroundWindow"); B(0x48, 0x3B, 0x05); Rip(HWND_RVA); B(0x0F, 0x84); int okK = text.Count; U32(0);
                B(0x48, 0xC7, 0x05); RipImm(dst.Rva, 4); U32(0); B(0xE9); int endK = text.Count; U32(0);
                PatchRel32(okK, text.Count); B(0xB9); U32((uint)ParseVk(expr.Substring(4, expr.Length - 5))); CallApi("GetAsyncKeyState");
                B(0x0F, 0xB7, 0xC0, 0xC1, 0xE8, 0x0F, 0x48, 0x89, 0x05); Rip(dst.Rva); PatchRel32(endK, text.Count); return;
            }
            int fcp0=expr.IndexOf((char)40); if(fcp0>0&&expr.EndsWith(")")){string cnm=expr.Substring(0,fcp0).Trim();bool me=true;int pd=0;for(int pi=fcp0;pi<expr.Length;pi++){if(expr[pi]==40)pd++;else if(expr[pi]==41){pd--;if(pd==0&&pi<expr.Length-1){me=false;break;}}}if(me&&(fnOffsets.ContainsKey(cnm)||declaredFns.Contains(cnm))){string ab=expr.Substring(fcp0+1,expr.Length-fcp0-2).Trim();EmitFnCall(cnm,ab);B(0x48,0x89,0x05);Rip(dst.Rva);cachedRaxRva=dst.Rva;return;}} bool isCmp=expr.IndexOf((char)40)>=0||expr.IndexOf((char)41)>=0;if(!isCmp){int oc=0;for(int ci=1;ci<expr.Length;ci++){char ch=expr[ci];if(ch==43||ch==45||ch==42||ch==47||ch==37||ch==38||ch==124||ch==94)oc++;}if(oc>=2)isCmp=true;if(!isCmp&&expr.StartsWith("-")){long tn;if(!long.TryParse(expr,out tn))isCmp=true;}}if(isCmp){int ep=0;EmitI64Expr(expr,ref ep,0);B(0x48,0x89,0x05);Rip(dst.Rva);cachedRaxRva=dst.Rva;optCount++;return;} string[] ops = new string[] { "<<", ">>", "+", "-", "*", "/", "%", "&", "|", "^" };
            for (int oi = 0; oi < ops.Length; oi++) {
                int idx = expr.IndexOf(ops[oi]);
                if (idx > 0) {
                    string lt = expr.Substring(0, idx).Trim(), rt = expr.Substring(idx + ops[oi].Length).Trim();
                    long lc, rc, p2;
                    if (!vars.ContainsKey(lt) && !vars.ContainsKey(rt) && long.TryParse(lt, out lc) && long.TryParse(rt, out rc)) {
                        if ((ops[oi] == "/" || ops[oi] == "%") && rc == 0) warnings.Add(srcFile + ":" + ln + ": warning[W003]: division by zero");
                        long fv = (ops[oi]=="+")?lc+rc:(ops[oi]=="-")?lc-rc:(ops[oi]=="*")?lc*rc:(ops[oi]=="/")?(rc!=0?lc/rc:0):(ops[oi]=="%")?(rc!=0?lc%rc:0):(ops[oi]=="&")?lc&rc:(ops[oi]=="|")?lc|rc:(ops[oi]=="^")?lc^rc:(ops[oi]=="<<")?lc<<(int)rc:lc>>(int)rc;
                        EmitImm64Rax(fv); B(0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; optCount++; return;
                    }
                    if ((ops[oi] == "+" || ops[oi] == "-" || ops[oi] == "|" || ops[oi] == "^") && !vars.ContainsKey(rt) && long.TryParse(rt, out p2) && p2 == 0) {
                        LoadI64Rax(lt); B(0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; optCount++; return;
                    }
                    if ((ops[oi] == "*" || ops[oi] == "&") && !vars.ContainsKey(rt) && long.TryParse(rt, out p2) && p2 == 0) {
                        B(0x31, 0xC0, 0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = -1; optCount++; return;
                    }
                    if (ops[oi] == "*" && !vars.ContainsKey(rt) && long.TryParse(rt, out p2)) {
                        if (p2 > 0 && (p2 & (p2 - 1)) == 0) { int sh = 0; while ((1L << sh) < p2) sh++; LoadI64Rax(lt); if (sh > 0) B(0x48, 0xC1, 0xE0, (byte)sh); B(0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; optCount++; return; }
                        if (p2 == 3 || p2 == 5 || p2 == 9) { LoadI64Rax(lt); B(0x48, 0x8D, 0x04, (byte)(p2==3?0x40:p2==5?0x80:0xC0)); B(0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; optCount++; return; }
                    }
                    if (ops[oi] == "/" && !vars.ContainsKey(rt) && long.TryParse(rt, out p2)) {
                        if (p2 == 0) warnings.Add(srcFile + ":" + ln + ": warning[W003]: division by zero");
                        if (p2 > 1 && (p2 & (p2 - 1)) == 0) { int sh = 0; while ((1L << sh) < p2) sh++; LoadI64Rax(lt); B(0x48, 0x99); if (p2-1<=127) B(0x83,0xE2,(byte)(p2-1)); else { B(0x81,0xE2); U32((uint)(p2-1)); } B(0x48,0x01,0xD0,0x48,0xC1,0xF8,(byte)sh,0x48,0x89,0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva; optCount++; return; }
                    }
                    if(lt==dst.Name&&ops[oi]=="+"){long ai;if(!vars.ContainsKey(rt)&&long.TryParse(rt,out ai)){if(ai==1){B(0x48,0xFF,0x05);Rip(dst.Rva);if(cachedRaxRva==dst.Rva)cachedRaxRva=-1;optCount++;return;}if(ai>=-128&&ai<=127){B(0x48,0x83,0x05);RipImm(dst.Rva,1);B((byte)(sbyte)ai);if(cachedRaxRva==dst.Rva)cachedRaxRva=-1;optCount++;return;}}else if(vars.ContainsKey(rt)){LoadI64Rax(rt);B(0x48,0x01,0x05);Rip(dst.Rva);if(cachedRaxRva==dst.Rva)cachedRaxRva=-1;optCount++;return;}}if(lt==dst.Name&&ops[oi]=="-"){long si;if(!vars.ContainsKey(rt)&&long.TryParse(rt,out si)){if(si==1){B(0x48,0xFF,0x0D);Rip(dst.Rva);if(cachedRaxRva==dst.Rva)cachedRaxRva=-1;optCount++;return;}if(si>=-128&&si<=127){B(0x48,0x83,0x2D);RipImm(dst.Rva,1);B((byte)(sbyte)si);if(cachedRaxRva==dst.Rva)cachedRaxRva=-1;optCount++;return;}}else if(vars.ContainsKey(rt)){LoadI64Rax(rt);B(0x48,0x29,0x05);Rip(dst.Rva);if(cachedRaxRva==dst.Rva)cachedRaxRva=-1;optCount++;return;}}LoadI64Rax(lt); LoadI64Rcx(rt);
                    if (ops[oi] == "+") B(0x48, 0x01, 0xC8); else if (ops[oi] == "-") B(0x48, 0x29, 0xC8);
                    else if (ops[oi] == "*") B(0x48, 0x0F, 0xAF, 0xC1); else if (ops[oi] == "/") B(0x48, 0x99, 0x48, 0xF7, 0xF9);
                    else if (ops[oi] == "%") B(0x48, 0x99, 0x48, 0xF7, 0xF9, 0x48, 0x89, 0xD0); else if (ops[oi] == "&") B(0x48, 0x21, 0xC8);
                    else if (ops[oi] == "|") B(0x48, 0x09, 0xC8); else if (ops[oi] == "^") B(0x48, 0x31, 0xC8);
                    else if (ops[oi] == "<<") B(0x48, 0xD3, 0xE0); else if (ops[oi] == ">>") B(0x48, 0xD3, 0xF8); cachedRaxRva = dst.Rva;
                    B(0x48, 0x89, 0x05); Rip(dst.Rva); return;
                }
            }
            if (vars.ContainsKey(expr) && vars[expr].BaseType == "f64") { warnings.Add(srcFile + ":" + ln + ": warning[W005]: narrowing conversion f64 -> i64 truncates fractional part"); MovsdLoad(0, vars[expr].Rva); B(0xF2, 0x48, 0x0F, 0x2C, 0xC0); } else LoadI64Rax(expr); B(0x48, 0x89, 0x05); Rip(dst.Rva); cachedRaxRva = dst.Rva;
        } else if (dst.BaseType == "f64") {
            if (TryEmitAiF64Expr(dst, expr, ln)) return; if (IsWholeCall(expr, "nn_dot_f32(")) {
                string[] ps = SplitArgs(expr.Substring(11, expr.Length - 12));
                int ep0=0,ep1=0; EmitI64Expr(ps[0],ref ep0,0); B(0x50); EmitI64Expr(ps[1],ref ep1,0); B(0x49,0x89,0xC1,0x41,0x58);
                B(0x4D, 0x85, 0xC0, 0x0F, 0x84); int spN0 = text.Count; U32(0);
                B(0x4D, 0x85, 0xC9, 0x0F, 0x84); int spN1 = text.Count; U32(0);
                int ep2=0; EmitI64Expr(ps[2],ref ep2,0); B(0x48,0x89,0xC1);
                B(0x48, 0x85, 0xC9, 0x0F, 0x8E); int spN2 = text.Count; U32(0);
                B(0xC5, 0xEC, 0x57, 0xD2);
                int ndL = text.Count; B(0x48, 0x83, 0xF9, 8, 0x0F, 0x82); int ndEnd = text.Count; U32(0);
                B(0xC4, 0xC1, 0x7C, 0x10, 0x00, 0xC4, 0xC1, 0x7C, 0x10, 0x09, 0xC4, 0xE2, 0x7D, 0xB8, 0xD1);
                B(0x49, 0x83, 0xC0, 32, 0x49, 0x83, 0xC1, 32, 0x48, 0x83, 0xE9, 8); JmpRel32Back(ndL);
                PatchRel32(ndEnd, text.Count);
                B(0xC4, 0xE3, 0x7D, 0x19, 0xD0, 1, 0xC5, 0xF8, 0x58, 0xC2, 0xC5, 0xFB, 0x7C, 0xC0, 0xC5, 0xFB, 0x7C, 0xC0);
                B(0x48, 0x85, 0xC9, 0x0F, 0x84); int ndDone = text.Count; U32(0);
                int ndSc = text.Count;
                B(0xC4, 0xC1, 0x7A, 0x10, 0x08, 0xC4, 0xC1, 0x72, 0x59, 0x09, 0xC5, 0xFA, 0x58, 0xC1);
                B(0x49, 0x83, 0xC0, 4, 0x49, 0x83, 0xC1, 4, 0x48, 0xFF, 0xC9); JnzRel32Back(ndSc);
                PatchRel32(ndDone, text.Count); B(0xC5, 0xFA, 0x5A, 0xC0); Vzeroupper();
                B(0xE9); int ndOk = text.Count; U32(0);
                PatchRel32(spN0, text.Count); PatchRel32(spN1, text.Count); PatchRel32(spN2, text.Count);
                B(0x66, 0x0F, 0x57, 0xC0);
                PatchRel32(ndOk, text.Count); MovsdStore(0, dst.Rva); usedAvx = true; cachedRaxRva = -1; return;
            }
            if (IsWholeCall(expr, "simd_sum_f32(")) {
                string[] ps = SplitArgs(expr.Substring(13, expr.Length - 14));
                int ep0=0,ep1=0; EmitI64Expr(ps[0],ref ep0,0); B(0x50); EmitI64Expr(ps[1],ref ep1,0); B(0x59);
                B(0xC5, 0xF4, 0x57, 0xC9); // vxorps ymm1,ymm1,ymm1
                B(0x48, 0x85, 0xC9, 0x0F, 0x84); int ssN0 = text.Count; U32(0);
                B(0x48, 0x85, 0xC0, 0x0F, 0x8E); int ssN1 = text.Count; U32(0);
                int sVec = text.Count; B(0x48, 0x83, 0xF8, 8, 0x0F, 0x82); int sTail = text.Count; U32(0);
                B(0xC5, 0xFC, 0x10, 0x01, 0xC5, 0xF4, 0x58, 0xC8, 0x48, 0x83, 0xC1, 32, 0x48, 0x83, 0xE8, 8); JmpRel32Back(sVec);
                PatchRel32(sTail, text.Count); B(0x48, 0x85, 0xC0, 0x0F, 0x84); int sRed = text.Count; U32(0);
                int sSc = text.Count; B(0xC5, 0xF2, 0x58, 0x09, 0x48, 0x83, 0xC1, 4, 0x48, 0xFF, 0xC8); JnzRel32Back(sSc);
                PatchRel32(sRed, text.Count); PatchRel32(ssN0, text.Count); PatchRel32(ssN1, text.Count);
                B(0xC4, 0xE3, 0x7D, 0x19, 0xC8, 1, 0xC5, 0xF8, 0x58, 0xC1, 0xC5, 0xFB, 0x7C, 0xC0, 0xC5, 0xFB, 0x7C, 0xC0, 0xC5, 0xFA, 0x5A, 0xC0);
                Vzeroupper(); MovsdStore(0, dst.Rva); usedAvx = true; cachedRaxRva = -1; return;
            }
            double sciLit;
            if (double.TryParse(expr, NumberStyles.Float, CultureInfo.InvariantCulture, out sciLit)) {
                MovsdLoad(0, AddConstF64(sciLit)); MovsdStore(0, dst.Rva); return;
            }
            bool fc = expr.IndexOf((char)40) >= 0 || expr.IndexOf((char)41) >= 0;
            if (!fc) {
                int oc = 0; for (int ci = 1; ci < expr.Length; ci++) { char ch = expr[ci]; if (ch==43||ch==45||ch==42||ch==47) oc++; }
                if (oc >= 2) fc = true;
                if (!fc && expr.StartsWith("-")) { double td; if (!double.TryParse(expr, NumberStyles.Float, CultureInfo.InvariantCulture, out td)) fc = true; }
            }
            if (fc) { int ep = 0; EmitF64Expr(expr, ref ep, 0); MovsdStore(0, dst.Rva); optCount++; return; }
            string[] ops = new string[] { "+", "-", "*", "/" };
            for (int oi = 0; oi < ops.Length; oi++) {
                int idx = expr.IndexOf(ops[oi]);
                if (idx > 0) {
                    string ls = expr.Substring(0, idx).Trim(), rs = expr.Substring(idx + 1).Trim();
                    double dl, dr;
                    if (!vars.ContainsKey(ls) && !vars.ContainsKey(rs) && double.TryParse(ls, NumberStyles.Float, CultureInfo.InvariantCulture, out dl) && double.TryParse(rs, NumberStyles.Float, CultureInfo.InvariantCulture, out dr)) {
                        double fv = (ops[oi]=="+")?dl+dr:(ops[oi]=="-")?dl-dr:(ops[oi]=="*")?dl*dr:(dr!=0?dl/dr:0);
                        MovsdLoad(0, AddConstF64(fv)); MovsdStore(0, dst.Rva); return;
                    }
                    LoadF64Op(0, ls); LoadF64Op(1, rs);
                    if (ops[oi] == "+") AddSd(0, 1); if (ops[oi] == "-") SubSd(0, 1); if (ops[oi] == "*") MulSd(0, 1); if (ops[oi] == "/") DivSd(0, 1);
                    MovsdStore(0, dst.Rva); return;
                }
            }
            LoadF64Op(0, expr); MovsdStore(0, dst.Rva);
        } else if (dst.BaseType == "v3x8f") {
            string[] ps = SplitArgs(expr.Substring(expr.IndexOf('(') + 1, expr.Length - expr.IndexOf('(') - 2));
            double dx = double.Parse(ps[0], CultureInfo.InvariantCulture), dy = double.Parse(ps[1], CultureInfo.InvariantCulture), dz = double.Parse(ps[2], CultureInfo.InvariantCulture);
            if (dst.IsUnit) CheckUnitVec(dx, dy, dz, ln);
            VmovupsLoad(0, AddConstF32x8((float)dx)); VmovupsLoad(1, AddConstF32x8((float)dy)); VmovupsLoad(2, AddConstF32x8((float)dz));
            VmovupsStore(0, dst.Rva); VmovupsStore(1, dst.Rva + 32); VmovupsStore(2, dst.Rva + 64); Vzeroupper();
        } else if (dst.BaseType == "v3x4") {
            string[] ps = SplitArgs(expr.Substring(expr.IndexOf('(') + 1, expr.Length - expr.IndexOf('(') - 2));
            double dx = double.Parse(ps[0], CultureInfo.InvariantCulture), dy = double.Parse(ps[1], CultureInfo.InvariantCulture), dz = double.Parse(ps[2], CultureInfo.InvariantCulture);
            if (dst.IsUnit) CheckUnitVec(dx, dy, dz, ln);
            VmovupdLoad(0, AddConstF64x4(dx)); VmovupdLoad(1, AddConstF64x4(dy)); VmovupdLoad(2, AddConstF64x4(dz));
            VmovupdStore(0, dst.Rva); VmovupdStore(1, dst.Rva + 32); VmovupdStore(2, dst.Rva + 64); Vzeroupper();
        } else if (dst.BaseType == "v3") {
            if (expr.StartsWith("v3(") || expr.StartsWith("unit(")) {
                string[] ps = SplitArgs(expr.Substring(expr.IndexOf('(') + 1, expr.Length - expr.IndexOf('(') - 2));
                double dx = double.Parse(ps[0], CultureInfo.InvariantCulture), dy = double.Parse(ps[1], CultureInfo.InvariantCulture), dz = double.Parse(ps[2], CultureInfo.InvariantCulture);
                if (dst.IsUnit) CheckUnitVec(dx, dy, dz, ln);
                LoadF64Op(0, ps[0]); LoadF64Op(1, ps[1]); LoadF64Op(2, ps[2]); StoreV3(0, 1, 2, dst);
            } else if (expr.StartsWith("norm(")) {
                LoadV3(0, 1, 2, vars[expr.Substring(5, expr.Length - 6).Trim()]);
                MovApd(3, 0); MulSd(3, 0); MovApd(4, 1); MulSd(4, 1); AddSd(3, 4); MovApd(4, 2); MulSd(4, 2); AddSd(3, 4);
                SqrtSd(3, 3); DivSd(0, 3); DivSd(1, 3); DivSd(2, 3); StoreV3(0, 1, 2, dst);
            } else if (expr.StartsWith("refl(")) {
                string[] ps = SplitArgs(expr.Substring(5, expr.Length - 6)); RequireUnit(ps[1], ln);
                LoadV3(0, 1, 2, vars[ps[0]]); LoadV3(3, 4, 5, vars[ps[1]]); MovsdLoad(7, constTwoRva);
                Vmulsd(6, 0, 3, false); Vfmadd231sd(6, 1, 4, false); Vfmadd231sd(6, 2, 5, false); Vmulsd(6, 6, 7, false);
                Vfnmadd231sd(0, 3, 6, false); Vfnmadd231sd(1, 4, 6, false); Vfnmadd231sd(2, 5, 6, false);
                StoreV3(0, 1, 2, dst); Vzeroupper(); usedAvx = true;
            } else throw RichErr(ln, "E004", "invalid v3 expression '" + expr + "'", expr, "use v3(x,y,z), unit(x,y,z), norm(v) or refl(d,n)");
        }
    }
    void VmovupdLoad(int d, int rva) { Vex3(1,0,1,1,d,0,0,0x10,0x05|((d&7)<<3)); Rip(rva); }
    void VmovupdStore(int s, int rva) { Vex3(1,0,1,1,s,0,0,0x11,0x05|((s&7)<<3)); Rip(rva); }
    void EmitLoadGlProc(string name, int idx) {
        int d; int nRva = AddString(name, out d, true);
        B(0x48, 0x8D, 0x0D); Rip(nRva); CallApi("wglGetProcAddress");
        B(0x48, 0x89, 0x05); Rip(GL_PROCS_RVA + idx * 8);
    }

    void EmitShaderReloadHelper() {
        if (shaderReloadCalls.Count == 0 || lastShaderPathRva == 0) return;
        AlignText(16); int off = text.Count;
        for (int i = 0; i < shaderReloadCalls.Count; i++) PatchRel32(shaderReloadCalls[i], off);
        B(0x41, 0x54, 0x41, 0x55, 0x41, 0x56, 0x48, 0x83, 0xEC, 0x40);
        B(0x48, 0x8D, 0x0D); Rip(lastShaderPathRva); B(0xBA); U32(0x80000000); B(0x41, 0xB8, 1, 0, 0, 0, 0x45, 0x31, 0xC9);
        B(0x48, 0xC7, 0x44, 0x24, 0x20, 3, 0, 0, 0, 0x48, 0xC7, 0x44, 0x24, 0x28, 0x80, 0, 0, 0, 0x48, 0xC7, 0x44, 0x24, 0x30, 0, 0, 0, 0);
        CallApi("CreateFileA"); B(0x48, 0x83, 0xF8, 0xFF, 0x0F, 0x84); int failOpen = text.Count; U32(0);
        B(0x49, 0x89, 0xC4, 0x48, 0x89, 0xC1); B(0x48, 0x8D, 0x15); Rip(SHADER_BUF_RVA);
        B(0x41, 0xB8); U32(65534); B(0x4C, 0x8D, 0x0D); Rip(WRITTEN_RVA);
        B(0x48, 0xC7, 0x44, 0x24, 0x20, 0, 0, 0, 0); CallApi("ReadFile");
        B(0x8B, 0x05); Rip(WRITTEN_RVA); B(0x48, 0x8D, 0x15); Rip(SHADER_BUF_RVA); B(0xC6, 0x04, 0x02, 0x00);
        B(0x4C, 0x89, 0xE1); CallApi("CloseHandle");
        B(0x48, 0x8D, 0x05); Rip(SHADER_BUF_RVA); B(0x48, 0x89, 0x05); Rip(GL_SRC_PTR_RVA);
        B(0xB9); U32(0x8B31); CallGlProc(GP_CREATESHADER); B(0x49, 0x89, 0xC5);
        B(0x4C, 0x89, 0xE9, 0xBA, 1, 0, 0, 0); B(0x4C, 0x8D, 0x05); Rip(vsSrcPtrRva); B(0x45, 0x31, 0xC9); CallGlProc(GP_SHADERSRC);
        B(0x4C, 0x89, 0xE9); CallGlProc(GP_COMPILESHADER);
        B(0xB9); U32(0x8B30); CallGlProc(GP_CREATESHADER); B(0x49, 0x89, 0xC6);
        B(0x4C, 0x89, 0xF1, 0xBA, 1, 0, 0, 0); B(0x4C, 0x8D, 0x05); Rip(GL_SRC_PTR_RVA); B(0x45, 0x31, 0xC9); CallGlProc(GP_SHADERSRC);
        B(0x4C, 0x89, 0xF1); CallGlProc(GP_COMPILESHADER);
        B(0x4C, 0x89, 0xF1); B(0xBA); U32(0x8B81); B(0x4C, 0x8D, 0x05); Rip(WRITTEN_RVA); CallGlProc(GP_GETSHADERIV);
        B(0x83, 0x3D); RipImm(WRITTEN_RVA, 1); B(0x00); B(0x0F, 0x85); int okComp = text.Count; U32(0);
        B(0x4C, 0x89, 0xF1); B(0xBA); U32(1023); B(0x4C, 0x8D, 0x05); Rip(WRITTEN_RVA); B(0x4C, 0x8D, 0x0D); Rip(SHADER_LOG_RVA); CallGlProc(GP_GETSHADERLOG);
        B(0x83, 0x3D); RipImm(ERR_SHOWN_RVA, 1); B(0x00); B(0x0F, 0x85); int skMsg = text.Count; U32(0);
        B(0xC7, 0x05); RipImm(ERR_SHOWN_RVA, 4); U32(1);
        B(0x31, 0xC9); B(0x48, 0x8D, 0x15); Rip(SHADER_LOG_RVA); B(0x4C, 0x8D, 0x05); Rip(errTitleRva);
        B(0x41, 0xB9, 0x10, 0, 0, 0); CallApi("MessageBoxA"); PatchRel32(skMsg, text.Count); B(0xE9); int doneFail = text.Count; U32(0);
        PatchRel32(okComp, text.Count);
        B(0x48, 0x8B, 0x0D); Rip(GL_PROG_RVA); B(0x48, 0x85, 0xC9, 0x0F, 0x84); int skDel = text.Count; U32(0);
        CallGlProc(GP_DELPROG); PatchRel32(skDel, text.Count);
        CallGlProc(GP_CREATEPROG); B(0x48, 0x89, 0x05); Rip(GL_PROG_RVA);
        B(0x48, 0x89, 0xC1, 0x4C, 0x89, 0xEA); CallGlProc(GP_ATTACH);
        B(0x48, 0x8B, 0x0D); Rip(GL_PROG_RVA); B(0x4C, 0x89, 0xF2); CallGlProc(GP_ATTACH);
        B(0x48, 0x8B, 0x0D); Rip(GL_PROG_RVA); CallGlProc(GP_LINK);
        B(0x48, 0x8B, 0x0D); Rip(GL_PROG_RVA); B(0x48, 0x8D, 0x15); Rip(uTRva); CallGlProc(GP_GETUNILOC); B(0x89, 0x05); Rip(GL_LOC_TIME_RVA);
        B(0x48, 0x8B, 0x0D); Rip(GL_PROG_RVA); B(0x48, 0x8D, 0x15); Rip(uRRva); CallGlProc(GP_GETUNILOC); B(0x89, 0x05); Rip(GL_LOC_RES_RVA);
        B(0x48, 0x8B, 0x0D); Rip(GL_PROG_RVA); B(0x48, 0x8D, 0x15); Rip(uMRva); CallGlProc(GP_GETUNILOC); B(0x89, 0x05); Rip(GL_LOC_MOUSE_RVA);
        B(0x48, 0x8B, 0x0D); Rip(GL_PROG_RVA); B(0x48, 0x8D, 0x15); Rip(uPRva); CallGlProc(GP_GETUNILOC); B(0x89, 0x05); Rip(GL_LOC_PARAM_RVA);
        B(0xC7, 0x05); RipImm(ERR_SHOWN_RVA, 4); U32(0); B(0xE9); int okEnd = text.Count; U32(0);
        PatchRel32(failOpen, text.Count);
        B(0x83, 0x3D); RipImm(ERR_SHOWN_RVA, 1); B(0x00); B(0x0F, 0x85); int skMiss = text.Count; U32(0);
        B(0xC7, 0x05); RipImm(ERR_SHOWN_RVA, 4); U32(1);
        B(0x31, 0xC9); B(0x48, 0x8D, 0x15); Rip(missingShaderRva); B(0x4C, 0x8D, 0x05); Rip(errTitleRva);
        B(0x41, 0xB9, 0x10, 0, 0, 0); CallApi("MessageBoxA"); PatchRel32(skMiss, text.Count);
        int retOff = text.Count; PatchRel32(doneFail, retOff); PatchRel32(okEnd, retOff); B(0x48, 0x83, 0xC4, 0x40, 0x41, 0x5E, 0x41, 0x5D, 0x41, 0x5C, 0xC3);
    }

    void EmitGpuRectHelper() {
        if (gpuRectCalls.Count == 0 && gpuTextCalls.Count == 0 && fpsHudCalls.Count == 0) return;
        AlignText(16); int off = text.Count;
        for (int i = 0; i < gpuRectCalls.Count; i++) PatchRel32(gpuRectCalls[i], off);
        B(0x8B, 0x05); Rip(GL_VCOUNT_RVA); B(0x3D); U32(262134); B(0x0F, 0x83); int sk = text.Count; U32(0);
        B(0x4C, 0x8D, 0x05); Rip(GL_VERT_RVA); B(0x4D, 0x8D, 0x04, 0xC0);
        B(0x4C, 0x8D, 0x0D); Rip(GL_COL_RVA);  B(0x4D, 0x8D, 0x0C, 0x81);
        B(0x8B, 0x05); Rip(RECT_X0_RVA); B(0xF3, 0x0F, 0x2A, 0xC0);
        B(0x8B, 0x05); Rip(RECT_Y0_RVA); B(0xF3, 0x0F, 0x2A, 0xC8);
        B(0x8B, 0x05); Rip(RECT_W_RVA);  B(0xF3, 0x0F, 0x2A, 0xD0, 0xF3, 0x0F, 0x58, 0xD0);
        B(0x8B, 0x05); Rip(RECT_H_RVA);  B(0xF3, 0x0F, 0x2A, 0xD8, 0xF3, 0x0F, 0x58, 0xD9);
        B(0xF3, 0x41, 0x0F, 0x11, 0x40, 0x00, 0xF3, 0x41, 0x0F, 0x11, 0x48, 0x04);
        B(0xF3, 0x41, 0x0F, 0x11, 0x50, 0x08, 0xF3, 0x41, 0x0F, 0x11, 0x48, 0x0C);
        B(0xF3, 0x41, 0x0F, 0x11, 0x50, 0x10, 0xF3, 0x41, 0x0F, 0x11, 0x58, 0x14);
        B(0xF3, 0x41, 0x0F, 0x11, 0x40, 0x18, 0xF3, 0x41, 0x0F, 0x11, 0x48, 0x1C);
        B(0xF3, 0x41, 0x0F, 0x11, 0x50, 0x20, 0xF3, 0x41, 0x0F, 0x11, 0x58, 0x24);
        B(0xF3, 0x41, 0x0F, 0x11, 0x40, 0x28, 0xF3, 0x41, 0x0F, 0x11, 0x58, 0x2C);
        B(0x8B, 0x05); Rip(RECT_C_RVA); B(0x0F, 0xC8, 0xC1, 0xE8, 0x08, 0x0D, 0x00, 0x00, 0x00, 0xFF);
        B(0x41, 0x89, 0x41, 0x00, 0x41, 0x89, 0x41, 0x04, 0x41, 0x89, 0x41, 0x08);
        B(0x41, 0x89, 0x41, 0x0C, 0x41, 0x89, 0x41, 0x10, 0x41, 0x89, 0x41, 0x14);
        B(0x83, 0x05); RipImm(GL_VCOUNT_RVA, 1); B(0x06); PatchRel32(sk, text.Count); B(0xC3);
    }

    void EmitGpuTextHelper() {
        if (gpuTextCalls.Count == 0 && fpsHudCalls.Count == 0) return;
        AlignText(16); int off = text.Count;
        for (int i = 0; i < gpuTextCalls.Count; i++) PatchRel32(gpuTextCalls[i], off);
        B(0x83, 0x3D); RipImm(FONT_READY_RVA, 1); B(0); B(0x0F, 0x84); int fbBmp = text.Count; U32(0);
        B(0x8B, 0x05); Rip(HUD_X_RVA); B(0x89, 0x05); Rip(TXT_CURX_RVA);
        B(0xC7, 0x05); RipImm(HUD_CI_RVA, 4); U32(0);
        int smL = text.Count;
        B(0x8B, 0x05); Rip(TXT_VCOUNT_RVA); B(0x3D); U32(31900); B(0x0F, 0x83); int smEnd1 = text.Count; U32(0);
        B(0x4C, 0x8B, 0x15); Rip(HUD_PTR_RVA); B(0x8B, 0x05); Rip(HUD_CI_RVA);
        B(0x41, 0x0F, 0xB6, 0x04, 0x02, 0x85, 0xC0, 0x0F, 0x84); int smEnd2 = text.Count; U32(0);
        B(0x83, 0xE8, 32, 0x83, 0xF8, 95, 0x76, 0x02, 0x31, 0xC0);
        B(0x89, 0x05); Rip(TXT_IDX_RVA);
        B(0x89, 0xC1, 0x83, 0xE1, 15, 0xF3, 0x0F, 0x2A, 0xE1, 0xF3, 0x0F, 0x5E, 0x25); Rip(c16fRva);
        B(0xFF, 0xC1, 0xF3, 0x0F, 0x2A, 0xE9, 0xF3, 0x0F, 0x5E, 0x2D); Rip(c16fRva);
        B(0x89, 0xC1, 0xC1, 0xE9, 4, 0xF3, 0x0F, 0x2A, 0xF1, 0xF3, 0x0F, 0x59, 0x35); Rip(c21fRva); B(0xF3, 0x0F, 0x5E, 0x35); Rip(c128fRva);
        B(0xFF, 0xC1, 0xF3, 0x0F, 0x2A, 0xF9, 0xF3, 0x0F, 0x59, 0x3D); Rip(c21fRva); B(0xF3, 0x0F, 0x5E, 0x3D); Rip(c128fRva);
        B(0x8B, 0x05); Rip(TXT_CURX_RVA); B(0xF3, 0x0F, 0x2A, 0xC0);
        B(0x8B, 0x05); Rip(HUD_Y_RVA);    B(0x83, 0xE8, 2); B(0xF3, 0x0F, 0x2A, 0xC8);
        B(0x8B, 0x05); Rip(HUD_S_RVA);    B(0x6B, 0xC0, 7); B(0xF3, 0x0F, 0x2A, 0xD0, 0xF3, 0x0F, 0x58, 0xD0);
        B(0x8B, 0x05); Rip(HUD_S_RVA);    B(0x6B, 0xC0, 9); B(0xF3, 0x0F, 0x2A, 0xD8, 0xF3, 0x0F, 0x58, 0xD9);
        B(0x8B, 0x05); Rip(TXT_VCOUNT_RVA);
        B(0x4C, 0x8D, 0x05); Rip(TXT_VERT_RVA); B(0x4D, 0x8D, 0x04, 0xC0);
        B(0x4C, 0x8D, 0x0D); Rip(TXT_UV_RVA);   B(0x4D, 0x8D, 0x0C, 0xC1);
        B(0x4C, 0x8D, 0x15); Rip(TXT_COL_RVA);  B(0x4D, 0x8D, 0x14, 0x82);
        B(0xF3, 0x41, 0x0F, 0x11, 0x40, 0x00, 0xF3, 0x41, 0x0F, 0x11, 0x48, 0x04);
        B(0xF3, 0x41, 0x0F, 0x11, 0x50, 0x08, 0xF3, 0x41, 0x0F, 0x11, 0x48, 0x0C);
        B(0xF3, 0x41, 0x0F, 0x11, 0x50, 0x10, 0xF3, 0x41, 0x0F, 0x11, 0x58, 0x14);
        B(0xF3, 0x41, 0x0F, 0x11, 0x40, 0x18, 0xF3, 0x41, 0x0F, 0x11, 0x48, 0x1C);
        B(0xF3, 0x41, 0x0F, 0x11, 0x50, 0x20, 0xF3, 0x41, 0x0F, 0x11, 0x58, 0x24);
        B(0xF3, 0x41, 0x0F, 0x11, 0x40, 0x28, 0xF3, 0x41, 0x0F, 0x11, 0x58, 0x2C);
        B(0xF3, 0x41, 0x0F, 0x11, 0x61, 0x00, 0xF3, 0x41, 0x0F, 0x11, 0x71, 0x04);
        B(0xF3, 0x41, 0x0F, 0x11, 0x69, 0x08, 0xF3, 0x41, 0x0F, 0x11, 0x71, 0x0C);
        B(0xF3, 0x41, 0x0F, 0x11, 0x69, 0x10, 0xF3, 0x41, 0x0F, 0x11, 0x79, 0x14);
        B(0xF3, 0x41, 0x0F, 0x11, 0x61, 0x18, 0xF3, 0x41, 0x0F, 0x11, 0x71, 0x1C);
        B(0xF3, 0x41, 0x0F, 0x11, 0x69, 0x20, 0xF3, 0x41, 0x0F, 0x11, 0x79, 0x24);
        B(0xF3, 0x41, 0x0F, 0x11, 0x61, 0x28, 0xF3, 0x41, 0x0F, 0x11, 0x79, 0x2C);
        B(0x8B, 0x05); Rip(HUD_C_RVA); B(0x0F, 0xC8, 0xC1, 0xE8, 0x08, 0x0D, 0x00, 0x00, 0x00, 0xFF);
        B(0x41, 0x89, 0x42, 0x00, 0x41, 0x89, 0x42, 0x04, 0x41, 0x89, 0x42, 0x08);
        B(0x41, 0x89, 0x42, 0x0C, 0x41, 0x89, 0x42, 0x10, 0x41, 0x89, 0x42, 0x14);
        B(0x83, 0x05); RipImm(TXT_VCOUNT_RVA, 1); B(0x06);
        B(0x8B, 0x05); Rip(TXT_IDX_RVA); B(0x48, 0x8D, 0x15); Rip(FONT_BUF_RVA + 32768);
        B(0x0F, 0xB6, 0x04, 0x02); B(0x0F, 0xAF, 0x05); Rip(HUD_S_RVA); B(0x6B, 0xC0, 9);
        B(0x31, 0xD2, 0xB9, 21, 0, 0, 0, 0xF7, 0xF1); B(0x83, 0xC0, 1);
        B(0x01, 0x05); Rip(TXT_CURX_RVA);
        B(0xFF, 0x05); Rip(HUD_CI_RVA); JmpRel32Back(smL);
        PatchRel32(smEnd1, text.Count); PatchRel32(smEnd2, text.Count); B(0xC3);
        PatchRel32(fbBmp, text.Count);
        B(0xC7, 0x05); RipImm(HUD_CI_RVA, 4); U32(0); int cLoop = text.Count;
        B(0x4C, 0x8B, 0x15); Rip(HUD_PTR_RVA); B(0x8B, 0x05); Rip(HUD_CI_RVA);
        B(0x41, 0x0F, 0xB6, 0x04, 0x02, 0x85, 0xC0, 0x0F, 0x84); int cEnd = text.Count; U32(0);
        B(0x83, 0xE0, 0x7F); B(0x48, 0x8D, 0x15); Rip(asciiMapRva); B(0x0F, 0xB6, 0x04, 0x02, 0x6B, 0xC0, 0x07, 0x41, 0x89, 0xC3);
        B(0xC7, 0x05); RipImm(HUD_ROW_RVA, 4); U32(0); int rLoop = text.Count;
        B(0x8B, 0x05); Rip(HUD_ROW_RVA); B(0x83, 0xF8, 0x07, 0x0F, 0x8D); int rEnd = text.Count; U32(0);
        B(0x44, 0x89, 0xD8, 0x03, 0x05); Rip(HUD_ROW_RVA);
        B(0x48, 0x8D, 0x15); Rip(fontRva); B(0x0F, 0xB6, 0x04, 0x02, 0x89, 0x05); Rip(HUD_BITS_RVA);
        B(0xC7, 0x05); RipImm(HUD_COL_RVA, 4); U32(0); int kLoop = text.Count;
        B(0x8B, 0x05); Rip(HUD_COL_RVA); B(0x83, 0xF8, 0x05, 0x0F, 0x8D); int kEnd = text.Count; U32(0);
        B(0xB9, 4, 0, 0, 0, 0x2B, 0x0D); Rip(HUD_COL_RVA);
        B(0xB8, 1, 0, 0, 0, 0xD3, 0xE0, 0x85, 0x05); Rip(HUD_BITS_RVA); B(0x0F, 0x84); int skP = text.Count; U32(0);
        B(0x8B, 0x05); Rip(HUD_CI_RVA); B(0x6B, 0xC0, 0x06, 0x03, 0x05); Rip(HUD_COL_RVA);
        B(0x0F, 0xAF, 0x05); Rip(HUD_S_RVA); B(0x03, 0x05); Rip(HUD_X_RVA); B(0x89, 0x05); Rip(RECT_X0_RVA);
        B(0x8B, 0x05); Rip(HUD_ROW_RVA); B(0x0F, 0xAF, 0x05); Rip(HUD_S_RVA); B(0x03, 0x05); Rip(HUD_Y_RVA); B(0x89, 0x05); Rip(RECT_Y0_RVA);
        B(0x8B, 0x05); Rip(HUD_S_RVA); B(0x89, 0x05); Rip(RECT_W_RVA); B(0x89, 0x05); Rip(RECT_H_RVA);
        B(0x8B, 0x05); Rip(HUD_C_RVA); B(0x89, 0x05); Rip(RECT_C_RVA);
        B(0x8B, 0x05); Rip(FONT_STYLE_RVA);
        B(0x83, 0xF8, 1); B(0x0F, 0x84); int stRound = text.Count; U32(0);
        B(0x83, 0xF8, 2); B(0x0F, 0x84); int stThin  = text.Count; U32(0);
        B(0xE8); gpuRectCalls.Add(text.Count); U32(0); B(0xE9); int stDone1 = text.Count; U32(0);
        PatchRel32(stRound, text.Count);
        B(0x8B, 0x05); Rip(HUD_S_RVA); B(0x83, 0xF8, 3); B(0x0F, 0x8C); int smDot = text.Count; U32(0);
        B(0xFF, 0x05); Rip(RECT_X0_RVA); B(0x83, 0x2D); RipImm(RECT_W_RVA, 1); B(2); B(0xE8); gpuRectCalls.Add(text.Count); U32(0);
        B(0xFF, 0x0D); Rip(RECT_X0_RVA); B(0x83, 0x05); RipImm(RECT_W_RVA, 1); B(2);
        B(0xFF, 0x05); Rip(RECT_Y0_RVA); B(0x83, 0x2D); RipImm(RECT_H_RVA, 1); B(2); B(0xE8); gpuRectCalls.Add(text.Count); U32(0);
        B(0xE9); int stDone2 = text.Count; U32(0);
        PatchRel32(smDot, text.Count);
        B(0x8B, 0x05); Rip(HUD_S_RVA); B(0x83, 0xF8, 9); B(0x0F, 0x8C); int skD1 = text.Count; U32(0);
        B(0xFF, 0x0D); Rip(RECT_W_RVA); B(0xFF, 0x0D); Rip(RECT_H_RVA); PatchRel32(skD1, text.Count);
        B(0xE8); gpuRectCalls.Add(text.Count); U32(0); B(0xE9); int stDone3 = text.Count; U32(0);
        PatchRel32(stThin, text.Count);
        B(0x8B, 0x05); Rip(HUD_S_RVA); B(0x83, 0xF8, 2); B(0x0F, 0x8C); int skT1 = text.Count; U32(0);
        B(0xFF, 0x0D); Rip(RECT_H_RVA); PatchRel32(skT1, text.Count);
        B(0xE8); gpuRectCalls.Add(text.Count); U32(0);
        int stEnd = text.Count; PatchRel32(stDone1, stEnd); PatchRel32(stDone2, stEnd); PatchRel32(stDone3, stEnd);
        PatchRel32(skP, text.Count);
        B(0xFF, 0x05); Rip(HUD_COL_RVA); JmpRel32Back(kLoop); PatchRel32(kEnd, text.Count);
        B(0xFF, 0x05); Rip(HUD_ROW_RVA); JmpRel32Back(rLoop); PatchRel32(rEnd, text.Count);
        B(0xFF, 0x05); Rip(HUD_CI_RVA);  JmpRel32Back(cLoop); PatchRel32(cEnd, text.Count); B(0xC3);
    }

    void EmitFpsHudHelper() {
        if (fpsHudCalls.Count == 0) return;
        AlignText(16); int off = text.Count;
        for (int i = 0; i < fpsHudCalls.Count; i++) PatchRel32(fpsHudCalls[i], off);
        B(0x48, 0x8D, 0x3D); Rip(HUD_BYTES_RVA); B(0x48, 0x8B, 0x05); Rip(FPS_RVA); EmitAppendU64(); B(0xC6, 0x07, 0x00);
        B(0x48, 0x8D, 0x05); Rip(HUD_BYTES_RVA); B(0x48, 0x29, 0xC7); // rdi = len
        B(0x8B, 0x05); Rip(HUD_X_RVA); B(0x2B, 0x05); Rip(HUD_S_RVA); B(0x89, 0x05); Rip(RECT_X0_RVA);
        B(0x8B, 0x05); Rip(HUD_Y_RVA); B(0x2B, 0x05); Rip(HUD_S_RVA); B(0x89, 0x05); Rip(RECT_Y0_RVA);
        B(0x89, 0xF8, 0x6B, 0xC0, 0x06, 0xFF, 0xC0, 0x0F, 0xAF, 0x05); Rip(HUD_S_RVA); B(0x89, 0x05); Rip(RECT_W_RVA);
        B(0x8B, 0x05); Rip(HUD_S_RVA); B(0x6B, 0xC0, 0x09, 0x89, 0x05); Rip(RECT_H_RVA);
        B(0xC7, 0x05); RipImm(RECT_C_RVA, 4); U32((uint)natCfg.HudBg); B(0xE8); gpuRectCalls.Add(text.Count); U32(0);
        B(0x48, 0x8D, 0x05); Rip(HUD_BYTES_RVA); B(0x48, 0x89, 0x05); Rip(HUD_PTR_RVA);
        B(0xE8); gpuTextCalls.Add(text.Count); U32(0); B(0xC3);
    }

    void EmitExpXmm0() {
        B(0xF2, 0x0F, 0x5F, 0x05); Rip(AddConstF64(-88.0));
        B(0xF2, 0x0F, 0x5D, 0x05); Rip(AddConstF64(88.0));
        MovsdStore(0, TMP_F64_RVA);
        B(0xDD, 0x05); Rip(TMP_F64_RVA);
        B(0xD9, 0xEA, 0xDE, 0xC9, 0xD9, 0xC0, 0xD9, 0xFC, 0xDC, 0xE9, 0xD9, 0xC9, 0xD9, 0xF0, 0xD9, 0xE8, 0xDE, 0xC1, 0xD9, 0xFD, 0xDD, 0xD9);
        B(0xDD, 0x1D); Rip(TMP_F64_RVA);
        MovsdLoad(0, TMP_F64_RVA);
    }
    void EmitRmsNormHelper() {
        if (rmsNormCalls.Count == 0) return;
        AlignText(16); int off = text.Count;
        for (int i = 0; i < rmsNormCalls.Count; i++) PatchRel32(rmsNormCalls[i], off);
        B(0x53, 0x56, 0x57, 0x41, 0x54);
        B(0x48, 0x8B, 0x74, 0x24, 0x40, 0x48, 0x85, 0xF6, 0x0F, 0x84); int f0 = text.Count; U32(0);
        B(0x48, 0x8B, 0x5C, 0x24, 0x38, 0x48, 0x85, 0xDB, 0x0F, 0x84); int f1 = text.Count; U32(0);
        B(0x4C, 0x8B, 0x64, 0x24, 0x30, 0x4D, 0x85, 0xE4, 0x0F, 0x84); int f2 = text.Count; U32(0);
        B(0x48, 0x8B, 0x4C, 0x24, 0x28, 0x48, 0x85, 0xC9, 0x0F, 0x8E); int f3 = text.Count; U32(0);
        B(0x66, 0x0F, 0x57, 0xC0, 0x48, 0x89, 0xF7, 0x48, 0x89, 0xC8);
        int ssL = text.Count;
        B(0xF3, 0x0F, 0x5A, 0x0F, 0xF2, 0x0F, 0x59, 0xC9, 0xF2, 0x0F, 0x58, 0xC1, 0x48, 0x83, 0xC7, 0x04, 0x48, 0xFF, 0xC8);
        JnzRel32Back(ssL);
        B(0xF2, 0x48, 0x0F, 0x2A, 0xC9, 0xF2, 0x0F, 0x5E, 0xC1);
        B(0xF2, 0x0F, 0x58, 0x05); Rip(AddConstF64(1e-6));
        B(0xF2, 0x0F, 0x51, 0xC0, 0xF2, 0x0F, 0x10, 0x0D); Rip(constOneRva);
        B(0xF2, 0x0F, 0x5E, 0xC8, 0x4C, 0x89, 0xE7);
        int nL = text.Count;
        B(0xF3, 0x0F, 0x5A, 0x06, 0xF2, 0x0F, 0x59, 0xC1, 0xF3, 0x0F, 0x5A, 0x13, 0xF2, 0x0F, 0x59, 0xC2, 0xF2, 0x0F, 0x5A, 0xC0, 0xF3, 0x0F, 0x11, 0x07);
        B(0x48, 0x83, 0xC6, 0x04, 0x48, 0x83, 0xC3, 0x04, 0x48, 0x83, 0xC7, 0x04, 0x48, 0xFF, 0xC9);
        JnzRel32Back(nL);
        int done = text.Count;
        PatchRel32(f0, done); PatchRel32(f1, done); PatchRel32(f2, done); PatchRel32(f3, done);
        B(0x41, 0x5C, 0x5F, 0x5E, 0x5B, 0xC3);
    }
    void EmitSoftmaxHelper() {
        if (softmaxCalls.Count == 0) return;
        AlignText(16); int off = text.Count;
        for (int i = 0; i < softmaxCalls.Count; i++) PatchRel32(softmaxCalls[i], off);
        B(0x53, 0x56, 0x57, 0x41, 0x54);
        B(0x48, 0x8B, 0x74, 0x24, 0x38, 0x48, 0x85, 0xF6, 0x0F, 0x84); int f0 = text.Count; U32(0);
        B(0x48, 0x8B, 0x7C, 0x24, 0x30, 0x48, 0x85, 0xFF, 0x0F, 0x84); int f1 = text.Count; U32(0);
        B(0x48, 0x8B, 0x4C, 0x24, 0x28, 0x48, 0x85, 0xC9, 0x0F, 0x8E); int f2 = text.Count; U32(0);
        B(0xF3, 0x0F, 0x5A, 0x1E, 0x48, 0x89, 0xF3, 0x48, 0x89, 0xC8);
        int maxL = text.Count;
        B(0xF3, 0x0F, 0x5A, 0x03, 0xF2, 0x0F, 0x5F, 0xD8, 0x48, 0x83, 0xC3, 0x04, 0x48, 0xFF, 0xC8);
        JnzRel32Back(maxL);
        B(0x66, 0x0F, 0x57, 0xE4, 0x48, 0x89, 0xF3, 0x49, 0x89, 0xFC, 0x48, 0x89, 0xC8);
        int expL = text.Count;
        B(0xF3, 0x0F, 0x5A, 0x03, 0xF2, 0x0F, 0x5C, 0xC3);
        EmitExpXmm0();
        B(0xF2, 0x0F, 0x58, 0xE0, 0xF2, 0x0F, 0x5A, 0xC0, 0xF3, 0x41, 0x0F, 0x11, 0x04, 0x24);
        B(0x48, 0x83, 0xC3, 0x04, 0x49, 0x83, 0xC4, 0x04, 0x48, 0xFF, 0xC8);
        JnzRel32Back(expL);
        B(0xF2, 0x0F, 0x10, 0x0D); Rip(constOneRva);
        B(0xF2, 0x0F, 0x5E, 0xCC);
        int divL = text.Count;
        B(0xF3, 0x0F, 0x5A, 0x07, 0xF2, 0x0F, 0x59, 0xC1, 0xF2, 0x0F, 0x5A, 0xC0, 0xF3, 0x0F, 0x11, 0x07);
        B(0x48, 0x83, 0xC7, 0x04, 0x48, 0xFF, 0xC9);
        JnzRel32Back(divL);
        int done = text.Count;
        PatchRel32(f0, done); PatchRel32(f1, done); PatchRel32(f2, done);
        B(0x41, 0x5C, 0x5F, 0x5E, 0x5B, 0xC3);
    }
    void EmitSiluHelper() {
        if (siluCalls.Count == 0) return;
        AlignText(16); int off = text.Count;
        for (int i = 0; i < siluCalls.Count; i++) PatchRel32(siluCalls[i], off);
        B(0x53, 0x56, 0x57);
        B(0x48, 0x8B, 0x74, 0x24, 0x30, 0x48, 0x85, 0xF6, 0x0F, 0x84); int f0 = text.Count; U32(0);
        B(0x48, 0x8B, 0x7C, 0x24, 0x28, 0x48, 0x85, 0xFF, 0x0F, 0x84); int f1 = text.Count; U32(0);
        B(0x48, 0x8B, 0x4C, 0x24, 0x20, 0x48, 0x85, 0xC9, 0x0F, 0x8E); int f2 = text.Count; U32(0);
        int sL = text.Count;
        B(0xF3, 0x0F, 0x5A, 0x1E, 0x66, 0x0F, 0x57, 0xC0, 0xF2, 0x0F, 0x5C, 0xC3);
        EmitExpXmm0();
        B(0xF2, 0x0F, 0x58, 0x05); Rip(constOneRva);
        B(0xF2, 0x0F, 0x5E, 0xD8, 0xF2, 0x0F, 0x5A, 0xC3, 0xF3, 0x0F, 0x11, 0x07);
        B(0x48, 0x83, 0xC6, 0x04, 0x48, 0x83, 0xC7, 0x04, 0x48, 0xFF, 0xC9);
        JnzRel32Back(sL);
        int done = text.Count;
        PatchRel32(f0, done); PatchRel32(f1, done); PatchRel32(f2, done);
        B(0x5F, 0x5E, 0x5B, 0xC3);
    }
    void EmitGemmI8F32Helper() {
        if (gemmI8Calls.Count == 0) return;
        AlignText(16); int off = text.Count;
        for (int i = 0; i < gemmI8Calls.Count; i++) PatchRel32(gemmI8Calls[i], off);
        B(0x53, 0x55, 0x56, 0x57, 0x41, 0x54, 0x41, 0x55, 0x41, 0x56, 0x41, 0x57, 0x48, 0x83, 0xEC, 0x40);
        B(0x48, 0x8B, 0x84, 0x24); U32(0xB8); B(0x48, 0x85, 0xC0, 0x0F, 0x84); int f0 = text.Count; U32(0); // A
        B(0x48, 0x8B, 0x84, 0x24); U32(0xB0); B(0x48, 0x85, 0xC0, 0x0F, 0x84); int f1 = text.Count; U32(0); // B_i8
        B(0x48, 0x8B, 0x84, 0x24); U32(0xA8); B(0x48, 0x85, 0xC0, 0x0F, 0x84); int f2 = text.Count; U32(0); // scale
        B(0x48, 0x8B, 0x84, 0x24); U32(0xA0); B(0x48, 0x85, 0xC0, 0x0F, 0x84); int f3 = text.Count; U32(0); // C
        B(0x48, 0x8B, 0x84, 0x24); U32(0x98); B(0x48, 0x85, 0xC0, 0x0F, 0x8E); int f4 = text.Count; U32(0); // M
        B(0x48, 0x8B, 0x84, 0x24); U32(0x90); B(0x48, 0x85, 0xC0, 0x0F, 0x8E); int f5 = text.Count; U32(0); // N
        B(0x48, 0x8B, 0x84, 0x24); U32(0x88); B(0x48, 0x85, 0xC0, 0x0F, 0x8E); int f6 = text.Count; U32(0); // K
        B(0x48, 0x8B, 0x84, 0x24); U32(0x98); B(0x48, 0x8B, 0x8C, 0x24); U32(0x90); B(0x48, 0x0F, 0xAF, 0xC1, 0x48, 0x89, 0xC1);
        B(0x48, 0x8B, 0xBC, 0x24); U32(0xA0); B(0x31, 0xC0, 0xF3, 0xAB);
        B(0x48, 0x8B, 0x84, 0x24); U32(0xB8); B(0x48, 0x89, 0x04, 0x24);
        B(0x48, 0x8B, 0x84, 0x24); U32(0xA0); B(0x48, 0x89, 0x44, 0x24, 0x08);
        B(0x48, 0x8B, 0x84, 0x24); U32(0x98); B(0x49, 0x89, 0xC4);
        int iL = text.Count;
        B(0x48, 0x8B, 0x84, 0x24); U32(0x88); B(0x49, 0x89, 0xC7);
        B(0x48, 0x8B, 0x3C, 0x24);
        B(0x48, 0x8B, 0x84, 0x24); U32(0xB0); B(0x49, 0x89, 0xC6);
        AlignText(16); int kL = text.Count;
        B(0xC4, 0xE2, 0x7D, 0x18, 0x0F); // vbroadcastss ymm1, [rdi]
        B(0x4C, 0x89, 0xF3);             // rbx = B_i8_row
        B(0x48, 0x8B, 0x94, 0x24); U32(0xA8); // rdx = scale
        B(0x48, 0x8B, 0x74, 0x24, 0x08); // rsi = C_row
        B(0x48, 0x8B, 0x8C, 0x24); U32(0x90); // rcx = N
        int jVec = text.Count;
        B(0x48, 0x83, 0xF9, 8, 0x0F, 0x82); int jScP = text.Count; U32(0);
        // vpmovsxbd ymm0,[rbx]; vcvtdq2ps ymm0,ymm0; vmovups ymm3,[rdx]; vmulps ymm0,ymm0,ymm3; vmovups ymm2,[rsi]; vfmadd231ps ymm2,ymm1,ymm0; vmovups [rsi],ymm2
        B(0xC4, 0xE2, 0x7D, 0x21, 0x03, 0xC5, 0xFC, 0x5B, 0xC0, 0xC5, 0xFC, 0x10, 0x1A, 0xC5, 0xFC, 0x59, 0xC3, 0xC5, 0xFC, 0x10, 0x16, 0xC4, 0xE2, 0x75, 0xB8, 0xD0, 0xC5, 0xFC, 0x11, 0x16);
        B(0x48, 0x83, 0xC3, 8, 0x48, 0x83, 0xC2, 32, 0x48, 0x83, 0xC6, 32, 0x48, 0x83, 0xE9, 8); JmpRel32Back(jVec);
        PatchRel32(jScP, text.Count);
        B(0x48, 0x85, 0xC9, 0x0F, 0x84); int kNxt = text.Count; U32(0);
        int jSc = text.Count;
        B(0x0F, 0xBE, 0x03, 0xF3, 0x0F, 0x2A, 0xC0, 0xF3, 0x0F, 0x59, 0x02, 0xC5, 0xFA, 0x10, 0x16, 0xC4, 0xE2, 0x71, 0xB9, 0xD0, 0xC5, 0xFA, 0x11, 0x16);
        B(0x48, 0xFF, 0xC3, 0x48, 0x83, 0xC2, 4, 0x48, 0x83, 0xC6, 4, 0x48, 0xFF, 0xC9); JnzRel32Back(jSc);
        PatchRel32(kNxt, text.Count);
        B(0x48, 0x83, 0xC7, 4);
        B(0x4C, 0x03, 0xB4, 0x24); U32(0x90); // r14 += N (1B per int8!)
        B(0x49, 0xFF, 0xCF); JnzRel32Back(kL);
        B(0x48, 0x8B, 0x84, 0x24); U32(0x88); B(0x48, 0xC1, 0xE0, 2, 0x48, 0x01, 0x04, 0x24);
        B(0x48, 0x8B, 0x84, 0x24); U32(0x90); B(0x48, 0xC1, 0xE0, 2, 0x48, 0x01, 0x44, 0x24, 0x08);
        B(0x49, 0xFF, 0xCC); JnzRel32Back(iL);
        Vzeroupper();
        int done = text.Count;
        PatchRel32(f0, done); PatchRel32(f1, done); PatchRel32(f2, done); PatchRel32(f3, done);
        PatchRel32(f4, done); PatchRel32(f5, done); PatchRel32(f6, done);
        B(0x48, 0x83, 0xC4, 0x40, 0x41, 0x5F, 0x41, 0x5E, 0x41, 0x5D, 0x41, 0x5C, 0x5F, 0x5E, 0x5D, 0x5B, 0xC3);
    }
    void EmitGemmF32Helper() {
        if (gemmCalls.Count == 0) return;
        AlignText(16); int off = text.Count;
        for (int i = 0; i < gemmCalls.Count; i++) PatchRel32(gemmCalls[i], off);
        // Save rbx,rbp,rsi,rdi,r12,r13,r14,r15 (64B) + sub rsp,64 (64B) + ret(8B) => args at [rsp + 0x88..]
        B(0x53, 0x55, 0x56, 0x57, 0x41, 0x54, 0x41, 0x55, 0x41, 0x56, 0x41, 0x57, 0x48, 0x83, 0xEC, 0x40);
        // Check A, B, C != 0 and M, N, K > 0
        B(0x48, 0x8B, 0x84, 0x24); U32(0xB0); B(0x48, 0x85, 0xC0, 0x0F, 0x84); int gFail0 = text.Count; U32(0); // A
        B(0x48, 0x8B, 0x84, 0x24); U32(0xA8); B(0x48, 0x85, 0xC0, 0x0F, 0x84); int gFail1 = text.Count; U32(0); // B
        B(0x48, 0x8B, 0x84, 0x24); U32(0xA0); B(0x48, 0x85, 0xC0, 0x0F, 0x84); int gFail2 = text.Count; U32(0); // C
        B(0x48, 0x8B, 0x84, 0x24); U32(0x98); B(0x48, 0x85, 0xC0, 0x0F, 0x8E); int gFail3 = text.Count; U32(0); // M
        B(0x48, 0x8B, 0x84, 0x24); U32(0x90); B(0x48, 0x85, 0xC0, 0x0F, 0x8E); int gFail4 = text.Count; U32(0); // N
        B(0x48, 0x8B, 0x84, 0x24); U32(0x88); B(0x48, 0x85, 0xC0, 0x0F, 0x8E); int gFail5 = text.Count; U32(0); // K
        // Zero C (M * N dwords)
        B(0x48, 0x8B, 0x84, 0x24); U32(0x98); B(0x48, 0x8B, 0x8C, 0x24); U32(0x90); B(0x48, 0x0F, 0xAF, 0xC1, 0x48, 0x89, 0xC1);
        B(0x48, 0x8B, 0xBC, 0x24); U32(0xA0); B(0x31, 0xC0, 0xF3, 0xAB);
        // [rsp+0] = A_row, [rsp+8] = C_row, r12 = i_rem (M)
        B(0x48, 0x8B, 0x84, 0x24); U32(0xB0); B(0x48, 0x89, 0x04, 0x24);
        B(0x48, 0x8B, 0x84, 0x24); U32(0xA0); B(0x48, 0x89, 0x44, 0x24, 0x08);
        B(0x48, 0x8B, 0x84, 0x24); U32(0x98); B(0x49, 0x89, 0xC4);
        int iLoop = text.Count;
        B(0x48, 0x8B, 0x84, 0x24); U32(0x88); B(0x49, 0x89, 0xC7); // r15 = K
        B(0x48, 0x8B, 0x3C, 0x24);                                 // rdi = A_row
        B(0x48, 0x8B, 0x84, 0x24); U32(0xA8); B(0x49, 0x89, 0xC6); // r14 = B
        AlignText(16); int kLoop = text.Count;
        B(0xC4, 0xE2, 0x7D, 0x18, 0x0F);                           // vbroadcastss ymm1, [rdi]
        B(0x4C, 0x89, 0xF3);                                       // rbx = B_row
        B(0x48, 0x8B, 0x74, 0x24, 0x08);                           // rsi = C_row
        B(0x48, 0x8B, 0x8C, 0x24); U32(0x90);                      // rcx = N
        int jVec = text.Count;
        B(0x48, 0x83, 0xF9, 8, 0x0F, 0x82); int jScP = text.Count; U32(0);
        B(0xC5, 0xFC, 0x10, 0x03, 0xC5, 0xFC, 0x10, 0x16, 0xC4, 0xE2, 0x75, 0xB8, 0xD0, 0xC5, 0xFC, 0x11, 0x16);
        B(0x48, 0x83, 0xC3, 32, 0x48, 0x83, 0xC6, 32, 0x48, 0x83, 0xE9, 8); JmpRel32Back(jVec);
        PatchRel32(jScP, text.Count);
        B(0x48, 0x85, 0xC9, 0x0F, 0x84); int kNxtP = text.Count; U32(0);
        int jSc = text.Count;
        B(0xC5, 0xFA, 0x10, 0x03, 0xC5, 0xFA, 0x10, 0x16, 0xC4, 0xE2, 0x71, 0xB9, 0xD0, 0xC5, 0xFA, 0x11, 0x16);
        B(0x48, 0x83, 0xC3, 4, 0x48, 0x83, 0xC6, 4, 0x48, 0xFF, 0xC9); JnzRel32Back(jSc);
        PatchRel32(kNxtP, text.Count);
        B(0x48, 0x83, 0xC7, 4);                                    // rdi += 4
        B(0x48, 0x8B, 0x84, 0x24); U32(0x90); B(0x48, 0xC1, 0xE0, 2, 0x49, 0x01, 0xC6); // r14 += N*4
        B(0x49, 0xFF, 0xCF); JnzRel32Back(kLoop);
        B(0x48, 0x8B, 0x84, 0x24); U32(0x88); B(0x48, 0xC1, 0xE0, 2, 0x48, 0x01, 0x04, 0x24);       // A_row += K*4
        B(0x48, 0x8B, 0x84, 0x24); U32(0x90); B(0x48, 0xC1, 0xE0, 2, 0x48, 0x01, 0x44, 0x24, 0x08); // C_row += N*4
        B(0x49, 0xFF, 0xCC); JnzRel32Back(iLoop);
        Vzeroupper();
        int gDone = text.Count;
        PatchRel32(gFail0, gDone); PatchRel32(gFail1, gDone); PatchRel32(gFail2, gDone);
        PatchRel32(gFail3, gDone); PatchRel32(gFail4, gDone); PatchRel32(gFail5, gDone);
        B(0x48, 0x83, 0xC4, 0x40, 0x41, 0x5F, 0x41, 0x5E, 0x41, 0x5D, 0x41, 0x5C, 0x5F, 0x5E, 0x5D, 0x5B, 0xC3);
    }
    void EmitAiMatmulHelper() {
        if (aiMatmulCalls.Count == 0) return;
        AlignText(16); int workerOff = text.Count;
        B(0x53, 0x41, 0x54, 0x41, 0x55, 0x41, 0x56, 0x41, 0x57, 0x48, 0x83, 0xEC, 0x20);
        B(0x48,0x89,0xCB,0xB8);U32(65536);B(0x31,0xD2,0xF7,0x35);Rip(AI_THREADS_RVA);B(0x48,0x0F,0xAF,0xD8); // rbx = tid * 16384 (32 rows * 512B)
        B(0x4C, 0x8B, 0x25); Rip(AI_ITERS_RVA); int iterL = text.Count;
        B(0x4C, 0x8D, 0x3D); Rip(AI_A_RVA); B(0x49, 0x01, 0xDF);
        B(0x4C, 0x8D, 0x05); Rip(AI_C_RVA); B(0x49, 0x01, 0xD8);
        B(0xB8,32,0,0,0,0x31,0xD2,0xF7,0x35);Rip(AI_THREADS_RVA);B(0x41,0x89,0xC5);int iL=text.Count;
        B(0x4C, 0x8D, 0x0D); Rip(AI_B_RVA); B(0x41, 0xBE, 8, 0, 0, 0); int jL = text.Count;
        for (int r = 0; r < 8; r++) Vxorps(r);
        B(0x4D, 0x89, 0xFA, 0x4D, 0x89, 0xCB, 0xB9, 64, 0, 0, 0);
        AlignText(16); int kL = text.Count;
        B(0xC4, 0x41, 0x7C, 0x10, 0x03, 0xC4, 0x41, 0x7C, 0x10, 0x4B, 32);
        B(0xC4, 0x42, 0x7D, 0x18, 0x12); Vfmadd231ps(0, 10, 8, false); Vfmadd231ps(1, 10, 9, false);
        B(0xC4, 0x42, 0x7D, 0x18, 0x92); U32(512);  Vfmadd231ps(2, 10, 8, false); Vfmadd231ps(3, 10, 9, false);
        B(0xC4, 0x42, 0x7D, 0x18, 0x92); U32(1024); Vfmadd231ps(4, 10, 8, false); Vfmadd231ps(5, 10, 9, false);
        B(0xC4, 0x42, 0x7D, 0x18, 0x92); U32(1536); Vfmadd231ps(6, 10, 8, false); Vfmadd231ps(7, 10, 9, false);
        B(0xC4, 0x41, 0x7C, 0x10, 0x83); U32(512); B(0xC4, 0x41, 0x7C, 0x10, 0x8B); U32(544);
        B(0xC4, 0x42, 0x7D, 0x18, 0x52, 4); Vfmadd231ps(0, 10, 8, false); Vfmadd231ps(1, 10, 9, false);
        B(0xC4, 0x42, 0x7D, 0x18, 0x92); U32(516);  Vfmadd231ps(2, 10, 8, false); Vfmadd231ps(3, 10, 9, false);
        B(0xC4, 0x42, 0x7D, 0x18, 0x92); U32(1028); Vfmadd231ps(4, 10, 8, false); Vfmadd231ps(5, 10, 9, false);
        B(0xC4, 0x42, 0x7D, 0x18, 0x92); U32(1540); Vfmadd231ps(6, 10, 8, false); Vfmadd231ps(7, 10, 9, false);
        B(0x49, 0x83, 0xC2, 8, 0x49, 0x81, 0xC3); U32(1024); B(0xFF, 0xC9); JnzRel32Back(kL);
        B(0xC4, 0xC1, 0x7C, 0x11, 0x00, 0xC4, 0xC1, 0x7C, 0x11, 0x48, 32);
        int[] rOffs = new int[] { 512, 544, 1024, 1056, 1536, 1568 };
        for (int r = 2; r < 8; r++) { Vex3(1, 0, 1, 0, r, 0, 8, 0x11, 0x80 | (r << 3)); U32((uint)rOffs[r - 2]); }
        B(0x49, 0x83, 0xC0, 64, 0x49, 0x83, 0xC1, 64, 0x49, 0xFF, 0xCE); JnzRel32Back(jL);
        B(0x49, 0x81, 0xC7); U32(2048); B(0x49, 0x81, 0xC0); U32(1536); B(0x49, 0xFF, 0xCD); JnzRel32Back(iL);
        B(0x49, 0xFF, 0xCC); JnzRel32Back(iterL);
        Vzeroupper(); B(0x31, 0xC0, 0x48, 0x83, 0xC4, 0x20, 0x41, 0x5F, 0x41, 0x5E, 0x41, 0x5D, 0x41, 0x5C, 0x5B, 0xC3);

        AlignText(16); int off = text.Count;
        for (int i = 0; i < aiMatmulCalls.Count; i++) PatchRel32(aiMatmulCalls[i], off); B(0x41,0x54,0x41,0x55,0x48,0x83,0xEC,0x38);B(0x44,0x8B,0x2D);Rip(AI_THREADS_RVA);B(0x45,0x31,0xE4);int spL=text.Count;B(0x31,0xC9,0x31,0xD2,0x4C,0x8D,0x05);text.AddRange(BitConverter.GetBytes(workerOff-(text.Count+4)));B(0x45,0x89,0xE1,0x48,0xC7,0x44,0x24,0x20,0,0,0,0,0x48,0xC7,0x44,0x24,0x28,0,0,0,0);CallApi("CreateThread");B(0x48,0x8D,0x0D);Rip(HANDLES_RVA);B(0x4A,0x89,0x04,0xE1);B(0x41,0xFF,0xC4,0x45,0x39,0xEC);JlRel32Back(spL);B(0x44,0x89,0xE9);B(0x48,0x8D,0x15);Rip(HANDLES_RVA);B(0x41,0xB8,1,0,0,0,0x41,0xB9,0xFF,0xFF,0xFF,0xFF);CallApi("WaitForMultipleObjects");B(0x45,0x31,0xE4);int clL=text.Count;B(0x48,0x8D,0x05);Rip(HANDLES_RVA);B(0x4A,0x8B,0x0C,0xE0);CallApi("CloseHandle");B(0x41,0xFF,0xC4,0x45,0x39,0xEC);JlRel32Back(clL);B(0x48,0x83,0xC4,0x38,0x41,0x5D,0x41,0x5C,0xC3);} void EmitAudioToneHelper() {
        if (audioToneCalls.Count == 0) return;
        AlignText(16); int off = text.Count;
        for (int i = 0; i < audioToneCalls.Count; i++) PatchRel32(audioToneCalls[i], off);
        B(0x53, 0x41, 0x54, 0x57, 0x48, 0x83, 0xEC, 0x40);
        B(0x48, 0x8B, 0x05); Rip(HWAVEOUT_RVA); B(0x48, 0x85, 0xC0, 0x0F, 0x85); int hasW = text.Count; U32(0);
        B(0x48, 0x8D, 0x0D); Rip(HWAVEOUT_RVA); B(0xBA); U32(0xFFFFFFFF); B(0x4C, 0x8D, 0x05); Rip(wfxRva);
        B(0x45, 0x31, 0xC9); B(0x48, 0xC7, 0x44, 0x24, 0x20, 0, 0, 0, 0); B(0x48, 0xC7, 0x44, 0x24, 0x28, 0, 0, 0, 0); CallApi("waveOutOpen");
        PatchRel32(hasW, text.Count);
        B(0x48, 0x8B, 0x05); Rip(HWAVEOUT_RVA); B(0x48, 0x85, 0xC0, 0x0F, 0x84); int noAu = text.Count; U32(0);
        B(0x8B, 0x05); Rip(AUDIO_MS_RVA); B(0x69, 0xC0); U32(44100); B(0x31, 0xD2, 0xB9); U32(1000); B(0xF7, 0xF1);
        B(0x3D); U32(132300); B(0x76, 0x05, 0xB8); U32(132300); B(0x41, 0x89, 0xC4);
        B(0x48, 0x8D, 0x3D); Rip(AUDIO_BUF_RVA); B(0x31, 0xDB);
        int tLoop = text.Count; B(0x44, 0x39, 0xE3, 0x0F, 0x83); int tEnd = text.Count; U32(0);
        B(0xF2, 0x0F, 0x2A, 0xC3); B(0xF2, 0x0F, 0x59, 0x05); Rip(AUDIO_FREQ_RVA); B(0xF2, 0x0F, 0x59, 0x05); Rip(const2PiSrRva);
        MovsdStore(0, TMP_F64_RVA); B(0xDD, 0x05); Rip(TMP_F64_RVA); B(0xD9, 0xFE); B(0xDD, 0x1D); Rip(TMP_F64_RVA);
        MovsdLoad(0, TMP_F64_RVA);
        B(0x83, 0x3D); RipImm(AUDIO_WAVE_RVA, 1); B(1); B(0x0F, 0x85); int notSq = text.Count; U32(0);
        B(0x66, 0x0F, 0x57, 0xC9, 0x66, 0x0F, 0x2F, 0xC1, 0x0F, 0x83); int sqPos = text.Count; U32(0);
        MovsdLoad(0, AddConstF64(-1.0)); B(0xE9); int sqDone = text.Count; U32(0);
        PatchRel32(sqPos, text.Count); MovsdLoad(0, constOneRva);
        PatchRel32(sqDone, text.Count); PatchRel32(notSq, text.Count);
        B(0x83, 0x3D); RipImm(AUDIO_WAVE_RVA, 1); B(2); B(0x0F, 0x85); int notDr = text.Count; U32(0);
        B(0xF2, 0x0F, 0x59, 0x05); Rip(AddConstF64(2.2));
        MovsdLoad(1, AddConstF64(-1.0)); B(0xF2, 0x0F, 0x5F, 0xC1);
        MovsdLoad(1, constOneRva); B(0xF2, 0x0F, 0x5D, 0xC1);
        PatchRel32(notDr, text.Count);
        B(0xF2, 0x0F, 0x2A, 0xCB, 0xF2, 0x41, 0x0F, 0x2A, 0xD4, 0xF2, 0x0F, 0x5E, 0xCA);
        MovsdLoad(2, constOneRva); SubSd(2, 1); MulSd(0, 2);
        B(0xF2, 0x0F, 0x59, 0x05); Rip(const14000Rva); B(0xF2, 0x0F, 0x2C, 0xC0, 0x66, 0x89, 0x04, 0x5F);
        B(0xFF, 0xC3); JmpRel32Back(tLoop);
        PatchRel32(tEnd, text.Count);
        B(0x48, 0x89, 0x3D); Rip(WAVEHDR_RVA);
        B(0x44, 0x89, 0xE0, 0xD1, 0xE0, 0x89, 0x05); Rip(WAVEHDR_RVA + 8);
        B(0xC7, 0x05); RipImm(WAVEHDR_RVA + 0x18, 4); U32(0);
        B(0x48, 0x8B, 0x0D); Rip(HWAVEOUT_RVA); B(0x48, 0x8D, 0x15); Rip(WAVEHDR_RVA); B(0x41, 0xB8, 48, 0, 0, 0); CallApi("waveOutUnprepareHeader");
        B(0x48, 0x8B, 0x0D); Rip(HWAVEOUT_RVA); B(0x48, 0x8D, 0x15); Rip(WAVEHDR_RVA); B(0x41, 0xB8, 48, 0, 0, 0); CallApi("waveOutPrepareHeader");
        B(0x48, 0x8B, 0x0D); Rip(HWAVEOUT_RVA); B(0x48, 0x8D, 0x15); Rip(WAVEHDR_RVA); B(0x41, 0xB8, 48, 0, 0, 0); CallApi("waveOutWrite");
        PatchRel32(noAu, text.Count);
        B(0x48, 0x83, 0xC4, 0x40, 0x5F, 0x41, 0x5C, 0x5B, 0xC3);
    }
    void EmitHttpHelper() {
        if (httpGetCalls.Count == 0) return;
        AlignText(16); int off = text.Count;
        for (int i = 0; i < httpGetCalls.Count; i++) PatchRel32(httpGetCalls[i], off);
        B(0x41, 0x54, 0x48, 0x83, 0xEC, 0x50);
        B(0x48, 0x8D, 0x0D); Rip(QPC_T0_RVA); CallApi("QueryPerformanceCounter");
        B(0x48, 0xC7, 0x05); RipImm(HTTP_BYTES_RVA, 4); U32(0);
        B(0x48, 0xC7, 0x05); RipImm(HTTP_STATUS_RVA, 4); U32(0);
        B(0x48, 0x8B, 0x0D); Rip(HTTP_UA_PTR_RVA); B(0x31, 0xD2, 0x45, 0x31, 0xC0, 0x45, 0x31, 0xC9);
        B(0x48, 0xC7, 0x44, 0x24, 0x20, 0, 0, 0, 0); CallApi("InternetOpenA");
        B(0x48, 0x89, 0x05); Rip(HTTP_HINET_RVA); B(0x48, 0x85, 0xC0, 0x0F, 0x84); int skDone = text.Count; U32(0);
        B(0x48, 0x89, 0xC1); B(0x48, 0x8B, 0x15); Rip(HTTP_URL_PTR_RVA); B(0x45, 0x31, 0xC0, 0x45, 0x31, 0xC9);
        B(0x48, 0xC7, 0x44, 0x24, 0x20); U32(0x80000000); B(0x48, 0xC7, 0x44, 0x24, 0x28, 0, 0, 0, 0); CallApi("InternetOpenUrlA");
        B(0x48, 0x89, 0x05); Rip(HTTP_HURL_RVA); B(0x48, 0x85, 0xC0, 0x0F, 0x84); int skInet = text.Count; U32(0);
        B(0xC7, 0x05); RipImm(TMP_LEN_RVA, 4); U32(4);
        B(0x48, 0x89, 0xC1); B(0xBA); U32(0x20000013); B(0x4C, 0x8D, 0x05); Rip(HTTP_STATUS_RVA); B(0x4C, 0x8D, 0x0D); Rip(TMP_LEN_RVA);
        B(0x48, 0xC7, 0x44, 0x24, 0x20, 0, 0, 0, 0); CallApi("HttpQueryInfoA");
        B(0x45, 0x31, 0xE4); int rdL = text.Count;
        B(0xB8); U32(65535); B(0x44, 0x29, 0xE0, 0x0F, 0x8E); int rdEnd1 = text.Count; U32(0);
        B(0x48, 0x8B, 0x0D); Rip(HTTP_HURL_RVA); B(0x48, 0x8D, 0x15); Rip(HTTP_BUF_RVA); B(0x4C, 0x01, 0xE2);
        B(0x41, 0x89, 0xC0); B(0x4C, 0x8D, 0x0D); Rip(WRITTEN_RVA); CallApi("InternetReadFile");
        B(0x85, 0xC0, 0x0F, 0x84); int rdEnd2 = text.Count; U32(0);
        B(0x8B, 0x05); Rip(WRITTEN_RVA); B(0x85, 0xC0, 0x0F, 0x84); int rdEnd3 = text.Count; U32(0);
        B(0x41, 0x01, 0xC4); JmpRel32Back(rdL);
        int rdDone = text.Count; PatchRel32(rdEnd1, rdDone); PatchRel32(rdEnd2, rdDone); PatchRel32(rdEnd3, rdDone);
        B(0x48, 0x8D, 0x0D); Rip(HTTP_BUF_RVA); B(0x4C, 0x01, 0xE1, 0xC6, 0x01, 0x00);
        B(0x4C, 0x89, 0x25); Rip(HTTP_BYTES_RVA); B(0x48, 0xFF, 0x05); Rip(HTTP_COUNT_RVA);
        B(0xB8); U32(0xFFFFFFFFu); B(0x48, 0x8D, 0x0D); Rip(HTTP_BUF_RVA); B(0x45, 0x31, 0xC0);
        int crcL = text.Count; B(0x4D, 0x39, 0xE0, 0x0F, 0x83); int crcEnd = text.Count; U32(0);
        B(0x0F, 0xB6, 0x11); EmitCrc32ByteLoop();
        B(0x48, 0xFF, 0xC1, 0x49, 0xFF, 0xC0); JmpRel32Back(crcL);
        PatchRel32(crcEnd, text.Count); B(0xF7, 0xD0, 0x48, 0x89, 0x05); Rip(HTTP_CRC_RVA);
        B(0x48, 0x8B, 0x0D); Rip(HTTP_HURL_RVA); CallApi("InternetCloseHandle");
        PatchRel32(skInet, text.Count);
        B(0x48, 0x8B, 0x0D); Rip(HTTP_HINET_RVA); CallApi("InternetCloseHandle");
        PatchRel32(skDone, text.Count);
        B(0x48, 0x8D, 0x0D); Rip(TMP_LEN_RVA); CallApi("QueryPerformanceCounter");
        B(0x48, 0x8B, 0x05); Rip(TMP_LEN_RVA); B(0x48, 0x2B, 0x05); Rip(QPC_T0_RVA);
        B(0x48, 0xC7, 0xC1); U32(1000000); B(0x48, 0xF7, 0xE1, 0x48, 0xF7, 0x35); Rip(QPC_FREQ_RVA);
        B(0x48, 0x89, 0x05); Rip(HTTP_US_RVA);
        B(0x48, 0x83, 0xC4, 0x50, 0x41, 0x5C, 0xC3);
    }
    void EmitMegaPipelineHelper() {
        if (megaPipeCalls.Count == 0) return;
        AlignText(16); int off = text.Count;
        for (int i = 0; i < megaPipeCalls.Count; i++) PatchRel32(megaPipeCalls[i], off);
        B(0x48, 0x83, 0xEC, 0x38);
        B(0x48, 0x8D, 0x0D); Rip(QPC_T0_RVA); CallApi("QueryPerformanceCounter");
        B(0x0F, 0x31, 0x48, 0xC1, 0xE2, 0x20, 0x48, 0x09, 0xD0, 0x48, 0x89, 0x05); Rip(CYC0_RVA);
        B(0x48, 0x8D, 0x3D); Rip(RAM_BUF_RVA); B(0xB9); U32(1024);
        int rdrL = text.Count; B(0x48, 0x0F, 0xC7, 0xF0, 0x73, 0xFA, 0x48, 0x89, 0x07, 0x48, 0x83, 0xC7, 8, 0xFF, 0xC9); JnzRel32Back(rdrL);
        B(0x48, 0x8D, 0x3D); Rip(AI_A_RVA); B(0xB8); U32(0x3F000000); B(0xB9); U32(16384); B(0xF3, 0xAB);
        B(0x48, 0x8D, 0x3D); Rip(AI_B_RVA); B(0xB8); U32(0x3E800000); B(0xB9); U32(16384); B(0xF3, 0xAB);
        B(0xE8); aiMatmulCalls.Add(text.Count); U32(0);
        B(0x48, 0xB8); U64(0xCAFEBABEDEADBEEFUL); B(0x66, 0x48, 0x0F, 0x6E, 0xC8, 0xC4, 0xE2, 0x7D, 0x59, 0xC9);
        B(0x48, 0x8D, 0x35); Rip(AI_C_RVA); B(0x48, 0x8D, 0x3D); Rip(RAM_BUF_RVA + 0x100000); B(0xB9); U32(2048);
        int mSt = text.Count;
        B(0x0F, 0x18, 0x86); U32(256);
        B(0xC5, 0xFE, 0x6F, 0x06, 0xC5, 0xFD, 0xEF, 0xC1, 0xC5, 0xFD, 0xEF, 0xC1, 0xC5, 0xFC, 0x2B, 0x07);
        B(0x48, 0x83, 0xC6, 32, 0x48, 0x83, 0xC7, 32, 0xFF, 0xC9); JnzRel32Back(mSt);
        B(0x0F, 0xAE, 0xF8); Vzeroupper();
        B(0xB8); U32(0xFFFFFFFFu); B(0x48, 0x8D, 0x35); Rip(RAM_BUF_RVA + 0x100000); B(0x41, 0xB8); U32(65536);
        int mcL = text.Count; B(0x0F, 0xB6, 0x16); EmitCrc32ByteLoop();
        B(0x48, 0xFF, 0xC6, 0x41, 0xFF, 0xC8); JnzRel32Back(mcL);
        B(0xF7, 0xD0, 0x48, 0x89, 0x05); Rip(MEGA_SCORE_RVA);
        B(0x0F, 0x31, 0x48, 0xC1, 0xE2, 0x20, 0x48, 0x09, 0xD0, 0x48, 0x2B, 0x05); Rip(CYC0_RVA); B(0x48, 0x89, 0x05); Rip(CYC_RVA);
        B(0x48, 0x8D, 0x0D); Rip(TMP_LEN_RVA); CallApi("QueryPerformanceCounter");
        B(0x48, 0x8B, 0x05); Rip(TMP_LEN_RVA); B(0x48, 0x2B, 0x05); Rip(QPC_T0_RVA);
        B(0x48, 0xC7, 0xC1); U32(1000000); B(0x48, 0xF7, 0xE1, 0x48, 0xF7, 0x35); Rip(QPC_FREQ_RVA);
        B(0x48, 0x89, 0x05); Rip(US_RVA);
        B(0x48, 0x83, 0xC4, 0x38, 0xC3);
    }
    int EmitPatDesc(string rawPat, int ln) {
        string[] toks = rawPat.Trim().Trim((char)34).Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        if (toks.Length == 0 || toks.Length > 127) throw RichErr(ln, "E009", "pattern length must be 1..127 bytes", rawPat, "use hex bytes like \"48 8B ?? 05\"");
        byte[] pb = new byte[toks.Length], pm = new byte[toks.Length];
        int ancIdx = -1; byte ancByte = 0;
        for (int ti = 0; ti < toks.Length; ti++) {
            string tk = toks[ti];
            if (tk == "??" || tk == "?") { pb[ti] = 0; pm[ti] = 0; }
            else {
                byte bv;
                if (tk.Length != 2 || !byte.TryParse(tk, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out bv))
                    throw RichErr(ln, "E009", "invalid hex byte '" + tk + "' in pattern", tk, "use 2-digit hex like 48 8B ?? 05");
                pb[ti] = bv; pm[ti] = 0xFF;
                if (ancIdx < 0) { ancIdx = ti; ancByte = bv; }
            }
        }
        if (rdataPos + toks.Length * 2 + 40 > RDATA_SIZE) throw new Exception("ompivec: .rdata full");
        int pbRva = RDATA_RVA + rdataPos; Array.Copy(pb, 0, rdata, rdataPos, pb.Length); rdataPos += pb.Length;
        int pmRva = RDATA_RVA + rdataPos; Array.Copy(pm, 0, rdata, rdataPos, pm.Length); rdataPos += pm.Length;
        if ((rdataPos & 7) != 0) rdataPos = (rdataPos + 7) & ~7;
        int dRva = RDATA_RVA + rdataPos;
        BitConverter.GetBytes(pb.Length).CopyTo(rdata, rdataPos);
        BitConverter.GetBytes(ancIdx).CopyTo(rdata, rdataPos + 4);
        rdata[rdataPos + 8] = ancByte;
        BitConverter.GetBytes(0x140000000UL + (ulong)pbRva).CopyTo(rdata, rdataPos + 16);
        BitConverter.GetBytes(0x140000000UL + (ulong)pmRva).CopyTo(rdata, rdataPos + 24);
        rdataPos += 32;
        return dRva;
    }
    void EmitHexNibble() { B(0x24, 0x0F, 0x3C, 0x0A, 0x72, 0x02, 0x04, 0x07, 0x04, 0x30, 0x88, 0x07, 0x48, 0xFF, 0xC7); }
    void EmitHexDumpHelper() {
        if (hexDumpCalls.Count == 0) return;
        AlignText(16); int off = text.Count;
        for (int i = 0; i < hexDumpCalls.Count; i++) PatchRel32(hexDumpCalls[i], off);
        B(0x41, 0x54, 0x41, 0x55, 0x41, 0x56, 0x57, 0x48, 0x83, 0xEC, 0x28);
        B(0x48, 0x85, 0xC9, 0x0F, 0x84); int hxN0 = text.Count; U32(0); B(0x48, 0x85, 0xD2, 0x0F, 0x8E); int hxN1 = text.Count; U32(0); B(0x49, 0x89, 0xCC, 0x49, 0x89, 0xD5, 0x45, 0x31, 0xF6);
        int rowL = text.Count; B(0x4D, 0x39, 0xEE, 0x0F, 0x83); int rowEnd = text.Count; U32(0);
        B(0x48, 0x8D, 0x3D); Rip(PRINTBUF_RVA);
        B(0x44, 0x89, 0xF0, 0xC1, 0xE8, 12); EmitHexNibble();
        B(0x44, 0x89, 0xF0, 0xC1, 0xE8, 8);  EmitHexNibble();
        B(0x44, 0x89, 0xF0, 0xC1, 0xE8, 4);  EmitHexNibble();
        B(0x44, 0x89, 0xF0);                 EmitHexNibble();
        B(0xC6, 0x07, 0x3A, 0x48, 0xFF, 0xC7, 0xC6, 0x07, 0x20, 0x48, 0xFF, 0xC7);
        B(0x45, 0x31, 0xC9);
        int hxL = text.Count; B(0x41, 0x83, 0xF9, 16, 0x0F, 0x8D); int hxEnd = text.Count; U32(0);
        B(0x4F, 0x8D, 0x04, 0x0E, 0x4D, 0x39, 0xE8, 0x0F, 0x83); int hxPad = text.Count; U32(0);
        B(0x43, 0x0F, 0xB6, 0x04, 0x04, 0x41, 0x89, 0xC2, 0xC1, 0xE8, 4); EmitHexNibble();
        B(0x44, 0x89, 0xD0); EmitHexNibble(); B(0xC6, 0x07, 0x20, 0x48, 0xFF, 0xC7);
        B(0xE9); int hxNxt = text.Count; U32(0);
        PatchRel32(hxPad, text.Count);
        B(0xC6, 0x07, 0x20, 0x48, 0xFF, 0xC7, 0xC6, 0x07, 0x20, 0x48, 0xFF, 0xC7, 0xC6, 0x07, 0x20, 0x48, 0xFF, 0xC7);
        PatchRel32(hxNxt, text.Count); B(0x41, 0xFF, 0xC1); JmpRel32Back(hxL);
        PatchRel32(hxEnd, text.Count); B(0xC6, 0x07, 0x7C, 0x48, 0xFF, 0xC7); B(0x45, 0x31, 0xC9);
        int asL = text.Count; B(0x41, 0x83, 0xF9, 16, 0x0F, 0x8D); int asEnd = text.Count; U32(0);
        B(0x4F, 0x8D, 0x04, 0x0E, 0x4D, 0x39, 0xE8, 0x0F, 0x83); int asEnd2 = text.Count; U32(0);
        B(0x43, 0x0F, 0xB6, 0x04, 0x04, 0x3C, 32, 0x72, 0x04, 0x3C, 126, 0x76, 0x02, 0xB0, 0x2E, 0x88, 0x07, 0x48, 0xFF, 0xC7);
        B(0x41, 0xFF, 0xC1); JmpRel32Back(asL);
        PatchRel32(asEnd, text.Count); PatchRel32(asEnd2, text.Count);
        B(0xC6, 0x07, 0x7C, 0x48, 0xFF, 0xC7, 0xC6, 0x07, 13, 0x48, 0xFF, 0xC7, 0xC6, 0x07, 10, 0x48, 0xFF, 0xC7);
        EmitFlushPrintBuf(); B(0x49, 0x83, 0xC6, 16); JmpRel32Back(rowL);
        PatchRel32(rowEnd, text.Count); PatchRel32(hxN0, text.Count); PatchRel32(hxN1, text.Count);
        B(0x48, 0x83, 0xC4, 0x28, 0x5F, 0x41, 0x5E, 0x41, 0x5D, 0x41, 0x5C, 0xC3);
    }
    void EmitDiffHelper() {
        if (diffCalls.Count == 0) return;
        AlignText(16); int off = text.Count;
        for (int i = 0; i < diffCalls.Count; i++) PatchRel32(diffCalls[i], off);
        B(0x53, 0x41, 0x54, 0x41, 0x55, 0x41, 0x56, 0x41, 0x57, 0x57, 0x48, 0x83, 0xEC, 0x28);
        B(0x31, 0xDB, 0x48, 0x85, 0xC9, 0x0F, 0x84); int dN0 = text.Count; U32(0); B(0x48, 0x85, 0xD2, 0x0F, 0x84); int dN1 = text.Count; U32(0); B(0x4D, 0x85, 0xC0, 0x0F, 0x8E); int dN2 = text.Count; U32(0); B(0x49, 0x89, 0xCC, 0x49, 0x89, 0xD5, 0x4D, 0x89, 0xC6, 0x45, 0x31, 0xFF);
        int dL = text.Count; B(0x4D, 0x39, 0xF7, 0x0F, 0x83); int dEnd = text.Count; U32(0);
        B(0x43, 0x0F, 0xB6, 0x04, 0x3C, 0x43, 0x0F, 0xB6, 0x0C, 0x3D, 0x38, 0xC8, 0x0F, 0x84); int dEq = text.Count; U32(0);
        B(0x48, 0xFF, 0xC3, 0x48, 0x83, 0xFB, 32, 0x0F, 0x87); int dNoP = text.Count; U32(0);
        B(0x48, 0x8D, 0x3D); Rip(PRINTBUF_RVA);
        B(0xC6, 0x07, (byte)'d', 0x48, 0xFF, 0xC7, 0xC6, 0x07, (byte)'+', 0x48, 0xFF, 0xC7);
        B(0x4C, 0x89, 0xF8); EmitAppendU64(); B(0xC6, 0x07, (byte)':', 0x48, 0xFF, 0xC7);
        B(0x43, 0x0F, 0xB6, 0x04, 0x3C); EmitAppendU64();
        B(0xC6, 0x07, (byte)'-', 0x48, 0xFF, 0xC7, 0xC6, 0x07, (byte)'>', 0x48, 0xFF, 0xC7);
        B(0x43, 0x0F, 0xB6, 0x04, 0x3D); EmitAppendU64();
        B(0xC6, 0x07, 13, 0x48, 0xFF, 0xC7, 0xC6, 0x07, 10, 0x48, 0xFF, 0xC7);
        EmitFlushPrintBuf(); PatchRel32(dNoP, text.Count); PatchRel32(dEq, text.Count);
        B(0x49, 0xFF, 0xC7); JmpRel32Back(dL);
        PatchRel32(dEnd, text.Count); PatchRel32(dN0, text.Count); PatchRel32(dN1, text.Count); PatchRel32(dN2, text.Count); B(0x48, 0x89, 0xD8);
        B(0x48, 0x83, 0xC4, 0x38, 0x5F, 0x41, 0x5F, 0x41, 0x5E, 0x41, 0x5D, 0x41, 0x5C, 0x5B, 0x48, 0x89, 0xEC, 0x5D, 0xC3);
    }
    void EmitFastCopyHelper() {
        if (fastCopyCalls.Count == 0) return;
        AlignText(16); int off = text.Count;
        for (int i = 0; i < fastCopyCalls.Count; i++) PatchRel32(fastCopyCalls[i], off);
        B(0x48, 0x85, 0xC9, 0x0F, 0x84); int done0 = text.Count; U32(0);
        B(0x48, 0x85, 0xD2, 0x0F, 0x84); int done1 = text.Count; U32(0);
        B(0x4D, 0x85, 0xC0, 0x0F, 0x8E); int done2 = text.Count; U32(0);
        B(0x48, 0x39, 0xD1, 0x0F, 0x84); int done3 = text.Count; U32(0);
        B(0x0F, 0x82); int fwd1 = text.Count; U32(0);
        B(0x4A, 0x8D, 0x04, 0x02, 0x48, 0x39, 0xC1, 0x0F, 0x83); int fwd2 = text.Count; U32(0);
        B(0x4C, 0x01, 0xC1, 0x4C, 0x01, 0xC2);
        int bwdL = text.Count; B(0x48, 0xFF, 0xC9, 0x48, 0xFF, 0xCA, 0x8A, 0x02, 0x88, 0x01, 0x49, 0xFF, 0xC8); JnzRel32Back(bwdL);
        B(0xC3);
        PatchRel32(fwd1, text.Count); PatchRel32(fwd2, text.Count);
        AlignText(16); int fvL = text.Count;
        B(0x49, 0x83, 0xF8, 32, 0x0F, 0x82); int fvEnd = text.Count; U32(0);
        B(0xC5, 0xFE, 0x6F, 0x02, 0xC5, 0xFE, 0x7F, 0x01, 0x48, 0x83, 0xC2, 32, 0x48, 0x83, 0xC1, 32, 0x49, 0x83, 0xE8, 32); JmpRel32Back(fvL);
        PatchRel32(fvEnd, text.Count); Vzeroupper();
        int fqL = text.Count; B(0x49, 0x83, 0xF8, 8, 0x0F, 0x82); int fqEnd = text.Count; U32(0);
        B(0x48, 0x8B, 0x02, 0x48, 0x89, 0x01, 0x48, 0x83, 0xC2, 8, 0x48, 0x83, 0xC1, 8, 0x49, 0x83, 0xE8, 8); JmpRel32Back(fqL);
        PatchRel32(fqEnd, text.Count); B(0x4D, 0x85, 0xC0, 0x0F, 0x84); int fbEnd = text.Count; U32(0);
        int fbL = text.Count; B(0x8A, 0x02, 0x88, 0x01, 0x48, 0xFF, 0xC2, 0x48, 0xFF, 0xC1, 0x49, 0xFF, 0xC8); JnzRel32Back(fbL);
        int dAll = text.Count; PatchRel32(done0, dAll); PatchRel32(done1, dAll); PatchRel32(done2, dAll); PatchRel32(done3, dAll); PatchRel32(fbEnd, dAll);
        B(0xC3); usedAvx = true;
    }
    void EmitFastFillHelper() {
        if (fastFillCalls.Count == 0) return;
        AlignText(16); int off = text.Count;
        for (int i = 0; i < fastFillCalls.Count; i++) PatchRel32(fastFillCalls[i], off);
        B(0x48, 0x85, 0xC9, 0x0F, 0x84); int d0 = text.Count; U32(0);
        B(0x4D, 0x85, 0xC0, 0x0F, 0x8E); int d1 = text.Count; U32(0);
        B(0x25, 0xFF, 0, 0, 0, 0xC5, 0xF9, 0x6E, 0xC0, 0xC4, 0xE2, 0x7D, 0x78, 0xC0);
        AlignText(16); int fvL = text.Count;
        B(0x49, 0x83, 0xF8, 32, 0x0F, 0x82); int fvEnd = text.Count; U32(0);
        B(0xC5, 0xFE, 0x7F, 0x01, 0x48, 0x83, 0xC1, 32, 0x49, 0x83, 0xE8, 32); JmpRel32Back(fvL);
        PatchRel32(fvEnd, text.Count); Vzeroupper();
        B(0x4D, 0x85, 0xC0, 0x0F, 0x84); int fbEnd = text.Count; U32(0);
        int fbL = text.Count; B(0x88, 0x01, 0x48, 0xFF, 0xC1, 0x49, 0xFF, 0xC8); JnzRel32Back(fbL);
        int dAll = text.Count; PatchRel32(d0, dAll); PatchRel32(d1, dAll); PatchRel32(fbEnd, dAll);
        B(0xC3); usedAvx = true;
    }
    void EmitFastSwapHelper() {
        if (fastSwapCalls.Count == 0) return;
        AlignText(16); int off = text.Count;
        for (int i = 0; i < fastSwapCalls.Count; i++) PatchRel32(fastSwapCalls[i], off);
        B(0x48, 0x85, 0xC9, 0x0F, 0x84); int d0 = text.Count; U32(0);
        B(0x48, 0x85, 0xD2, 0x0F, 0x84); int d1 = text.Count; U32(0);
        B(0x48, 0x39, 0xD1, 0x0F, 0x84); int d2 = text.Count; U32(0);
        B(0x4D, 0x85, 0xC0, 0x0F, 0x8E); int d3 = text.Count; U32(0);
        AlignText(16); int swV = text.Count;
        B(0x49, 0x83, 0xF8, 32, 0x0F, 0x82); int swEnd = text.Count; U32(0);
        B(0xC5, 0xFE, 0x6F, 0x01, 0xC5, 0xFE, 0x6F, 0x0A, 0xC5, 0xFE, 0x7F, 0x02, 0xC5, 0xFE, 0x7F, 0x09);
        B(0x48, 0x83, 0xC1, 32, 0x48, 0x83, 0xC2, 32, 0x49, 0x83, 0xE8, 32); JmpRel32Back(swV);
        PatchRel32(swEnd, text.Count); Vzeroupper();
        B(0x4D, 0x85, 0xC0, 0x0F, 0x84); int sbEnd = text.Count; U32(0);
        int sbL = text.Count; B(0x8A, 0x01, 0x44, 0x8A, 0x0A, 0x88, 0x02, 0x44, 0x88, 0x09, 0x48, 0xFF, 0xC1, 0x48, 0xFF, 0xC2, 0x49, 0xFF, 0xC8); JnzRel32Back(sbL);
        int dAll = text.Count; PatchRel32(d0, dAll); PatchRel32(d1, dAll); PatchRel32(d2, dAll); PatchRel32(d3, dAll); PatchRel32(sbEnd, dAll);
        B(0xC3); usedAvx = true;
    }
    void EmitScanHelper() {
        if (scanCalls.Count == 0) return;
        AlignText(16); int off = text.Count;
        for (int i = 0; i < scanCalls.Count; i++) PatchRel32(scanCalls[i], off);
        B(0x53, 0x56, 0x57, 0x41, 0x54, 0x41, 0x55, 0x41, 0x56, 0x41, 0x57, 0x48, 0x83, 0xEC, 0x20);
        B(0x48, 0x85, 0xC9, 0x0F, 0x84); int f0 = text.Count; U32(0);
        B(0x48, 0x85, 0xD2, 0x0F, 0x8E); int f1 = text.Count; U32(0);
        B(0x4D, 0x85, 0xC0, 0x0F, 0x88); int f2 = text.Count; U32(0);
        B(0x49, 0x89, 0xCC, 0x49, 0x89, 0xD5, 0x4C, 0x89, 0xC3);
        B(0x41, 0x8B, 0x01, 0x48, 0x89, 0x04, 0x24);
        B(0x4D, 0x63, 0x51, 4, 0x4C, 0x89, 0x54, 0x24, 8);
        B(0x4D, 0x8B, 0x71, 16, 0x4D, 0x8B, 0x79, 24);
        B(0x4C, 0x3B, 0x2C, 0x24, 0x0F, 0x82); int f3 = text.Count; U32(0);
        B(0x4C, 0x2B, 0x2C, 0x24, 0x4C, 0x39, 0xEB, 0x0F, 0x87); int f4 = text.Count; U32(0);
        B(0x48, 0x83, 0x7C, 0x24, 8, 0, 0x0F, 0x8C); int scStart = text.Count; U32(0);
        B(0x41, 0x0F, 0xB6, 0x41, 8, 0xC5, 0xF9, 0x6E, 0xC0, 0xC4, 0xE2, 0x7D, 0x78, 0xC0);
        AlignText(16); int avxL = text.Count;
        B(0x4C, 0x89, 0xE8, 0x48, 0x29, 0xD8, 0x48, 0x83, 0xF8, 32, 0x0F, 0x82); int scStart2 = text.Count; U32(0);
        B(0x49, 0x8D, 0x04, 0x1C, 0x48, 0x03, 0x44, 0x24, 8);
        B(0xC5, 0xFE, 0x6F, 0x08, 0xC5, 0xF5, 0x74, 0xC8, 0xC5, 0xFD, 0xD7, 0xF9);
        B(0x85, 0xFF, 0x0F, 0x85); int hMask = text.Count; U32(0);
        B(0x48, 0x83, 0xC3, 32); JmpRel32Back(avxL);
        PatchRel32(hMask, text.Count);
        int bitL = text.Count; B(0x0F, 0xBC, 0xC7, 0x48, 0x8D, 0x34, 0x03, 0x45, 0x31, 0xDB);
        int vL = text.Count; B(0x4C, 0x3B, 0x1C, 0x24, 0x0F, 0x83); int hit1 = text.Count; U32(0);
        B(0x4A, 0x8D, 0x04, 0x1E, 0x41, 0x0F, 0xB6, 0x04, 0x04, 0x43, 0x22, 0x04, 0x1F, 0x43, 0x3A, 0x04, 0x1E, 0x0F, 0x85); int miss1 = text.Count; U32(0);
        B(0x49, 0xFF, 0xC3); JmpRel32Back(vL);
        PatchRel32(miss1, text.Count); B(0x8D, 0x47, 0xFF, 0x21, 0xC7); JnzRel32Back(bitL);
        B(0x48, 0x83, 0xC3, 32); JmpRel32Back(avxL);
        PatchRel32(scStart, text.Count); PatchRel32(scStart2, text.Count);
        int sO = text.Count; B(0x4C, 0x39, 0xEB, 0x0F, 0x87); int f5 = text.Count; U32(0);
        B(0x48, 0x89, 0xDE, 0x45, 0x31, 0xDB);
        int svL = text.Count; B(0x4C, 0x3B, 0x1C, 0x24, 0x0F, 0x83); int hit2 = text.Count; U32(0);
        B(0x4A, 0x8D, 0x04, 0x1E, 0x41, 0x0F, 0xB6, 0x04, 0x04, 0x43, 0x22, 0x04, 0x1F, 0x43, 0x3A, 0x04, 0x1E, 0x0F, 0x85); int smiss = text.Count; U32(0);
        B(0x49, 0xFF, 0xC3); JmpRel32Back(svL);
        PatchRel32(smiss, text.Count); B(0x48, 0xFF, 0xC3); JmpRel32Back(sO);
        PatchRel32(hit1, text.Count); PatchRel32(hit2, text.Count); B(0x48, 0x89, 0xF0); B(0xE9); int sRet = text.Count; U32(0);
        int fAll = text.Count; PatchRel32(f0, fAll); PatchRel32(f1, fAll); PatchRel32(f2, fAll); PatchRel32(f3, fAll); PatchRel32(f4, fAll); PatchRel32(f5, fAll);
        B(0x48, 0xC7, 0xC0); U32(0xFFFFFFFFu);
        PatchRel32(sRet, text.Count); Vzeroupper();
        B(0x48, 0x83, 0xC4, 0x20, 0x41, 0x5F, 0x41, 0x5E, 0x41, 0x5D, 0x41, 0x5C, 0x5F, 0x5E, 0x5B, 0xC3);
        usedAvx = true;
    }
    void EmitWatchPollHelper() {
        if (watchPollCalls.Count == 0) return;
        AlignText(16); int off = text.Count;
        for (int i = 0; i < watchPollCalls.Count; i++) PatchRel32(watchPollCalls[i], off);
        B(0x55, 0x48, 0x89, 0xE5, 0x48, 0x83, 0xE4, 0xF0, 0x53, 0x41, 0x54, 0x41, 0x55, 0x41, 0x56, 0x41, 0x57, 0x57, 0x48, 0x83, 0xEC, 0x38);
        B(0x83, 0xE1, 15, 0xC1, 0xE1, 6);
        B(0x48, 0x8D, 0x1D); Rip(WATCH_META_RVA); B(0x48, 0x01, 0xCB);
        B(0x48, 0x83, 0x7B, 32, 0, 0x0F, 0x84); int wOff = text.Count; U32(0);
        B(0x4C, 0x8B, 0x23, 0x4C, 0x8B, 0x6B, 8, 0x4C, 0x8B, 0x73, 24, 0x45, 0x31, 0xFF, 0x31, 0xC0, 0x48, 0x89, 0x44, 0x24, 0x30);
        int wL = text.Count; B(0x4D, 0x39, 0xEF, 0x0F, 0x83); int wEnd = text.Count; U32(0);
        B(0x43, 0x0F, 0xB6, 0x04, 0x3C, 0x43, 0x0F, 0xB6, 0x0C, 0x3E, 0x38, 0xC8, 0x0F, 0x84); int wEq = text.Count; U32(0);
        B(0x48, 0xFF, 0x44, 0x24, 0x30);
        B(0x48, 0x83, 0x7C, 0x24, 0x30, 8, 0x0F, 0x87); int wNoP = text.Count; U32(0);
        B(0x48, 0x8D, 0x3D); Rip(PRINTBUF_RVA);
        B(0xC6, 0x07, (byte)'[', 0x48, 0xFF, 0xC7, 0xC6, 0x07, (byte)'w', 0x48, 0xFF, 0xC7, 0xC6, 0x07, (byte)']', 0x48, 0xFF, 0xC7, 0xC6, 0x07, (byte)' ', 0x48, 0xFF, 0xC7);
        B(0x48, 0x8B, 0x73, 16);
        int lbL = text.Count; B(0x8A, 0x06, 0x84, 0xC0, 0x74, 0x0A, 0x88, 0x07, 0x48, 0xFF, 0xC6, 0x48, 0xFF, 0xC7); B(0xEB, (byte)(lbL - (text.Count + 2)));
        B(0xC6, 0x07, (byte)'+', 0x48, 0xFF, 0xC7);
        B(0x4C, 0x89, 0xF8); EmitAppendU64(); B(0xC6, 0x07, (byte)':', 0x48, 0xFF, 0xC7);
        B(0x43, 0x0F, 0xB6, 0x04, 0x3E); EmitAppendU64();
        B(0xC6, 0x07, (byte)'-', 0x48, 0xFF, 0xC7, 0xC6, 0x07, (byte)'>', 0x48, 0xFF, 0xC7);
        B(0x43, 0x0F, 0xB6, 0x04, 0x3C); EmitAppendU64();
        B(0xC6, 0x07, (byte)' ', 0x48, 0xFF, 0xC7, 0x0F, 0x31, 0x48, 0xC1, 0xE2, 0x20, 0x48, 0x09, 0xD0); EmitAppendU64();
        B(0xC6, 0x07, 13, 0x48, 0xFF, 0xC7, 0xC6, 0x07, 10, 0x48, 0xFF, 0xC7);
        EmitFlushPrintBuf();
        PatchRel32(wNoP, text.Count);
        B(0x43, 0x0F, 0xB6, 0x04, 0x3C, 0x43, 0x88, 0x04, 0x3E);
        PatchRel32(wEq, text.Count);
        B(0x49, 0xFF, 0xC7); JmpRel32Back(wL);
        PatchRel32(wEnd, text.Count); B(0x48, 0x8B, 0x44, 0x24, 0x30); B(0xE9); int wRet = text.Count; U32(0);
        PatchRel32(wOff, text.Count); B(0x31, 0xC0); PatchRel32(wRet, text.Count);
        B(0x48, 0x83, 0xC4, 0x38, 0x5F, 0x41, 0x5F, 0x41, 0x5E, 0x41, 0x5D, 0x41, 0x5C, 0x5B, 0x48, 0x89, 0xEC, 0x5D, 0xC3);
    }
    void EmitWorkers() {
        for (int wi = 0; wi < workers.Count; wi++) {
            WorkerSpec w = workers[wi]; AlignText(16); int entry = text.Count;
            for (int p = 0; p < w.LeaPatches.Count; p++) PatchRel32(w.LeaPatches[p], entry);
            B(0x48, 0x83, 0xEC, 0x28, 0x48, 0x89, 0xC8, 0x48, 0x6B, 0xC0, 96);
            B(0x48, 0x8D, 0x15); Rip(w.Va.Rva); B(0x4C, 0x8D, 0x04, 0x02);
            B(0x48, 0x8D, 0x15); Rip(w.Vb.Rva); B(0x4C, 0x8D, 0x0C, 0x02); B(0x4C, 0x8B, 0x25); Rip(PAR_ITERS_RVA);
            B(0xC4, 0xC1, 0x7C, 0x10, 0x00, 0xC4, 0xC1, 0x7C, 0x10, 0x48, 0x20, 0xC4, 0xC1, 0x7C, 0x10, 0x50, 0x40);
            B(0xC4, 0x41, 0x7C, 0x10, 0x19, 0xC4, 0x41, 0x7C, 0x10, 0x61, 0x20, 0xC4, 0x41, 0x7C, 0x10, 0x69, 0x40);
            VmovupsLoad(3, w.Vn.Rva); VmovupsLoad(4, w.Vn.Rva + 32); VmovupsLoad(5, w.Vn.Rva + 64);
            VmovupsLoad(7, constTwo8fRva); Vmulps(8, 3, 7, false); Vmulps(9, 4, 7, false); Vmulps(10, 5, 7, false);
            AlignText(16); int ls = text.Count;
            Vmulps(6, 0, 3, false); Vmulps(14, 11, 3, false); Vfmadd231ps(6, 1, 4, false); Vfmadd231ps(14, 12, 4, false);
            Vfmadd231ps(6, 2, 5, false); Vfmadd231ps(14, 13, 5, false); Vfnmadd231ps(0, 8, 6, false); Vfnmadd231ps(11, 8, 14, false);
            Vfnmadd231ps(1, 9, 6, false); Vfnmadd231ps(12, 9, 14, false); Vfnmadd231ps(2, 10, 6, false); Vfnmadd231ps(13, 10, 14, false);
            B(0x49, 0xFF, 0xCC, 0x0F, 0x85); text.AddRange(BitConverter.GetBytes(ls - (text.Count + 4)));
            B(0xC4, 0xC1, 0x7C, 0x11, 0x00, 0xC4, 0xC1, 0x7C, 0x11, 0x48, 0x20, 0xC4, 0xC1, 0x7C, 0x11, 0x50, 0x40);
            B(0xC4, 0x41, 0x7C, 0x11, 0x19, 0xC4, 0x41, 0x7C, 0x11, 0x61, 0x20, 0xC4, 0x41, 0x7C, 0x11, 0x69, 0x40);
            Vzeroupper(); B(0x31, 0xC0, 0x48, 0x83, 0xC4, 0x28, 0xC3);
        }
    }

    int EditDist(string a, string b) {
        int n = a.Length, m = b.Length; int[,] dp = new int[n + 1, m + 1];
        for (int i = 0; i <= n; i++) dp[i, 0] = i; for (int j = 0; j <= m; j++) dp[0, j] = j;
        for (int i = 1; i <= n; i++) for (int j = 1; j <= m; j++)
            dp[i, j] = Math.Min(Math.Min(dp[i-1,j]+1, dp[i,j-1]+1), dp[i-1,j-1] + (a[i-1]==b[j-1]?0:1));
        return dp[n, m];
    }
    Exception RichErr(int ln, string code, string msg, string tok, string help) {
        StringBuilder sb = new StringBuilder();
        sb.AppendLine("error[" + code + "]: " + msg);
        sb.AppendLine(" --> " + srcFile + ":" + ln);
        if (ln >= 1 && ln <= srcLines.Length) {
            string sl = srcLines[ln - 1].Replace("\r", ""), lnum = ln.ToString();
            string pad = new string(' ', lnum.Length);
            int col = (tok.Length > 0) ? Math.Max(0, sl.IndexOf(tok)) : 0;
            int w = (tok.Length > 0) ? tok.Length : Math.Max(1, sl.Trim().Length);
            sb.AppendLine(pad + " |");
            sb.AppendLine(lnum + " | " + sl);
            sb.Append(pad + " | " + new string(' ', col) + new string('^', w));
            if (tok.Length > 0) {
                string best = ""; int bd = 99;
                string[] kws = new string[]{"window","gpu_init","gpu_shader","omvtrace_draw","gpu_clear","gpu_rect","gpu_text","gpu_num","gpu_fnum","fps_hud","ai_bench","emit","while","if","fn","call","sleep","mouse_x","mouse_y","mouse_down","key"};
                foreach (string v in vars.Keys) { int d = EditDist(tok, v); if (d < bd) { bd = d; best = v; } }
                for (int k = 0; k < kws.Length; k++) { int d = EditDist(tok, kws[k]); if (d < bd) { bd = d; best = kws[k]; } }
                if (bd <= 3 && best.Length > 0) sb.Append(" did you mean '" + best + "'?");
            }
            sb.AppendLine();
        }
        if (help.Length > 0) sb.AppendLine("   = help: " + help);
        return new Exception(sb.ToString().TrimEnd());
    }
    static byte[] OmlzCompress(byte[] src) {
        List<byte> outB = new List<byte>();
        outB.Add((byte)'O'); outB.Add((byte)'M'); outB.Add((byte)'L'); outB.Add((byte)'Z');
        outB.AddRange(BitConverter.GetBytes((uint)src.Length));
        int[] ht = new int[4096]; for (int k = 0; k < 4096; k++) ht[k] = -1;
        List<byte> lit = new List<byte>(); int i = 0;
        Action flushLit = delegate() {
            int pos = 0;
            while (pos < lit.Count) {
                int chunk = Math.Min(127, lit.Count - pos);
                outB.Add((byte)chunk);
                for (int j = 0; j < chunk; j++) outB.Add(lit[pos + j]);
                pos += chunk;
            }
            lit.Clear();
        };
        while (i < src.Length) {
            int bestLen = 0, bestDist = 0;
            if (i + 3 < src.Length) {
                int h = ((src[i] * 2654435761u.GetHashCode()) ^ (src[i + 1] << 4) ^ src[i + 2]) & 4095;
                int cand = ht[h]; ht[h] = i;
                if (cand >= 0 && i - cand <= 4095) {
                    int ml = 0;
                    while (ml < 127 && i + ml < src.Length && src[cand + ml] == src[i + ml]) ml++;
                    if (ml >= 4) { bestLen = ml; bestDist = i - cand; }
                }
            }
            if (bestLen >= 4) {
                flushLit();
                outB.Add((byte)(0x80 | bestLen));
                outB.Add((byte)(bestDist & 0xFF)); outB.Add((byte)(bestDist >> 8));
                i += bestLen;
            } else { lit.Add(src[i]); i++; }
        }
        flushLit();
        return outB.ToArray();
    }

    byte[] BuildElf64(string source, string fileName) {
        srcFile = fileName;
        List<string> rL = new List<string>(), oL0 = new List<string>(), oL1 = new List<string>(), oL = new List<string>();
        List<int> rN = new List<int>(), oN0 = new List<int>(), oN1 = new List<int>(), oN = new List<int>();
        PreprocessLines(source, rL, rN);
        ParseModelsAndPragmas(rL, rN, oL0, oN0, NativeConfig.LoadDict());
        StructLayoutEngine.ParseAndStrip(oL0, oN0, structs, oL1, oN1, notes);
        ConstEvalEngine.Process(oL1, oN1, structs, consts, constTables, oL, oN, notes);

        byte[] elf = new byte[0x8000];
        elf[0]=0x7F; elf[1]=(byte)'E'; elf[2]=(byte)'L'; elf[3]=(byte)'F'; elf[4]=2; elf[5]=1; elf[6]=1;
        BitConverter.GetBytes((ushort)2).CopyTo(elf, 16); BitConverter.GetBytes((ushort)0x3E).CopyTo(elf, 18);
        BitConverter.GetBytes((uint)1).CopyTo(elf, 20); BitConverter.GetBytes((ulong)0x401000UL).CopyTo(elf, 24);
        BitConverter.GetBytes((ulong)64UL).CopyTo(elf, 32); BitConverter.GetBytes((ushort)64).CopyTo(elf, 52);
        BitConverter.GetBytes((ushort)56).CopyTo(elf, 54); BitConverter.GetBytes((ushort)2).CopyTo(elf, 56);
        BitConverter.GetBytes((uint)1).CopyTo(elf, 64); BitConverter.GetBytes((uint)5).CopyTo(elf, 68);
        BitConverter.GetBytes((ulong)0x400000UL).CopyTo(elf, 80); BitConverter.GetBytes((ulong)0x400000UL).CopyTo(elf, 88);
        BitConverter.GetBytes((ulong)0x8000UL).CopyTo(elf, 96); BitConverter.GetBytes((ulong)0x8000UL).CopyTo(elf, 104); BitConverter.GetBytes((ulong)0x1000UL).CopyTo(elf, 112);
        BitConverter.GetBytes((uint)1).CopyTo(elf, 120); BitConverter.GetBytes((uint)6).CopyTo(elf, 124);
        BitConverter.GetBytes((ulong)0x600000UL).CopyTo(elf, 136); BitConverter.GetBytes((ulong)0x600000UL).CopyTo(elf, 144);
        BitConverter.GetBytes((ulong)0x100000UL).CopyTo(elf, 160); BitConverter.GetBytes((ulong)0x1000UL).CopyTo(elf, 168);

        List<byte> lt = new List<byte>(); int roPos = 0x6000; ulong nextVar = 0x600000UL;
        Dictionary<string, ulong> lvars = new Dictionary<string, ulong>();
        Func<string, ulong> getVar = delegate(string vn) {
            if (!lvars.ContainsKey(vn)) { lvars[vn] = nextVar; nextVar += 8; }
            return lvars[vn];
        };
        Action<int, int> p32 = delegate(int p, int t) { byte[] rb = BitConverter.GetBytes(t - (p + 4)); for (int k = 0; k < 4; k++) lt[p + k] = rb[k]; };
        Action<string> sysWrite = delegate(string msg) {
            byte[] bs = Encoding.UTF8.GetBytes(msg); if (roPos + bs.Length > 0x8000) throw new Exception("elf64 .rodata full");
            int va = 0x400000 + roPos; Array.Copy(bs, 0, elf, roPos, bs.Length); roPos += bs.Length;
            lt.AddRange(new byte[]{0xB8,1,0,0,0, 0xBF,1,0,0,0, 0x48,0x8D,0x35});
            lt.AddRange(BitConverter.GetBytes(va - (0x401000 + lt.Count + 4)));
            lt.Add(0xBA); lt.AddRange(BitConverter.GetBytes((uint)bs.Length)); lt.AddRange(new byte[]{0x0F,0x05});
        };
        Action emitPrintRax = delegate() {
            lt.AddRange(new byte[]{
                0x48,0x83,0xEC,0x20, 0x48,0x8D,0x74,0x24,0x1F, 0xC6,0x06,0x0A,
                0x49,0xC7,0xC0,1,0,0,0, 0x45,0x31,0xC9,
                0x48,0x85,0xC0, 0x79,0x06, 0x48,0xF7,0xD8, 0x41,0xB1,0x01,
                0x48,0xC7,0xC1,10,0,0,0,
                0x31,0xD2, 0x48,0xF7,0xF1, 0x80,0xC2,0x30, 0x48,0xFF,0xCE, 0x88,0x16, 0x49,0xFF,0xC0, 0x48,0x85,0xC0, 0x75,0xEB,
                0x45,0x84,0xC9, 0x74,0x09, 0x48,0xFF,0xCE, 0xC6,0x06,0x2D, 0x49,0xFF,0xC0,
                0xB8,1,0,0,0, 0xBF,1,0,0,0, 0x4C,0x89,0xC2, 0x0F,0x05,
                0x48,0x83,0xC4,0x20
            });
        };
        Action<string, int[], int> emitElfExpr = null;
        emitElfExpr = delegate(string s, int[] pr, int mp) {
            while (pr[0] < s.Length && (s[pr[0]] == ' ' || s[pr[0]] == '\t')) pr[0]++;
            if (pr[0] < s.Length && s[pr[0]] == '(') {
                pr[0]++; emitElfExpr(s, pr, 0);
                while (pr[0] < s.Length && (s[pr[0]] == ' ' || s[pr[0]] == '\t')) pr[0]++;
                if (pr[0] < s.Length && s[pr[0]] == ')') pr[0]++;
            } else if (pr[0] < s.Length && s[pr[0]] == '-') {
                pr[0]++; emitElfExpr(s, pr, 10); lt.AddRange(new byte[]{0x48, 0xF7, 0xD8});
            } else if (pr[0] < s.Length && s[pr[0]] == '~') {
                pr[0]++; emitElfExpr(s, pr, 10); lt.AddRange(new byte[]{0x48, 0xF7, 0xD0});
            } else {
                int st = pr[0];
                while (pr[0] < s.Length && (char.IsLetterOrDigit(s[pr[0]]) || s[pr[0]] == '_')) pr[0]++;
                string tok = s.Substring(st, pr[0] - st);
                if (tok.Length == 0) throw new Exception("elf64: empty token in '" + s + "' at " + pr[0]);
                if (lvars.ContainsKey(tok)) {
                    lt.AddRange(new byte[]{0x48, 0xBB}); lt.AddRange(BitConverter.GetBytes(lvars[tok]));
                    lt.AddRange(new byte[]{0x48, 0x8B, 0x03});
                } else {
                    long v;
                    if (tok.StartsWith("0x") || tok.StartsWith("0X")) v = Convert.ToInt64(tok.Substring(2), 16);
                    else if (!long.TryParse(tok, out v)) throw new Exception("elf64: undeclared var or invalid int '" + tok + "' in '" + s + "'");
                    if (v == 0) lt.AddRange(new byte[]{0x31, 0xC0});
                    else if (v > 0 && v <= 0x7FFFFFFFL) { lt.Add(0xB8); lt.AddRange(BitConverter.GetBytes((uint)v)); }
                    else { lt.AddRange(new byte[]{0x48, 0xB8}); lt.AddRange(BitConverter.GetBytes((ulong)v)); }
                }
            }
            while (true) {
                while (pr[0] < s.Length && (s[pr[0]] == ' ' || s[pr[0]] == '\t')) pr[0]++;
                if (pr[0] >= s.Length) break;
                string op = ""; int prec = 0;
                if (pr[0] + 1 < s.Length && s[pr[0]] == '<' && s[pr[0] + 1] == '<') { op = "<<"; prec = 4; }
                else if (pr[0] + 1 < s.Length && s[pr[0]] == '>' && s[pr[0] + 1] == '>') { op = ">>"; prec = 4; }
                else {
                    char c = s[pr[0]];
                    if (c == '|') { op = "|"; prec = 1; }
                    else if (c == '^') { op = "^"; prec = 2; }
                    else if (c == '&') { op = "&"; prec = 3; }
                    else if (c == '+' || c == '-') { op = c.ToString(); prec = 5; }
                    else if (c == '*' || c == '/' || c == '%') { op = c.ToString(); prec = 6; }
                    else break;
                }
                if (prec < mp) break;
                pr[0] += op.Length; lt.Add(0x50);
                emitElfExpr(s, pr, prec + 1);
                lt.AddRange(new byte[]{0x48, 0x89, 0xC1, 0x58});
                if (op == "+") lt.AddRange(new byte[]{0x48, 0x01, 0xC8});
                else if (op == "-") lt.AddRange(new byte[]{0x48, 0x29, 0xC8});
                else if (op == "*") lt.AddRange(new byte[]{0x48, 0x0F, 0xAF, 0xC1});
                else if (op == "/") lt.AddRange(new byte[]{0x48, 0x99, 0x48, 0xF7, 0xF9});
                else if (op == "%") lt.AddRange(new byte[]{0x48, 0x99, 0x48, 0xF7, 0xF9, 0x48, 0x89, 0xD0});
                else if (op == "&") lt.AddRange(new byte[]{0x48, 0x21, 0xC8});
                else if (op == "|") lt.AddRange(new byte[]{0x48, 0x09, 0xC8});
                else if (op == "^") lt.AddRange(new byte[]{0x48, 0x31, 0xC8});
                else if (op == "<<") lt.AddRange(new byte[]{0x48, 0xD3, 0xE0});
                else if (op == ">>") lt.AddRange(new byte[]{0x48, 0xD3, 0xF8});
            }
        };
        Action<string> emitExpr = delegate(string s) { emitElfExpr(s, new int[]{0}, 0); };
        Func<string, int> emitCondFalse = null;
        Func<string, int> emitSingleCond = delegate(string cd) {
            cd = cd.Trim();
            string op; int ix = FindCmpOp(cd, out op);
            if (ix > 0) {
                {
                    emitExpr(cd.Substring(0, ix)); lt.Add(0x50);
                    emitExpr(cd.Substring(ix + op.Length));
                    lt.AddRange(new byte[]{0x48,0x89,0xC1, 0x58, 0x48,0x39,0xC8, 0x0F});
                    lt.Add((byte)(op==">"?0x8E:op=="<"?0x8D:op==">="?0x8C:op=="<="?0x8F:op=="=="?0x85:0x84));
                    int p = lt.Count; lt.AddRange(BitConverter.GetBytes(0)); return p;
                }
            }
            emitExpr(cd); lt.AddRange(new byte[]{0x48,0x85,0xC0,0x0F,0x84});
            int pz = lt.Count; lt.AddRange(BitConverter.GetBytes(0)); return pz;
        };
        emitCondFalse = delegate(string cd) {
            if (cd.Contains("||")) {
                string[] ps = cd.Split(new string[]{"||"}, StringSplitOptions.RemoveEmptyEntries);
                List<int> tt = new List<int>();
                for (int k = 0; k < ps.Length; k++) {
                    int f = emitCondFalse(ps[k].Trim());
                    if (k < ps.Length - 1) { lt.Add(0xE9); tt.Add(lt.Count); lt.AddRange(BitConverter.GetBytes(0)); p32(f, lt.Count); }
                    else { for (int j = 0; j < tt.Count; j++) p32(tt[j], lt.Count); return f; }
                }
            }
            if (cd.Contains("&&")) {
                string[] ps = cd.Split(new string[]{"&&"}, StringSplitOptions.RemoveEmptyEntries);
                List<int> tf = new List<int>();
                for (int k = 0; k < ps.Length; k++) tf.Add(emitSingleCond(ps[k].Trim()));
                lt.Add(0xE9); int ok = lt.Count; lt.AddRange(BitConverter.GetBytes(0));
                for (int j = 0; j < tf.Count; j++) p32(tf[j], lt.Count);
                lt.Add(0xE9); int pa = lt.Count; lt.AddRange(BitConverter.GetBytes(0));
                p32(ok, lt.Count); return pa;
            }
            return emitSingleCond(cd);
        };

        sysWrite("ompivec 3.0.0 linux elf64 (native x86-64, no-libc) - " + fileName + "\n");
        foreach (KeyValuePair<string, ModelDef> kv in models) sysWrite("model " + kv.Key + " (" + kv.Value.TotalParams + " params)\n");
        Stack<int[]> blks = new Stack<int[]>();
        for (int ei = 0; ei < oL.Count; ei++) {
            string ol = DesugarStmt(oL[ei]);
            if (ol.Length == 0) continue; if (ol.StartsWith("f64 ") || ol.StartsWith("v3 ") || ol.StartsWith("v3x4 ") || ol.StartsWith("v3x8f ") || ol.StartsWith("unit ") || ol.StartsWith("fn ") || ol.StartsWith("export fn ")) throw new Exception("elf64: '" + ol.Split(' ')[0] + "' is not supported in --target linux (use --target cpp --cc for float/SIMD/fn on Linux)");
            if (ol.StartsWith("emit ")) {
                string arg = ol.Substring(5).Trim();
                if (arg.StartsWith("\"") && arg.EndsWith("\"")) sysWrite(UnescapeStr(arg.Substring(1, arg.Length - 2), false));
                else { emitExpr(arg); emitPrintRax(); }
            } else if (ol.StartsWith("while ")) {
                int st = lt.Count, ex = emitCondFalse(ol.Substring(6).Replace("{", "").Trim());
                blks.Push(new int[]{1, st, ex});
            } else if (ol.StartsWith("if ")) {
                int sk = emitCondFalse(ol.Substring(3).Replace("{", "").Trim());
                blks.Push(new int[]{0, sk, 0});
            } else if (ol == "}") {
                if (blks.Count == 0) continue;
                int[] b = blks.Pop();
                if (b[0] == 1) { lt.Add(0xE9); lt.AddRange(BitConverter.GetBytes(b[1] - (lt.Count + 4))); p32(b[2], lt.Count); }
                else if (b[0] == 0 && ei + 1 < oL.Count && oL[ei + 1].Trim().StartsWith("else") && oL[ei + 1].Trim().EndsWith("{")) {
                    lt.Add(0xE9); int ep = lt.Count; lt.AddRange(BitConverter.GetBytes(0));
                    p32(b[1], lt.Count); blks.Push(new int[]{2, ep, 0}); ei++;
                } else p32(b[1], lt.Count);
            } else if (ol.StartsWith("i64 ") || ol.IndexOf('=') > 0) {
                string body = ol.StartsWith("i64 ") ? ol.Substring(4).Trim() : ol;
                int eq = body.IndexOf('=');
                if (eq > 0 && IsSimpleIdent(body.Substring(0, eq).Trim())) {
                    string vn = body.Substring(0, eq).Trim(); ulong addr = getVar(vn);
                    emitExpr(body.Substring(eq + 1));
                    lt.AddRange(new byte[]{0x48, 0xBB}); lt.AddRange(BitConverter.GetBytes(addr));
                    lt.AddRange(new byte[]{0x48, 0x89, 0x03});
                }
            }
        }
        lt.AddRange(new byte[]{0xB8,60,0,0,0, 0x31,0xFF, 0x0F,0x05});
        if (lt.Count > 0x5000) throw new Exception("elf64 .text exceeded 20KB");
        Array.Copy(lt.ToArray(), 0, elf, 0x1000, lt.Count);
        return elf;
    }
    static ulong Fnv64(string s) { ulong h = 14695981039346656037UL; foreach (char c in s) { h ^= (byte)c; h *= 1099511628211UL; } return h; }
    byte[] BuildOmcContainer(string source, string fileName, string baseDir, string encPass) {
        srcFile = fileName; List<string> rL = new List<string>(), oL = new List<string>(); List<int> rN = new List<int>(), oN = new List<int>();
        PreprocessLines(source, rL, rN); ParseModelsAndPragmas(rL, rN, oL, oN, NativeConfig.LoadDict());
        string shaderPath = Path.Combine(baseDir, "shaders", "omvtrace.glsl");
        byte[] rawSh = File.Exists(shaderPath) ? File.ReadAllBytes(shaderPath) : Encoding.ASCII.GetBytes("// omv");
        byte[] cmpSh = OmlzCompress(rawSh); uint crcOrig = SoftCrc32(rawSh, 0, rawSh.Length);
        bool enc = !string.IsNullOrEmpty(encPass);
        if (enc) { ulong k64 = Fnv64(encPass); for (int i = 0; i < cmpSh.Length; i++) cmpSh[i] ^= (byte)((k64 >> ((i & 7) * 8)) & 0xFF); }
        byte[] cover = new byte[16 * 16 * 4];
        for (int y = 0; y < 16; y++) for (int x = 0; x < 16; x++) { double dx = x - 7.5, dy = y - 7.5, d = Math.Sqrt(dx * dx + dy * dy); int idx = (y * 16 + x) * 4; cover[idx] = 0x0E; cover[idx+1] = 0x14; cover[idx+2] = 0x1F; cover[idx+3] = 0xFF; if (d >= 3.3 && d <= 5.6) { cover[idx] = 0x4F; cover[idx+1] = 0xC3; cover[idx+2] = 0xF7; } }
        int coverOff = 64, shOff = coverOff + cover.Length, tenOff = (shOff + cmpSh.Length + 63) & ~63, tenSize = 4096;
        byte[] omc = new byte[tenOff + tenSize];
        omc[0]=(byte)'O'; omc[1]=(byte)'M'; omc[2]=(byte)'C'; omc[3]=(byte)'V';
        BitConverter.GetBytes((uint)(enc ? 3 : 2)).CopyTo(omc, 4); BitConverter.GetBytes((uint)(enc ? 0x1F : 0x0F)).CopyTo(omc, 8);
        BitConverter.GetBytes((uint)coverOff).CopyTo(omc, 12); BitConverter.GetBytes((uint)cover.Length).CopyTo(omc, 16);
        BitConverter.GetBytes((uint)rawSh.Length).CopyTo(omc, 20); BitConverter.GetBytes((uint)shOff).CopyTo(omc, 24); BitConverter.GetBytes((uint)cmpSh.Length).CopyTo(omc, 28);
        BitConverter.GetBytes((uint)tenOff).CopyTo(omc, 32); BitConverter.GetBytes((uint)tenSize).CopyTo(omc, 36);
        BitConverter.GetBytes(crcOrig).CopyTo(omc, 40);
        Array.Copy(cover, 0, omc, coverOff, cover.Length); Array.Copy(cmpSh, 0, omc, shOff, cmpSh.Length);
        byte[] fHalf = BitConverter.GetBytes(0.5f); for (int p = 0; p < tenSize; p += 4) Array.Copy(fHalf, 0, omc, tenOff + p, 4);
        return omc;
    }
    bool IsControlBreak(string s) {
        return s.StartsWith("while ") || s.StartsWith("if ") || s == "}" || s.StartsWith("fn ") || s.StartsWith("export fn ") || s.StartsWith("call ") ||
               s.StartsWith("repeat ") || s.StartsWith("bench ") || s.StartsWith("watch(") || s.StartsWith("assert(") || s.StartsWith("return") || s.StartsWith("loop ") || s.StartsWith("parallel ") || s.StartsWith("budget ") || s.StartsWith("gpu_") ||
               s.StartsWith("ai_") || s.StartsWith("ram_") || s.StartsWith("disk_") || s.StartsWith("audio_") ||
               s.StartsWith("gemm_") || s.StartsWith("rmsnorm_") || s.StartsWith("softmax_") || s.StartsWith("silu_") || s.StartsWith("mem_") || s.StartsWith("simd_") || s.StartsWith("nn_") || s.StartsWith("http_") || s.StartsWith("mega_") || s.StartsWith("emit ") || s.StartsWith("c_event(") || s.StartsWith("xor_crypt(") || s.StartsWith("ws_") || s.StartsWith("tcp_") || s.StartsWith("env_") || s.StartsWith("file_") || s.StartsWith("asm") || s.StartsWith("arena_") || s.StartsWith("call_ptr(") || s.StartsWith("spawn_thread(") || s.StartsWith("else");
    }
    public byte[] CompileExe(string source, string fileName, Dictionary<string, string> natDict) {
        srcFile = fileName; string effDir = string.IsNullOrEmpty(srcDirHint) ? AppDomain.CurrentDomain.BaseDirectory : srcDirHint; source = OmvV3.ExpandImports(source, effDir, notes); source = AddonEngine.Expand(source, effDir, notes); source = OmvV3.ProtectAsmComments(source); srcLines = source.TrimStart('\uFEFF').Split('\n');
        vars["ms"] = new VarInfo("ms", "i64", false, MS_RVA);
        vars["cycles"] = new VarInfo("cycles", "i64", false, CYC_RVA);
        vars["win_open"] = new VarInfo("win_open", "i64", false, WINOPEN_RVA);
        vars["fps"] = new VarInfo("fps", "i64", false, FPS_RVA);
        vars["us"] = new VarInfo("us", "i64", false, US_RVA);
        vars["frame_us"] = new VarInfo("frame_us", "i64", false, FRAME_US_RVA);
        vars["last_gflops"] = new VarInfo("last_gflops", "f64", false, LAST_GFLOPS_RVA);
        vars["last_rambw"] = new VarInfo("last_rambw", "f64", false, LAST_RAMBW_RVA);
        vars["last_omc_us"] = new VarInfo("last_omc_us", "i64", false, LAST_OMC_US_RVA);
        vars["last_omc_ratio"] = new VarInfo("last_omc_ratio", "i64", false, LAST_OMC_RATIO_RVA);
        vars["last_ramcpy"] = new VarInfo("last_ramcpy", "f64", false, LAST_RAMCPY_RVA);
        vars["arena_used"] = new VarInfo("arena_used", "i64", false, ARENA_USED_RVA);
        vars["http_count"] = new VarInfo("http_count", "i64", false, HTTP_COUNT_RVA);
        vars["http_bytes"] = new VarInfo("http_bytes", "i64", false, HTTP_BYTES_RVA);
        vars["http_status"] = new VarInfo("http_status", "i64", false, HTTP_STATUS_RVA);
        vars["http_us"] = new VarInfo("http_us", "i64", false, HTTP_US_RVA);
        vars["http_crc"] = new VarInfo("http_crc", "i64", false, HTTP_CRC_RVA);
        vars["mega_score"] = new VarInfo("mega_score", "i64", false, MEGA_SCORE_RVA);
        vars["disk_bytes"] = new VarInfo("disk_bytes", "i64", false, DISK_BYTES_RVA);
        vars["last_disk_mbps"] = new VarInfo("last_disk_mbps", "f64", false, LAST_DISK_MBPS_RVA);
        vars["event_count"] = new VarInfo("event_count", "i64", false, EVENT_COUNT_RVA);
        vars["last_event_hash"] = new VarInfo("last_event_hash", "i64", false, LAST_EV_HASH_RVA);
        vars["last_event_val"] = new VarInfo("last_event_val", "i64", false, LAST_EV_VAL_RVA);
        vars["api_ret"] = new VarInfo("api_ret", "i64", false, API_RET_RVA);

        List<string> rawLines = new List<string>(); List<int> rawNums = new List<int>(); PreprocessLines(source, rawLines, rawNums);
        List<string> lines0 = new List<string>(); List<int> nums0 = new List<int>(); ParseModelsAndPragmas(rawLines, rawNums, lines0, nums0, natDict); List<string> lines1 = new List<string>(); List<int> nums1 = new List<int>(); StructLayoutEngine.ParseAndStrip(lines0, nums0, structs, lines1, nums1, notes); List<string> lines1b = new List<string>(); List<int> nums1b = new List<int>(); OmvV3.TransformHighLevel(lines1, nums1, structs, consts, lines1b, nums1b, notes); List<string> lines = new List<string>(); List<int> lineNums = new List<int>(); ConstEvalEngine.Process(lines1b, nums1b, structs, consts, constTables, lines, lineNums, notes); if (customBssSize > 0) BSS_SIZE = Math.Max(MIN_BSS_SIZE, (customBssSize + 0xFFF) & ~0xFFF); for (int fsi = 0; fsi < lines.Count; fsi++) { string fl = lines[fsi]; if (fl.StartsWith("fn ") || fl.StartsWith("export fn ")) { string fh = (fl.StartsWith("export fn ") ? fl.Substring(10) : fl.Substring(3)).Replace("{","").Trim(); int fop2 = fh.IndexOf("("), fcp2 = fh.LastIndexOf(")"); string fnm2 = (fop2 > 0 ? fh.Substring(0, fop2) : fh).Trim(); declaredFns.Add(fnm2); if (!fnParamRvas.ContainsKey(fnm2)) { List<int> pr = new List<int>(); string ps2 = (fop2 > 0 && fcp2 > fop2 + 1) ? fh.Substring(fop2 + 1, fcp2 - fop2 - 1).Trim() : ""; if (ps2.Length > 0) { string[] pns2 = SplitArgs(ps2); for (int pi2 = 0; pi2 < pns2.Length; pi2++) { VarInfo pv2 = AllocVar("__p_" + fnm2 + "_" + pi2 + "_" + pns2[pi2].Trim(), "i64", false); usedVars.Add(pv2.Name); pr.Add(pv2.Rva); } } fnParamRvas[fnm2] = pr; } } } natCfg = NativeConfig.FromDict(natDict); ScanUsedDlls(lines); BuildImports(); foreach (KeyValuePair<string, List<long>> tckv in constTables) { if ((rdataPos & 7) != 0) rdataPos = (rdataPos + 7) & ~7; int trva = RDATA_RVA + rdataPos; for (int ti = 0; ti < tckv.Value.Count; ti++) { if (rdataPos + 8 > RDATA_SIZE) throw new Exception("ompivec: .rdata full"); Array.Copy(BitConverter.GetBytes(tckv.Value[ti]), 0, rdata, rdataPos, 8); rdataPos += 8; } constTableRvas[tckv.Key] = trva; }

        B(0x48, 0x83, 0xEC, 0x78);
        B(0xB9, 0xF5, 0xFF, 0xFF, 0xFF); CallApi("GetStdHandle"); B(0x48, 0x89, 0x05); Rip(HSTDOUT_RVA);
        B(0xB9, 0xF6, 0xFF, 0xFF, 0xFF); CallApi("GetStdHandle"); B(0x48, 0x89, 0x05); Rip(HSTDIN_RVA);
        B(0x48, 0xB8); U64(0x9E3779B97F4A7C15UL); B(0x48, 0x89, 0x05); Rip(RNG_RVA);
        B(0x48, 0x8D, 0x0D); Rip(QPC_FREQ_RVA); CallApi("QueryPerformanceFrequency"); B(0xC7,0x05);RipImm(AI_THREADS_RVA,4);U32((uint)natCfg.DefaultThreads);

        string[] typePrefixes = new string[] { "unit v3x8f ", "unit v3x4 ", "unit v3 ", "v3x8f ", "v3x4 ", "v3 ", "f64 ", "i64 " };
        for (int i = 0; i < lines.Count; i++) {
            string line = DesugarStmt(lines[i]); int ln = lineNums[i]; curLn = ln; if (IsControlBreak(line)) cachedRaxRva = -1;
            if (line == "tick()") { CallApi("GetTickCount64"); B(0x48, 0x89, 0x05); Rip(TICK0_RVA); B(0x0F, 0x31, 0x48, 0xC1, 0xE2, 0x20, 0x48, 0x09, 0xD0, 0x48, 0x89, 0x05); Rip(CYC0_RVA); }
            else if (line == "tock()") { B(0x0F, 0x31, 0x48, 0xC1, 0xE2, 0x20, 0x48, 0x09, 0xD0, 0x48, 0x2B, 0x05); Rip(CYC0_RVA); B(0x48, 0x89, 0x05); Rip(CYC_RVA); CallApi("GetTickCount64"); B(0x48, 0x2B, 0x05); Rip(TICK0_RVA); B(0x48, 0x89, 0x05); Rip(MS_RVA); }
            else if (line.StartsWith("frame_budget(")) { natCfg.FrameBudgetMs = (int)ParseIntLit(line.Substring(13, line.Length - 14)); notes.Add(srcFile + ":" + ln + ": note: adaptive gpu frame_budget = " + natCfg.FrameBudgetMs + " ms"); }
            else if (line.StartsWith("window(")) {
                hasWindow = true; string[] ps = SplitArgs(line.Substring(7, line.Length - 8)); winW = (int)ParseIntLit(ps[0]); winH = (int)ParseIntLit(ps[1]); int d;
                int clsRva = AddString("omvwin", out d, true); int titleRva = AddString(ps[2].Trim('"'), out d, true);
                B(0x48, 0x8D, 0x0D); Rip(iconRva); B(0xBA); U32((uint)iconSize); B(0x41, 0xB8, 1, 0, 0, 0, 0x41, 0xB9, 0, 0, 3, 0);
                B(0x48, 0xC7, 0x44, 0x24, 0x20, 16, 0, 0, 0, 0x48, 0xC7, 0x44, 0x24, 0x28, 16, 0, 0, 0, 0x48, 0xC7, 0x44, 0x24, 0x30, 0, 0, 0, 0);
                CallApi("CreateIconFromResourceEx"); B(0x48, 0x89, 0x05); Rip(WNDCLS_RVA + 0x20); B(0x48, 0x89, 0x05); Rip(WNDCLS_RVA + 0x48);
                B(0x31, 0xC9, 0xBA); U32(32512); CallApi("LoadCursorA"); B(0x48, 0x89, 0x05); Rip(WNDCLS_RVA + 0x28);
                B(0xC7, 0x05); RipImm(WNDCLS_RVA + 0x00, 4); U32(80); B(0xC7, 0x05); RipImm(WNDCLS_RVA + 0x04, 4); U32(0x23);
                B(0x48, 0x8B, 0x05); Rip(iat["DefWindowProcA"]); B(0x48, 0x89, 0x05); Rip(WNDCLS_RVA + 0x08);
                B(0x48, 0xB8); U64(0x140000000UL); B(0x48, 0x89, 0x05); Rip(WNDCLS_RVA + 0x18);
                B(0x48, 0x8D, 0x05); Rip(clsRva); B(0x48, 0x89, 0x05); Rip(WNDCLS_RVA + 0x40);
                B(0x48, 0x8D, 0x0D); Rip(WNDCLS_RVA); CallApi("RegisterClassExA");
                B(0x31, 0xC9); B(0x48, 0x8D, 0x15); Rip(clsRva); B(0x4C, 0x8D, 0x05); Rip(titleRva); B(0x41, 0xB9); U32(0x10CF0000);
                B(0x48, 0xC7, 0x44, 0x24, 0x20); U32(120); B(0x48, 0xC7, 0x44, 0x24, 0x28); U32(80);
                B(0x48, 0xC7, 0x44, 0x24, 0x30); U32((uint)(winW + 16)); B(0x48, 0xC7, 0x44, 0x24, 0x38); U32((uint)(winH + 39));
                B(0x48, 0xC7, 0x44, 0x24, 0x40, 0, 0, 0, 0, 0x48, 0xC7, 0x44, 0x24, 0x48, 0, 0, 0, 0);
                B(0x48, 0xB8); U64(0x140000000UL); B(0x48, 0x89, 0x44, 0x24, 0x50); B(0x48, 0xC7, 0x44, 0x24, 0x58, 0, 0, 0, 0);
                CallApi("CreateWindowExA"); B(0x48, 0x89, 0x05); Rip(HWND_RVA);
                B(0x48, 0x89, 0xC1); CallApi("GetDC"); B(0x48, 0x89, 0x05); Rip(HDC_RVA);
                B(0x48, 0xC7, 0x05); RipImm(WINOPEN_RVA, 4); U32(1);
                B(0xC7, 0x05); RipImm(BMI_RVA + 0x00, 4); U32(40); B(0xC7, 0x05); RipImm(BMI_RVA + 0x04, 4); U32((uint)winW);
                B(0xC7, 0x05); RipImm(BMI_RVA + 0x08, 4); U32((uint)(-winH));
                B(0x66, 0xC7, 0x05); RipImm(BMI_RVA + 0x0C, 2); B(1, 0); B(0x66, 0xC7, 0x05); RipImm(BMI_RVA + 0x0E, 2); B(32, 0);
                CallApi("GetTickCount64"); B(0x48, 0x89, 0x05); Rip(FPS_T0_RVA); B(0x48, 0x89, 0x05); Rip(APP_T0_RVA);
            } else if (line == "gpu_init()") {
                int d; int swapExtRva = AddString("wglSwapIntervalEXT", out d, true);
                B(0x48, 0x8B, 0x0D); Rip(HDC_RVA); B(0x48, 0x8D, 0x15); Rip(pfdRva); CallApi("ChoosePixelFormat");
                B(0x89, 0xC2); B(0x48, 0x8B, 0x0D); Rip(HDC_RVA); B(0x4C, 0x8D, 0x05); Rip(pfdRva); CallApi("SetPixelFormat");
                B(0x48, 0x8B, 0x0D); Rip(HDC_RVA); CallApi("wglCreateContext"); B(0x48, 0x89, 0x05); Rip(HGLRC_RVA);
                B(0x48, 0x89, 0xC2); B(0x48, 0x8B, 0x0D); Rip(HDC_RVA); CallApi("wglMakeCurrent");
                B(0x48, 0x8D, 0x0D); Rip(swapExtRva); CallApi("wglGetProcAddress"); B(0x48, 0x89, 0x05); Rip(SWAP_PROC_RVA);
                int vsSk1, vsSk2; EmitCheckGlProcValid(out vsSk1, out vsSk2);
                if (natCfg.Vsync == "on") { B(0xB9, 1, 0, 0, 0, 0xFF, 0xD0); } else { B(0x31, 0xC9, 0xFF, 0xD0); }
                PatchRel32(vsSk1, text.Count); PatchRel32(vsSk2, text.Count);
                B(0x31, 0xC9, 0x31, 0xD2, 0x41, 0xB8); U32((uint)winW); B(0x41, 0xB9); U32((uint)winH); CallApi("glViewport");
                B(0xB9); U32(0x1701); CallApi("glMatrixMode"); CallApi("glLoadIdentity");
                B(0x66, 0x0F, 0x57, 0xC0); MovsdLoad(1, AddConstF64((double)winW)); MovsdLoad(2, AddConstF64((double)winH)); B(0x66, 0x0F, 0x57, 0xDB);
                B(0x48, 0xB8); U64((ulong)BitConverter.DoubleToInt64Bits(-1.0)); B(0x48, 0x89, 0x44, 0x24, 0x20);
                B(0x48, 0xB8); U64((ulong)BitConverter.DoubleToInt64Bits(1.0));  B(0x48, 0x89, 0x44, 0x24, 0x28); CallApi("glOrtho");
                B(0xB9); U32(0x1700); CallApi("glMatrixMode"); CallApi("glLoadIdentity");
                B(0xB9); U32(0x8074); CallApi("glEnableClientState"); B(0xB9); U32(0x8076); CallApi("glEnableClientState");
                B(0xB9, 2, 0, 0, 0, 0xBA); U32(0x1406); B(0x45, 0x31, 0xC0, 0x4C, 0x8D, 0x0D); Rip(GL_VERT_RVA); CallApi("glVertexPointer");
                B(0xB9, 4, 0, 0, 0, 0xBA); U32(0x1401); B(0x45, 0x31, 0xC0, 0x4C, 0x8D, 0x0D); Rip(GL_COL_RVA); CallApi("glColorPointer");
                B(0xC7, 0x05); RipImm(GL_VCOUNT_RVA, 4); U32(0); B(0xC7, 0x05); RipImm(TXT_VCOUNT_RVA, 4); U32(0);
                EmitLoadGlProc("glCreateShader", GP_CREATESHADER); EmitLoadGlProc("glShaderSource", GP_SHADERSRC);
                EmitLoadGlProc("glCompileShader", GP_COMPILESHADER); EmitLoadGlProc("glCreateProgram", GP_CREATEPROG);
                EmitLoadGlProc("glAttachShader", GP_ATTACH); EmitLoadGlProc("glLinkProgram", GP_LINK);
                EmitLoadGlProc("glUseProgram", GP_USEPROG); EmitLoadGlProc("glGetUniformLocation", GP_GETUNILOC);
                EmitLoadGlProc("glUniform1f", GP_UNI1F); EmitLoadGlProc("glUniform2f", GP_UNI2F);
                EmitLoadGlProc("glUniform4f", GP_UNI4F); EmitLoadGlProc("glDeleteProgram", GP_DELPROG);
                EmitLoadGlProc("glGetShaderiv", GP_GETSHADERIV); EmitLoadGlProc("glGetShaderInfoLog", GP_GETSHADERLOG);
                EmitLoadGlProc("glGenBuffers", GP_GENBUFFERS); EmitLoadGlProc("glBindBuffer", GP_BINDBUFFER);
                EmitLoadGlProc("glBufferData", GP_BUFFERDATA); EmitLoadGlProc("glGenFramebuffers", GP_GENFB);
                EmitLoadGlProc("glBindFramebuffer", GP_BINDFB); EmitLoadGlProc("glFramebufferTexture2D", GP_FBTEX2D);
                B(0xB9, 1, 0, 0, 0); B(0x48, 0x8D, 0x15); Rip(GL_VBO_RVA); CallGlProc(GP_GENBUFFERS);
                B(0xB9); U32(0x8892); B(0x8B, 0x15); Rip(GL_VBO_RVA); CallGlProc(GP_BINDBUFFER);
                B(0xB9); U32(0x8892); B(0xBA, 48, 0, 0, 0); B(0x4C, 0x8D, 0x05); Rip(fsQuadRva); B(0x41, 0xB9); U32(0x88E4); CallGlProc(GP_BUFFERDATA);
                B(0xB9); U32(0x8892); B(0x31, 0xD2); CallGlProc(GP_BINDBUFFER);
                // FBO + Blit shader for dynamic resolution scaling
                int urStr = AddString("u_res", out d, true);
                B(0x48, 0x8B, 0x05); Rip(GL_PROCS_RVA + GP_GENFB * 8); int skFb, skFb2; EmitCheckGlProcValid(out skFb, out skFb2);
                B(0xB9, 1, 0, 0, 0); B(0x48, 0x8D, 0x15); Rip(FBO_TEX_RVA); CallApi("glGenTextures");
                B(0xB9); U32(0x0DE1); B(0x8B, 0x15); Rip(FBO_TEX_RVA); CallApi("glBindTexture");
                B(0xB9); U32(0x0DE1); B(0xBA); U32(0x2801); B(0x41, 0xB8); U32(0x2601); CallApi("glTexParameteri");
                B(0xB9); U32(0x0DE1); B(0xBA); U32(0x2800); B(0x41, 0xB8); U32(0x2601); CallApi("glTexParameteri");
                B(0xB9); U32(0x0DE1); B(0x31, 0xD2); B(0x41, 0xB8); U32(0x1908); B(0x41, 0xB9); U32((uint)winW);
                B(0x48, 0xC7, 0x44, 0x24, 0x20); U32((uint)winH); B(0x48, 0xC7, 0x44, 0x24, 0x28, 0, 0, 0, 0);
                B(0x48, 0xC7, 0x44, 0x24, 0x30); U32(0x1908); B(0x48, 0xC7, 0x44, 0x24, 0x38); U32(0x1401);
                B(0x48, 0xC7, 0x44, 0x24, 0x40, 0, 0, 0, 0); CallApi("glTexImage2D");
                B(0xB9, 1, 0, 0, 0); B(0x48, 0x8D, 0x15); Rip(FBO_ID_RVA); CallGlProc(GP_GENFB);
                B(0xB9); U32(0x8D40); B(0x8B, 0x15); Rip(FBO_ID_RVA); CallGlProc(GP_BINDFB);
                B(0xB9); U32(0x8D40); B(0xBA); U32(0x8CE0); B(0x41, 0xB8); U32(0x0DE1); B(0x44, 0x8B, 0x0D); Rip(FBO_TEX_RVA);
                B(0x48, 0xC7, 0x44, 0x24, 0x20, 0, 0, 0, 0); CallGlProc(GP_FBTEX2D);
                B(0xB9); U32(0x8D40); B(0x31, 0xD2); CallGlProc(GP_BINDFB);
                B(0xB9); U32(0x0DE1); B(0x31, 0xD2); CallApi("glBindTexture");
                B(0xC7, 0x05); RipImm(FBO_W_RVA, 4); U32((uint)winW); B(0xC7, 0x05); RipImm(FBO_H_RVA, 4); U32((uint)winH);
                B(0xB9); U32(0x8B31); CallGlProc(GP_CREATESHADER); B(0x49, 0x89, 0xC5);
                B(0x4C, 0x89, 0xE9, 0xBA, 1, 0, 0, 0); B(0x4C, 0x8D, 0x05); Rip(vsSrcPtrRva); B(0x45, 0x31, 0xC9); CallGlProc(GP_SHADERSRC);
                B(0x4C, 0x89, 0xE9); CallGlProc(GP_COMPILESHADER);
                B(0xB9); U32(0x8B30); CallGlProc(GP_CREATESHADER); B(0x49, 0x89, 0xC6);
                B(0x4C, 0x89, 0xF1, 0xBA, 1, 0, 0, 0); B(0x4C, 0x8D, 0x05); Rip(blitFsPtrRva); B(0x45, 0x31, 0xC9); CallGlProc(GP_SHADERSRC);
                B(0x4C, 0x89, 0xF1); CallGlProc(GP_COMPILESHADER);
                CallGlProc(GP_CREATEPROG); B(0x48, 0x89, 0x05); Rip(BLIT_PROG_RVA);
                B(0x48, 0x89, 0xC1, 0x4C, 0x89, 0xEA); CallGlProc(GP_ATTACH);
                B(0x48, 0x8B, 0x0D); Rip(BLIT_PROG_RVA); B(0x4C, 0x89, 0xF2); CallGlProc(GP_ATTACH);
                B(0x48, 0x8B, 0x0D); Rip(BLIT_PROG_RVA); CallGlProc(GP_LINK);
                B(0x48, 0x8B, 0x0D); Rip(BLIT_PROG_RVA); B(0x48, 0x8D, 0x15); Rip(urStr); CallGlProc(GP_GETUNILOC); B(0x89, 0x05); Rip(BLIT_LOC_RES_RVA);
                PatchRel32(skFb, text.Count); PatchRel32(skFb2, text.Count);
                B(0x48, 0x8D, 0x0D); Rip(smoothPathRva); B(0xBA); U32(0x80000000); B(0x41, 0xB8, 1, 0, 0, 0, 0x45, 0x31, 0xC9);
                B(0x48, 0xC7, 0x44, 0x24, 0x20, 3, 0, 0, 0, 0x48, 0xC7, 0x44, 0x24, 0x28, 0x80, 0, 0, 0, 0x48, 0xC7, 0x44, 0x24, 0x30, 0, 0, 0, 0);
                CallApi("CreateFileA"); B(0x48, 0x83, 0xF8, 0xFF, 0x0F, 0x84); int skFont = text.Count; U32(0);
                B(0x49, 0x89, 0xC4, 0x48, 0x89, 0xC1); B(0x48, 0x8D, 0x15); Rip(FONT_BUF_RVA);
                B(0x41, 0xB8); U32(32864); B(0x4C, 0x8D, 0x0D); Rip(WRITTEN_RVA);
                B(0x48, 0xC7, 0x44, 0x24, 0x20, 0, 0, 0, 0); CallApi("ReadFile"); B(0x4C, 0x89, 0xE1); CallApi("CloseHandle");
                B(0xB9, 1, 0, 0, 0); B(0x48, 0x8D, 0x15); Rip(FONT_TEX_RVA); CallApi("glGenTextures");
                B(0xB9); U32(0x0DE1); B(0x8B, 0x15); Rip(FONT_TEX_RVA); CallApi("glBindTexture");
                B(0xB9); U32(0x0DE1); B(0xBA); U32(0x2801); B(0x41, 0xB8); U32(0x2601); CallApi("glTexParameteri");
                B(0xB9); U32(0x0DE1); B(0xBA); U32(0x2800); B(0x41, 0xB8); U32(0x2601); CallApi("glTexParameteri");
                B(0xB9); U32(0x0DE1); B(0x31, 0xD2); B(0x41, 0xB8); U32(0x1906); B(0x41, 0xB9); U32(256);
                B(0x48, 0xC7, 0x44, 0x24, 0x20); U32(128); B(0x48, 0xC7, 0x44, 0x24, 0x28, 0, 0, 0, 0);
                B(0x48, 0xC7, 0x44, 0x24, 0x30); U32(0x1906); B(0x48, 0xC7, 0x44, 0x24, 0x38); U32(0x1401);
                B(0x48, 0x8D, 0x05); Rip(FONT_BUF_RVA); B(0x48, 0x89, 0x44, 0x24, 0x40); CallApi("glTexImage2D");
                B(0xB9); U32(0x0DE1); B(0x31, 0xD2); CallApi("glBindTexture");
                B(0xB9); U32(0x8B31); CallGlProc(GP_CREATESHADER); B(0x49, 0x89, 0xC5);
                B(0x4C, 0x89, 0xE9, 0xBA, 1, 0, 0, 0); B(0x4C, 0x8D, 0x05); Rip(txtVsPtrRva); B(0x45, 0x31, 0xC9); CallGlProc(GP_SHADERSRC);
                B(0x4C, 0x89, 0xE9); CallGlProc(GP_COMPILESHADER);
                B(0xB9); U32(0x8B30); CallGlProc(GP_CREATESHADER); B(0x49, 0x89, 0xC6);
                B(0x4C, 0x89, 0xF1, 0xBA, 1, 0, 0, 0); B(0x4C, 0x8D, 0x05); Rip(txtFsPtrRva); B(0x45, 0x31, 0xC9); CallGlProc(GP_SHADERSRC);
                B(0x4C, 0x89, 0xF1); CallGlProc(GP_COMPILESHADER);
                CallGlProc(GP_CREATEPROG); B(0x48, 0x89, 0x05); Rip(TEXT_PROG_RVA);
                B(0x48, 0x89, 0xC1, 0x4C, 0x89, 0xEA); CallGlProc(GP_ATTACH);
                B(0x48, 0x8B, 0x0D); Rip(TEXT_PROG_RVA); B(0x4C, 0x89, 0xF2); CallGlProc(GP_ATTACH);
                B(0x48, 0x8B, 0x0D); Rip(TEXT_PROG_RVA); CallGlProc(GP_LINK);
                B(0x48, 0x8B, 0x0D); Rip(TEXT_PROG_RVA); B(0x48, 0x8D, 0x15); Rip(urStr); CallGlProc(GP_GETUNILOC); B(0x89, 0x05); Rip(TEXT_LOC_RES_RVA);
                B(0xC7, 0x05); RipImm(FONT_READY_RVA, 4); U32(1);
                PatchRel32(skFont, text.Count);
            } else if (line.StartsWith("gpu_shader(")) {
                string sp = line.Substring(11, line.Length - 12).Trim().Trim('"').Replace("\\\\", "\\"); int d;
                lastShaderPathRva = AddString(sp, out d, true);
                uTRva = AddString("u_time", out d, true); uRRva = AddString("u_res", out d, true);
                uMRva = AddString("u_mouse", out d, true); uPRva = AddString("u_params", out d, true);
                B(0xC7, 0x05); RipImm(P_BOUNCES_RVA, 4); U32((uint)BitConverter.ToInt32(BitConverter.GetBytes(3.0f), 0));
                B(0xC7, 0x05); RipImm(P_FOV_RVA, 4);     U32((uint)BitConverter.ToInt32(BitConverter.GetBytes(1.45f), 0));
                B(0xC7, 0x05); RipImm(P_SPEED_RVA, 4);   U32((uint)BitConverter.ToInt32(BitConverter.GetBytes(1.0f), 0));
                B(0xC7, 0x05); RipImm(P_SCALE_RVA, 4);   U32((uint)BitConverter.ToInt32(BitConverter.GetBytes(natCfg.RtScale), 0));
                B(0x48, 0x8D, 0x0D); Rip(lastShaderPathRva); B(0x31, 0xD2); B(0x4C, 0x8D, 0x05); Rip(FILE_ATTR_RVA);
                CallApi("GetFileAttributesExA"); B(0x85, 0xC0, 0x74, 0x0E);
                B(0x48, 0x8B, 0x05); Rip(FILE_ATTR_RVA + 20); B(0x48, 0x89, 0x05); Rip(SHADER_MTIME_RVA);
                B(0xE8); shaderReloadCalls.Add(text.Count); U32(0);
            } else if (line.StartsWith("gpu_reload(")) {
                B(0xE8); shaderReloadCalls.Add(text.Count); U32(0); EmitWriteStr("shader reloaded\r\n");
            } else if (line.StartsWith("gpu_param(")) {
                string[] ps = SplitArgs(line.Substring(10, line.Length - 11));
                string pname = ps[0].Trim().Trim('"'), valTok = ps[1].Trim();
                int dstRva = (pname == "bounces") ? P_BOUNCES_RVA : (pname == "fov") ? P_FOV_RVA : (pname == "speed") ? P_SPEED_RVA : P_SCALE_RVA;
                if (vars.ContainsKey(valTok)) usedVars.Add(valTok); if (vars.ContainsKey(valTok) && vars[valTok].BaseType == "f64") { MovsdLoad(0, vars[valTok].Rva); B(0xF2, 0x0F, 0x5A, 0xC0); B(0xF3, 0x0F, 0x11, 0x05); Rip(dstRva); }
                else if (vars.ContainsKey(valTok) && vars[valTok].BaseType == "i64") { B(0xF3, 0x48, 0x0F, 0x2A, 0x05); Rip(vars[valTok].Rva); B(0xF3, 0x0F, 0x11, 0x05); Rip(dstRva); }
                else { float pval = float.Parse(valTok, CultureInfo.InvariantCulture); B(0xC7, 0x05); RipImm(dstRva, 4); U32((uint)BitConverter.ToInt32(BitConverter.GetBytes(pval), 0)); }
            } else if (line == "gpu_rt_draw()" || line == "omvtrace_draw()") {
                if (natCfg.Autoreload == "on" && lastShaderPathRva != 0) {
                    B(0xFF, 0x05); Rip(RELOAD_TICK_RVA); B(0x83, 0x3D); RipImm(RELOAD_TICK_RVA, 1); B(20); B(0x0F, 0x8C); int skChk = text.Count; U32(0);
                    B(0xC7, 0x05); RipImm(RELOAD_TICK_RVA, 4); U32(0);
                    B(0x48, 0x8D, 0x0D); Rip(lastShaderPathRva); B(0x31, 0xD2); B(0x4C, 0x8D, 0x05); Rip(FILE_ATTR_RVA);
                    CallApi("GetFileAttributesExA"); B(0x85, 0xC0, 0x0F, 0x84); int skAttr = text.Count; U32(0);
                    B(0x48, 0x8B, 0x05); Rip(FILE_ATTR_RVA + 20); B(0x48, 0x3B, 0x05); Rip(SHADER_MTIME_RVA); B(0x0F, 0x84); int skSame = text.Count; U32(0);
                    B(0x48, 0x89, 0x05); Rip(SHADER_MTIME_RVA); B(0xE8); shaderReloadCalls.Add(text.Count); U32(0);
                    PatchRel32(skChk, text.Count); PatchRel32(skAttr, text.Count); PatchRel32(skSame, text.Count);
                }
                B(0x48, 0x8B, 0x0D); Rip(GL_PROG_RVA); B(0x48, 0x85, 0xC9, 0x0F, 0x84); int sk = text.Count; U32(0);
                B(0xB9); U32(0x8076); CallApi("glDisableClientState");
                B(0xB9); U32(0x8892); B(0x8B, 0x15); Rip(GL_VBO_RVA); CallGlProc(GP_BINDBUFFER);
                B(0xB9, 2, 0, 0, 0, 0xBA); U32(0x1406); B(0x45, 0x31, 0xC0, 0x45, 0x31, 0xC9); CallApi("glVertexPointer");
                B(0xF3, 0x0F, 0x10, 0x05); Rip(P_SCALE_RVA); B(0x0F, 0x2E, 0x05); Rip(AddConstF32(0.99f)); B(0x0F, 0x83); int directP = text.Count; U32(0);
                B(0x8B, 0x05); Rip(FBO_ID_RVA); B(0x85, 0xC0, 0x0F, 0x84); int directP2 = text.Count; U32(0);
                B(0xF3, 0x0F, 0x10, 0x0D); Rip(AddConstF32((float)winW)); B(0xF3, 0x0F, 0x59, 0xC8); B(0xF3, 0x0F, 0x2C, 0xC1); // eax = sw
                B(0x83, 0xF8, 64, 0x7D, 0x05, 0xB8, 64, 0, 0, 0); B(0x41, 0x89, 0xC4); // r12d = sw
                B(0xF3, 0x0F, 0x10, 0x0D); Rip(AddConstF32((float)winH)); B(0xF3, 0x0F, 0x59, 0xC8); B(0xF3, 0x0F, 0x2C, 0xC1);
                B(0x83, 0xF8, 36, 0x7D, 0x05, 0xB8, 36, 0, 0, 0); B(0x41, 0x89, 0xC5); // r13d = sh
                B(0x44, 0x3B, 0x25); Rip(FBO_W_RVA); B(0x0F, 0x85); int diffSz = text.Count; U32(0); B(0x44, 0x3B, 0x2D); Rip(FBO_H_RVA); B(0x0F, 0x84); int sameSz = text.Count; U32(0); PatchRel32(diffSz, text.Count);
                B(0x44, 0x89, 0x25); Rip(FBO_W_RVA); B(0x44, 0x89, 0x2D); Rip(FBO_H_RVA);
                B(0xB9); U32(0x0DE1); B(0x8B, 0x15); Rip(FBO_TEX_RVA); CallApi("glBindTexture");
                B(0xB9); U32(0x0DE1); B(0x31, 0xD2); B(0x41, 0xB8); U32(0x1908); B(0x45, 0x89, 0xE1);
                B(0x44, 0x89, 0x6C, 0x24, 0x20); B(0x48, 0xC7, 0x44, 0x24, 0x28, 0, 0, 0, 0);
                B(0x48, 0xC7, 0x44, 0x24, 0x30); U32(0x1908); B(0x48, 0xC7, 0x44, 0x24, 0x38); U32(0x1401);
                B(0x48, 0xC7, 0x44, 0x24, 0x40, 0, 0, 0, 0); CallApi("glTexImage2D");
                B(0xB9); U32(0x0DE1); B(0x31, 0xD2); CallApi("glBindTexture");
                PatchRel32(sameSz, text.Count);
                B(0xB9); U32(0x8D40); B(0x8B, 0x15); Rip(FBO_ID_RVA); CallGlProc(GP_BINDFB);
                B(0x31, 0xC9, 0x31, 0xD2, 0x45, 0x89, 0xE0, 0x45, 0x89, 0xE9); CallApi("glViewport");
                B(0x48, 0x8B, 0x0D); Rip(GL_PROG_RVA); CallGlProc(GP_USEPROG);
                CallApi("GetTickCount64"); B(0x48, 0x2B, 0x05); Rip(APP_T0_RVA);
                B(0xF3, 0x48, 0x0F, 0x2A, 0xC8, 0xF3, 0x0F, 0x5E, 0x0D); Rip(const1000fRva); B(0x8B, 0x0D); Rip(GL_LOC_TIME_RVA); CallGlProc(GP_UNI1F);
                B(0x8B, 0x0D); Rip(GL_LOC_RES_RVA); B(0xF3, 0x41, 0x0F, 0x2A, 0xCC); B(0xF3, 0x41, 0x0F, 0x2A, 0xD5); CallGlProc(GP_UNI2F);
                B(0x48, 0x8D, 0x0D); Rip(PT_RVA); CallApi("GetCursorPos");
                B(0x48, 0x8B, 0x0D); Rip(HWND_RVA); B(0x48, 0x8D, 0x15); Rip(PT_RVA); CallApi("ScreenToClient");
                B(0x8B, 0x0D); Rip(GL_LOC_MOUSE_RVA); B(0xF3, 0x0F, 0x2A, 0x0D); Rip(PT_RVA); B(0xF3, 0x0F, 0x2A, 0x15); Rip(PT_RVA + 4);
                B(0xF3, 0x0F, 0x10, 0x05); Rip(P_SCALE_RVA); B(0xF3, 0x0F, 0x59, 0xC8, 0xF3, 0x0F, 0x59, 0xD0); CallGlProc(GP_UNI2F);
                B(0x8B, 0x0D); Rip(GL_LOC_PARAM_RVA); B(0xF3, 0x0F, 0x10, 0x0D); Rip(P_BOUNCES_RVA); B(0xF3, 0x0F, 0x10, 0x15); Rip(P_FOV_RVA);
                B(0xF3, 0x0F, 0x10, 0x1D); Rip(P_SPEED_RVA); B(0xF3, 0x0F, 0x10, 0x05); Rip(P_SCALE_RVA); B(0xF3, 0x0F, 0x11, 0x44, 0x24, 0x20); CallGlProc(GP_UNI4F);
                B(0xB9, 4, 0, 0, 0, 0x31, 0xD2, 0x41, 0xB8, 6, 0, 0, 0); CallApi("glDrawArrays");
                B(0xB9); U32(0x8D40); B(0x31, 0xD2); CallGlProc(GP_BINDFB);
                B(0x31, 0xC9, 0x31, 0xD2, 0x41, 0xB8); U32((uint)winW); B(0x41, 0xB9); U32((uint)winH); CallApi("glViewport");
                B(0xB9); U32(0x0DE1); B(0x8B, 0x15); Rip(FBO_TEX_RVA); CallApi("glBindTexture");
                B(0x48, 0x8B, 0x0D); Rip(BLIT_PROG_RVA); CallGlProc(GP_USEPROG);
                B(0x8B, 0x0D); Rip(BLIT_LOC_RES_RVA); B(0xF3, 0x0F, 0x10, 0x0D); Rip(AddConstF32((float)winW)); B(0xF3, 0x0F, 0x10, 0x15); Rip(AddConstF32((float)winH)); CallGlProc(GP_UNI2F);
                B(0xB9, 4, 0, 0, 0, 0x31, 0xD2, 0x41, 0xB8, 6, 0, 0, 0); CallApi("glDrawArrays");
                B(0xB9); U32(0x0DE1); B(0x31, 0xD2); CallApi("glBindTexture");
                B(0xE9); int doneRt = text.Count; U32(0);
                PatchRel32(directP, text.Count); PatchRel32(directP2, text.Count);
                B(0x48, 0x8B, 0x0D); Rip(GL_PROG_RVA); CallGlProc(GP_USEPROG);
                CallApi("GetTickCount64"); B(0x48, 0x2B, 0x05); Rip(APP_T0_RVA);
                B(0xF3, 0x48, 0x0F, 0x2A, 0xC8, 0xF3, 0x0F, 0x5E, 0x0D); Rip(const1000fRva); B(0x8B, 0x0D); Rip(GL_LOC_TIME_RVA); CallGlProc(GP_UNI1F);
                B(0x8B, 0x0D); Rip(GL_LOC_RES_RVA); B(0xF3, 0x0F, 0x10, 0x0D); Rip(AddConstF32((float)winW)); B(0xF3, 0x0F, 0x10, 0x15); Rip(AddConstF32((float)winH)); CallGlProc(GP_UNI2F);
                B(0x48, 0x8D, 0x0D); Rip(PT_RVA); CallApi("GetCursorPos");
                B(0x48, 0x8B, 0x0D); Rip(HWND_RVA); B(0x48, 0x8D, 0x15); Rip(PT_RVA); CallApi("ScreenToClient");
                B(0x8B, 0x0D); Rip(GL_LOC_MOUSE_RVA); B(0xF3, 0x0F, 0x2A, 0x0D); Rip(PT_RVA); B(0xF3, 0x0F, 0x2A, 0x15); Rip(PT_RVA + 4); CallGlProc(GP_UNI2F);
                B(0x8B, 0x0D); Rip(GL_LOC_PARAM_RVA); B(0xF3, 0x0F, 0x10, 0x0D); Rip(P_BOUNCES_RVA); B(0xF3, 0x0F, 0x10, 0x15); Rip(P_FOV_RVA);
                B(0xF3, 0x0F, 0x10, 0x1D); Rip(P_SPEED_RVA); B(0xF3, 0x0F, 0x10, 0x05); Rip(P_SCALE_RVA); B(0xF3, 0x0F, 0x11, 0x44, 0x24, 0x20); CallGlProc(GP_UNI4F);
                B(0xB9, 4, 0, 0, 0, 0x31, 0xD2, 0x41, 0xB8, 6, 0, 0, 0); CallApi("glDrawArrays");

                PatchRel32(doneRt, text.Count);
                B(0x31, 0xC9); CallGlProc(GP_USEPROG);
                B(0xB9); U32(0x8892); B(0x31, 0xD2); CallGlProc(GP_BINDBUFFER);
                B(0xB9); U32(0x8076); CallApi("glEnableClientState");
                B(0xB9, 2, 0, 0, 0, 0xBA); U32(0x1406); B(0x45, 0x31, 0xC0, 0x4C, 0x8D, 0x0D); Rip(GL_VERT_RVA); CallApi("glVertexPointer");
                B(0xB9, 4, 0, 0, 0, 0xBA); U32(0x1401); B(0x45, 0x31, 0xC0, 0x4C, 0x8D, 0x0D); Rip(GL_COL_RVA); CallApi("glColorPointer");
                PatchRel32(sk, text.Count);
            } else if (line == "gpu_info()") {
                B(0xB9); U32(0x1F01); CallApi("glGetString"); B(0x48, 0x85, 0xC0, 0x0F, 0x84); int sk = text.Count; U32(0);
                B(0x48, 0x89, 0xC2, 0x45, 0x31, 0xC0); int sl = text.Count;
                B(0x42, 0x80, 0x3C, 0x02, 0x00, 0x74, 0x05, 0x41, 0xFF, 0xC0); B(0xEB, (byte)(sl - (text.Count + 2)));
                B(0x48, 0x8B, 0x0D); Rip(HSTDOUT_RVA); B(0x48, 0x85, 0xC9, 0x0F, 0x84); int skW = text.Count; U32(0);
                B(0x4C, 0x8D, 0x0D); Rip(WRITTEN_RVA); B(0x48, 0xC7, 0x44, 0x24, 0x20, 0, 0, 0, 0); CallApi("WriteFile");
                PatchRel32(skW, text.Count); EmitWriteStr("\r\n"); PatchRel32(sk, text.Count);
            } else if (line.StartsWith("gpu_clear(")) {
                LoadI32Eax(line.Substring(10, line.Length - 11));
                B(0x89, 0xC2, 0xC1, 0xEA, 0x10, 0x81, 0xE2, 0xFF, 0, 0, 0, 0xF3, 0x0F, 0x2A, 0xC2, 0xF3, 0x0F, 0x5E, 0x05); Rip(const255fRva);
                B(0x89, 0xC2, 0xC1, 0xEA, 0x08, 0x81, 0xE2, 0xFF, 0, 0, 0, 0xF3, 0x0F, 0x2A, 0xCA, 0xF3, 0x0F, 0x5E, 0x0D); Rip(const255fRva);
                B(0x89, 0xC2, 0x81, 0xE2, 0xFF, 0, 0, 0, 0xF3, 0x0F, 0x2A, 0xD2, 0xF3, 0x0F, 0x5E, 0x15); Rip(const255fRva);
                B(0xF3, 0x0F, 0x10, 0x1D); Rip(const1fRva); CallApi("glClearColor");
                B(0xB9); U32(0x4000); CallApi("glClear"); B(0xC7, 0x05); RipImm(GL_VCOUNT_RVA, 4); U32(0); B(0xC7, 0x05); RipImm(TXT_VCOUNT_RVA, 4); U32(0);
            } else if (line.StartsWith("gpu_rect(")) {
                string[] ps = SplitArgs(line.Substring(9, line.Length - 10));
                LoadI32Eax(ps[0]); B(0x89, 0x05); Rip(RECT_X0_RVA); LoadI32Eax(ps[1]); B(0x89, 0x05); Rip(RECT_Y0_RVA);
                LoadI32Eax(ps[2]); B(0x89, 0x05); Rip(RECT_W_RVA);  LoadI32Eax(ps[3]); B(0x89, 0x05); Rip(RECT_H_RVA);
                LoadI32Eax(ps[4]); B(0x89, 0x05); Rip(RECT_C_RVA);  B(0xE8); gpuRectCalls.Add(text.Count); U32(0);
            } else if (line.StartsWith("gpu_text(")) {
                string[] ps = SplitArgs(line.Substring(9, line.Length - 10)); int d;
                int sRva = AddString(ps[4].Trim().Trim('"'), out d, true);
                LoadI32Eax(ps[0]); B(0x89, 0x05); Rip(HUD_X_RVA); LoadI32Eax(ps[1]); B(0x89, 0x05); Rip(HUD_Y_RVA);
                LoadI32Eax(ps[2]); B(0x89, 0x05); Rip(HUD_S_RVA); LoadI32Eax(ps[3]); B(0x89, 0x05); Rip(HUD_C_RVA);
                B(0x48, 0x8D, 0x05); Rip(sRva); B(0x48, 0x89, 0x05); Rip(HUD_PTR_RVA);
                B(0xE8); gpuTextCalls.Add(text.Count); U32(0);
            } else if (line.StartsWith("gpu_num(")) {
                string[] ps = SplitArgs(line.Substring(8, line.Length - 9));
                LoadI32Eax(ps[0]); B(0x89, 0x05); Rip(HUD_X_RVA); LoadI32Eax(ps[1]); B(0x89, 0x05); Rip(HUD_Y_RVA);
                LoadI32Eax(ps[2]); B(0x89, 0x05); Rip(HUD_S_RVA); LoadI32Eax(ps[3]); B(0x89, 0x05); Rip(HUD_C_RVA);
                if (vars.ContainsKey(ps[4].Trim()) && vars[ps[4].Trim()].BaseType == "f64") throw RichErr(ln, "E004", "type mismatch: 'gpu_num' expects i64 but got f64 '" + ps[4].Trim() + "'", ps[4].Trim(), "use gpu_fnum(...) for f64 floating-point numbers");
                LoadI64Rax(ps[4]); B(0x48, 0x8D, 0x3D); Rip(HUD_BYTES_RVA); EmitAppendU64(); B(0xC6, 0x07, 0x00);
                B(0x48, 0x8D, 0x05); Rip(HUD_BYTES_RVA); B(0x48, 0x89, 0x05); Rip(HUD_PTR_RVA);
                B(0xE8); gpuTextCalls.Add(text.Count); U32(0);
            } else if (line.StartsWith("gpu_fnum(")) {
                string[] ps = SplitArgs(line.Substring(9, line.Length - 10));
                LoadI32Eax(ps[0]); B(0x89, 0x05); Rip(HUD_X_RVA); LoadI32Eax(ps[1]); B(0x89, 0x05); Rip(HUD_Y_RVA);
                LoadI32Eax(ps[2]); B(0x89, 0x05); Rip(HUD_S_RVA); LoadI32Eax(ps[3]); B(0x89, 0x05); Rip(HUD_C_RVA);
                LoadF64Op(0, ps[4]); B(0x48, 0x8D, 0x3D); Rip(HUD_BYTES_RVA); EmitAppendF64(); B(0xC6, 0x07, 0x00);
                B(0x48, 0x8D, 0x05); Rip(HUD_BYTES_RVA); B(0x48, 0x89, 0x05); Rip(HUD_PTR_RVA);
                B(0xE8); gpuTextCalls.Add(text.Count); U32(0);
            } else if (line.StartsWith("fps_hud(")) {
                string[] ps = SplitArgs(line.Substring(8, line.Length - 9));
                LoadI32Eax(ps[0]); B(0x89, 0x05); Rip(HUD_X_RVA); LoadI32Eax(ps[1]); B(0x89, 0x05); Rip(HUD_Y_RVA);
                LoadI32Eax(ps[2]); B(0x89, 0x05); Rip(HUD_S_RVA); LoadI32Eax(ps[3]); B(0x89, 0x05); Rip(HUD_C_RVA);
                B(0xE8); fpsHudCalls.Add(text.Count); U32(0);
            } else if (line.StartsWith("fps_save(")) {
                string path = line.Substring(9, line.Length - 10).Trim().Trim('"'); int d; int pRva = AddString(path, out d, true);
                B(0x48, 0x8D, 0x3D); Rip(PRINTBUF_RVA);
                B(0xC6, 0x07, (byte)'f', 0x48, 0xFF, 0xC7, 0xC6, 0x07, (byte)'p', 0x48, 0xFF, 0xC7, 0xC6, 0x07, (byte)'s', 0x48, 0xFF, 0xC7, 0xC6, 0x07, (byte)':', 0x48, 0xFF, 0xC7, 0xC6, 0x07, (byte)' ', 0x48, 0xFF, 0xC7);
                B(0x48, 0x8B, 0x05); Rip(FPS_RVA); EmitAppendU64();
                B(0xC6, 0x07, 13, 0x48, 0xFF, 0xC7, 0xC6, 0x07, 10, 0x48, 0xFF, 0xC7);
                B(0x48, 0x8D, 0x15); Rip(PRINTBUF_RVA); B(0x49, 0x89, 0xF8, 0x49, 0x29, 0xD0, 0x4C, 0x89, 0x05); Rip(TMP_LEN_RVA);
                B(0x48, 0x8D, 0x0D); Rip(pRva); B(0xBA); U32(0x40000000); B(0x45, 0x31, 0xC0, 0x45, 0x31, 0xC9);
                B(0x48, 0xC7, 0x44, 0x24, 0x20, 2, 0, 0, 0, 0x48, 0xC7, 0x44, 0x24, 0x28, 0x80, 0, 0, 0, 0x48, 0xC7, 0x44, 0x24, 0x30, 0, 0, 0, 0);
                CallApi("CreateFileA"); B(0x48, 0x83, 0xF8, 0xFF, 0x0F, 0x84); int skS = text.Count; U32(0);
                B(0x49, 0x89, 0xC4, 0x48, 0x89, 0xC1); B(0x48, 0x8D, 0x15); Rip(PRINTBUF_RVA);
                B(0x4C, 0x8B, 0x05); Rip(TMP_LEN_RVA); B(0x4C, 0x8D, 0x0D); Rip(WRITTEN_RVA);
                B(0x48, 0xC7, 0x44, 0x24, 0x20, 0, 0, 0, 0); CallApi("WriteFile"); B(0x4C, 0x89, 0xE1); CallApi("CloseHandle"); PatchRel32(skS, text.Count);
            } else if (line == "gpu_present()") {
                B(0x48, 0x8D, 0x0D); Rip(TMP_LEN_RVA); CallApi("QueryPerformanceCounter");
                B(0x48, 0x8B, 0x05); Rip(FRAME_QPC0_RVA); B(0x48, 0x85, 0xC0, 0x74, 0x1E);
                B(0x48, 0x8B, 0x0D); Rip(TMP_LEN_RVA); B(0x48, 0x29, 0xC1, 0x48, 0x89, 0xC8, 0x48, 0xC7, 0xC2); U32(1000000);
                B(0x48, 0xF7, 0xE2, 0x48, 0xF7, 0x35); Rip(QPC_FREQ_RVA); B(0x48, 0x89, 0x05); Rip(FRAME_US_RVA);
                B(0x48, 0x8B, 0x05); Rip(TMP_LEN_RVA); B(0x48, 0x89, 0x05); Rip(FRAME_QPC0_RVA);
                EmitUpdateFps(); EmitFrameBudgetAdjust(); EmitPumpMessages();
                B(0x85, 0xC0, 0x0F, 0x84); int skP = text.Count; U32(0);
                B(0x44, 0x8B, 0x05); Rip(GL_VCOUNT_RVA); B(0x45, 0x85, 0xC0, 0x0F, 0x84); int skD = text.Count; U32(0);
                B(0xB9, 4, 0, 0, 0, 0x31, 0xD2); CallApi("glDrawArrays");
                B(0xC7, 0x05); RipImm(GL_VCOUNT_RVA, 4); U32(0); PatchRel32(skD, text.Count);
                B(0x83, 0x3D); RipImm(FONT_READY_RVA, 1); B(0); B(0x0F, 0x84); int skTb = text.Count; U32(0);
                B(0x8B, 0x05); Rip(TXT_VCOUNT_RVA); B(0x85, 0xC0, 0x0F, 0x84); int skTb2 = text.Count; U32(0);
                B(0xB9); U32(0x0BE2); CallApi("glEnable");
                B(0xB9); U32(0x0302); B(0xBA); U32(0x0303); CallApi("glBlendFunc");
                B(0xB9); U32(0x0DE1); B(0x8B, 0x15); Rip(FONT_TEX_RVA); CallApi("glBindTexture");
                B(0x48, 0x8B, 0x0D); Rip(TEXT_PROG_RVA); CallGlProc(GP_USEPROG);
                B(0x8B, 0x0D); Rip(TEXT_LOC_RES_RVA); B(0xF3, 0x0F, 0x10, 0x0D); Rip(AddConstF32((float)winW)); B(0xF3, 0x0F, 0x10, 0x15); Rip(AddConstF32((float)winH)); CallGlProc(GP_UNI2F);
                B(0xB9); U32(0x8078); CallApi("glEnableClientState");
                B(0xB9, 2, 0, 0, 0, 0xBA); U32(0x1406); B(0x45, 0x31, 0xC0, 0x4C, 0x8D, 0x0D); Rip(TXT_VERT_RVA); CallApi("glVertexPointer");
                B(0xB9, 2, 0, 0, 0, 0xBA); U32(0x1406); B(0x45, 0x31, 0xC0, 0x4C, 0x8D, 0x0D); Rip(TXT_UV_RVA); CallApi("glTexCoordPointer");
                B(0xB9, 4, 0, 0, 0, 0xBA); U32(0x1401); B(0x45, 0x31, 0xC0, 0x4C, 0x8D, 0x0D); Rip(TXT_COL_RVA); CallApi("glColorPointer");
                B(0xB9, 4, 0, 0, 0, 0x31, 0xD2); B(0x44, 0x8B, 0x05); Rip(TXT_VCOUNT_RVA); CallApi("glDrawArrays");
                B(0xB9); U32(0x8078); CallApi("glDisableClientState");
                B(0x31, 0xC9); CallGlProc(GP_USEPROG);
                B(0xB9); U32(0x0DE1); B(0x31, 0xD2); CallApi("glBindTexture");
                B(0xB9); U32(0x0BE2); CallApi("glDisable");
                B(0xB9, 2, 0, 0, 0, 0xBA); U32(0x1406); B(0x45, 0x31, 0xC0, 0x4C, 0x8D, 0x0D); Rip(GL_VERT_RVA); CallApi("glVertexPointer");
                B(0xB9, 4, 0, 0, 0, 0xBA); U32(0x1401); B(0x45, 0x31, 0xC0, 0x4C, 0x8D, 0x0D); Rip(GL_COL_RVA); CallApi("glColorPointer");
                B(0xC7, 0x05); RipImm(TXT_VCOUNT_RVA, 4); U32(0);
                PatchRel32(skTb, text.Count); PatchRel32(skTb2, text.Count);
                B(0x48, 0x8B, 0x0D); Rip(HDC_RVA); CallApi("SwapBuffers"); PatchRel32(skP, text.Count);
            } else if (line.StartsWith("clear(")) {
                B(0x48, 0x8D, 0x3D); Rip(FB_RVA); LoadI32Eax(line.Substring(6, line.Length - 7)); B(0xB9); U32((uint)(winW * winH)); B(0xF3, 0xAB);
            } else if (line.StartsWith("rect(")) {
                EmitRect(SplitArgs(line.Substring(5, line.Length - 6)));
            } else if (line == "present()") {
                EmitPumpMessages(); B(0x85, 0xC0, 0x0F, 0x84); int skB = text.Count; U32(0);
                B(0x48, 0x8B, 0x0D); Rip(HDC_RVA); B(0x31, 0xD2, 0x45, 0x31, 0xC0, 0x41, 0xB9); U32((uint)winW);
                B(0x48, 0xC7, 0x44, 0x24, 0x20); U32((uint)winH); B(0x48, 0xC7, 0x44, 0x24, 0x28, 0, 0, 0, 0, 0x48, 0xC7, 0x44, 0x24, 0x30, 0, 0, 0, 0);
                B(0x48, 0xC7, 0x44, 0x24, 0x38); U32((uint)winW); B(0x48, 0xC7, 0x44, 0x24, 0x40); U32((uint)winH);
                B(0x48, 0x8D, 0x05); Rip(FB_RVA); B(0x48, 0x89, 0x44, 0x24, 0x48); B(0x48, 0x8D, 0x05); Rip(BMI_RVA); B(0x48, 0x89, 0x44, 0x24, 0x50);
                B(0x48, 0xC7, 0x44, 0x24, 0x58, 0, 0, 0, 0, 0x48, 0xC7, 0x44, 0x24, 0x60); U32(0x00CC0020); CallApi("StretchDIBits"); PatchRel32(skB, text.Count);
            } else if (line.StartsWith("ai_bench(")) {
                string[] ps = SplitArgs(line.Substring(9, line.Length - 10));
                string mName=ps[0].Trim();long iters=ParseIntLit(ps[1]);int nth=(ps.Length>=3)?(int)ParseIntLit(ps[2]):4;if(nth>=16)nth=16;else if(nth>=8)nth=8;else if(nth>=4)nth=4;else if(nth>=2)nth=2;else nth=1;if (!models.ContainsKey(mName)) throw RichErr(ln, "E008", "unknown model '" + mName + "'", mName, "define model " + mName + " { ... } before ai_bench()"); B(0xC7,0x05);RipImm(AI_THREADS_RVA,4);U32((uint)nth);ModelDef md=models[mName];
                B(0x48, 0x8D, 0x3D); Rip(AI_A_RVA); B(0xB8); U32(0x3F000000); B(0xB9); U32(16384); B(0xF3, 0xAB);
                B(0x48, 0x8D, 0x3D); Rip(AI_B_RVA); B(0xB8); U32(0x3E800000); B(0xB9); U32(16384); B(0xF3, 0xAB);
                B(0x48, 0xB8); U64((ulong)iters); B(0x48, 0x89, 0x05); Rip(AI_ITERS_RVA);
                EmitWriteStr("model: " + mName + " (" + md.TotalParams + " params)\r\n");
                B(0x48, 0x8D, 0x0D); Rip(QPC_T0_RVA); CallApi("QueryPerformanceCounter");
                B(0x0F, 0x31, 0x48, 0xC1, 0xE2, 0x20, 0x48, 0x09, 0xD0, 0x48, 0x89, 0x05); Rip(CYC0_RVA);
                B(0xE8); aiMatmulCalls.Add(text.Count); U32(0);
                B(0x0F, 0x31, 0x48, 0xC1, 0xE2, 0x20, 0x48, 0x09, 0xD0, 0x48, 0x2B, 0x05); Rip(CYC0_RVA); B(0x48, 0x89, 0x05); Rip(CYC_RVA);
                B(0x48, 0x8D, 0x0D); Rip(TMP_LEN_RVA); CallApi("QueryPerformanceCounter");
                B(0x48, 0x8B, 0x05); Rip(TMP_LEN_RVA); B(0x48, 0x2B, 0x05); Rip(QPC_T0_RVA);
                B(0x48, 0xC7, 0xC1); U32(1000000); B(0x48, 0xF7, 0xE1, 0x48, 0xF7, 0x35); Rip(QPC_FREQ_RVA);
                B(0x48, 0x85, 0xC0, 0x75, 0x05, 0xB8, 1, 0, 0, 0, 0x48, 0x89, 0x05); Rip(US_RVA);
                B(0x31, 0xD2, 0x48, 0xC7, 0xC1); U32(1000); B(0x48, 0xF7, 0xF1, 0x48, 0x89, 0x05); Rip(MS_RVA);
                EmitWriteStr("matmul 128x128 f32 x" + iters + " (" + nth + "-thread 4x16 8-ymm avx2+fma3)\r\ncheck C[0,0]: ");
                B(0x48, 0x8D, 0x3D); Rip(PRINTBUF_RVA); B(0xF3, 0x0F, 0x5A, 0x05); Rip(AI_C_RVA); EmitAppendF64();
                B(0xC6, 0x07, 13, 0x48, 0xFF, 0xC7, 0xC6, 0x07, 10, 0x48, 0xFF, 0xC7); EmitFlushPrintBuf();
                EmitWriteStr("ms: "); B(0x48, 0x8D, 0x3D); Rip(PRINTBUF_RVA); B(0x48, 0x8B, 0x05); Rip(MS_RVA); EmitAppendU64();
                B(0xC6, 0x07, 13, 0x48, 0xFF, 0xC7, 0xC6, 0x07, 10, 0x48, 0xFF, 0xC7); EmitFlushPrintBuf();
                EmitWriteStr("cycles: "); B(0x48, 0x8D, 0x3D); Rip(PRINTBUF_RVA); B(0x48, 0x8B, 0x05); Rip(CYC_RVA); EmitAppendU64();
                B(0xC6, 0x07, 13, 0x48, 0xFF, 0xC7, 0xC6, 0x07, 10, 0x48, 0xFF, 0xC7); EmitFlushPrintBuf();
                double mflops = (2.0 * 128.0 * 128.0 * 128.0 * iters) / 1e6;
                EmitWriteStr("gflops: "); B(0x48, 0x8D, 0x3D); Rip(PRINTBUF_RVA);
                MovsdLoad(0, AddConstF64(mflops * 1000.0));
                B(0x48, 0x8B, 0x05); Rip(US_RVA); B(0x48, 0x85, 0xC0, 0x75, 0x05, 0xB8, 1, 0, 0, 0);
                B(0xF2, 0x48, 0x0F, 0x2A, 0xC8, 0xF2, 0x0F, 0x5E, 0xC1); MovsdStore(0, LAST_GFLOPS_RVA);
                EmitAppendF64(); B(0xC6, 0x07, 13, 0x48, 0xFF, 0xC7, 0xC6, 0x07, 10, 0x48, 0xFF, 0xC7); EmitFlushPrintBuf();
                usedAvx = true;
                notes.Add(srcFile + ":" + ln + ": matmul: 4T 4x16 2x-K-unroll avx2+fma3");
            } else if (line.StartsWith("gpu_font(")) { LoadI32Eax(line.Substring(9, line.Length - 10)); B(0x89, 0x05); Rip(FONT_STYLE_RVA); } else if (line.StartsWith("gpu_vsync(")) {
                LoadI32Eax(line.Substring(10, line.Length - 11)); B(0x89, 0xC1);
                B(0x83, 0xE1, 0x01); B(0x48, 0x8B, 0x05); Rip(SWAP_PROC_RVA); int gvSk1, gvSk2; EmitCheckGlProcValid(out gvSk1, out gvSk2); B(0xFF, 0xD0); PatchRel32(gvSk1, text.Count); PatchRel32(gvSk2, text.Count);
            } else if (line.StartsWith("raw_emit(")) {
                string[] ps = SplitArgs(line.Substring(9, line.Length - 10));
                for (int pi = 0; pi < ps.Length; pi++) B((byte)ParseIntLit(ps[pi]));
                cachedRaxRva = -1;
            } else if (line.StartsWith("api_call(") || line.StartsWith("api_call1(") || line.StartsWith("api_call2(") || line.StartsWith("api_call4(")) {
                int opP = line.IndexOf('(');
                string[] ps = SplitArgs(line.Substring(opP + 1, line.Length - opP - 2));
                string fName = ps[0].Trim().Trim('"');
                if (ps.Length >= 2) LoadI64Rcx(ps[1]);
                if (ps.Length >= 3) { LoadI64Rax(ps[2]); B(0x48, 0x89, 0xC2); } // RDX
                if (ps.Length >= 4) { LoadI64Rax(ps[3]); B(0x49, 0x89, 0xC0); } // R8
                if (ps.Length >= 5) { LoadI64Rax(ps[4]); B(0x49, 0x89, 0xC1); } // R9
                CallApi(fName);
                B(0x48, 0x89, 0x05); Rip(API_RET_RVA);
                cachedRaxRva = -1;
            } else if (line.StartsWith("@cblock(") || line.StartsWith("@cppblock(")) {
                notes.Add(srcFile + ":" + ln + ": note: inline C/C++ block registered (active in --target c / --target cpp)");
            } else if (line.StartsWith("c_event(")) {
                string[] ps = SplitArgs(line.Substring(8, line.Length - 9));
                string evName = ps[0].Trim().Trim('"');
                uint fnv = 2166136261u; foreach (char ch in evName) { fnv ^= (byte)ch; fnv *= 16777619u; }
                cachedRaxRva = -1;
                B(0x48, 0xC7, 0x05); RipImm(LAST_EV_HASH_RVA, 4); U32(fnv);
                LoadI64Rax(ps[1]); B(0x48, 0x89, 0x05); Rip(LAST_EV_VAL_RVA);
                B(0x48, 0x8B, 0x0D); Rip(EVENT_COUNT_RVA); B(0x48, 0x81, 0xE1); U32(1023);
                B(0x48, 0x6B, 0xC9, 24); B(0x48, 0x8D, 0x15); Rip(EVENT_RING_RVA); B(0x48, 0x01, 0xCA);
                B(0xC7, 0x02); U32(fnv); B(0x48, 0x89, 0x42, 8);
                B(0x49, 0x89, 0xD0, 0x0F, 0x31, 0x48, 0xC1, 0xE2, 0x20, 0x48, 0x09, 0xD0, 0x49, 0x89, 0x40, 16);
                B(0x48, 0xFF, 0x05); Rip(EVENT_COUNT_RVA);
            } else if (line.StartsWith("audio_play_mp3(") || line.StartsWith("audio_loop_mp3(")) {
                bool rep = line.StartsWith("audio_loop_mp3(");
                string mp = line.Substring(15, line.Length - 16).Trim().Trim('"').Replace("\\\\", "\\"); int d;
                int cOpen = AddString("open \"" + mp + "\" type mpegvideo alias omvmp3", out d, true);
                int cPlay = AddString(rep ? "play omvmp3 repeat" : "play omvmp3", out d, true);
                B(0x48, 0x8D, 0x0D); Rip(mciStopRva); B(0x31, 0xD2, 0x45, 0x31, 0xC0, 0x45, 0x31, 0xC9); CallApi("mciSendStringA");
                B(0x48, 0x8D, 0x0D); Rip(cOpen); B(0x31, 0xD2, 0x45, 0x31, 0xC0, 0x45, 0x31, 0xC9); CallApi("mciSendStringA");
                B(0x48, 0x8D, 0x0D); Rip(cPlay); B(0x31, 0xD2, 0x45, 0x31, 0xC0, 0x45, 0x31, 0xC9); CallApi("mciSendStringA");
            } else if (line == "audio_pause_mp3()") {
                B(0x48, 0x8D, 0x0D); Rip(mciPauseRva); B(0x31, 0xD2, 0x45, 0x31, 0xC0, 0x45, 0x31, 0xC9); CallApi("mciSendStringA");
            } else if (line == "audio_stop_mp3()") {
                B(0x48, 0x8D, 0x0D); Rip(mciStopRva); B(0x31, 0xD2, 0x45, 0x31, 0xC0, 0x45, 0x31, 0xC9); CallApi("mciSendStringA");
            } else if (line.StartsWith("audio_tone(")) {
                string[] ps = SplitArgs(line.Substring(11, line.Length - 12));
                LoadF64Op(0, ps[0]); MovsdStore(0, AUDIO_FREQ_RVA);
                LoadI32Eax(ps[1]); B(0x89, 0x05); Rip(AUDIO_MS_RVA);
                LoadI32Eax(ps.Length >= 3 ? ps[2] : "0"); B(0x89, 0x05); Rip(AUDIO_WAVE_RVA);
                B(0xE8); audioToneCalls.Add(text.Count); U32(0); cachedRaxRva = -1;
            } else if (line.StartsWith("audio_save_wav(")) {
                string[] ps = SplitArgs(line.Substring(15, line.Length - 16)); int d;
                int pRva = AddString(ps[0].Trim().Trim('"'), out d, true);
                LoadI32Eax(ps[2]); B(0xD1, 0xE0, 0x41, 0x89, 0xC4);
                B(0x48, 0x8D, 0x3D); Rip(PRINTBUF_RVA);
                B(0xC7, 0x07); U32(0x46464952);
                B(0x44, 0x89, 0xE0, 0x83, 0xC0, 36, 0x89, 0x47, 4);
                B(0xC7, 0x47, 8); U32(0x45564157);
                B(0xC7, 0x47, 12); U32(0x20746D66);
                B(0xC7, 0x47, 16); U32(16);
                B(0xC7, 0x47, 20); U32(0x00010001);
                B(0xC7, 0x47, 24); U32(44100);
                B(0xC7, 0x47, 28); U32(88200);
                B(0xC7, 0x47, 32); U32(0x00100002);
                B(0xC7, 0x47, 36); U32(0x61746164);
                B(0x44, 0x89, 0x67, 40);
                B(0x48, 0x8D, 0x0D); Rip(pRva); B(0xBA); U32(0x40000000); B(0x45, 0x31, 0xC0, 0x45, 0x31, 0xC9);
                B(0x48, 0xC7, 0x44, 0x24, 0x20, 2, 0, 0, 0, 0x48, 0xC7, 0x44, 0x24, 0x28, 0x80, 0, 0, 0, 0x48, 0xC7, 0x44, 0x24, 0x30, 0, 0, 0, 0);
                CallApi("CreateFileA"); B(0x48, 0x83, 0xF8, 0xFF, 0x0F, 0x84); int skW1 = text.Count; U32(0);
                B(0x49, 0x89, 0xC5, 0x48, 0x89, 0xC1); B(0x48, 0x8D, 0x15); Rip(PRINTBUF_RVA);
                B(0x41, 0xB8, 44, 0, 0, 0); B(0x4C, 0x8D, 0x0D); Rip(WRITTEN_RVA); B(0x48, 0xC7, 0x44, 0x24, 0x20, 0, 0, 0, 0); CallApi("WriteFile");
                B(0x4C, 0x89, 0xE9); LoadI64Rax(ps[1]); B(0x48, 0x89, 0xC2); B(0x45, 0x89, 0xE0);
                B(0x4C, 0x8D, 0x0D); Rip(WRITTEN_RVA); B(0x48, 0xC7, 0x44, 0x24, 0x20, 0, 0, 0, 0); CallApi("WriteFile");
                B(0x4C, 0x89, 0xE9); CallApi("CloseHandle"); PatchRel32(skW1, text.Count);
            } else if (line.StartsWith("disk_write(")) {
                string[] ps = SplitArgs(line.Substring(11, line.Length - 12)); int d;
                int pRva = AddString(ps[0].Trim().Trim('"'), out d, true);
                B(0x48, 0xC7, 0x05); RipImm(DISK_BYTES_RVA, 4); U32(0);
                B(0x48, 0x8D, 0x0D); Rip(pRva); B(0xBA); U32(0x40000000); B(0x45, 0x31, 0xC0, 0x45, 0x31, 0xC9);
                B(0x48, 0xC7, 0x44, 0x24, 0x20, 2, 0, 0, 0, 0x48, 0xC7, 0x44, 0x24, 0x28, 0x80, 0, 0, 0, 0x48, 0xC7, 0x44, 0x24, 0x30, 0, 0, 0, 0);
                CallApi("CreateFileA"); B(0x48, 0x83, 0xF8, 0xFF, 0x0F, 0x84); int skDw = text.Count; U32(0);
                B(0x49, 0x89, 0xC4); int d1=0,d2=0; EmitI64Expr(ps[1],ref d1,0); B(0x50); EmitI64Expr(ps[2],ref d2,0); B(0x41,0x89,0xC0,0x5A,0x4C,0x89,0xE1);
                B(0x4C, 0x8D, 0x0D); Rip(WRITTEN_RVA); B(0x48, 0xC7, 0x44, 0x24, 0x20, 0, 0, 0, 0); CallApi("WriteFile");
                B(0x8B, 0x05); Rip(WRITTEN_RVA); B(0x48, 0x89, 0x05); Rip(DISK_BYTES_RVA);
                B(0x4C, 0x89, 0xE1); CallApi("CloseHandle"); PatchRel32(skDw, text.Count);
            } else if (line.StartsWith("disk_read(")) {
                string[] ps = SplitArgs(line.Substring(10, line.Length - 11)); int d;
                int pRva = AddString(ps[0].Trim().Trim('"'), out d, true);
                B(0x48, 0xC7, 0x05); RipImm(DISK_BYTES_RVA, 4); U32(0);
                B(0x48, 0x8D, 0x0D); Rip(pRva); B(0xBA); U32(0x80000000); B(0x41, 0xB8, 1, 0, 0, 0, 0x45, 0x31, 0xC9);
                B(0x48, 0xC7, 0x44, 0x24, 0x20, 3, 0, 0, 0, 0x48, 0xC7, 0x44, 0x24, 0x28); U32(0x08000080); B(0x48, 0xC7, 0x44, 0x24, 0x30, 0, 0, 0, 0);
                CallApi("CreateFileA"); B(0x48, 0x83, 0xF8, 0xFF, 0x0F, 0x84); int skDr = text.Count; U32(0);
                B(0x49, 0x89, 0xC4); int d1=0,d2=0; EmitI64Expr(ps[1],ref d1,0); B(0x50); EmitI64Expr(ps[2],ref d2,0); B(0x41,0x89,0xC0,0x5A,0x4C,0x89,0xE1);
                B(0x4C, 0x8D, 0x0D); Rip(WRITTEN_RVA); B(0x48, 0xC7, 0x44, 0x24, 0x20, 0, 0, 0, 0); CallApi("ReadFile");
                B(0x8B, 0x05); Rip(WRITTEN_RVA); B(0x48, 0x89, 0x05); Rip(DISK_BYTES_RVA);
                B(0x4C, 0x89, 0xE1); CallApi("CloseHandle"); PatchRel32(skDr, text.Count);
            } else if (line == "disk_bench()") {
                B(0x48, 0x8D, 0x0D); Rip(QPC_T0_RVA); CallApi("QueryPerformanceCounter");
                B(0x48, 0x8D, 0x0D); Rip(diskTmpRva); B(0xBA); U32(0x40000000); B(0x45, 0x31, 0xC0, 0x45, 0x31, 0xC9);
                B(0x48, 0xC7, 0x44, 0x24, 0x20, 2, 0, 0, 0, 0x48, 0xC7, 0x44, 0x24, 0x28); U32(0x08000080); B(0x48, 0xC7, 0x44, 0x24, 0x30, 0, 0, 0, 0);
                CallApi("CreateFileA"); B(0x48, 0x83, 0xF8, 0xFF, 0x0F, 0x84); int skDb = text.Count; U32(0);
                B(0x49, 0x89, 0xC4, 0x41, 0xBD, 16, 0, 0, 0); int dwL = text.Count;
                B(0x4C, 0x89, 0xE1); B(0x48, 0x8D, 0x15); Rip(RAM_BUF_RVA); B(0x41, 0xB8); U32(1048576);
                B(0x4C, 0x8D, 0x0D); Rip(WRITTEN_RVA); B(0x48, 0xC7, 0x44, 0x24, 0x20, 0, 0, 0, 0); CallApi("WriteFile");
                B(0x41, 0xFF, 0xCD); JnzRel32Back(dwL); B(0x4C, 0x89, 0xE1); CallApi("CloseHandle");
                B(0x48, 0x8D, 0x0D); Rip(diskTmpRva); B(0xBA); U32(0x80000000); B(0x41, 0xB8, 1, 0, 0, 0, 0x45, 0x31, 0xC9);
                B(0x48, 0xC7, 0x44, 0x24, 0x20, 3, 0, 0, 0, 0x48, 0xC7, 0x44, 0x24, 0x28); U32(0x08000080); B(0x48, 0xC7, 0x44, 0x24, 0x30, 0, 0, 0, 0);
                CallApi("CreateFileA"); B(0x48, 0x83, 0xF8, 0xFF, 0x0F, 0x84); int skDb2 = text.Count; U32(0);
                B(0x49, 0x89, 0xC4, 0x41, 0xBD, 16, 0, 0, 0); int drL = text.Count;
                B(0x4C, 0x89, 0xE1); B(0x48, 0x8D, 0x15); Rip(RAM_BUF_RVA + 0x100000); B(0x41, 0xB8); U32(1048576);
                B(0x4C, 0x8D, 0x0D); Rip(WRITTEN_RVA); B(0x48, 0xC7, 0x44, 0x24, 0x20, 0, 0, 0, 0); CallApi("ReadFile");
                B(0x41, 0xFF, 0xCD); JnzRel32Back(drL); B(0x4C, 0x89, 0xE1); CallApi("CloseHandle");
                B(0x48, 0x8D, 0x0D); Rip(diskTmpRva); CallApi("DeleteFileA");
                B(0x48, 0x8D, 0x0D); Rip(TMP_LEN_RVA); CallApi("QueryPerformanceCounter");
                B(0x48, 0x8B, 0x05); Rip(TMP_LEN_RVA); B(0x48, 0x2B, 0x05); Rip(QPC_T0_RVA);
                B(0x48, 0xC7, 0xC1); U32(1000000); B(0x48, 0xF7, 0xE1, 0x48, 0xF7, 0x35); Rip(QPC_FREQ_RVA);
                B(0x48, 0x85, 0xC0, 0x75, 0x05, 0xB8, 1, 0, 0, 0);
                MovsdLoad(0, AddConstF64(32000000.0)); B(0xF2, 0x48, 0x0F, 0x2A, 0xC8, 0xF2, 0x0F, 0x5E, 0xC1);
                MovsdStore(0, LAST_DISK_MBPS_RVA);
                PatchRel32(skDb, text.Count); PatchRel32(skDb2, text.Count);
            } else if (TryEmitAiStmt(line, ln)) { } else if (TryEmitSysStmt(line, ln)) { } else if (line.StartsWith("rmsnorm_f32(")) {
                string[] ps = SplitArgs(line.Substring(12, line.Length - 13));
                if (ps.Length != 4) throw RichErr(ln, "E009", "rmsnorm_f32 expects (x, w, out, n)", line, "");
                for (int pi = 0; pi < 4; pi++) { int ep = 0; EmitI64Expr(ps[pi], ref ep, 0); B(0x50); }
                B(0xE8); rmsNormCalls.Add(text.Count); U32(0); B(0x48, 0x83, 0xC4, 32); cachedRaxRva = -1;
            } else if (line.StartsWith("softmax_f32(")) {
                string[] ps = SplitArgs(line.Substring(12, line.Length - 13));
                if (ps.Length != 3) throw RichErr(ln, "E009", "softmax_f32 expects (x, out, n)", line, "");
                B(0x48, 0x83, 0xEC, 8);
                for (int pi = 0; pi < 3; pi++) { int ep = 0; EmitI64Expr(ps[pi], ref ep, 0); B(0x50); }
                B(0xE8); softmaxCalls.Add(text.Count); U32(0); B(0x48, 0x83, 0xC4, 32); cachedRaxRva = -1;
            } else if (line.StartsWith("silu_f32(")) {
                string[] ps = SplitArgs(line.Substring(9, line.Length - 10));
                if (ps.Length != 3) throw RichErr(ln, "E009", "silu_f32 expects (x, out, n)", line, "");
                B(0x48, 0x83, 0xEC, 8);
                for (int pi = 0; pi < 3; pi++) { int ep = 0; EmitI64Expr(ps[pi], ref ep, 0); B(0x50); }
                B(0xE8); siluCalls.Add(text.Count); U32(0); B(0x48, 0x83, 0xC4, 32); cachedRaxRva = -1;
            } else if (line.StartsWith("gemm_i8_f32(")) {
                string[] ps = SplitArgs(line.Substring(12, line.Length - 13));
                if (ps.Length != 7) throw RichErr(ln, "E009", "gemm_i8_f32 expects (A, B_i8, scale, C, M, N, K)", line, "");
                B(0x48, 0x83, 0xEC, 8);
                for (int pi = 0; pi < 7; pi++) { int ep = 0; EmitI64Expr(ps[pi], ref ep, 0); B(0x50); }
                B(0xE8); gemmI8Calls.Add(text.Count); U32(0); B(0x48, 0x83, 0xC4, 64); usedAvx = true; cachedRaxRva = -1;
            } else if (line.StartsWith("gemm_f32(")) {
                string[] ps = SplitArgs(line.Substring(9, line.Length - 10));
                if (ps.Length != 6) throw RichErr(ln, "E009", "gemm_f32 expects (A, B, C, M, N, K)", line, "pass 3 ptrs and 3 dimensions");
                for (int pi = 0; pi < 6; pi++) { int gep = 0; EmitI64Expr(ps[pi], ref gep, 0); B(0x50); }
                B(0xE8); gemmCalls.Add(text.Count); U32(0);
                B(0x48, 0x83, 0xC4, 48); usedAvx = true; cachedRaxRva = -1;
            } else if (line.StartsWith("nn_relu_f32(")) {
                string[] ps = SplitArgs(line.Substring(12, line.Length - 13));
                int ep0=0,ep1=0; EmitI64Expr(ps[0],ref ep0,0); B(0x50); EmitI64Expr(ps[1],ref ep1,0); B(0x59);
                B(0xC5, 0xF4, 0x57, 0xC9);
                B(0x48, 0x85, 0xC9, 0x0F, 0x84); int nrN0 = text.Count; U32(0);
                B(0x48, 0x85, 0xC0, 0x0F, 0x8E); int nrN1 = text.Count; U32(0);
                int nrL = text.Count; B(0x48, 0x83, 0xF8, 8, 0x0F, 0x82); int nrE = text.Count; U32(0);
                B(0xC5, 0xFC, 0x10, 0x01, 0xC5, 0xFC, 0x5F, 0xC1, 0xC5, 0xFC, 0x11, 0x01, 0x48, 0x83, 0xC1, 32, 0x48, 0x83, 0xE8, 8); JmpRel32Back(nrL);
                PatchRel32(nrE, text.Count); B(0x48, 0x85, 0xC0, 0x0F, 0x84); int nrDone = text.Count; U32(0); int nrSc = text.Count; B(0xC5, 0xFA, 0x10, 0x01, 0xC5, 0xFA, 0x5F, 0xC1, 0xC5, 0xFA, 0x11, 0x01, 0x48, 0x83, 0xC1, 4, 0x48, 0xFF, 0xC8); JnzRel32Back(nrSc);
                PatchRel32(nrDone, text.Count); PatchRel32(nrN0, text.Count); PatchRel32(nrN1, text.Count); Vzeroupper(); usedAvx = true; cachedRaxRva = -1;
            } else if (line.StartsWith("mem_touch_pages(")) {
                string[] ps = SplitArgs(line.Substring(16, line.Length - 17));
                LoadI64Rax(ps[1]); B(0x48, 0x89, 0xC2); LoadI64Rcx(ps[0]);
                B(0x48, 0x85, 0xD2, 0x0F, 0x8E); int ptDone = text.Count; U32(0);
                int ptL = text.Count; B(0x80, 0x09, 0x00, 0x48, 0x81, 0xC1); U32(4096);
                B(0x48, 0x81, 0xEA); U32(4096); B(0x0F, 0x8F); text.AddRange(BitConverter.GetBytes(ptL - (text.Count + 4)));
                PatchRel32(ptDone, text.Count); cachedRaxRva = -1;
            } else if (line.StartsWith("simd_fma_vec(")) {
                string[] ps = SplitArgs(line.Substring(13, line.Length - 14));
                int ep0=0,ep1=0; EmitI64Expr(ps[0],ref ep0,0); B(0x50); EmitI64Expr(ps[1],ref ep1,0); B(0x49,0x89,0xC1,0x41,0x58);
                B(0x4D, 0x85, 0xC0, 0x0F, 0x84); int spN0 = text.Count; U32(0);
                B(0x4D, 0x85, 0xC9, 0x0F, 0x84); int spN1 = text.Count; U32(0);
                LoadI64Rax(ps[2]); B(0x49, 0x89, 0xC2); B(0x4D, 0x85, 0xD2, 0x0F, 0x84); int spN2 = text.Count; U32(0);
                LoadI64Rax(ps[3]); B(0x49, 0x89, 0xC3); B(0x4D, 0x85, 0xDB, 0x0F, 0x84); int spN3 = text.Count; U32(0);
                LoadI64Rcx(ps[4]); B(0x48, 0x85, 0xC9, 0x0F, 0x8E); int spN4 = text.Count; U32(0);
                int fvL = text.Count; B(0x48, 0x83, 0xF9, 8, 0x0F, 0x82); int fvEnd = text.Count; U32(0);
                B(0xC4, 0xC1, 0x7C, 0x10, 0x01, 0xC4, 0xC1, 0x7C, 0x10, 0x0A, 0xC4, 0xC1, 0x7C, 0x10, 0x13);
                B(0xC4, 0xE2, 0x75, 0xA8, 0xC2, 0xC4, 0xC1, 0x7C, 0x11, 0x00);
                B(0x49, 0x83, 0xC0, 32, 0x49, 0x83, 0xC1, 32, 0x49, 0x83, 0xC2, 32, 0x49, 0x83, 0xC3, 32, 0x48, 0x83, 0xE9, 8);
                JmpRel32Back(fvL); PatchRel32(fvEnd, text.Count); B(0x48, 0x85, 0xC9, 0x0F, 0x84); int fvDone = text.Count; U32(0); int fvSc = text.Count; B(0xC4, 0xC1, 0x7A, 0x10, 0x01, 0xC4, 0xC1, 0x7A, 0x10, 0x0A, 0xC4, 0xC1, 0x7A, 0x10, 0x13, 0xC4, 0xE2, 0x71, 0xA9, 0xC2, 0xC4, 0xC1, 0x7A, 0x11, 0x00, 0x49, 0x83, 0xC0, 4, 0x49, 0x83, 0xC1, 4, 0x49, 0x83, 0xC2, 4, 0x49, 0x83, 0xC3, 4, 0x48, 0xFF, 0xC9); JnzRel32Back(fvSc);
                PatchRel32(fvDone, text.Count); Vzeroupper();
                PatchRel32(spN0, text.Count); PatchRel32(spN1, text.Count); PatchRel32(spN2, text.Count); PatchRel32(spN3, text.Count); PatchRel32(spN4, text.Count);
                usedAvx = true; cachedRaxRva = -1;
            } else if (line.StartsWith("mem_zero_avx(")) {
                string[] ps = SplitArgs(line.Substring(13, line.Length - 14));
                int ep0=0,ep1=0; EmitI64Expr(ps[0],ref ep0,0); B(0x50); EmitI64Expr(ps[1],ref ep1,0); B(0x48,0x89,0xC2,0x59);
                B(0xC5, 0xFC, 0x57, 0xC0);
                B(0x48, 0x85, 0xC9, 0x0F, 0x84); int mzN0 = text.Count; U32(0);
                B(0x48, 0x85, 0xD2, 0x0F, 0x8E); int mzN1 = text.Count; U32(0);
                int mzV = text.Count; B(0x48, 0x83, 0xFA, 32, 0x0F, 0x82); int mzT = text.Count; U32(0);
                B(0xC5, 0xFE, 0x7F, 0x01, 0x48, 0x83, 0xC1, 32, 0x48, 0x83, 0xEA, 32); JmpRel32Back(mzV);
                PatchRel32(mzT, text.Count); B(0x48, 0x85, 0xD2, 0x0F, 0x84); int mzD = text.Count; U32(0);
                int mzB = text.Count; B(0xC6, 0x01, 0x00, 0x48, 0xFF, 0xC1, 0x48, 0xFF, 0xCA); JnzRel32Back(mzB);
                PatchRel32(mzD, text.Count); PatchRel32(mzN0, text.Count); PatchRel32(mzN1, text.Count); Vzeroupper(); usedAvx = true; cachedRaxRva = -1;
            } else if (line.StartsWith("mem_copy_avx(")) {
                string[] ps = SplitArgs(line.Substring(13, line.Length - 14));
                int ep0=0,ep1=0,ep2=0; EmitI64Expr(ps[0],ref ep0,0); B(0x50); EmitI64Expr(ps[1],ref ep1,0); B(0x50); EmitI64Expr(ps[2],ref ep2,0); B(0x49,0x89,0xC0,0x5A,0x59);
                B(0x48, 0x85, 0xC9, 0x0F, 0x84); int mcN0 = text.Count; U32(0);
                B(0x48, 0x85, 0xD2, 0x0F, 0x84); int mcN1 = text.Count; U32(0);
                B(0x4D, 0x85, 0xC0, 0x0F, 0x8E); int mcN2 = text.Count; U32(0);
                int mcV = text.Count; B(0x49, 0x83, 0xF8, 32, 0x0F, 0x82); int mcT = text.Count; U32(0);
                B(0xC5, 0xFE, 0x6F, 0x02, 0xC5, 0xFE, 0x7F, 0x01, 0x48, 0x83, 0xC2, 32, 0x48, 0x83, 0xC1, 32, 0x49, 0x83, 0xE8, 32); JmpRel32Back(mcV);
                PatchRel32(mcT, text.Count); B(0x4D, 0x85, 0xC0, 0x0F, 0x84); int mcD = text.Count; U32(0);
                int mcB = text.Count; B(0x8A, 0x02, 0x88, 0x01, 0x48, 0xFF, 0xC2, 0x48, 0xFF, 0xC1, 0x49, 0xFF, 0xC8); JnzRel32Back(mcB);
                PatchRel32(mcD, text.Count); PatchRel32(mcN0, text.Count); PatchRel32(mcN1, text.Count); PatchRel32(mcN2, text.Count); Vzeroupper(); usedAvx = true; cachedRaxRva = -1;
            } else if (line == "audio_init()") {
                B(0x48, 0x8D, 0x0D); Rip(HWAVEOUT_RVA); B(0xBA); U32(0xFFFFFFFF); B(0x4C, 0x8D, 0x05); Rip(wfxRva);
                B(0x45, 0x31, 0xC9); B(0x48, 0xC7, 0x44, 0x24, 0x20, 0, 0, 0, 0); B(0x48, 0xC7, 0x44, 0x24, 0x28, 0, 0, 0, 0);
                CallApi("waveOutOpen");
            } else if (line.StartsWith("audio_play(")) {
                string[] ps = SplitArgs(line.Substring(11, line.Length - 12));
                B(0x48, 0x8B, 0x0D); Rip(HWAVEOUT_RVA); B(0x48, 0x85, 0xC9, 0x0F, 0x84); int skAu = text.Count; U32(0);
                LoadI64Rax(ps[0]); B(0x48, 0x89, 0x05); Rip(WAVEHDR_RVA);
                LoadI32Eax(ps[1]); B(0xD1, 0xE0, 0x89, 0x05); Rip(WAVEHDR_RVA + 8);
                B(0xC7, 0x05); RipImm(WAVEHDR_RVA + 0x18, 4); U32(0);
                B(0x48, 0x8B, 0x0D); Rip(HWAVEOUT_RVA); B(0x48, 0x8D, 0x15); Rip(WAVEHDR_RVA); B(0x41, 0xB8, 48, 0, 0, 0); CallApi("waveOutUnprepareHeader");
                B(0x48, 0x8B, 0x0D); Rip(HWAVEOUT_RVA); B(0x48, 0x8D, 0x15); Rip(WAVEHDR_RVA); B(0x41, 0xB8, 48, 0, 0, 0); CallApi("waveOutPrepareHeader");
                B(0x48, 0x8B, 0x0D); Rip(HWAVEOUT_RVA); B(0x48, 0x8D, 0x15); Rip(WAVEHDR_RVA); B(0x41, 0xB8, 48, 0, 0, 0); CallApi("waveOutWrite");
                PatchRel32(skAu, text.Count);
            } else if (line == "asm {" || line == "asm{") {
                List<string> ab = new List<string>();
                while (++i < lines.Count && lines[i].Trim() != "}") ab.Add(lines[i]);
                Dictionary<string, int> vmap = new Dictionary<string, int>();
                foreach (KeyValuePair<string, VarInfo> vkv in vars) { vmap[vkv.Key] = vkv.Value.Rva; usedVars.Add(vkv.Key); }
                InlineAsmX64.Assemble(ab, text, TEXT_RVA, vmap, LogAsm); cachedRaxRva = -1;
            } else if (line.StartsWith("arena_rewind(")) {
                int epA = 0; EmitI64Expr(line.Substring(13, line.Length - 14), ref epA, 0); B(0x48, 0x89, 0x05); Rip(ARENA_USED_RVA);
                B(0x48, 0x8D, 0x0D); Rip(RAM_BUF_RVA); B(0x48, 0x01, 0xC1, 0x48, 0x89, 0x0D); Rip(ARENA_PTR_RVA); cachedRaxRva = -1;
            } else if (line.StartsWith("mem_w8(")) {
                string[] ps = SplitArgs(line.Substring(7, line.Length - 8));
                int ep1=0; EmitI64Expr(ps[0],ref ep1,0); B(0x50); int ep2=0; EmitI64Expr(ps[1],ref ep2,0); B(0x59,0x88,0x01); cachedRaxRva=-1;
            } else if (line.StartsWith("mem_w32(")) {
                string[] ps = SplitArgs(line.Substring(8, line.Length - 9));
                int ep1=0; EmitI64Expr(ps[0],ref ep1,0); B(0x50); int ep2=0; EmitI64Expr(ps[1],ref ep2,0); B(0x59,0x89,0x01); cachedRaxRva=-1;
            } else if (line.StartsWith("mem_wf32(")) {
                string[] ps = SplitArgs(line.Substring(9, line.Length - 10));
                int ep1=0; EmitI64Expr(ps[0],ref ep1,0); B(0x50); LoadF64Op(0, ps[1]); B(0xF2,0x0F,0x5A,0xC0,0x59,0xF3,0x0F,0x11,0x01); cachedRaxRva=-1;
            } else if (line.StartsWith("mem_wf64(")) {
                string[] ps = SplitArgs(line.Substring(9, line.Length - 10));
                int ep1=0; EmitI64Expr(ps[0],ref ep1,0); B(0x50); LoadF64Op(0, ps[1]); B(0x59,0xF2,0x0F,0x11,0x01); cachedRaxRva=-1;
            } else if (line.StartsWith("mem_copy(")) {
                string[] ps = SplitArgs(line.Substring(9, line.Length - 10));
                int ep0=0,ep1=0,ep2=0; EmitI64Expr(ps[0],ref ep0,0); B(0x50); EmitI64Expr(ps[1],ref ep1,0); B(0x50); EmitI64Expr(ps[2],ref ep2,0);
                B(0x49,0x89,0xC0,0x5A,0x59,0xE8); fastCopyCalls.Add(text.Count); U32(0); cachedRaxRva=-1;
            } else if (line.StartsWith("mem_zero(")) {
                string[] ps = SplitArgs(line.Substring(9, line.Length - 10));
                int ep0=0,ep1=0; EmitI64Expr(ps[0],ref ep0,0); B(0x50); EmitI64Expr(ps[1],ref ep1,0);
                B(0x49,0x89,0xC0,0x31,0xC0,0x59,0xE8); fastFillCalls.Add(text.Count); U32(0); cachedRaxRva=-1;
            } else if (line.StartsWith("mem_fill(")) {
                string[] ps = SplitArgs(line.Substring(9, line.Length - 10));
                int ep0=0,ep1=0,ep2=0; EmitI64Expr(ps[0],ref ep0,0); B(0x50); EmitI64Expr(ps[2],ref ep2,0); B(0x50); EmitI64Expr(ps[1],ref ep1,0);
                B(0x41,0x58,0x59,0xE8); fastFillCalls.Add(text.Count); U32(0); cachedRaxRva=-1;
            } else if (line.StartsWith("mem_swap(")) {
                string[] ps = SplitArgs(line.Substring(9, line.Length - 10));
                int ep0=0,ep1=0,ep2=0; EmitI64Expr(ps[0],ref ep0,0); B(0x50); EmitI64Expr(ps[1],ref ep1,0); B(0x50); EmitI64Expr(ps[2],ref ep2,0);
                B(0x49,0x89,0xC0,0x5A,0x59,0xE8); fastSwapCalls.Add(text.Count); U32(0); cachedRaxRva=-1;
            } else if (line.StartsWith("mem_snapshot(")) {
                string[] ps = SplitArgs(line.Substring(13, line.Length - 14));
                int slot = (int)ParseIntLit(ps[0]); if (slot < 0 || slot > 15) throw RichErr(ln, "E009", "snapshot slot must be 0..15", slot.ToString(), "");
                int meta = SNAP_META_RVA + slot * 32, buf = SNAP_DATA_RVA + slot * 65536;
                int ep1=0,ep2=0; EmitI64Expr(ps[1],ref ep1,0); B(0x50); EmitI64Expr(ps[2],ref ep2,0); B(0x5A);
                B(0x48,0x85,0xC0,0x7F,0x02,0x31,0xC0,0x3D); U32(65536); B(0x76,0x05,0xB8); U32(65536);
                B(0x48,0x89,0x15); Rip(meta); B(0x48,0x89,0x05); Rip(meta+8); B(0x48,0x8D,0x0D); Rip(buf); B(0x48,0x89,0x0D); Rip(meta+16);
                B(0x49,0x89,0xC0,0xE8); fastCopyCalls.Add(text.Count); U32(0); cachedRaxRva=-1;
            } else if (line.StartsWith("mem_restore(")) {
                int slot = (int)ParseIntLit(line.Substring(12, line.Length - 13)); if (slot < 0 || slot > 15) throw RichErr(ln, "E009", "snapshot slot must be 0..15", slot.ToString(), "");
                int meta = SNAP_META_RVA + slot * 32;
                B(0x48,0x8B,0x0D); Rip(meta); B(0x48,0x8B,0x15); Rip(meta+16); B(0x4C,0x8B,0x05); Rip(meta+8);
                B(0xE8); fastCopyCalls.Add(text.Count); U32(0); cachedRaxRva=-1;
            } else if (line.StartsWith("mem_watch(")) {
                string[] ps = SplitArgs(line.Substring(10, line.Length - 11)); int dm;
                int slot = (int)ParseIntLit(ps[0]); if (slot < 0 || slot > 15) throw RichErr(ln, "E009", "watch slot must be 0..15", slot.ToString(), "");
                int meta = WATCH_META_RVA + slot * 64, buf = WATCH_DATA_RVA + slot * 16384;
                int lRva = AddString(ps[3].Trim().Trim((char)34), out dm, true);
                int ep1=0,ep2=0; EmitI64Expr(ps[1],ref ep1,0); B(0x50); EmitI64Expr(ps[2],ref ep2,0); B(0x5A);
                B(0x48,0x85,0xC0,0x7F,0x02,0x31,0xC0,0x3D); U32(16384); B(0x76,0x05,0xB8); U32(16384);
                B(0x48,0x89,0x15); Rip(meta); B(0x48,0x89,0x05); Rip(meta+8);
                B(0x48,0x8D,0x0D); Rip(lRva); B(0x48,0x89,0x0D); Rip(meta+16);
                B(0x48,0x8D,0x0D); Rip(buf); B(0x48,0x89,0x0D); Rip(meta+24);
                B(0x48,0xC7,0x05); RipImm(meta+32, 4); U32(1);
                B(0x49,0x89,0xC0,0xE8); fastCopyCalls.Add(text.Count); U32(0); cachedRaxRva=-1;
            } else if (line.StartsWith("mem_free(")) {
                int ep0 = 0; EmitI64Expr(line.Substring(9, line.Length - 10), ref ep0, 0);
                B(0x48, 0x89, 0xC1, 0x31, 0xD2, 0x41, 0xB8); U32(0x8000); CallApi("VirtualFree"); cachedRaxRva = -1;
            } else if (line.StartsWith("mem_unwatch(")) {
                int slot = (int)ParseIntLit(line.Substring(12, line.Length - 13));
                if (slot < 0 || slot > 15) throw RichErr(ln, "E009", "watch slot must be 0..15", slot.ToString(), "");
                B(0x48, 0xC7, 0x05); RipImm(WATCH_META_RVA + slot * 64 + 32, 4); U32(0); cachedRaxRva = -1;
            } else if (line == "break") {
                BlockInfo tgt = null; foreach (BlockInfo bk2 in blocks) { if (bk2.Kind == "while" || bk2.Kind == "loop") { tgt = bk2; break; } }
                if (tgt == null) throw RichErr(ln, "E007", "break outside loop", "break", "");
                B(0xE9); tgt.BreakPatches.Add(text.Count); U32(0); cachedRaxRva = -1;
            } else if (line == "continue") {
                BlockInfo tgt = null; foreach (BlockInfo bk2 in blocks) { if (bk2.Kind == "while" || bk2.Kind == "loop") { tgt = bk2; break; } }
                if (tgt == null) throw RichErr(ln, "E007", "continue outside loop", "continue", "");
                if (tgt.Kind == "while") JmpRel32Back(tgt.StartOrPatch);
                else { B(0xE9); tgt.ContinuePatches.Add(text.Count); U32(0); }
                cachedRaxRva = -1;
            } else if (line.StartsWith("mem_watch_poll(")) {
                LoadI32Eax(line.Substring(15, line.Length - 16)); B(0x89,0xC1,0xE8); watchPollCalls.Add(text.Count); U32(0); B(0x48,0x89,0x05); Rip(API_RET_RVA); cachedRaxRva=-1;
            } else if (line.StartsWith("mem_hexdump(")) {
                string[] ps = SplitArgs(line.Substring(12, line.Length - 13));
                int ep0=0,ep1=0; EmitI64Expr(ps[0],ref ep0,0); B(0x50); EmitI64Expr(ps[1],ref ep1,0); B(0x48,0x89,0xC2,0x59,0xE8); hexDumpCalls.Add(text.Count); U32(0); cachedRaxRva=-1;
            } else if (line.StartsWith("mem_diff(")) {
                string[] ps = SplitArgs(line.Substring(9, line.Length - 10));
                int ep0=0,ep1=0,ep2=0; EmitI64Expr(ps[0],ref ep0,0); B(0x50); EmitI64Expr(ps[1],ref ep1,0); B(0x50); EmitI64Expr(ps[2],ref ep2,0); B(0x49,0x89,0xC0,0x5A,0x59,0xE8); diffCalls.Add(text.Count); U32(0); B(0x48,0x89,0x05); Rip(API_RET_RVA); cachedRaxRva=-1;
            } else if (line.StartsWith("mem_patch(")) {
                string[] ps = SplitArgs(line.Substring(10, line.Length - 11));
                int slot = (int)ParseIntLit(ps[0]); if (slot < 0 || slot > 31) throw RichErr(ln, "E009", "patch slot must be 0..31", slot.ToString(), "");
                int meta = PATCH_META_RVA + slot * 32, bak = PATCH_DATA_RVA + slot * 256;
                string[] bt = ps[2].Trim().Trim((char)34).Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (bt.Length == 0 || bt.Length > 256) throw RichErr(ln, "E009", "patch length must be 1..256 bytes", ps[2], "");
                if (rdataPos + bt.Length > RDATA_SIZE) throw new Exception("ompivec: .rdata full");
                byte[] nb = new byte[bt.Length]; for (int bi=0;bi<nb.Length;bi++) nb[bi]=Convert.ToByte(bt[bi],16);
                int nbRva = RDATA_RVA + rdataPos; Array.Copy(nb, 0, rdata, rdataPos, nb.Length); rdataPos += nb.Length;
                int epp=0; EmitI64Expr(ps[1],ref epp,0);
                B(0x48,0x83,0xEC,0x30,0x48,0x89,0xC1,0x48,0x89,0x0D); Rip(meta); B(0x48,0xC7,0x05); RipImm(meta+8,4); U32((uint)nb.Length);
                B(0x48,0x8D,0x15); Rip(bak); B(0x48,0x89,0x15); Rip(meta+16);
                B(0xBA); U32((uint)nb.Length); B(0x41,0xB8,0x40,0,0,0); B(0x4C,0x8D,0x4C,0x24,0x20); CallApi("VirtualProtect");
                B(0x85,0xC0,0x0F,0x84); int mpFail=text.Count; U32(0);
                B(0x48,0xC7,0x05); RipImm(meta+24,4); U32(1);
                B(0x48,0x8B,0x0D); Rip(meta); B(0x48,0x8D,0x15); Rip(bak); B(0x4C,0x8D,0x0D); Rip(nbRva); B(0x41,0xB8); U32((uint)nb.Length);
                int mpL=text.Count; B(0x8A,0x01,0x88,0x02,0x41,0x8A,0x01,0x88,0x01,0x48,0xFF,0xC1,0x48,0xFF,0xC2,0x49,0xFF,0xC1,0x41,0xFF,0xC8); JnzRel32Back(mpL);
                B(0x48,0x8B,0x0D); Rip(meta); B(0xBA); U32((uint)nb.Length); B(0x44,0x8B,0x44,0x24,0x20); B(0x4C,0x8D,0x4C,0x24,0x20); CallApi("VirtualProtect");
                CallApi("GetCurrentProcess"); B(0x48,0x89,0xC1); B(0x48,0x8B,0x15); Rip(meta); B(0x4C,0x8B,0x05); Rip(meta+8); CallApi("FlushInstructionCache");
                PatchRel32(mpFail,text.Count); B(0x48,0x83,0xC4,0x30); cachedRaxRva=-1;
            } else if (line.StartsWith("mem_unpatch(")) {
                int slot = (int)ParseIntLit(line.Substring(12, line.Length - 13)); if (slot < 0 || slot > 31) throw RichErr(ln, "E009", "patch slot must be 0..31", slot.ToString(), "");
                int meta = PATCH_META_RVA + slot * 32;
                B(0x48,0x83,0x3D); RipImm(meta+24,1); B(0); B(0x0F,0x84); int upSk=text.Count; U32(0);
                B(0x48,0x83,0xEC,0x30);
                B(0x48,0x8B,0x0D); Rip(meta); B(0x48,0x8B,0x15); Rip(meta+8); B(0x41,0xB8,0x40,0,0,0); B(0x4C,0x8D,0x4C,0x24,0x20); CallApi("VirtualProtect");
                B(0x85,0xC0,0x0F,0x84); int upFail=text.Count; U32(0);
                B(0x48,0x8B,0x0D); Rip(meta); B(0x48,0x8B,0x15); Rip(meta+16); B(0x4C,0x8B,0x05); Rip(meta+8);
                int upL=text.Count; B(0x8A,0x02,0x88,0x01,0x48,0xFF,0xC2,0x48,0xFF,0xC1,0x49,0xFF,0xC8); JnzRel32Back(upL);
                B(0x48,0x8B,0x0D); Rip(meta); B(0x48,0x8B,0x15); Rip(meta+8); B(0x44,0x8B,0x44,0x24,0x20); B(0x4C,0x8D,0x4C,0x24,0x20); CallApi("VirtualProtect");
                CallApi("GetCurrentProcess"); B(0x48,0x89,0xC1); B(0x48,0x8B,0x15); Rip(meta); B(0x4C,0x8B,0x05); Rip(meta+8); CallApi("FlushInstructionCache");
                B(0x48,0xC7,0x05); RipImm(meta+24,4); U32(0);
                PatchRel32(upFail,text.Count); B(0x48,0x83,0xC4,0x30); PatchRel32(upSk,text.Count); cachedRaxRva=-1;
            } else if (line.StartsWith("call_ptr(")) {
                string[] ps = SplitArgs(line.Substring(9, line.Length - 10));
                B(0x48, 0x83, 0xEC, 0x50);
                for (int pi = 0; pi < ps.Length && pi < 5; pi++) { int epc = 0; EmitI64Expr(ps[pi], ref epc, 0); B(0x48, 0x89, 0x44, 0x24, (byte)(0x20 + pi * 8)); }
                if (ps.Length >= 2) B(0x48, 0x8B, 0x4C, 0x24, 0x28);
                if (ps.Length >= 3) B(0x48, 0x8B, 0x54, 0x24, 0x30);
                if (ps.Length >= 4) B(0x4C, 0x8B, 0x44, 0x24, 0x38);
                if (ps.Length >= 5) B(0x4C, 0x8B, 0x4C, 0x24, 0x40);
                B(0x48, 0x8B, 0x44, 0x24, 0x20, 0xFF, 0xD0, 0x48, 0x83, 0xC4, 0x50, 0x48, 0x89, 0x05); Rip(API_RET_RVA); cachedRaxRva = -1;
            } else if (line.StartsWith("mem_protect(")) {
                string[] ps = SplitArgs(line.Substring(12, line.Length - 13));
                int ep0=0,ep1=0,ep2=0; EmitI64Expr(ps[0],ref ep0,0); B(0x50); EmitI64Expr(ps[1],ref ep1,0); B(0x50); EmitI64Expr(ps[2],ref ep2,0); B(0x41,0x89,0xC0,0x5A,0x59);
                B(0x4C, 0x8D, 0x0D); Rip(OLD_PROT_RVA); CallApi("VirtualProtect");
                B(0x89, 0xC0, 0x48, 0x89, 0x05); Rip(API_RET_RVA); cachedRaxRva = -1;
            } else if (line.StartsWith("spawn_thread(")) {
                string[] ps = SplitArgs(line.Substring(13, line.Length - 14));
                int ep0=0; EmitI64Expr(ps[0],ref ep0,0); B(0x50);
                if (ps.Length >= 2) { int ep1=0; EmitI64Expr(ps[1],ref ep1,0); B(0x49,0x89,0xC1); } else B(0x45, 0x31, 0xC9);
                B(0x41, 0x58, 0x31, 0xC9, 0x31, 0xD2);
                B(0x48, 0xC7, 0x44, 0x24, 0x20, 0, 0, 0, 0, 0x48, 0xC7, 0x44, 0x24, 0x28, 0, 0, 0, 0);
                CallApi("CreateThread"); B(0x48, 0x89, 0x05); Rip(API_RET_RVA); cachedRaxRva = -1;
            } else if (line == "ws_cleanup()") { CallApi("WSACleanup"); cachedRaxRva = -1; }
            else if (line.StartsWith("tcp_close(")) { LoadI64Rcx(line.Substring(10, line.Length - 11)); CallApi("closesocket"); cachedRaxRva = -1; }
            else if (line.StartsWith("env_get(")) {
                string[] ps = SplitArgs(line.Substring(8, line.Length - 9)); int dm;
                int nRva = AddString(ps[0].Trim().Trim((char)34), out dm, true);
                B(0x48, 0x8D, 0x0D); Rip(nRva);
                if (ps.Length >= 3) { LoadI64Rax(ps[1]); B(0x48, 0x89, 0xC2); LoadI32Eax(ps[2]); B(0x41, 0x89, 0xC0); }
                else { B(0x48, 0x8D, 0x15); Rip(ENV_BUF_RVA); B(0x41, 0xB8); U32(4095); }
                CallApi("GetEnvironmentVariableA"); B(0x89, 0xC0, 0x48, 0x89, 0x05); Rip(API_RET_RVA); cachedRaxRva = -1;
            }
            else if (line.StartsWith("file_exists(")) {
                int dm; int pRva = AddString(line.Substring(12, line.Length - 13).Trim().Trim((char)34).Replace("\\\\", "\\"), out dm, true);
                B(0x48, 0x8D, 0x0D); Rip(pRva); B(0x31, 0xD2); B(0x4C, 0x8D, 0x05); Rip(FILE_ATTR_RVA);
                CallApi("GetFileAttributesExA"); B(0x85, 0xC0, 0x0F, 0x95, 0xC0, 0x0F, 0xB6, 0xC0, 0x48, 0x89, 0x05); Rip(API_RET_RVA); cachedRaxRva = -1;
            }
            else if (line.StartsWith("file_size(")) {
                int dm; int pRva = AddString(line.Substring(10, line.Length - 11).Trim().Trim((char)34).Replace("\\\\", "\\"), out dm, true);
                B(0x48, 0x8D, 0x0D); Rip(pRva); B(0x31, 0xD2); B(0x4C, 0x8D, 0x05); Rip(FILE_ATTR_RVA);
                CallApi("GetFileAttributesExA"); B(0x85, 0xC0, 0x0F, 0x84); int fsF2 = text.Count; U32(0);
                B(0x8B, 0x05); Rip(FILE_ATTR_RVA + 28); B(0x48, 0xC1, 0xE0, 32);
                B(0x8B, 0x0D); Rip(FILE_ATTR_RVA + 32); B(0x48, 0x09, 0xC8); B(0xE9); int fsO2 = text.Count; U32(0);
                PatchRel32(fsF2, text.Count); B(0x48, 0xC7, 0xC0); U32(0xFFFFFFFFu);
                PatchRel32(fsO2, text.Count); B(0x48, 0x89, 0x05); Rip(API_RET_RVA); cachedRaxRva = -1;
            }
            else if (line == "ws_init()") {
                B(0xB9); U32(0x0202); B(0x48, 0x8D, 0x15); Rip(NET_BUF_RVA); CallApi("WSAStartup");
                B(0x48, 0x63, 0xC0, 0x48, 0x89, 0x05); Rip(API_RET_RVA); cachedRaxRva = -1;
            }
            else if (line == "audio_close()") {
                B(0x48, 0x8B, 0x0D); Rip(HWAVEOUT_RVA); B(0x48, 0x85, 0xC9, 0x0F, 0x84); int skAc = text.Count; U32(0);
                CallApi("waveOutClose"); PatchRel32(skAc, text.Count);
            } else if (line.StartsWith("http_get(") || line.StartsWith("http_req(")) {
                string inner = line.Substring(9, line.Length - 10);
                string[] ps = SplitArgs(inner); int d;
                int uRva = AddString(ps[0].Trim().Trim('"'), out d, true);
                int uaRva = (ps.Length >= 2) ? AddString(ps[1].Trim().Trim('"'), out d, true) : defUaRva;
                B(0x48, 0x8D, 0x05); Rip(uRva); B(0x48, 0x89, 0x05); Rip(HTTP_URL_PTR_RVA);
                B(0x48, 0x8D, 0x05); Rip(uaRva); B(0x48, 0x89, 0x05); Rip(HTTP_UA_PTR_RVA);
                B(0xE8); httpGetCalls.Add(text.Count); U32(0);
            } else if (line.StartsWith("http_batch(")) {
                string[] ps = SplitArgs(line.Substring(11, line.Length - 12)); int d;
                int uRva = AddString(ps[0].Trim().Trim('"'), out d, true);
                long cnt = Math.Min(32, Math.Max(1, ParseIntLit(ps[1])));
                B(0x48, 0x8D, 0x05); Rip(uRva); B(0x48, 0x89, 0x05); Rip(HTTP_URL_PTR_RVA);
                B(0x48, 0x8D, 0x05); Rip(defUaRva); B(0x48, 0x89, 0x05); Rip(HTTP_UA_PTR_RVA);
                B(0x41, 0xBC); U32((uint)cnt); int hbL = text.Count;
                B(0xE8); httpGetCalls.Add(text.Count); U32(0);
                B(0x41, 0xFF, 0xCC); JnzRel32Back(hbL);
            } else if (line.StartsWith("http_read_head(")) {
                long maxB = Math.Min(4096, Math.Max(1, ParseIntLit(line.Substring(15, line.Length - 16))));
                B(0x48, 0x8B, 0x0D); Rip(HSTDOUT_RVA); B(0x48, 0x85, 0xC9, 0x0F, 0x84); int skHr = text.Count; U32(0);
                B(0x48, 0x8D, 0x15); Rip(HTTP_BUF_RVA);
                B(0x44, 0x8B, 0x05); Rip(HTTP_BYTES_RVA); B(0x41, 0x81, 0xF8); U32((uint)maxB); B(0x0F, 0x86); int skHrC = text.Count; U32(0); B(0x41, 0xB8); U32((uint)maxB); PatchRel32(skHrC, text.Count);
                B(0x4C, 0x8D, 0x0D); Rip(WRITTEN_RVA); B(0x48, 0xC7, 0x44, 0x24, 0x20, 0, 0, 0, 0); CallApi("WriteFile");
                PatchRel32(skHr, text.Count); EmitWriteStr("\r\n");
            } else if (line.StartsWith("mega_pipeline(")) {
                long iters = ParseIntLit(line.Substring(14, line.Length - 15));
                B(0x48, 0xB8); U64((ulong)iters); B(0x48, 0x89, 0x05); Rip(AI_ITERS_RVA);
                B(0xE8); megaPipeCalls.Add(text.Count); U32(0); usedAvx = true;
                notes.Add(srcFile + ":" + ln + ": mega_pipeline: rdrand + 4T avx2+fma3 + nta + vpxor + crc32");
            } else if (line.StartsWith("mem_w16(")) {
                string[] ps = SplitArgs(line.Substring(8, line.Length - 9));
                int ep1=0;EmitI64Expr(ps[0],ref ep1,0);B(0x50);int ep2=0;EmitI64Expr(ps[1],ref ep2,0);B(0x59,0x66,0x89,0x01);cachedRaxRva=-1;
            } else if (line.StartsWith("mem_w64(")) {
                string[] ps = SplitArgs(line.Substring(8, line.Length - 9));
                int ep1=0;EmitI64Expr(ps[0],ref ep1,0);B(0x50);int ep2=0;EmitI64Expr(ps[1],ref ep2,0);B(0x59,0x48,0x89,0x01);cachedRaxRva=-1;
            } else if (line.StartsWith("xor_crypt(")) {
                string[] ps = SplitArgs(line.Substring(10, line.Length - 11));
                LoadI64Rax(ps[2]); B(0x49, 0x89, 0xC0, 0x66, 0x48, 0x0F, 0x6E, 0xC8, 0xC4, 0xE2, 0x7D, 0x59, 0xC9);
                LoadI64Rax(ps[1]); B(0x48, 0x89, 0xC2); LoadI64Rcx(ps[0]);
                int xVec = text.Count; B(0x48, 0x83, 0xFA, 32, 0x0F, 0x82); int xTail = text.Count; U32(0);
                B(0xC5, 0xFE, 0x6F, 0x01, 0xC5, 0xFD, 0xEF, 0xC1, 0xC5, 0xFE, 0x7F, 0x01);
                B(0x48, 0x83, 0xC1, 32, 0x48, 0x83, 0xEA, 32); JmpRel32Back(xVec);
                PatchRel32(xTail, text.Count); B(0x48, 0x85, 0xD2, 0x0F, 0x84); int xDone = text.Count; U32(0);
                int xByte = text.Count; B(0x44, 0x30, 0x01, 0x48, 0xFF, 0xC1, 0x49, 0xC1, 0xC8, 8, 0x48, 0xFF, 0xCA); JnzRel32Back(xByte);
                PatchRel32(xDone, text.Count); Vzeroupper(); usedAvx = true;
            } else if (line.StartsWith("shm_open(")) { string[] ps=SplitArgs(line.Substring(9,line.Length-10)); int dm; int nmRva=AddString(ps[0].Trim().Trim((char)34),out dm,true); uint shmSz=(uint)ParseIntLit(ps[1]); B(0x48,0xC7,0xC1,0xFF,0xFF,0xFF,0xFF,0x31,0xD2,0x41,0xB8,4,0,0,0,0x45,0x31,0xC9,0x48,0xC7,0x44,0x24,0x20); U32(shmSz); B(0x48,0x8D,0x05); Rip(nmRva); B(0x48,0x89,0x44,0x24,0x28); CallApi("CreateFileMappingA"); B(0x48,0x85,0xC0,0x0F,0x84); int skSh=text.Count; U32(0); B(0x48,0x89,0xC1,0xBA); U32(0xF001F); B(0x45,0x31,0xC0,0x45,0x31,0xC9,0x48,0xC7,0x44,0x24,0x20); U32(shmSz); CallApi("MapViewOfFile"); PatchRel32(skSh,text.Count); B(0x48,0x89,0x05); Rip(API_RET_RVA); cachedRaxRva=-1; } else if (line == "arena_init()" || line == "arena_reset()") {
                B(0x48, 0x8D, 0x05); Rip(RAM_BUF_RVA); B(0x48, 0x89, 0x05); Rip(ARENA_PTR_RVA);
                B(0x48, 0xC7, 0x05); RipImm(ARENA_USED_RVA, 4); U32(0);
            } else if (line == "ram_copy_avx()") {
                B(0x48, 0x8D, 0x0D); Rip(QPC_T0_RVA); CallApi("QueryPerformanceCounter");
                B(0x41, 0xBC); U32(512); int cPass = text.Count;
                B(0x48, 0x8D, 0x35); Rip(RAM_BUF_RVA);
                B(0x48, 0x8D, 0x3D); Rip(RAM_BUF_RVA + 0x100000);
                B(0xB9); U32(4096); // 4096 * 256B = 1MB
                AlignText(16); int cLoop = text.Count;
                B(0x0F, 0x18, 0x86); U32(512); // prefetchnta [rsi+512]
                B(0xC5, 0xFC, 0x28, 0x06); B(0xC5, 0xFC, 0x28, 0x4E, 32); B(0xC5, 0xFC, 0x28, 0x56, 64); B(0xC5, 0xFC, 0x28, 0x5E, 96);
                B(0xC5, 0xFC, 0x28, 0xA6); U32(128); B(0xC5, 0xFC, 0x28, 0xAE); U32(160); B(0xC5, 0xFC, 0x28, 0xB6); U32(192); B(0xC5, 0xFC, 0x28, 0xBE); U32(224);
                B(0xC5, 0xFC, 0x2B, 0x07); B(0xC5, 0xFC, 0x2B, 0x4F, 32); B(0xC5, 0xFC, 0x2B, 0x57, 64); B(0xC5, 0xFC, 0x2B, 0x5F, 96);
                B(0xC5, 0xFC, 0x2B, 0xA7); U32(128); B(0xC5, 0xFC, 0x2B, 0xAF); U32(160); B(0xC5, 0xFC, 0x2B, 0xB7); U32(192); B(0xC5, 0xFC, 0x2B, 0xBF); U32(224);
                B(0x48, 0x81, 0xC6); U32(256); B(0x48, 0x81, 0xC7); U32(256); B(0xFF, 0xC9); JnzRel32Back(cLoop);
                B(0x41, 0xFF, 0xCC); JnzRel32Back(cPass);
                B(0x0F, 0xAE, 0xF8); Vzeroupper();
                B(0x48, 0x8D, 0x0D); Rip(TMP_LEN_RVA); CallApi("QueryPerformanceCounter");
                B(0x48, 0x8B, 0x05); Rip(TMP_LEN_RVA); B(0x48, 0x2B, 0x05); Rip(QPC_T0_RVA);
                B(0x48, 0xC7, 0xC1); U32(1000000); B(0x48, 0xF7, 0xE1, 0x48, 0xF7, 0x35); Rip(QPC_FREQ_RVA);
                B(0x48, 0x85, 0xC0, 0x75, 0x05, 0xB8, 1, 0, 0, 0);
                MovsdLoad(0, AddConstF64(1000000.0)); B(0xF2, 0x48, 0x0F, 0x2A, 0xC8, 0xF2, 0x0F, 0x5E, 0xC1);
                MovsdStore(0, LAST_RAMCPY_RVA); usedAvx = true;
            } else if (line == "ram_bench()") {
                B(0x48, 0x8D, 0x0D); Rip(QPC_T0_RVA); CallApi("QueryPerformanceCounter");
                B(0xC5, 0xFC, 0x57, 0xC0); // vxorps ymm0,ymm0,ymm0
                B(0x41, 0xBC); U32(512); int rPass = text.Count;
                B(0x48, 0x8D, 0x3D); Rip(RAM_BUF_RVA); B(0xB9); U32(8192); // 8192 * 256B = 2MB (pure write-combining, zero RFO!)
                AlignText(16); int rLoop = text.Count;
                B(0xC5, 0xFC, 0x2B, 0x07); B(0xC5, 0xFC, 0x2B, 0x47, 32); B(0xC5, 0xFC, 0x2B, 0x47, 64); B(0xC5, 0xFC, 0x2B, 0x47, 96);
                B(0xC5, 0xFC, 0x2B, 0x87); U32(128); B(0xC5, 0xFC, 0x2B, 0x87); U32(160); B(0xC5, 0xFC, 0x2B, 0x87); U32(192); B(0xC5, 0xFC, 0x2B, 0x87); U32(224);
                B(0x48, 0x81, 0xC7); U32(256); B(0xFF, 0xC9); JnzRel32Back(rLoop);
                B(0x41, 0xFF, 0xCC); JnzRel32Back(rPass);
                B(0x0F, 0xAE, 0xF8); Vzeroupper(); // sfence + vzeroupper
                B(0x48, 0x8D, 0x0D); Rip(TMP_LEN_RVA); CallApi("QueryPerformanceCounter");
                B(0x48, 0x8B, 0x05); Rip(TMP_LEN_RVA); B(0x48, 0x2B, 0x05); Rip(QPC_T0_RVA);
                B(0x48, 0xC7, 0xC1); U32(1000000); B(0x48, 0xF7, 0xE1, 0x48, 0xF7, 0x35); Rip(QPC_FREQ_RVA);
                B(0x48, 0x85, 0xC0, 0x75, 0x05, 0xB8, 1, 0, 0, 0);
                // GB/s = 1000000.0 / us (for 1.0 GB streamed)
                MovsdLoad(0, AddConstF64(1000000.0)); B(0xF2, 0x48, 0x0F, 0x2A, 0xC8, 0xF2, 0x0F, 0x5E, 0xC1);
                MovsdStore(0, LAST_RAMBW_RVA); usedAvx = true;
            } else if (line.StartsWith("omc_bench(")) {
                string omcPath = line.Substring(10, line.Length - 11).Trim().Trim('"').Replace("\\\\", "\\"); int d;
                int opRva = AddString(omcPath, out d, true);
                B(0x48, 0x8D, 0x0D); Rip(QPC_T0_RVA); CallApi("QueryPerformanceCounter");
                B(0x48, 0x8D, 0x0D); Rip(opRva); B(0xBA); U32(0x80000000); B(0x41, 0xB8, 1, 0, 0, 0, 0x45, 0x31, 0xC9);
                B(0x48, 0xC7, 0x44, 0x24, 0x20, 3, 0, 0, 0, 0x48, 0xC7, 0x44, 0x24, 0x28, 0x80, 0, 0, 0, 0x48, 0xC7, 0x44, 0x24, 0x30, 0, 0, 0, 0);
                CallApi("CreateFileA"); B(0x48, 0x83, 0xF8, 0xFF, 0x0F, 0x84); int skOmc = text.Count; U32(0);
                B(0x49, 0x89, 0xC4, 0x48, 0x89, 0xC1); B(0x48, 0x8D, 0x15); Rip(SHADER_BUF_RVA);
                B(0x41, 0xB8); U32(65534); B(0x4C, 0x8D, 0x0D); Rip(WRITTEN_RVA);
                B(0x48, 0xC7, 0x44, 0x24, 0x20, 0, 0, 0, 0); CallApi("ReadFile");
                B(0x4C, 0x89, 0xE1); CallApi("CloseHandle");
                // Verify "OMCV" magic + save base ptr in r10 before div ecx zeroes rdx!
                B(0x48, 0x8D, 0x15); Rip(SHADER_BUF_RVA);
                B(0x81, 0x3A); U32(0x56434D4FU); B(0x0F, 0x85); int skBad = text.Count; U32(0);
                B(0x49, 0x89, 0xD2);
                B(0x41, 0x8B, 0x42, 28, 0x6B, 0xC0, 100, 0x41, 0x8B, 0x4A, 20, 0x85, 0xC9, 0x75, 0x05, 0xB9, 1, 0, 0, 0);
                B(0x31, 0xD2, 0xF7, 0xF1, 0x48, 0x89, 0x05); Rip(LAST_OMC_RATIO_RVA);
                B(0x41, 0x8B, 0x72, 24); B(0x4C, 0x01, 0xD6);
                B(0x41, 0x8B, 0x4A, 28); B(0x48, 0x01, 0xF1);
                B(0x48, 0x83, 0xC6, 8);
                B(0x48, 0x8D, 0x3D); Rip(AI_C_RVA); B(0x4C, 0x8D, 0x1D); Rip(AI_C_RVA + 65000);
                int dL = text.Count;
                B(0x48, 0x39, 0xCE, 0x0F, 0x83); int dEnd1 = text.Count; U32(0);
                B(0x4C, 0x39, 0xDF, 0x0F, 0x83); int dEnd2 = text.Count; U32(0);
                B(0x0F, 0xB6, 0x06, 0x48, 0xFF, 0xC6);
                B(0x85, 0xC0, 0x0F, 0x84); int skZ = text.Count; U32(0);
                B(0xA8, 0x80, 0x0F, 0x85); int isMatch = text.Count; U32(0);
                B(0x41, 0x89, 0xC0);
                B(0x4A, 0x8D, 0x04, 0x06, 0x48, 0x39, 0xC8, 0x0F, 0x87); int litOob1 = text.Count; U32(0);
                B(0x4A, 0x8D, 0x04, 0x07, 0x4C, 0x39, 0xD8, 0x0F, 0x87); int litOob2 = text.Count; U32(0);
                int litL = text.Count; B(0x8A, 0x06, 0x88, 0x07, 0x48, 0xFF, 0xC6, 0x48, 0xFF, 0xC7, 0x41, 0xFF, 0xC8); JnzRel32Back(litL);
                B(0xE9); int nx1 = text.Count; U32(0);
                PatchRel32(isMatch, text.Count);
                B(0x83, 0xE0, 0x7F, 0x0F, 0x84); int skMZ = text.Count; U32(0);
                B(0x48, 0x8D, 0x56, 2, 0x48, 0x39, 0xCA, 0x0F, 0x87); int mOob1 = text.Count; U32(0);
                B(0x41, 0x89, 0xC0, 0x0F, 0xB7, 0x16, 0x48, 0x83, 0xC6, 2);
                B(0x85, 0xD2, 0x0F, 0x84); int skDZ = text.Count; U32(0);
                B(0x49, 0x89, 0xF9, 0x49, 0x29, 0xD1);
                B(0x48, 0x8D, 0x05); Rip(AI_C_RVA); B(0x49, 0x39, 0xC1, 0x0F, 0x82); int mOob2 = text.Count; U32(0);
                B(0x4A, 0x8D, 0x04, 0x07, 0x4C, 0x39, 0xD8, 0x0F, 0x87); int mOob3 = text.Count; U32(0);
                int mL = text.Count; B(0x41, 0x8A, 0x01, 0x88, 0x07, 0x49, 0xFF, 0xC1, 0x48, 0xFF, 0xC7, 0x41, 0xFF, 0xC8); JnzRel32Back(mL);
                int lpEnd = text.Count; PatchRel32(nx1, lpEnd); PatchRel32(skZ, lpEnd); PatchRel32(skMZ, lpEnd); PatchRel32(skDZ, lpEnd);
                JmpRel32Back(dL);
                int allEnd = text.Count; PatchRel32(dEnd1, allEnd); PatchRel32(dEnd2, allEnd); PatchRel32(skBad, allEnd); PatchRel32(skOmc, allEnd);
                PatchRel32(litOob1, allEnd); PatchRel32(litOob2, allEnd); PatchRel32(mOob1, allEnd); PatchRel32(mOob2, allEnd); PatchRel32(mOob3, allEnd);
                B(0x48, 0x8D, 0x0D); Rip(TMP_LEN_RVA); CallApi("QueryPerformanceCounter");
                B(0x48, 0x8B, 0x05); Rip(TMP_LEN_RVA); B(0x48, 0x2B, 0x05); Rip(QPC_T0_RVA);
                B(0x48, 0xC7, 0xC1); U32(1000000); B(0x48, 0xF7, 0xE1, 0x48, 0xF7, 0x35); Rip(QPC_FREQ_RVA);
                B(0x48, 0x85, 0xC0, 0x75, 0x05, 0xB8, 1, 0, 0, 0, 0x48, 0x89, 0x05); Rip(LAST_OMC_US_RVA);
            } else if (line.StartsWith("sleep(")) {
                LoadI32Eax(line.Substring(6, line.Length - 7)); B(0x89, 0xC1); CallApi("Sleep");
            } else if (line.StartsWith("fn ") || line.StartsWith("export fn ")) {
                string fhdr=(line.StartsWith("export fn ") ? line.Substring(10) : line.Substring(3)).Replace("{","").Trim(); int fop=fhdr.IndexOf((char)40),fcp=fhdr.LastIndexOf((char)41); string name=(fop>0?fhdr.Substring(0,fop):fhdr).Trim(); string pStr=(fop>0&&fcp>fop+1)?fhdr.Substring(fop+1,fcp-fop-1).Trim():""; Dictionary<string,VarInfo> sv=new Dictionary<string,VarInfo>(); List<int> prvas=fnParamRvas.ContainsKey(name)?fnParamRvas[name]:new List<int>(); if(pStr.Length>0){string[] pns=SplitArgs(pStr);for(int pi=0;pi<pns.Length;pi++){string pn=pns[pi].Trim();sv[pn]=vars.ContainsKey(pn)?vars[pn]:null;VarInfo pv=AllocVar("__p_"+name+"_"+pi+"_"+pn,"i64",false);vars[pn]=pv;usedVars.Add(pv.Name);if(pi>=prvas.Count)prvas.Add(pv.Rva);}} fnParamRvas[name]=prvas; fnSavedVars.Push(sv); cachedRaxRva=-1;
                B(0xE9); int skipP = text.Count; U32(0); AlignText(16); int entry = text.Count; fnOffsets[name] = entry;
                if (fnPatches.ContainsKey(name)) for (int k = 0; k < fnPatches[name].Count; k++) PatchRel32(fnPatches[name][k], entry);
                B(0x48, 0x83, 0xEC, 0x78); blocks.Push(new BlockInfo("fn", skipP, 0, 0));
            } else if (line.StartsWith("return ")||line=="return"){if(line.StartsWith("return ")){int rp=0;EmitI64Expr(line.Substring(7).Trim(),ref rp,0);}BlockInfo[] bst=blocks.ToArray();for(int bk=0;bk<bst.Length;bk++){if(bst[bk].Kind=="fn")break;if(bst[bk].Kind=="loop")B(0x48,0x83,0xC4,0x08,0x41,0x5C);}B(0x48,0x83,0xC4,0x78,0xC3);cachedRaxRva=-1; } else if (line.StartsWith("call ")) {
                string chdr=line.Substring(5).Trim(); int cop=chdr.IndexOf((char)40),ccp=chdr.LastIndexOf((char)41); string name=(cop>0?chdr.Substring(0,cop):chdr).Trim(); string ab=(cop>0&&ccp>cop+1)?chdr.Substring(cop+1,ccp-cop-1):""; EmitFnCall(name,ab);
            } else if (line.StartsWith("bench ")){string bn=line.Substring(6).Replace("{","").Trim().Trim((char)34);if(dataPos+16>DATA_SIZE)throw new Exception("ompivec: .data full");int bRva=DATA_RVA+dataPos;dataPos+=16;int bi=benchNames.Count;benchNames.Add(bn);B(0x48,0x8D,0x0D);Rip(bRva);CallApi("QueryPerformanceCounter");B(0x0F,0x31,0x48,0xC1,0xE2,0x20,0x48,0x09,0xD0,0x48,0x89,0x05);Rip(bRva+8);blocks.Push(new BlockInfo("bench",bRva,bi,0));cachedRaxRva=-1;} else if (line.StartsWith("watch(")){string wn=line.Substring(6,line.Length-7).Trim();if(!vars.ContainsKey(wn))throw RichErr(ln,"E001","unknown var "+wn,wn,"declare "+wn+" before watch()");usedVars.Add(wn);VarInfo wv=vars[wn];if(wv.BaseType!="i64"&&wv.BaseType!="f64")throw RichErr(ln,"E004","watch() supports i64/f64, got "+wv.BaseType,wn,"use emit "+wn+"; for vectors");EmitWriteStr("[watch] "+wn+" = ");B(0x48,0x8D,0x3D);Rip(PRINTBUF_RVA);if(wv.BaseType=="f64"){MovsdLoad(0,wv.Rva);EmitAppendF64();}else{B(0x48,0x8B,0x05);Rip(wv.Rva);EmitAppendU64();}B(0xC6,0x07,13,0x48,0xFF,0xC7,0xC6,0x07,10,0x48,0xFF,0xC7);EmitFlushPrintBuf();cachedRaxRva=-1;} else if (line.StartsWith("assert(")){string[] aps=SplitArgs(line.Substring(7,line.Length-8));string am=(aps.Length>=2)?aps[1].Trim().Trim((char)34):aps[0].Trim();int afp;EmitCondJumpFalse(aps[0].Trim(),out afp);B(0xE9);int aok=text.Count;U32(0);PatchRel32(afp,text.Count);EmitWriteStr("[ASSERT FAIL] "+srcFile+":"+ln+": "+am+((char)13).ToString()+(char)10);B(0xB9,1,0,0,0);CallApi("ExitProcess");PatchRel32(aok,text.Count);cachedRaxRva=-1; } else if (line.StartsWith("budget ")) {
                string[] parts = line.Replace("{", "").Trim().Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                long limit = long.Parse(parts[1]); if (dataPos + 8 > DATA_SIZE) throw new Exception("ompivec: .data full"); int bRva = DATA_RVA + dataPos; dataPos += 8;
                B(0x0F, 0x31, 0x48, 0xC1, 0xE2, 0x20, 0x48, 0x09, 0xD0, 0x48, 0x89, 0x05); Rip(bRva);
                blocks.Push(new BlockInfo("budget", bRva, 0, limit));
            } else if (line.StartsWith("parallel ")) {
                int nThreads = int.Parse(line.Substring(9).Replace("{", "").Trim());
                if (nThreads < 1 || nThreads > 16) throw RichErr(ln, "E009", "parallel thread count must be 1..16 (got " + nThreads + ")", nThreads.ToString(), "use parallel 1..16 { ... }");
                if (i + 5 >= lines.Count) throw RichErr(ln, "E006", "incomplete parallel block", "parallel", "expected loop + 2 refl8f lines + closing braces");
                string cntTok = lines[i + 1].Trim().Substring(5).Replace("{", "").Trim(); string a1, n1, a2, n2;
                if (!TryParseRefl(lines[i + 2], "refl8f", out a1, out n1) || !TryParseRefl(lines[i + 3], "refl8f", out a2, out n2) || n1 != n2)
                    throw new Exception(srcFile + ":" + ln + ": error: parallel requires dual-pipe refl8f loop");
                RequireUnit(n1, lineNums[i + 2]); LoadI64Rax(cntTok); B(0x48, 0x89, 0x05); Rip(PAR_ITERS_RVA);
                WorkerSpec spec = new WorkerSpec(vars[a1], vars[a2], vars[n1], ln);
                for (int t = 0; t < nThreads; t++) {
                    B(0x31, 0xC9, 0x31, 0xD2, 0x4C, 0x8D, 0x05); spec.LeaPatches.Add(text.Count); U32(0);
                    B(0x41, 0xB9); U32((uint)t); B(0x48, 0xC7, 0x44, 0x24, 0x20, 0, 0, 0, 0, 0x48, 0xC7, 0x44, 0x24, 0x28, 0, 0, 0, 0);
                    CallApi("CreateThread"); B(0x48, 0x89, 0x05); Rip(HANDLES_RVA + t * 8);
                }
                workers.Add(spec); B(0xB9); U32((uint)nThreads); B(0x48, 0x8D, 0x15); Rip(HANDLES_RVA);
                B(0x41, 0xB8, 1, 0, 0, 0, 0x41, 0xB9, 0xFF, 0xFF, 0xFF, 0xFF); CallApi("WaitForMultipleObjects");
                for (int t = 0; t < nThreads; t++) { B(0x48, 0x8B, 0x0D); Rip(HANDLES_RVA + t * 8); CallApi("CloseHandle"); }
                usedAvx = true; notes.Add(srcFile + ":" + ln + ": static-mca: " + nThreads + " threads x f32x8 dual-pipe FMA3"); i += 5;
            } else if (line.StartsWith("loop ") || line.StartsWith("repeat ")) {
                int lpOff=line.StartsWith("repeat ")?7:5; string cntTok=line.Substring(lpOff).Replace("{","").Trim();
                
                if (i + 3 < lines.Count && lines[i + 3].Trim() == "}") {
                    string a1, n1, a2, n2;
                    if (TryParseRefl(lines[i + 1], "refl8f", out a1, out n1) && TryParseRefl(lines[i + 2], "refl8f", out a2, out n2) && n1 == n2 && a1 != a2) {
                        RequireUnit(n1, lineNums[i + 1]); if (vars.ContainsKey(cntTok)) { B(0x4C, 0x8B, 0x25); Rip(vars[cntTok].Rva); } else { B(0x49, 0xBC); U64((ulong)ParseIntLit(cntTok)); } VarInfo va = vars[a1], vb = vars[a2], vn = vars[n1];
                        VmovupsLoad(0, va.Rva); VmovupsLoad(1, va.Rva + 32); VmovupsLoad(2, va.Rva + 64);
                        VmovupsLoad(11, vb.Rva); VmovupsLoad(12, vb.Rva + 32); VmovupsLoad(13, vb.Rva + 64);
                        VmovupsLoad(3, vn.Rva); VmovupsLoad(4, vn.Rva + 32); VmovupsLoad(5, vn.Rva + 64);
                        VmovupsLoad(7, constTwo8fRva); Vmulps(8, 3, 7, false); Vmulps(9, 4, 7, false); Vmulps(10, 5, 7, false);
                        AlignText(16); int ls = text.Count;
                        Vmulps(6, 0, 3, true); Vmulps(14, 11, 3, true); Vfmadd231ps(6, 1, 4, true); Vfmadd231ps(14, 12, 4, true);
                        Vfmadd231ps(6, 2, 5, true); Vfmadd231ps(14, 13, 5, true); Vfnmadd231ps(0, 8, 6, true); Vfnmadd231ps(11, 8, 14, true);
                        Vfnmadd231ps(1, 9, 6, true); Vfnmadd231ps(12, 9, 14, true); Vfnmadd231ps(2, 10, 6, true); Vfnmadd231ps(13, 10, 14, true);
                        B(0x49, 0xFF, 0xCC, 0x0F, 0x85); text.AddRange(BitConverter.GetBytes(ls - (text.Count + 4)));
                        VmovupsStore(0, va.Rva); VmovupsStore(1, va.Rva + 32); VmovupsStore(2, va.Rva + 64);
                        VmovupsStore(11, vb.Rva); VmovupsStore(12, vb.Rva + 32); VmovupsStore(13, vb.Rva + 64);
                        Vzeroupper(); usedAvx = true; i += 3; continue;
                    }
                }
                B(0x41,0x54,0x48,0x83,0xEC,0x08); if(vars.ContainsKey(cntTok)){usedVars.Add(cntTok);B(0x4C,0x8B,0x25);Rip(vars[cntTok].Rva);}else{B(0x49,0xBC);U64((ulong)ParseIntLit(cntTok));} B(0x4D,0x85,0xE4,0x0F,0x8E);int skLp=text.Count;U32(0);AlignText(16);blocks.Push(new BlockInfo("loop",text.Count,skLp,0));
            } else if (line.StartsWith("while ")) { if(i+3<lines.Count&&lines[i+3].Trim()=="}"){string wc=line.Substring(6).Replace("{","").Trim();int lti=wc.IndexOf("<");if(lti>0&&wc.IndexOf("<=")<0){string iv=wc.Substring(0,lti).Trim(),lv=wc.Substring(lti+1).Trim();if(vars.ContainsKey(iv)&&vars[iv].BaseType=="i64"){string b1=lines[i+1].Trim(),b2=lines[i+2].Trim(),incP=iv+"="+iv+"+1",s1=b1.Replace(" ",""),s2=b2.Replace(" ",""),ac="";if(s1==incP&&s2.IndexOf("=")>0)ac=s2.Substring(0,s2.IndexOf("="));else if(s2==incP&&s1.IndexOf("=")>0)ac=s1.Substring(0,s1.IndexOf("="));string accOk=(s1==incP)?s2.Replace(" ",""):s1.Replace(" ","");if(ac.Length>0&&ac!=iv&&vars.ContainsKey(ac)&&vars[ac].BaseType=="i64"&&accOk==ac+"="+ac+"+"+iv){bool lVar=vars.ContainsKey(lv)&&vars[lv].BaseType=="i64";long lImm=0;if(lVar||long.TryParse(lv,out lImm)){usedVars.Add(iv);usedVars.Add(ac);B(0x41,0x54,0x41,0x55,0x41,0x56,0x4C,0x8B,0x25);Rip(vars[iv].Rva);B(0x4C,0x8B,0x2D);Rip(vars[ac].Rva);if(lVar){usedVars.Add(lv);B(0x4C,0x8B,0x35);Rip(vars[lv].Rva);}else{B(0x49,0xBE);U64((ulong)lImm);}B(0x4D,0x39,0xF4,0x0F,0x8D);int exP=text.Count;U32(0);AlignText(16);int lpS=text.Count;B(0x4D,0x01,0xE5,0x49,0xFF,0xC4,0x4D,0x39,0xF4);JlRel32Back(lpS);PatchRel32(exP,text.Count);B(0x4C,0x89,0x25);Rip(vars[iv].Rva);B(0x4C,0x89,0x2D);Rip(vars[ac].Rva);B(0x41,0x5E,0x41,0x5D,0x41,0x5C);cachedRaxRva=-1;optCount++;i+=3;continue;}}}}}
                AlignText(16); int wStart = text.Count; int exitP; EmitCondJumpFalse(line.Substring(6).Replace("{", "").Trim(), out exitP);
                blocks.Push(new BlockInfo("while", wStart, exitP, 0));
            } else if (line.StartsWith("if ")) {
                string cond = line.Substring(3).Replace("{", "").Trim();
                string[] cops = new string[] { ">=", "<=", "==", "!=", ">", "<" }; string cop = ""; int coi = -1;
                for (int k = 0; k < cops.Length; k++) { coi = cond.IndexOf(cops[k]); if (coi > 0) { cop = cops[k]; break; } }
                long cl, cr;
                if (coi > 0 && long.TryParse(cond.Substring(0, coi).Trim(), out cl) && long.TryParse(cond.Substring(coi + cop.Length).Trim(), out cr)) {
                    bool ct = (cop==">="?cl>=cr:cop=="<="?cl<=cr:cop=="=="?cl==cr:cop=="!="?cl!=cr:cop==">"?cl>cr:cl<cr);
                    optCount++;
                    if (ct) { warnings.Add(srcFile + ":" + ln + ": warning[W002]: constant condition '" + cond + "' is always true"); blocks.Push(new BlockInfo("if_true", 0, 0, 0)); }
                    else {
                        warnings.Add(srcFile + ":" + ln + ": warning[W002]: dead branch eliminated ('" + cond + "' is always false)");
                        int dp = 1; while (dp > 0 && ++i < lines.Count) { if (lines[i].EndsWith("{")) dp++; else if (lines[i] == "}") dp--; } if (i + 1 < lines.Count && lines[i + 1].Trim().StartsWith("else") && lines[i + 1].Trim().EndsWith("{")) { i++; blocks.Push(new BlockInfo("if_true", 0, 0, 0)); }
                    }
                    continue;
                }
                int skipP; EmitCondJumpFalse(cond, out skipP); blocks.Push(new BlockInfo("if", skipP, 0, 0));
            } else if (line == "}") { if(blocks.Count==0) throw RichErr(ln,"E007","unexpected closing brace","}","remove the extra closing brace");
                BlockInfo blk = blocks.Pop();
                if(blk.Kind=="loop"){foreach(int cp2 in blk.ContinuePatches)PatchRel32(cp2,text.Count);B(0x49,0xFF,0xCC,0x0F,0x85);text.AddRange(BitConverter.GetBytes(blk.StartOrPatch-(text.Count+4)));PatchRel32(blk.ExitPatch,text.Count);B(0x48,0x83,0xC4,0x08,0x41,0x5C);foreach(int bp2 in blk.BreakPatches)PatchRel32(bp2,text.Count);}
                else if (blk.Kind == "while") { JmpRel32Back(blk.StartOrPatch); PatchRel32(blk.ExitPatch, text.Count); foreach (int bp2 in blk.BreakPatches) PatchRel32(bp2, text.Count); }
                else if (blk.Kind == "if") { if (i + 1 < lines.Count && lines[i + 1].Trim().StartsWith("else") && lines[i + 1].Trim().EndsWith("{")) { B(0xE9); int endElseP = text.Count; U32(0); PatchRel32(blk.StartOrPatch, text.Count); blocks.Push(new BlockInfo("else", endElseP, 0, 0)); cachedRaxRva = -1; i++; } else { PatchRel32(blk.StartOrPatch, text.Count); cachedRaxRva = -1; } } else if (blk.Kind == "else") { PatchRel32(blk.StartOrPatch, text.Count); cachedRaxRva = -1; }
                else if (blk.Kind == "if_true") { if (i + 1 < lines.Count && lines[i + 1].Trim().StartsWith("else") && lines[i + 1].Trim().EndsWith("{")) { i++; int dp = 1; while (dp > 0 && ++i < lines.Count) { if (lines[i].EndsWith("{")) dp++; else if (lines[i] == "}") dp--; } } }
                else if (blk.Kind == "fn") { if(fnSavedVars.Count>0){Dictionary<string,VarInfo> sv=fnSavedVars.Pop();foreach(KeyValuePair<string,VarInfo> kv in sv){if(kv.Value==null)vars.Remove(kv.Key);else vars[kv.Key]=kv.Value;}} cachedRaxRva=-1; B(0x48, 0x83, 0xC4, 0x78, 0xC3); PatchRel32(blk.StartOrPatch, text.Count); } else if (blk.Kind == "bench") { int bRva=blk.StartOrPatch; string bn=benchNames[blk.ExitPatch]; string crlf=((char)13).ToString()+(char)10; B(0x0F,0x31,0x48,0xC1,0xE2,0x20,0x48,0x09,0xD0,0x48,0x2B,0x05);Rip(bRva+8);B(0x48,0x89,0x05);Rip(CYC_RVA);B(0x48,0x8D,0x0D);Rip(TMP_LEN_RVA);CallApi("QueryPerformanceCounter");B(0x48,0x8B,0x05);Rip(TMP_LEN_RVA);B(0x48,0x2B,0x05);Rip(bRva);B(0x48,0xC7,0xC1);U32(1000000);B(0x48,0xF7,0xE1,0x48,0xF7,0x35);Rip(QPC_FREQ_RVA);B(0x48,0x89,0x05);Rip(US_RVA);B(0x31,0xD2,0x48,0xC7,0xC1);U32(1000);B(0x48,0xF7,0xF1,0x48,0x89,0x05);Rip(MS_RVA);EmitWriteStr("[bench] "+bn+": ");B(0x48,0x8D,0x3D);Rip(PRINTBUF_RVA);B(0x48,0x8B,0x05);Rip(US_RVA);EmitAppendU64();EmitFlushPrintBuf();EmitWriteStr(" us (");B(0x48,0x8D,0x3D);Rip(PRINTBUF_RVA);B(0x48,0x8B,0x05);Rip(CYC_RVA);EmitAppendU64();EmitFlushPrintBuf();EmitWriteStr(" cycles)"+crlf);cachedRaxRva=-1; }
                else if (blk.Kind == "budget") {
                    int bRva = blk.StartOrPatch; long limit = blk.Limit;
                    B(0x0F, 0x31, 0x48, 0xC1, 0xE2, 0x20, 0x48, 0x09, 0xD0, 0x48, 0x2B, 0x05); Rip(bRva); B(0x48, 0x89, 0x05); Rip(bRva);
                    B(0x48, 0xB9); U64((ulong)limit); B(0x48, 0x39, 0xC8, 0x0F, 0x87); int missP = text.Count; U32(0);
                    EmitWriteStr("budget ok ("); B(0x48, 0x8D, 0x3D); Rip(PRINTBUF_RVA); B(0x48, 0x8B, 0x05); Rip(bRva); EmitAppendU64(); EmitFlushPrintBuf(); EmitWriteStr(" / " + limit + " cycles)\r\n");
                    B(0xE9); int endP = text.Count; U32(0); PatchRel32(missP, text.Count);
                    EmitWriteStr("budget missed ("); B(0x48, 0x8D, 0x3D); Rip(PRINTBUF_RVA); B(0x48, 0x8B, 0x05); Rip(bRva); EmitAppendU64(); EmitFlushPrintBuf(); EmitWriteStr(" / " + limit + " cycles)\r\n");
                    PatchRel32(endP, text.Count);
                }
            } else if (line.StartsWith("emit ")) {
                string arg = line.Substring(5).Trim();
                if (arg.StartsWith("\"") && arg.EndsWith("\"")) EmitWriteStr(UnescapeStr(arg.Substring(1, arg.Length - 2), true));
                else if (vars.ContainsKey(arg)) {
                    usedVars.Add(arg); VarInfo v = vars[arg]; B(0x48, 0x8D, 0x3D); Rip(PRINTBUF_RVA);
                    if (v.BaseType == "i64") { B(0x48, 0x8B, 0x05); Rip(v.Rva); EmitAppendU64(); }
                    else if (v.BaseType == "f64") { MovsdLoad(0, v.Rva); EmitAppendF64(); }
                    else if (v.BaseType == "v3" || v.BaseType == "v3x4") {
                        int step = (v.BaseType == "v3x4") ? 32 : 8;
                        B(0xC6, 0x07, 0x28, 0x48, 0xFF, 0xC7); MovsdLoad(0, v.Rva); EmitAppendF64();
                        B(0xC6, 0x07, 0x2C, 0x48, 0xFF, 0xC7, 0xC6, 0x07, 0x20, 0x48, 0xFF, 0xC7); MovsdLoad(0, v.Rva + step); EmitAppendF64();
                        B(0xC6, 0x07, 0x2C, 0x48, 0xFF, 0xC7, 0xC6, 0x07, 0x20, 0x48, 0xFF, 0xC7); MovsdLoad(0, v.Rva + step * 2); EmitAppendF64();
                        B(0xC6, 0x07, 0x29, 0x48, 0xFF, 0xC7);
                    } else if (v.BaseType == "v3x8f") {
                        B(0xC6, 0x07, 0x28, 0x48, 0xFF, 0xC7); Cvtss2sdLoad(0, v.Rva); EmitAppendF64();
                        B(0xC6, 0x07, 0x2C, 0x48, 0xFF, 0xC7, 0xC6, 0x07, 0x20, 0x48, 0xFF, 0xC7); Cvtss2sdLoad(0, v.Rva + 32); EmitAppendF64();
                        B(0xC6, 0x07, 0x2C, 0x48, 0xFF, 0xC7, 0xC6, 0x07, 0x20, 0x48, 0xFF, 0xC7); Cvtss2sdLoad(0, v.Rva + 64); EmitAppendF64();
                        B(0xC6, 0x07, 0x29, 0x48, 0xFF, 0xC7);
                    }
                    B(0xC6, 0x07, 13, 0x48, 0xFF, 0xC7, 0xC6, 0x07, 10, 0x48, 0xFF, 0xC7); EmitFlushPrintBuf();
                } else {
                    double fv; int ep = 0;
                    if (arg.Contains(".") && double.TryParse(arg, NumberStyles.Float, CultureInfo.InvariantCulture, out fv)) {
                        MovsdLoad(0, AddConstF64(fv)); B(0x48, 0x8D, 0x3D); Rip(PRINTBUF_RVA); EmitAppendF64();
                    } else if (LooksF64Expr(arg)) {
                        EmitF64Expr(arg, ref ep, 0); B(0x48, 0x8D, 0x3D); Rip(PRINTBUF_RVA); EmitAppendF64();
                    } else {
                        EmitI64Expr(arg, ref ep, 0); B(0x48, 0x8D, 0x3D); Rip(PRINTBUF_RVA); EmitAppendU64();
                    }
                    B(0xC6, 0x07, 13, 0x48, 0xFF, 0xC7, 0xC6, 0x07, 10, 0x48, 0xFF, 0xC7); EmitFlushPrintBuf();
                }
            } else {
                bool matched = false;
                for (int ti = 0; ti < typePrefixes.Length; ti++) {
                    if (line.StartsWith(typePrefixes[ti])) {
                        string pref = typePrefixes[ti].Trim(); bool isUnit = pref.StartsWith("unit ");
                        string baseType = isUnit ? pref.Substring(5) : pref;
                        string rest = line.Substring(typePrefixes[ti].Length).Trim(); int eq = rest.IndexOf('=');
                        VarInfo v = AllocVar(rest.Substring(0, eq).Trim(), baseType, isUnit);
                        EmitAssignExpr(v, rest.Substring(eq + 1).Trim(), ln); matched = true; break;
                    }
                }
                if (!matched) {
                    int eq = line.IndexOf('=');
                    if (eq > 0) {
                        string vn = line.Substring(0, eq).Trim();
                        if (!vars.ContainsKey(vn)) { bool okId=vn.Length>0&&(char.IsLetter(vn[0])||vn[0]==95); for(int vi=1;vi<vn.Length;vi++)if(!char.IsLetterOrDigit(vn[vi])&&vn[vi]!=95)okId=false; if(!okId) throw RichErr(ln,"E002","invalid assignment target "+vn,vn,"use a valid variable name like x = 10;"); string rh=line.Substring(eq+1).Trim(); bool isF=(!rh.Contains(((char)34).ToString())&&rh.Contains("."))||rh.StartsWith("sin(")||rh.StartsWith("cos(")||rh.StartsWith("sqrt(")||rh.StartsWith("invsqrt(")||rh.StartsWith("abs(")||rh.StartsWith("min(")||rh.StartsWith("max(")||rh.StartsWith("clamp(")||rh.StartsWith("lerp(")||rh.StartsWith("dot(")||rh.StartsWith("len(")||rh.StartsWith("nn_relu(")||rh.StartsWith("nn_sigmoid(")||rh.StartsWith("nn_tanh(")||rh.StartsWith("mse_loss_f32(")||rh.StartsWith("nn_dot_f32(")||rh.StartsWith("simd_sum_f32(")||rh.Contains("mem_rf32(")||rh.Contains("mem_rf64("); if(!isF){int ti=0;while(ti<rh.Length){if(char.IsLetter(rh[ti])||rh[ti]==95){int ts=ti;while(ti<rh.Length&&(char.IsLetterOrDigit(rh[ti])||rh[ti]==95))ti++;string tk=rh.Substring(ts,ti-ts);if(vars.ContainsKey(tk)&&vars[tk].BaseType=="f64"){isF=true;break;}}else ti++;}} AllocVar(vn,isF?"f64":"i64",false); optCount++; }
                        EmitAssignExpr(vars[vn], line.Substring(eq + 1).Trim(), ln);
                    } else { string tk = line.Split('(',' ',';')[0].Trim(); throw RichErr(ln, "E002", "invalid statement '" + tk + "'", tk, "run 'omv fix " + srcFile + "' to auto-repair typos or missing semicolons"); }
                }
            }
        }
        if(blocks.Count>0) throw RichErr(lineNums.Count>0?lineNums[lineNums.Count-1]:1,"E006","unclosed block "+blocks.Peek().Kind,"}","add missing closing brace"); B(0x31, 0xC9); CallApi("ExitProcess");
        foreach (KeyValuePair<string, VarInfo> kv in vars) {
            if (kv.Value.Rva >= DATA_RVA + 0x610 && !usedVars.Contains(kv.Key)) warnings.Add(srcFile + ": warning[W001]: variable '" + kv.Key + "' declared/assigned but never read");
        }
        EmitShaderReloadHelper(); EmitFpsHudHelper(); EmitGpuTextHelper(); EmitGpuRectHelper(); EmitMegaPipelineHelper(); EmitRmsNormHelper(); EmitAiV3Helpers(); EmitSysV3Helpers(); EmitSoftmaxHelper(); EmitSiluHelper(); EmitGemmI8F32Helper(); EmitGemmF32Helper(); EmitAiMatmulHelper(); EmitHttpHelper(); EmitAudioToneHelper(); EmitFastCopyHelper(); EmitFastFillHelper(); EmitFastSwapHelper(); EmitScanHelper(); EmitHexDumpHelper(); EmitDiffHelper(); EmitWatchPollHelper(); EmitWorkers();
        return BuildPE64();
    }

    byte[] BuildPE64() {
        bool gui = (forceSubsystem == "gui") ? true : (forceSubsystem == "console") ? false : (natCfg.Subsystem == "gui") ? true : (natCfg.Subsystem == "console") ? false : hasWindow;
        byte[] tb = text.ToArray(); if (tb.Length > TEXT_SIZE) throw new Exception("ompivec: code exceeded " + TEXT_SIZE + " bytes");
        bool compactPe = (natCfg == null || natCfg.CompactPe != "off");
        const int TEXT_RAW = 0x400;
        int textRawSz  = compactPe ? Math.Max(0x200, (tb.Length + 0x1FF) & ~0x1FF) : TEXT_SIZE;
        int rdataRawSz = compactPe ? Math.Max(0x200, (rdataPos + 0x1FF) & ~0x1FF) : RDATA_SIZE;
        int dataRawSz  = compactPe ? 0x200 : DATA_SIZE;
        int rsrcRawSz  = compactPe ? Math.Max(0x200, (0xB8 + iconSize + 0x1FF) & ~0x1FF) : 0x1000;
        int RDATA_RAW  = TEXT_RAW + textRawSz;
        int DATA_RAW   = RDATA_RAW + rdataRawSz;
        int RSRC_RAW   = DATA_RAW + dataRawSz;
        byte[] exe = new byte[RSRC_RAW + rsrcRawSz];
        exe[0] = (byte)'M'; exe[1] = (byte)'Z'; BitConverter.GetBytes((uint)0x40).CopyTo(exe, 0x3C);
        exe[0x40] = (byte)'P'; exe[0x41] = (byte)'E';
        BitConverter.GetBytes((ushort)0x8664).CopyTo(exe, 0x44); BitConverter.GetBytes((ushort)5).CopyTo(exe, 0x46);
        BitConverter.GetBytes((ushort)0xF0).CopyTo(exe, 0x54); BitConverter.GetBytes((ushort)0x0022).CopyTo(exe, 0x56);
        BitConverter.GetBytes((ushort)0x020B).CopyTo(exe, 0x58); exe[0x5A] = 11;
        BitConverter.GetBytes((uint)textRawSz).CopyTo(exe, 0x5C); BitConverter.GetBytes((uint)(rdataRawSz + dataRawSz + rsrcRawSz)).CopyTo(exe, 0x60);
        BitConverter.GetBytes((uint)BSS_SIZE).CopyTo(exe, 0x64);
        BitConverter.GetBytes((uint)TEXT_RVA).CopyTo(exe, 0x68); BitConverter.GetBytes((uint)TEXT_RVA).CopyTo(exe, 0x6C);
        BitConverter.GetBytes((ulong)0x140000000UL).CopyTo(exe, 0x70);
        BitConverter.GetBytes((uint)0x1000).CopyTo(exe, 0x78); BitConverter.GetBytes((uint)0x200).CopyTo(exe, 0x7C);
        BitConverter.GetBytes((ushort)6).CopyTo(exe, 0x80); BitConverter.GetBytes((ushort)6).CopyTo(exe, 0x88);
        BitConverter.GetBytes((uint)(FB_RVA + BSS_SIZE)).CopyTo(exe, 0x90); BitConverter.GetBytes((uint)0x400).CopyTo(exe, 0x94);
        BitConverter.GetBytes((ushort)(gui ? 2 : 3)).CopyTo(exe, 0x9C); BitConverter.GetBytes((ushort)0x0100).CopyTo(exe, 0x9E);
        BitConverter.GetBytes((ulong)0x100000UL).CopyTo(exe, 0xA0); BitConverter.GetBytes((ulong)0x1000UL).CopyTo(exe, 0xA8);
        BitConverter.GetBytes((ulong)0x100000UL).CopyTo(exe, 0xB0); BitConverter.GetBytes((ulong)0x1000UL).CopyTo(exe, 0xB8);
        BitConverter.GetBytes((uint)16).CopyTo(exe, 0xC4);
        BitConverter.GetBytes((uint)RDATA_RVA).CopyTo(exe, 0xD0); BitConverter.GetBytes((uint)importDirSize).CopyTo(exe, 0xD4);
        BitConverter.GetBytes((uint)RSRC_RVA).CopyTo(exe, 0xD8); BitConverter.GetBytes((uint)(0xB8 + iconSize)).CopyTo(exe, 0xDC);
        BitConverter.GetBytes((uint)iatStartRva).CopyTo(exe, 0x128); BitConverter.GetBytes((uint)iatTotalSize).CopyTo(exe, 0x12C);
        WriteSec(exe, 0x148, ".text",  TEXT_SIZE,      TEXT_RVA,  (uint)textRawSz,  (uint)TEXT_RAW,  0x60000020);
        WriteSec(exe, 0x170, ".rdata", RDATA_SIZE,     RDATA_RVA, (uint)rdataRawSz, (uint)RDATA_RAW, 0x40000040);
        WriteSec(exe, 0x198, ".data",  DATA_SIZE,      DATA_RVA,  (uint)dataRawSz,  (uint)DATA_RAW,  0xC0000040);
        WriteSec(exe, 0x1C0, ".rsrc",  0x1000,         RSRC_RVA,  (uint)rsrcRawSz,  (uint)RSRC_RAW,  0x40000040);
        WriteSec(exe, 0x1E8, ".bss",   (uint)BSS_SIZE, FB_RVA,    0,                0,               0xC0000080);
        Array.Copy(tb, 0, exe, TEXT_RAW, tb.Length); Array.Copy(rdata, 0, exe, RDATA_RAW, rdataPos);
        int ro = RSRC_RAW;
        BitConverter.GetBytes((ushort)2).CopyTo(exe, ro + 0x0E);
        BitConverter.GetBytes((uint)3).CopyTo(exe, ro + 0x10);  BitConverter.GetBytes((uint)0x80000020).CopyTo(exe, ro + 0x14);
        BitConverter.GetBytes((uint)14).CopyTo(exe, ro + 0x18); BitConverter.GetBytes((uint)0x80000038).CopyTo(exe, ro + 0x1C);
        BitConverter.GetBytes((ushort)1).CopyTo(exe, ro + 0x2E); BitConverter.GetBytes((uint)1).CopyTo(exe, ro + 0x30); BitConverter.GetBytes((uint)0x80000050).CopyTo(exe, ro + 0x34);
        BitConverter.GetBytes((ushort)1).CopyTo(exe, ro + 0x46); BitConverter.GetBytes((uint)1).CopyTo(exe, ro + 0x48); BitConverter.GetBytes((uint)0x80000068).CopyTo(exe, ro + 0x4C);
        BitConverter.GetBytes((ushort)1).CopyTo(exe, ro + 0x5E); BitConverter.GetBytes((uint)0x0409).CopyTo(exe, ro + 0x60); BitConverter.GetBytes((uint)0x00000080).CopyTo(exe, ro + 0x64);
        BitConverter.GetBytes((ushort)1).CopyTo(exe, ro + 0x76); BitConverter.GetBytes((uint)0x0409).CopyTo(exe, ro + 0x78); BitConverter.GetBytes((uint)0x00000090).CopyTo(exe, ro + 0x7C);
        BitConverter.GetBytes((uint)(RSRC_RVA + 0xB8)).CopyTo(exe, ro + 0x80); BitConverter.GetBytes((uint)iconSize).CopyTo(exe, ro + 0x84);
        BitConverter.GetBytes((uint)(RSRC_RVA + 0xA0)).CopyTo(exe, ro + 0x90); BitConverter.GetBytes((uint)20).CopyTo(exe, ro + 0x94);
        BitConverter.GetBytes((ushort)1).CopyTo(exe, ro + 0xA2); BitConverter.GetBytes((ushort)1).CopyTo(exe, ro + 0xA4);
        exe[ro + 0xA6] = 16; exe[ro + 0xA7] = 16;
        BitConverter.GetBytes((ushort)1).CopyTo(exe, ro + 0xAA); BitConverter.GetBytes((ushort)32).CopyTo(exe, ro + 0xAC);
        BitConverter.GetBytes((uint)iconSize).CopyTo(exe, ro + 0xAE); BitConverter.GetBytes((ushort)1).CopyTo(exe, ro + 0xB2);
        Array.Copy(rdata, iconRva - RDATA_RVA, exe, ro + 0xB8, iconSize);
        return exe;
    }

    static void WriteSec(byte[] exe, int off, string name, uint vs, uint va, uint rs, uint rp, uint ch) {
        byte[] nb = Encoding.ASCII.GetBytes(name); Array.Copy(nb, 0, exe, off, nb.Length);
        BitConverter.GetBytes(vs).CopyTo(exe, off + 8); BitConverter.GetBytes(va).CopyTo(exe, off + 12);
        BitConverter.GetBytes(rs).CopyTo(exe, off + 16); BitConverter.GetBytes(rp).CopyTo(exe, off + 20);
        BitConverter.GetBytes(ch).CopyTo(exe, off + 36);
    }

    static int Main(string[] args) {
        if (args.Length > 0 && args[0] == "--emit-linux-backend") {
            Directory.CreateDirectory("linux");
            File.WriteAllBytes(Path.Combine("linux", "omv_linux_runner.c"), Convert.FromBase64String("I2RlZmluZSBfR05VX1NPVVJDRQojaW5jbHVkZSA8c3RkaW8uaD4KI2luY2x1ZGUgPHN0ZGxpYi5oPgojaW5jbHVkZSA8c3RkaW50Lmg+CiNpbmNsdWRlIDxzdHJpbmcuaD4KI2luY2x1ZGUgPG1hdGguaD4KI2luY2x1ZGUgPGZjbnRsLmg+CiNpbmNsdWRlIDx1bmlzdGQuaD4KI2luY2x1ZGUgPHN5cy9tbWFuLmg+CiNpbmNsdWRlIDxzeXMvc3RhdC5oPgojaW5jbHVkZSA8c3lzL3dhaXQuaD4KI2luY2x1ZGUgPHRpbWUuaD4KI2luY2x1ZGUgPHB0aHJlYWQuaD4KI2lmZGVmIF9fQVZYMl9fCiNpbmNsdWRlIDxpbW1pbnRyaW4uaD4KI2VuZGlmCiNpbmNsdWRlIDxYMTEvWGxpYi5oPgojaW5jbHVkZSA8WDExL2tleXN5bS5oPgojaW5jbHVkZSA8R0wvZ2wuaD4KI2luY2x1ZGUgPEdML2dseC5oPgoKdHlwZWRlZiBHTHVpbnQgKCpQRk5fZ2xDcmVhdGVTaGFkZXIpKEdMZW51bSk7IHR5cGVkZWYgdm9pZCAoKlBGTl9nbFNoYWRlclNvdXJjZSkoR0x1aW50LEdMc2l6ZWksY29uc3QgY2hhcioqLGNvbnN0IEdMaW50Kik7CnR5cGVkZWYgdm9pZCAoKlBGTl9nbENvbXBpbGVTaGFkZXIpKEdMdWludCk7IHR5cGVkZWYgdm9pZCAoKlBGTl9nbEdldFNoYWRlcml2KShHTHVpbnQsR0xlbnVtLEdMaW50Kik7CnR5cGVkZWYgdm9pZCAoKlBGTl9nbEdldFNoYWRlckluZm9Mb2cpKEdMdWludCxHTHNpemVpLEdMc2l6ZWkqLGNoYXIqKTsgdHlwZWRlZiBHTHVpbnQgKCpQRk5fZ2xDcmVhdGVQcm9ncmFtKSh2b2lkKTsKdHlwZWRlZiB2b2lkICgqUEZOX2dsQXR0YWNoU2hhZGVyKShHTHVpbnQsR0x1aW50KTsgdHlwZWRlZiB2b2lkICgqUEZOX2dsTGlua1Byb2dyYW0pKEdMdWludCk7IHR5cGVkZWYgdm9pZCAoKlBGTl9nbFVzZVByb2dyYW0pKEdMdWludCk7CnR5cGVkZWYgR0xpbnQgKCpQRk5fZ2xHZXRVbmlmb3JtTG9jYXRpb24pKEdMdWludCxjb25zdCBjaGFyKik7IHR5cGVkZWYgdm9pZCAoKlBGTl9nbFVuaWZvcm0xZikoR0xpbnQsR0xmbG9hdCk7CnR5cGVkZWYgdm9pZCAoKlBGTl9nbFVuaWZvcm0yZikoR0xpbnQsR0xmbG9hdCxHTGZsb2F0KTsgdHlwZWRlZiB2b2lkICgqUEZOX2dsVW5pZm9ybTRmKShHTGludCxHTGZsb2F0LEdMZmxvYXQsR0xmbG9hdCxHTGZsb2F0KTsKdHlwZWRlZiB2b2lkICgqUEZOX2dsWFN3YXBJbnRlcnZhbEVYVCkoRGlzcGxheSosR0xYRHJhd2FibGUsaW50KTsKCnN0YXRpYyB1aW50NjRfdCBub3dfdXModm9pZCl7IHN0cnVjdCB0aW1lc3BlYyB0czsgY2xvY2tfZ2V0dGltZShDTE9DS19NT05PVE9OSUMsJnRzKTsgcmV0dXJuICh1aW50NjRfdCl0cy50dl9zZWMqMTAwMDAwMFVMTCsodWludDY0X3QpKHRzLnR2X25zZWMvMTAwMFVMTCk7IH0Kc3RhdGljIHVpbnQzMl90IHJkMzIoY29uc3QgdWludDhfdCAqcCl7IHVpbnQzMl90IHY7IG1lbWNweSgmdixwLDQpOyByZXR1cm4gdjsgfQpzdGF0aWMgdWludDY0X3QgZm52NjQoY29uc3QgY2hhciAqcyl7IHVpbnQ2NF90IGg9MTQ2OTU5ODEwMzkzNDY2NTYwMzdVTEw7IHdoaWxlKCpzKXsgaF49KHVpbnQ4X3QpKnMrKzsgaCo9MTA5OTUxMTYyODIxMVVMTDsgfSByZXR1cm4gaDsgfQoKc3RhdGljIGNoYXIgKm9tbHpfZGVjb21wcmVzcyhjb25zdCB1aW50OF90ICpzcmMsIHVpbnQzMl90IGNvbXBfc3osIHVpbnQzMl90IG9yaWdfc3osIHVpbnQ2NF90IGtleSwgaW50IGVuYyl7CiAgICBpZighc3JjfHxjb21wX3N6PDh8fG9yaWdfc3o+NjR1KjEwMjR1KjEwMjR1KSByZXR1cm4gTlVMTDsgdWludDhfdCAqdG1wPSh1aW50OF90KiltYWxsb2MoY29tcF9zeik7IGlmKCF0bXApIHJldHVybiBOVUxMOyBtZW1jcHkodG1wLHNyYyxjb21wX3N6KTsKICAgIGlmKGVuYykgZm9yKHVpbnQzMl90IGk9MDtpPGNvbXBfc3o7aSsrKSB0bXBbaV1ePSh1aW50OF90KSgoa2V5Pj4oKGkmNykqOCkpJjB4RkZ1KTsKICAgIGNoYXIgKm91dD0oY2hhciopbWFsbG9jKChzaXplX3Qpb3JpZ19zeisxKTsgaWYoIW91dCl7IGZyZWUodG1wKTsgcmV0dXJuIE5VTEw7IH0KICAgIHVpbnQzMl90IHNpPTgsIGRpPTA7CiAgICB3aGlsZShzaTxjb21wX3N6ICYmIGRpPG9yaWdfc3opewogICAgICAgIHVpbnQ4X3QgdGFnPXRtcFtzaSsrXTsgaWYoIXRhZykgY29udGludWU7CiAgICAgICAgaWYoISh0YWcmMHg4MCkpeyB1aW50MzJfdCBsbj10YWc7IHdoaWxlKGxuLS0gJiYgc2k8Y29tcF9zeiAmJiBkaTxvcmlnX3N6KSBvdXRbZGkrK109KGNoYXIpdG1wW3NpKytdOyB9CiAgICAgICAgZWxzZSB7IHVpbnQzMl90IGxuPXRhZyYweDdGOyBpZihzaSsyPmNvbXBfc3opIGJyZWFrOyB1aW50MzJfdCBkaXN0PSh1aW50MzJfdCl0bXBbc2ldfCgodWludDMyX3QpdG1wW3NpKzFdPDw4KTsgc2krPTI7IGlmKCFkaXN0fHxkaXN0PmRpKSBicmVhazsgd2hpbGUobG4tLSAmJiBkaTxvcmlnX3N6KXsgb3V0W2RpXT1vdXRbZGktZGlzdF07IGRpKys7IH0gfQogICAgfQogICAgb3V0W2RpXT0nXDAnOyBmcmVlKHRtcCk7IHJldHVybiBvdXQ7Cn0KCnN0YXRpYyB1aW50MzJfdCBvbXZfY3JjMzIoY29uc3QgdWludDhfdCAqZCwgdWludDMyX3Qgbil7IHVpbnQzMl90IGM9MHhGRkZGRkZGRnU7IGZvcih1aW50MzJfdCBpPTA7aTxuO2krKyl7IGNePWRbaV07IGZvcihpbnQgaz0wO2s8ODtrKyspIGM9KGMmMSk/KChjPj4xKV4weEVEQjg4MzIwdSk6KGM+PjEpOyB9IHJldHVybiB+YzsgfQpzdGF0aWMgdm9pZCBwbGF5X2FzeW5jKGRvdWJsZSBmcmVxLCBpbnQgbXMpewogICAgaWYobXM8PTB8fG1zPjEwMDAwKSByZXR1cm47CiAgICB3aGlsZSh3YWl0cGlkKC0xLE5VTEwsV05PSEFORyk+MCl7fQogICAgaW50IHBmZFsyXTsgaWYocGlwZShwZmQpIT0wKSByZXR1cm47CiAgICBpZihmb3JrKCk9PTApeyBjbG9zZShwZmRbMV0pOyBkdXAyKHBmZFswXSxTVERJTl9GSUxFTk8pOyBjbG9zZShwZmRbMF0pOyBleGVjbHAoImFwbGF5IiwiYXBsYXkiLCItcSIsIi1mIiwiUzE2X0xFIiwiLXIiLCI0NDEwMCIsIi1jIiwiMSIsKGNoYXIqKU5VTEwpOyBfZXhpdCgwKTsgfQogICAgY2xvc2UocGZkWzBdKTsgaW50IG49KG1zKjQ0MTAwKS8xMDAwOyBpbnQxNl90ICpwY209KGludDE2X3QqKW1hbGxvYygoc2l6ZV90KW4qMik7CiAgICBpZihwY20peyBmb3IoaW50IGk9MDtpPG47aSsrKSBwY21baV09KGludDE2X3QpKHNpbig2LjI4MzE4NTMwNzE4KmZyZXEqaS80NDEwMC4wKSooMS4wLShkb3VibGUpaS9uKSoxMjAwMC4wKTsgc3NpemVfdCB3PXdyaXRlKHBmZFsxXSxwY20sKHNpemVfdCluKjIpOyAodm9pZCl3OyBmcmVlKHBjbSk7IH0KICAgIGNsb3NlKHBmZFsxXSk7Cn0KCnN0YXRpYyBpbnQgZ190aHJlYWRzID0gNDsKc3RhdGljIGZsb2F0IEFbMTI4KjEyOF0gX19hdHRyaWJ1dGVfXygoYWxpZ25lZCg2NCkpKSwgQlsxMjgqMTI4XSBfX2F0dHJpYnV0ZV9fKChhbGlnbmVkKDY0KSkpLCBDWzEyOCoxMjhdIF9fYXR0cmlidXRlX18oKGFsaWduZWQoNjQpKSk7CnN0YXRpYyB2b2lkICphaV93b3JrZXIodm9pZCAqYXJnKXsKICAgIGludCByb3dzPTEyOC9nX3RocmVhZHM7IGludCByMD0oKGludCkoaW50cHRyX3QpYXJnKSpyb3dzLCByMT1yMCtyb3dzOwogICAgZm9yKGludCBpdD0wO2l0PDUwMDtpdCsrKXsKI2lmZGVmIF9fQVZYMl9fCiAgICAgICAgZm9yKGludCBpPXIwO2k8cjE7aSs9NCkgZm9yKGludCBqPTA7ajwxMjg7ais9MTYpewogICAgICAgICAgICBfX20yNTYgYzAwPV9tbTI1Nl9zZXR6ZXJvX3BzKCksYzAxPV9tbTI1Nl9zZXR6ZXJvX3BzKCksYzEwPV9tbTI1Nl9zZXR6ZXJvX3BzKCksYzExPV9tbTI1Nl9zZXR6ZXJvX3BzKCksYzIwPV9tbTI1Nl9zZXR6ZXJvX3BzKCksYzIxPV9tbTI1Nl9zZXR6ZXJvX3BzKCksYzMwPV9tbTI1Nl9zZXR6ZXJvX3BzKCksYzMxPV9tbTI1Nl9zZXR6ZXJvX3BzKCk7CiAgICAgICAgICAgIGZvcihpbnQgaz0wO2s8MTI4O2srKyl7CiAgICAgICAgICAgICAgICBfX20yNTYgYjA9X21tMjU2X2xvYWRfcHMoJkJbayoxMjgral0pLGIxPV9tbTI1Nl9sb2FkX3BzKCZCW2sqMTI4K2orOF0pOwogICAgICAgICAgICAgICAgX19tMjU2IGEwPV9tbTI1Nl9icm9hZGNhc3Rfc3MoJkFbKGkrMCkqMTI4K2tdKSxhMT1fbW0yNTZfYnJvYWRjYXN0X3NzKCZBWyhpKzEpKjEyOCtrXSksYTI9X21tMjU2X2Jyb2FkY2FzdF9zcygmQVsoaSsyKSoxMjgra10pLGEzPV9tbTI1Nl9icm9hZGNhc3Rfc3MoJkFbKGkrMykqMTI4K2tdKTsKI2lmZGVmIF9fRk1BX18KICAgICAgICAgICAgICAgIGMwMD1fbW0yNTZfZm1hZGRfcHMoYTAsYjAsYzAwKTtjMDE9X21tMjU2X2ZtYWRkX3BzKGEwLGIxLGMwMSk7YzEwPV9tbTI1Nl9mbWFkZF9wcyhhMSxiMCxjMTApO2MxMT1fbW0yNTZfZm1hZGRfcHMoYTEsYjEsYzExKTsKICAgICAgICAgICAgICAgIGMyMD1fbW0yNTZfZm1hZGRfcHMoYTIsYjAsYzIwKTtjMjE9X21tMjU2X2ZtYWRkX3BzKGEyLGIxLGMyMSk7YzMwPV9tbTI1Nl9mbWFkZF9wcyhhMyxiMCxjMzApO2MzMT1fbW0yNTZfZm1hZGRfcHMoYTMsYjEsYzMxKTsKI2Vsc2UKICAgICAgICAgICAgICAgIGMwMD1fbW0yNTZfYWRkX3BzKGMwMCxfbW0yNTZfbXVsX3BzKGEwLGIwKSk7YzAxPV9tbTI1Nl9hZGRfcHMoYzAxLF9tbTI1Nl9tdWxfcHMoYTAsYjEpKTtjMTA9X21tMjU2X2FkZF9wcyhjMTAsX21tMjU2X211bF9wcyhhMSxiMCkpO2MxMT1fbW0yNTZfYWRkX3BzKGMxMSxfbW0yNTZfbXVsX3BzKGExLGIxKSk7CiAgICAgICAgICAgICAgICBjMjA9X21tMjU2X2FkZF9wcyhjMjAsX21tMjU2X211bF9wcyhhMixiMCkpO2MyMT1fbW0yNTZfYWRkX3BzKGMyMSxfbW0yNTZfbXVsX3BzKGEyLGIxKSk7YzMwPV9tbTI1Nl9hZGRfcHMoYzMwLF9tbTI1Nl9tdWxfcHMoYTMsYjApKTtjMzE9X21tMjU2X2FkZF9wcyhjMzEsX21tMjU2X211bF9wcyhhMyxiMSkpOwojZW5kaWYKICAgICAgICAgICAgfQogICAgICAgICAgICBfbW0yNTZfc3RvcmVfcHMoJkNbKGkrMCkqMTI4K2pdLGMwMCk7X21tMjU2X3N0b3JlX3BzKCZDWyhpKzApKjEyOCtqKzhdLGMwMSk7X21tMjU2X3N0b3JlX3BzKCZDWyhpKzEpKjEyOCtqXSxjMTApO19tbTI1Nl9zdG9yZV9wcygmQ1soaSsxKSoxMjgrais4XSxjMTEpOwogICAgICAgICAgICBfbW0yNTZfc3RvcmVfcHMoJkNbKGkrMikqMTI4K2pdLGMyMCk7X21tMjU2X3N0b3JlX3BzKCZDWyhpKzIpKjEyOCtqKzhdLGMyMSk7X21tMjU2X3N0b3JlX3BzKCZDWyhpKzMpKjEyOCtqXSxjMzApO19tbTI1Nl9zdG9yZV9wcygmQ1soaSszKSoxMjgrais4XSxjMzEpOwogICAgICAgIH0KI2Vsc2UKICAgICAgICBmb3IoaW50IGk9cjA7aTxyMTtpKyspeyBmb3IoaW50IGo9MDtqPDEyODtqKyspIENbaSoxMjgral09MDsgZm9yKGludCBrPTA7azwxMjg7aysrKXsgZmxvYXQgYT1BW2kqMTI4K2tdOyBmb3IoaW50IGo9MDtqPDEyODtqKyspIENbaSoxMjgral0rPWEqQltrKjEyOCtqXTsgfSB9CiNlbmRpZgogICAgfQogICAgcmV0dXJuIE5VTEw7Cn0KCnN0YXRpYyB2b2lkIHJ1bl9iZW5jaChjb25zdCBjaGFyICpwYXRoLGNvbnN0IHVpbnQ4X3QgKm1hcCx1aW50MzJfdCBvcmlnX3N6LHVpbnQzMl90IHNoX29mZix1aW50MzJfdCBjbXBfc3osdWludDY0X3Qga2V5LGludCBlbmMpewogICAgdWludDY0X3QgdDA9bm93X3VzKCk7IGNoYXIgKnNoPW9tbHpfZGVjb21wcmVzcyhtYXArc2hfb2ZmLGNtcF9zeixvcmlnX3N6LGtleSxlbmMpOyB1aW50NjRfdCBvbWNfdXM9bm93X3VzKCktdDA7IGZyZWUoc2gpOwogICAgZm9yKGludCBpPTA7aTwxMjgqMTI4O2krKyl7IEFbaV09MC41ZjsgQltpXT0wLjI1ZjsgfQogICAgcHRocmVhZF90IHRoWzE2XTsgdDA9bm93X3VzKCk7IGZvcihpbnQgdD0wO3Q8Z190aHJlYWRzO3QrKykgcHRocmVhZF9jcmVhdGUoJnRoW3RdLE5VTEwsYWlfd29ya2VyLCh2b2lkKikoaW50cHRyX3QpdCk7IGZvcihpbnQgdD0wO3Q8Z190aHJlYWRzO3QrKykgcHRocmVhZF9qb2luKHRoW3RdLE5VTEwpOwogICAgdWludDY0X3QgYWlfdXM9bm93X3VzKCktdDA7IGlmKCFhaV91cykgYWlfdXM9MTsKICAgIGZsb2F0ICpzcmM9KGZsb2F0KilhbGlnbmVkX2FsbG9jKDY0LDE8PDIwKSwgKmRzdD0oZmxvYXQqKWFsaWduZWRfYWxsb2MoNjQsMTw8MjApOyBpZighc3JjfHwhZHN0KXsgZnJlZShzcmMpOyBmcmVlKGRzdCk7IHJldHVybjsgfSBtZW1zZXQoc3JjLDEsMTw8MjApOyBtZW1zZXQoZHN0LDAsMTw8MjApOwogICAgdDA9bm93X3VzKCk7IGZvcihpbnQgcD0wO3A8NTEyO3ArKyl7CiNpZmRlZiBfX0FWWDJfXwogICAgICAgIGZvcihzaXplX3Qgbz0wO288KDE8PDE4KTtvKz02NCl7IF9tbV9wcmVmZXRjaCgoY29uc3QgY2hhciopKHNyYytvKzEyOCksX01NX0hJTlRfTlRBKTsgX21tMjU2X3N0cmVhbV9wcyhkc3QrbyxfbW0yNTZfbG9hZF9wcyhzcmMrbykpOyBfbW0yNTZfc3RyZWFtX3BzKGRzdCtvKzgsX21tMjU2X2xvYWRfcHMoc3JjK28rOCkpOyBfbW0yNTZfc3RyZWFtX3BzKGRzdCtvKzE2LF9tbTI1Nl9sb2FkX3BzKHNyYytvKzE2KSk7IF9tbTI1Nl9zdHJlYW1fcHMoZHN0K28rMjQsX21tMjU2X2xvYWRfcHMoc3JjK28rMjQpKTsgX21tMjU2X3N0cmVhbV9wcyhkc3QrbyszMixfbW0yNTZfbG9hZF9wcyhzcmMrbyszMikpOyBfbW0yNTZfc3RyZWFtX3BzKGRzdCtvKzQwLF9tbTI1Nl9sb2FkX3BzKHNyYytvKzQwKSk7IF9tbTI1Nl9zdHJlYW1fcHMoZHN0K28rNDgsX21tMjU2X2xvYWRfcHMoc3JjK28rNDgpKTsgX21tMjU2X3N0cmVhbV9wcyhkc3Qrbys1NixfbW0yNTZfbG9hZF9wcyhzcmMrbys1NikpOyB9IF9tbV9zZmVuY2UoKTsKI2Vsc2UKICAgICAgICBtZW1jcHkoZHN0LHNyYywxPDwyMCk7CiNlbmRpZgogICAgfSB1aW50NjRfdCByYW1fdXM9bm93X3VzKCktdDA7IGlmKCFyYW1fdXMpIHJhbV91cz0xOwogICAgdDA9bm93X3VzKCk7IGludCBkZmQ9b3BlbigiL3RtcC9fb212X2Rpc2sudG1wIixPX0NSRUFUfE9fV1JPTkxZfE9fVFJVTkMsMDY0NCk7CiAgICBpZihkZmQ+PTApeyBmb3IoaW50IGk9MDtpPDE2O2krKyl7c3NpemVfdCB3PXdyaXRlKGRmZCxzcmMsMTw8MjApOyh2b2lkKXc7fSBjbG9zZShkZmQpOyBkZmQ9b3BlbigiL3RtcC9fb212X2Rpc2sudG1wIixPX1JET05MWSk7IGlmKGRmZD49MCl7IGZvcihpbnQgaT0wO2k8MTY7aSsrKXtzc2l6ZV90IHI9cmVhZChkZmQsZHN0LDE8PDIwKTsodm9pZClyO30gY2xvc2UoZGZkKTsgfSB1bmxpbmsoIi90bXAvX29tdl9kaXNrLnRtcCIpOyB9CiAgICB1aW50NjRfdCBkc2tfdXM9bm93X3VzKCktdDA7IGlmKCFkc2tfdXMpIGRza191cz0xOyBmcmVlKHNyYyk7IGZyZWUoZHN0KTsKICAgIHByaW50Zigib21waXZlYyAyLjEuMCBMaW51eDogJXNcbiAgT01MWjogJXVCLT4ldUIgKCVsbHUgdXMpXG4gIEFJICVkVCBBVlgyK0ZNQTM6ICUuMmYgR0ZMT1Avc1xuICBSQU0gTlRBOiAlLjJmIEdCL3NcbiAgRGlzayAzMk1CIFIrVzogJS4yZiBNQi9zXG4iLHBhdGgsb3JpZ19zeixjbXBfc3osKHVuc2lnbmVkIGxvbmcgbG9uZylvbWNfdXMsZ190aHJlYWRzLCgyLjAqMTI4KjEyOCoxMjgqNTAwKS8oKGRvdWJsZSlhaV91cyoxMDAwLjApLDEwMDAwMDAuMC8oZG91YmxlKXJhbV91cywzMjAwMDAwMC4wLyhkb3VibGUpZHNrX3VzKTsKfQoKaW50IG1haW4oaW50IGFyZ2MsIGNoYXIgKiphcmd2KXsKICAgIGlmKGFyZ2M8Mil7IGZwcmludGYoc3RkZXJyLCJ1c2FnZTogJXMgPGZpbGUub21jPiBbLS1iZW5jaF0gWy0tdGhyZWFkcyBOXSBbLS1rZXkgcGFzc11cbiIsYXJndlswXSk7IHJldHVybiAxOyB9CiAgICBsb25nIG5jPXN5c2NvbmYoX1NDX05QUk9DRVNTT1JTX09OTE4pOyBpbnQgdGg9MTsgd2hpbGUodGgqMjw9bmMmJnRoKjI8PTE2KXRoKj0yOyBjb25zdCBjaGFyICpldD1nZXRlbnYoIk9NVl9USFJFQURTIik7IGlmKGV0JiZhdG9pKGV0KT4wKXsgaW50IHR2PWF0b2koZXQpLCBwPTE7IHdoaWxlKHAqMjw9dHYmJnAqMjw9MTYpcCo9MjsgdGg9cDsgfSBnX3RocmVhZHM9dGg7IGludCBiZW5jaD0wOyBjb25zdCBjaGFyICpwYXNzPSIiOyBmb3IoaW50IGk9MjtpPGFyZ2M7aSsrKXsgaWYoIXN0cmNtcChhcmd2W2ldLCItLWJlbmNoIikpIGJlbmNoPTE7IGVsc2UgaWYoIXN0cmNtcChhcmd2W2ldLCItLWtleSIpJiZpKzE8YXJnYykgcGFzcz1hcmd2WysraV07IGVsc2UgaWYoIXN0cmNtcChhcmd2W2ldLCItLXRocmVhZHMiKSYmaSsxPGFyZ2MpeyBpbnQgdj1hdG9pKGFyZ3ZbKytpXSk7IGludCBwPTE7IHdoaWxlKHAqMjw9diYmcCoyPD0xNilwKj0yOyBnX3RocmVhZHM9cDsgfSB9CiAgICBpbnQgZmQ9b3Blbihhcmd2WzFdLE9fUkRPTkxZKTsgaWYoZmQ8MCl7IHBlcnJvcigib3BlbiIpOyByZXR1cm4gMTsgfQogICAgc3RydWN0IHN0YXQgc3Q7IGlmKGZzdGF0KGZkLCZzdCkhPTB8fHN0LnN0X3NpemU8NDQpeyBmcHJpbnRmKHN0ZGVyciwiSW52YWxpZCBPTUNWXG4iKTsgY2xvc2UoZmQpOyByZXR1cm4gMTsgfSBjb25zdCB1aW50OF90ICptYXA9KGNvbnN0IHVpbnQ4X3QqKW1tYXAoTlVMTCwoc2l6ZV90KXN0LnN0X3NpemUsUFJPVF9SRUFELE1BUF9QUklWQVRFLGZkLDApOwogICAgaWYobWFwPT1NQVBfRkFJTEVEKXsgcGVycm9yKCJtbWFwIik7IGNsb3NlKGZkKTsgcmV0dXJuIDE7IH0gbWFkdmlzZSgodm9pZCopbWFwLChzaXplX3Qpc3Quc3Rfc2l6ZSxNQURWX1NFUVVFTlRJQUwpOwogICAgaWYobWVtY21wKG1hcCwiT01DViIsNCkpeyBmcHJpbnRmKHN0ZGVyciwiSW52YWxpZCBPTUNWXG4iKTsgbXVubWFwKCh2b2lkKiltYXAsKHNpemVfdClzdC5zdF9zaXplKTsgY2xvc2UoZmQpOyByZXR1cm4gMTsgfQogICAgdWludDMyX3QgdmVyPXJkMzIobWFwKzQpLG9yaWc9cmQzMihtYXArMjApLHNoX29mZj1yZDMyKG1hcCsyNCksY21wPXJkMzIobWFwKzI4KSxleHBfY3JjPXJkMzIobWFwKzQwKTsgaWYoY21wPDh8fG9yaWc+NjR1KjEwMjR1KjEwMjR1fHxzaF9vZmY+KHVpbnQzMl90KXN0LnN0X3NpemV8fGNtcD4odWludDMyX3Qpc3Quc3Rfc2l6ZS1zaF9vZmYpeyBmcHJpbnRmKHN0ZGVyciwiQ29ycnVwdCBPTUNWIGJvdW5kc1xuIik7IG11bm1hcCgodm9pZCopbWFwLChzaXplX3Qpc3Quc3Rfc2l6ZSk7IGNsb3NlKGZkKTsgcmV0dXJuIDE7IH0KICAgIGludCBlbmM9KHZlcj49MyYmKHJkMzIobWFwKzgpJjB4MTApKTsgdWludDY0X3Qga2V5PWVuYz9mbnY2NChwYXNzKTowOwogICAgaWYoYmVuY2gpeyBydW5fYmVuY2goYXJndlsxXSxtYXAsb3JpZyxzaF9vZmYsY21wLGtleSxlbmMpOyBtdW5tYXAoKHZvaWQqKW1hcCwoc2l6ZV90KXN0LnN0X3NpemUpOyBjbG9zZShmZCk7IHJldHVybiAwOyB9CiAgICBjaGFyICpmc19zcmM9b21sel9kZWNvbXByZXNzKG1hcCtzaF9vZmYsY21wLG9yaWcsa2V5LGVuYyk7IG11bm1hcCgodm9pZCopbWFwLChzaXplX3Qpc3Quc3Rfc2l6ZSk7IGNsb3NlKGZkKTsgaWYoIWZzX3NyYykgcmV0dXJuIDE7CiAgICBpZihleHBfY3JjICYmIG9tdl9jcmMzMigoY29uc3QgdWludDhfdCopZnNfc3JjLCh1aW50MzJfdClzdHJsZW4oZnNfc3JjKSkhPWV4cF9jcmMpeyBmcHJpbnRmKHN0ZGVyciwiT01DViBDUkMzMiBtaXNtYXRjaFxuIik7IGZyZWUoZnNfc3JjKTsgcmV0dXJuIDE7IH0KICAgIERpc3BsYXkgKmRweT1YT3BlbkRpc3BsYXkoTlVMTCk7IGlmKCFkcHkpeyBmcHJpbnRmKHN0ZGVyciwiTm8gWDExIERJU1BMQVlcbiIpOyBmcmVlKGZzX3NyYyk7IHJldHVybiAxOyB9CiAgICBpbnQgYXR0W109e0dMWF9SR0JBLEdMWF9ERVBUSF9TSVpFLDI0LEdMWF9ET1VCTEVCVUZGRVIsTm9uZX07IFhWaXN1YWxJbmZvICp2aT1nbFhDaG9vc2VWaXN1YWwoZHB5LDAsYXR0KTsgaWYoIXZpKXsgZnJlZShmc19zcmMpOyBYQ2xvc2VEaXNwbGF5KGRweSk7IHJldHVybiAxOyB9CiAgICBXaW5kb3cgcm9vdD1EZWZhdWx0Um9vdFdpbmRvdyhkcHkpOyBYU2V0V2luZG93QXR0cmlidXRlcyBzd2E7IG1lbXNldCgmc3dhLDAsc2l6ZW9mKHN3YSkpOyBzd2EuY29sb3JtYXA9WENyZWF0ZUNvbG9ybWFwKGRweSxyb290LHZpLT52aXN1YWwsQWxsb2NOb25lKTsKICAgIHN3YS5ldmVudF9tYXNrPUV4cG9zdXJlTWFza3xLZXlQcmVzc01hc2t8S2V5UmVsZWFzZU1hc2t8UG9pbnRlck1vdGlvbk1hc2t8U3RydWN0dXJlTm90aWZ5TWFzazsKICAgIGludCB3dz03MjAsd2g9NDIwOyBXaW5kb3cgd2luPVhDcmVhdGVXaW5kb3coZHB5LHJvb3QsMCwwLHd3LHdoLDAsdmktPmRlcHRoLElucHV0T3V0cHV0LHZpLT52aXN1YWwsQ1dDb2xvcm1hcHxDV0V2ZW50TWFzaywmc3dhKTsKICAgIEF0b20gd21fZGVsPVhJbnRlcm5BdG9tKGRweSwiV01fREVMRVRFX1dJTkRPVyIsRmFsc2UpOyBYU2V0V01Qcm90b2NvbHMoZHB5LHdpbiwmd21fZGVsLDEpOyBYTWFwV2luZG93KGRweSx3aW4pOyBYU3RvcmVOYW1lKGRweSx3aW4sIm9tcGl2ZWMgKExpbnV4KSIpOwogICAgR0xYQ29udGV4dCBjdHg9Z2xYQ3JlYXRlQ29udGV4dChkcHksdmksTlVMTCxHTF9UUlVFKTsgZ2xYTWFrZUN1cnJlbnQoZHB5LHdpbixjdHgpOwogICAgI2RlZmluZSBMRyhuKSBQRk5fIyNuIHBfIyNuPShQRk5fIyNuKWdsWEdldFByb2NBZGRyZXNzKChjb25zdCBHTHVieXRlKikjbikKICAgIExHKGdsQ3JlYXRlU2hhZGVyKTtMRyhnbFNoYWRlclNvdXJjZSk7TEcoZ2xDb21waWxlU2hhZGVyKTtMRyhnbEdldFNoYWRlcml2KTtMRyhnbEdldFNoYWRlckluZm9Mb2cpO0xHKGdsQ3JlYXRlUHJvZ3JhbSk7TEcoZ2xBdHRhY2hTaGFkZXIpO0xHKGdsTGlua1Byb2dyYW0pO0xHKGdsVXNlUHJvZ3JhbSk7TEcoZ2xHZXRVbmlmb3JtTG9jYXRpb24pO0xHKGdsVW5pZm9ybTFmKTtMRyhnbFVuaWZvcm0yZik7TEcoZ2xVbmlmb3JtNGYpOwogICAgUEZOX2dsWFN3YXBJbnRlcnZhbEVYVCBwX3N3YXA9KFBGTl9nbFhTd2FwSW50ZXJ2YWxFWFQpZ2xYR2V0UHJvY0FkZHJlc3MoKGNvbnN0IEdMdWJ5dGUqKSJnbFhTd2FwSW50ZXJ2YWxFWFQiKTsgY29uc3QgY2hhciAqZXY9Z2V0ZW52KCJPTVZfVlNZTkMiKTsgaW50IHZzPShldiYmKCFzdHJjbXAoZXYsIjEiKXx8IXN0cmNtcChldiwib24iKSkpPzE6MDsgaWYocF9zd2FwKSBwX3N3YXAoZHB5LHdpbix2cyk7CiAgICBjb25zdCBjaGFyICp2c3M9IiN2ZXJzaW9uIDEyMFxudm9pZCBtYWluKCl7Z2xfUG9zaXRpb249Z2xfVmVydGV4O31cbiI7IEdMdWludCB2c2g9cF9nbENyZWF0ZVNoYWRlcihHTF9WRVJURVhfU0hBREVSKTsgcF9nbFNoYWRlclNvdXJjZSh2c2gsMSwmdnNzLE5VTEwpOyBwX2dsQ29tcGlsZVNoYWRlcih2c2gpOwogICAgR0x1aW50IGZzaD1wX2dsQ3JlYXRlU2hhZGVyKEdMX0ZSQUdNRU5UX1NIQURFUik7IGNvbnN0IGNoYXIgKmZwdHI9ZnNfc3JjOyBwX2dsU2hhZGVyU291cmNlKGZzaCwxLCZmcHRyLE5VTEwpOyBwX2dsQ29tcGlsZVNoYWRlcihmc2gpOwogICAgR0xpbnQgb2tfc2g9MDsgcF9nbEdldFNoYWRlcml2KGZzaCxHTF9DT01QSUxFX1NUQVRVUywmb2tfc2gpOyBpZighb2tfc2gpeyBjaGFyIGxvZ2JbMTAyNF07IEdMc2l6ZWkgbGw9MDsgcF9nbEdldFNoYWRlckluZm9Mb2coZnNoLDEwMjMsJmxsLGxvZ2IpOyBsb2diW2xsXT0wOyBmcHJpbnRmKHN0ZGVyciwic2hhZGVyIGVycm9yOiAlc1xuIixsb2diKTsgfQogICAgWEZyZWUodmkpOwogICAgR0x1aW50IHByb2c9cF9nbENyZWF0ZVByb2dyYW0oKTsgcF9nbEF0dGFjaFNoYWRlcihwcm9nLHZzaCk7IHBfZ2xBdHRhY2hTaGFkZXIocHJvZyxmc2gpOyBwX2dsTGlua1Byb2dyYW0ocHJvZyk7CiAgICBHTGludCB1dD1wX2dsR2V0VW5pZm9ybUxvY2F0aW9uKHByb2csInVfdGltZSIpLHVyPXBfZ2xHZXRVbmlmb3JtTG9jYXRpb24ocHJvZywidV9yZXMiKSx1bT1wX2dsR2V0VW5pZm9ybUxvY2F0aW9uKHByb2csInVfbW91c2UiKSx1cD1wX2dsR2V0VW5pZm9ybUxvY2F0aW9uKHByb2csInVfcGFyYW1zIik7CiAgICB1aW50NjRfdCB0MD1ub3dfdXMoKSxmdDA9dDA7IGludCBmcj0wLHJ1bj0xOyBmbG9hdCBteD0zNjAsbXk9MjEwLGZvdj0xLjQ1ZixibmM9MzsgY2hhciB0aXRsZVsxMjhdOwogICAgd2hpbGUocnVuKXsKICAgICAgICB3aGlsZShYUGVuZGluZyhkcHkpKXsgWEV2ZW50IGV2OyBYTmV4dEV2ZW50KGRweSwmZXYpOwogICAgICAgICAgICBpZihldi50eXBlPT1DbGllbnRNZXNzYWdlJiYoQXRvbSlldi54Y2xpZW50LmRhdGEubFswXT09d21fZGVsKSBydW49MDsKICAgICAgICAgICAgZWxzZSBpZihldi50eXBlPT1Db25maWd1cmVOb3RpZnkpeyB3dz1ldi54Y29uZmlndXJlLndpZHRoOyB3aD1ldi54Y29uZmlndXJlLmhlaWdodDsgZ2xWaWV3cG9ydCgwLDAsd3csd2gpOyB9CiAgICAgICAgICAgIGVsc2UgaWYoZXYudHlwZT09TW90aW9uTm90aWZ5KXsgbXg9KGZsb2F0KWV2Lnhtb3Rpb24ueDsgbXk9KGZsb2F0KWV2Lnhtb3Rpb24ueTsgfQogICAgICAgICAgICBlbHNlIGlmKGV2LnR5cGU9PUtleVByZXNzKXsgS2V5U3ltIGtzPVhMb29rdXBLZXlzeW0oJmV2LnhrZXksMCk7IGlmKGtzPT1YS19Fc2NhcGUpcnVuPTA7IGVsc2UgaWYoa3M9PVhLX3Epe2Zvdi09MC4wOGY7aWYoZm92PDAuNjVmKWZvdj0wLjY1Zjt9IGVsc2UgaWYoa3M9PVhLX2Upe2Zvdis9MC4wOGY7aWYoZm92PjMuMjBmKWZvdj0zLjIwZjt9IGVsc2UgaWYoa3M9PVhLX3ope2JuYy09MTtpZihibmM8MSlibmM9MTt9IGVsc2UgaWYoa3M9PVhLX3gpe2JuYys9MTtpZihibmM+NClibmM9NDt9IGVsc2UgaWYoa3M9PVhLX3Ype3ZzPTEtdnM7aWYocF9zd2FwKXBfc3dhcChkcHksd2luLHZzKTt9IGVsc2UgaWYoa3M9PVhLXzEpcGxheV9hc3luYygyNjEuNjMsMTgwKTsgZWxzZSBpZihrcz09WEtfMilwbGF5X2FzeW5jKDMyOS42MywxODApOyBlbHNlIGlmKGtzPT1YS18zKXBsYXlfYXN5bmMoMzkyLjAwLDE4MCk7IH0KICAgICAgICB9CiAgICAgICAgZ2xDbGVhckNvbG9yKDAuMDQzZiwwLjA1NWYsMC4wNzhmLDEpOyBnbENsZWFyKEdMX0NPTE9SX0JVRkZFUl9CSVQpOwogICAgICAgIHBfZ2xVc2VQcm9ncmFtKHByb2cpOyBwX2dsVW5pZm9ybTFmKHV0LChmbG9hdCkobm93X3VzKCktdDApLzFlNmYpOyBwX2dsVW5pZm9ybTJmKHVyLChmbG9hdCl3dywoZmxvYXQpd2gpOyBwX2dsVW5pZm9ybTJmKHVtLG14LG15KTsgcF9nbFVuaWZvcm00Zih1cCxibmMsZm92LDEsMSk7CiAgICAgICAgZ2xCZWdpbihHTF9UUklBTkdMRVMpOyBnbFZlcnRleDJmKC0xLC0xKTtnbFZlcnRleDJmKDEsLTEpO2dsVmVydGV4MmYoMSwxKTtnbFZlcnRleDJmKC0xLC0xKTtnbFZlcnRleDJmKDEsMSk7Z2xWZXJ0ZXgyZigtMSwxKTsgZ2xFbmQoKTsKICAgICAgICBnbFhTd2FwQnVmZmVycyhkcHksd2luKTsgZnIrKzsgdWludDY0X3Qgbm93PW5vd191cygpOyBpZihub3ctZnQwPj0yNTAwMDBVTEwpeyBzbnByaW50Zih0aXRsZSwxMjgsIm9tcGl2ZWMgKExpbnV4KSB8ICVkIEZQUyB8IDEtMyBUb25lIHwgVlM6JWQiLChpbnQpKChmcioxMDAwMDAwVUxMKS8obm93LWZ0MCkpLHZzKTsgWFN0b3JlTmFtZShkcHksd2luLHRpdGxlKTsgZnI9MDsgZnQwPW5vdzsgfQogICAgfQogICAgZnJlZShmc19zcmMpOyBnbFhNYWtlQ3VycmVudChkcHksTm9uZSxOVUxMKTsgZ2xYRGVzdHJveUNvbnRleHQoZHB5LGN0eCk7IFhEZXN0cm95V2luZG93KGRweSx3aW4pOyBYQ2xvc2VEaXNwbGF5KGRweSk7IHJldHVybiAwOwp9Cg=="));
            Console.WriteLine("ompivec: emitted linux\\omv_linux_runner.c (v2.2.1 X11+GLX+CRC32+mmap)"); return 0;
        }
        
                if (args.Length >= 2 && args[0] == "--to-audio") { return EncodeFileToWav(args[1], args.Length >= 3 ? args[2] : Path.ChangeExtension(args[1], ".wav")); }
        if (args.Length >= 2 && args[0] == "--from-audio") { return DecodeWavToFile(args[1], args.Length >= 3 ? args[2] : Path.ChangeExtension(args[1], ".decoded.txt")); }
        if (args.Length >= 2 && args[0] == "--emulate") { return RunEmulate(File.ReadAllText(args[1]).TrimStart('\uFEFF'), Path.GetFileName(args[1])); }
        if (args.Length >= 2 && args[0] == "--inspect") { InspectBinary(args[1]); return 0; }

        if (args.Length >= 1 && (args[0] == "--serve" || args[0] == "--http" || args[0] == "--json" || args[0] == "--ws-ping")) {
            return OmvNetCli.Dispatch(args);
        }
        if (args.Length >= 2 && args[0] == "--run-omc") {
            string omcP = args[1]; byte[] d = File.ReadAllBytes(omcP);
            if (d.Length < 44 || Encoding.ASCII.GetString(d, 0, 4) != "OMCV") { Console.Error.WriteLine("Invalid .omc container"); return 1; }
            uint uShOff = BitConverter.ToUInt32(d, 24), uCompSz = BitConverter.ToUInt32(d, 28), uOrigSz = BitConverter.ToUInt32(d, 20), expectedCrc = BitConverter.ToUInt32(d, 40);
            if (uCompSz < 8 || uShOff > (uint)d.Length || uCompSz > (uint)d.Length - uShOff || uOrigSz > 64u * 1024u * 1024u) {
                Console.Error.WriteLine("Corrupt .omc header bounds"); return 1;
            }
            int shOff = (int)uShOff, compSz = (int)uCompSz, origSz = (int)uOrigSz;
            byte[] shRaw = new byte[compSz]; Array.Copy(d, shOff, shRaw, 0, compSz);
            if ((BitConverter.ToUInt32(d, 8) & 0x10) != 0) {
                string keyP = ""; for (int ai = 2; ai < args.Length - 1; ai++) if (args[ai] == "--key") keyP = args[ai + 1];
                ulong k64 = Fnv64(keyP); for (int ki = 0; ki < shRaw.Length; ki++) shRaw[ki] ^= (byte)((k64 >> ((ki & 7) * 8)) & 0xFF);
            }
            if (Encoding.ASCII.GetString(shRaw, 0, 4) != "OMLZ") { Console.Error.WriteLine("Bad key or corrupt OMLZ payload"); return 1; }
            byte[] outSh = new byte[origSz]; int si = 8, se = shRaw.Length, di = 0;
            while (si < se && di < origSz) {
                byte tag = shRaw[si++];
                if (tag == 0) continue;
                if ((tag & 0x80) == 0) { int ln = tag; for (int k = 0; k < ln && si < se && di < origSz; k++) outSh[di++] = shRaw[si++]; }
                else {
                    int ln = tag & 0x7F;
                    if (si + 2 > se) { Console.Error.WriteLine("Truncated OMLZ match"); return 1; }
                    int dist = shRaw[si] | (shRaw[si + 1] << 8); si += 2;
                    if (dist <= 0 || dist > di) { Console.Error.WriteLine("Invalid OMLZ distance"); return 1; }
                    for (int k = 0; k < ln && di < origSz; k++) { outSh[di] = outSh[di - dist]; di++; }
                }
            }
            if (expectedCrc != 0 && SoftCrc32(outSh, 0, di) != expectedCrc) { Console.Error.WriteLine("OMCV CRC32 mismatch"); return 1; }
            try { foreach (string oldD in Directory.GetDirectories(Path.GetTempPath(), "omc_run_*")) { if ((DateTime.UtcNow - Directory.GetLastWriteTimeUtc(oldD)).TotalHours > 1) try { Directory.Delete(oldD, true); } catch { } } } catch { } string tmpDir = Path.Combine(Path.GetTempPath(), "omc_run_" + Path.GetFileNameWithoutExtension(omcP) + "_" + Process.GetCurrentProcess().Id + "_" + Environment.TickCount);
            Directory.CreateDirectory(Path.Combine(tmpDir, "shaders"));
            File.WriteAllBytes(Path.Combine(tmpDir, "shaders", "omvtrace.glsl"), outSh);
            string sf = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "assets", "fonts", "smooth.bin");
            if (File.Exists(sf)) { Directory.CreateDirectory(Path.Combine(tmpDir, "assets", "fonts")); File.Copy(sf, Path.Combine(tmpDir, "assets", "fonts", "smooth.bin"), true); }
            string runnerOmv = "window(720,420,\"" + Path.GetFileName(omcP) + "\");gpu_init();gpu_vsync(0);gpu_font(1);gpu_shader(\"shaders\\\\omvtrace.glsl\");i64 run=1;i64 k=0;i64 vs=0;i64 sw=0;f64 fov=1.45;while run==1{k=key(\"Q\");if k==1{fov=fov-0.04;if fov<0.65{fov=0.65;}gpu_param(\"fov\",fov);}k=key(\"E\");if k==1{fov=fov+0.04;if fov>3.20{fov=3.20;}gpu_param(\"fov\",fov);}k=key(\"V\");if k==1{sw=1-vs;vs=sw;gpu_vsync(vs);sleep(180);}gpu_clear(0x0B0E14);omvtrace_draw();gpu_rect(0,396,720,24,0x0D1117);gpu_text(12,404,2,0x8B949E,\"Win + Linux\");gpu_text(520,404,2,0x6E7681,\"Q/E  V\");fps_hud(12,12,3,0x58A6FF);gpu_present();if win_open==0{run=0;}k=key(\"ESC\");if k==1{run=0;}}";
            string runnerExe = Path.Combine(tmpDir, "omc_app.exe");
            OmpivecCompiler rc = new OmpivecCompiler();
            File.WriteAllBytes(runnerExe, rc.CompileExe(runnerOmv, "omc_runtime.omv", NativeConfig.LoadDict()));
            System.Diagnostics.ProcessStartInfo psi = new System.Diagnostics.ProcessStartInfo(runnerExe);
            psi.WorkingDirectory = tmpDir;
            System.Diagnostics.Process.Start(psi);
            return 0;
        }
                if (args.Length >= 1 && args[0] == "--addon") {
            string adir = AddonEngine.AddonsDir(); if (!Directory.Exists(adir)) Directory.CreateDirectory(adir);
            string act = (args.Length >= 2) ? args[1].ToLowerInvariant() : "list";
            HashSet<string> en = AddonEngine.LoadEnabled();
            if (act == "list") {
                Console.WriteLine("ompivec addons (addons\\*.oma):");
                foreach (string f in Directory.GetFiles(adir, "*.oma")) {
                    string n = Path.GetFileNameWithoutExtension(f);
                    Console.WriteLine("  " + (en.Contains(n) ? "[ON]  " : "[OFF] ") + n + " (" + Path.GetFileName(f) + ")");
                }
            } else if (act == "enable" && args.Length >= 3) { en.Add(args[2]); AddonEngine.SaveEnabled(en); Console.WriteLine("ompivec: enabled addon '" + args[2] + "'"); }
            else if (act == "disable" && args.Length >= 3) { en.Remove(args[2]); AddonEngine.SaveEnabled(en); Console.WriteLine("ompivec: disabled addon '" + args[2] + "'"); }
            else if (act == "new" && args.Length >= 3) {
                string np = Path.Combine(adir, args[2] + ".oma");
                File.WriteAllText(np, "# custom addon\n@addon name = " + args[2] + "\nmacro hi(x, y) => gpu_text($x, $y, 2, 0x3FB950, \"HI\");\n", new UTF8Encoding(false));
                Console.WriteLine("ompivec: created addon " + np);
            }
            return 0;
        }
        if (args.Length > 0 && args[0] == "--native-list") {
            Dictionary<string, string> cur = NativeConfig.LoadDict(), def = NativeConfig.Defaults();
            Console.WriteLine("ompivec session natives (modules\\session_natives.cfg):");
            foreach (KeyValuePair<string, string> kv in cur) {
                string tag = (kv.Value == def[kv.Key]) ? "default" : "MODIFIED (default: " + def[kv.Key] + ")";
                Console.WriteLine("  " + kv.Key + " = " + kv.Value + "  [" + tag + "]");
            }
            return 0;
        }
        if (args.Length >= 3 && args[0] == "--native-set") {
            Dictionary<string, string> cur = NativeConfig.LoadDict(); string k = args[1].Trim().ToLowerInvariant(), v = args[2].Trim();
            if (!cur.ContainsKey(k)) { Console.Error.WriteLine("unknown native key: " + k); return 1; }
            cur[k] = v; NativeConfig.SaveDict(cur); Console.WriteLine("ompivec: session native updated: " + k + " = " + v); return 0;
        }
        if (args.Length >= 1 && args[0] == "--native-restore") {
            Dictionary<string, string> def = NativeConfig.Defaults();
            if (args.Length >= 2 && args[1].Trim().Length > 0) {
                string k = args[1].Trim().ToLowerInvariant();
                if (!def.ContainsKey(k)) { Console.Error.WriteLine("unknown native key: " + k); return 1; }
                Dictionary<string, string> cur = NativeConfig.LoadDict(); cur[k] = def[k]; NativeConfig.SaveDict(cur);
                Console.WriteLine("ompivec: restored native '" + k + "' -> " + def[k]);
            } else { NativeConfig.SaveDict(def); Console.WriteLine("ompivec: all session natives restored to defaults"); }
            return 0;
        }
        string target = "exe", forceSub = "", encPass = ""; bool explain = false, showAsm = false, doFix = false, runCc = false, noTrimIat = false, freestanding = false;
        List<string> pos = new List<string>();
        for (int i = 0; i < args.Length; i++) {
            if (args[i] == "--target" && i + 1 < args.Length) target = args[++i].ToLowerInvariant();
            else if (args[i] == "--encrypt" && i + 1 < args.Length) encPass = args[++i]; else if (args[i] == "--cc") runCc = true; else if (args[i] == "--explain") explain = true;
            else if (args[i] == "--asm") showAsm = true;
            else if (args[i] == "--fix") doFix = true;
            else if (args[i] == "--gui") forceSub = "gui";
            else if (args[i] == "--console") forceSub = "console";
            else if (args[i] == "--no-trim-iat") noTrimIat = true; else if (args[i] == "--freestanding") freestanding = true;
            else if (args[i] == "--emit-offsets") { }
            else pos.Add(args[i]);
        }
        if (args.Length >= 1 && (args[0] == "--version" || args[0] == "-v")) { Console.WriteLine("ompivec 3.0.0 - guikerion"); return 0; } if (pos.Count < 1) {
            Console.WriteLine("ompivec 3.0.0 - guikerion");
            Console.WriteLine("usage: ompivec <source.omv> [out] [--target exe|dll|linux|omc|c|cpp|rs|js|py|h]");
            Console.WriteLine("       [--gui|--console] [--no-trim-iat] [--freestanding] [--version] [--emit-offsets] [--encrypt <key>] [--cc] [--fix] [--explain] [--asm]");
            Console.WriteLine("       ompivec --serve [--port N] [--dir P] | --http <M> <URL> | --ws-ping <url> | --json <str|file>");
            Console.WriteLine("       ompivec --inspect <bin> | --emulate <omv> | --to-audio <f> | --from-audio <wav>");
            Console.WriteLine("       ompivec --addon <list|enable|disable|new> | --native-list | --native-set <k> <v> | --native-restore [k]");
            return 1;
        }
        string srcPath = pos[0], src = File.ReadAllText(srcPath).TrimStart('\uFEFF');
        if (doFix) {
            List<string> fixLog = new List<string>(); string fixedSrc = AutoFixSource(src, fixLog);
            if (fixLog.Count > 0) {
                File.Copy(srcPath, srcPath + ".bak", true); File.WriteAllText(srcPath, fixedSrc, new UTF8Encoding(false)); src = fixedSrc;
                for (int i = 0; i < fixLog.Count; i++) Console.WriteLine("ompivec --fix: " + fixLog[i]);
                Console.WriteLine("ompivec: auto-fixed " + srcPath + " (backup: " + srcPath + ".bak)");
            } else Console.WriteLine("ompivec --fix: no issues found in " + srcPath);
        }
        OmpivecCompiler c = new OmpivecCompiler(); c.forceSubsystem = forceSub; c.forceNoIatTrim = noTrimIat; c.srcDirHint = Path.GetDirectoryName(Path.GetFullPath(srcPath));
        Dictionary<string, string> natDict = NativeConfig.LoadDict();
        try {
            if (target == "dll") {
                c.srcFile = Path.GetFileName(srcPath); List<string> rL=new List<string>(),oL=new List<string>(),oL2=new List<string>(); List<int> rN=new List<int>(),oN=new List<int>(),oN2=new List<int>();
                c.PreprocessLines(src,rL,rN); c.ParseModelsAndPragmas(rL,rN,oL,oN,natDict);
                StructLayoutEngine.ParseAndStrip(oL,oN,c.structs,oL2,oN2,c.notes);
                List<string> oL3=new List<string>(); List<int> oN3=new List<int>();
                List<string> oL2b=new List<string>(); List<int> oN2b=new List<int>(); OmvV3.TransformHighLevel(oL2,oN2,c.structs,c.consts,oL2b,oN2b,c.notes); ConstEvalEngine.Process(oL2b,oN2b,c.structs,c.consts,c.constTables,oL3,oN3,c.notes);
                string outFile = (pos.Count >= 2) ? pos[1] : Path.ChangeExtension(srcPath, ".dll");
                int ec; byte[] dll = Pe64DllBuilder.Build(Path.GetFileName(outFile), oL3, c.structs, c.consts, out ec);
                File.WriteAllBytes(outFile, dll);
                Console.WriteLine("ompivec: built PE64 DLL " + outFile + " (" + dll.Length + " bytes, " + ec + " exports, Win64 ABI)"); return 0;
            }
            if (args.Length >= 1 && Array.IndexOf(args, "--emit-offsets") >= 0) {
                c.srcFile = Path.GetFileName(srcPath); List<string> rL=new List<string>(),oL=new List<string>(),oL2=new List<string>(); List<int> rN=new List<int>(),oN=new List<int>(),oN2=new List<int>();
                c.PreprocessLines(src,rL,rN); c.ParseModelsAndPragmas(rL,rN,oL,oN,natDict);
                StructLayoutEngine.ParseAndStrip(oL,oN,c.structs,oL2,oN2,c.notes);
                string jp = Path.ChangeExtension(srcPath, ".offsets.json"), hp = Path.ChangeExtension(srcPath, ".offsets.h");
                File.WriteAllText(jp, StructLayoutEngine.EmitJson(c.structs), new UTF8Encoding(false));
                File.WriteAllText(hp, StructLayoutEngine.EmitCHeader(c.structs), new UTF8Encoding(false));
                Console.WriteLine("ompivec: exported offsets -> " + jp + " + " + hp + " (" + c.structs.Count + " structs)"); return 0;
            }
            if (target == "linux" || target == "elf") {
                string outFile = (pos.Count >= 2) ? pos[1] : Path.ChangeExtension(srcPath, ".elf");
                byte[] elf = c.BuildElf64V3(src, Path.GetFileName(srcPath), freestanding); File.WriteAllBytes(outFile, elf);
                Console.WriteLine("ompivec: built Linux ELF64 " + outFile + " (" + elf.Length + " bytes, no-libc, avx2+fma3)"); return 0;
            }
            if (target == "omc") {
                string outFile = (pos.Count >= 2) ? pos[1] : Path.ChangeExtension(srcPath, ".omc");
                byte[] omc = c.BuildOmcContainer(src, Path.GetFileName(srcPath), Path.GetDirectoryName(Path.GetFullPath(srcPath)), encPass);
                File.WriteAllBytes(outFile, omc); Console.WriteLine("ompivec: packed OMCV " + (encPass.Length>0?"v3 encrypted ":"v2 ") + "" + outFile + " (" + omc.Length + " bytes, cover+OMLZ+64B tensors)"); return 0;
            }
            if (target == "h") {
                c.srcFile = Path.GetFileName(srcPath); List<string> rL=new List<string>(),oL=new List<string>(),oL2=new List<string>(); List<int> rN=new List<int>(),oN=new List<int>(),oN2=new List<int>();
                c.PreprocessLines(src,rL,rN); c.ParseModelsAndPragmas(rL,rN,oL,oN,natDict);
                StructLayoutEngine.ParseAndStrip(oL,oN,c.structs,oL2,oN2,c.notes);
                string oh = (pos.Count >= 2) ? pos[1] : Path.ChangeExtension(srcPath, ".h");
                string hdrOut = c.EmitCHeader() + (c.structs.Count > 0 ? "\n" + StructLayoutEngine.EmitCHeader(c.structs) : "");
                File.WriteAllText(oh, hdrOut, new UTF8Encoding(false)); Console.WriteLine("ompivec: exported C FFI header " + oh); return 0; }
            if (target == "cpp" || target == "rs" || target == "js") {
                c.srcFile = Path.GetFileName(srcPath); List<string> rL=new List<string>(),oL0=new List<string>(),oL1=new List<string>(),oL=new List<string>(); List<int> rN=new List<int>(),oN0=new List<int>(),oN1=new List<int>(),oN=new List<int>();
                c.PreprocessLines(src,rL,rN); c.ParseModelsAndPragmas(rL,rN,oL0,oN0,natDict);
                StructLayoutEngine.ParseAndStrip(oL0,oN0,c.structs,oL1,oN1,c.notes);
                ConstEvalEngine.Process(oL1,oN1,c.structs,c.consts,c.constTables,oL,oN,c.notes);
                string ext = "." + target; string outF = (pos.Count >= 2 && !pos[1].EndsWith(".exe")) ? pos[1] : Path.ChangeExtension(srcPath, ext);
                string code = (target=="cpp") ? c.EmitCpp17(oL) : (target=="rs") ? c.EmitRust(oL) : c.EmitJavaScript(oL);
                File.WriteAllText(outF, code, new UTF8Encoding(false)); Console.WriteLine("ompivec: generated " + outF + " (" + target + ")"); if (runCc && target == "cpp") { Process.Start("g++", "-O3 -std=c++17 \"" + outF + "\" -o \"" + Path.ChangeExtension(outF, ".exe") + "\"").WaitForExit(); } return 0; }
            if (target == "py" || target == "c") {
                c.srcFile = Path.GetFileName(srcPath);
                List<string> rL = new List<string>(), oL0 = new List<string>(), oL1 = new List<string>(), oL = new List<string>(); List<int> rN = new List<int>(), oN0 = new List<int>(), oN1 = new List<int>(), oN = new List<int>();
                c.PreprocessLines(src, rL, rN); c.ParseModelsAndPragmas(rL, rN, oL0, oN0, natDict);
                StructLayoutEngine.ParseAndStrip(oL0, oN0, c.structs, oL1, oN1, c.notes);
                ConstEvalEngine.Process(oL1, oN1, c.structs, c.consts, c.constTables, oL, oN, c.notes);
                string ext = (target == "py") ? ".py" : ".c";
                string outFile = (pos.Count >= 2 && !pos[1].EndsWith(".exe")) ? pos[1] : Path.ChangeExtension(srcPath, ext);
                File.WriteAllText(outFile, (target == "py") ? c.EmitPyTorch() : c.EmitC99(oL), new UTF8Encoding(false));
                Console.WriteLine("ompivec: transpiled " + outFile + " (" + target + ", " + c.models.Count + " model(s))");
                return 0;
            }
            string outPath = (pos.Count >= 2) ? pos[1] : Path.ChangeExtension(srcPath, ".exe");
            Stopwatch sw = Stopwatch.StartNew();
            byte[] exe = c.CompileExe(src, Path.GetFileName(srcPath), natDict);
            sw.Stop();
            if (!Console.IsOutputRedirected) Console.ForegroundColor = ConsoleColor.Yellow;
            for (int wi = 0; wi < c.warnings.Count; wi++) Console.WriteLine(c.warnings[wi]);
            if (!Console.IsOutputRedirected) Console.ResetColor();
            File.WriteAllBytes(outPath, exe);
            if (!Console.IsOutputRedirected) Console.ForegroundColor = ConsoleColor.Cyan;
            if (explain) { for (int i = 0; i < c.notes.Count; i++) Console.WriteLine(c.notes[i]); Console.WriteLine("opt[O001]: " + c.optCount + " compile-time/peephole optimizations applied (" + sw.ElapsedMilliseconds + " ms)"); }
            if (!Console.IsOutputRedirected) Console.ResetColor();
            if (showAsm) for (int i = 0; i < c.asmDump.Count; i++) Console.WriteLine(c.asmDump[i]);
            bool isGui = (forceSub == "gui") ? true : (forceSub == "console") ? false : (c.natCfg.Subsystem == "gui") ? true : (c.natCfg.Subsystem == "console") ? false : c.hasWindow;
            Console.WriteLine("ompivec: built " + outPath + " (" + exe.Length + " bytes, " + c.text.Count + " bytes text, " + (isGui ? "gui/no-cmd" : "console") + (c.usedAvx ? ", avx2+fma3" : "") + ")");
            return 0;
        } catch (Exception ex) { if (!Console.IsErrorRedirected) Console.ForegroundColor = ConsoleColor.Red; Console.Error.WriteLine(ex.ToString()); if (!Console.IsErrorRedirected) Console.ResetColor(); return 1; }
    }
}




































