using System;
using System.Collections.Generic;
using System.Linq;

namespace RelayFormation.Core
{
    /// <summary>
    /// The relays of a formation of several planes spread over them as evenly as can be, at least Δv (todo/relay-formation-even-planes.md, the
    /// player's word 2026-12-28: six relays dropped in one plane, two planes asked for — three and three). The planner itself takes each relay
    /// to the nearest plane; here the planes are chosen for the player, as if by the buttons of the relays. Anchors stay in their planes, a plane
    /// a relay has not the Δv to turn to is not given to it.
    /// </summary>
    public static class Evener
    {
        /// <summary>Whole plans counted at most to choose between divisions of about the same turns, for one relay; the more relays, the longer a plan
        /// takes (six — 5 ms, twelve — 18 ms).</summary>
        const int MaxPlans = 400;

        /// <summary>The difference between the fullest and the emptiest plane of a plan.</summary>
        public static int Spread(FormationResult f) => f.Planes.Count < 2 ? 0 : f.Planes.Max(p => p.Count) - f.Planes.Min(p => p.Count);

        /// <summary>Can the planes of this plan be made more even? By the price of the turns alone: quick, for the button.</summary>
        public static bool Possible(BodyInput body, IList<RelayInput> relays, Settings s, FormationResult now)
        {
            if (now.Verdict != Verdict.Ok || Spread(now) < 2) return false;
            var nearest = Nearest(body, relays, s);
            var d = Division.Of(body, nearest);
            if (d == null) return false;
            d.Level();
            return d.Spread < Spread(now);
        }

        /// <summary>The planes of the relays (<see cref="Settings.PlaneOf"/>) of the most even formation that costs least; null — there is none more
        /// even than <paramref name="now"/>.</summary>
        public static Dictionary<string, int> Find(BodyInput body, IList<RelayInput> relays, Settings s, FormationResult now)
        {
            if (now.Verdict != Verdict.Ok || Spread(now) < 2) return null;
            var d = Division.Of(body, Nearest(body, relays, s));
            if (d == null) return null;
            d.Level();
            // the turns are the most of the price; what the places cost is known only from a whole plan
            var best = d.Planes();
            var worth = Price(body, relays, s, best);
            int plans = 1, most = Math.Max(20, MaxPlans / Math.Max(1, relays.Count));
            for (bool better = true; better && plans < most;)
            {
                better = false;
                var from = best;
                foreach (var next in Neighbours(d, from))
                {
                    if (++plans > most) break;
                    var w = Price(body, relays, s, next);
                    if (w.CompareTo(worth) >= 0) continue;
                    worth = w;
                    best = next;
                    better = true;
                }
            }
            return worth.Item1 == 0 && worth.Item2 <= Lost(now) && worth.Item3 < Spread(now) ? best : null;
        }

        /// <summary>The formation without the player's choices of planes: each relay in the nearest.</summary>
        static FormationResult Nearest(BodyInput body, IList<RelayInput> relays, Settings s) => Planner.Plan(body, relays, With(s, null));

        static Settings With(Settings s, Dictionary<string, int> planes)
        {
            var c = new Settings
            {
                Altitude = s.Altitude, Inclination = s.Inclination, InclinationTolerancePct = s.InclinationTolerancePct, DriftPerYear = s.DriftPerYear,
                Revolutions = s.Revolutions, Year = s.Year, Now = s.Now, Planes = s.Planes, PlaneSpacingDeg = s.PlaneSpacingDeg, PlanePhaseDeg = s.PlanePhaseDeg,
            };
            if (planes != null)
                foreach (var kv in planes) c.PlaneOf[kv.Key] = kv.Value;
            return c;
        }

        /// <summary>What a division is worth, the less the better: is there a formation; relays left out or short of Δv; the difference between the
        /// planes; Δv in sum.</summary>
        static (int, int, int, double) Price(BodyInput body, IList<RelayInput> relays, Settings s, Dictionary<string, int> planes)
        {
            var f = Planner.Plan(body, relays, With(s, planes));
            return (f.Verdict == Verdict.Ok ? 0 : 1, Lost(f), Spread(f), f.Rows.Sum(r => r.DvNeed));
        }

        /// <summary>Relays left out of a plan as too far from their plane, and those short of Δv.</summary>
        static int Lost(FormationResult f) =>
            f.Rows.Count(r => r.Status == RowStatus.OffPlane && r.Plane >= 0 || r.Status == RowStatus.Anchor && r.AnchorReason == Mobility.Free);

        /// <summary>The divisions one step away: two relays of different planes change places, or one goes to a plane that has one less.</summary>
        static IEnumerable<Dictionary<string, int>> Neighbours(Division d, Dictionary<string, int> from)
        {
            Dictionary<string, int> Moved(params (string id, int plane)[] moves)
            {
                var n = new Dictionary<string, int>(from);
                foreach (var m in moves) n[m.id] = m.plane;
                return n;
            }
            var count = d.Fixed.ToArray();
            foreach (int p in from.Values) count[p]++;
            for (int i = 0; i < d.Ids.Count; i++)
            {
                int a = from[d.Ids[i]];
                for (int j = i + 1; j < d.Ids.Count; j++)
                {
                    int b = from[d.Ids[j]];
                    if (a != b && d.Can(i, b) && d.Can(j, a)) yield return Moved((d.Ids[i], b), (d.Ids[j], a));
                }
                for (int b = 0; b < count.Length; b++)
                    if (count[b] == count[a] - 1 && d.Can(i, b)) yield return Moved((d.Ids[i], b));
            }
        }

        /// <summary>The relays that can move, the price of the turn of each to each plane, and the plane each is given.</summary>
        sealed class Division
        {
            public readonly List<string> Ids = new List<string>();
            /// <summary>Anchors in each plane.</summary>
            public int[] Fixed;
            readonly List<double[]> cost = new List<double[]>();
            readonly List<int> plane = new List<int>();
            int[] count;

            public int Spread => count.Max() - count.Min();
            public bool Can(int relay, int p) => cost[relay][p] < double.MaxValue;

            public Dictionary<string, int> Planes()
            {
                var r = new Dictionary<string, int>();
                for (int i = 0; i < Ids.Count; i++) r[Ids[i]] = plane[i];
                return r;
            }

            /// <summary>Each relay in the plane it turns to at least Δv, by the planes of a plan; those too far from every plane are in too. Null — no plan.</summary>
            public static Division Of(BodyInput body, FormationResult f)
            {
                if (f.Verdict != Verdict.Ok || f.Planes.Count < 2) return null;
                int n = f.Planes.Count;
                var d = new Division { Fixed = new int[n], count = new int[n] };
                foreach (var r in f.Rows)
                {
                    if (r.Status == RowStatus.Anchor && r.Plane >= 0)
                    {
                        d.Fixed[r.Plane]++;
                        d.count[r.Plane]++;
                    }
                    bool moves = r.Status == RowStatus.Planned || r.Status == RowStatus.InFormation || r.Status == RowStatus.OffPlane && r.Plane >= 0;
                    if (!moves || r.Input.Id == null) continue;
                    var el = r.Input.Orbit;
                    double v = Math.Sqrt(body.Mu / el.A);
                    var c = new double[n];
                    int best = -1;
                    for (int p = 0; p < n; p++)
                    {
                        Planner.Frame(f.TargetInc, f.Planes[p].Lan, out _, out _, out var z);
                        double dv = 2 * v * Math.Sin(Vec3.Angle(el.Normal, z) / 2);
                        c[p] = dv <= r.Input.DvHave ? dv : double.MaxValue;
                        if (Finite(c[p]) && (best < 0 || c[p] < c[best])) best = p;
                    }
                    if (best < 0) continue;
                    d.Ids.Add(r.Input.Id);
                    d.cost.Add(c);
                    d.plane.Add(best);
                    d.count[best]++;
                }
                return d;
            }

            static bool Finite(double c) => c < double.MaxValue;

            /// <summary>
            /// Takes relays from the fuller planes to the emptier ones, each time the cheapest way there is — also through a third plane, that gives one
            /// of its own instead — until no two planes joined by such a way differ by two. The least sum of the turns at every step: the
            /// shortest ways of a transport problem.
            /// </summary>
            public void Level()
            {
                int n = count.Length;
                for (int guard = 0; guard <= Ids.Count * n; guard++)
                {
                    int bestFrom = -1, bestTo = -1, bestGain = 1;
                    double bestCost = double.MaxValue;
                    int[] bestPrev = null;
                    for (int a = 0; a < n; a++)
                    {
                        var dist = Ways(a, out var prev);
                        for (int b = 0; b < n; b++)
                        {
                            int gain = count[a] - count[b];
                            if (gain < 2 || !Finite(dist[b]) || gain < bestGain || gain == bestGain && dist[b] >= bestCost) continue;
                            bestGain = gain;
                            bestCost = dist[b];
                            bestFrom = a;
                            bestTo = b;
                            bestPrev = prev;
                        }
                    }
                    if (bestFrom < 0) return;
                    for (int to = bestTo; to != bestFrom; to = bestPrev[to])
                    {
                        int from = bestPrev[to];
                        plane[Cheapest(from, to, out _)] = to;
                    }
                    count[bestFrom]--;
                    count[bestTo]++;
                }
            }

            /// <summary>The relay of plane <paramref name="a"/> that goes to plane <paramref name="b"/> at least more Δv; -1 — none can.</summary>
            int Cheapest(int a, int b, out double more)
            {
                int best = -1;
                more = double.MaxValue;
                for (int i = 0; i < Ids.Count; i++)
                {
                    if (plane[i] != a || !Finite(cost[i][b])) continue;
                    double m = cost[i][b] - cost[i][a];
                    if (best >= 0 && m >= more) continue;
                    best = i;
                    more = m;
                }
                return best;
            }

            /// <summary>The cheapest ways from a plane to the others (Bellman and Ford: a step can be cheaper than nothing).</summary>
            double[] Ways(int from, out int[] prev)
            {
                int n = count.Length;
                var dist = Enumerable.Repeat(double.MaxValue, n).ToArray();
                prev = Enumerable.Repeat(-1, n).ToArray();
                dist[from] = 0;
                for (int round = 1; round < n; round++)
                    for (int a = 0; a < n; a++)
                    {
                        if (!Finite(dist[a])) continue;
                        for (int b = 0; b < n; b++)
                        {
                            if (b == a || b == from || Cheapest(a, b, out double more) < 0 || dist[a] + more >= dist[b] - 1e-9) continue;
                            dist[b] = dist[a] + more;
                            prev[b] = a;
                        }
                    }
                return dist;
            }
        }
    }
}
