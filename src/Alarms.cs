using System;
using System.Collections.Generic;
using System.Linq;

namespace RelayFormation
{
    /// <summary>
    /// The alarms before the burns: in the stock alarm clock; when another mod switched it off (StockAlarmClockDisabler
    /// destroys its scenario, for those who play with Kerbal Alarm Clock) — in Kerbal Alarm Clock.
    /// </summary>
    internal static class Alarms
    {
        public enum Clock
        {
            /// <summary>Nowhere to set an alarm.</summary>
            None,
            Stock,
            Kerbal,
        }

        /// <summary>What became of the alarms of a plan.</summary>
        public struct Tally
        {
            /// <summary>Alarms in the clock.</summary>
            public int Set;
            /// <summary>Alarms the clock did not take, or with no clock to take them.</summary>
            public int Failed;
            /// <summary>Alarms in the clock that ring at once: the burn starts sooner than the alarm's lead.</summary>
            public int Late;

            public void Add(Tally t)
            {
                Set += t.Set;
                Failed += t.Failed;
                Late += t.Late;
            }
        }

        static bool StockRuns => AlarmClockScenario.Instance != null;

        public static Clock Current => StockRuns ? Clock.Stock : KerbalAlarmClock.Running ? Clock.Kerbal : Clock.None;

        /// <summary>Why no alarm can be set now, the key of the text for the player; null — alarms can be set.</summary>
        public static string Obstacle => Current != Clock.None ? null : KerbalAlarmClock.Installed ? "AlarmsKerbalOff" : "AlarmsNoClock";

        /// <summary>Sets an alarm of a vessel that stops the time warp and shows a message; its id goes into <paramref name="w"/>.</summary>
        /// <param name="ut">When it rings, s.</param>
        /// <param name="nodeUt">The time of the maneuver node it is for, s.</param>
        public static bool Set(Vessel v, string title, string notes, double ut, double nodeUt, FormationScenario.Written w)
        {
            try
            {
                switch (Current)
                {
                    case Clock.Stock:
                        var alarm = new AlarmTypeRaw
                        {
                            title = title,
                            // ConfigNode drops a line break at a save; the two characters pass, and the alarm window shows them as a break
                            description = notes?.Replace("\r", "").Replace("\n", "\\n"),
                            ut = ut,
                            vesselId = v.persistentId,
                            vesselName = v.GetDisplayName(),
                            linkToVessel = true,
                        };
                        alarm.actions.warp = AlarmActions.WarpEnum.KillWarp;
                        alarm.actions.message = AlarmActions.MessageEnum.Yes;
                        if (!AlarmClockScenario.AddAlarm(alarm)) break;
                        w.Alarms.Add(alarm.Id);
                        return true;
                    case Clock.Kerbal:
                        string id = KerbalAlarmClock.Add(title, notes, ut, nodeUt - ut, v.id);
                        if (id == null) break;
                        w.KerbalAlarms.Add(id);
                        return true;
                }
                Log.Warning($"alarm «{title}» not set ({Current})");
            }
            catch (Exception e)
            {
                // the nodes are on the vessel already: the plan goes on without this alarm
                Log.Warning($"alarm «{title}» not set ({Current}): {e}");
            }
            return false;
        }

        /// <summary>
        /// Silences the alarms of a vessel while the formation is flown by itself (<see cref="Run.FormationRun"/>): they would stop its time warp. They stay in
        /// the clock, and what they did is written down in the save: a game loaded in the middle gets them back (<see cref="Unmute"/>).
        /// </summary>
        public static void Mute(FormationScenario.Written w)
        {
            if (StockRuns)
                foreach (uint id in w.Alarms)
                {
                    if (w.Muted.ContainsKey(id) || !AlarmClockScenario.TryGetAlarm(id, out var alarm) || alarm.Triggered) continue;
                    w.Muted[id] = alarm.actions.Duplicate();
                    alarm.actions.warp = AlarmActions.WarpEnum.DoNothing;
                    alarm.actions.message = AlarmActions.MessageEnum.No;
                    alarm.actions.playSound = false;
                }
            if (KerbalAlarmClock.Running)
                foreach (string id in w.KerbalAlarms)
                    if (!w.MutedKerbal.Contains(id) && KerbalAlarmClock.Silence(id, true)) w.MutedKerbal.Add(id);
        }

        /// <summary>Gives the silenced alarms of a vessel back what they did.</summary>
        public static void Unmute(FormationScenario.Written w)
        {
            if (StockRuns)
            {
                foreach (var m in w.Muted)
                    if (AlarmClockScenario.TryGetAlarm(m.Key, out var alarm)) alarm.actions = m.Value.Duplicate();
                w.Muted.Clear();
            }
            if (KerbalAlarmClock.Running)
            {
                foreach (string id in w.MutedKerbal) KerbalAlarmClock.Silence(id, false);
                w.MutedKerbal.Clear();
            }
        }

        /// <summary>Deletes the alarm of a maneuver that is flown: of those of the vessel, the last before its node.</summary>
        public static void Done(FormationScenario.Written w, double nodeUt, double before)
        {
            if (StockRuns)
                foreach (uint id in w.Alarms.ToList())
                {
                    if (!AlarmClockScenario.TryGetAlarm(id, out var alarm)) w.Alarms.Remove(id);   // the player closed it
                    else if (alarm.ut <= nodeUt && alarm.ut > before)
                    {
                        AlarmClockScenario.DeleteAlarm(id);
                        w.Alarms.Remove(id);
                        w.Muted.Remove(id);
                    }
                }
            if (KerbalAlarmClock.Running)
                foreach (var a in KerbalAlarmClock.All().Where(a => w.KerbalAlarms.Contains(a.id) && a.ut <= nodeUt && a.ut > before).ToList())
                {
                    KerbalAlarmClock.Delete(a.id);
                    w.KerbalAlarms.Remove(a.id);
                    w.MutedKerbal.Remove(a.id);
                }
        }

        /// <summary>The alarms of both clocks that will stop the time: the title and the time, s. One that only shows a message is no reason to wait (Homestead sets such a one for every
        /// payday); those silenced here are not among them.</summary>
        public static IEnumerable<(string title, double ut)> Ahead()
        {
            if (StockRuns)
                foreach (var a in AlarmClockScenario.Instance.alarms.Values)
                    if (!a.Triggered && StopsTime(a)) yield return (a.title, a.ut);
            if (KerbalAlarmClock.Running)
                foreach (var a in KerbalAlarmClock.All())
                    if (!a.rung && a.stops) yield return (a.title, a.ut);
        }

        public static bool StopsTime(AlarmTypeBase a) => a.HaltWarp || a.PauseGame;

        /// <summary>Deletes the alarms this mod set for a vessel. Those of a clock that does not run now are remembered: its
        /// mod may come back with them.</summary>
        public static void Clear(FormationScenario.Written w)
        {
            if (StockRuns)
            {
                foreach (uint id in w.Alarms)
                    if (AlarmClockScenario.Instance.alarms.ContainsKey(id))
                        AlarmClockScenario.DeleteAlarm(id);
                w.Alarms.Clear();
                w.Muted.Clear();
            }
            if (KerbalAlarmClock.Running)
            {
                foreach (string id in w.KerbalAlarms) KerbalAlarmClock.Delete(id);
                w.KerbalAlarms.Clear();
                w.MutedKerbal.Clear();
            }
        }

        /// <summary>How many alarms of a vessel belong to a clock that does not run now (<see cref="Clear"/> could not delete them).</summary>
        public static int Kept(FormationScenario.Written w) =>
            (StockRuns ? 0 : w.Alarms.Count) + (KerbalAlarmClock.Running ? 0 : w.KerbalAlarms.Count);
    }
}
