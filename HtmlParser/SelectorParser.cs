using System.Globalization;
using System.Text;

namespace HtmlParser;

public static partial class Selectors
{
    static List<Complex> ParseSelectorList(string input, bool relative)
    {
        var p = new SelectorParser(input, relative);
        var list = p.ParseList();
        p.ExpectEnd();
        return list;
    }

    /// <summary>A hand-written parser for the selector grammar; pseudo-elements are rejected.</summary>
    sealed class SelectorParser
    {
        readonly string s;
        readonly bool relative;
        int i;

        public SelectorParser(string input, bool relative) { s = input; this.relative = relative; }

        char Cur => s[i];
        bool End => i >= s.Length;
        void Fail(string what) => throw new SelectorException($"{what} at offset {i} in \"{s}\"");

        public void ExpectEnd()
        {
            SkipWs();
            if (!End) Fail($"unexpected '{Cur}'");
        }

        public List<Complex> ParseList()
        {
            var alternatives = new List<Complex> { ParseComplex() };
            while (true)
            {
                SkipWs();
                if (End || Cur != ',') break;
                i++;
                alternatives.Add(ParseComplex());
            }
            return alternatives;
        }

        Complex ParseComplex()
        {
            var steps = new List<(Comb, Compound)>();
            SkipWs();

            if (relative)
            {
                // A relative selector (the argument of :has) is anchored at :scope.
                var lead = TryCombinator() ?? Comb.Descendant;
                steps.Add((Comb.Descendant, new Compound(new List<Simple> { new AnchorSel() })));
                steps.Add((lead, ParseCompound()));
            }
            else steps.Add((Comb.Descendant, ParseCompound()));

            while (true)
            {
                var comb = TryCombinator();
                if (comb is null) break;
                steps.Add((comb.Value, ParseCompound()));
            }
            return new Complex(steps);
        }

        Comb? TryCombinator()
        {
            var start = i;
            var sawWs = SkipWs();

            if (!End && Cur is '>' or '+' or '~')
            {
                var c = Cur;
                i++;
                SkipWs();
                return c switch { '>' => Comb.Child, '+' => Comb.NextSibling, _ => Comb.SubsequentSibling };
            }
            if (sawWs && !End && Cur != ',') return Comb.Descendant;

            i = start;
            return null;
        }

        Compound ParseCompound()
        {
            var parts = new List<Simple>();

            // An optional type or universal selector, with an optional namespace prefix.
            if (!End && (IsNameStart(Cur) || Cur == '*' || Cur == '|' || Cur == '\\'))
            {
                string? prefix = null, name;
                var anyNs = false;

                if (Cur == '|') { i++; name = ReadNameOrStar(); }
                else
                {
                    var first = ReadNameOrStar();
                    if (!End && Cur == '|' && (i + 1 >= s.Length || s[i + 1] != '='))
                    {
                        i++;
                        prefix = first;
                        name = ReadNameOrStar();
                        anyNs = prefix == "*";
                    }
                    else { name = first; anyNs = true; }      // no prefix: any namespace
                }

                parts.Add(new TypeSel(name == "*" ? null : name, anyNs ? null : ResolvePrefix(prefix), anyNs));
            }

            while (!End)
            {
                switch (Cur)
                {
                    case '#': i++; parts.Add(new IdSel(ReadIdent())); continue;
                    case '.': i++; parts.Add(new ClassSel(ReadIdent())); continue;
                    case '[': parts.Add(ParseAttr()); continue;
                    case ':': parts.Add(ParsePseudo()); continue;
                }
                break;
            }

            if (parts.Count == 0) Fail("expected a selector");
            return new Compound(parts);
        }

        string? ResolvePrefix(string? prefix)
        {
            if (prefix is null) return null;                  // "|name": no namespace
            if (Prefixes.TryGetValue(prefix, out var ns)) return ns;
            throw new SelectorException($"unknown namespace prefix \"{prefix}\"");
        }

        Simple ParseAttr()
        {
            i++;                                              // '['
            SkipWs();

            string? prefix = null;
            var anyNs = false;
            string name;

            if (Cur == '|') { i++; name = ReadIdent(); }
            else
            {
                var first = Cur == '*' ? ReadNameOrStar() : ReadIdent();
                if (!End && Cur == '|' && (i + 1 >= s.Length || s[i + 1] != '='))
                {
                    i++;
                    prefix = first;
                    anyNs = prefix == "*";
                    name = ReadIdent();
                }
                else
                {
                    if (first == "*") Fail("expected an attribute name");
                    name = first;                             // no prefix: attribute with no namespace
                }
            }

            SkipWs();
            if (End) Fail("unterminated attribute selector");

            var op = "";
            if (Cur != ']')
            {
                op = Cur switch
                {
                    '=' => "=",
                    '~' or '|' or '^' or '$' or '*' when i + 1 < s.Length && s[i + 1] == '=' => s.Substring(i, 2),
                    _ => "",
                };
                if (op == "") Fail("expected an attribute operator");
                i += op.Length;
                SkipWs();
            }

            var value = "";
            var flag = '\0';
            if (op != "")
            {
                value = End ? "" : Cur is '"' or '\'' ? ReadString() : ReadIdent();
                SkipWs();
                if (!End && Cur is 'i' or 'I' or 's' or 'S')
                {
                    flag = char.ToLowerInvariant(Cur);
                    i++;
                    SkipWs();
                }
            }

            if (End || Cur != ']') Fail("expected ']'");
            i++;
            return new AttrSel(name, anyNs ? null : ResolvePrefix(prefix), anyNs, op, value, flag);
        }

        Simple ParsePseudo()
        {
            i++;                                              // ':'
            if (!End && Cur == ':') throw new SelectorException("pseudo-elements are not supported");

            var name = ReadIdent().ToLowerInvariant();
            if (End || Cur != '(') return new PseudoSel(name, null, 0, 0, null);

            var args = ReadArgs();
            switch (name)
            {
                case "not" or "is" or "where" or "matches" or "any":
                    return new PseudoSel(name, ParseSelectorList(args, relative: false), 0, 0, null);

                case "has":
                    return new PseudoSel(name, ParseSelectorList(args, relative: true), 0, 0, null);

                case "nth-child" or "nth-last-child":
                {
                    var (nth, of) = SplitOf(args);
                    var (a, b) = ParseNth(nth);
                    return new PseudoSel(name, null, a, b,
                        of is null ? null : ParseSelectorList(of, relative: false));
                }

                case "nth-of-type" or "nth-last-of-type":
                {
                    var (a, b) = ParseNth(args);
                    return new PseudoSel(name, null, a, b, null);
                }

                case "lang":
                    return new LangSel(new SelectorParser(args, relative: false).ParseLanguageRanges());

                default:
                    throw new SelectorException($"unsupported functional pseudo-class :{name}()");
            }
        }

        /// <summary>The argument of :lang(): a comma-separated list of identifiers or strings ("*-CH" needs quotes).</summary>
        List<string> ParseLanguageRanges()
        {
            var ranges = new List<string>();
            while (true)
            {
                SkipWs();
                if (End) Fail("expected a language range");
                ranges.Add(Cur is '"' or '\'' ? ReadString() : ReadIdent());
                SkipWs();
                if (End) return ranges;
                if (Cur != ',') Fail("expected ','");
                i++;
            }
        }

        // ---- lexer helpers --------------------------------------------------------------------------

        bool SkipWs()
        {
            var start = i;
            while (!End && Cur is ' ' or '\t' or '\n' or '\r' or '\f') i++;
            return i > start;
        }

        static bool IsNameStart(char c) => char.IsLetter(c) || c == '_' || c == '-' || c > 0x7F;
        static bool IsNameChar(char c) => char.IsLetterOrDigit(c) || c == '_' || c == '-' || c > 0x7F;

        string ReadNameOrStar()
        {
            if (!End && Cur == '*') { i++; return "*"; }
            return ReadIdent();
        }

        string ReadIdent()
        {
            var sb = new StringBuilder();
            while (!End)
            {
                if (Cur == '\\') { sb.Append(ReadEscape()); continue; }
                if (!IsNameChar(Cur)) break;
                sb.Append(Cur);
                i++;
            }
            if (sb.Length == 0) Fail("expected an identifier");
            return sb.ToString();
        }

        string ReadEscape()
        {
            i++;                                              // '\'
            if (End) return "\uFFFD";

            if (Uri.IsHexDigit(Cur))
            {
                var hex = new StringBuilder();
                while (!End && hex.Length < 6 && Uri.IsHexDigit(Cur)) { hex.Append(Cur); i++; }
                if (!End && Cur is ' ' or '\t' or '\n' or '\r' or '\f') i++;
                var code = int.Parse(hex.ToString(), NumberStyles.HexNumber);
                return code is 0 or > 0x10FFFF || (code is >= 0xD800 and <= 0xDFFF)
                    ? "\uFFFD" : char.ConvertFromUtf32(code);
            }

            var c = Cur;
            i++;
            return c.ToString();
        }

        string ReadString()
        {
            var quote = Cur;
            i++;
            var sb = new StringBuilder();
            while (!End && Cur != quote)
            {
                if (Cur == '\\')
                {
                    if (i + 1 < s.Length && s[i + 1] == '\n') { i += 2; continue; }   // escaped newline
                    sb.Append(ReadEscape());
                    continue;
                }
                sb.Append(Cur);
                i++;
            }
            if (End) Fail("unterminated string");
            i++;
            return sb.ToString();
        }

        /// <summary>Reads the balanced text inside a functional pseudo-class, excluding the parentheses.</summary>
        string ReadArgs()
        {
            i++;                                              // '('
            var start = i;
            var depth = 1;
            while (!End && depth > 0)
            {
                switch (Cur)
                {
                    case '\'' or '"': ReadString(); continue;
                    case '\\': ReadEscape(); continue;
                    case '(': depth++; break;
                    case ')': depth--; break;
                }
                i++;
            }
            if (depth > 0) Fail("unterminated '('");
            return s[start..(i - 1)];
        }

        /// <summary>Splits "2n+1 of .cls" into its An+B part and the "of" selector list, if present.</summary>
        static (string Nth, string? Of) SplitOf(string args)
        {
            for (var k = 0; k + 1 < args.Length; k++)
            {
                if (char.ToLowerInvariant(args[k]) != 'o' || char.ToLowerInvariant(args[k + 1]) != 'f') continue;
                var beforeOk = k == 0 || args[k - 1] is ' ' or '\t' or '\n' or '\r' or '\f';
                var afterOk = k + 2 >= args.Length || args[k + 2] is ' ' or '\t' or '\n' or '\r' or '\f';
                if (beforeOk && afterOk) return (args[..k], args[(k + 2)..]);
            }
            return (args, null);
        }

        static bool IsDigit(char c) => c is >= '0' and <= '9';

        static (int A, int B) ParseNth(string text)
        {
            var t = text.Trim().ToLowerInvariant().Replace(" ", "").Replace("\t", "").Replace("\n", "");
            if (t is "odd") return (2, 1);
            if (t is "even") return (2, 0);
            if (t.Length == 0) throw new SelectorException("expected an An+B expression");

            var pos = 0;
            var sign = 1;
            if (t[pos] is '+' or '-') { sign = t[pos] == '-' ? -1 : 1; pos++; }

            var digits = new StringBuilder();
            while (pos < t.Length && IsDigit(t[pos])) { digits.Append(t[pos]); pos++; }

            if (pos < t.Length && t[pos] == 'n')
            {
                pos++;
                var a = digits.Length == 0 ? sign : sign * int.Parse(digits.ToString());

                if (pos >= t.Length) return (a, 0);
                if (t[pos] is not ('+' or '-')) throw new SelectorException($"bad An+B expression \"{text}\"");
                var bSign = t[pos] == '-' ? -1 : 1;
                pos++;

                var bDigits = new StringBuilder();
                while (pos < t.Length && IsDigit(t[pos])) { bDigits.Append(t[pos]); pos++; }
                if (bDigits.Length == 0 || pos != t.Length) throw new SelectorException($"bad An+B expression \"{text}\"");
                return (a, bSign * int.Parse(bDigits.ToString()));
            }

            if (digits.Length == 0 || pos != t.Length) throw new SelectorException($"bad An+B expression \"{text}\"");
            return (0, sign * int.Parse(digits.ToString()));
        }
    }
}
