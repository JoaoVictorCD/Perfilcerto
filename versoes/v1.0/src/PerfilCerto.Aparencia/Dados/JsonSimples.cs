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
    // Leitor de JSON pequeno: objetos, listas, textos, numeros, true, false e null
    static class JsonSimples
    {
        public static object Ler(string s)
        {
            int i = 0;
            object v = Valor(s, ref i);
            Espacos(s, ref i);
            if (i != s.Length) throw new FormatException("sobrou texto depois do JSON");
            return v;
        }

        static void Espacos(string s, ref int i)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        }

        static void Esperar(string s, ref int i, char c)
        {
            if (i >= s.Length || s[i] != c) throw new FormatException("esperava " + c);
            i++;
        }

        static bool Palavra(string s, ref int i, string p)
        {
            if (i + p.Length > s.Length || string.CompareOrdinal(s, i, p, 0, p.Length) != 0) return false;
            i += p.Length;
            return true;
        }

        static object Valor(string s, ref int i)
        {
            Espacos(s, ref i);
            if (i >= s.Length) throw new FormatException("JSON incompleto");
            char c = s[i];
            if (c == '{')
            {
                var d = new Dictionary<string, object>();
                i++;
                Espacos(s, ref i);
                if (i < s.Length && s[i] == '}') { i++; return d; }
                while (true)
                {
                    Espacos(s, ref i);
                    string k = Texto(s, ref i);
                    Espacos(s, ref i);
                    Esperar(s, ref i, ':');
                    d[k] = Valor(s, ref i);
                    Espacos(s, ref i);
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    Esperar(s, ref i, '}');
                    return d;
                }
            }
            if (c == '[')
            {
                var l = new List<object>();
                i++;
                Espacos(s, ref i);
                if (i < s.Length && s[i] == ']') { i++; return l; }
                while (true)
                {
                    l.Add(Valor(s, ref i));
                    Espacos(s, ref i);
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    Esperar(s, ref i, ']');
                    return l;
                }
            }
            if (c == '"') return Texto(s, ref i);
            if (Palavra(s, ref i, "true")) return true;
            if (Palavra(s, ref i, "false")) return false;
            if (Palavra(s, ref i, "null")) return null;
            int ini = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
            if (i == ini) throw new FormatException("valor desconhecido");
            return double.Parse(s.Substring(ini, i - ini), NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        static string Texto(string s, ref int i)
        {
            Esperar(s, ref i, '"');
            var sb = new StringBuilder();
            while (true)
            {
                if (i >= s.Length) throw new FormatException("texto sem fim");
                char c = s[i++];
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                if (i >= s.Length) throw new FormatException("texto sem fim");
                char e = s[i++];
                switch (e)
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'u':
                        if (i + 4 > s.Length) throw new FormatException("texto sem fim");
                        sb.Append((char)Convert.ToInt32(s.Substring(i, 4), 16));
                        i += 4;
                        break;
                    default: sb.Append(e); break; // \" \\ \/
                }
            }
        }
    }
}
