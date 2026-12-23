using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

class OmvFieldDef {
    public string Name, TypeName;
    public int Count, Offset, Size, Align;
}

class OmvStructDef {
    public string Name;
    public bool Packed;
    public int ForcedAlign, Size, Align;
    public List<OmvFieldDef> Fields = new List<OmvFieldDef>();
    public OmvFieldDef FindField(string name) {
        for (int i = 0; i < Fields.Count; i++) if (Fields[i].Name == name) return Fields[i];
        return null;
    }
}

static class StructLayoutEngine {
    public static int AlignUp(int v, int a) { return (a <= 1) ? v : ((v + a - 1) & ~(a - 1)); }

    public static void BaseTypeInfo(string t, Dictionary<string, OmvStructDef> structs, out int size, out int align) {
        t = t.Trim();
        if (t == "i8" || t == "u8" || t == "bool") { size = 1; align = 1; return; }
        if (t == "i16" || t == "u16") { size = 2; align = 2; return; }
        if (t == "i32" || t == "u32" || t == "f32") { size = 4; align = 4; return; }
        if (t == "i64" || t == "u64" || t == "f64" || t == "ptr" || t.StartsWith("ptr<")) { size = 8; align = 8; return; }
        if (t == "v3") { size = 24; align = 8; return; }
        if (t == "v3x4" || t == "v3x8f") { size = 96; align = 32; return; }
        if (structs != null && structs.ContainsKey(t)) { size = structs[t].Size; align = structs[t].Align; return; }
        throw new Exception("ompivec: unknown field type '" + t + "'");
    }

    public static void ParseAndStrip(List<string> lines, List<int> nums, Dictionary<string, OmvStructDef> structs, List<string> outLines, List<int> outNums, List<string> notes) {
        bool nextPacked = false; int nextAlign = 0;
        for (int i = 0; i < lines.Count; i++) {
            string l = lines[i].Trim();
            if (l == "#[repr(C)]" || l == "@repr(C)") { nextPacked = false; continue; }
            if (l == "#[repr(packed)]" || l == "#[packed]" || l == "@packed") { nextPacked = true; continue; }
            if (l.StartsWith("#[align(") || l.StartsWith("@align(")) {
                int op = l.IndexOf('('), cp = l.IndexOf(')');
                if (op > 0 && cp > op) nextAlign = int.Parse(l.Substring(op + 1, cp - op - 1).Trim());
                continue;
            }
            if (l.StartsWith("struct ")) {
                string sName = l.Substring(7).Replace("{", "").Trim();
                OmvStructDef sd = new OmvStructDef(); sd.Name = sName; sd.Packed = nextPacked; sd.ForcedAlign = nextAlign;
                nextPacked = false; nextAlign = 0;
                int startLn = nums[i]; i++;
                int off = 0, maxAl = 1;
                while (i < lines.Count && lines[i].Trim() != "}") {
                    string fl = lines[i].Trim().TrimEnd(';');
                    if (fl.Length > 0) {
                        int co = fl.IndexOf(':');
                        if (co <= 0) throw new Exception("line " + nums[i] + ": invalid struct field '" + fl + "' (expected name: type)");
                        string fn = fl.Substring(0, co).Trim(), ft = fl.Substring(co + 1).Trim();
                        int cnt = 1;
                        int lb = ft.IndexOf('['), rb = ft.IndexOf(']');
                        if (lb > 0 && rb > lb) {
                            cnt = int.Parse(ft.Substring(lb + 1, rb - lb - 1).Trim());
                            if (cnt <= 0) throw new Exception("line " + nums[i] + ": array count must be > 0");
                            ft = ft.Substring(0, lb).Trim();
                        }
                        int sz, al; BaseTypeInfo(ft, structs, out sz, out al);
                        if (sd.Packed) al = 1;
                        off = AlignUp(off, al);
                        OmvFieldDef fd = new OmvFieldDef();
                        fd.Name = fn; fd.TypeName = ft; fd.Count = cnt; fd.Offset = off; fd.Size = sz * cnt; fd.Align = al;
                        sd.Fields.Add(fd);
                        off += fd.Size;
                        if (al > maxAl) maxAl = al;
                    }
                    i++;
                }
                if (i >= lines.Count) throw new Exception("line " + startLn + ": unclosed struct '" + sName + "'");
                if (sd.ForcedAlign > maxAl) maxAl = sd.ForcedAlign;
                sd.Align = sd.Packed ? Math.Max(1, sd.ForcedAlign) : maxAl;
                sd.Size = Math.Max(1, AlignUp(off, sd.Align));
                structs[sName] = sd;
                notes.Add("struct " + sName + ": size=" + sd.Size + "B align=" + sd.Align + "B (" + sd.Fields.Count + " fields)");
                continue;
            }
            outLines.Add(lines[i]); outNums.Add(nums[i]);
        }
    }

    public static string EmitJson(Dictionary<string, OmvStructDef> structs) {
        StringBuilder sb = new StringBuilder();
        sb.AppendLine("{");
        int si = 0;
        foreach (KeyValuePair<string, OmvStructDef> kv in structs) {
            OmvStructDef s = kv.Value;
            sb.AppendLine("  \"" + s.Name + "\": {");
            sb.AppendLine("    \"size\": " + s.Size + ", \"align\": " + s.Align + ", \"packed\": " + (s.Packed ? "true" : "false") + ",");
            sb.Append("    \"fields\": { ");
            for (int fi = 0; fi < s.Fields.Count; fi++) {
                OmvFieldDef f = s.Fields[fi];
                if (fi > 0) sb.Append(", ");
                sb.Append("\"" + f.Name + "\": { \"offset\": " + f.Offset + ", \"size\": " + f.Size + ", \"type\": \"" + f.TypeName + "\", \"count\": " + f.Count + " }");
            }
            sb.AppendLine(" }");
            sb.AppendLine(++si < structs.Count ? "  }," : "  }");
        }
        sb.AppendLine("}");
        return sb.ToString();
    }

    public static string EmitCHeader(Dictionary<string, OmvStructDef> structs) {
        StringBuilder sb = new StringBuilder();
        sb.AppendLine("#pragma once\n#include <stdint.h>\n#include <stddef.h>\n");
        foreach (KeyValuePair<string, OmvStructDef> kv in structs) {
            OmvStructDef s = kv.Value;
            if (s.Packed) sb.AppendLine("#pragma pack(push, 1)");
            sb.AppendLine("typedef struct {");
            for (int i = 0; i < s.Fields.Count; i++) {
                OmvFieldDef f = s.Fields[i];
                string ct = f.TypeName == "i8" ? "int8_t" : f.TypeName == "u8" || f.TypeName == "bool" ? "uint8_t" :
                            f.TypeName == "i16" ? "int16_t" : f.TypeName == "u16" ? "uint16_t" :
                            f.TypeName == "i32" ? "int32_t" : f.TypeName == "u32" ? "uint32_t" :
                            f.TypeName == "i64" ? "int64_t" : f.TypeName == "u64" ? "uint64_t" :
                            f.TypeName == "f32" ? "float" : f.TypeName == "f64" ? "double" :
                            (f.TypeName == "ptr" || f.TypeName.StartsWith("ptr<")) ? "void*" :
                            f.TypeName == "v3" ? "double[3]" : (f.TypeName + "_t");
                string arr = (f.Count > 1) ? ("[" + f.Count + "]") : "";
                if (ct == "double[3]") sb.AppendLine("    double " + f.Name + "[3]; /* offset " + f.Offset + " */");
                else sb.AppendLine("    " + ct + " " + f.Name + arr + "; /* offset " + f.Offset + " */");
            }
            sb.AppendLine("} " + s.Name + "_t; /* sizeof=" + s.Size + ", align=" + s.Align + " */");
            if (s.Packed) sb.AppendLine("#pragma pack(pop)");
            sb.AppendLine();
        }
        return sb.ToString();
    }

    public static string ReplaceCompileTimeIntrinsics(string s, Dictionary<string, OmvStructDef> structs, Dictionary<string, long> consts) {
        if (s.Contains("sizeof(")) s = ReplaceCall(s, "sizeof(", delegate(string arg) {
            int sz, al; BaseTypeInfo(arg.Trim(), structs, out sz, out al); return sz.ToString();
        });
        if (s.Contains("alignof(")) s = ReplaceCall(s, "alignof(", delegate(string arg) {
            int sz, al; BaseTypeInfo(arg.Trim(), structs, out sz, out al); return al.ToString();
        });
        if (s.Contains("offsetof(")) s = ReplaceCall(s, "offsetof(", delegate(string arg) {
            int cm = arg.IndexOf(','); if (cm <= 0) throw new Exception("offsetof requires (Struct, field)");
            string sn = arg.Substring(0, cm).Trim(), fn = arg.Substring(cm + 1).Trim();
            if (!structs.ContainsKey(sn)) throw new Exception("unknown struct '" + sn + "'");
            OmvFieldDef fd = structs[sn].FindField(fn);
            if (fd == null) throw new Exception("struct '" + sn + "' has no field '" + fn + "'");
            return fd.Offset.ToString();
        });
        if (consts.Count > 0 && !s.TrimStart().StartsWith("const ") && !s.TrimStart().StartsWith("const_")) {
            s = ReplaceConstTokens(s, consts);
        }
        return s;
    }

    static string ReplaceCall(string s, string pat, Func<string, string> eval) {
        int guard = 0, from = 0;
        while (guard++ < 32) {
            int st = -1; bool inQ = false;
            for (int k = 0; k < s.Length; k++) {
                if (s[k] == '"' && (k == 0 || s[k - 1] != '\\')) { inQ = !inQ; continue; }
                if (!inQ && k >= from && k + pat.Length <= s.Length && string.CompareOrdinal(s, k, pat, 0, pat.Length) == 0) { st = k; break; }
            }
            if (st < 0) break;
            if (st > 0 && (char.IsLetterOrDigit(s[st - 1]) || s[st - 1] == '_')) { from = st + pat.Length; continue; }
            int en = s.IndexOf(')', st + pat.Length); if (en < 0) break;
            string rep = eval(s.Substring(st + pat.Length, en - st - pat.Length));
            s = s.Substring(0, st) + rep + s.Substring(en + 1);
            from = st + rep.Length;
        }
        return s;
    }

    static string ReplaceConstTokens(string s, Dictionary<string, long> consts) {
        StringBuilder sb = new StringBuilder(); bool inQ = false; int i = 0;
        while (i < s.Length) {
            char c = s[i];
            if (c == '"' && (i == 0 || s[i - 1] != '\\')) { inQ = !inQ; sb.Append(c); i++; continue; }
            if (!inQ && (char.IsLetter(c) || c == '_')) {
                int st = i; while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '_')) i++;
                string tok = s.Substring(st, i - st);
                long v; sb.Append(consts.TryGetValue(tok, out v) ? v.ToString() : tok);
                continue;
            }
            sb.Append(c); i++;
        }
        return sb.ToString();
    }
}

class ConstFnDef {
    public string Name;
    public List<string> Params = new List<string>();
    public List<string> Body = new List<string>();
}

static class ConstEvalEngine {
    public static void Process(List<string> lines, List<int> nums, Dictionary<string, OmvStructDef> structs, Dictionary<string, long> consts, Dictionary<string, List<long>> tables, List<string> outLines, List<int> outNums, List<string> notes) {
        Dictionary<string, ConstFnDef> fns = new Dictionary<string, ConstFnDef>();
        for (int i = 0; i < lines.Count; i++) {
            string l = lines[i].Trim();
            if (l.StartsWith("const fn ")) {
                string hdr = l.Substring(9).Replace("{", "").Trim();
                int op = hdr.IndexOf('('), cp = hdr.LastIndexOf(')');
                ConstFnDef cf = new ConstFnDef();
                cf.Name = (op > 0 ? hdr.Substring(0, op) : hdr).Trim();
                if (op > 0 && cp > op + 1) {
                    foreach (string p in hdr.Substring(op + 1, cp - op - 1).Split(',')) {
                        string pt = p.Trim(); if (pt.Length > 0) cf.Params.Add(pt);
                    }
                }
                int depth = 1; i++;
                while (i < lines.Count && depth > 0) {
                    string bl = lines[i].Trim();
                    if (bl.EndsWith("{")) depth++;
                    if (bl == "}") { depth--; if (depth == 0) break; }
                    cf.Body.Add(bl); i++;
                }
                fns[cf.Name] = cf;
                notes.Add("const fn " + cf.Name + "(" + string.Join(", ", cf.Params.ToArray()) + ") registered");
                continue;
            }
            if (l.StartsWith("const ") && l.IndexOf('=') > 0) {
                string rest = l.Substring(6).Trim(); int eq = rest.IndexOf('=');
                string nm = rest.Substring(0, eq).Trim();
                string ex = StructLayoutEngine.ReplaceCompileTimeIntrinsics(rest.Substring(eq + 1).Trim(), structs, consts);
                long val = EvalExpr(ex, consts, fns, 0);
                consts[nm] = val;
                notes.Add("const " + nm + " = " + val);
                continue;
            }
            if (l.StartsWith("const_table ") && l.IndexOf('=') > 0) {
                string rest = l.Substring(12).Trim(); int eq = rest.IndexOf('=');
                string nm = rest.Substring(0, eq).Trim(), rhs = rest.Substring(eq + 1).Trim();
                int lb = rhs.IndexOf('['), rb = rhs.LastIndexOf(']');
                if (lb < 0 || rb <= lb) throw new Exception("line " + nums[i] + ": invalid const_table syntax");
                List<long> vals = new List<long>();
                foreach (string item in rhs.Substring(lb + 1, rb - lb - 1).Split(',')) {
                    string it = item.Trim();
                    if (it.Length > 0) vals.Add(EvalExpr(StructLayoutEngine.ReplaceCompileTimeIntrinsics(it, structs, consts), consts, fns, 0));
                }
                tables[nm] = vals;
                notes.Add("const_table " + nm + " [" + vals.Count + " entries]");
                continue;
            }
            outLines.Add(StructLayoutEngine.ReplaceCompileTimeIntrinsics(lines[i], structs, consts));
            outNums.Add(nums[i]);
        }
    }

    public static long EvalExpr(string ex, Dictionary<string, long> env, Dictionary<string, ConstFnDef> fns, int depth) {
        if (depth > 32) throw new Exception("const eval recursion depth exceeded");
        int p = 0; return ParseOr(ex.Trim(), ref p, env, fns, depth);
    }
    static void Ws(string s, ref int p) { while (p < s.Length && (s[p] == ' ' || s[p] == '\t')) p++; }
    static long ParseOr(string s, ref int p, Dictionary<string, long> env, Dictionary<string, ConstFnDef> fns, int d) {
        long v = ParseXor(s, ref p, env, fns, d);
        while (true) { Ws(s, ref p); if (p < s.Length && s[p] == '|' && (p + 1 >= s.Length || s[p + 1] != '|')) { p++; v |= ParseXor(s, ref p, env, fns, d); } else break; }
        return v;
    }
    static long ParseXor(string s, ref int p, Dictionary<string, long> env, Dictionary<string, ConstFnDef> fns, int d) {
        long v = ParseAnd(s, ref p, env, fns, d);
        while (true) { Ws(s, ref p); if (p < s.Length && s[p] == '^') { p++; v ^= ParseAnd(s, ref p, env, fns, d); } else break; }
        return v;
    }
    static long ParseAnd(string s, ref int p, Dictionary<string, long> env, Dictionary<string, ConstFnDef> fns, int d) {
        long v = ParseShift(s, ref p, env, fns, d);
        while (true) { Ws(s, ref p); if (p < s.Length && s[p] == '&' && (p + 1 >= s.Length || s[p + 1] != '&')) { p++; v &= ParseShift(s, ref p, env, fns, d); } else break; }
        return v;
    }
    static long ParseShift(string s, ref int p, Dictionary<string, long> env, Dictionary<string, ConstFnDef> fns, int d) {
        long v = ParseAdd(s, ref p, env, fns, d);
        while (true) {
            Ws(s, ref p);
            if (p + 1 < s.Length && s[p] == '<' && s[p + 1] == '<') { p += 2; v <<= (int)ParseAdd(s, ref p, env, fns, d); }
            else if (p + 1 < s.Length && s[p] == '>' && s[p + 1] == '>') { p += 2; v >>= (int)ParseAdd(s, ref p, env, fns, d); }
            else break;
        }
        return v;
    }
    static long ParseAdd(string s, ref int p, Dictionary<string, long> env, Dictionary<string, ConstFnDef> fns, int d) {
        long v = ParseMul(s, ref p, env, fns, d);
        while (true) {
            Ws(s, ref p);
            if (p < s.Length && s[p] == '+') { p++; v += ParseMul(s, ref p, env, fns, d); }
            else if (p < s.Length && s[p] == '-') { p++; v -= ParseMul(s, ref p, env, fns, d); }
            else break;
        }
        return v;
    }
    static long ParseMul(string s, ref int p, Dictionary<string, long> env, Dictionary<string, ConstFnDef> fns, int d) {
        long v = ParseAtom(s, ref p, env, fns, d);
        while (true) {
            Ws(s, ref p);
            if (p < s.Length && s[p] == '*') { p++; v *= ParseAtom(s, ref p, env, fns, d); }
            else if (p < s.Length && s[p] == '/') { p++; long r = ParseAtom(s, ref p, env, fns, d); v = (r != 0) ? v / r : 0; }
            else if (p < s.Length && s[p] == '%') { p++; long r = ParseAtom(s, ref p, env, fns, d); v = (r != 0) ? v % r : 0; }
            else break;
        }
        return v;
    }
    static long ParseAtom(string s, ref int p, Dictionary<string, long> env, Dictionary<string, ConstFnDef> fns, int d) {
        Ws(s, ref p);
        if (p < s.Length && s[p] == '-') { p++; return -ParseAtom(s, ref p, env, fns, d); }
        if (p < s.Length && s[p] == '~') { p++; return ~ParseAtom(s, ref p, env, fns, d); }
        if (p < s.Length && s[p] == '(') { p++; long v = ParseOr(s, ref p, env, fns, d); Ws(s, ref p); if (p < s.Length && s[p] == ')') p++; return v; }
        int st = p;
        while (p < s.Length && (char.IsLetterOrDigit(s[p]) || s[p] == '_')) p++;
        string tok = s.Substring(st, p - st);
        Ws(s, ref p);
        if (p < s.Length && s[p] == '(' && fns.ContainsKey(tok)) {
            p++; List<long> args = new List<long>();
            Ws(s, ref p);
            if (p < s.Length && s[p] != ')') {
                while (true) {
                    args.Add(ParseOr(s, ref p, env, fns, d));
                    Ws(s, ref p); if (p < s.Length && s[p] == ',') { p++; continue; } break;
                }
            }
            if (p < s.Length && s[p] == ')') p++;
            return ExecConstFn(fns[tok], args, env, fns, d + 1);
        }
        if (env.ContainsKey(tok)) return env[tok];
        if (tok.StartsWith("0x") || tok.StartsWith("0X")) return Convert.ToInt64(tok.Substring(2), 16);
        long lit; if (long.TryParse(tok, out lit)) return lit;
        throw new Exception("const eval: invalid token '" + tok + "'");
    }
    static bool EvalCond(string cd, Dictionary<string, long> env, Dictionary<string, ConstFnDef> fns, int d) {
        if (cd.Contains("||")) { foreach (string part in cd.Split(new string[] { "||" }, StringSplitOptions.RemoveEmptyEntries)) if (EvalCond(part.Trim(), env, fns, d)) return true; return false; }
        if (cd.Contains("&&")) { foreach (string part in cd.Split(new string[] { "&&" }, StringSplitOptions.RemoveEmptyEntries)) if (!EvalCond(part.Trim(), env, fns, d)) return false; return true; }
        string op; int ix = OmpivecCompiler.FindCmpOp(cd, out op);
        if (ix > 0) {
            long a = EvalExpr(cd.Substring(0, ix), env, fns, d), b = EvalExpr(cd.Substring(ix + op.Length), env, fns, d);
            return op == ">=" ? a >= b : op == "<=" ? a <= b : op == "==" ? a == b : op == "!=" ? a != b : op == ">" ? a > b : a < b;
        }
        return EvalExpr(cd, env, fns, d) != 0;
    }
    static long ExecConstFn(ConstFnDef fn, List<long> args, Dictionary<string, long> outer, Dictionary<string, ConstFnDef> fns, int d) {
        Dictionary<string, long> loc = new Dictionary<string, long>(outer);
        for (int i = 0; i < fn.Params.Count && i < args.Count; i++) loc[fn.Params[i]] = args[i];
        int pc = 0, steps = 0;
        Stack<int> blkKind = new Stack<int>(), loopPc = new Stack<int>();
        while (pc < fn.Body.Count && steps++ < 100000) {
            string l = OmpivecCompiler.DesugarStmt(fn.Body[pc].Trim().TrimEnd(';'));
            if (l.Length == 0 || l.StartsWith("//")) { pc++; continue; }
            if (l.StartsWith("return ")) return EvalExpr(l.Substring(7), loc, fns, d);
            if (l == "}") {
                if (blkKind.Count > 0) {
                    int k = blkKind.Pop();
                    if (k == 1 && loopPc.Count > 0) { pc = loopPc.Pop(); continue; }
                    if (k == 0 && pc + 1 < fn.Body.Count && fn.Body[pc + 1].Trim().StartsWith("else") && fn.Body[pc + 1].Trim().EndsWith("{")) {
                        pc++; int dp = 1; while (dp > 0 && ++pc < fn.Body.Count) { if (fn.Body[pc].Contains("{")) dp++; if (fn.Body[pc].Contains("}")) dp--; }
                    }
                }
                pc++; continue;
            }
            if (l.StartsWith("else") && l.EndsWith("{")) { blkKind.Push(2); pc++; continue; }
            if (l.StartsWith("while ")) {
                bool ok = EvalCond(l.Substring(6).Replace("{", "").Trim(), loc, fns, d);
                if (ok) { blkKind.Push(1); loopPc.Push(pc); pc++; continue; }
                int dp = (l.Contains("{") && !l.Contains("}")) ? 1 : 0;
                while (dp > 0 && ++pc < fn.Body.Count) { if (fn.Body[pc].Contains("{")) dp++; if (fn.Body[pc].Contains("}")) dp--; }
                pc++; continue;
            }
            if (l.StartsWith("if ")) {
                int rb = l.IndexOf('{'), cb = l.LastIndexOf('}');
                string condTxt = (rb > 0 ? l.Substring(3, rb - 3) : l.Substring(3)).Trim();
                bool ok = EvalCond(condTxt, loc, fns, d);
                if (ok) {
                    if (rb > 0 && cb > rb) {
                        string inl = l.Substring(rb + 1, cb - rb - 1).Trim().TrimEnd(';');
                        if (inl.StartsWith("return ")) return EvalExpr(inl.Substring(7), loc, fns, d);
                        int eqi = inl.IndexOf('='); if (eqi > 0) loc[inl.Substring(0, eqi).Trim()] = EvalExpr(inl.Substring(eqi + 1), loc, fns, d);
                    } else if (rb > 0) blkKind.Push(0);
                    pc++; continue;
                }
                int dp = (rb > 0 && cb <= rb) ? 1 : 0;
                while (dp > 0 && ++pc < fn.Body.Count) { if (fn.Body[pc].Contains("{")) dp++; if (fn.Body[pc].Contains("}")) dp--; }
                pc++; continue;
            }
            if (l.StartsWith("i64 ")) l = l.Substring(4).Trim();
            int eq = l.IndexOf('=');
            if (eq > 0 && !l.Contains("==")) loc[l.Substring(0, eq).Trim()] = EvalExpr(l.Substring(eq + 1), loc, fns, d);
            pc++;
        }
        return 0;
    }
}

static class InlineAsmX64 {
    static int RegId(string s) {
        s = s.Trim().ToLowerInvariant();
        if (s == "rax" || s == "eax") return 0; if (s == "rcx" || s == "ecx" || s == "cl") return 1;
        if (s == "rdx" || s == "edx") return 2; if (s == "rbx" || s == "ebx") return 3;
        if (s == "rsp" || s == "esp") return 4; if (s == "rbp" || s == "ebp") return 5;
        if (s == "rsi" || s == "esi") return 6; if (s == "rdi" || s == "edi") return 7;
        if (s == "r8"  || s == "r8d") return 8; if (s == "r9"  || s == "r9d") return 9;
        if (s == "r10" || s == "r10d") return 10; if (s == "r11" || s == "r11d") return 11;
        if (s == "r12" || s == "r12d") return 12; if (s == "r13" || s == "r13d") return 13;
        if (s == "r14" || s == "r14d") return 14; if (s == "r15" || s == "r15d") return 15;
        return -1;
    }
    static byte Rex(bool w, bool r, bool x, bool b) { return (byte)(0x40 | (w ? 8 : 0) | (r ? 4 : 0) | (x ? 2 : 0) | (b ? 1 : 0)); }
    static long ParseImm(string s) {
        s = s.Trim();
        if (s.StartsWith("0x") || s.StartsWith("0X")) return Convert.ToInt64(s.Substring(2), 16);
        return long.Parse(s);
    }

    public static void Assemble(List<string> insns, List<byte> text, int textRva, Dictionary<string, int> varRvas, Action<int, string> logAsm) {
        Dictionary<string, int> labels = new Dictionary<string, int>();
        Dictionary<string, List<int>> patches = new Dictionary<string, List<int>>();
        Action<int, int> patch32 = delegate(int p, int t) { byte[] rb = BitConverter.GetBytes(t - (p + 4)); for (int k = 0; k < 4; k++) text[p + k] = rb[k]; };
        Action<int> rip = delegate(int rva) { text.AddRange(BitConverter.GetBytes(rva - (textRva + text.Count + 4))); };

        foreach (string raw in insns) {
            string l = raw.Trim().TrimEnd(';');
            int cmt = l.IndexOf(';'); if (cmt >= 0) l = l.Substring(0, cmt).Trim();
            if (l.Length == 0 || l.StartsWith("//")) continue;
            if (l.EndsWith(":")) {
                string ln = l.Substring(0, l.Length - 1).Trim();
                labels[ln] = text.Count;
                if (patches.ContainsKey(ln)) { foreach (int pp in patches[ln]) patch32(pp, text.Count); patches.Remove(ln); }
                continue;
            }
            int stOff = text.Count;
            int sp = l.IndexOf(' ');
            string mn = (sp > 0 ? l.Substring(0, sp) : l).Trim().ToLowerInvariant();
            string argsStr = (sp > 0 ? l.Substring(sp + 1).Trim() : "");
            string[] ops = argsStr.Length > 0 ? argsStr.Split(',') : new string[0];
            for (int k = 0; k < ops.Length; k++) ops[k] = ops[k].Trim();

            if (mn == "nop") text.Add(0x90);
            else if (mn == "int3") text.Add(0xCC);
            else if (mn == "ret") text.Add(0xC3);
            else if (mn == "hlt") text.Add(0xF4);
            else if (mn == "clc") text.Add(0xF8);
            else if (mn == "stc") text.Add(0xF9);
            else if (mn == "cld") text.Add(0xFC);
            else if (mn == "std") text.Add(0xFD);
            else if (mn == "cqo") text.AddRange(new byte[] { 0x48, 0x99 });
            else if (mn == "rdtsc") text.AddRange(new byte[] { 0x0F, 0x31 });
            else if (mn == "cpuid") text.AddRange(new byte[] { 0x0F, 0xA2 });
            else if (mn == "pause") text.AddRange(new byte[] { 0xF3, 0x90 });
            else if (mn == "syscall") text.AddRange(new byte[] { 0x0F, 0x05 });
            else if (mn == "lfence") text.AddRange(new byte[] { 0x0F, 0xAE, 0xE8 });
            else if (mn == "sfence") text.AddRange(new byte[] { 0x0F, 0xAE, 0xF8 });
            else if (mn == "mfence") text.AddRange(new byte[] { 0x0F, 0xAE, 0xF0 });
            else if (mn == "db") { foreach (string b in ops) text.Add((byte)ParseImm(b)); }
            else if (mn == "push") { int r = RegId(ops[0]); if (r >= 8) text.Add(0x41); text.Add((byte)(0x50 + (r & 7))); }
            else if (mn == "pop")  { int r = RegId(ops[0]); if (r >= 8) text.Add(0x41); text.Add((byte)(0x58 + (r & 7))); }
            else if (mn == "bswap") { int r = RegId(ops[0]); text.Add(Rex(true, false, false, r >= 8)); text.Add(0x0F); text.Add((byte)(0xC8 + (r & 7))); }
            else if (mn == "inc" || mn == "dec" || mn == "not" || mn == "neg") {
                int r = RegId(ops[0]); int ext = mn == "inc" ? 0 : mn == "dec" ? 1 : mn == "not" ? 2 : 3;
                text.Add(Rex(true, false, false, r >= 8)); text.Add((byte)(ext <= 1 ? 0xFF : 0xF7)); text.Add((byte)(0xC0 | (ext << 3) | (r & 7)));
            }
            else if (mn == "lea" && ops.Length == 2) {
                int rd = RegId(ops[0]); string vn = ops[1].Trim('[', ']').Trim();
                if (!varRvas.ContainsKey(vn)) throw new Exception("asm lea: unknown var '" + vn + "'");
                text.Add(Rex(true, rd >= 8, false, false)); text.Add(0x8D); text.Add((byte)(0x05 | ((rd & 7) << 3))); rip(varRvas[vn]);
            }
            else if (mn == "mov" && ops.Length == 2) {
                int rd = RegId(ops[0]), rs = RegId(ops[1]);
                if (ops[0].StartsWith("[") && ops[0].EndsWith("]") && rs >= 0) {
                    string inner = ops[0].Substring(1, ops[0].Length - 2).Trim(); int rb = RegId(inner);
                    int opPM = Math.Max(inner.IndexOf('+'), inner.IndexOf('-'));
                    if (opPM > 0 && RegId(inner.Substring(0, opPM).Trim()) >= 0) {
                        int rb2 = RegId(inner.Substring(0, opPM).Trim());
                        int disp = (int)ParseImm(inner.Substring(opPM + 1).Trim()) * (inner[opPM] == '-' ? -1 : 1);
                        text.Add(Rex(true, rs >= 8, false, rb2 >= 8)); text.Add(0x89);
                        text.Add((byte)(0x80 | ((rs & 7) << 3) | (rb2 & 7)));
                        if ((rb2 & 7) == 4) text.Add(0x24);
                        text.AddRange(BitConverter.GetBytes(disp));
                    } else if (rb >= 0) {
                        text.Add(Rex(true, rs >= 8, false, rb >= 8)); text.Add(0x89);
                        if ((rb & 7) == 5) { text.Add((byte)(0x40 | ((rs & 7) << 3) | 5)); text.Add(0); }
                        else if ((rb & 7) == 4) { text.Add((byte)(((rs & 7) << 3) | 4)); text.Add(0x24); }
                        else text.Add((byte)(((rs & 7) << 3) | (rb & 7)));
                    } else if (varRvas.ContainsKey(inner)) {
                        text.Add(Rex(true, rs >= 8, false, false)); text.Add(0x89); text.Add((byte)(0x05 | ((rs & 7) << 3))); rip(varRvas[inner]);
                    } else throw new Exception("asm mov: unknown target '" + ops[0] + "'");
                } else if (ops[1].StartsWith("[") && ops[1].EndsWith("]") && rd >= 0) {
                    string inner = ops[1].Substring(1, ops[1].Length - 2).Trim(); int rb = RegId(inner);
                    int opPM = Math.Max(inner.IndexOf('+'), inner.IndexOf('-'));
                    if (opPM > 0 && RegId(inner.Substring(0, opPM).Trim()) >= 0) {
                        int rb2 = RegId(inner.Substring(0, opPM).Trim());
                        int disp = (int)ParseImm(inner.Substring(opPM + 1).Trim()) * (inner[opPM] == '-' ? -1 : 1);
                        text.Add(Rex(true, rd >= 8, false, rb2 >= 8)); text.Add(0x8B);
                        text.Add((byte)(0x80 | ((rd & 7) << 3) | (rb2 & 7)));
                        if ((rb2 & 7) == 4) text.Add(0x24);
                        text.AddRange(BitConverter.GetBytes(disp));
                    } else if (rb >= 0) {
                        text.Add(Rex(true, rd >= 8, false, rb >= 8)); text.Add(0x8B);
                        if ((rb & 7) == 5) { text.Add((byte)(0x40 | ((rd & 7) << 3) | 5)); text.Add(0); }
                        else if ((rb & 7) == 4) { text.Add((byte)(((rd & 7) << 3) | 4)); text.Add(0x24); }
                        else text.Add((byte)(((rd & 7) << 3) | (rb & 7)));
                    } else if (varRvas.ContainsKey(inner)) {
                        text.Add(Rex(true, rd >= 8, false, false)); text.Add(0x8B); text.Add((byte)(0x05 | ((rd & 7) << 3))); rip(varRvas[inner]);
                    } else throw new Exception("asm mov: unknown source '" + ops[1] + "'");
                } else if (rd >= 0 && rs >= 0) {
                    text.Add(Rex(true, rs >= 8, false, rd >= 8)); text.Add(0x89); text.Add((byte)(0xC0 | ((rs & 7) << 3) | (rd & 7)));
                } else if (rd >= 0 && varRvas.ContainsKey(ops[1])) {
                    text.Add(Rex(true, rd >= 8, false, false)); text.Add(0x8B); text.Add((byte)(0x05 | ((rd & 7) << 3))); rip(varRvas[ops[1]]);
                } else if (rs >= 0 && varRvas.ContainsKey(ops[0])) {
                    text.Add(Rex(true, rs >= 8, false, false)); text.Add(0x89); text.Add((byte)(0x05 | ((rs & 7) << 3))); rip(varRvas[ops[0]]);
                } else if (rd >= 0) {
                    long imm = ParseImm(ops[1]);
                    if (imm == 0) { if (rd >= 8) text.Add(0x45); text.Add(0x31); text.Add((byte)(0xC0 | ((rd & 7) << 3) | (rd & 7))); }
                    else if (imm > 0 && imm <= 0xFFFFFFFFL) { if (rd >= 8) text.Add(0x41); text.Add((byte)(0xB8 + (rd & 7))); text.AddRange(BitConverter.GetBytes((uint)imm)); }
                    else { text.Add(Rex(true, false, false, rd >= 8)); text.Add((byte)(0xB8 + (rd & 7))); text.AddRange(BitConverter.GetBytes((ulong)imm)); }
                } else throw new Exception("asm: invalid mov '" + l + "'");
            }
            else if ((mn == "add" || mn == "sub" || mn == "xor" || mn == "and" || mn == "or" || mn == "cmp") && ops.Length == 2) {
                int rd = RegId(ops[0]), rs = RegId(ops[1]);
                byte opR = mn == "add" ? (byte)0x01 : mn == "or" ? (byte)0x09 : mn == "and" ? (byte)0x21 : mn == "sub" ? (byte)0x29 : mn == "xor" ? (byte)0x31 : (byte)0x39;
                int ext = mn == "add" ? 0 : mn == "or" ? 1 : mn == "and" ? 4 : mn == "sub" ? 5 : mn == "xor" ? 6 : 7;
                if (rd >= 0 && rs >= 0) {
                    text.Add(Rex(true, rs >= 8, false, rd >= 8)); text.Add(opR); text.Add((byte)(0xC0 | ((rs & 7) << 3) | (rd & 7)));
                } else if (rd >= 0) {
                    long imm = ParseImm(ops[1]);
                    text.Add(Rex(true, false, false, rd >= 8));
                    if (imm >= -128 && imm <= 127) { text.Add(0x83); text.Add((byte)(0xC0 | (ext << 3) | (rd & 7))); text.Add((byte)(sbyte)imm); }
                    else { text.Add(0x81); text.Add((byte)(0xC0 | (ext << 3) | (rd & 7))); text.AddRange(BitConverter.GetBytes((int)imm)); }
                } else throw new Exception("asm: invalid alu '" + l + "'");
            }
            else if (mn == "test" && ops.Length == 2) {
                int rd = RegId(ops[0]), rs = RegId(ops[1]);
                text.Add(Rex(true, rs >= 8, false, rd >= 8)); text.Add(0x85); text.Add((byte)(0xC0 | ((rs & 7) << 3) | (rd & 7)));
            }
            else if (mn == "imul" && ops.Length == 2) {
                int rd = RegId(ops[0]), rs = RegId(ops[1]);
                text.Add(Rex(true, rd >= 8, false, rs >= 8)); text.Add(0x0F); text.Add(0xAF); text.Add((byte)(0xC0 | ((rd & 7) << 3) | (rs & 7)));
            }
            else if ((mn == "shl" || mn == "shr" || mn == "sar") && ops.Length == 2) {
                int rd = RegId(ops[0]); int ext = mn == "shl" ? 4 : mn == "shr" ? 5 : 7;
                text.Add(Rex(true, false, false, rd >= 8));
                if (ops[1].ToLowerInvariant() == "cl") { text.Add(0xD3); text.Add((byte)(0xC0 | (ext << 3) | (rd & 7))); }
                else { text.Add(0xC1); text.Add((byte)(0xC0 | (ext << 3) | (rd & 7))); text.Add((byte)ParseImm(ops[1])); }
            }
            else if (mn == "call" && ops.Length == 1 && RegId(ops[0]) >= 0) {
                int r = RegId(ops[0]); if (r >= 8) text.Add(0x41); text.AddRange(new byte[] { 0xFF, (byte)(0xD0 + (r & 7)) });
            } else if (mn == "jmp" && ops.Length == 1 && RegId(ops[0]) >= 0) {
                int r = RegId(ops[0]); if (r >= 8) text.Add(0x41); text.AddRange(new byte[] { 0xFF, (byte)(0xE0 + (r & 7)) });
            } else if (mn == "jmp" || mn == "je" || mn == "jne" || mn == "jz" || mn == "jnz" || mn == "jl" || mn == "jge" || mn == "jle" || mn == "jg" || mn == "jb" || mn == "jae" || mn == "jbe" || mn == "ja") {
                if (mn == "jmp") text.Add(0xE9);
                else {
                    byte cc = (mn=="je"||mn=="jz")?(byte)0x84:(mn=="jne"||mn=="jnz")?(byte)0x85:mn=="jl"?(byte)0x8C:mn=="jge"?(byte)0x8D:mn=="jle"?(byte)0x8E:mn=="jg"?(byte)0x8F:mn=="jb"?(byte)0x82:mn=="jae"?(byte)0x83:mn=="jbe"?(byte)0x86:(byte)0x87;
                    text.Add(0x0F); text.Add(cc);
                }
                string tgt = ops[0];
                if (labels.ContainsKey(tgt)) text.AddRange(BitConverter.GetBytes(labels[tgt] - (text.Count + 4)));
                else { if (!patches.ContainsKey(tgt)) patches[tgt] = new List<int>(); patches[tgt].Add(text.Count); text.AddRange(BitConverter.GetBytes(0)); }
            }
            else throw new Exception("asm: unsupported instruction '" + l + "'");
            if (logAsm != null) logAsm(stOff, "asm: " + l);
        }
        if (patches.Count > 0) { foreach (string k in patches.Keys) throw new Exception("asm: undefined label '" + k + "'"); }
    }
}

static class Pe64DllBuilder {
    class ExportFn {
        public string Name;
        public List<string> Params = new List<string>();
        public List<string> Body = new List<string>();
        public int EntryOff;
    }

    public static byte[] Build(string dllName, List<string> lines, Dictionary<string, OmvStructDef> structs, Dictionary<string, long> consts, out int exportCount) {
        List<ExportFn> exports = new List<ExportFn>();
        for (int i = 0; i < lines.Count; i++) {
            string l = lines[i].Trim();
            if (l.StartsWith("export fn ") || l.StartsWith("fn ")) {
                string rest = l.StartsWith("export fn ") ? l.Substring(10) : l.Substring(3);
                string hdr = rest.Replace("{", "").Trim();
                int op = hdr.IndexOf('('), cp = hdr.LastIndexOf(')');
                ExportFn ef = new ExportFn();
                ef.Name = (op > 0 ? hdr.Substring(0, op) : hdr).Trim();
                if (op > 0 && cp > op + 1) {
                    foreach (string p in hdr.Substring(op + 1, cp - op - 1).Split(',')) {
                        string pt = p.Trim(); if (pt.Length > 0) ef.Params.Add(pt);
                    }
                }
                int depth = 1; i++;
                while (i < lines.Count && depth > 0) {
                    string bl = lines[i].Trim();
                    if (bl.EndsWith("{")) depth++;
                    if (bl == "}") { depth--; if (depth == 0) break; }
                    ef.Body.Add(bl); i++;
                }
                exports.Add(ef);
            }
        }
        if (exports.Count == 0) throw new Exception("dll target requires at least one 'export fn name(...) { ... }'");
        exports.Sort(delegate(ExportFn a, ExportFn b) { return string.CompareOrdinal(a.Name, b.Name); });
        for (int i = 1; i < exports.Count; i++) if (exports[i].Name == exports[i - 1].Name) throw new Exception("duplicate export fn '" + exports[i].Name + "'");
        exportCount = exports.Count;

        const int TEXT_RVA = 0x1000, TEXT_SZ = 0x4000, EDATA_RVA = 0x5000, EDATA_SZ = 0x1000, DATA_RVA = 0x6000, DATA_SZ = 0x1000;
        List<byte> text = new List<byte>();
        // DllMain(hinst, reason, reserved) => return TRUE
        text.AddRange(new byte[] { 0xB8, 1, 0, 0, 0, 0xC3 });

        for (int ei = 0; ei < exports.Count; ei++) {
            while ((text.Count & 15) != 0) text.Add(0x90);
            ExportFn ef = exports[ei]; ef.EntryOff = text.Count;
            CompileDllFunc(ef, text, TEXT_RVA, structs, consts);
        }

        // Build .edata Export Directory (sorted lexicographically!)
        byte[] edata = new byte[EDATA_SZ];
        int n = exports.Count;
        int eatOff = 40, namePtrOff = eatOff + n * 4, ordOff = namePtrOff + n * 4, strOff = (ordOff + n * 2 + 3) & ~3;
        byte[] dllNb = Encoding.ASCII.GetBytes(dllName + "\0");
        int dllNameRva = EDATA_RVA + strOff;
        Array.Copy(dllNb, 0, edata, strOff, dllNb.Length); strOff += dllNb.Length;
        for (int i = 0; i < n; i++) {
            BitConverter.GetBytes((uint)(TEXT_RVA + exports[i].EntryOff)).CopyTo(edata, eatOff + i * 4);
            BitConverter.GetBytes((uint)(EDATA_RVA + strOff)).CopyTo(edata, namePtrOff + i * 4);
            BitConverter.GetBytes((ushort)i).CopyTo(edata, ordOff + i * 2);
            byte[] nb = Encoding.ASCII.GetBytes(exports[i].Name + "\0");
            if (strOff + nb.Length > EDATA_SZ) throw new Exception("dll .edata overflow"); Array.Copy(nb, 0, edata, strOff, nb.Length); strOff += nb.Length;
        }
        BitConverter.GetBytes((uint)dllNameRva).CopyTo(edata, 0x0C);
        BitConverter.GetBytes((uint)1).CopyTo(edata, 0x10);
        BitConverter.GetBytes((uint)n).CopyTo(edata, 0x14);
        BitConverter.GetBytes((uint)n).CopyTo(edata, 0x18);
        BitConverter.GetBytes((uint)(EDATA_RVA + eatOff)).CopyTo(edata, 0x1C);
        BitConverter.GetBytes((uint)(EDATA_RVA + namePtrOff)).CopyTo(edata, 0x20);
        BitConverter.GetBytes((uint)(EDATA_RVA + ordOff)).CopyTo(edata, 0x24);

        byte[] exe = new byte[0x6400];
        exe[0] = (byte)'M'; exe[1] = (byte)'Z'; BitConverter.GetBytes((uint)0x40).CopyTo(exe, 0x3C);
        exe[0x40] = (byte)'P'; exe[0x41] = (byte)'E';
        BitConverter.GetBytes((ushort)0x8664).CopyTo(exe, 0x44); BitConverter.GetBytes((ushort)3).CopyTo(exe, 0x46);
        BitConverter.GetBytes((ushort)0xF0).CopyTo(exe, 0x54); BitConverter.GetBytes((ushort)0x2022).CopyTo(exe, 0x56);
        BitConverter.GetBytes((ushort)0x020B).CopyTo(exe, 0x58); exe[0x5A] = 11;
        BitConverter.GetBytes((uint)TEXT_SZ).CopyTo(exe, 0x5C); BitConverter.GetBytes((uint)(EDATA_SZ + DATA_SZ)).CopyTo(exe, 0x60);
        BitConverter.GetBytes((uint)TEXT_RVA).CopyTo(exe, 0x68); BitConverter.GetBytes((uint)TEXT_RVA).CopyTo(exe, 0x6C);
        BitConverter.GetBytes((ulong)0x180000000UL).CopyTo(exe, 0x70);
        BitConverter.GetBytes((uint)0x1000).CopyTo(exe, 0x78); BitConverter.GetBytes((uint)0x200).CopyTo(exe, 0x7C);
        BitConverter.GetBytes((ushort)6).CopyTo(exe, 0x80); BitConverter.GetBytes((ushort)6).CopyTo(exe, 0x88);
        BitConverter.GetBytes((uint)0x7000).CopyTo(exe, 0x90); BitConverter.GetBytes((uint)0x400).CopyTo(exe, 0x94);
        BitConverter.GetBytes((ushort)2).CopyTo(exe, 0x9C); BitConverter.GetBytes((ushort)0x0160).CopyTo(exe, 0x9E);
        BitConverter.GetBytes((ulong)0x100000UL).CopyTo(exe, 0xA0); BitConverter.GetBytes((ulong)0x1000UL).CopyTo(exe, 0xA8);
        BitConverter.GetBytes((ulong)0x100000UL).CopyTo(exe, 0xB0); BitConverter.GetBytes((ulong)0x1000UL).CopyTo(exe, 0xB8);
        BitConverter.GetBytes((uint)16).CopyTo(exe, 0xC4);
        BitConverter.GetBytes((uint)EDATA_RVA).CopyTo(exe, 0xC8); BitConverter.GetBytes((uint)strOff).CopyTo(exe, 0xCC);
        WriteSec(exe, 0x148, ".text",  TEXT_SZ,  TEXT_RVA,  TEXT_SZ,  0x400,  0x60000020);
        WriteSec(exe, 0x170, ".edata", EDATA_SZ, EDATA_RVA, EDATA_SZ, 0x4400, 0x40000040);
        WriteSec(exe, 0x198, ".data",  DATA_SZ,  DATA_RVA,  DATA_SZ,  0x5400, 0xC0000040);
        byte[] tb = text.ToArray(); if (tb.Length > TEXT_SZ) throw new Exception("dll .text overflow");
        Array.Copy(tb, 0, exe, 0x400, tb.Length);
        Array.Copy(edata, 0, exe, 0x4400, edata.Length);
        return exe;
    }

    static void WriteSec(byte[] b, int o, string nm, uint vs, uint va, uint rs, uint rp, uint ch) {
        byte[] nb = Encoding.ASCII.GetBytes(nm); Array.Copy(nb, 0, b, o, nb.Length);
        BitConverter.GetBytes(vs).CopyTo(b, o + 8); BitConverter.GetBytes(va).CopyTo(b, o + 12);
        BitConverter.GetBytes(rs).CopyTo(b, o + 16); BitConverter.GetBytes(rp).CopyTo(b, o + 20);
        BitConverter.GetBytes(ch).CopyTo(b, o + 36);
    }

    static void CompileDllFunc(ExportFn ef, List<byte> text, int textRva, Dictionary<string, OmvStructDef> structs, Dictionary<string, long> consts) {
        // Win64 ABI thread-safe stack locals (max 16 locals, 128B frame)
        Dictionary<string, int> loc = new Dictionary<string, int>(); int nextOff = 0x20;
        text.AddRange(new byte[] { 0x55, 0x48, 0x89, 0xE5, 0x48, 0x81, 0xEC }); text.AddRange(BitConverter.GetBytes(160));
        int[] argRegs = new int[] { 1, 2, 8, 9 }; // rcx, rdx, r8, r9
        for (int pi = 0; pi < ef.Params.Count && pi < 6; pi++) {
            loc[ef.Params[pi]] = nextOff;
            if (pi < 4) {
                text.Add((byte)(argRegs[pi] >= 8 ? 0x4C : 0x48)); text.Add(0x89);
                text.Add((byte)(0x45 | ((argRegs[pi] & 7) << 3))); text.Add((byte)(256 - nextOff));
            } else {
                text.AddRange(new byte[] { 0x48, 0x8B, 0x45, (byte)(0x30 + (pi - 4) * 8), 0x48, 0x89, 0x45, (byte)(256 - nextOff) });
            }
            nextOff += 8;
        }
        Action<string> emitStore = delegate(string vn) {
            if (!loc.ContainsKey(vn)) { if (nextOff > 128) throw new Exception("dll fn too many locals (max 12)"); loc[vn] = nextOff; nextOff += 8; }
            text.AddRange(new byte[] { 0x48, 0x89, 0x45, (byte)(256 - loc[vn]) });
        };
        Action<int, int> patch32 = delegate(int p, int t) { byte[] rb = BitConverter.GetBytes(t - (p + 4)); for (int k = 0; k < 4; k++) text[p + k] = rb[k]; };
        Stack<int[]> blks = new Stack<int[]>(); // [kind:0=if,1=while, startOrPatch, exitPatch]
        for (int i = 0; i < ef.Body.Count; i++) {
            string l = OmpivecCompiler.DesugarStmt(ef.Body[i].Trim().TrimEnd(';'));
            if (l.Length == 0 || l.StartsWith("//")) continue;
            if (l.StartsWith("asm {") || l == "asm{") {
                List<string> ab = new List<string>();
                while (++i < ef.Body.Count && ef.Body[i].Trim() != "}") ab.Add(ef.Body[i]);
                InlineAsmX64.Assemble(ab, text, textRva, new Dictionary<string, int>(), null);
                continue;
            }
            if (l == "return") { text.AddRange(new byte[] { 0x31, 0xC0, 0x48, 0x89, 0xEC, 0x5D, 0xC3 }); continue; }
            if (l.StartsWith("return ")) {
                int p = 0; EmitExpr(l.Substring(7), ref p, 0, text, loc);
                text.AddRange(new byte[] { 0x48, 0x89, 0xEC, 0x5D, 0xC3 }); continue;
            }
            if (l.StartsWith("mem_w8(") || l.StartsWith("mem_w16(") || l.StartsWith("mem_w32(") || l.StartsWith("mem_w64(")) {
                int opw = l.IndexOf('('); string inner = l.Substring(opw + 1, l.Length - opw - 2); int cm = -1, cd = 0; for (int k = 0; k < inner.Length; k++) { if (inner[k] == '(') cd++; else if (inner[k] == ')') cd--; else if (inner[k] == ',' && cd == 0) { cm = k; break; } }
                int p1 = 0, p2 = 0; EmitExpr(inner.Substring(0, cm), ref p1, 0, text, loc); text.Add(0x50);
                EmitExpr(inner.Substring(cm + 1), ref p2, 0, text, loc); text.Add(0x59);
                if (l.StartsWith("mem_w8(")) text.AddRange(new byte[] { 0x88, 0x01 });
                else if (l.StartsWith("mem_w16(")) text.AddRange(new byte[] { 0x66, 0x89, 0x01 }); else if (l.StartsWith("mem_w32(")) text.AddRange(new byte[] { 0x89, 0x01 });
                else text.AddRange(new byte[] { 0x48, 0x89, 0x01 });
                continue;
            }
            if (l.StartsWith("if ")) {
                int sk = EmitCondFalse(l.Substring(3).Replace("{", "").Trim(), text, loc);
                blks.Push(new int[] { 0, sk, 0 }); continue;
            }
            if (l.StartsWith("while ")) {
                int st = text.Count, ex = EmitCondFalse(l.Substring(6).Replace("{", "").Trim(), text, loc);
                blks.Push(new int[] { 1, st, ex }); continue;
            }
            if (l == "}") {
                if (blks.Count == 0) continue;
                int[] b = blks.Pop();
                if (b[0] == 0 && i + 1 < ef.Body.Count && ef.Body[i + 1].Trim().StartsWith("else") && ef.Body[i + 1].Trim().EndsWith("{")) {
                    text.Add(0xE9); int ep = text.Count; text.AddRange(BitConverter.GetBytes(0));
                    patch32(b[1], text.Count); blks.Push(new int[] { 2, ep, 0 }); i++;
                } else if (b[0] == 0 || b[0] == 2) patch32(b[1], text.Count);
                else { text.Add(0xE9); text.AddRange(BitConverter.GetBytes(b[1] - (text.Count + 4))); patch32(b[2], text.Count); }
                continue;
            }
            if (l.StartsWith("i64 ")) l = l.Substring(4).Trim();
            int eq = l.IndexOf('=');
            if (eq > 0) {
                string vn = l.Substring(0, eq).Trim(), ex = l.Substring(eq + 1).Trim();
                int p = 0; EmitExpr(ex, ref p, 0, text, loc); emitStore(vn);
            }
        }
        text.AddRange(new byte[] { 0x31, 0xC0, 0x48, 0x89, 0xEC, 0x5D, 0xC3 });
    }

    static int EmitCondFalse(string cd, List<byte> text, Dictionary<string, int> loc) {
        if (cd.Contains("||")) {
            string[] ps = cd.Split(new string[] { "||" }, StringSplitOptions.RemoveEmptyEntries);
            List<int> tt = new List<int>();
            Action<int, int> p32 = delegate(int p, int t) { byte[] rb = BitConverter.GetBytes(t - (p + 4)); for (int k = 0; k < 4; k++) text[p + k] = rb[k]; };
            for (int k = 0; k < ps.Length; k++) {
                int f = EmitCondFalse(ps[k].Trim(), text, loc);
                if (k < ps.Length - 1) { text.Add(0xE9); tt.Add(text.Count); text.AddRange(BitConverter.GetBytes(0)); p32(f, text.Count); }
                else { for (int j = 0; j < tt.Count; j++) p32(tt[j], text.Count); return f; }
            }
        }
        if (cd.Contains("&&")) {
            string[] ps = cd.Split(new string[] { "&&" }, StringSplitOptions.RemoveEmptyEntries);
            List<int> tf = new List<int>();
            Action<int, int> p32 = delegate(int p, int t) { byte[] rb = BitConverter.GetBytes(t - (p + 4)); for (int k = 0; k < 4; k++) text[p + k] = rb[k]; };
            for (int k = 0; k < ps.Length; k++) tf.Add(EmitCondFalse(ps[k].Trim(), text, loc));
            text.Add(0xE9); int ok = text.Count; text.AddRange(BitConverter.GetBytes(0));
            for (int j = 0; j < tf.Count; j++) p32(tf[j], text.Count);
            text.Add(0xE9); int patchAll = text.Count; text.AddRange(BitConverter.GetBytes(0));
            p32(ok, text.Count); return patchAll;
        }
        string op; int ix = OmpivecCompiler.FindCmpOp(cd, out op);
        if (ix > 0) {
            int p1 = 0; EmitExpr(cd.Substring(0, ix), ref p1, 0, text, loc); text.Add(0x50);
            int p2 = 0; EmitExpr(cd.Substring(ix + op.Length), ref p2, 0, text, loc);
            text.AddRange(new byte[] { 0x59, 0x48, 0x39, 0xC1, 0x0F });
            text.Add((byte)(op==">"?0x8E:op=="<"?0x8D:op==">="?0x8C:op=="<="?0x8F:op=="=="?0x85:0x84));
            int patch = text.Count; text.AddRange(BitConverter.GetBytes(0)); return patch;
        }
        int pt = 0; EmitExpr(cd, ref pt, 0, text, loc); text.AddRange(new byte[] { 0x48, 0x85, 0xC0, 0x0F, 0x84 }); int pz = text.Count; text.AddRange(BitConverter.GetBytes(0)); return pz;
    }

    static void EmitExpr(string s, ref int p, int mp, List<byte> text, Dictionary<string, int> loc) {
        while (p < s.Length && (s[p] == ' ' || s[p] == '\t')) p++;
        if (p < s.Length && s[p] == '(') { p++; EmitExpr(s, ref p, 0, text, loc); while (p < s.Length && (s[p] == ' ' || s[p] == '\t')) p++; if (p < s.Length && s[p] == ')') p++; }
        else if (p < s.Length && s[p] == '-') { p++; EmitExpr(s, ref p, 10, text, loc); text.AddRange(new byte[] { 0x48, 0xF7, 0xD8 }); } else if (p < s.Length && s[p] == '~') { p++; EmitExpr(s, ref p, 10, text, loc); text.AddRange(new byte[] { 0x48, 0xF7, 0xD0 }); }
        else {
            int st = p; while (p < s.Length && (char.IsLetterOrDigit(s[p]) || s[p] == '_')) p++;
            string tok = s.Substring(st, p - st);
            while (p < s.Length && (s[p] == ' ' || s[p] == '\t')) p++;
            if ((tok == "mem_r8" || tok == "mem_r16" || tok == "mem_r32" || tok == "mem_r64" || tok == "mem_ri8" || tok == "mem_ri16" || tok == "mem_ri32") && p < s.Length && s[p] == '(') {
                p++; EmitExpr(s, ref p, 0, text, loc); while (p < s.Length && (s[p] == ' ' || s[p] == '\t')) p++; if (p < s.Length && s[p] == ')') p++;
                if (tok == "mem_r8") text.AddRange(new byte[] { 0x48, 0x0F, 0xB6, 0x00 });
                else if (tok == "mem_r16") text.AddRange(new byte[] { 0x48, 0x0F, 0xB7, 0x00 });
                else if (tok == "mem_r32") text.AddRange(new byte[] { 0x8B, 0x00 });
                else if (tok == "mem_ri8") text.AddRange(new byte[] { 0x48, 0x0F, 0xBE, 0x00 });
                else if (tok == "mem_ri16") text.AddRange(new byte[] { 0x48, 0x0F, 0xBF, 0x00 });
                else if (tok == "mem_ri32") text.AddRange(new byte[] { 0x48, 0x63, 0x00 });
                else text.AddRange(new byte[] { 0x48, 0x8B, 0x00 });
            } else if (loc.ContainsKey(tok)) text.AddRange(new byte[] { 0x48, 0x8B, 0x45, (byte)(256 - loc[tok]) });
            else {
                long v = (tok.StartsWith("0x") || tok.StartsWith("0X")) ? Convert.ToInt64(tok.Substring(2), 16) : long.Parse(tok);
                if (v == 0) text.AddRange(new byte[] { 0x31, 0xC0 });
                else if (v > 0 && v <= 0x7FFFFFFFL) { text.Add(0xB8); text.AddRange(BitConverter.GetBytes((uint)v)); }
                else { text.AddRange(new byte[] { 0x48, 0xB8 }); text.AddRange(BitConverter.GetBytes((ulong)v)); }
            }
        }
        while (true) {
            while (p < s.Length && (s[p] == ' ' || s[p] == '\t')) p++;
            if (p >= s.Length) break;
            string op = ""; int pr = 0;
            if (p + 1 < s.Length && s[p] == '<' && s[p + 1] == '<') { op = "<<"; pr = 4; }
            else if (p + 1 < s.Length && s[p] == '>' && s[p + 1] == '>') { op = ">>"; pr = 4; }
            else { char c = s[p]; if (c=='|'){op="|";pr=1;} else if (c=='^'){op="^";pr=2;} else if (c=='&'){op="&";pr=3;} else if (c=='+'||c=='-'){op=c.ToString();pr=5;} else if (c=='*'||c=='/'||c=='%'){op=c.ToString();pr=6;} else break; }
            if (pr < mp) break;
            p += op.Length; text.Add(0x50); EmitExpr(s, ref p, pr + 1, text, loc); text.Add(0x59);
            if (op == "+") text.AddRange(new byte[] { 0x48, 0x01, 0xC8 });
            else if (op == "*") text.AddRange(new byte[] { 0x48, 0x0F, 0xAF, 0xC1 });
            else if (op == "&") text.AddRange(new byte[] { 0x48, 0x21, 0xC8 });
            else if (op == "|") text.AddRange(new byte[] { 0x48, 0x09, 0xC8 });
            else if (op == "^") text.AddRange(new byte[] { 0x48, 0x31, 0xC8 });
            else {
                text.AddRange(new byte[] { 0x48, 0x91 });
                if (op == "-") text.AddRange(new byte[] { 0x48, 0x29, 0xC8 });
                else if (op == "/") text.AddRange(new byte[] { 0x48, 0x99, 0x48, 0xF7, 0xF9 });
                else if (op == "%") text.AddRange(new byte[] { 0x48, 0x99, 0x48, 0xF7, 0xF9, 0x48, 0x89, 0xD0 });
                else if (op == "<<") text.AddRange(new byte[] { 0x48, 0xD3, 0xE0 });
                else if (op == ">>") text.AddRange(new byte[] { 0x48, 0xD3, 0xF8 });
            }
        }
    }
}