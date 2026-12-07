using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Knossos.NET.Classes
{
    internal static class DlcVersionConstraint
    {
        private const int MaxLength = 32; // Nebula's Dependency.version field.
        private const string Number = @"(?:0|[1-9][0-9]*)";
        private const string Version = @"(?<core>" + Number + @"\." + Number + @"\." + Number + @")"
            + @"(?:-(?<pre>[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?";
        private static readonly Regex versionPattern = new(@"\A" + Version + @"\z", RegexOptions.CultureInvariant);
        private static readonly Regex termPattern = new(
            @"\G\s*(?<op>==|>=|<=|=|>|<|~)?\s*(?<version>" + Version + @")(?=\s|\z)",
            RegexOptions.CultureInvariant);

        internal static bool TryNormalize(string? expression, out string? normalized)
        {
            normalized = null;
            return IsAny(expression) || Parse(expression!, out normalized) != null;
        }

        internal static bool Matches(string? expression, string version)
        {
            if (IsAny(expression)) return true;
            var terms = Parse(expression!, out _);
            var candidate = versionPattern.Match(version);
            return terms != null && IsValidVersion(candidate) && terms.All(term => MatchesTerm(term, candidate));
        }

        internal static (string Operator, string Version)[]? GetComparisons(string? expression)
        {
            if (IsAny(expression)) return Array.Empty<(string, string)>();
            return Parse(expression!, out _)?.Select(term =>
            {
                var op = term.Groups["op"].Value;
                return (op is "" or "=" ? "==" : op, term.Groups["version"].Value);
            }).ToArray();
        }

        private static bool IsAny(string? expression) => string.IsNullOrWhiteSpace(expression)
            || string.Equals(expression.Trim(), "any", StringComparison.OrdinalIgnoreCase);

        private static IReadOnlyList<Match>? Parse(string expression, out string? normalized)
        {
            normalized = null;
            expression = Regex.Replace(expression.Trim(), @"\s+", " ");
            var terms = termPattern.Matches(expression).Cast<Match>().ToArray();
            if (terms.Length == 0 || terms.Sum(term => term.Length) != expression.Length || !terms.All(IsValidVersion))
                return null;
            var canonical = string.Join(" ", terms.Select(term =>
                (term.Groups["op"].Value == "=" ? "==" : term.Groups["op"].Value) + term.Groups["version"].Value));
            if (canonical.Length > MaxLength) return null;
            normalized = canonical;
            return terms;
        }

        private static bool IsValidVersion(Match match) => match.Success && Prerelease(match)
            .All(part => part.Length < 2 || part[0] != '0' || !part.All(char.IsDigit));

        private static string[] Prerelease(Match match) => match.Groups["pre"].Success
            ? match.Groups["pre"].Value.Split('.') : Array.Empty<string>();

        private static bool MatchesTerm(Match term, Match candidate)
        {
            var left = candidate.Groups["core"].Value.Split('.');
            var right = term.Groups["core"].Value.Split('.');
            var order = CompareNumber(left[0], right[0]);
            if (order == 0) order = CompareNumber(left[1], right[1]);
            if (order == 0) order = CompareNumber(left[2], right[2]);
            if (order == 0) order = ComparePrerelease(Prerelease(candidate), Prerelease(term));

            return term.Groups["op"].Value switch
            {
                ">" => order > 0,
                ">=" => order >= 0,
                "<" => order < 0,
                "<=" => order <= 0,
                "~" => left[0] == right[0] && left[1] == right[1] && order >= 0,
                _ => order == 0
            };
        }

        private static int CompareNumber(string left, string right) =>
            left.Length == right.Length ? string.CompareOrdinal(left, right) : left.Length.CompareTo(right.Length);

        private static int ComparePrerelease(string[] left, string[] right)
        {
            if (left.Length == 0 || right.Length == 0)
                return right.Length.CompareTo(left.Length);

            for (var i = 0; i < Math.Min(left.Length, right.Length); i++)
            {
                var leftNumeric = left[i].All(char.IsDigit);
                var rightNumeric = right[i].All(char.IsDigit);
                var order = leftNumeric != rightNumeric ? rightNumeric.CompareTo(leftNumeric)
                    : leftNumeric ? CompareNumber(left[i], right[i]) : string.CompareOrdinal(left[i], right[i]);
                if (order != 0) return order;
            }
            return left.Length.CompareTo(right.Length);
        }
    }
}
