using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace RelayFormation
{
    /// <summary>
    /// Kerbalism runs radioisotope generators and fuel cells as processes: the part has a ProcessController with the name of a pseudo resource
    /// (_RTG, _FuelCell), and the process of that name in Kerbalism's profile says what it makes. Found by name; without Kerbalism — no.
    /// </summary>
    internal static class KerbalismPower
    {
        /// <summary>The emergency cell on monopropellant that nearly every pod has: not a supply for an engine on charge.</summary>
        const string PodCell = "_MonopropFuelCell";

        /// <summary>Pseudo resource -> does its process take anything (one that does not always runs). An RTG takes its own isotope (_RTG@…), and Kerbalism keeps it
        /// running. Null — not read yet.</summary>
        static Dictionary<string, bool> makers;
        static bool warned;

        public static bool Makes(PartModule pm, ConfigNode saved)
        {
            const BindingFlags any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            string resource = pm.GetType().GetField("resource", any)?.GetValue(pm) as string;
            if (string.IsNullOrEmpty(resource) || resource == PodCell || !Makers().TryGetValue(resource, out bool takes)) return false;
            if (!takes) return true;
            // a fuel cell counts while it is switched on
            string running = saved != null ? saved.GetValue("running") : pm.GetType().GetField("running", any)?.GetValue(pm)?.ToString();
            return running != null && running.Equals("True", StringComparison.OrdinalIgnoreCase);
        }

        static Dictionary<string, bool> Makers()
        {
            if (makers != null) return makers;
            var found = new Dictionary<string, bool>();
            try
            {
                var profile = AssemblyLoader.loadedAssemblies.Select(a => a.assembly.GetType("KERBALISM.Profile", false)).FirstOrDefault(t => t != null);
                var list = profile?.GetField("processes", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(null) as IEnumerable;
                if (list == null) return found;   // not read yet, or no Kerbalism: asked again
                foreach (object p in list)
                {
                    var t = p.GetType();
                    var outputs = t.GetField("outputs")?.GetValue(p) as IDictionary<string, double>;
                    if (outputs == null || !outputs.TryGetValue("ElectricCharge", out double ec) || !(ec > 0)) continue;
                    bool takes = (t.GetField("inputs")?.GetValue(p) as IDictionary<string, double>)?.Count > 0;
                    foreach (string m in t.GetField("modifiers")?.GetValue(p) as IEnumerable<string> ?? Enumerable.Empty<string>())
                        if (m.StartsWith("_", StringComparison.Ordinal)) found[m] = takes;
                }
                makers = found;
            }
            catch (Exception e)
            {
                if (!warned) Log.Warning($"Kerbalism's processes not read, its generators do not count: {e}");
                warned = true;
            }
            return found;
        }
    }
}
