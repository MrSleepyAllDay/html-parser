namespace HtmlParser;

/// <summary>The fixed tables the spec uses for SVG / MathML content: tag-name and attribute fix-ups.</summary>
public static class Foreign
{
    static readonly char[] SpaceSeparator = { ' ' };

    /// <summary>SVG tag names whose camelCase spelling the parser restores (spec: "adjust SVG tag names").</summary>
    public static readonly Dictionary<string, string> SvgTagNames = Build(
        "altglyph:altGlyph altglyphdef:altGlyphDef altglyphitem:altGlyphItem animatecolor:animateColor " +
        "animatemotion:animateMotion animatetransform:animateTransform clippath:clipPath feblend:feBlend " +
        "fecolormatrix:feColorMatrix fecomponenttransfer:feComponentTransfer fecomposite:feComposite " +
        "feconvolvematrix:feConvolveMatrix fediffuselighting:feDiffuseLighting fedisplacementmap:feDisplacementMap " +
        "fedistantlight:feDistantLight fedropshadow:feDropShadow feflood:feFlood fefunca:feFuncA fefuncb:feFuncB " +
        "fefuncg:feFuncG fefuncr:feFuncR fegaussianblur:feGaussianBlur feimage:feImage femerge:feMerge " +
        "femergenode:feMergeNode femorphology:feMorphology feoffset:feOffset fepointlight:fePointLight " +
        "fespecularlighting:feSpecularLighting fespotlight:feSpotLight fetile:feTile feturbulence:feTurbulence " +
        "foreignobject:foreignObject glyphref:glyphRef lineargradient:linearGradient radialgradient:radialGradient " +
        "textpath:textPath");

    /// <summary>SVG attributes whose camelCase spelling the parser restores (spec: "adjust SVG attributes").</summary>
    public static readonly Dictionary<string, string> SvgAttributes = Build(
        "attributename:attributeName attributetype:attributeType basefrequency:baseFrequency baseprofile:baseProfile " +
        "calcmode:calcMode clippathunits:clipPathUnits diffuseconstant:diffuseConstant edgemode:edgeMode " +
        "filterunits:filterUnits glyphref:glyphRef gradienttransform:gradientTransform gradientunits:gradientUnits " +
        "kernelmatrix:kernelMatrix kernelunitlength:kernelUnitLength keypoints:keyPoints keysplines:keySplines " +
        "keytimes:keyTimes lengthadjust:lengthAdjust limitingconeangle:limitingConeAngle markerheight:markerHeight " +
        "markerunits:markerUnits markerwidth:markerWidth maskcontentunits:maskContentUnits maskunits:maskUnits " +
        "numoctaves:numOctaves pathlength:pathLength patterncontentunits:patternContentUnits " +
        "patterntransform:patternTransform patternunits:patternUnits pointsatx:pointsAtX pointsaty:pointsAtY " +
        "pointsatz:pointsAtZ preservealpha:preserveAlpha preserveaspectratio:preserveAspectRatio " +
        "primitiveunits:primitiveUnits refx:refX refy:refY repeatcount:repeatCount repeatdur:repeatDur " +
        "requiredextensions:requiredExtensions requiredfeatures:requiredFeatures specularconstant:specularConstant " +
        "specularexponent:specularExponent spreadmethod:spreadMethod startoffset:startOffset stddeviation:stdDeviation " +
        "stitchtiles:stitchTiles surfacescale:surfaceScale systemlanguage:systemLanguage tablevalues:tableValues " +
        "targetx:targetX targety:targetY textlength:textLength viewbox:viewBox viewtarget:viewTarget " +
        "xchannelselector:xChannelSelector ychannelselector:yChannelSelector zoomandpan:zoomAndPan");

    static Dictionary<string, string> Build(string pairs) =>
        pairs.Split(SpaceSeparator, StringSplitOptions.RemoveEmptyEntries)
             .Select(p => p.Split(':'))
             .ToDictionary(p => p[0], p => p[1], StringComparer.Ordinal);

    /// <summary>Spec: "adjust MathML attributes" — one entry only.</summary>
    public static Attr AdjustMathML(Attr a) =>
        a.Name == "definitionurl" ? a with { Name = "definitionURL" } : a;

    /// <summary>Spec: "adjust foreign attributes" — the xlink / xml / xmlns attributes get a real namespace.</summary>
    public static Attr AdjustForeign(Attr a) => a.Name switch
    {
        "xlink:actuate" or "xlink:arcrole" or "xlink:href" or "xlink:role" or
        "xlink:show" or "xlink:title" or "xlink:type"
            => new Attr(a.Name["xlink:".Length..], a.Value, "xlink", Ns.XLink),
        "xml:lang" or "xml:space" => new Attr(a.Name["xml:".Length..], a.Value, "xml", Ns.Xml),
        "xmlns" => new Attr("xmlns", a.Value, null, Ns.XmlNs),
        "xmlns:xlink" => new Attr("xlink", a.Value, "xmlns", Ns.XmlNs),
        _ => a,
    };

    static readonly string[] QuirksPublicPrefixes =
    {
        "+//silmaril//dtd html pro v0r11 19970101//",
        "-//as//dtd html 3.0 aswedit + extensions//",
        "-//advasoft ltd//dtd html 3.0 aswedit + extensions//",
        "-//ietf//dtd html 2.0 level 1//",
        "-//ietf//dtd html 2.0 level 2//",
        "-//ietf//dtd html 2.0 strict level 1//",
        "-//ietf//dtd html 2.0 strict level 2//",
        "-//ietf//dtd html 2.0 strict//",
        "-//ietf//dtd html 2.0//",
        "-//ietf//dtd html 2.1e//",
        "-//ietf//dtd html 3.0//",
        "-//ietf//dtd html 3.2 final//",
        "-//ietf//dtd html 3.2//",
        "-//ietf//dtd html 3//",
        "-//ietf//dtd html level 0//",
        "-//ietf//dtd html level 1//",
        "-//ietf//dtd html level 2//",
        "-//ietf//dtd html level 3//",
        "-//ietf//dtd html strict level 0//",
        "-//ietf//dtd html strict level 1//",
        "-//ietf//dtd html strict level 2//",
        "-//ietf//dtd html strict level 3//",
        "-//ietf//dtd html strict//",
        "-//ietf//dtd html//",
        "-//metrius//dtd metrius presentational//",
        "-//microsoft//dtd internet explorer 2.0 html strict//",
        "-//microsoft//dtd internet explorer 2.0 html//",
        "-//microsoft//dtd internet explorer 2.0 tables//",
        "-//microsoft//dtd internet explorer 3.0 html strict//",
        "-//microsoft//dtd internet explorer 3.0 html//",
        "-//microsoft//dtd internet explorer 3.0 tables//",
        "-//netscape comm. corp.//dtd html//",
        "-//netscape comm. corp.//dtd strict html//",
        "-//o'reilly and associates//dtd html 2.0//",
        "-//o'reilly and associates//dtd html extended 1.0//",
        "-//o'reilly and associates//dtd html extended relaxed 1.0//",
        "-//sq//dtd html 2.0 hotmetal + extensions//",
        "-//softquad software//dtd hotmetal pro 6.0::19990601::extensions to html 4.0//",
        "-//softquad//dtd hotmetal pro 4.0::19971010::extensions to html 4.0//",
        "-//spyglass//dtd html 2.0 extended//",
        "-//sun microsystems corp.//dtd hotjava html//",
        "-//sun microsystems corp.//dtd hotjava strict html//",
        "-//w3c//dtd html 3 1995-03-24//",
        "-//w3c//dtd html 3.2 draft//",
        "-//w3c//dtd html 3.2 final//",
        "-//w3c//dtd html 3.2//",
        "-//w3c//dtd html 3.2s draft//",
        "-//w3c//dtd html 4.0 frameset//",
        "-//w3c//dtd html 4.0 transitional//",
        "-//w3c//dtd html experimental 19960712//",
        "-//w3c//dtd html experimental 970421//",
        "-//w3c//dtd w3 html//",
        "-//w3o//dtd w3 html 3.0//",
        "-//webtechs//dtd mozilla html 2.0//",
        "-//webtechs//dtd mozilla html//",
    };

    /// <summary>
    /// Spec: the document mode a DOCTYPE token selects.
    /// An empty system identifier counts as missing, which matters only for the HTML 4.01 identifiers.
    /// </summary>
    public static string DocumentMode(string name, string? publicId, string? systemId, bool forceQuirks, bool cannotChangeMode)
    {
        if (cannotChangeMode) return "no-quirks";
        var pub = (publicId ?? "").ToLowerInvariant();
        var sys = (systemId ?? "").ToLowerInvariant();
        var noSystem = string.IsNullOrEmpty(systemId);

        if (forceQuirks || name != "html"
            || pub is "-//w3o//dtd w3 html strict 3.0//en//" or "-/w3c/dtd html 4.0 transitional/en" or "html"
            || sys == "http://www.ibm.com/data/dtd/v11/ibmxhtml1-transitional.dtd"
            || Array.Exists(QuirksPublicPrefixes, p => pub.StartsWith(p, StringComparison.Ordinal))
            || (noSystem && (pub.StartsWith("-//w3c//dtd html 4.01 frameset//", StringComparison.Ordinal)
                          || pub.StartsWith("-//w3c//dtd html 4.01 transitional//", StringComparison.Ordinal))))
            return "quirks";

        if (pub.StartsWith("-//w3c//dtd xhtml 1.0 frameset//", StringComparison.Ordinal)
            || pub.StartsWith("-//w3c//dtd xhtml 1.0 transitional//", StringComparison.Ordinal)
            || (!noSystem && (pub.StartsWith("-//w3c//dtd html 4.01 frameset//", StringComparison.Ordinal)
                           || pub.StartsWith("-//w3c//dtd html 4.01 transitional//", StringComparison.Ordinal))))
            return "limited-quirks";

        return "no-quirks";
    }
}
