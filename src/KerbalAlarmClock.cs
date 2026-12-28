using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace RelayFormation
{
    /// <summary>
    /// Alarms in the mod Kerbal Alarm Clock, for players who switched the stock clock off. Found by name when the game runs:
    /// the mod is not needed to build or to play. Its public API, the way its author's KACWrapper.cs uses it (MIT,
    /// CREDITS.txt): KerbalAlarmClock.APIInstance, CreateAlarm, DeleteAlarm and the list «alarms».
    /// </summary>
    internal static class KerbalAlarmClock
    {
        static bool looked;
        static Type clock;              // the mod's main class; null — the mod is not there
        static FieldInfo instance, alarms;
        static MethodInfo create, delete;
        static object maneuver;         // KACAlarm.AlarmTypeEnum.Maneuver
        static bool detailsWarned;

        public static bool Installed
        {
            get
            {
                Find();
                return clock != null;
            }
        }

        /// <summary>The mod is there and takes alarms in this scene.</summary>
        public static bool Running
        {
            get
            {
                Find();
                return create != null && Instance() != null;
            }
        }

        static object Instance()
        {
            var o = instance?.GetValue(null);
            return o is UnityEngine.Object u && u == null ? null : o;   // an object Unity has destroyed is none
        }

        static void Find()
        {
            if (looked) return;
            looked = true;
            foreach (var a in AssemblyLoader.loadedAssemblies)
            {
                clock = a.assembly?.GetType("KerbalAlarmClock.KerbalAlarmClock", false);
                if (clock != null) break;
            }
            if (clock == null) return;
            try
            {
                instance = clock.GetField("APIInstance", BindingFlags.Public | BindingFlags.Static);
                alarms = clock.GetField("alarms", BindingFlags.Public | BindingFlags.Static);
                var c = clock.GetMethod("CreateAlarm", BindingFlags.Public | BindingFlags.Instance);
                delete = clock.GetMethod("DeleteAlarm", BindingFlags.Public | BindingFlags.Instance, null, new[] { typeof(string) }, null);
                if (instance == null || c == null || delete == null) throw new MissingMemberException("no APIInstance, CreateAlarm or DeleteAlarm");
                // checked before any alarm is made: one whose id we do not get could never be deleted
                if (c.ReturnType != typeof(string)) throw new MissingMemberException($"CreateAlarm returns {c.ReturnType}, not an id");
                maneuver = Enum.Parse(c.GetParameters()[0].ParameterType, "Maneuver");
                create = c;
            }
            catch (Exception e)
            {
                Log.Warning($"Kerbal Alarm Clock {clock.Assembly.GetName().Version} has another API, no alarms can be set in it: {e.Message}");
            }
        }

        /// <summary>A new alarm of a vessel that stops the time warp and shows a message. Returns its id, null — not made.</summary>
        /// <param name="ut">When it rings, s.</param>
        /// <param name="margin">How long before the burn's node that is, s: the clock shows both times.</param>
        public static string Add(string title, string notes, double ut, double margin, Guid vessel)
        {
            var id = create.Invoke(Instance(), new[] { maneuver, title, ut }) as string;
            if (string.IsNullOrEmpty(id)) return null;
            try
            {
                var alarm = (alarms?.GetValue(null) as IEnumerable)?.Cast<object>()
                    .FirstOrDefault(a => (string)a.GetType().GetField("ID").GetValue(a) == id)
                    ?? throw new MissingMemberException("the new alarm is not in the list");
                var t = alarm.GetType();
                t.GetField("VesselID").SetValue(alarm, vessel.ToString());
                t.GetField("Notes").SetValue(alarm, notes);
                t.GetField("AlarmMarginSecs").SetValue(alarm, margin);
                var action = t.GetProperty("AlarmActionConvert");
                action.SetValue(alarm, Enum.Parse(action.PropertyType, Action));
            }
            catch (Exception e)
            {
                // it rings at its time all the same, only without its vessel or text
                if (!detailsWarned) Log.Warning($"details of an alarm in Kerbal Alarm Clock not set: {e}");
                detailsWarned = true;
            }
            return id;
        }

        static object Alarm(string id) => (alarms?.GetValue(null) as IEnumerable)?.Cast<object>().FirstOrDefault(a => Id(a) == id);

        static string Id(object alarm) => (string)alarm.GetType().GetField("ID").GetValue(alarm);

        /// <summary>All alarms: has it rung already, does it stop the warp.</summary>
        public static List<(string id, string title, double ut, bool rung, bool stops)> All()
        {
            var list = new List<(string, string, double, bool, bool)>();
            try
            {
                foreach (object a in (alarms?.GetValue(null) as IEnumerable)?.Cast<object>() ?? Enumerable.Empty<object>())
                {
                    var t = a.GetType();
                    bool rung = t.GetField("Triggered")?.GetValue(a) is bool b && b;
                    double ut = Convert.ToDouble(t.GetProperty("AlarmTimeUT").GetValue(a, null));
                    string action = t.GetProperty("AlarmActionConvert").GetValue(a, null).ToString();
                    list.Add((Id(a), t.GetField("Name")?.GetValue(a) as string ?? "?", ut, rung, !action.StartsWith(Silent, StringComparison.Ordinal) && action != "MessageOnly"));
                }
            }
            catch (Exception e)
            {
                if (!allWarned) Log.Warning($"the alarms of Kerbal Alarm Clock are not read, they will stop the formation only when they ring: {e}");
                allWarned = true;
            }
            return list;
        }

        const string Silent = "DoNothing", Action = "KillWarp";
        static bool allWarned;

        /// <summary>An alarm made here (<see cref="Add"/>) does nothing when its time comes, or again what it was made for. False — it is not there.</summary>
        public static bool Silence(string id, bool on)
        {
            try
            {
                object a = Alarm(id);
                if (a == null) return false;
                var p = a.GetType().GetProperty("AlarmActionConvert");
                p.SetValue(a, Enum.Parse(p.PropertyType, on ? Silent : Action));
                return true;
            }
            catch (Exception e)
            {
                Log.Warning($"an alarm in Kerbal Alarm Clock is not {(on ? "silenced, it will stop the formation" : "given its action back, it will not ring")}: {e.Message}");
                return false;
            }
        }

        /// <summary>Deletes an alarm; one that is gone already (the player closed it) is no error.</summary>
        public static void Delete(string id) => delete.Invoke(Instance(), new object[] { id });
    }
}
