using System;
using System.Diagnostics;
using System.IO;
using System.Text;

class L {
    static string QuoteArg(string s) {
        return "\"" + s.Replace("\"", "\\\"") + "\"";
    }
    static void Main(string[] a) {
        if (a.Length < 1) return;
        string omp = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ompivec.exe");
        if (!File.Exists(omp)) return;
        string target = a[0].TrimEnd('\\');
        if (!File.Exists(target)) return;
        StringBuilder args = new StringBuilder();
        args.Append("--run-omc ");
        args.Append(QuoteArg(target));
        for (int i = 1; i < a.Length; i++) {
            args.Append(' ');
            args.Append(QuoteArg(a[i]));
        }
        try {
            ProcessStartInfo p = new ProcessStartInfo(omp, args.ToString());
            p.UseShellExecute = false;
            p.CreateNoWindow = true;
            Process.Start(p);
        } catch { }
    }
}