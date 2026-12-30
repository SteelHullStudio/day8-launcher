using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Day8.Launcher
{
    /// <summary>One step of making a world: its name, how long it takes on an ordinary PC, and how long it took here.</summary>
    public sealed class MakeStage
    {
        public string Key, Name;
        public double Expected;
        /// <summary>Seconds it took; null while it is not done.</summary>
        public double? Took;
    }

    /// <summary>
    /// How far the making of a world is, read from the lines the game's server writes: the step it is in, the part that is
    /// done and about how long it still takes. The steps change on lines of the log only. Between two of them the part
    /// grows with the time a step usually takes, and it waits there when a step takes longer: it never says a step is done
    /// that is not. The times are those of worlds made on one PC (30 December 2026, 4 to 12 km); how fast this PC is comes
    /// from the last world it made.
    /// </summary>
    public sealed class MakeProgress
    {
        public readonly List<MakeStage> Stages = new List<MakeStage>();
        /// <summary>Which step it is in (index in <see cref="Stages"/>; the count when all are done).</summary>
        public int At { get; private set; }
        /// <summary>Seconds since the start.</summary>
        public double Seconds { get; private set; }
        /// <summary>The part that is done, 0 to 1. It never goes back.</summary>
        public double Part { get; private set; }
        /// <summary>Seconds it still takes, about; null while nothing can be said of it.</summary>
        public double? Left { get; private set; }

        private readonly string _railway;
        private readonly bool _scripts;
        private double _since;

        /// <param name="size">The world's size in metres.</param>
        /// <param name="scripts">Whether a resource helps make it (d8-world, a railway, a pack).</param>
        /// <param name="railway">The folder of the resource that lays a railway, or null.</param>
        /// <param name="pace">How much longer this PC takes than the one the times are from (<see cref="Pace"/>).</param>
        public MakeProgress(int size, bool scripts, string railway = null, double pace = 1)
        {
            _scripts = scripts || railway != null;
            _railway = railway;
            foreach (var s in Table(size, _scripts, railway != null)) Stages.Add(new MakeStage { Key = s.key, Name = s.name, Expected = s.seconds * pace });
        }

        private static List<(string key, string name, double seconds)> Table(int size, bool scripts, bool railway)
        {
            double a = size / 1024.0 * (size / 1024.0);                       // square kilometres, about
            var t = new List<(string, string, double)> { ("start", "Starting the game's server", 9) };
            if (!scripts) t.Add(("world", "Making the land, the roads and the towns", 12 + 0.55 * a));
            else
            {
                t.Add(("land", railway ? "Shaping the land and laying the railway" : "Shaping the land and the water", 5 + 0.11 * a + (railway ? 10 + 0.2 * a : 0)));
                t.Add(("towns", "Highways, towns and streets", 3 + 0.3 * a));
                t.Add(("buildings", "Choosing and placing the buildings", 6 + 0.05 * a));
                t.Add(("finish", railway ? "Finishing the roads, the streets and the track" : "Finishing the roads and the streets", (2 + 0.8 * a) * (railway ? 1 : 0.65)));
            }
            t.Add(("files", "Writing the files", 4 + 0.05 * a));
            t.Add(("stop", "Stopping the server", 5));
            return t;
        }

        /// <summary>Seconds a world of this kind usually takes, all steps together.</summary>
        public static double Usual(int size, bool scripts, bool railway) => Table(size, scripts, railway).Sum(s => s.seconds);

        /// <summary>How this PC compares, from a world it made: what it took over what is usual, kept between a third and five times.</summary>
        public static double Pace(double took, int size, bool scripts, bool railway) =>
            took > 0 && size > 0 ? Math.Clamp(took / Usual(size, scripts, railway), 0.33, 5) : 1;

        private static readonly Regex Did = new Regex(@"\[Day8\] world: (\S+) did '(\w+)' in", RegexOptions.Compiled);

        private static readonly Regex WorldFile = new Regex(@" Saved '(dtm\.raw|splat\d\.png|biomes\.png|radiation\.png|prefabs\.xml|spawnpoints\.xml|map_info\.xml|main\.ttw)' in", RegexOptions.Compiled);

        private int Index(string key) => Stages.FindIndex(s => s.Key == key);

        /// <summary>The step a line of the log says is going on after it, or -1.</summary>
        private int After(string line)
        {
            if (line.Contains("WorldGenerator:") && line.Contains("Generating ")) return Index(_scripts ? "land" : "world");
            if (WorldFile.IsMatch(line)) return Index("files");              // the world's own files only: the server saves its own lists at the start
            if (!_scripts) return -1;
            if (line.Contains("[Day8] world: ") && line.Contains(" of ground shaped")) return Index("files");
            if (line.Contains("[Day8] world: ") && line.Contains("strip(s) kept free")) return Index("finish");
            var m = Did.Match(line);
            if (!m.Success) return -1;
            switch (m.Groups[2].Value)
            {
                case "first": return _railway == null || m.Groups[1].Value.Equals(_railway, StringComparison.OrdinalIgnoreCase) ? Index("towns") : -1;
                case "towns": return Index("buildings");
                case "ground": return Index("finish");
                default: return -1;
            }
        }

        /// <summary>Takes the last lines of the log and the time since the start.</summary>
        public void Feed(IEnumerable<string> lines, double seconds)
        {
            int at = At;
            foreach (var l in lines ?? Enumerable.Empty<string>()) at = Math.Max(at, After(l ?? ""));
            Go(at, seconds);
        }

        /// <summary>Goes on to a step the launcher itself begins (stop), or to the end (null).</summary>
        public void Next(string key, double seconds) => Go(key == null ? Stages.Count : Math.Max(At, Index(key)), seconds);

        private void Go(int at, double seconds)
        {
            Seconds = Math.Max(Seconds, seconds);
            if (at > At)
            {
                // steps that were passed without a line of their own share the time by what they usually take
                double all = Stages.Skip(At).Take(at - At).Sum(s => s.Expected), took = Seconds - _since;
                for (int i = At; i < at; i++) Stages[i].Took = all > 0 ? took * Stages[i].Expected / all : 0;
                At = at; _since = Seconds;
            }
            double total = Stages.Sum(s => s.Expected);
            if (At >= Stages.Count || total <= 0) { Part = 1; Left = 0; return; }
            double before = Stages.Take(At).Sum(s => s.Expected), now = Stages[At].Expected;
            double inside = now > 0 ? Math.Min(0.95, (Seconds - _since) / now) : 0;
            Part = Math.Clamp(Math.Max(Part, (before + now * inside) / total), 0, 0.99);
            // what the steps so far took against what was expected says more the further it is
            double trust = Math.Min(1, Part / 0.4), measured = Part > 0.02 ? Seconds / Part : total;
            Left = Math.Max(1, (trust * measured + (1 - trust) * total) * (1 - Part));
        }

        /// <summary>The time that is left in words, in steps nobody has to count along with.</summary>
        public static string LeftText(double? seconds)
        {
            if (!(seconds is double s)) return null;
            if (s < 20) return "almost done";
            if (s < 50) return "less than a minute left";
            if (s < 80) return "about a minute left";
            var half = Math.Round(s / 30) / 2;
            return "about " + half.ToString("0.#", CultureInfo.InvariantCulture) + " minutes left";
        }

        public static string Clock(double seconds) => $"{(int)seconds / 60}:{(int)seconds % 60:00}";
    }
}
