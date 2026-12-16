using System;

namespace Knossos.NET.Classes.Helpers
{
    /// <summary>A conjunction of version limits as used by Nebula mod dependencies.</summary>
    internal readonly struct ModVersionConstraint
    {
        private readonly record struct Bound(SemanticVersion Version, bool Inclusive);

        private readonly Bound? lower;
        private readonly Bound? upper;
        private readonly (int Major, int Minor)? revisionLine;
        private readonly bool invalid;

        private ModVersionConstraint(Bound? lower, Bound? upper, (int, int)? revisionLine = null, bool invalid = false)
        {
            this.lower = lower;
            this.upper = upper;
            this.revisionLine = revisionLine;
            this.invalid = invalid;
        }

        private static ModVersionConstraint Invalid => new(null, null, invalid: true);
        private bool IsAny => !invalid && lower == null && upper == null && revisionLine == null;

        public bool CanMatch => !invalid &&
            (lower is not { } minimum ||
                ((revisionLine == null || revisionLine == (minimum.Version.Major, minimum.Version.Minor)) &&
                (upper is not { } maximum || minimum.Version < maximum.Version ||
                    minimum.Inclusive && maximum.Inclusive && minimum.Version.CompareTo(maximum.Version) == 0)));

        public SemanticVersion? LowerVersion => CanMatch ? lower?.Version : null;

        public bool Matches(string? text) => text != null &&
            (IsAny || SemanticVersion.TryParse(text, out var version) && Matches(version));

        public bool TryMatch(string? text, out SemanticVersion version)
        {
            if (text != null && SemanticVersion.TryParse(text, out version)) return Matches(version);
            // An any-version requirement can rank legacy labels using zero precedence.
            version = SemanticVersion.Zero;
            return text != null && IsAny;
        }

        public bool Matches(SemanticVersion version) => IsAny ||
            (!invalid && version.IsValid &&
                (revisionLine == null || revisionLine == (version.Major, version.Minor)) &&
                (lower is not { } minimum || version > minimum.Version || minimum.Inclusive && version.CompareTo(minimum.Version) == 0) &&
                (upper is not { } maximum || version < maximum.Version || maximum.Inclusive && version.CompareTo(maximum.Version) == 0));

        public ModVersionConstraint Intersect(ModVersionConstraint other)
        {
            if (invalid || other.invalid || revisionLine != null && other.revisionLine != null && revisionLine != other.revisionLine)
                return Invalid;

            return new ModVersionConstraint(StricterBound(lower, other.lower, true),
                StricterBound(upper, other.upper, false), revisionLine ?? other.revisionLine);
        }

        private static Bound? StricterBound(Bound? first, Bound? second, bool minimum)
        {
            if (first is not { } a) return second;
            if (second is not { } b) return first;
            var cmp = a.Version.CompareTo(b.Version);
            if (cmp == 0) return a.Inclusive ? b : a;
            return (minimum ? cmp > 0 : cmp < 0) ? a : b;
        }

        public static ModVersionConstraint Parse(string? text)
        {
            if (text == null) return default;

            var result = new ModVersionConstraint();
            var input = text.AsSpan();
            foreach (var range in input.Split('&'))
                result = result.Intersect(ParseRange(input[range].Trim()));
            return result;
        }

        private static ModVersionConstraint ParseRange(ReadOnlySpan<char> text)
        {
            if (text.IsEmpty) return Invalid;
            if (text.SequenceEqual("*")) return default;

            if (text[0] is '[' or '(')
            {
                if (text.Length < 3 || text[^1] is not (']' or ')')) return Invalid;
                var contents = text[1..^1];
                var comma = contents.IndexOf(',');
                if (comma < 0)
                    return text[0] == '[' && text[^1] == ']' ? Comparison("=", contents) : Invalid;

                var start = contents[..comma].Trim();
                var end = contents[(comma + 1)..].Trim();
                if (start.IsEmpty && end.IsEmpty) return Invalid;
                var minimum = start.IsEmpty ? default : Comparison(text[0] == '[' ? ">=" : ">", start);
                var maximum = end.IsEmpty ? default : Comparison(text[^1] == ']' ? "<=" : "<", end);
                return minimum.Intersect(maximum);
            }

            var hyphen = text.IndexOf(" - ", StringComparison.Ordinal);
            if (hyphen >= 0)
                return Comparison(">=", text[..hyphen]).Intersect(Comparison("<=", text[(hyphen + 3)..]));

            var result = new ModVersionConstraint();
            while (!text.IsEmpty)
            {
                var operatorLength = text[0] is '<' or '>' or '=' or '~' ? 1 : 0;
                if (operatorLength > 0 && text.Length > 1 && text[1] == '=') operatorLength++;
                var op = text[..operatorLength];
                text = text[operatorLength..].TrimStart();
                var end = text.IndexOfAny(" \t\r\n,");
                if (end < 0) return result.Intersect(Comparison(op, text));
                result = result.Intersect(Comparison(op, text[..end]));
                text = text[end..].TrimStart();
                if (!text.IsEmpty && text[0] == ',')
                {
                    text = text[1..].TrimStart();
                    if (text.IsEmpty) return Invalid;
                }
            }
            return result;
        }

        private static ModVersionConstraint Comparison(ReadOnlySpan<char> op, ReadOnlySpan<char> text)
        {
            if (!SemanticVersion.TryParse(text, out var version)) return Invalid;

            var inclusive = new Bound(version, true);
            var exclusive = new Bound(version, false);
            return op switch
            {
                "" or "=" or "==" => new ModVersionConstraint(inclusive, inclusive),
                ">=" => new ModVersionConstraint(inclusive, null),
                ">" => new ModVersionConstraint(exclusive, null),
                "<=" => new ModVersionConstraint(null, inclusive),
                "<" => new ModVersionConstraint(null, exclusive),
                "~" => new ModVersionConstraint(inclusive, null, (version.Major, version.Minor)),
                _ => Invalid
            };
        }
    }
}
