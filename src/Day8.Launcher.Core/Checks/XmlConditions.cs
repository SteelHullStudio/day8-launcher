// Shared file: day8-launcher (src/Day8.Launcher.Core/Checks) and day8-core (src/Day8Core/Checks) hold the same file.
// Change both together; the local tests of each repository compare the two copies when the other checkout is at hand.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Day8.Checks
{
    /// <summary>
    /// The conditions of the game's XML &lt;conditional&gt; blocks (NCalc: and/or/not, comparisons, game_version(), version(),
    /// mod_loaded(), ...) as the Lua converter needs them (day8-core docs/SINGLEPLAYER_AND_LEGACY_MODS.md section 4).
    /// A converted resource works on the game it was converted on and on every newer one (game_version '3.5+'), so:
    /// a game version check that gives the same answer on all of those is decided now; one whose answer a game update
    /// can change becomes GameVersionAtLeast(...) in Lua, checked at every server start; checks on other mods become
    /// ResourceStarted(); anything else (settings, events, xpath probes) stays a condition the game evaluates itself.
    /// </summary>
    public static class XmlConditions
    {
        public enum Kind { True, False, Lua, Game }

        public sealed class Result
        {
            public Kind Kind;
            /// <summary>Kind.Lua: the Lua expression.</summary>
            public string Lua;
            public static readonly Result T = new Result { Kind = Kind.True }, F = new Result { Kind = Kind.False }, G = new Result { Kind = Kind.Game };
            public static Result Of(bool b) => b ? T : F;
        }

        /// <summary>The oldest game Day8 supports: the lowest game a converted resource can meet when nothing else is known.</summary>
        public static readonly int[] OldestGame = { 3, 5, 0, 0 };

        /// <summary>"3.5" / "V 3.5.1 (b16)" / "3.5+" → major, minor, patch, build (missing parts 0); null when there is no version in it.</summary>
        public static int[] Human(string text)
        {
            var m = Regex.Match(text ?? "", @"(\d+)\.(\d+)(?:\.(\d+))?(?:.*?\(b(\d+)\))?");
            if (!m.Success) return null;
            int P(int g) => m.Groups[g].Success ? int.Parse(m.Groups[g].Value, CultureInfo.InvariantCulture) : 0;
            return new[] { P(1), P(2), P(3), P(4) };
        }

        /// <summary>
        /// The game's own game_version() for a game version: System.Version(release, major, minor, build), release 1 for
        /// "V", and from V3 on its minor is minor*10 + patch: game 3.5.0 b16 is 1.3.50.16.
        /// </summary>
        public static long[] Internal(int[] human) =>
            new long[] { 1, human[0], human[0] >= 3 ? human[1] * 10 + human[2] : human[1], human[3] };

        /// <summary>
        /// For the Lua converter: what a cond comes down to for every game from minGame on ("3.5": the game the resource is
        /// converted on; null: the oldest game Day8 supports).
        /// </summary>
        public static Result Evaluate(string cond, string minGame) => Run(cond, new Ctx { Min = Human(minGame) ?? OldestGame });

        /// <summary>For one exact game (tests, a check of what a game would do): every game_version() check is decided.</summary>
        public static Result EvaluateAt(string cond, int[] game) => Run(cond, new Ctx { Exact = Internal(game) });

        private static Result Run(string cond, Ctx ctx)
        {
            try
            {
                var p = new Parser(cond);
                var node = p.Or();
                if (!p.AtEnd) return Result.G;
                return node.Eval(ctx);
            }
            catch (FormatException) { return Result.G; }
        }

        private sealed class Ctx
        {
            /// <summary>The oldest game the resource meets (major, minor, patch, build); every newer one is possible too.</summary>
            public int[] Min;
            /// <summary>Or one exact game, as the game's own Version.</summary>
            public long[] Exact;
        }

        // ------------------------------------------------------------------ parsing (the subset the converter can reason about)

        private abstract class Node
        {
            public abstract Result Eval(Ctx game);
        }

        private sealed class Lit : Node
        {
            public object Value;   // bool, double, string, VersionLit, GameVersionLit, or null for anything the converter cannot know
            public override Result Eval(Ctx game) => Value is bool b ? Result.Of(b) : Result.G;
        }

        private sealed class VersionLit { public long[] Parts; }
        private sealed class GameVersionLit { }

        private sealed class Call : Node
        {
            public string Name; public List<Node> Args;
            public override Result Eval(Ctx game)
            {
                if (Name == "mod_loaded" && Args.Count == 1 && Args[0] is Lit l && l.Value is string s && s.Trim().Length > 0)
                    return new Result { Kind = Kind.Lua, Lua = "ResourceStarted(" + LuaString(s.Trim()) + ")" };
                return Result.G;
            }
        }

        private sealed class Not : Node
        {
            public Node Inner;
            public override Result Eval(Ctx game)
            {
                var r = Inner.Eval(game);
                return r.Kind switch { Kind.True => Result.F, Kind.False => Result.T, Kind.Lua => new Result { Kind = Kind.Lua, Lua = "not " + Wrap(r.Lua) }, _ => Result.G };
            }
        }

        private sealed class Logic : Node
        {
            public bool And; public List<Node> Items;
            public override Result Eval(Ctx game)
            {
                var lua = new List<string>();
                var game_ = false;
                foreach (var it in Items)
                {
                    var r = it.Eval(game);
                    if (r.Kind == (And ? Kind.False : Kind.True)) return r;   // decides the whole expression
                    if (r.Kind == Kind.Lua) lua.Add(Wrap(r.Lua));
                    else if (r.Kind == Kind.Game) game_ = true;
                }
                if (game_) return Result.G;
                if (lua.Count == 0) return Result.Of(And);
                return new Result { Kind = Kind.Lua, Lua = lua.Count == 1 ? lua[0] : string.Join(And ? " and " : " or ", lua) };
            }
        }

        private sealed class Compare : Node
        {
            public string Op; public Node Left, Right;
            public override Result Eval(Ctx game)
            {
                // game_version() against version(...): decided when the game version is known well enough.
                var l = (Left as Lit)?.Value ?? (Left is Call lc && lc.Name == "game_version" && lc.Args.Count == 0 ? new GameVersionLit() : (object)(Left is Call lv ? VersionOf(lv) : null));
                var r = (Right as Lit)?.Value ?? (Right is Call rc && rc.Name == "game_version" && rc.Args.Count == 0 ? new GameVersionLit() : (object)(Right is Call rv ? VersionOf(rv) : null));
                string op = Op;
                if (l is VersionLit && r is GameVersionLit) { (l, r) = (r, l); op = Flip(op); }
                if (l is GameVersionLit && r is VersionLit v)
                {
                    if (game.Exact != null) return Result.Of(Apply(op, CompareVersion(game.Exact, v.Parts)));
                    return Range(op, v.Parts, game.Min);
                }
                if (l is double a && r is double b) return Result.Of(Apply(op, a.CompareTo(b)));
                if (l is bool x && r is bool y && (op == "==" || op == "!=")) return Result.Of((x == y) == (op == "=="));
                return Result.G;
            }

            private static VersionLit VersionOf(Call c)
            {
                if (c.Name != "version" || c.Args.Count < 2 || c.Args.Count > 4) return null;
                var parts = new long[4] { -1, -1, -1, -1 };   // System.Version: a part that is not given is -1
                for (int i = 0; i < c.Args.Count; i++)
                {
                    if (!(c.Args[i] is Lit li && li.Value is double d && d >= 0 && d == Math.Floor(d))) return null;
                    parts[i] = (long)d;
                }
                return new VersionLit { Parts = parts };
            }

            /// <summary>System.Version's order: part by part, a part that is not given (-1) below every given one.</summary>
            private static int CompareVersion(long[] a, long[] b)
            {
                for (int i = 0; i < 4; i++) if (a[i] != b[i]) return a[i] < b[i] ? -1 : 1;
                return 0;
            }

            /// <summary>
            /// game_version() op v for every game from min on. "&gt;=" and "&gt;" hold from some game on (a threshold), "&lt;" and
            /// "&lt;=" until it: when the threshold is at or below min the answer is the same for all those games; else it
            /// becomes a Lua check at server start. "==" and "!=" stay with the game.
            /// </summary>
            private static Result Range(string op, long[] v, int[] min)
            {
                if (op == "==" || op == "!=") return Result.G;
                // game >= v (or game > v) ⟺ game >= the threshold; game < v ⟺ not (game >= v); game <= v ⟺ not (game > v).
                var strict = op == ">" || op == "<=";
                var atLeast = op == ">=" || op == ">";
                var t = Threshold(v, strict);
                bool? always = t == null ? (v[0] < 1) : (bool?)null;   // an Alpha version: every V game is newer; release 2+: none is
                if (always == null && CompareHuman(t, min) <= 0) always = true;
                if (always != null) return Result.Of(atLeast ? always.Value : !always.Value);
                var call = "GameVersionAtLeast(" + string.Join(", ", Trim(t)) + ")";
                return new Result { Kind = Kind.Lua, Lua = atLeast ? call : "not " + call };
            }

            /// <summary>The first game (major, minor, patch, build) whose game_version() is at least v (strict: above v); null when the release type decides.</summary>
            private static int[] Threshold(long[] v, bool strict)
            {
                if (v[0] != 1) return null;
                long major = v[1], minor = v[2], build = v[3];
                long[] t;   // the game's own (release, major, minor, build)
                if (minor < 0) t = new long[] { 1, major, 0, 0 };                     // version(1, 3): any 3.x is above it
                else if (build < 0) t = new long[] { 1, major, minor, 0 };            // version(1, 3, 50): 3.5.0 b0 is above it
                else t = new long[] { 1, major, minor, strict ? build + 1 : build };
                return major >= 3 ? new[] { (int)t[1], (int)(t[2] / 10), (int)(t[2] % 10), (int)t[3] } : new[] { (int)t[1], (int)t[2], 0, (int)t[3] };
            }

            private static int CompareHuman(int[] a, int[] b)
            {
                for (int i = 0; i < 4; i++) if (a[i] != b[i]) return a[i] < b[i] ? -1 : 1;
                return 0;
            }

            /// <summary>3, 6, 0, 0 → 3, 6 (GameVersionAtLeast takes missing parts as 0).</summary>
            private static IEnumerable<int> Trim(int[] t)
            {
                var n = 4;
                while (n > 1 && t[n - 1] == 0) n--;
                return t.Take(n);
            }

            private static bool Apply(string op, int c) => op switch
            {
                ">=" => c >= 0, ">" => c > 0, "<=" => c <= 0, "<" => c < 0, "==" => c == 0, "!=" => c != 0, _ => throw new FormatException(),
            };

            private static string Flip(string op) => op switch { ">=" => "<=", "<=" => ">=", ">" => "<", "<" => ">", _ => op };
        }

        /// <summary>A Lua string literal in single quotes (what the converter writes).</summary>
        public static string LuaString(string s)
        {
            var sb = new StringBuilder("'");
            foreach (var c in s ?? "")
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '\'': sb.Append("\\'"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20 || c == 0x7f) sb.Append('\\').Append(((int)c).ToString("000", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.Append('\'').ToString();
        }

        private static string Wrap(string lua) => Regex.IsMatch(lua, @"^(not )?ResourceStarted\('(?:[^'\\]|\\.)*'\)$") ? lua : "(" + lua + ")";

        private sealed class Parser
        {
            private readonly List<string> _t = new List<string>();
            private int _i;
            public Parser(string s)
            {
                var rx = new Regex(@"\s*(?:(?<s>'(?:[^']|'')*')|(?<n>\d+(?:\.\d+)?)|(?<id>[A-Za-z_][A-Za-z0-9_]*)|(?<op>&&|\|\||>=|<=|==|!=|<>|[()<>=!,]))");
                int pos = 0;
                while (pos < s.Length)
                {
                    if (char.IsWhiteSpace(s[pos])) { pos++; continue; }
                    var m = rx.Match(s, pos);
                    if (!m.Success || m.Index != pos) throw new FormatException();
                    _t.Add(m.Value.Trim());
                    pos += m.Length;
                }
            }
            public bool AtEnd => _i >= _t.Count;
            private string Peek => _i < _t.Count ? _t[_i] : null;
            private bool Eat(params string[] any) { if (Peek != null && any.Any(a => string.Equals(a, Peek, StringComparison.OrdinalIgnoreCase))) { _i++; return true; } return false; }

            public Node Or()
            {
                var items = new List<Node> { And() };
                while (Eat("or", "||")) items.Add(And());
                return items.Count == 1 ? items[0] : new Logic { And = false, Items = items };
            }
            private Node And()
            {
                var items = new List<Node> { Unary() };
                while (Eat("and", "&&")) items.Add(Unary());
                return items.Count == 1 ? items[0] : new Logic { And = true, Items = items };
            }
            private Node Unary()
            {
                if (Eat("not", "!")) return new Not { Inner = Unary() };
                var left = Primary();
                var op = Peek;
                if (op != null && new[] { ">=", "<=", ">", "<", "==", "=", "!=", "<>" }.Contains(op))
                {
                    _i++;
                    var right = Primary();
                    return new Compare { Op = op == "=" ? "==" : op == "<>" ? "!=" : op, Left = left, Right = right };
                }
                return left;
            }
            private Node Primary()
            {
                var t = Peek ?? throw new FormatException();
                _i++;
                if (t == "(") { var n = Or(); if (!Eat(")")) throw new FormatException(); return n; }
                if (t.StartsWith("'")) return new Lit { Value = t.Substring(1, t.Length - 2).Replace("''", "'") };
                if (char.IsDigit(t[0])) return new Lit { Value = double.Parse(t, CultureInfo.InvariantCulture) };
                if (t.Equals("true", StringComparison.OrdinalIgnoreCase)) return new Lit { Value = true };
                if (t.Equals("false", StringComparison.OrdinalIgnoreCase)) return new Lit { Value = false };
                if (char.IsLetter(t[0]) || t[0] == '_')
                {
                    if (!Eat("(")) return new Lit { Value = null };   // a parameter: only the game knows it
                    var args = new List<Node>();
                    if (!Eat(")"))
                    {
                        do args.Add(Or()); while (Eat(","));
                        if (!Eat(")")) throw new FormatException();
                    }
                    return new Call { Name = t.ToLowerInvariant(), Args = args };
                }
                throw new FormatException();
            }
        }
    }
}
