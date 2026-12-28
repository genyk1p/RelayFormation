using System;
using System.Linq;
using System.Reflection;

namespace RelayFormation.Run
{
    /// <summary>MechJeb's executor of maneuvers, found by name: the mod is needed neither to build this one nor to play with it.</summary>
    internal static class MechJeb
    {
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.IgnoreCase;
        /// <summary>The part module that carries MechJeb.</summary>
        const string Module = "MechJebCore";

        static bool looked;
        static MethodInfo master, one, abort;
        static FieldInfo node, state, autowarp, ignition;
        static PropertyInfo enabled;
        static object burn;

        /// <summary>MechJeb is installed, and its executor is the one this mod knows.</summary>
        public static bool There
        {
            get
            {
                Look();
                return burn != null;
            }
        }

        static void Look()
        {
            if (looked) return;
            looked = true;
            Type core = null, ext = null;
            foreach (var a in AssemblyLoader.loadedAssemblies)
            {
                core = a.assembly?.GetType("MuMech." + Module, false);
                if (core == null) continue;
                ext = a.assembly.GetType("MuMech.VesselExtensions", false);
                break;
            }
            if (core == null) return;
            try
            {
                master = Need(ext?.GetMethod("GetMasterMechJeb", Any, null, new[] { typeof(Vessel) }, null), "VesselExtensions.GetMasterMechJeb");
                node = Need(core.GetField("Node", Any), "MechJebCore.Node");
                var t = node.FieldType;
                one = Need(t.GetMethod("ExecuteOneNode", Any, null, new[] { typeof(object) }, null), "ExecuteOneNode");
                abort = Need(t.GetMethod("Abort", Any, null, Type.EmptyTypes, null), "Abort");
                enabled = Need(t.GetProperty("Enabled", Any), "Enabled");
                state = Need(t.GetField("State", Any), "State");
                autowarp = Need(t.GetField("Autowarp", Any), "Autowarp");
                if (autowarp.FieldType != typeof(bool)) throw new MissingMemberException("Autowarp is " + autowarp.FieldType);
                ignition = t.GetField("_ignitionUT", Any);   // it can do without
                burn = Enum.Parse(state.FieldType, "BURN");
            }
            catch (Exception e)
            {
                Log.Warning($"MechJeb {core.Assembly.GetName().Version} has another executor of maneuvers, the formation cannot be flown by it: {e.Message}");
            }
        }

        static T Need<T>(T member, string name) where T : class => member ?? throw new MissingMemberException("no " + name);

        /// <summary>The executor of a loaded ship; null — the ship has no MechJeb.</summary>
        public static Executor Of(Vessel v)
        {
            object core = There && v != null && v.loaded ? master.Invoke(null, new object[] { v }) : null;
            object n = core != null ? node.GetValue(core) : null;
            return n != null ? new Executor(core, n) : null;
        }

        /// <summary>Has a ship MechJeb on board, loaded or not?</summary>
        public static bool On(Vessel v)
        {
            if (v.loaded) return Of(v) != null;
            var parts = v.protoVessel?.protoPartSnapshots;
            return parts != null && parts.Any(p => p.modules.Any(m => m.moduleName == Module));
        }

        internal sealed class Executor
        {
            readonly PartModule core;
            readonly object it;

            public Executor(object core, object it)
            {
                this.core = core as PartModule;
                this.it = it;
            }

            public bool Enabled => (bool)enabled.GetValue(it, null);
            /// <summary>The burn is on, or waits only for the ship to obey.</summary>
            public bool Burning => burn.Equals(state.GetValue(it));

            /// <summary>When it starts the burn, s; 0 — it has not counted yet (<see cref="FlyOne"/>).</summary>
            public double Ignition => ignition?.GetValue(it) is double ut ? ut : 0;

            public bool Autowarp
            {
                get => (bool)autowarp.GetValue(it);
                set => autowarp.SetValue(it, value);
            }

            /// <summary>The first maneuver of the ship and no more; <paramref name="user"/> — who asks, MechJeb keeps the list. The start of the last burn is forgotten first: MechJeb
            /// counts anew only at its next step of physics.</summary>
            public void FlyOne(object user)
            {
                ignition?.SetValue(it, 0.0);
                one.Invoke(it, new[] { user });
            }

            /// <summary>Writes the settings of MechJeb into its files: left to itself, it does not when the flight is left.</summary>
            public void Save()
            {
                if (core != null) core.OnSave(null);
            }

            /// <summary>Lets go of the ship: throttle shut, warp down.</summary>
            public void Abort() => abort.Invoke(it, null);
        }
    }
}
