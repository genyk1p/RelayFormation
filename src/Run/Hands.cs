using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;

namespace RelayFormation.Run
{
    /// <summary>The author's other mods, found by name, and who has called.</summary>
    internal static class Hands
    {
        const BindingFlags Any = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        static bool looked;
        static PropertyInfo held;
        static FieldInfo taken;

        static void Look()
        {
            if (looked) return;
            looked = true;
            foreach (var a in AssemblyLoader.loadedAssemblies)
            {
                held = held ?? a.assembly?.GetType("MechJebTweaks.WarpGuard.WarpHold", false)?.GetProperty("On", Any);
                taken = taken ?? a.assembly?.GetType("AlarmWarpGuard.Maneuvers.Taken", false)?.GetField("By", Any);
            }
            if (taken != null && taken.FieldType != typeof(Func<uint, double, bool>)) taken = null;
        }

        /// <summary>MechJebTweaks keeps MechJeb from raising the warp: an event has stopped the time, or would have.</summary>
        public static bool Held()
        {
            Look();
            return held?.GetValue(null, null) is bool on && on;
        }

        /// <summary>Alarm Warp Guard stops the time before the maneuver of any ship and when one is late: the maneuvers, by ship and time, that are cared for
        /// here; null — none.</summary>
        public static void Take(Func<uint, double, bool> which)
        {
            Look();
            taken?.SetValue(null, which);
        }

        /// <summary>The name the player knows a mod by: its folder in GameData, for its assembly may be called otherwise.</summary>
        public static string Folder(string assembly)
        {
            foreach (var a in AssemblyLoader.loadedAssemblies)
                if (a.assembly?.GetName().Name == assembly && !string.IsNullOrEmpty(a.url)) return a.url.Split('/', '\\')[0];
            return assembly;
        }

        /// <summary>The calls that led here, the nearest first, as <see cref="Core.RunRules.Hand"/> reads them. Asked only when the rate of the warp changes.</summary>
        public static List<string> Calls()
        {
            var list = new List<string>();
            foreach (var frame in new StackTrace(2, false).GetFrames() ?? new StackFrame[0])
            {
                var m = frame.GetMethod();
                if (m != null) list.Add((m.DeclaringType?.Assembly.GetName().Name ?? "") + "|" + (m.DeclaringType != null ? m.DeclaringType.FullName + "." : "") + m.Name);
            }
            return list;
        }
    }
}
