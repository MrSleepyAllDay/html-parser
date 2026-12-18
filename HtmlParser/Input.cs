using System.Text;

namespace HtmlParser;

/// <summary>
/// The tokenizer's input stream (spec 13.2.3): characters addressed by absolute position, read from a
/// <see cref="TextReader"/> a chunk at a time and discarded once the tokenizer is past them, so a document
/// is never held in memory as text. Newlines are normalized here (spec 13.2.3.5, "preprocessing the
/// input stream"), including a CR LF pair that straddles two reads.
/// </summary>
sealed class InputStream
{
    const int ChunkSize = 8192;
    const int DiscardThreshold = 4 * ChunkSize;

    readonly TextReader? reader;                    // null: the whole input was given up front
    readonly char[]? chunk;
    char[] buf;
    int count;                                      // valid characters in buf
    long offset;                                    // the absolute position of buf[0]
    bool eof, lastWasCr;

    /// <summary>Input already in memory; <paramref name="preprocessed"/> must have its newlines normalized.</summary>
    public InputStream(string preprocessed)
    {
        buf = preprocessed.ToCharArray();
        count = buf.Length;
        eof = true;
    }

    public InputStream(TextReader reader)
    {
        this.reader = reader;
        chunk = new char[ChunkSize];
        buf = new char[2 * ChunkSize];
    }

    /// <summary>Spec: normalize newlines. Used for input given as a string, and for text a script writes.</summary>
    public static string Normalize(string s) =>
        s.IndexOf('\r') < 0 ? s : s.Replace("\r\n", "\n").Replace('\r', '\n');

    /// <summary>One past the last position read so far (not the end of the input, unless it has been reached).</summary>
    public long Available => offset + count;

    /// <summary>The character at absolute position <paramref name="i"/>, or -1 past the end of the input.</summary>
    public int CharAt(long i)
    {
        if (i < offset) throw new InvalidOperationException($"input position {i} was already discarded (now at {offset})");
        Guard(i + 1);
        return Fill(i + 1) ? buf[i - offset] : -1;
    }

    /// <summary>Up to <paramref name="max"/> characters from position <paramref name="i"/>; fewer at the end of the input.</summary>
    public string Peek(long i, int max)
    {
        Guard(i + max);
        Fill(i + max);
        var n = (int)Math.Max(0, Math.Min(max, Available - i));
        return new string(buf, (int)(i - offset), n);
    }

    /// <summary>Whether the input at <paramref name="i"/> starts with <paramref name="s"/>.</summary>
    public bool Matches(long i, string s, StringComparison cmp)
    {
        Guard(i + s.Length);
        if (!Fill(i + s.Length)) return false;
        return string.Compare(new string(buf, (int)(i - offset), s.Length), s, cmp) == 0;
    }

    // ---- the insertion point, for document.write (spec 13.2.3.5) ------------------------------------

    readonly List<long?> savedInsertionPoints = new();

    /// <summary>Where document.write inserts text; null is the spec's "undefined".</summary>
    public long? InsertionPoint { get; private set; }

    /// <summary>
    /// Set while a nested invocation of the tokenizer runs (inside document.write): it must stop when it
    /// reaches the insertion point, as though the input ended there, and resume once more text arrives.
    /// </summary>
    public bool StopAtInsertionPoint { get; set; }

    /// <summary>Sets the insertion point, remembering the old one for <see cref="PopInsertionPoint"/>.</summary>
    public void PushInsertionPoint(long? at)
    {
        savedInsertionPoints.Add(InsertionPoint);
        InsertionPoint = at;
    }

    public void PopInsertionPoint()
    {
        InsertionPoint = savedInsertionPoints[^1];
        savedInsertionPoints.RemoveAt(savedInsertionPoints.Count - 1);
    }

    /// <summary>
    /// Spec: "insert input into the input stream just before the insertion point". The insertion point
    /// stays after the new text, and so do the saved insertion points of enclosing scripts, which are
    /// positions in the same stream.
    /// </summary>
    public void InsertAtInsertionPoint(string s)
    {
        var at = InsertionPoint ?? throw new InvalidOperationException("there is no insertion point");
        Insert(at, s);
        InsertionPoint = at + s.Length;
        for (var k = 0; k < savedInsertionPoints.Count; k++)
            if (savedInsertionPoints[k] is { } p && p >= at) savedInsertionPoints[k] = p + s.Length;
    }

    /// <summary>Stops a nested tokenizer that needs input at or past the insertion point.</summary>
    void Guard(long upTo)
    {
        if (StopAtInsertionPoint && InsertionPoint is { } ip && upTo > ip) throw new NeedInput();
    }

    /// <summary>
    /// Thrown when the tokenizer must wait for more input. It is caught around a single tokenizer step,
    /// which is then retried from its start: no step changes anything before it looks ahead.
    /// </summary>
    internal sealed class NeedInput : Exception { }

    /// <summary>Lets go of everything before <paramref name="before"/> once enough has accumulated.</summary>
    public void Discard(long before)
    {
        // Input given as a string is already in memory, and moving it would only cost time.
        if (reader is null) return;
        var n = (int)(before - offset);
        if (n < DiscardThreshold) return;
        Array.Copy(buf, n, buf, 0, count - n);
        count -= n;
        offset += n;
    }

    /// <summary>Inserts <paramref name="s"/> at absolute position <paramref name="at"/>, which must not be discarded yet.</summary>
    public void Insert(long at, string s)
    {
        if (s.Length == 0) return;
        Fill(at);
        var index = (int)(at - offset);
        if (index < 0 || index > count) throw new InvalidOperationException($"cannot insert at input position {at}");
        EnsureCapacity(count + s.Length);
        Array.Copy(buf, index, buf, index + s.Length, count - index);
        s.CopyTo(0, buf, index, s.Length);
        count += s.Length;
    }

    /// <summary>Reads until position <paramref name="upTo"/> - 1 is available; false when the input ends first.</summary>
    bool Fill(long upTo)
    {
        while (Available < upTo && !eof) ReadChunk();
        return Available >= upTo;
    }

    void ReadChunk()
    {
        var n = reader!.Read(chunk!, 0, chunk!.Length);
        if (n <= 0) { eof = true; return; }

        EnsureCapacity(count + n);
        for (var k = 0; k < n; k++)
        {
            var c = chunk[k];
            if (c == '\r') { buf[count++] = '\n'; lastWasCr = true; continue; }
            if (c == '\n' && lastWasCr) { lastWasCr = false; continue; }
            lastWasCr = false;
            buf[count++] = c;
        }
    }

    void EnsureCapacity(int needed)
    {
        if (needed <= buf.Length) return;
        var bigger = new char[Math.Max(needed, buf.Length * 2)];
        Array.Copy(buf, bigger, count);
        buf = bigger;
    }
}

/// <summary>
/// Decodes a byte stream for the parser, a buffer at a time. The bytes already read for sniffing are
/// replayed first. While every byte so far has been ASCII, the decoder can be swapped for another
/// ASCII-compatible encoding without changing what was already decoded (spec 13.2.3.4: "if all the bytes
/// up to the last byte converted by the current decoder have the same Unicode interpretations in both the
/// current encoding and the new encoding ... the user agent may change to the new converter").
/// </summary>
sealed class DecodingReader : TextReader
{
    readonly Stream stream;
    readonly byte[] prefix;
    int prefixPos;
    readonly byte[] bytes = new byte[8192];
    int pendingStart, pendingEnd;                   // bytes[pendingStart..pendingEnd) are read but not yet decoded
    Decoder decoder;
    // Room for any decoder: none yields more than two chars per byte, plus what it carried from the last read.
    readonly char[] chars = new char[2 * 8192 + 16];
    int charPos, charLen;
    bool streamDone, flushed;

    public string EncodingName { get; private set; }

    /// <summary>Whether every byte decoded so far was below 0x80.</summary>
    public bool AllAscii { get; private set; } = true;

    public DecodingReader(Stream stream, byte[] prefix, string encodingName)
    {
        this.stream = stream;
        this.prefix = prefix;
        // A byte order mark for the encoding in use is not part of the content.
        if (Sniffing.DetectBom(prefix) == encodingName) prefixPos = encodingName == HtmlEncoding.Utf8 ? 3 : 2;
        EncodingName = encodingName;
        decoder = HtmlEncoding.Resolve(encodingName).GetDecoder();
    }

    static bool IsAsciiCompatible(string name) =>
        name is not (HtmlEncoding.Utf16Le or HtmlEncoding.Utf16Be or HtmlEncoding.Replacement or "ISO-2022-JP");

    /// <summary>Switches to <paramref name="encodingName"/> in place if that cannot change any character decoded so far.</summary>
    public bool TrySwitch(string encodingName)
    {
        if (!AllAscii || !IsAsciiCompatible(EncodingName) || !IsAsciiCompatible(encodingName)) return false;
        // Characters already decoded but not yet read came from ASCII bytes, so they stand as they are.
        decoder = HtmlEncoding.Resolve(encodingName).GetDecoder();
        EncodingName = encodingName;
        return true;
    }

    public override int Read(char[] buffer, int index, int count)
    {
        while (charPos == charLen)
            if (!Decode()) return 0;
        var n = Math.Min(count, charLen - charPos);
        Array.Copy(chars, charPos, buffer, index, n);
        charPos += n;
        return n;
    }

    public override int Read()
    {
        while (charPos == charLen)
            if (!Decode()) return -1;
        return chars[charPos++];
    }

    public override int Peek()
    {
        while (charPos == charLen)
            if (!Decode()) return -1;
        return chars[charPos];
    }

    /// <summary>
    /// Decodes the next run of bytes; false once the input is exhausted and the decoder flushed. While all
    /// bytes so far are ASCII, a run stops before the first byte that is not, so that byte is converted only
    /// when the tokenizer needs it, and a &lt;meta&gt; before it can still switch the decoder in place.
    /// </summary>
    bool Decode()
    {
        charPos = charLen = 0;
        if (pendingStart == pendingEnd)
        {
            int n;
            if (prefixPos < prefix.Length)
            {
                n = Math.Min(bytes.Length, prefix.Length - prefixPos);
                Array.Copy(prefix, prefixPos, bytes, 0, n);
                prefixPos += n;
            }
            else n = streamDone ? 0 : stream.Read(bytes, 0, bytes.Length);

            if (n == 0)
            {
                streamDone = true;
                if (flushed) return false;
                flushed = true;
                charLen = decoder.GetChars(bytes, 0, 0, chars, 0, true);   // a truncated sequence becomes U+FFFD
                return true;
            }
            pendingStart = 0;
            pendingEnd = n;
        }

        var start = pendingStart;
        var end = pendingEnd;
        if (AllAscii)
        {
            var k = start;
            while (k < end && bytes[k] < 0x80) k++;
            if (k == start) AllAscii = false;
            else end = k;
        }

        charLen = decoder.GetChars(bytes, start, end - start, chars, 0, false);
        pendingStart = end;
        return true;
    }
}
