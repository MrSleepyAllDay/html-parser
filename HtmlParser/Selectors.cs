using System.Text;

namespace HtmlParser;

public sealed class SelectorException : Exception
{
    public SelectorException(string message) : base(message) { }
}

// ---- the compiled form (Selectors Level 4) ---------------------------------------------------------

enum Comb { Descendant, Child, NextSibling, SubsequentSibling }

abstract record Simple;
sealed record TypeSel(string? Name, string? Ns, bool AnyNs) : Simple;      // Name null = universal
sealed record IdSel(string Id) : Simple;
sealed record ClassSel(string Name) : Simple;
sealed record AttrSel(string Name, string? Ns, bool AnyNs, string Op, string Value, char Flag) : Simple;
sealed record PseudoSel(string Name, List<Complex>? Args, int A, int B, List<Complex>? Of) : Simple;

/// <summary>
/// The implicit :scope a relative selector (the argument of :has) is anchored at. It matches like
/// :scope but, unlike a written :scope, adds nothing to specificity.
/// </summary>
sealed record AnchorSel : Simple;

/// <summary>:lang() with its language ranges, already unquoted and unescaped.</summary>
sealed record LangSel(List<string> Ranges) : Simple;

sealed record Compound(List<Simple> Parts);
sealed record Complex(List<(Comb Comb, Compound C)> Steps);                 // Steps[0].Comb is unused

/// <summary>
/// Selector specificity (Selectors 4, "Calculating a selector's specificity"): A counts ID selectors;
/// B counts class selectors, attribute selectors and pseudo-classes; C counts type selectors.
/// </summary>
public readonly record struct Specificity(int A, int B, int C) : IComparable<Specificity>
{
    public int CompareTo(Specificity other) =>
        A != other.A ? A.CompareTo(other.A) : B != other.B ? B.CompareTo(other.B) : C.CompareTo(other.C);

    public static Specificity operator +(Specificity x, Specificity y) => new(x.A + y.A, x.B + y.B, x.C + y.C);
    public static bool operator <(Specificity x, Specificity y) => x.CompareTo(y) < 0;
    public static bool operator >(Specificity x, Specificity y) => x.CompareTo(y) > 0;
    public static bool operator <=(Specificity x, Specificity y) => x.CompareTo(y) <= 0;
    public static bool operator >=(Specificity x, Specificity y) => x.CompareTo(y) >= 0;

    public override string ToString() => $"({A},{B},{C})";
}

/// <summary>
/// The parts of a document's state that a static tree cannot know: what the user is pointing at, has
/// focused or navigated to, and which links they have visited. Pass one to the selector APIs to make
/// :hover, :active, :focus, :focus-visible, :focus-within, :target, :target-within and :visited match.
/// </summary>
public sealed class SelectorState
{
    /// <summary>The element under the pointer. :hover matches it and its ancestors.</summary>
    public Element? Hovered { get; set; }

    /// <summary>The element being activated (e.g. a pressed button). :active matches it and its ancestors.</summary>
    public Element? Active { get; set; }

    /// <summary>The focused element: :focus matches it, :focus-within it and its ancestors.</summary>
    public Element? Focused { get; set; }

    /// <summary>Whether the focus should be indicated (keyboard focus); :focus-visible needs this and <see cref="Focused"/>.</summary>
    public bool FocusVisible { get; set; }

    /// <summary>The document's target element; see <see cref="Dom.FindTarget"/> to derive it from a URL fragment.</summary>
    public Element? Target { get; set; }

    /// <summary>Decides which links :visited matches (and :link does not). Null means none are visited.</summary>
    public Func<Element, bool>? IsVisited { get; set; }

    /// <summary>
    /// The language from the transport layer (an HTTP Content-Language header), used by :lang() when
    /// neither the element, its ancestors nor a &lt;meta http-equiv="content-language"&gt; names one.
    /// </summary>
    public string? DefaultLanguage { get; set; }
}

readonly record struct MatchContext(Element? Scope, SelectorState? State);

/// <summary>A parsed selector list, ready to match against elements.</summary>
public sealed class CompiledSelector
{
    internal readonly List<Complex> Alternatives;
    internal CompiledSelector(List<Complex> alternatives) => Alternatives = alternatives;

    public override string ToString() => $"CompiledSelector({Alternatives.Count} alternative(s))";

    /// <summary>The specificity of each selector in the list, in source order.</summary>
    public IReadOnlyList<Specificity> Specificities => Alternatives.ConvertAll(Selectors.SpecificityOf);

    /// <summary>
    /// Whether <paramref name="e"/> matches. <paramref name="state"/> answers the pseudo-classes that depend
    /// on user interaction (:hover, :focus, :target, ...); without it they match nothing.
    /// </summary>
    public bool Matches(Element e, Element? scope = null, SelectorState? state = null)
    {
        var ctx = new MatchContext(scope, state);
        return Alternatives.Exists(cx => Selectors.MatchComplex(e, cx, cx.Steps.Count - 1, ctx));
    }

    /// <summary>
    /// The specificity a cascade would use for <paramref name="e"/>: the highest among the selectors in
    /// the list that match it, or null when none does.
    /// </summary>
    public Specificity? MatchSpecificity(Element e, Element? scope = null, SelectorState? state = null)
    {
        var ctx = new MatchContext(scope, state);
        Specificity? best = null;
        foreach (var cx in Alternatives)
        {
            if (!Selectors.MatchComplex(e, cx, cx.Steps.Count - 1, ctx)) continue;
            var s = Selectors.SpecificityOf(cx);
            if (best is null || s > best.Value) best = s;
        }
        return best;
    }
}

public static partial class Selectors
{
    static readonly Dictionary<string, string> Prefixes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["html"] = Ns.Html, ["svg"] = Ns.Svg, ["math"] = Ns.MathML,
        ["mathml"] = Ns.MathML, ["xlink"] = Ns.XLink, ["xml"] = Ns.Xml,
    };

    // HTML attributes whose values are matched ASCII case-insensitively in HTML documents.
    static readonly HashSet<string> CaseInsensitiveValues = new(StringComparer.Ordinal)
    {
        "accept-charset", "align", "alink", "axis", "bgcolor", "charset", "checked", "clear", "codetype",
        "color", "compact", "declare", "defer", "dir", "direction", "disabled", "enctype", "face", "frame",
        "hreflang", "http-equiv", "lang", "language", "link", "media", "method", "multiple", "nohref",
        "noresize", "noshade", "nowrap", "readonly", "rel", "rev", "rules", "scope", "scrolling",
        "selected", "shape", "target", "text", "type", "valign", "valuetype", "vlink",
    };

    public static CompiledSelector Compile(string selector) => new(ParseSelectorList(selector, relative: false));

    // ---- specificity ----------------------------------------------------------------------------------

    internal static Specificity SpecificityOf(Complex cx)
    {
        var total = default(Specificity);
        foreach (var (_, compound) in cx.Steps)
            foreach (var part in compound.Parts)
                total += SpecificityOf(part);
        return total;
    }

    static Specificity SpecificityOf(Simple s) => s switch
    {
        IdSel => new(1, 0, 0),
        ClassSel or AttrSel => new(0, 1, 0),
        TypeSel t => t.Name is null ? default : new(0, 0, 1),         // the universal selector counts for nothing
        AnchorSel => default,
        // spec: :where() and its argument contribute nothing.
        PseudoSel { Name: "where" } => default,
        // spec: :is(), :not() and :has() take the specificity of the most specific complex selector in
        // their argument. The legacy aliases :matches() and :any() parse as :is(), so they do too.
        PseudoSel { Name: "is" or "not" or "has" or "matches" or "any", Args: { } args } => Max(args),
        // spec: :nth-child(An+B of S) is a pseudo-class plus the most specific complex selector in S.
        PseudoSel { Of: { } of } => new Specificity(0, 1, 0) + Max(of),
        PseudoSel or LangSel => new(0, 1, 0),
        _ => default,
    };

    static Specificity Max(List<Complex> list)
    {
        var best = default(Specificity);
        foreach (var cx in list)
        {
            var s = SpecificityOf(cx);
            if (s > best) best = s;
        }
        return best;
    }

    // ---- matching -----------------------------------------------------------------------------------

    internal static bool MatchComplex(Element e, Complex cx, int step, MatchContext ctx)
    {
        if (!MatchCompound(e, cx.Steps[step].C, ctx)) return false;
        if (step == 0) return true;

        switch (cx.Steps[step].Comb)
        {
            case Comb.Child:
                return e.Parent is Element p && MatchComplex(p, cx, step - 1, ctx);

            case Comb.Descendant:
                for (var a = e.Parent; a is Element anc; a = a.Parent)
                    if (MatchComplex(anc, cx, step - 1, ctx)) return true;
                return false;

            case Comb.NextSibling:
                return PreviousElement(e) is { } prev && MatchComplex(prev, cx, step - 1, ctx);

            default:
                for (var s = PreviousElement(e); s is not null; s = PreviousElement(s))
                    if (MatchComplex(s, cx, step - 1, ctx)) return true;
                return false;
        }
    }

    static bool MatchCompound(Element e, Compound c, MatchContext ctx) =>
        c.Parts.TrueForAll(part => MatchSimple(e, part, ctx));

    static bool MatchSimple(Element e, Simple s, MatchContext ctx) => s switch
    {
        TypeSel t => MatchType(e, t),
        IdSel id => e["id"] == id.Id,
        ClassSel cl => (e["class"] ?? "").Split(WhitespaceChars, StringSplitOptions.RemoveEmptyEntries).Contains(cl.Name, StringComparer.Ordinal),
        AttrSel a => MatchAttr(e, a),
        PseudoSel ps => MatchPseudo(e, ps, ctx),
        AnchorSel => e == ctx.Scope,
        LangSel l => MatchLang(e, l.Ranges, ctx.State),
        _ => false,
    };

    static readonly char[] WhitespaceChars = { ' ', '\t', '\n', '\r', '\f' };

    static bool MatchType(Element e, TypeSel t)
    {
        if (!t.AnyNs && t.Ns is not null && e.Namespace != t.Ns) return false;
        if (!t.AnyNs && t.Ns is null && e.Namespace != Ns.Html) return false;   // "|name": no namespace
        if (t.Name is null) return true;
        // Element names are matched case-insensitively for HTML elements only.
        return e.Namespace == Ns.Html
            ? string.Equals(e.Name, t.Name, StringComparison.OrdinalIgnoreCase)
            : e.Name == t.Name;
    }

    static bool MatchAttr(Element e, AttrSel sel)
    {
        foreach (var a in e.Attributes)
        {
            if (!sel.AnyNs)
            {
                if (sel.Ns is null ? a.Namespace is not null : a.Namespace != sel.Ns) continue;
            }

            var nameMatches = e.Namespace == Ns.Html
                ? string.Equals(a.Name, sel.Name, StringComparison.OrdinalIgnoreCase)
                : a.Name == sel.Name;
            if (!nameMatches) continue;
            if (sel.Op == "") return true;

            var ignoreCase = sel.Flag switch
            {
                'i' => true,
                's' => false,
                _ => e.Namespace == Ns.Html && CaseInsensitiveValues.Contains(sel.Name.ToLowerInvariant()),
            };
            var cmp = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

            if (sel.Op is "~=" or "^=" or "$=" or "*=" && sel.Value.Length == 0) return false;

            if (sel.Op switch
            {
                "=" => a.Value.Equals(sel.Value, cmp),
                "~=" => a.Value.Split(WhitespaceChars, StringSplitOptions.RemoveEmptyEntries)
                               .Contains(sel.Value, ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal),
                "|=" => a.Value.Equals(sel.Value, cmp) || a.Value.StartsWith(sel.Value + "-", cmp),
                "^=" => a.Value.StartsWith(sel.Value, cmp),
                "$=" => a.Value.EndsWith(sel.Value, cmp),
                "*=" => a.Value.IndexOf(sel.Value, cmp) >= 0,
                _ => false,
            }) return true;
        }
        return false;
    }

    static bool MatchPseudo(Element e, PseudoSel ps, MatchContext ctx)
    {
        switch (ps.Name)
        {
            case "root": return e.Parent is Document;
            case "scope": return ctx.Scope is null ? e.Parent is Document : e == ctx.Scope;
            case "empty":
                return e.Children.TrueForAll(c => c is Comment or ProcessingInstruction);

            case "first-child": return PreviousElement(e) is null;
            case "last-child": return NextElement(e) is null;
            case "only-child": return PreviousElement(e) is null && NextElement(e) is null;

            case "first-of-type": return IndexOfType(e, false) == 1;
            case "last-of-type": return IndexOfType(e, true) == 1;
            case "only-of-type": return IndexOfType(e, false) == 1 && IndexOfType(e, true) == 1;

            case "nth-child": return NthMatches(Index(e, false, ps.Of, ctx), ps.A, ps.B);
            case "nth-last-child": return NthMatches(Index(e, true, ps.Of, ctx), ps.A, ps.B);
            case "nth-of-type": return NthMatches(IndexOfType(e, false), ps.A, ps.B);
            case "nth-last-of-type": return NthMatches(IndexOfType(e, true), ps.A, ps.B);

            case "not": return !ps.Args!.Exists(cx => MatchComplex(e, cx, cx.Steps.Count - 1, ctx));
            case "is" or "where" or "matches" or "any":
                return ps.Args!.Exists(cx => MatchComplex(e, cx, cx.Steps.Count - 1, ctx));
            case "has": return MatchHas(e, ps.Args!, ctx);

            // A few state pseudo-classes that are meaningful for a statically parsed document.
            case "any-link": return IsLink(e);
            case "link": return IsLink(e) && ctx.State?.IsVisited?.Invoke(e) != true;
            case "visited": return IsLink(e) && ctx.State?.IsVisited?.Invoke(e) == true;

            // Pseudo-classes that depend on user interaction. They are answered by the caller's
            // SelectorState; with none, they match nothing, as for a document nobody is looking at.
            // spec (Selectors 4): :hover and :active also match the ancestors of the element concerned.
            case "hover": return IsInclusiveAncestor(e, ctx.State?.Hovered);
            case "active": return IsInclusiveAncestor(e, ctx.State?.Active);
            case "focus": return ctx.State?.Focused is { } f && f == e;
            case "focus-visible": return ctx.State is { FocusVisible: true, Focused: { } fv } && fv == e;
            case "focus-within": return IsInclusiveAncestor(e, ctx.State?.Focused);
            case "target": return ctx.State?.Target is { } t && t == e;
            case "target-within": return IsInclusiveAncestor(e, ctx.State?.Target);
            case "checked":
                return (e.Is("input") && e["checked"] is not null
                        && (e["type"] ?? "").ToLowerInvariant() is "checkbox" or "radio")
                    || (e.Is("option") && e["selected"] is not null);
            case "disabled":
                return e.IsOneOf("button", "input", "select", "textarea", "optgroup", "option", "fieldset")
                       && e["disabled"] is not null;
            case "enabled":
                return e.IsOneOf("button", "input", "select", "textarea", "optgroup", "option", "fieldset")
                       && e["disabled"] is null;
            case "required": return e.IsOneOf("input", "select", "textarea") && e["required"] is not null;
            case "optional": return e.IsOneOf("input", "select", "textarea") && e["required"] is null;

            default: throw new SelectorException($"unsupported pseudo-class :{ps.Name}");
        }
    }

    static bool IsLink(Element e) => e.IsOneOf("a", "area") && e["href"] is not null;

    static bool IsInclusiveAncestor(Element e, Element? of)
    {
        for (Node? n = of; n is not null; n = n.Parent)
            if (n == e) return true;
        return false;
    }

    // ---- :lang() ----------------------------------------------------------------------------------

    static bool MatchLang(Element e, List<string> ranges, SelectorState? state)
    {
        var lang = LanguageOf(e, state);
        if (lang is null) return false;                     // unknown: no range matches
        foreach (var range in ranges)
        {
            // An empty range matches only an element whose language was explicitly declared empty (lang="").
            if (range.Length == 0 ? lang.Length == 0 : lang.Length > 0 && ExtendedFilter(range, lang)) return true;
        }
        return false;
    }

    /// <summary>
    /// spec (HTML, "the language of a node"): the nearest inclusive ancestor with xml:lang, or with a lang
    /// attribute in no namespace on an HTML or SVG element; else the pragma-set default language; else
    /// the language from the transport layer. Null when none of them says.
    /// </summary>
    static string? LanguageOf(Element e, SelectorState? state)
    {
        Node? n = e;
        for (; n is Element el; n = n.Parent)
        {
            var xmlLang = el.Attributes.Find(a => a.Namespace == Ns.Xml && a.Name == "lang");
            if (xmlLang is not null) return xmlLang.Value;
            if (el.Namespace is Ns.Html or Ns.Svg && el.Attributes.Find(a => a.Namespace is null && a.Name == "lang") is { } lang)
                return lang.Value;
        }
        return (n as Document)?.DefaultLanguage ?? state?.DefaultLanguage;
    }

    /// <summary>
    /// RFC 4647 section 3.3.2, extended filtering, which Selectors 4 uses for :lang(): "*" in a range matches
    /// any subtag, a range's first subtag must match the tag's, and later range subtags may skip tag subtags
    /// (so "de-DE" matches "de-Latn-DE") but not across a singleton such as "x".
    /// </summary>
    static bool ExtendedFilter(string range, string tag)
    {
        var r = range.Split('-');
        var t = tag.Split('-');
        if (r[0] != "*" && !string.Equals(r[0], t[0], StringComparison.OrdinalIgnoreCase)) return false;

        int ri = 1, ti = 1;
        while (ri < r.Length)
        {
            if (r[ri] == "*") { ri++; continue; }
            if (ti >= t.Length) return false;
            if (string.Equals(r[ri], t[ti], StringComparison.OrdinalIgnoreCase)) { ri++; ti++; continue; }
            if (t[ti].Length == 1) return false;
            ti++;
        }
        return true;
    }

    static bool MatchHas(Element e, List<Complex> args, MatchContext ctx)
    {
        // Each argument is a relative selector anchored at :scope, so candidates are tested with e as scope.
        var inner = ctx with { Scope = e };
        var candidates = e.Descendants().OfType<Element>().Concat(FollowingElements(e));
        foreach (var candidate in candidates)
            if (args.Exists(cx => MatchComplex(candidate, cx, cx.Steps.Count - 1, inner))) return true;
        return false;
    }

    static IEnumerable<Element> FollowingElements(Element e)
    {
        for (var s = NextElement(e); s is not null; s = NextElement(s)) yield return s;
    }

    static bool NthMatches(int index, int a, int b)
    {
        if (index < 1) return false;
        if (a == 0) return index == b;
        var k = (index - b) / (double)a;
        return k >= 0 && (index - b) % a == 0;
    }

    static Element? PreviousElement(Element e)
    {
        var siblings = e.Parent?.Children;
        if (siblings is null) return null;
        for (var i = siblings.IndexOf(e) - 1; i >= 0; i--)
            if (siblings[i] is Element prev) return prev;
        return null;
    }

    static Element? NextElement(Element e)
    {
        var siblings = e.Parent?.Children;
        if (siblings is null) return null;
        for (var i = siblings.IndexOf(e) + 1; i < siblings.Count; i++)
            if (siblings[i] is Element next) return next;
        return null;
    }

    static int Index(Element e, bool fromEnd, List<Complex>? of, MatchContext ctx)
    {
        var siblings = (e.Parent?.Children ?? new List<Node> { e }).OfType<Element>().ToList();
        if (fromEnd) siblings.Reverse();
        if (of is not null)
            siblings = siblings.Where(s => of.Exists(cx => MatchComplex(s, cx, cx.Steps.Count - 1, ctx))).ToList();
        return siblings.IndexOf(e) + 1;      // 0 when e itself does not match the "of" selector
    }

    static int IndexOfType(Element e, bool fromEnd)
    {
        var siblings = (e.Parent?.Children ?? new List<Node> { e }).OfType<Element>()
            .Where(s => s.Name == e.Name && s.Namespace == e.Namespace).ToList();
        if (fromEnd) siblings.Reverse();
        return siblings.IndexOf(e) + 1;
    }
}
