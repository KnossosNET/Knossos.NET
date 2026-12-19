using System;
using System.Globalization;

namespace Knossos.NET.Classes.Helpers
{
    /// <summary>Version precedence for FSO builds and Knossos mods.</summary>
    public sealed class SemanticVersion : IComparable<SemanticVersion>, IComparable
    {
        internal int Major { get; }
        internal int Minor { get; }
        internal int Patch { get; }
        internal bool IsValid { get; }
        private readonly string? prerelease;
        internal static readonly SemanticVersion Zero = new(0, 0, 0, null);

        public SemanticVersion(string version)
        {
            if (TryParse(version, out var parsed))
            {
                Major = parsed.Major;
                Minor = parsed.Minor;
                Patch = parsed.Patch;
                IsValid = true;
                prerelease = parsed.prerelease;
            }
            else if (!string.IsNullOrWhiteSpace(version))
            {
                Log.Add(Log.LogSeverity.Error, nameof(SemanticVersion), "Invalid version: " + version);
            }
        }

        private SemanticVersion(int major, int minor, int patch, string? prerelease)
        {
            Major = major;
            Minor = minor;
            Patch = patch;
            IsValid = true;
            this.prerelease = prerelease;
        }

        internal static bool TryParse(ReadOnlySpan<char> text, out SemanticVersion version)
        {
            version = null!;
            text = text.Trim();
            if (text.Contains(' '))
                text = text.ToString().Replace(" ", "", StringComparison.Ordinal);

            var suffix = text.IndexOfAny('-', '+');
            var core = suffix < 0 ? text : text[..suffix];
            Span<Range> fields = stackalloc Range[3];
            var count = core.Split(fields, '.');
            if (count == 0 || !TryParseNumber(core[fields[0]], out var major))
                return false;

            var minor = 0;
            var patch = 0;
            if (count > 1 && !TryParseNumber(core[fields[1]], out minor) ||
                count > 2 && !TryParseNumber(core[fields[2]], out patch))
                return false;

            // Older releases use hyphens and plus signs interchangeably in FSO build suffixes.
            var label = suffix < 0 ? null : text[(suffix + 1)..].ToString()
                .Replace('-', '.').Replace('+', '.').ToLowerInvariant();
            if (label != null && (label.Length == 0 || label.AsSpan().ContainsAnyExcept(VersionLabelCharacters)))
                return false;
            version = new SemanticVersion(major, minor, patch, label);
            return true;
        }

        private static readonly System.Buffers.SearchValues<char> VersionLabelCharacters =
            System.Buffers.SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789._");

        private static bool TryParseNumber(ReadOnlySpan<char> value, out int number) =>
            int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out number);

        public static int Compare(string versionA, string versionB) =>
            new SemanticVersion(versionA).CompareTo(new SemanticVersion(versionB));

        public static int Compare(SemanticVersion versionA, SemanticVersion versionB) => versionA.CompareTo(versionB);

        public int CompareTo(SemanticVersion? other)
        {
            if (other == null) return 1;
            var comparison = Major.CompareTo(other.Major);
            if (comparison != 0) return comparison;
            comparison = Minor.CompareTo(other.Minor);
            if (comparison != 0) return comparison;
            comparison = Patch.CompareTo(other.Patch);
            if (comparison != 0) return comparison;
            if (prerelease == null) return other.prerelease == null ? 0 : 1;
            if (other.prerelease == null) return -1;

            var left = prerelease.AsSpan();
            var right = other.prerelease.AsSpan();
            while (!left.IsEmpty && !right.IsEmpty)
            {
                var first = NextPrereleasePart(ref left, out var firstNumeric);
                var second = NextPrereleasePart(ref right, out var secondNumeric);
                if (firstNumeric != secondNumeric)
                    return firstNumeric ? -1 : 1;

                if (firstNumeric)
                {
                    first = first.TrimStart('0');
                    second = second.TrimStart('0');
                    comparison = first.Length.CompareTo(second.Length);
                    if (comparison != 0) return comparison;
                }
                comparison = first.SequenceCompareTo(second);
                if (comparison != 0) return comparison;
            }
            return left.Length.CompareTo(right.Length);
        }

        // Split at dots and at digit/non-digit transitions so RC10 becomes "rc" and "10".
        private static ReadOnlySpan<char> NextPrereleasePart(ref ReadOnlySpan<char> version, out bool numeric)
        {
            numeric = char.IsAsciiDigit(version[0]);
            var end = 0;
            while (end < version.Length && version[end] != '.' && char.IsAsciiDigit(version[end]) == numeric)
                end++;

            var identifier = version[..end];
            version = end < version.Length && version[end] == '.' ? version[(end + 1)..] : version[end..];
            return identifier;
        }

        public int CompareTo(object? other) => other switch
        {
            null => 1,
            SemanticVersion version => CompareTo(version),
            _ => throw new ArgumentException("Value must be a semantic version.", nameof(other))
        };

        public static bool SatisfiesDependency(string? dependencyVersion, string? version) =>
            ModVersionConstraint.Parse(dependencyVersion).Matches(version);

        public static bool SatisfiesDependency(string? dependencyVersion, SemanticVersion version) =>
            ModVersionConstraint.Parse(dependencyVersion).Matches(version);

        public static bool SastifiesDependency(string? dependencyVersion, string? version) =>
            SatisfiesDependency(dependencyVersion, version);

        public static bool SastifiesDependency(string? dependencyVersion, SemanticVersion version) =>
            SatisfiesDependency(dependencyVersion, version);

        public static bool IsComplexConstraint(string? constraint)
        {
            var text = constraint.AsSpan().Trim();
            return !text.IsEmpty && (text[0] is '[' or '(' || text.IndexOfAny(" \t\r\n,&") >= 0);
        }

        public static string? GetLowerBound(string? constraint) =>
            ModVersionConstraint.Parse(constraint).LowerVersion?.ToString();

        public static bool operator >(SemanticVersion a, SemanticVersion b) => a.CompareTo(b) > 0;
        public static bool operator >=(SemanticVersion a, SemanticVersion b) => a.CompareTo(b) >= 0;
        public static bool operator <(SemanticVersion a, SemanticVersion b) => a.CompareTo(b) < 0;
        public static bool operator <=(SemanticVersion a, SemanticVersion b) => a.CompareTo(b) <= 0;

        public override string ToString() => prerelease == null
            ? FormattableString.Invariant($"{Major}.{Minor}.{Patch}")
            : FormattableString.Invariant($"{Major}.{Minor}.{Patch}-{prerelease}");
    }
}
