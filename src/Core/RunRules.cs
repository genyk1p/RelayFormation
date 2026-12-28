using System;
using System.Collections.Generic;
using System.Linq;

namespace RelayFormation.Core
{
    /// <summary>One maneuver of the written formation that is still to be flown.</summary>
    public sealed class Step
    {
        /// <summary>Its relay (persistentId) and the relay's name.</summary>
        public uint Ship;
        public string Name;
        /// <summary>The time of the node, s; m/s; the burn at full thrust, s (0 — not known).</summary>
        public double Ut, Dv, Duration;

        public double Start => Ut - Duration / 2;
        public double End => Ut + Duration / 2;
    }

    /// <summary>Something that is not of the formation and waits for its time: a maneuver of a ship or an alarm.</summary>
    public sealed class Other
    {
        public string Name;
        public bool Alarm;
        /// <summary>When the player must be there, s: the start of the burn, the ring of the alarm.</summary>
        public double Ut;

        /// <summary>A maneuver of another ship that is still ahead by its node, s: one whose burn should be running already is due now, not past.</summary>
        public static Other Maneuver(string name, double node, double duration, double now) =>
            new Other { Name = name, Ut = Math.Max(node - duration / 2, Math.Min(node, now + 1)) };
    }

    /// <summary>Who has changed the rate of the time warp.</summary>
    public enum WarpHand
    {
        /// <summary>MechJeb, that carries the maneuver out, or its helper MechJebTweaks.</summary>
        MechJeb,
        /// <summary>The game: the ship is too low for this rate, or an event of its orbit is near.</summary>
        Limit,
        /// <summary>The keys and buttons of the warp, the game's own «warp to».</summary>
        Player,
        /// <summary>The alarm clock of the game.</summary>
        Alarm,
        /// <summary>A mod.</summary>
        Mod,
        /// <summary>The game, and it is not clear for what.</summary>
        Game,
    }

    /// <summary>The rules of flying the written formation (todo/relay-formation-autorun-tz.md) that need nothing of the game: any doubt is a stop.</summary>
    public static class RunRules
    {
        /// <summary>A maneuver of another ship keeps this away from ours, s: the player goes there and turns that ship.</summary>
        public const double ManeuverMargin = Planner.SwitchGapSeconds;
        /// <summary>An alarm rings ahead of its event already, s.</summary>
        public const double AlarmMargin = 60;
        /// <summary>Less than this before the start of the burn there is no time to turn the relay, s.</summary>
        public const double TurnSeconds = 60;
        /// <summary>The burn should have begun so long ago: the relay has not turned to it, s.</summary>
        public const double LateSeconds = 60;

        /// <summary>The first of what is not ours that comes before the step is over; null — the way is free. An alarm that has rung and a node that has passed do not
        /// count: the player has let them go.</summary>
        public static Other Ahead(Step step, IEnumerable<Other> others, double now) =>
            others.Where(o => o.Ut > now && o.Ut < step.End + (o.Alarm ? AlarmMargin : ManeuverMargin)).OrderBy(o => o.Ut).FirstOrDefault();

        /// <summary>How much of a maneuver may be left, or how far off the planned orbit it may end, m/s.</summary>
        public static double Tolerance(double dv) => Math.Max(0.05, 0.05 * dv);

        /// <summary>The same for the orbit: a long burn is not the impulse of the plan.</summary>
        public static double OrbitTolerance(double dv) => Math.Max(0.1, 0.1 * dv);

        /// <summary>
        /// How far an orbit is from another, as the Δv it takes to come from one to the other, m/s: by the angular momentum, the vector of the
        /// eccentricity and the energy — they do not depend on where the ship is now. The place along the orbit does not count.
        /// </summary>
        public static double OrbitOff(Elements a, Elements b, double mu)
        {
            if (!(a.A > 0) || !(b.A > 0) || a.E >= 1 || b.E >= 1) return double.MaxValue;
            double v = Math.Sqrt(mu / a.A);
            Vec3 Momentum(Elements o) => o.Normal * Math.Sqrt(mu * o.A * (1 - o.E * o.E));
            Vec3 ToPeriapsis(Elements o)
            {
                Planner.Frame(o.Inc, o.Lan, out var x, out var y, out _);
                return (x * Math.Cos(o.ArgPe) + y * Math.Sin(o.ArgPe)) * o.E;
            }
            double turn = (Momentum(a) - Momentum(b)).Length / a.A;
            double shape = (ToPeriapsis(a) - ToPeriapsis(b)).Length * v / 2;
            double energy = Math.Abs(mu / (2 * a.A) - mu / (2 * b.A)) / v;
            return Math.Max(turn, Math.Max(shape, energy));
        }

        /// <summary>Assemblies that are the game and what it stands on: they do not say who asked.</summary>
        static readonly string[] Common = { "Assembly-CSharp", "UnityEngine", "Unity.", "mscorlib", "System", "0Harmony", "MonoMod", "Mono.", "RelayFormation" };

        /// <summary>
        /// Who has changed the warp, by the calls that led to it, the nearest first, each «assembly|Type.Method». A method patched with Harmony has no
        /// assembly, and its name holds that of the original.
        /// </summary>
        /// <param name="mod">The mod's assembly for <see cref="WarpHand.Mod"/>, else null.</param>
        public static WarpHand Hand(IList<string> calls, out string mod)
        {
            mod = null;
            string firstMod = null;
            bool limit = false, player = false, alarm = false;
            foreach (string call in calls)
            {
                int bar = call.IndexOf('|');
                string assembly = bar > 0 ? call.Substring(0, bar) : "";
                string method = bar >= 0 ? call.Substring(bar + 1) : call;
                if (assembly.StartsWith("MechJeb", StringComparison.OrdinalIgnoreCase) || method.StartsWith("MuMech.", StringComparison.Ordinal)) return WarpHand.MechJeb;
                if (assembly.Length > 0 && !Common.Any(c => assembly.StartsWith(c, StringComparison.OrdinalIgnoreCase)))
                {
                    firstMod = firstMod ?? assembly;
                    continue;
                }
                if (method.Contains("AlarmClock") || method.Contains("AlarmType")) alarm = true;
                if (!method.Contains("TimeWarp")) continue;
                if (method.Contains("FixedUpdate")) limit = true;
                else if (method.Contains("Update") && !method.Contains("updateRate") || method.Contains("btnSet") || method.Contains("autoWarpTo")) player = true;
            }
            if (firstMod != null)
            {
                mod = firstMod;
                return WarpHand.Mod;
            }
            return alarm ? WarpHand.Alarm : limit ? WarpHand.Limit : player ? WarpHand.Player : WarpHand.Game;
        }

        /// <summary>
        /// Is a change of the warp a reason to stop? A mod that only lowers the rate and leaves the time running brings it down ahead of its event
        /// (the autopauses of Homestead, Alarm Warp Guard): the stop itself is still to come.
        /// </summary>
        public static bool Stops(WarpHand hand, int before, int after)
        {
            if (after == before || hand == WarpHand.MechJeb || hand == WarpHand.Limit) return false;
            return !(hand == WarpHand.Mod && after > 0 && after < before);
        }
    }

    /// <summary>Does the burn go on? The engine may be silent for want of a link, of charge, of propellant — MechJeb waits for ever.</summary>
    public sealed class BurnWatch
    {
        /// <summary>So long without any gain, s of the game.</summary>
        public const double SilentSeconds = 20;

        double best = double.MaxValue, since = double.NaN;

        /// <summary>True — the burn stands still.</summary>
        /// <param name="left">What is left of the maneuver, m/s.</param>
        public bool Silent(double now, double left, double dv)
        {
            if (double.IsNaN(since) || left < best - Math.Max(1e-4, 0.001 * dv))
            {
                best = left;
                since = now;
            }
            return now - since > SilentSeconds;
        }
    }
}
