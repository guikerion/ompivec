using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

static class OmvV3 {
    public static string ExpandImports(string source, string baseDir, List<string> notes) {
        HashSet<string> visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return ExpandImportsRec(source.TrimStart('\uFEFF'), baseDir, visited, notes);
    }

    static string ResolveImport(string rel, string baseDir) {
        rel = rel.Replace("\\\\", "\\").Replace('/', Path.DirectorySeparatorChar);
        if (Path.IsPathRooted(rel)) return File.Exists(rel) ? Path.GetFullPath(rel) : null;
        string[] roots = new string[] {
            baseDir,
            Path.Combine(baseDir, "lib"),
            AppDomain.CurrentDomain.BaseDirectory,
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "lib")
        };
        for (int i = 0; i < roots.Length; i++) {
            if (string.IsNullOrEmpty(roots[i])) continue;
            string cand = Path.GetFullPath(Path.Combine(roots[i], rel));
            if (File.Exists(cand)) return cand;
            if (!cand.EndsWith(".omv", StringComparison.OrdinalIgnoreCase) && File.Exists(cand + ".omv")) return cand + ".omv";
        }
        return null;
    }

    static string ExpandImportsRec(string source, string baseDir, HashSet<string> visited, List<string> notes) {
        StringBuilder sb = new StringBuilder();
        string[] raw = source.Replace("\r\n", "\n").Split('\n');
        for (int i = 0; i < raw.Length; i++) {
            string t = raw[i].Trim();
            if (t.StartsWith("import ") && t.Contains("\"")) {
                int q1 = t.IndexOf('"'), q2 = t.LastIndexOf('"');
                if (q2 > q1) {
                    string rel = t.Substring(q1 + 1, q2 - q1 - 1);
                    string full = ResolveImport(rel, baseDir);
                    if (full == null) throw new Exception("import: file not found '" + rel + "'");
                    if (!visited.Add(full)) { notes.Add("import: skipped duplicate/cycle " + Path.GetFileName(full)); continue; }
                    notes.Add("import: loaded " + Path.GetFileName(full));
                    string child = File.ReadAllText(full, Encoding.UTF8).TrimStart('\uFEFF');
                    sb.AppendLine(ExpandImportsRec(child, Path.GetDirectoryName(full), visited, notes));
                    continue;
                }
            }
            sb.AppendLine(raw[i]);
        }
        return sb.ToString();
    }

    // Converts standard x86 ';' comments inside asm { ... } blocks to '//' before PreprocessLines splits on ';'
    public static string ProtectAsmComments(string source) {
        string[] raw = source.Replace("\r\n", "\n").Split('\n');
        bool inAsm = false; int depth = 0;
        for (int i = 0; i < raw.Length; i++) {
            string l = raw[i], t = l.Trim();
            if (!inAsm) {
                if ((t == "asm {" || t == "asm{" || t.StartsWith("asm {")) && !t.Contains("}")) {
                    inAsm = true; depth = 1; continue;
                }
                if (t.StartsWith("asm {") && t.Contains("}")) { int si = l.IndexOf((char)59); int bi = l.LastIndexOf((char)125); if (si > 0 && si < bi) raw[i] = l.Substring(0, si) + " " + l.Substring(bi); continue; }
                continue;
            }
            bool inQ = false;
            int semi = -1;
            for (int c = 0; c < l.Length; c++) {
                char ch = l[c];
                if (ch == '"' && (c == 0 || l[c - 1] != '\\')) inQ = !inQ;
                else if (!inQ && ch == '{') depth++;
                else if (!inQ && ch == '}') { depth--; if (depth == 0) { inAsm = false; break; } }
                else if (!inQ && ch == ';' && semi < 0) { semi = c; break; }
            }
            if (semi >= 0) raw[i] = l.Substring(0, semi) + "//" + l.Substring(semi + 1);
        }
        return string.Join("\n", raw);
    }

    public static void TransformHighLevel(
        List<string> inLines, List<int> inNums,
        Dictionary<string, OmvStructDef> structs,
        Dictionary<string, long> consts,
        List<string> outLines, List<int> outNums,
        List<string> notes)
    {
        // Pass 1: enum & bitflags -> const declarations + member map
        List<string> l1 = new List<string>(); List<int> n1 = new List<int>();
        Dictionary<string, string> enumMap = new Dictionary<string, string>();
        for (int i = 0; i < inLines.Count; i++) {
            string t = inLines[i].Trim();
            if (t.StartsWith("enum ") || t.StartsWith("bitflags ")) {
                bool isBits = t.StartsWith("bitflags ");
                string name = t.Substring(isBits ? 9 : 5).Replace("{", "").Trim();
                int startLn = inNums[i]; i++;
                long cur = isBits ? 1 : 0;
                while (i < inLines.Count && inLines[i].Trim() != "}") {
                    string body = inLines[i].Trim().TrimEnd(',');
                    foreach (string item in body.Split(',')) {
                        string it = item.Trim(); if (it.Length == 0) continue;
                        int eq = it.IndexOf('=');
                        string mn;
                        if (eq > 0) {
                            mn = it.Substring(0, eq).Trim();
                            string val = it.Substring(eq + 1).Trim();
                            cur = (val.StartsWith("0x") || val.StartsWith("0X")) ? Convert.ToInt64(val.Substring(2), 16) : long.Parse(val);
                        } else mn = it;
                        string cname = name + "_" + mn;
                        enumMap[name + "." + mn] = cname;
                        consts[cname] = cur;
                        cur = isBits ? (cur << 1) : (cur + 1);
                    }
                    i++;
                }
                if (i >= inLines.Count) throw new Exception("line " + startLn + ": unclosed enum/bitflags '" + name + "'");
                notes.Add((isBits ? "bitflags " : "enum ") + name + " expanded");
                continue;
            }
            l1.Add(ReplaceEnumRefs(inLines[i], enumMap)); n1.Add(inNums[i]);
        }

        // Pass 2: ptr<Struct> / Struct* + p->field + compound assign (+=, -=, ...) + ++/--
        List<string> l2 = new List<string>(); List<int> n2 = new List<int>();
        Dictionary<string, string> ptrTypes = new Dictionary<string, string>();
        bool inAsm = false;
        for (int i = 0; i < l1.Count; i++) {
            string l = l1[i].Trim(); int ln = n1[i];
            if (l == "asm {" || l == "asm{") { inAsm = true; l2.Add(l); n2.Add(ln); continue; }
            if (inAsm) { if (l == "}") inAsm = false; l2.Add(l); n2.Add(ln); continue; }

            // Typed pointer declaration: ptr<Player> p = ...  OR  Player* p = ...
            string ptStruct, ptVar, ptRhs;
            if (TryParsePtrDecl(l, structs, out ptStruct, out ptVar, out ptRhs)) {
                ptrTypes[ptVar] = ptStruct;
                l = "i64 " + ptVar + " = " + ptRhs;
            } else l = NormalizeVarTypeAndBools(l);

            // Rewrite p->field writes & reads
            l = RewriteArrow(l, ptrTypes, structs, ln);

            // Rewrite ++, --, +=, -=, *=, /=, %=, |=, &=, ^=, <<=, >>=
            l = RewriteCompoundAssign(l);

            l2.Add(l); n2.Add(ln);
        }

        // Pass 3: switch/case/default + else if + for i in a..b + defer (LIFO in fn)
        DesugarControlFlow(l2, n2, outLines, outNums, notes);
    }

    static string ReplaceEnumRefs(string s, Dictionary<string, string> enumMap) {
        if (enumMap.Count == 0 || !s.Contains(".")) return s;
        StringBuilder sb = new StringBuilder(); bool inQ = false; int i = 0;
        while (i < s.Length) {
            char c = s[i];
            if (c == '"' && (i == 0 || s[i - 1] != '\\')) { inQ = !inQ; sb.Append(c); i++; continue; }
            if (!inQ && (char.IsLetter(c) || c == '_')) {
                int st = i; while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '_' || s[i] == '.')) i++;
                string tok = s.Substring(st, i - st);
                string rep; sb.Append(enumMap.TryGetValue(tok, out rep) ? rep : tok); continue;
            }
            sb.Append(c); i++;
        }
        return sb.ToString();
    }

    static bool TryParsePtrDecl(string l, Dictionary<string, OmvStructDef> structs, out string sn, out string vn, out string rhs) {
        sn = ""; vn = ""; rhs = "";
        int eq = l.IndexOf('='); if (eq <= 0) return false;
        string lhs = l.Substring(0, eq).Trim(); rhs = l.Substring(eq + 1).Trim();
        if (lhs.StartsWith("ptr<")) {
            int gt = lhs.IndexOf('>');
            if (gt > 4) {
                sn = lhs.Substring(4, gt - 4).Trim();
                vn = lhs.Substring(gt + 1).Trim();
                return vn.Length > 0 && !vn.Contains(" ");
            }
        }
        int star = lhs.IndexOf('*');
        if (star > 0) {
            string cand = lhs.Substring(0, star).Trim();
            if (structs.ContainsKey(cand)) {
                sn = cand; vn = lhs.Substring(star + 1).Trim();
                return vn.Length > 0 && !vn.Contains(" ");
            }
        }
        return false;
    }

    static string FieldReadFn(string t) {
        if (t == "i8") return "mem_ri8";
        if (t == "u8" || t == "bool") return "mem_r8";
        if (t == "i16") return "mem_ri16";
        if (t == "u16") return "mem_r16";
        if (t == "i32") return "mem_ri32";
        if (t == "u32") return "mem_r32";
        if (t == "f32") return "mem_rf32";
        if (t == "f64") return "mem_rf64";
        return "mem_r64";
    }
    static string FieldWriteFn(string t) {
        if (t == "i8" || t == "u8" || t == "bool") return "mem_w8";
        if (t == "i16" || t == "u16") return "mem_w16";
        if (t == "i32" || t == "u32") return "mem_w32";
        if (t == "f32") return "mem_wf32";
        if (t == "f64") return "mem_wf64";
        return "mem_w64";
    }

    static string RewriteArrow(string l, Dictionary<string, string> ptrTypes, Dictionary<string, OmvStructDef> structs, int ln) {
        if (!l.Contains("->")) return l;
        if (l.EndsWith("++") && l.Contains("->")) l = l.Substring(0, l.Length - 2).Trim() + " += 1";
        else if (l.EndsWith("--") && l.Contains("->")) l = l.Substring(0, l.Length - 2).Trim() + " -= 1";
        // Handle write: p->field = rhs  or  p->field += rhs
        string[] cOps = new string[] { "+=", "-=", "*=", "/=", "%=", "|=", "&=", "^=", "<<=", ">>=", "=" };
        if (!l.StartsWith("if ") && !l.StartsWith("while ") && !l.StartsWith("else ") && !l.StartsWith("emit ")) {
            foreach (string cop in cOps) {
                int oi = FindOutsideQuotes(l, cop);
                if (oi > 0) {
                    if (cop == "=" && ((oi > 0 && (l[oi - 1] == '=' || l[oi - 1] == '!' || l[oi - 1] == '<' || l[oi - 1] == '>')) || (oi + 1 < l.Length && l[oi + 1] == '='))) continue;
                    string lhs = l.Substring(0, oi).Trim(), rhs = l.Substring(oi + cop.Length).Trim();
                    int ar = lhs.IndexOf("->");
                    if (ar > 0) {
                        string pv = lhs.Substring(0, ar).Trim(), fn = lhs.Substring(ar + 2).Trim();
                        string sn; if (!ptrTypes.TryGetValue(pv, out sn) || !structs.ContainsKey(sn)) throw new Exception("line " + ln + ": '" + pv + "' is not a typed ptr<Struct>");
                        OmvFieldDef fd = structs[sn].FindField(fn);
                        if (fd == null) throw new Exception("line " + ln + ": struct '" + sn + "' has no field '" + fn + "'");
                        string addrExpr = (fd.Offset == 0) ? pv : (pv + " + " + fd.Offset);
                        string rhsClean = RewriteArrowReads(rhs, ptrTypes, structs, ln);
                        if (cop == "=") return FieldWriteFn(fd.TypeName) + "(" + addrExpr + ", " + rhsClean + ")";
                        string bOp = cop.Substring(0, cop.Length - 1);
                        return FieldWriteFn(fd.TypeName) + "(" + addrExpr + ", " + FieldReadFn(fd.TypeName) + "(" + addrExpr + ") " + bOp + " (" + rhsClean + "))";
                    }
                    break;
                }
            }
        }
        return RewriteArrowReads(l, ptrTypes, structs, ln);
    }

    static string RewriteArrowReads(string s, Dictionary<string, string> ptrTypes, Dictionary<string, OmvStructDef> structs, int ln) {
        if (!s.Contains("->")) return s;
        StringBuilder sb = new StringBuilder(); bool inQ = false; int i = 0;
        while (i < s.Length) {
            char c = s[i];
            if (c == '"' && (i == 0 || s[i - 1] != '\\')) { inQ = !inQ; sb.Append(c); i++; continue; }
            if (!inQ && (char.IsLetter(c) || c == '_')) {
                int st = i; while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '_')) i++;
                string pv = s.Substring(st, i - st);
                if (i + 1 < s.Length && s[i] == '-' && s[i + 1] == '>') {
                    i += 2; int fs = i; while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '_')) i++;
                    string fn = s.Substring(fs, i - fs);
                    string sn; if (!ptrTypes.TryGetValue(pv, out sn) || !structs.ContainsKey(sn)) throw new Exception("line " + ln + ": '" + pv + "' is not a typed ptr<Struct>");
                    OmvFieldDef fd = structs[sn].FindField(fn);
                    if (fd == null) throw new Exception("line " + ln + ": struct '" + sn + "' has no field '" + fn + "'");
                    string addrExpr = (fd.Offset == 0) ? pv : (pv + " + " + fd.Offset);
                    sb.Append(FieldReadFn(fd.TypeName) + "(" + addrExpr + ")");
                    continue;
                }
                sb.Append(pv); continue;
            }
            sb.Append(c); i++;
        }
        return sb.ToString();
    }

    static string NormalizeVarTypeAndBools(string l) {
        if (!l.StartsWith("#") && !l.StartsWith("@")) {
            string[] iAliases = new string[] { "u8 ","i8 ","u16 ","i16 ","u32 ","i32 ","u64 ","bool ","ptr ","usize ","isize " };
            for (int k = 0; k < iAliases.Length; k++) {
                if (l.StartsWith(iAliases[k]) && l.IndexOf('=') > 0) { l = "i64 " + l.Substring(iAliases[k].Length); break; }
            }
            if (l.StartsWith("f32 ") && l.IndexOf('=') > 0) l = "f64 " + l.Substring(4);
            if (l.Contains("true") || l.Contains("false")) l = ReplaceBoolWords(l);
        }
        return l;
    }
    static string ReplaceBoolWords(string s) {
        StringBuilder sb = new StringBuilder(); bool inQ = false; int i = 0;
        while (i < s.Length) {
            if (s[i] == '"' && (i == 0 || s[i - 1] != '\\')) { inQ = !inQ; sb.Append(s[i++]); continue; }
            if (!inQ && (char.IsLetter(s[i]) || s[i] == '_')) {
                int st = i; while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '_')) i++;
                string w = s.Substring(st, i - st);
                sb.Append(w == "true" ? "1" : w == "false" ? "0" : w); continue;
            }
            sb.Append(s[i++]);
        }
        return sb.ToString();
    }
    static int FindOutsideQuotes(string s, string pat) {
        bool inQ = false;
        for (int i = 0; i + pat.Length <= s.Length; i++) {
            if (s[i] == '"' && (i == 0 || s[i - 1] != '\\')) { inQ = !inQ; continue; }
            if (!inQ && string.CompareOrdinal(s, i, pat, 0, pat.Length) == 0) return i;
        }
        return -1;
    }

    static string RewriteCompoundAssign(string l) {
        if (l.StartsWith("if ") || l.StartsWith("while ") || l.StartsWith("for ") || l.StartsWith("emit ") || l.StartsWith("const ") || l.StartsWith("else") || l.StartsWith("switch ") || l.StartsWith("case ") || l.StartsWith("fn ") || l.StartsWith("export fn ")) return l;
        if (l.EndsWith("++") && l.Length > 2) { string v = l.Substring(0, l.Length - 2).Trim(); return v + " = " + v + " + 1"; }
        if (l.EndsWith("--") && l.Length > 2) { string v = l.Substring(0, l.Length - 2).Trim(); return v + " = " + v + " - 1"; }
        string[] ops = new string[] { "<<=", ">>=", "+=", "-=", "*=", "/=", "%=", "|=", "&=", "^=" };
        for (int i = 0; i < ops.Length; i++) {
            int oi = FindOutsideQuotes(l, ops[i]);
            if (oi > 0) {
                string lhs = l.Substring(0, oi).Trim(), rhs = l.Substring(oi + ops[i].Length).Trim();
                string bop = ops[i].Substring(0, ops[i].Length - 1);
                bool simple = true; for (int k = 0; k < rhs.Length; k++) if (!char.IsLetterOrDigit(rhs[k]) && rhs[k] != '_') { simple = false; break; } return simple ? (lhs + " = " + lhs + " " + bop + " " + rhs) : (lhs + " = " + lhs + " " + bop + " (" + rhs + ")");
            }
        }
        return l;
    }

    class ScopeFrame {
        public string Kind;        // "fn", "for", "else_chain", "switch", "other"
        public string ForInc = "";
        public int ExtraClose = 0;
        public string SwitchVar = "";
        public bool SwitchFirst = true;
        public List<string> Defers = new List<string>();
    }

    static void DesugarControlFlow(List<string> lines, List<int> nums, List<string> outL, List<int> outN, List<string> notes) {
        Stack<ScopeFrame> st = new Stack<ScopeFrame>();
        int deferTmpId = 0;
        for (int i = 0; i < lines.Count; i++) {
            string l = lines[i].Trim(); int ln = nums[i];
            if (l.StartsWith("defer ")) {
                ScopeFrame fnF = FindEnclosingFn(st);
                if (fnF != null) { fnF.Defers.Add(l.Substring(6).Trim()); continue; }
                notes.Add("line " + ln + ": defer outside fn ignored"); continue;
            }
            if (l.StartsWith("return ")) {
                ScopeFrame fnF = FindEnclosingFn(st);
                if (fnF != null && fnF.Defers.Count > 0) {
                    string rv = "__omv_ret_" + (deferTmpId++);
                    outL.Add("i64 " + rv + " = " + l.Substring(7).Trim()); outN.Add(ln);
                    for (int d = fnF.Defers.Count - 1; d >= 0; d--) { outL.Add(fnF.Defers[d]); outN.Add(ln); }
                    outL.Add("return " + rv); outN.Add(ln); continue;
                }
            } else if (l == "return") {
                ScopeFrame fnF = FindEnclosingFn(st);
                if (fnF != null && fnF.Defers.Count > 0) {
                    for (int d = fnF.Defers.Count - 1; d >= 0; d--) { outL.Add(fnF.Defers[d]); outN.Add(ln); }
                }
            }
            if (l == "continue") {
                // Inject enclosing for-loop increment right before continue!
                foreach (ScopeFrame sf in st) {
                    if (sf.Kind == "for" && sf.ForInc.Length > 0) { outL.Add(sf.ForInc); outN.Add(ln); break; }
                    if (sf.Kind == "loop" || sf.Kind == "fn") break;
                }
                outL.Add(l); outN.Add(ln); continue;
            }
            if (l.StartsWith("for ") && l.Contains(" in ") && l.Contains("..")) {
                string hdr = l.Substring(4).Replace("{", "").Trim();
                int inIdx = hdr.IndexOf(" in "), dd = hdr.IndexOf("..");
                string iv = hdr.Substring(0, inIdx).Trim();
                string lo = hdr.Substring(inIdx + 4, dd - (inIdx + 4)).Trim();
                string hi = hdr.Substring(dd + 2).Trim();
                outL.Add("i64 " + iv + " = " + lo); outN.Add(ln);
                outL.Add("while " + iv + " < " + hi + " {"); outN.Add(ln);
                ScopeFrame f = new ScopeFrame(); f.Kind = "for"; f.ForInc = iv + " = " + iv + " + 1";
                st.Push(f); continue;
            }
            if (l.StartsWith("switch ") && l.EndsWith("{")) {
                ScopeFrame f = new ScopeFrame(); f.Kind = "switch";
                f.SwitchVar = l.Substring(7, l.Length - 8).Trim();
                st.Push(f); continue;
            }
            if (l.StartsWith("case ") && l.EndsWith("{") && st.Count > 0 && st.Peek().Kind == "switch") {
                ScopeFrame sw = st.Peek();
                string cv = l.Substring(5, l.Length - 6).Trim();
                if (!sw.SwitchFirst) { outL.Add("else {"); outN.Add(ln); sw.ExtraClose++; }
                sw.SwitchFirst = false;
                outL.Add("if " + sw.SwitchVar + " == " + cv + " {"); outN.Add(ln);
                ScopeFrame cf = new ScopeFrame(); cf.Kind = "case"; st.Push(cf); continue;
            }
            if ((l == "default {" || l == "default{") && st.Count > 0 && st.Peek().Kind == "switch") {
                ScopeFrame sw = st.Peek();
                if (!sw.SwitchFirst) { outL.Add("else {"); outN.Add(ln); }
                if (sw.SwitchFirst) { outL.Add("if 1 == 1 {"); outN.Add(ln); }
                sw.SwitchFirst = false;
                ScopeFrame cf = new ScopeFrame(); cf.Kind = "case"; st.Push(cf); continue;
            }
            if (l.StartsWith("fn ") || l.StartsWith("export fn ")) {
                ScopeFrame f = new ScopeFrame(); f.Kind = "fn"; st.Push(f);
                outL.Add(l); outN.Add(ln); continue;
            }
            if (l.EndsWith("{")) {
                ScopeFrame f = new ScopeFrame(); f.Kind = (l.StartsWith("while ") || l.StartsWith("loop ") || l.StartsWith("repeat ")) ? "loop" : "other"; st.Push(f);
                outL.Add(l); outN.Add(ln); continue;
            }
            if (l == "}") {
                if (st.Count == 0) { outL.Add("}"); outN.Add(ln); continue; }
                ScopeFrame top = st.Pop();
                if (top.Kind == "switch") {
                    for (int k = 0; k < top.ExtraClose; k++) { outL.Add("}"); outN.Add(ln); }
                    continue;
                }
                if (top.Kind == "fn" && top.Defers.Count > 0) {
                    for (int d = top.Defers.Count - 1; d >= 0; d--) { outL.Add(top.Defers[d]); outN.Add(ln); }
                }
                if (top.Kind == "for" && top.ForInc.Length > 0) {
                    outL.Add(top.ForInc); outN.Add(ln);
                }
                outL.Add("}"); outN.Add(ln);
                if (i + 1 < lines.Count && lines[i + 1].Trim().StartsWith("else if ") && lines[i + 1].Trim().EndsWith("{")) {
                    string cond = lines[i + 1].Trim().Substring(8);
                    cond = cond.Substring(0, cond.Length - 1).Trim();
                    outL.Add("else {"); outN.Add(nums[i + 1]);
                    outL.Add("if " + cond + " {"); outN.Add(nums[i + 1]);
                    ScopeFrame ec = new ScopeFrame(); ec.Kind = "else_chain"; ec.ExtraClose = top.ExtraClose + 1;
                    st.Push(ec); i++; continue;
                }
                for (int k = 0; k < top.ExtraClose; k++) {
                    if (i + 1 < lines.Count && (lines[i + 1].Trim() == "else {" || lines[i + 1].Trim() == "else{")) {
                        outL.Add("else {"); outN.Add(nums[i + 1]);
                        ScopeFrame ec2 = new ScopeFrame(); ec2.Kind = "else_chain"; ec2.ExtraClose = top.ExtraClose - k;
                        st.Push(ec2); i++; break;
                    }
                    outL.Add("}"); outN.Add(ln);
                }
                continue;
            }
            outL.Add(l); outN.Add(ln);
        }
    }

    static ScopeFrame FindEnclosingFn(Stack<ScopeFrame> st) {
        foreach (ScopeFrame f in st) if (f.Kind == "fn") return f;
        return null;
    }
}