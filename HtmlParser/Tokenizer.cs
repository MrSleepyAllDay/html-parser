using System.Text;

namespace HtmlParser;

public enum TokenKind { Doctype, StartTag, EndTag, Comment, ProcessingInstruction, Character, Eof }

/// <summary>
/// Doctype: Data = name ("" when missing); PublicId / SystemId = null when missing.
/// Tags: Data = lowercase name. Comment / Character: Data = text.
/// ProcessingInstruction: Data = target, InstructionData = data.
/// </summary>
public readonly record struct Token(
    TokenKind Kind, string Data = "", bool SelfClosing = false,
    List<(string Name, string Value)>? Attrs = null,
    string? PublicId = null, string? SystemId = null, bool ForceQuirks = false,
    string InstructionData = "");

// One member per state in https://html.spec.whatwg.org/multipage/parsing.html#tokenization
public enum State
{
    Data, Rcdata, Rawtext, ScriptData, Plaintext,
    TagOpen, EndTagOpen, TagName,
    RcdataLessThanSign, RcdataEndTagOpen, RcdataEndTagName,
    RawtextLessThanSign, RawtextEndTagOpen, RawtextEndTagName,
    ScriptDataLessThanSign, ScriptDataEndTagOpen, ScriptDataEndTagName,
    ScriptDataEscapeStart, ScriptDataEscapeStartDash,
    ScriptDataEscaped, ScriptDataEscapedDash, ScriptDataEscapedDashDash,
    ScriptDataEscapedLessThanSign, ScriptDataEscapedEndTagOpen, ScriptDataEscapedEndTagName,
    ScriptDataDoubleEscapeStart,
    ScriptDataDoubleEscaped, ScriptDataDoubleEscapedDash, ScriptDataDoubleEscapedDashDash,
    ScriptDataDoubleEscapedLessThanSign, ScriptDataDoubleEscapeEnd,
    BeforeAttributeName, AttributeName, AfterAttributeName, BeforeAttributeValue,
    AttributeValueDoubleQuoted, AttributeValueSingleQuoted, AttributeValueUnquoted,
    AfterAttributeValueQuoted, SelfClosingStartTag,
    BogusComment, MarkupDeclarationOpen,
    CommentStart, CommentStartDash, Comment, CommentLessThanSign, CommentLessThanSignBang,
    CommentLessThanSignBangDash, CommentLessThanSignBangDashDash, CommentEndDash, CommentEnd, CommentEndBang,
    Doctype, BeforeDoctypeName, DoctypeName, AfterDoctypeName,
    AfterDoctypePublicKeyword, BeforeDoctypePublicIdentifier,
    DoctypePublicIdentifierDoubleQuoted, DoctypePublicIdentifierSingleQuoted,
    AfterDoctypePublicIdentifier, BetweenDoctypePublicAndSystemIdentifiers,
    AfterDoctypeSystemKeyword, BeforeDoctypeSystemIdentifier,
    DoctypeSystemIdentifierDoubleQuoted, DoctypeSystemIdentifierSingleQuoted,
    AfterDoctypeSystemIdentifier, BogusDoctype,
    CdataSection, CdataSectionBracket, CdataSectionEnd,
    ProcessingInstructionOpen, ProcessingInstructionTarget, AfterProcessingInstructionTarget,
    ProcessingInstructionData, ProcessingInstructionQuestionable,
    CharacterReference, NamedCharacterReference, AmbiguousAmpersand,
    NumericCharacterReference, HexadecimalCharacterReferenceStart,
    HexadecimalCharacterReference, DecimalCharacterReference, NumericCharacterReferenceEnd,
}

public sealed class Tokenizer
{
    // ---- public surface for the tree builder -------------------------------------------------

    public List<string> Errors { get; } = new();

    /// <summary>The tree builder switches this after start tags (RCDATA, RAWTEXT, script data, PLAINTEXT).</summary>
    public State State { get => state; set => state = value; }

    /// <summary>Last start tag emitted; decides which end tag closes RCDATA / RAWTEXT / script data.</summary>
    public string LastStartTag { get; set; } = "";

    /// <summary>Set to true while the adjusted current node is not in the HTML namespace (SVG / MathML),
    /// otherwise "&lt;![CDATA[" becomes a bogus comment.</summary>
    public bool AllowCdata { get; set; }

    // ---- named character references (load entities.json from the spec as an embedded resource) ----

    static readonly Dictionary<string, string> Entities = LoadEntities();   // "amp;" and legacy "amp" → "&"
    static readonly int MaxEntityLength = Entities.Keys.Max(k => k.Length);

    static Dictionary<string, string> LoadEntities()
    {
        using var stream = typeof(Tokenizer).Assembly.GetManifestResourceStream("entities.json")
            ?? throw new InvalidOperationException(
                "entities.json is not embedded in this assembly; take it from https://html.spec.whatwg.org/entities.json");
        using var reader = new StreamReader(stream);
        return ParseEntities(reader.ReadToEnd());
    }

    /// <summary>
    /// Reads the spec's entities.json ({"&amp;amp;": {"codepoints": [38], "characters": "&amp;"}, ...}).
    /// Hand-rolled, so the library needs no JSON dependency on any target framework.
    /// </summary>
    internal static Dictionary<string, string> ParseEntities(string json)
    {
        var entities = new Dictionary<string, string>(StringComparer.Ordinal);
        var i = json.IndexOf('{') + 1;

        while (i < json.Length)
        {
            while (i < json.Length && json[i] != '"' && json[i] != '}') i++;
            if (i >= json.Length || json[i] == '}') break;

            var name = ReadJsonString(json, ref i);                  // e.g. "&amp;"
            while (i < json.Length && json[i] != '{') i++;
            i++;

            string? characters = null;
            var depth = 1;
            while (i < json.Length && depth > 0)
            {
                if (json[i] == '"')
                {
                    var key = ReadJsonString(json, ref i);
                    if (depth == 1 && key == "characters")
                    {
                        while (i < json.Length && json[i] != '"') i++;
                        characters = ReadJsonString(json, ref i);
                    }
                    continue;
                }
                if (json[i] is '{' or '[') depth++;
                else if (json[i] is '}' or ']') depth--;
                i++;
            }

            if (name.Length > 1 && characters is not null) entities[name.Substring(1)] = characters;
        }

        return entities;
    }

    static string ReadJsonString(string s, ref int i)
    {
        var sb = new StringBuilder();
        i++;                                                         // the opening quote
        while (i < s.Length && s[i] != '"')
        {
            if (s[i] != '\\') { sb.Append(s[i]); i++; continue; }
            i++;
            var c = s[i];
            i++;
            if (c == 'u') { sb.Append((char)Convert.ToInt32(s.Substring(i, 4), 16)); i += 4; }
            else sb.Append(c switch { 'n' => '\n', 't' => '\t', 'r' => '\r', 'b' => '\b', 'f' => '\f', _ => c });
        }
        i++;                                                         // the closing quote
        return sb.ToString();
    }

    // Replacements for numeric references 0x80..0x9F (the spec's Windows-1252 table; unmapped slots stay as-is)
    const string C1 = "\u20AC\u0081\u201A\u0192\u201E\u2026\u2020\u2021\u02C6\u2030\u0160\u2039\u0152\u008D\u017D\u008F" +
                      "\u0090\u2018\u2019\u201C\u201D\u2022\u2013\u2014\u02DC\u2122\u0161\u203A\u0153\u009D\u017E\u0178";

    // ---- state ---------------------------------------------------------------------------------

    readonly InputStream input;
    long pos;
    State state = State.Data, returnState;
    readonly Queue<Token> output = new();
    readonly StringBuilder temp = new();            // the spec's "temporary buffer"

    // current tag
    TokenKind tagKind;
    readonly StringBuilder tagName = new(), attrName = new(), attrValue = new();
    List<(string Name, string Value)> attrs = new();
    bool selfClosing, attrOpen, attrDuplicate;

    // current comment / doctype / character reference
    readonly StringBuilder comment = new(), dtName = new(), piData = new();
    string piTarget = "";
    StringBuilder? dtPublic, dtSystem;               // null = missing
    bool forceQuirks;
    int charRefCode;

    public Tokenizer(string input) => this.input = new InputStream(InputStream.Normalize(input));

    /// <summary>Reads the input as it goes, so only a small window of it is in memory at a time.</summary>
    public Tokenizer(TextReader reader) => input = new InputStream(reader);

    public IEnumerable<Token> Run()
    {
        while (NextToken() is { } t)
        {
            yield return t;
            if (t.Kind == TokenKind.Eof) yield break;
        }
    }

    /// <summary>
    /// The next token, or null when a nested invocation (inside document.write) has reached the insertion
    /// point. The consumer may change State / AllowCdata between tokens: Step() only runs once the queue is empty.
    /// </summary>
    public Token? NextToken()
    {
        while (output.Count == 0)
        {
            var (atPos, atState) = (pos, state);
            try { Step(); }
            catch (InputStream.NeedInput)
            {
                // Lookahead never follows a change in a step, so restoring these two undoes it.
                (pos, state) = (atPos, atState);
                return null;
            }
        }
        return output.Dequeue();
    }

    internal InputStream Input => input;

    /// <summary>The position of the next input character.</summary>
    internal long Position => pos;

    // ---- character classes ---------------------------------------------------------------------

    static bool IsWs(int c) => c is '\t' or '\n' or '\f' or ' ';
    static bool IsUpper(int c) => c is >= 'A' and <= 'Z';
    static bool IsAlpha(int c) => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z';
    static bool IsDigit(int c) => c is >= '0' and <= '9';
    static bool IsAlnum(int c) => IsAlpha(c) || IsDigit(c);
    static bool IsHex(int c) => IsDigit(c) || c is >= 'a' and <= 'f' or >= 'A' and <= 'F';
    static char Lower(int c) => (char)(IsUpper(c) ? c + 32 : c);     // ASCII only, as the spec requires

    // ---- input / output helpers ----------------------------------------------------------------

    long checkedUpTo;   // characters before this position were already checked, so reconsuming never re-reports

    int Next()   // -1 = EOF
    {
        // Nothing looks further back than one reconsumed character and the surrogate check's one before it.
        input.Discard(pos - 2);
        var c = input.CharAt(pos);
        if (c >= 0 && pos >= checkedUpTo) { CheckInputChar(pos); checkedUpTo = pos + 1; }
        pos++;
        return c;
    }

    void CheckInputChar(long i)   // spec: "Preprocessing the input stream"
    {
        var c = input.CharAt(i);
        if (char.IsHighSurrogate((char)c) && input.CharAt(i + 1) is var low and >= 0 && char.IsLowSurrogate((char)low))
            c = char.ConvertToUtf32((char)c, (char)low);
        else if (char.IsLowSurrogate((char)c) && i > 0 && char.IsHighSurrogate((char)input.CharAt(i - 1)))
            return;   // second half of a pair, already judged with the first
        if (char.IsSurrogate((char)c)) Error("surrogate-in-input-stream");
        else if (c is >= 0xFDD0 and <= 0xFDEF || (c & 0xFFFE) == 0xFFFE) Error("noncharacter-in-input-stream");
        else if (c is <= 0x1F or >= 0x7F and <= 0x9F && !IsWs(c) && c != 0) Error("control-character-in-input-stream");
    }
    void Reconsume() => pos--;

    bool Match(string s, StringComparison cmp = StringComparison.Ordinal)
    {
        if (!input.Matches(pos, s, cmp)) return false;
        pos += s.Length;
        return true;
    }

    void Error(string code) => Errors.Add(code);
    void Emit(Token t) => output.Enqueue(t);
    void EmitChar(int c) => Emit(new(TokenKind.Character, ((char)c).ToString()));
    void EmitText(string s) { foreach (var ch in s) EmitChar(ch); }
    void EmitEof() => Emit(new(TokenKind.Eof));
    void EofIn(string code) { Error(code); EmitEof(); }
    void EmitComment() => Emit(new(TokenKind.Comment, comment.ToString()));

    // NUL / EOF / anything else, for the content states that never change state on their own
    void PlainText(int c)
    {
        if (c == -1) EmitEof();
        else { if (c == 0) { Error("unexpected-null-character"); c = 0xFFFD; } EmitChar(c); }
    }

    // Same, for the script data escaped / double escaped states (EOF is an error there; state becomes `back`)
    void ScriptText(int c, State back)
    {
        if (c == -1) EofIn("eof-in-script-html-comment-like-text");
        else { state = back; if (c == 0) { Error("unexpected-null-character"); c = 0xFFFD; } EmitChar(c); }
    }

    // ---- tags ----------------------------------------------------------------------------------

    void NewTag(TokenKind kind) { tagKind = kind; tagName.Clear(); attrs = new(); selfClosing = attrOpen = false; }

    void StartAttr() { FlushAttr(); attrName.Clear(); attrValue.Clear(); attrOpen = true; attrDuplicate = false; }

    void EndAttrName()   // called when the attribute name state is left
    {
        var n = attrName.ToString();
        if (attrs.Exists(a => a.Name == n)) { Error("duplicate-attribute"); attrDuplicate = true; }
    }

    void FlushAttr()
    {
        if (attrOpen && !attrDuplicate) attrs.Add((attrName.ToString(), attrValue.ToString()));
        attrOpen = false;
    }

    void EmitTag()
    {
        FlushAttr();
        if (tagKind == TokenKind.EndTag)
        {
            if (attrs.Count > 0) Error("end-tag-with-attributes");
            if (selfClosing) Error("end-tag-with-trailing-solidus");
        }
        else LastStartTag = tagName.ToString();
        Emit(new(tagKind, tagName.ToString(), selfClosing, attrs));
    }

    bool IsAppropriateEndTag() => tagName.Length > 0 && tagName.ToString() == LastStartTag;

    // Shared by the RCDATA / RAWTEXT / script data / script data escaped "end tag name" states
    void RawEndTagName(int c, State fallback)
    {
        if (IsWs(c) && IsAppropriateEndTag()) state = State.BeforeAttributeName;
        else if (c == '/' && IsAppropriateEndTag()) state = State.SelfClosingStartTag;
        else if (c == '>' && IsAppropriateEndTag()) { state = State.Data; EmitTag(); }
        else if (IsAlpha(c)) { tagName.Append(Lower(c)); temp.Append((char)c); }
        else { EmitText("</" + temp); Reconsume(); state = fallback; }
    }

    // Shared by the double-quoted and single-quoted attribute value states
    void QuotedAttrValue(int c, char quote, State self)
    {
        if (c == quote) state = State.AfterAttributeValueQuoted;
        else if (c == '&') { returnState = self; state = State.CharacterReference; }
        else if (c == 0) { Error("unexpected-null-character"); attrValue.Append('\uFFFD'); }
        else if (c == -1) EofIn("eof-in-tag");
        else attrValue.Append((char)c);
    }

    // Shared by script data double escape start / end
    void DoubleEscape(int c, State onScript, State otherwise, State fallback)
    {
        if (IsWs(c) || c is '/' or '>') { state = temp.ToString() == "script" ? onScript : otherwise; EmitChar(c); }
        else if (IsAlpha(c)) { temp.Append(Lower(c)); EmitChar(c); }
        else { Reconsume(); state = fallback; }
    }

    // ---- processing instructions ---------------------------------------------------------------

    // "Convert the temporary buffer to a comment": the '?' that opened the construct becomes part of the comment
    void TempToComment() { comment.Clear().Append('?').Append(temp); }
    void EmitInstruction() => Emit(new(TokenKind.ProcessingInstruction, piTarget, InstructionData: piData.ToString()));

    // ---- doctype -------------------------------------------------------------------------------

    void NewDoctype() { dtName.Clear(); dtPublic = dtSystem = null; forceQuirks = false; }
    void EmitDoctype() => Emit(new(TokenKind.Doctype, dtName.ToString(),
        PublicId: dtPublic?.ToString(), SystemId: dtSystem?.ToString(), ForceQuirks: forceQuirks));
    void EndDoctype() { state = State.Data; EmitDoctype(); }
    void DoctypeError(string code) { Error(code); forceQuirks = true; }
    void EofInDoctype() { DoctypeError("eof-in-doctype"); EmitDoctype(); EmitEof(); }
    void BogusFrom(string code) { DoctypeError(code); Reconsume(); state = State.BogusDoctype; }

    // Shared by the four quoted DOCTYPE identifier states
    void DoctypeId(int c, StringBuilder sb, char quote, State after, string abruptError)
    {
        if (c == quote) state = after;
        else if (c == 0) { Error("unexpected-null-character"); sb.Append('\uFFFD'); }
        else if (c == '>') { DoctypeError(abruptError); EndDoctype(); }
        else if (c == -1) EofInDoctype();
        else sb.Append((char)c);
    }

    // ---- character references ------------------------------------------------------------------

    bool InAttribute => returnState is State.AttributeValueDoubleQuoted
                                     or State.AttributeValueSingleQuoted
                                     or State.AttributeValueUnquoted;

    // "Flush code points consumed as a character reference": into the attribute value or as character tokens
    void FlushRef(string s) { if (InAttribute) attrValue.Append(s); else EmitText(s); }

    void Accumulate(int radix, int digit) => charRefCode = Math.Min(charRefCode * radix + digit, 0x110000);

    (string Name, string Chars)? FindNamed()   // longest match wins; legacy names also exist without ';'
    {
        var ahead = input.Peek(pos, MaxEntityLength);
        for (var len = ahead.Length; len > 0; len--)
            if (Entities.TryGetValue(ahead.Substring(0, len), out var chars))
                return (ahead.Substring(0, len), chars);
        return null;
    }

    int FixCharRef(int code)
    {
        if (code == 0) { Error("null-character-reference"); return 0xFFFD; }
        if (code > 0x10FFFF) { Error("character-reference-outside-unicode-range"); return 0xFFFD; }
        if (code is >= 0xD800 and <= 0xDFFF) { Error("surrogate-character-reference"); return 0xFFFD; }
        if (code is >= 0xFDD0 and <= 0xFDEF || (code & 0xFFFE) == 0xFFFE) Error("noncharacter-character-reference");
        else if (code == 0x0D || (code is <= 0x1F or >= 0x7F and <= 0x9F) && !IsWs(code)) Error("control-character-reference");
        return code is >= 0x80 and <= 0x9F ? C1[code - 0x80] : code;
    }

    // ---- the state machine ---------------------------------------------------------------------

    void Step()
    {
        int c = Next();
        switch (state)
        {
            // ===== content ======================================================================
            case State.Data:
                if (c == '&') { returnState = State.Data; state = State.CharacterReference; }
                else if (c == '<') state = State.TagOpen;
                else if (c == -1) EmitEof();
                else { if (c == 0) Error("unexpected-null-character"); EmitChar(c); }   // NUL is emitted as-is here
                break;

            case State.Rcdata:
                if (c == '&') { returnState = State.Rcdata; state = State.CharacterReference; }
                else if (c == '<') state = State.RcdataLessThanSign;
                else PlainText(c);
                break;

            case State.Rawtext:
                if (c == '<') state = State.RawtextLessThanSign; else PlainText(c);
                break;

            case State.ScriptData:
                if (c == '<') state = State.ScriptDataLessThanSign; else PlainText(c);
                break;

            case State.Plaintext:
                PlainText(c);
                break;

            // ===== tags =========================================================================
            case State.TagOpen:
                if (c == '!') state = State.MarkupDeclarationOpen;
                else if (c == '/') state = State.EndTagOpen;
                else if (IsAlpha(c)) { NewTag(TokenKind.StartTag); Reconsume(); state = State.TagName; }
                else if (c == '?') { temp.Clear(); state = State.ProcessingInstructionOpen; }
                else if (c == -1) { Error("eof-before-tag-name"); EmitChar('<'); EmitEof(); }
                else { Error("invalid-first-character-of-tag-name"); EmitChar('<'); Reconsume(); state = State.Data; }
                break;

            case State.EndTagOpen:
                if (IsAlpha(c)) { NewTag(TokenKind.EndTag); Reconsume(); state = State.TagName; }
                else if (c == '>') { Error("missing-end-tag-name"); state = State.Data; }
                else if (c == -1) { Error("eof-before-tag-name"); EmitText("</"); EmitEof(); }
                else { Error("invalid-first-character-of-tag-name"); comment.Clear(); Reconsume(); state = State.BogusComment; }
                break;

            case State.TagName:
                if (IsWs(c)) state = State.BeforeAttributeName;
                else if (c == '/') state = State.SelfClosingStartTag;
                else if (c == '>') { state = State.Data; EmitTag(); }
                else if (c == -1) EofIn("eof-in-tag");
                else if (c == 0) { Error("unexpected-null-character"); tagName.Append('\uFFFD'); }
                else tagName.Append(Lower(c));
                break;

            // ===== RCDATA / RAWTEXT / script data end tags ======================================
            case State.RcdataLessThanSign:
                if (c == '/') { temp.Clear(); state = State.RcdataEndTagOpen; }
                else { EmitChar('<'); Reconsume(); state = State.Rcdata; }
                break;
            case State.RcdataEndTagOpen:
                if (IsAlpha(c)) { NewTag(TokenKind.EndTag); Reconsume(); state = State.RcdataEndTagName; }
                else { EmitText("</"); Reconsume(); state = State.Rcdata; }
                break;
            case State.RcdataEndTagName:
                RawEndTagName(c, State.Rcdata);
                break;

            case State.RawtextLessThanSign:
                if (c == '/') { temp.Clear(); state = State.RawtextEndTagOpen; }
                else { EmitChar('<'); Reconsume(); state = State.Rawtext; }
                break;
            case State.RawtextEndTagOpen:
                if (IsAlpha(c)) { NewTag(TokenKind.EndTag); Reconsume(); state = State.RawtextEndTagName; }
                else { EmitText("</"); Reconsume(); state = State.Rawtext; }
                break;
            case State.RawtextEndTagName:
                RawEndTagName(c, State.Rawtext);
                break;

            case State.ScriptDataLessThanSign:
                if (c == '/') { temp.Clear(); state = State.ScriptDataEndTagOpen; }
                else if (c == '!') { state = State.ScriptDataEscapeStart; EmitText("<!"); }
                else { EmitChar('<'); Reconsume(); state = State.ScriptData; }
                break;
            case State.ScriptDataEndTagOpen:
                if (IsAlpha(c)) { NewTag(TokenKind.EndTag); Reconsume(); state = State.ScriptDataEndTagName; }
                else { EmitText("</"); Reconsume(); state = State.ScriptData; }
                break;
            case State.ScriptDataEndTagName:
                RawEndTagName(c, State.ScriptData);
                break;

            // ===== script data escaped ("<!--" inside <script>) =================================
            case State.ScriptDataEscapeStart:
                if (c == '-') { state = State.ScriptDataEscapeStartDash; EmitChar('-'); }
                else { Reconsume(); state = State.ScriptData; }
                break;
            case State.ScriptDataEscapeStartDash:
                if (c == '-') { state = State.ScriptDataEscapedDashDash; EmitChar('-'); }
                else { Reconsume(); state = State.ScriptData; }
                break;

            case State.ScriptDataEscaped:
                if (c == '-') { state = State.ScriptDataEscapedDash; EmitChar('-'); }
                else if (c == '<') state = State.ScriptDataEscapedLessThanSign;
                else ScriptText(c, State.ScriptDataEscaped);
                break;
            case State.ScriptDataEscapedDash:
                if (c == '-') { state = State.ScriptDataEscapedDashDash; EmitChar('-'); }
                else if (c == '<') state = State.ScriptDataEscapedLessThanSign;
                else ScriptText(c, State.ScriptDataEscaped);
                break;
            case State.ScriptDataEscapedDashDash:
                if (c == '-') EmitChar('-');
                else if (c == '<') state = State.ScriptDataEscapedLessThanSign;
                else if (c == '>') { state = State.ScriptData; EmitChar('>'); }
                else ScriptText(c, State.ScriptDataEscaped);
                break;

            case State.ScriptDataEscapedLessThanSign:
                if (c == '/') { temp.Clear(); state = State.ScriptDataEscapedEndTagOpen; }
                else if (IsAlpha(c)) { temp.Clear(); EmitChar('<'); Reconsume(); state = State.ScriptDataDoubleEscapeStart; }
                else { EmitChar('<'); Reconsume(); state = State.ScriptDataEscaped; }
                break;
            case State.ScriptDataEscapedEndTagOpen:
                if (IsAlpha(c)) { NewTag(TokenKind.EndTag); Reconsume(); state = State.ScriptDataEscapedEndTagName; }
                else { EmitText("</"); Reconsume(); state = State.ScriptDataEscaped; }
                break;
            case State.ScriptDataEscapedEndTagName:
                RawEndTagName(c, State.ScriptDataEscaped);
                break;

            case State.ScriptDataDoubleEscapeStart:
                DoubleEscape(c, State.ScriptDataDoubleEscaped, State.ScriptDataEscaped, State.ScriptDataEscaped);
                break;

            case State.ScriptDataDoubleEscaped:
                if (c == '-') { state = State.ScriptDataDoubleEscapedDash; EmitChar('-'); }
                else if (c == '<') { state = State.ScriptDataDoubleEscapedLessThanSign; EmitChar('<'); }
                else ScriptText(c, State.ScriptDataDoubleEscaped);
                break;
            case State.ScriptDataDoubleEscapedDash:
                if (c == '-') { state = State.ScriptDataDoubleEscapedDashDash; EmitChar('-'); }
                else if (c == '<') { state = State.ScriptDataDoubleEscapedLessThanSign; EmitChar('<'); }
                else ScriptText(c, State.ScriptDataDoubleEscaped);
                break;
            case State.ScriptDataDoubleEscapedDashDash:
                if (c == '-') EmitChar('-');
                else if (c == '<') { state = State.ScriptDataDoubleEscapedLessThanSign; EmitChar('<'); }
                else if (c == '>') { state = State.ScriptData; EmitChar('>'); }
                else ScriptText(c, State.ScriptDataDoubleEscaped);
                break;
            case State.ScriptDataDoubleEscapedLessThanSign:
                if (c == '/') { temp.Clear(); state = State.ScriptDataDoubleEscapeEnd; EmitChar('/'); }
                else { Reconsume(); state = State.ScriptDataDoubleEscaped; }
                break;
            case State.ScriptDataDoubleEscapeEnd:
                DoubleEscape(c, State.ScriptDataEscaped, State.ScriptDataDoubleEscaped, State.ScriptDataDoubleEscaped);
                break;

            // ===== attributes ===================================================================
            case State.BeforeAttributeName:
                if (IsWs(c)) { }
                else if (c is '/' or '>' or -1) { Reconsume(); state = State.AfterAttributeName; }
                else if (c == '=') { Error("unexpected-equals-sign-before-attribute-name"); StartAttr(); attrName.Append('='); state = State.AttributeName; }
                else { StartAttr(); Reconsume(); state = State.AttributeName; }
                break;

            case State.AttributeName:
                if (IsWs(c) || c is '/' or '>' or -1) { EndAttrName(); Reconsume(); state = State.AfterAttributeName; }
                else if (c == '=') { EndAttrName(); state = State.BeforeAttributeValue; }
                else if (c == 0) { Error("unexpected-null-character"); attrName.Append('\uFFFD'); }
                else
                {
                    if (c is '"' or '\'' or '<') Error("unexpected-character-in-attribute-name");
                    attrName.Append(Lower(c));
                }
                break;

            case State.AfterAttributeName:
                if (IsWs(c)) { }
                else if (c == '/') state = State.SelfClosingStartTag;
                else if (c == '=') state = State.BeforeAttributeValue;
                else if (c == '>') { state = State.Data; EmitTag(); }
                else if (c == -1) EofIn("eof-in-tag");
                else { StartAttr(); Reconsume(); state = State.AttributeName; }
                break;

            case State.BeforeAttributeValue:
                if (IsWs(c)) { }
                else if (c == '"') state = State.AttributeValueDoubleQuoted;
                else if (c == '\'') state = State.AttributeValueSingleQuoted;
                else if (c == '>') { Error("missing-attribute-value"); state = State.Data; EmitTag(); }
                else { Reconsume(); state = State.AttributeValueUnquoted; }
                break;

            case State.AttributeValueDoubleQuoted:
                QuotedAttrValue(c, '"', State.AttributeValueDoubleQuoted);
                break;
            case State.AttributeValueSingleQuoted:
                QuotedAttrValue(c, '\'', State.AttributeValueSingleQuoted);
                break;

            case State.AttributeValueUnquoted:
                if (IsWs(c)) state = State.BeforeAttributeName;
                else if (c == '&') { returnState = State.AttributeValueUnquoted; state = State.CharacterReference; }
                else if (c == '>') { state = State.Data; EmitTag(); }
                else if (c == 0) { Error("unexpected-null-character"); attrValue.Append('\uFFFD'); }
                else if (c == -1) EofIn("eof-in-tag");
                else
                {
                    if (c is '"' or '\'' or '<' or '=' or '`') Error("unexpected-character-in-unquoted-attribute-value");
                    attrValue.Append((char)c);
                }
                break;

            case State.AfterAttributeValueQuoted:
                if (IsWs(c)) state = State.BeforeAttributeName;
                else if (c == '/') state = State.SelfClosingStartTag;
                else if (c == '>') { state = State.Data; EmitTag(); }
                else if (c == -1) EofIn("eof-in-tag");
                else { Error("missing-whitespace-between-attributes"); Reconsume(); state = State.BeforeAttributeName; }
                break;

            case State.SelfClosingStartTag:
                if (c == '>') { selfClosing = true; state = State.Data; EmitTag(); }
                else if (c == -1) EofIn("eof-in-tag");
                else { Error("unexpected-solidus-in-tag"); Reconsume(); state = State.BeforeAttributeName; }
                break;

            // ===== comments =====================================================================
            case State.BogusComment:
                if (c == '>') { state = State.Data; EmitComment(); }
                else if (c == -1) { EmitComment(); EmitEof(); }
                else if (c == 0) { Error("unexpected-null-character"); comment.Append('\uFFFD'); }
                else comment.Append((char)c);
                break;

            case State.MarkupDeclarationOpen:
                Reconsume();   // this state looks ahead from the current position instead of consuming a character
                if (Match("--")) { comment.Clear(); state = State.CommentStart; }
                else if (Match("DOCTYPE", StringComparison.OrdinalIgnoreCase)) state = State.Doctype;
                else if (Match("[CDATA["))
                {
                    if (AllowCdata) state = State.CdataSection;
                    else { Error("cdata-in-html-content"); comment.Clear().Append("[CDATA["); state = State.BogusComment; }
                }
                else { Error("incorrectly-opened-comment"); comment.Clear(); state = State.BogusComment; }
                break;

            case State.CommentStart:
                if (c == '-') state = State.CommentStartDash;
                else if (c == '>') { Error("abrupt-closing-of-empty-comment"); state = State.Data; EmitComment(); }
                else { Reconsume(); state = State.Comment; }
                break;
            case State.CommentStartDash:
                if (c == '-') state = State.CommentEnd;
                else if (c == '>') { Error("abrupt-closing-of-empty-comment"); state = State.Data; EmitComment(); }
                else if (c == -1) { Error("eof-in-comment"); EmitComment(); EmitEof(); }
                else { comment.Append('-'); Reconsume(); state = State.Comment; }
                break;

            case State.Comment:
                if (c == '<') { comment.Append('<'); state = State.CommentLessThanSign; }
                else if (c == '-') state = State.CommentEndDash;
                else if (c == 0) { Error("unexpected-null-character"); comment.Append('\uFFFD'); }
                else if (c == -1) { Error("eof-in-comment"); EmitComment(); EmitEof(); }
                else comment.Append((char)c);
                break;

            case State.CommentLessThanSign:
                if (c == '!') { comment.Append('!'); state = State.CommentLessThanSignBang; }
                else if (c == '<') comment.Append('<');
                else { Reconsume(); state = State.Comment; }
                break;
            case State.CommentLessThanSignBang:
                if (c == '-') state = State.CommentLessThanSignBangDash;
                else { Reconsume(); state = State.Comment; }
                break;
            case State.CommentLessThanSignBangDash:
                if (c == '-') state = State.CommentLessThanSignBangDashDash;
                else { Reconsume(); state = State.CommentEndDash; }
                break;
            case State.CommentLessThanSignBangDashDash:
                if (c is not ('>' or -1)) Error("nested-comment");
                Reconsume(); state = State.CommentEnd;
                break;

            case State.CommentEndDash:
                if (c == '-') state = State.CommentEnd;
                else if (c == -1) { Error("eof-in-comment"); EmitComment(); EmitEof(); }
                else { comment.Append('-'); Reconsume(); state = State.Comment; }
                break;
            case State.CommentEnd:
                if (c == '>') { state = State.Data; EmitComment(); }
                else if (c == '!') state = State.CommentEndBang;
                else if (c == '-') comment.Append('-');
                else if (c == -1) { Error("eof-in-comment"); EmitComment(); EmitEof(); }
                else { comment.Append("--"); Reconsume(); state = State.Comment; }
                break;
            case State.CommentEndBang:
                if (c == '-') { comment.Append("--!"); state = State.CommentEndDash; }
                else if (c == '>') { Error("incorrectly-closed-comment"); state = State.Data; EmitComment(); }
                else if (c == -1) { Error("eof-in-comment"); EmitComment(); EmitEof(); }
                else { comment.Append("--!"); Reconsume(); state = State.Comment; }
                break;

            // ===== DOCTYPE ======================================================================
            case State.Doctype:
                if (IsWs(c)) state = State.BeforeDoctypeName;
                else if (c == '>') { Reconsume(); state = State.BeforeDoctypeName; }
                else if (c == -1) { NewDoctype(); EofInDoctype(); }
                else { Error("missing-whitespace-before-doctype-name"); Reconsume(); state = State.BeforeDoctypeName; }
                break;

            case State.BeforeDoctypeName:
                if (IsWs(c)) { }
                else if (c == '>') { NewDoctype(); DoctypeError("missing-doctype-name"); EndDoctype(); }
                else if (c == -1) { NewDoctype(); EofInDoctype(); }
                else
                {
                    NewDoctype();
                    if (c == 0) { Error("unexpected-null-character"); dtName.Append('\uFFFD'); }
                    else dtName.Append(Lower(c));
                    state = State.DoctypeName;
                }
                break;

            case State.DoctypeName:
                if (IsWs(c)) state = State.AfterDoctypeName;
                else if (c == '>') EndDoctype();
                else if (c == -1) EofInDoctype();
                else if (c == 0) { Error("unexpected-null-character"); dtName.Append('\uFFFD'); }
                else dtName.Append(Lower(c));
                break;

            case State.AfterDoctypeName:
                if (IsWs(c)) { }
                else if (c == '>') EndDoctype();
                else if (c == -1) EofInDoctype();
                else
                {
                    Reconsume();   // keywords are matched starting at the current character
                    if (Match("PUBLIC", StringComparison.OrdinalIgnoreCase)) state = State.AfterDoctypePublicKeyword;
                    else if (Match("SYSTEM", StringComparison.OrdinalIgnoreCase)) state = State.AfterDoctypeSystemKeyword;
                    else { DoctypeError("invalid-character-sequence-after-doctype-name"); state = State.BogusDoctype; }
                }
                break;

            case State.AfterDoctypePublicKeyword:
                if (IsWs(c)) state = State.BeforeDoctypePublicIdentifier;
                else if (c is '"' or '\'')
                {
                    Error("missing-whitespace-after-doctype-public-keyword");
                    dtPublic = new();
                    state = c == '"' ? State.DoctypePublicIdentifierDoubleQuoted : State.DoctypePublicIdentifierSingleQuoted;
                }
                else if (c == '>') { DoctypeError("missing-doctype-public-identifier"); EndDoctype(); }
                else if (c == -1) EofInDoctype();
                else BogusFrom("missing-quote-before-doctype-public-identifier");
                break;

            case State.BeforeDoctypePublicIdentifier:
                if (IsWs(c)) { }
                else if (c is '"' or '\'')
                {
                    dtPublic = new();
                    state = c == '"' ? State.DoctypePublicIdentifierDoubleQuoted : State.DoctypePublicIdentifierSingleQuoted;
                }
                else if (c == '>') { DoctypeError("missing-doctype-public-identifier"); EndDoctype(); }
                else if (c == -1) EofInDoctype();
                else BogusFrom("missing-quote-before-doctype-public-identifier");
                break;

            case State.DoctypePublicIdentifierDoubleQuoted:
                DoctypeId(c, dtPublic!, '"', State.AfterDoctypePublicIdentifier, "abrupt-doctype-public-identifier");
                break;
            case State.DoctypePublicIdentifierSingleQuoted:
                DoctypeId(c, dtPublic!, '\'', State.AfterDoctypePublicIdentifier, "abrupt-doctype-public-identifier");
                break;

            case State.AfterDoctypePublicIdentifier:
                if (IsWs(c)) state = State.BetweenDoctypePublicAndSystemIdentifiers;
                else if (c == '>') EndDoctype();
                else if (c is '"' or '\'')
                {
                    Error("missing-whitespace-between-doctype-public-and-system-identifiers");
                    dtSystem = new();
                    state = c == '"' ? State.DoctypeSystemIdentifierDoubleQuoted : State.DoctypeSystemIdentifierSingleQuoted;
                }
                else if (c == -1) EofInDoctype();
                else BogusFrom("missing-quote-before-doctype-system-identifier");
                break;

            case State.BetweenDoctypePublicAndSystemIdentifiers:
                if (IsWs(c)) { }
                else if (c == '>') EndDoctype();
                else if (c is '"' or '\'')
                {
                    dtSystem = new();
                    state = c == '"' ? State.DoctypeSystemIdentifierDoubleQuoted : State.DoctypeSystemIdentifierSingleQuoted;
                }
                else if (c == -1) EofInDoctype();
                else BogusFrom("missing-quote-before-doctype-system-identifier");
                break;

            case State.AfterDoctypeSystemKeyword:
                if (IsWs(c)) state = State.BeforeDoctypeSystemIdentifier;
                else if (c is '"' or '\'')
                {
                    Error("missing-whitespace-after-doctype-system-keyword");
                    dtSystem = new();
                    state = c == '"' ? State.DoctypeSystemIdentifierDoubleQuoted : State.DoctypeSystemIdentifierSingleQuoted;
                }
                else if (c == '>') { DoctypeError("missing-doctype-system-identifier"); EndDoctype(); }
                else if (c == -1) EofInDoctype();
                else BogusFrom("missing-quote-before-doctype-system-identifier");
                break;

            case State.BeforeDoctypeSystemIdentifier:
                if (IsWs(c)) { }
                else if (c is '"' or '\'')
                {
                    dtSystem = new();
                    state = c == '"' ? State.DoctypeSystemIdentifierDoubleQuoted : State.DoctypeSystemIdentifierSingleQuoted;
                }
                else if (c == '>') { DoctypeError("missing-doctype-system-identifier"); EndDoctype(); }
                else if (c == -1) EofInDoctype();
                else BogusFrom("missing-quote-before-doctype-system-identifier");
                break;

            case State.DoctypeSystemIdentifierDoubleQuoted:
                DoctypeId(c, dtSystem!, '"', State.AfterDoctypeSystemIdentifier, "abrupt-doctype-system-identifier");
                break;
            case State.DoctypeSystemIdentifierSingleQuoted:
                DoctypeId(c, dtSystem!, '\'', State.AfterDoctypeSystemIdentifier, "abrupt-doctype-system-identifier");
                break;

            case State.AfterDoctypeSystemIdentifier:
                if (IsWs(c)) { }
                else if (c == '>') EndDoctype();
                else if (c == -1) EofInDoctype();
                else { Error("unexpected-character-after-doctype-system-identifier"); Reconsume(); state = State.BogusDoctype; }   // no force-quirks here
                break;

            case State.BogusDoctype:
                if (c == '>') EndDoctype();
                else if (c == -1) { EmitDoctype(); EmitEof(); }
                else if (c == 0) Error("unexpected-null-character");
                break;

            // ===== CDATA ========================================================================
            case State.CdataSection:
                if (c == ']') state = State.CdataSectionBracket;
                else if (c == -1) EofIn("eof-in-cdata");
                else EmitChar(c);   // NUL included
                break;
            case State.CdataSectionBracket:
                if (c == ']') state = State.CdataSectionEnd;
                else { EmitChar(']'); Reconsume(); state = State.CdataSection; }
                break;
            case State.CdataSectionEnd:
                if (c == ']') EmitChar(']');
                else if (c == '>') state = State.Data;
                else { EmitText("]]"); Reconsume(); state = State.CdataSection; }
                break;

            // ===== processing instructions: <?target data?> ====================================
            case State.ProcessingInstructionOpen:
                if (IsAlpha(c) || c == '_') { Reconsume(); state = State.ProcessingInstructionTarget; }
                else if (c == -1) EofIn("eof-in-processing-instruction");
                else { Error("invalid-first-character-of-processing-instruction-target"); TempToComment(); Reconsume(); state = State.BogusComment; }
                break;

            case State.ProcessingInstructionTarget:
                if (IsAlnum(c) || c is '-' or '_') temp.Append((char)c);   // the target is case-sensitive
                else if (IsWs(c) || c is '?' or '>')
                {
                    var target = temp.ToString();
                    if (target.Equals("xml", StringComparison.OrdinalIgnoreCase) ||
                        target.Equals("xml-stylesheet", StringComparison.OrdinalIgnoreCase))
                    {   // <?xml ...?> keeps behaving like the bogus comment it always was
                        Error("disallowed-processing-instruction-target"); TempToComment(); Reconsume(); state = State.BogusComment;
                    }
                    else { piTarget = target; piData.Clear(); Reconsume(); state = State.AfterProcessingInstructionTarget; }
                }
                else if (c == -1) EofIn("eof-in-processing-instruction");
                else { Error("invalid-processing-instruction-target"); TempToComment(); Reconsume(); state = State.BogusComment; }
                break;

            case State.AfterProcessingInstructionTarget:
                if (IsWs(c)) { }
                else if (c == -1) EofIn("eof-in-processing-instruction");
                else { Reconsume(); state = State.ProcessingInstructionData; }
                break;

            case State.ProcessingInstructionData:
                if (c == '?') state = State.ProcessingInstructionQuestionable;
                else if (c == '>') { state = State.Data; EmitInstruction(); }
                else if (c == -1) EofIn("eof-in-processing-instruction");
                else if (c == 0) { Error("unexpected-null-character"); piData.Append('\uFFFD'); }
                else piData.Append((char)c);
                break;

            case State.ProcessingInstructionQuestionable:
                if (c == '>') { state = State.Data; EmitInstruction(); }
                else if (c == '?') piData.Append('?');
                else if (c == -1) EofIn("eof-in-processing-instruction");
                else { piData.Append('?'); Reconsume(); state = State.ProcessingInstructionData; }
                break;

            // ===== character references =========================================================
            case State.CharacterReference:
                temp.Clear().Append('&');
                if (IsAlnum(c)) { Reconsume(); state = State.NamedCharacterReference; }
                else if (c == '#') { temp.Append('#'); state = State.NumericCharacterReference; }
                else { FlushRef("&"); Reconsume(); state = returnState; }
                break;

            case State.NamedCharacterReference:
            {
                Reconsume();   // matching starts at the first character after '&'
                if (FindNamed() is not var (name, chars))
                {
                    FlushRef("&");
                    state = State.AmbiguousAmpersand;
                    break;
                }
                pos += name.Length;
                var next = input.CharAt(pos);
                if (InAttribute && !name.EndsWith(";", StringComparison.Ordinal) && (next == '=' || IsAlnum(next)))
                    FlushRef("&" + name);   // historical quirk: keep "&notit=" etc. as plain text inside attributes
                else
                {
                    if (!name.EndsWith(";", StringComparison.Ordinal))
                        Error("missing-semicolon-after-character-reference");
                    FlushRef(chars);
                }
                state = returnState;
                break;
            }

            case State.AmbiguousAmpersand:
                if (IsAlnum(c)) { if (InAttribute) attrValue.Append((char)c); else EmitChar(c); }
                else
                {
                    if (c == ';') Error("unknown-named-character-reference");
                    Reconsume(); state = returnState;
                }
                break;

            case State.NumericCharacterReference:
                charRefCode = 0;
                if (c is 'x' or 'X') { temp.Append((char)c); state = State.HexadecimalCharacterReferenceStart; }
                else if (IsDigit(c)) { Reconsume(); state = State.DecimalCharacterReference; }
                else { Error("absence-of-digits-in-numeric-character-reference"); FlushRef(temp.ToString()); Reconsume(); state = returnState; }
                break;

            case State.HexadecimalCharacterReferenceStart:
                if (IsHex(c)) { Reconsume(); state = State.HexadecimalCharacterReference; }
                else { Error("absence-of-digits-in-numeric-character-reference"); FlushRef(temp.ToString()); Reconsume(); state = returnState; }
                break;

            case State.HexadecimalCharacterReference:
                if (IsDigit(c)) Accumulate(16, c - '0');
                else if (c is >= 'A' and <= 'F') Accumulate(16, c - 'A' + 10);
                else if (c is >= 'a' and <= 'f') Accumulate(16, c - 'a' + 10);
                else if (c == ';') state = State.NumericCharacterReferenceEnd;
                else { Error("missing-semicolon-after-character-reference"); Reconsume(); state = State.NumericCharacterReferenceEnd; }
                break;

            case State.DecimalCharacterReference:
                if (IsDigit(c)) Accumulate(10, c - '0');
                else if (c == ';') state = State.NumericCharacterReferenceEnd;
                else { Error("missing-semicolon-after-character-reference"); Reconsume(); state = State.NumericCharacterReferenceEnd; }
                break;

            case State.NumericCharacterReferenceEnd:
                Reconsume();   // this state does not consume a character
                FlushRef(char.ConvertFromUtf32(FixCharRef(charRefCode)));
                state = returnState;
                break;
        }
    }
}
