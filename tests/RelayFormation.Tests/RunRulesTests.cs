using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using RelayFormation.Core;

namespace RelayFormation.Tests
{
    /// <summary>Flying the written formation (todo/relay-formation-autorun-tz.md): when it stops.</summary>
    public class RunRulesTests
    {
        const double Mu = 6.6195e7;   // Gilly of JNSQ
        static readonly Step Burn = new Step { Name = "relay", Ut = 10_000, Dv = 5, Duration = 600 };

        static Other M(double ut) => new Other { Name = "ship", Ut = ut };
        static Other A(double ut) => new Other { Name = "alarm", Alarm = true, Ut = ut };

        [Test]
        public void WhatComesBeforeTheEndOfTheBurnIsInTheWay()
        {
            Assert.That(RunRules.Ahead(Burn, new[] { M(9000) }, 100).Ut, Is.EqualTo(9000));
            Assert.That(RunRules.Ahead(Burn, new[] { M(10_300 + RunRules.ManeuverMargin - 1) }, 100), Is.Not.Null, "right after ours: no time to turn that ship");
            Assert.That(RunRules.Ahead(Burn, new[] { M(10_300 + RunRules.ManeuverMargin + 1) }, 100), Is.Null);
            Assert.That(RunRules.Ahead(Burn, new[] { A(10_300 + RunRules.AlarmMargin - 1) }, 100).Alarm, Is.True);
            Assert.That(RunRules.Ahead(Burn, new[] { A(10_300 + RunRules.AlarmMargin + 1) }, 100), Is.Null);
            Assert.That(RunRules.Ahead(Burn, new[] { M(50) }, 100), Is.Null, "in the past: the player has let it go");
            Assert.That(RunRules.Ahead(Burn, new[] { M(9000), A(500), M(700) }, 100).Ut, Is.EqualTo(500), "the soonest is named");
        }

        [Test]
        public void ABurnThatShouldRunAlreadyIsDueNow()
        {
            Assert.That(Other.Maneuver("tug", 5000, 600, 100).Ut, Is.EqualTo(4700));
            var late = Other.Maneuver("tug", 1000, 4000, 100);   // 40 min of burn, the node in 15: it should have begun
            Assert.That(late.Ut, Is.EqualTo(101));
            Assert.That(RunRules.Ahead(Burn, new[] { late }, 100), Is.SameAs(late));
            Assert.That(Other.Maneuver("tug", 100.5, 4000, 100).Ut, Is.InRange(100.1, 100.5));
        }

        /// <summary>The Δv between two orbits: of a burn at any place, along the motion, out and to the side.</summary>
        [Test]
        public void TheOrbitOffIsAboutTheDv()
        {
            var o = new Elements(310e3, 0.0002, Kepler.Rad(90), Kepler.Rad(220.47), Kepler.Rad(40), 1, 5000);
            Assert.That(RunRules.OrbitOff(o, o, Mu), Is.LessThan(1e-9));
            var later = new Elements(o.A, o.E, o.Inc, o.Lan, o.ArgPe, 3.3, 777);
            Assert.That(RunRules.OrbitOff(o, later, Mu), Is.LessThan(1e-9), "the place along the orbit does not count");
            foreach (double at in new[] { 6000.0, 40_000, 90_000 })
                foreach (var dir in new[] { new Vec3(1, 0, 0), new Vec3(0, 1, 0), new Vec3(0, 0, 1), new Vec3(0, 0, -1) })
                    foreach (double dv in new[] { 0.01, 0.3, 2.0 })
                    {
                        var st = Kepler.StateAt(o, Mu, at);
                        var b = Kepler.FromState(st.R, st.V + Kepler.FromNode(st, dir * dv), Mu, at);
                        Assert.That(RunRules.OrbitOff(o, b, Mu), Is.InRange(0.45 * dv, 1.6 * dv), $"{dir} {dv} at {at}");
                    }
            Assert.That(RunRules.OrbitOff(o, new Elements(-5e5, 1.2, 1, 1, 1, 0, 0), Mu), Is.GreaterThan(1e6), "flown away");
        }

        static WarpHand Hand(out string mod, params string[] calls) => RunRules.Hand(calls, out mod);

        [Test]
        public void WhoHasChangedTheWarp()
        {
            const string set = "Assembly-CSharp|TimeWarp.setRate", pub = "Assembly-CSharp|TimeWarp.SetRate";
            Assert.That(Hand(out _, set, pub, "|SetTimeWarpRate_Patch1", "MechJeb2|MuMech.MechJebModuleWarpController.WarpToUT"), Is.EqualTo(WarpHand.MechJeb));
            Assert.That(Hand(out _, set, pub, "MechJebTweaks|MechJebTweaks.PhysicsWarp.AutoPhysicsWarp.Tick"), Is.EqualTo(WarpHand.MechJeb));
            Assert.That(Hand(out string mod, set, pub, "Kerbalism|KERBALISM.Lib.StopWarp", "Kerbalism|KERBALISM.Message.Post"), Is.EqualTo(WarpHand.Mod));
            Assert.That(mod, Is.EqualTo("Kerbalism"));
            Assert.That(Hand(out _, set, "Assembly-CSharp|TimeWarp.Update"), Is.EqualTo(WarpHand.Player));
            Assert.That(Hand(out _, set, "|DMD<TimeWarp::Update>"), Is.EqualTo(WarpHand.Player), "patched");
            Assert.That(Hand(out _, set, "Assembly-CSharp|TimeWarp.btnSetHighRate", "UnityEngine.UI|UnityEngine.UI.Button.Press"), Is.EqualTo(WarpHand.Player));
            Assert.That(Hand(out _, set, "Assembly-CSharp|TimeWarp+<autoWarpTo>d__97.MoveNext", "UnityEngine.CoreModule|UnityEngine.SetupCoroutine.InvokeMoveNext"), Is.EqualTo(WarpHand.Player));
            Assert.That(Hand(out _, set, "Assembly-CSharp|TimeWarp.FixedUpdate"), Is.EqualTo(WarpHand.Limit));
            Assert.That(Hand(out _, set, pub, "Assembly-CSharp|AlarmTypeBase.TriggerAlarm", "Assembly-CSharp|AlarmClockScenario.Update"), Is.EqualTo(WarpHand.Alarm));
            Assert.That(Hand(out _, set, pub, "Assembly-CSharp|FlightDriver.SetPause"), Is.EqualTo(WarpHand.Game));
        }

        [Test]
        public void WhichChangeStops()
        {
            Assert.That(RunRules.Stops(WarpHand.MechJeb, 5, 0), Is.False);
            Assert.That(RunRules.Stops(WarpHand.Limit, 7, 5), Is.False);
            Assert.That(RunRules.Stops(WarpHand.Mod, 7, 5), Is.False, "brought down ahead of an event, the time still runs");
            Assert.That(RunRules.Stops(WarpHand.Mod, 5, 0), Is.True);
            Assert.That(RunRules.Stops(WarpHand.Player, 5, 4), Is.True);
            Assert.That(RunRules.Stops(WarpHand.Player, 5, 6), Is.True);
            Assert.That(RunRules.Stops(WarpHand.Player, 3, 3), Is.False, "the end of a pause sets the same rate");
            Assert.That(RunRules.Stops(WarpHand.Game, 3, 0), Is.True);
        }

        [Test]
        public void TheEngineIsSilent()
        {
            var w = new BurnWatch();
            Assert.That(w.Silent(0, 5, 5), Is.False);
            Assert.That(w.Silent(15, 5, 5), Is.False);
            Assert.That(w.Silent(21, 5, 5), Is.True, "nothing in 20 s");
            w = new BurnWatch();
            double left = 5;
            for (double t = 0; t < 3000 && left > 0; t += 10, left -= 0.01) Assert.That(w.Silent(t, left, 5), Is.False, "0.001 m/s² is a burn");
            for (double t = 3010; t < 3025; t++) w.Silent(t, 4.9, 5);
            Assert.That(w.Silent(3040, 4.9, 5), Is.True, "turned away: what is left grows");
        }

        [Test]
        public void Tolerances()
        {
            Assert.That(RunRules.Tolerance(0.1), Is.EqualTo(0.05));
            Assert.That(RunRules.Tolerance(20), Is.EqualTo(1));
            Assert.That(RunRules.OrbitTolerance(20), Is.EqualTo(2));
        }
    }
}
