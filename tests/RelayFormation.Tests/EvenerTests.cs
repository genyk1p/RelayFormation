using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using NUnit.Framework;
using RelayFormation.Core;

namespace RelayFormation.Tests
{
    /// <summary>Relays spread over the planes evenly (todo/relay-formation-even-planes.md).</summary>
    public class EvenerTests
    {
        /// <summary>Gilly of JNSQ: 30 km, a relay at 310 km takes 133 294 s.</summary>
        static readonly BodyInput Gilly = new BodyInput { Mu = 6.6195e7, Radius = 30e3, SafeRadius = 41e3, MaxRadius = 1.1e6 };
        const double Now = 256_895_185;

        static RelayInput Relay(string name, double a, double e, double inc, double arg, double lan, double m0, double epoch, double dv = 14000) => new RelayInput
        {
            Id = name, Name = name, Orbit = new Elements(a, e, Kepler.Rad(inc), Kepler.Rad(lan), Kepler.Rad(arg), m0, epoch),
            DvHave = dv, Mass = 1500, Thrust = 2000, Isp = 4200,
        };

        /// <summary>The player's six relays at Gilly, all in one plane (save of 2026-12-28 14:34).</summary>
        static List<RelayInput> Six() => new List<RelayInput>
        {
            Relay("1", 340913.0776, 0.0021600547, 90.018793, 307.069896, 220.462259, 0.98821076864, 256841808.78),
            Relay("2", 318422.7720, 0.0692789605, 90.005590, 181.500154, 220.462439, 3.18589803833, 256841797.44),
            Relay("3", 340907.3708, 0.0017977281, 91.698490, 46.701490, 220.489673, 5.54387688503, 256841958.50),
            Relay("4", 341334.2041, 0.0025016048, 89.567506, 2.094168, 220.455092, 0.03106927286, 256841821.68),
            Relay("5", 148034.0490, 0.1117939929, 89.950223, 252.400040, 222.512515, 0.34177729512, 256895185.18),
            Relay("6", 341000.0000, 0.0001000000, 90.000000, 0, 220.462439, 0.39261782745, 256895136.12),
        };

        static Settings S(Action<Settings> f = null)
        {
            var s = new Settings { Now = Now, Year = 9203545, Planes = 2, Altitude = 280e3 };
            f?.Invoke(s);
            return s;
        }

        static FormationResult With(List<RelayInput> relays, Settings s, Dictionary<string, int> planes)
        {
            foreach (var kv in planes) s.PlaneOf[kv.Key] = kv.Value;
            return Planner.Plan(Gilly, relays, s);
        }

        [Test]
        public void SixInOnePlaneGoThreeAndThree()
        {
            var now = Planner.Plan(Gilly, Six(), S());
            Assert.That(now.Planes.Select(p => p.Count), Is.EquivalentTo(new[] { 0, 6 }));
            Assert.That(Evener.Possible(Gilly, Six(), S(), now), Is.True);
            var clock = Stopwatch.StartNew();
            var planes = Evener.Find(Gilly, Six(), S(), now);
            TestContext.WriteLine($"{clock.ElapsedMilliseconds} ms");
            Assert.That(planes, Is.Not.Null);
            var f = With(Six(), S(), planes);
            double dv = f.Rows.Sum(r => r.DvNeed);
            TestContext.WriteLine(string.Join(" ", planes.OrderBy(x => x.Key).Select(x => x.Key + ":" + (x.Value + 1))) + $", {dv:F1} m/s, was {now.Rows.Sum(r => r.DvNeed):F1}");
            Assert.That(f.Planes.Select(p => p.Count), Is.EqualTo(new[] { 3, 3 }));
            Assert.That(f.Rows.All(r => r.Status == RowStatus.Planned || r.Status == RowStatus.InFormation), "nobody is left out");

            // no division of three and three is cheaper by more than a turn's mistake of the search
            double best = double.MaxValue;
            for (int mask = 0; mask < 64; mask++)
            {
                if (Enumerable.Range(0, 6).Count(i => (mask >> i & 1) == 1) != 3) continue;
                var g = With(Six(), S(), Enumerable.Range(0, 6).ToDictionary(i => (i + 1).ToString(), i => mask >> i & 1));
                if (g.Verdict == Verdict.Ok) best = Math.Min(best, g.Rows.Sum(r => r.DvNeed));
            }
            TestContext.WriteLine($"best of all {best:F1}");
            Assert.That(dv, Is.LessThan(best + 0.5));
            Assert.That(Evener.Possible(Gilly, Six(), S(), f), Is.False, "even already");
            Assert.That(Evener.Find(Gilly, Six(), S(), f), Is.Null);
        }

        [Test]
        public void FiveGoThreeAndTwo()
        {
            var five = Six().Take(5).ToList();
            var now = Planner.Plan(Gilly, five, S());
            var planes = Evener.Find(Gilly, five, S(), now);
            var f = With(five, S(), planes);
            Assert.That(f.Planes.Select(p => p.Count), Is.EquivalentTo(new[] { 2, 3 }));
            Assert.That(Evener.Possible(Gilly, five, S(), f), Is.False, "one more in a plane is as even as it can be");
        }

        [Test]
        public void SixInThreePlanes()
        {
            var s3 = S(s => s.Planes = 3);
            var now = Planner.Plan(Gilly, Six(), s3);
            var planes = Evener.Find(Gilly, Six(), s3, now);
            var f = With(Six(), S(s => s.Planes = 3), planes);
            Assert.That(f.Planes.Select(p => p.Count), Is.EqualTo(new[] { 2, 2, 2 }));
        }

        /// <summary>Who cannot move stays in its plane, and the rest are spread around: two anchors and four free — one more goes over than stays.</summary>
        [Test]
        public void AnchorsStay()
        {
            var relays = Six();
            relays[0].Mobility = Mobility.NoEngine;
            var now = Planner.Plan(Gilly, relays, S(s => s.Altitude = null));
            Assert.That(now.Verdict, Is.EqualTo(Verdict.Ok));
            var planes = Evener.Find(Gilly, relays, S(s => s.Altitude = null), now);
            Assert.That(planes.ContainsKey("1"), Is.False);
            var f = With(relays, S(s => s.Altitude = null), planes);
            Assert.That(f.Planes.Select(p => p.Count), Is.EqualTo(new[] { 3, 3 }));
            Assert.That(f.Rows.Single(r => r.Input.Id == "1").Plane, Is.EqualTo(now.Rows.Single(r => r.Input.Id == "1").Plane));
        }

        /// <summary>A turn by 90° is some 20 m/s here: who has 15 is not sent, and when only one can go the planes end two and four apart.</summary>
        [Test]
        public void WhoHasNotTheDvIsNotSent()
        {
            var relays = Six();
            foreach (int i in new[] { 0, 2, 5 }) relays[i].DvHave = 15;
            var now = Planner.Plan(Gilly, relays, S());
            var planes = Evener.Find(Gilly, relays, S(), now);
            var f = With(relays, S(), planes);
            Assert.That(f.Planes.Select(p => p.Count), Is.EqualTo(new[] { 3, 3 }));
            foreach (int i in new[] { 0, 2, 5 }) Assert.That(f.Rows[i].Plane, Is.EqualTo(now.Rows[i].Plane), relays[i].Name);

            foreach (int i in new[] { 1, 3 }) relays[i].DvHave = 15;   // only the fifth is left with fuel
            now = Planner.Plan(Gilly, relays, S());
            Assert.That(Evener.Possible(Gilly, relays, S(), now), Is.True);
            f = With(relays, S(), Evener.Find(Gilly, relays, S(), now));
            Assert.That(f.Planes.Select(p => p.Count).OrderBy(x => x), Is.EqualTo(new[] { 1, 5 }));

            relays[4].DvHave = 15;
            now = Planner.Plan(Gilly, relays, S());
            Assert.That(now.Verdict, Is.EqualTo(Verdict.Ok));
            Assert.That(Evener.Possible(Gilly, relays, S(), now), Is.False, "nobody can turn");
        }

        /// <summary>Two groups as they were dropped, and one relay between the planes, too far from both: it is given a plane too.</summary>
        [Test]
        public void TooFarFromEveryPlaneIsTakenIn()
        {
            var relays = Six();
            foreach (int i in new[] { 0, 1 }) relays[i].Orbit = Turned(relays[i].Orbit, 130.46);
            relays[2].Orbit = Turned(relays[2].Orbit, 175);
            var now = Planner.Plan(Gilly, relays, S());
            Assert.That(now.Rows[2].Status, Is.EqualTo(RowStatus.OffPlane));
            Assert.That(now.Planes.Select(p => p.Count).OrderBy(x => x), Is.EqualTo(new[] { 2, 3 }));
            Assert.That(Evener.Possible(Gilly, relays, S(), now), Is.False, "two and three: the button is not for one relay");
        }

        static Elements Turned(Elements o, double lan) => new Elements(o.A, o.E, o.Inc, Kepler.Rad(lan), o.ArgPe, o.M0, o.Epoch);

        /// <summary>Many relays: the search ends in a second or two.</summary>
        [Test]
        public void TwelveInThreePlanes()
        {
            var relays = Six();
            foreach (var r in Six())
            {
                r.Id = r.Name = "x" + r.Id;
                r.Orbit = new Elements(r.Orbit.A, r.Orbit.E, r.Orbit.Inc, r.Orbit.Lan, r.Orbit.ArgPe, r.Orbit.M0 + 0.7, r.Orbit.Epoch);
                relays.Add(r);
            }
            var s = S(x => x.Planes = 3);
            var now = Planner.Plan(Gilly, relays, s);
            var clock = Stopwatch.StartNew();
            var planes = Evener.Find(Gilly, relays, s, now);
            TestContext.WriteLine($"{clock.ElapsedMilliseconds} ms");
            var f = With(relays, S(x => x.Planes = 3), planes);
            Assert.That(f.Planes.Select(p => p.Count), Is.EqualTo(new[] { 4, 4, 4 }));
        }
    }
}
