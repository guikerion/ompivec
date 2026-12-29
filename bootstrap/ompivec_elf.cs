using System;
using System.Collections.Generic;
using System.Text;

partial class OmpivecCompiler {
    byte[] BuildElf64V3(string source, string fileName, bool freestanding) {
        srcFile = fileName;
        string effDir = string.IsNullOrEmpty(srcDirHint) ? AppDomain.CurrentDomain.BaseDirectory : srcDirHint;
        source = OmvV3.ExpandImports(source, effDir, notes);
        source = AddonEngine.Expand(source, effDir, notes);
        source = OmvV3.ProtectAsmComments(source);
        List<string> rL = new List<string>(), oL0 = new List<string>(), oL1 = new List<string>(), oL1b = new List<string>(), oL = new List<string>();
        List<int> rN = new List<int>(), oN0 = new List<int>(), oN1 = new List<int>(), oN1b = new List<int>(), oN = new List<int>();
        PreprocessLines(source, rL, rN);
        ParseModelsAndPragmas(rL, rN, oL0, oN0, NativeConfig.LoadDict());
        StructLayoutEngine.ParseAndStrip(oL0, oN0, structs, oL1, oN1, notes);
        OmvV3.TransformHighLevel(oL1, oN1, structs, consts, oL1b, oN1b, notes);
        ConstEvalEngine.Process(oL1b, oN1b, structs, consts, constTables, oL, oN, notes);

        const int FILE_SZ = 0x10000, TEXT_OFF = 0x1000, TEXT_MAX = 0x9000, RO_OFF = 0xA000;
        const ulong BASE_VA = 0x400000UL, TEXT_VA = 0x401000UL, BSS_VA = 0x600000UL;
        byte[] elf = new byte[FILE_SZ];
        elf[0]=0x7F; elf[1]=(byte)'E'; elf[2]=(byte)'L'; elf[3]=(byte)'F'; elf[4]=2; elf[5]=1; elf[6]=1;
        BitConverter.GetBytes((ushort)2).CopyTo(elf, 16);
        BitConverter.GetBytes((ushort)0x3E).CopyTo(elf, 18);
        BitConverter.GetBytes((uint)1).CopyTo(elf, 20);
        BitConverter.GetBytes(TEXT_VA).CopyTo(elf, 24);
        BitConverter.GetBytes((ulong)64UL).CopyTo(elf, 32);
        BitConverter.GetBytes((ushort)64).CopyTo(elf, 52);
        BitConverter.GetBytes((ushort)56).CopyTo(elf, 54);
        BitConverter.GetBytes((ushort)2).CopyTo(elf, 56);
        BitConverter.GetBytes((uint)1).CopyTo(elf, 64); BitConverter.GetBytes((uint)5).CopyTo(elf, 68);
        BitConverter.GetBytes(BASE_VA).CopyTo(elf, 80); BitConverter.GetBytes(BASE_VA).CopyTo(elf, 88);
        BitConverter.GetBytes((ulong)FILE_SZ).CopyTo(elf, 96); BitConverter.GetBytes((ulong)FILE_SZ).CopyTo(elf, 104);
        BitConverter.GetBytes((ulong)0x1000UL).CopyTo(elf, 112);
        BitConverter.GetBytes((uint)1).CopyTo(elf, 120); BitConverter.GetBytes((uint)6).CopyTo(elf, 124);
        BitConverter.GetBytes(BSS_VA).CopyTo(elf, 136); BitConverter.GetBytes(BSS_VA).CopyTo(elf, 144);
        BitConverter.GetBytes((ulong)0x200000UL).CopyTo(elf, 160); BitConverter.GetBytes((ulong)0x1000UL).CopyTo(elf, 168);

        List<byte> lt = new List<byte>(); int roPos = RO_OFF; ulong nextVar = BSS_VA;
        Dictionary<string, ulong> gvars = new Dictionary<string, ulong>();
        Dictionary<string, ulong> tblVas = new Dictionary<string, ulong>();
        Dictionary<string, int> eFnOff = new Dictionary<string, int>();
        Dictionary<string, List<int>> eFnPatch = new Dictionary<string, List<int>>();
        HashSet<string> eFnNames = new HashSet<string>();
        bool hasKmain = false;
        for (int i = 0; i < oL.Count; i++) {
            string tl = oL[i].Trim();
            if (tl.StartsWith("fn ") || tl.StartsWith("export fn ")) {
                string h = (tl.StartsWith("export fn ") ? tl.Substring(10) : tl.Substring(3)).Replace("{", "").Trim();
                int op = h.IndexOf('('); string nm = (op > 0 ? h.Substring(0, op) : h).Trim();
                eFnNames.Add(nm); if (nm == "kmain") hasKmain = true;
            }
        }
        foreach (KeyValuePair<string, List<long>> tkv in constTables) {
            if ((roPos & 7) != 0) roPos = (roPos + 7) & ~7;
            if (roPos + tkv.Value.Count * 8 > FILE_SZ) throw new Exception("elf64 .rodata full");
            tblVas[tkv.Key] = BASE_VA + (ulong)roPos;
            for (int j = 0; j < tkv.Value.Count; j++) { Array.Copy(BitConverter.GetBytes(tkv.Value[j]), 0, elf, roPos, 8); roPos += 8; }
        }
        Func<string, bool, ulong> addRoStr = delegate(string msg, bool nt) {
            byte[] bs = Encoding.UTF8.GetBytes(msg);
            if (roPos + bs.Length + (nt ? 1 : 0) > FILE_SZ) throw new Exception("elf64 .rodata full");
            ulong va = BASE_VA + (ulong)roPos;
            Array.Copy(bs, 0, elf, roPos, bs.Length);
            roPos += bs.Length + (nt ? 1 : 0);
            return va;
        };
        Action<int, int> p32 = delegate(int p, int t) { byte[] rb = BitConverter.GetBytes(t - (p + 4)); for (int k = 0; k < 4; k++) lt[p + k] = rb[k]; };
        Action<string> sysWrite = delegate(string msg) {
            ulong va = addRoStr(msg, false);
            byte[] bs = Encoding.UTF8.GetBytes(msg);
            lt.AddRange(new byte[]{0xB8,1,0,0,0, 0xBF,1,0,0,0, 0x48,0x8D,0x35});
            lt.AddRange(BitConverter.GetBytes((int)((long)va - (long)(TEXT_VA + (ulong)lt.Count + 4))));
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
                0xB8,1,0,0,0, 0xBF,1,0,0,0, 0x4C,0x89,0xC2, 0x0F,0x05, 0x48,0x83,0xC4,0x20
            });
        };
        Dictionary<string, int> curLoc = null; int nextLocOff = 8;
        Func<string, ulong> ensureGlob = delegate(string vn) {
            if (!gvars.ContainsKey(vn)) { gvars[vn] = nextVar; nextVar += 8; }
            return gvars[vn];
        };
        Action<string> emitLoadVar = delegate(string vn) {
            if (curLoc != null && curLoc.ContainsKey(vn)) {
                lt.AddRange(new byte[]{0x48, 0x8B, 0x45, (byte)(256 - curLoc[vn])});
            } else if (gvars.ContainsKey(vn)) {
                lt.AddRange(new byte[]{0x48, 0xBB}); lt.AddRange(BitConverter.GetBytes(gvars[vn]));
                lt.AddRange(new byte[]{0x48, 0x8B, 0x03});
            } else {
                long v;
                if (vn.StartsWith("0x") || vn.StartsWith("0X")) v = Convert.ToInt64(vn.Substring(2), 16);
                else if (!long.TryParse(vn, out v)) throw new Exception("elf64: undeclared var '" + vn + "'");
                if (v == 0) lt.AddRange(new byte[]{0x31, 0xC0});
                else if (v > 0 && v <= 0x7FFFFFFFL) { lt.Add(0xB8); lt.AddRange(BitConverter.GetBytes((uint)v)); }
                else { lt.AddRange(new byte[]{0x48, 0xB8}); lt.AddRange(BitConverter.GetBytes((ulong)v)); }
            }
        };
        Action<string, bool> emitStoreVar = delegate(string vn, bool forceLocal) {
            if (curLoc != null && (forceLocal || curLoc.ContainsKey(vn) || !gvars.ContainsKey(vn))) {
                if (!curLoc.ContainsKey(vn)) { if (nextLocOff > 240) throw new Exception("elf64: too many fn locals"); curLoc[vn] = nextLocOff; nextLocOff += 8; }
                lt.AddRange(new byte[]{0x48, 0x89, 0x45, (byte)(256 - curLoc[vn])});
            } else {
                ulong a = ensureGlob(vn);
                lt.AddRange(new byte[]{0x48, 0xBB}); lt.AddRange(BitConverter.GetBytes(a));
                lt.AddRange(new byte[]{0x48, 0x89, 0x03});
            }
        };
        Action<string, int[], int> emitE = null;
        Action<string, string> emitSysCall = delegate(string argRaw, string fnName) {
            string[] cas = argRaw.Trim().Length > 0 ? SplitArgs(argRaw) : new string[0];
            for (int ci = 0; ci < cas.Length; ci++) { emitE(cas[ci], new int[]{0}, 0); lt.Add(0x50); }
            if (fnName == "syscall") {
                byte[][] pops = new byte[][]{
                    new byte[]{0x58}, new byte[]{0x5F}, new byte[]{0x5E}, new byte[]{0x5A},
                    new byte[]{0x41,0x5A}, new byte[]{0x41,0x58}, new byte[]{0x41,0x59}
                };
                for (int ci = cas.Length - 1; ci >= 0; ci--) if (ci < 7) lt.AddRange(pops[ci]);
                lt.AddRange(new byte[]{0x0F, 0x05});
            } else {
                byte[][] pops = new byte[][]{
                    new byte[]{0x5F}, new byte[]{0x5E}, new byte[]{0x5A},
                    new byte[]{0x59}, new byte[]{0x41,0x58}, new byte[]{0x41,0x59}
                };
                for (int ci = cas.Length - 1; ci >= 0; ci--) if (ci < 6) lt.AddRange(pops[ci]);
                lt.Add(0xE8);
                if (eFnOff.ContainsKey(fnName)) lt.AddRange(BitConverter.GetBytes(eFnOff[fnName] - (lt.Count + 4)));
                else { if (!eFnPatch.ContainsKey(fnName)) eFnPatch[fnName] = new List<int>(); eFnPatch[fnName].Add(lt.Count); lt.AddRange(BitConverter.GetBytes(0)); }
            }
        };
        emitE = delegate(string s, int[] pr, int mp) {
            while (pr[0] < s.Length && (s[pr[0]] == ' ' || s[pr[0]] == '\t')) pr[0]++;
            if (pr[0] < s.Length && s[pr[0]] == '"') {
                int q1 = ++pr[0];
                while (pr[0] < s.Length && s[pr[0]] != '"') { if (s[pr[0]] == '\\' && pr[0] + 1 < s.Length) pr[0]++; pr[0]++; }
                string lit = UnescapeStr(s.Substring(q1, pr[0] - q1), false);
                if (pr[0] < s.Length) pr[0]++;
                ulong va = addRoStr(lit, true);
                lt.AddRange(new byte[]{0x48, 0xB8}); lt.AddRange(BitConverter.GetBytes(va));
            } else if (pr[0] < s.Length && s[pr[0]] == '(') {
                pr[0]++; emitE(s, pr, 0);
                while (pr[0] < s.Length && (s[pr[0]] == ' ' || s[pr[0]] == '\t')) pr[0]++;
                if (pr[0] < s.Length && s[pr[0]] == ')') pr[0]++;
            } else if (pr[0] < s.Length && s[pr[0]] == '-') { pr[0]++; emitE(s, pr, 10); lt.AddRange(new byte[]{0x48, 0xF7, 0xD8}); }
            else if (pr[0] < s.Length && s[pr[0]] == '~') { pr[0]++; emitE(s, pr, 10); lt.AddRange(new byte[]{0x48, 0xF7, 0xD0}); }
            else {
                int st = pr[0];
                while (pr[0] < s.Length && (char.IsLetterOrDigit(s[pr[0]]) || s[pr[0]] == '_')) pr[0]++;
                string tok = s.Substring(st, pr[0] - st);
                while (pr[0] < s.Length && (s[pr[0]] == ' ' || s[pr[0]] == '\t')) pr[0]++;
                if (pr[0] < s.Length && s[pr[0]] == '(') {
                    pr[0]++; int ast = pr[0], d = 1; bool iq = false;
                    while (pr[0] < s.Length && d > 0) {
                        if (s[pr[0]] == '"' && (pr[0] == 0 || s[pr[0] - 1] != '\\')) iq = !iq;
                        else if (!iq) { if (s[pr[0]] == '(') d++; else if (s[pr[0]] == ')') d--; }
                        if (d > 0) pr[0]++;
                    }
                    string argRaw = s.Substring(ast, pr[0] - ast).Trim(); if (pr[0] < s.Length) pr[0]++;
                    if (tok == "mem_r8" || tok == "mem_r16" || tok == "mem_r32" || tok == "mem_r64" || tok == "mem_ri8" || tok == "mem_ri16" || tok == "mem_ri32") {
                        emitE(argRaw, new int[]{0}, 0);
                        if (tok == "mem_r8") lt.AddRange(new byte[]{0x48,0x0F,0xB6,0x00});
                        else if (tok == "mem_r16") lt.AddRange(new byte[]{0x48,0x0F,0xB7,0x00});
                        else if (tok == "mem_r32") lt.AddRange(new byte[]{0x8B,0x00});
                        else if (tok == "mem_ri8") lt.AddRange(new byte[]{0x48,0x0F,0xBE,0x00});
                        else if (tok == "mem_ri16") lt.AddRange(new byte[]{0x48,0x0F,0xBF,0x00});
                        else if (tok == "mem_ri32") lt.AddRange(new byte[]{0x48,0x63,0x00});
                        else lt.AddRange(new byte[]{0x48,0x8B,0x00});
                    } else if (tok == "addr") {
                        if (curLoc != null && curLoc.ContainsKey(argRaw)) lt.AddRange(new byte[]{0x48,0x8D,0x45,(byte)(256-curLoc[argRaw])});
                        else { lt.AddRange(new byte[]{0x48,0xB8}); lt.AddRange(BitConverter.GetBytes(ensureGlob(argRaw))); }
                    } else if (tok == "table_ptr") {
                        if (!tblVas.ContainsKey(argRaw)) throw new Exception("elf64: unknown const_table '" + argRaw + "'");
                        lt.AddRange(new byte[]{0x48,0xB8}); lt.AddRange(BitConverter.GetBytes(tblVas[argRaw]));
                    } else if (tok == "str_ptr") {
                        ulong va = addRoStr(UnescapeStr(argRaw.Trim().Trim('"'), false), true);
                        lt.AddRange(new byte[]{0x48,0xB8}); lt.AddRange(BitConverter.GetBytes(va));
                    } else if (tok == "syscall" || eFnNames.Contains(tok)) {
                        emitSysCall(argRaw, tok);
                    } else throw new Exception("elf64: unknown call '" + tok + "'");
                } else emitLoadVar(tok);
            }
            while (true) {
                while (pr[0] < s.Length && (s[pr[0]] == ' ' || s[pr[0]] == '\t')) pr[0]++;
                if (pr[0] >= s.Length) break;
                string op = ""; int prec = 0;
                if (pr[0] + 1 < s.Length && s[pr[0]] == '<' && s[pr[0] + 1] == '<') { op = "<<"; prec = 4; }
                else if (pr[0] + 1 < s.Length && s[pr[0]] == '>' && s[pr[0] + 1] == '>') { op = ">>"; prec = 4; }
                else {
                    char c = s[pr[0]];
                    if (c == '|') { op = "|"; prec = 1; } else if (c == '^') { op = "^"; prec = 2; }
                    else if (c == '&') { op = "&"; prec = 3; } else if (c == '+' || c == '-') { op = c.ToString(); prec = 5; }
                    else if (c == '*' || c == '/' || c == '%') { op = c.ToString(); prec = 6; } else break;
                }
                if (prec < mp) break;
                pr[0] += op.Length; lt.Add(0x50); emitE(s, pr, prec + 1);
                lt.AddRange(new byte[]{0x48,0x89,0xC1,0x58});
                if (op == "+") lt.AddRange(new byte[]{0x48,0x01,0xC8});
                else if (op == "-") lt.AddRange(new byte[]{0x48,0x29,0xC8});
                else if (op == "*") lt.AddRange(new byte[]{0x48,0x0F,0xAF,0xC1});
                else if (op == "/") lt.AddRange(new byte[]{0x48,0x99,0x48,0xF7,0xF9});
                else if (op == "%") lt.AddRange(new byte[]{0x48,0x99,0x48,0xF7,0xF9,0x48,0x89,0xD0});
                else if (op == "&") lt.AddRange(new byte[]{0x48,0x21,0xC8});
                else if (op == "|") lt.AddRange(new byte[]{0x48,0x09,0xC8});
                else if (op == "^") lt.AddRange(new byte[]{0x48,0x31,0xC8});
                else if (op == "<<") lt.AddRange(new byte[]{0x48,0xD3,0xE0});
                else if (op == ">>") lt.AddRange(new byte[]{0x48,0xD3,0xF8});
            }
        };
        Action<string> emitExpr = delegate(string s) { emitE(s, new int[]{0}, 0); };
        Func<string, int> emitCondF = null;
        Func<string, int> emitSingleC = delegate(string cd) {
            cd = StripOuterParens(cd.Trim());
            string op; int ix = FindCmpOp(cd, out op);
            if (ix > 0) {
                emitExpr(cd.Substring(0, ix)); lt.Add(0x50); emitExpr(cd.Substring(ix + op.Length));
                lt.AddRange(new byte[]{0x48,0x89,0xC1,0x58,0x48,0x39,0xC8,0x0F});
                lt.Add((byte)(op==">"?0x8E:op=="<"?0x8D:op==">="?0x8C:op=="<="?0x8F:op=="=="?0x85:0x84));
                int p = lt.Count; lt.AddRange(BitConverter.GetBytes(0)); return p;
            }
            emitExpr(cd); lt.AddRange(new byte[]{0x48,0x85,0xC0,0x0F,0x84});
            int pz = lt.Count; lt.AddRange(BitConverter.GetBytes(0)); return pz;
        };
        emitCondF = delegate(string cd) {
            cd = StripOuterParens(cd);
            string[] ors = SplitTopCond(cd, "||");
            if (ors.Length > 1) {
                List<int> tt = new List<int>();
                for (int k = 0; k < ors.Length; k++) {
                    int f = emitCondF(ors[k]);
                    if (k < ors.Length - 1) { lt.Add(0xE9); tt.Add(lt.Count); lt.AddRange(BitConverter.GetBytes(0)); p32(f, lt.Count); }
                    else { for (int j = 0; j < tt.Count; j++) p32(tt[j], lt.Count); return f; }
                }
            }
            string[] ands = SplitTopCond(cd, "&&");
            if (ands.Length > 1) {
                List<int> tf = new List<int>();
                for (int k = 0; k < ands.Length; k++) tf.Add(emitSingleC(ands[k]));
                lt.Add(0xE9); int ok = lt.Count; lt.AddRange(BitConverter.GetBytes(0));
                for (int j = 0; j < tf.Count; j++) p32(tf[j], lt.Count);
                lt.Add(0xE9); int pa = lt.Count; lt.AddRange(BitConverter.GetBytes(0));
                p32(ok, lt.Count); return pa;
            }
            return emitSingleC(cd);
        };

        if (freestanding && hasKmain) {
            lt.Add(0xE8);
            eFnPatch["kmain"] = new List<int>(); eFnPatch["kmain"].Add(lt.Count); lt.AddRange(BitConverter.GetBytes(0));
            lt.AddRange(new byte[]{0xF4, 0xEB, 0xFD});
        } else if (!freestanding) {
            sysWrite("ompivec 3.0.0 linux elf64 (no-libc x86-64) - " + fileName + "\n");
        }

        Stack<BlockInfo> eblks = new Stack<BlockInfo>();
        for (int ei = 0; ei < oL.Count; ei++) {
            string ol = DesugarStmt(oL[ei].Trim());
            if (ol.Length == 0) continue;
            if (ol.StartsWith("fn ") || ol.StartsWith("export fn ")) {
                string fh = (ol.StartsWith("export fn ") ? ol.Substring(10) : ol.Substring(3)).Replace("{", "").Trim();
                int fop = fh.IndexOf('('), fcp = fh.LastIndexOf(')');
                string nm = (fop > 0 ? fh.Substring(0, fop) : fh).Trim();
                string pStr = (fop > 0 && fcp > fop + 1) ? fh.Substring(fop + 1, fcp - fop - 1).Trim() : "";
                lt.Add(0xE9); int skipP = lt.Count; lt.AddRange(BitConverter.GetBytes(0));
                while ((lt.Count & 15) != 0) lt.Add(0x90);
                int fnOff = lt.Count; eFnOff[nm] = fnOff;
                if (eFnPatch.ContainsKey(nm)) { foreach (int fp in eFnPatch[nm]) p32(fp, fnOff); eFnPatch.Remove(nm); }
                lt.AddRange(new byte[]{0x55, 0x48, 0x89, 0xE5, 0x48, 0x81, 0xEC, 0x00, 0x01, 0x00, 0x00});
                curLoc = new Dictionary<string, int>(); nextLocOff = 8;
                if (pStr.Length > 0) {
                    string[] pns = SplitArgs(pStr);
                    byte[][] stReg = new byte[][]{
                        new byte[]{0x48,0x89,0x7D}, new byte[]{0x48,0x89,0x75}, new byte[]{0x48,0x89,0x55},
                        new byte[]{0x48,0x89,0x4D}, new byte[]{0x4C,0x89,0x45}, new byte[]{0x4C,0x89,0x4D}
                    };
                    for (int pi = 0; pi < pns.Length && pi < 6; pi++) {
                        curLoc[pns[pi].Trim()] = nextLocOff;
                        lt.AddRange(stReg[pi]); lt.Add((byte)(256 - nextLocOff));
                        nextLocOff += 8;
                    }
                }
                eblks.Push(new BlockInfo("fn", skipP, 0, 0));
            } else if (ol == "return" || ol.StartsWith("return ")) {
                if (ol.StartsWith("return ")) emitExpr(ol.Substring(7).Trim());
                else lt.AddRange(new byte[]{0x31, 0xC0});
                lt.AddRange(new byte[]{0x48, 0x89, 0xEC, 0x5D, 0xC3});
            } else if (ol == "asm {" || ol == "asm{") {
                List<string> ab = new List<string>();
                while (++ei < oL.Count && oL[ei].Trim() != "}") ab.Add(oL[ei]);
                Dictionary<string, int> vmap = new Dictionary<string, int>();
                foreach (KeyValuePair<string, ulong> kv in gvars) vmap[kv.Key] = (int)kv.Value;
                InlineAsmX64.Assemble(ab, lt, (int)TEXT_VA, vmap, null);
            } else if (ol.StartsWith("syscall(")) {
                emitSysCall(ol.Substring(8, ol.Length - 9), "syscall");
            } else if (ol.StartsWith("call ")) {
                string ch = ol.Substring(5).Trim(); int cop = ch.IndexOf('('), ccp = ch.LastIndexOf(')');
                string nm = (cop > 0 ? ch.Substring(0, cop) : ch).Trim();
                emitSysCall((cop > 0 && ccp > cop + 1) ? ch.Substring(cop + 1, ccp - cop - 1) : "", nm);
            } else if (ol.StartsWith("mem_w8(") || ol.StartsWith("mem_w16(") || ol.StartsWith("mem_w32(") || ol.StartsWith("mem_w64(")) {
                int opw = ol.IndexOf('('); string[] ps = SplitArgs(ol.Substring(opw + 1, ol.Length - opw - 2));
                emitExpr(ps[0]); lt.Add(0x50); emitExpr(ps[1]); lt.Add(0x59);
                if (ol.StartsWith("mem_w8(")) lt.AddRange(new byte[]{0x88,0x01});
                else if (ol.StartsWith("mem_w16(")) lt.AddRange(new byte[]{0x66,0x89,0x01});
                else if (ol.StartsWith("mem_w32(")) lt.AddRange(new byte[]{0x89,0x01});
                else lt.AddRange(new byte[]{0x48,0x89,0x01});
            } else if (ol.StartsWith("emit ")) {
                string arg = ol.Substring(5).Trim();
                if (arg.StartsWith("\"") && arg.EndsWith("\"")) sysWrite(UnescapeStr(arg.Substring(1, arg.Length - 2), false));
                else { emitExpr(arg); emitPrintRax(); }
            } else if (ol.StartsWith("while ")) {
                int st = lt.Count, ex = emitCondF(ol.Substring(6).Replace("{", "").Trim());
                eblks.Push(new BlockInfo("while", st, ex, 0));
            } else if (ol.StartsWith("if ")) {
                int sk = emitCondF(ol.Substring(3).Replace("{", "").Trim());
                eblks.Push(new BlockInfo("if", sk, 0, 0));
            } else if (ol == "break") {
                foreach (BlockInfo bk in eblks) if (bk.Kind == "while") { lt.Add(0xE9); bk.BreakPatches.Add(lt.Count); lt.AddRange(BitConverter.GetBytes(0)); break; }
            } else if (ol == "continue") {
                foreach (BlockInfo bk in eblks) if (bk.Kind == "while") { lt.Add(0xE9); lt.AddRange(BitConverter.GetBytes(bk.StartOrPatch - (lt.Count + 4))); break; }
            } else if (ol == "}") {
                if (eblks.Count == 0) continue;
                BlockInfo b = eblks.Pop();
                if (b.Kind == "while") {
                    lt.Add(0xE9); lt.AddRange(BitConverter.GetBytes(b.StartOrPatch - (lt.Count + 4)));
                    p32(b.ExitPatch, lt.Count);
                    foreach (int bp in b.BreakPatches) p32(bp, lt.Count);
                } else if (b.Kind == "if" && ei + 1 < oL.Count && oL[ei + 1].Trim().StartsWith("else") && oL[ei + 1].Trim().EndsWith("{")) {
                    lt.Add(0xE9); int ep = lt.Count; lt.AddRange(BitConverter.GetBytes(0));
                    p32(b.StartOrPatch, lt.Count); eblks.Push(new BlockInfo("else", ep, 0, 0)); ei++;
                } else if (b.Kind == "fn") {
                    lt.AddRange(new byte[]{0x31,0xC0,0x48,0x89,0xEC,0x5D,0xC3});
                    p32(b.StartOrPatch, lt.Count); curLoc = null;
                } else p32(b.StartOrPatch, lt.Count);
            } else if (ol.StartsWith("i64 ") || ol.IndexOf('=') > 0) {
                bool decl = ol.StartsWith("i64 ");
                string body = decl ? ol.Substring(4).Trim() : ol;
                int eq = body.IndexOf('=');
                if (eq > 0 && IsSimpleIdent(body.Substring(0, eq).Trim())) {
                    string vn = body.Substring(0, eq).Trim();
                    emitExpr(body.Substring(eq + 1));
                    emitStoreVar(vn, decl);
                }
            }
        }
        if (freestanding) lt.AddRange(new byte[]{0xF4, 0xEB, 0xFD});
        else lt.AddRange(new byte[]{0xB8, 60, 0, 0, 0, 0x31, 0xFF, 0x0F, 0x05});
        if (lt.Count > TEXT_MAX) throw new Exception("elf64 .text exceeded 36KB");
        Array.Copy(lt.ToArray(), 0, elf, TEXT_OFF, lt.Count);
        return elf;
    }
}