#if NETSTANDARD2_0
// Types the C# compiler needs for records, init accessors and range syntax, which .NET Standard 2.0
// does not provide. They are internal, so they never appear in the package's public surface.

using System.Runtime.CompilerServices;

namespace System.Runtime.CompilerServices
{
    internal static class IsExternalInit { }
}

namespace System
{
    internal readonly struct Index : IEquatable<Index>
    {
        readonly int value;

        public Index(int value, bool fromEnd = false)
        {
            if (value < 0) throw new ArgumentOutOfRangeException(nameof(value), "Value must be non-negative");
            this.value = fromEnd ? ~value : value;
        }

        Index(int value) => this.value = value;

        public static Index Start => new Index(0);
        public static Index End => new Index(~0);
        public static Index FromStart(int value) => new Index(value, false);
        public static Index FromEnd(int value) => new Index(value, true);

        public int Value => value < 0 ? ~value : value;
        public bool IsFromEnd => value < 0;

        public int GetOffset(int length) => IsFromEnd ? length + value + 1 : value;

        public static implicit operator Index(int value) => FromStart(value);

        public bool Equals(Index other) => value == other.value;
        public override bool Equals(object? obj) => obj is Index other && Equals(other);
        public override int GetHashCode() => value;
        public override string ToString() => IsFromEnd ? "^" + Value.ToString() : Value.ToString();
    }

    internal readonly struct Range : IEquatable<Range>
    {
        public Index Start { get; }
        public Index End { get; }

        public Range(Index start, Index end) { Start = start; End = end; }

        public static Range StartAt(Index start) => new Range(start, Index.End);
        public static Range EndAt(Index end) => new Range(Index.Start, end);
        public static Range All => new Range(Index.Start, Index.End);

        public (int Offset, int Length) GetOffsetAndLength(int length)
        {
            var start = Start.GetOffset(length);
            var end = End.GetOffset(length);
            if ((uint)end > (uint)length || (uint)start > (uint)end)
                throw new ArgumentOutOfRangeException(nameof(length));
            return (start, end - start);
        }

        public bool Equals(Range other) => Start.Equals(other.Start) && End.Equals(other.End);
        public override bool Equals(object? obj) => obj is Range other && Equals(other);
        public override int GetHashCode() => Start.GetHashCode() * 31 + End.GetHashCode();
        public override string ToString() => Start + ".." + End;
    }
}
#endif
