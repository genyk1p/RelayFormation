using System;
using System.Collections.Generic;
using System.Linq;
using RelayFormation.Core;
using UnityEngine;

namespace RelayFormation
{
    /// <summary>One relay of the game: the vessel and what the planner needs of it.</summary>
    internal sealed class RelayInfo
    {
        public Vessel Vessel;
        public RelayInput Input;
        /// <summary>The engine the Δv is counted for (its title), or null.</summary>
        public string Engine;
        /// <summary>Its engine needs electric charge: charge a second at full thrust, charge on board, a generator seen.</summary>
        public bool NeedsPower;
        public double PowerRate, PowerStored;
        public bool HasGenerator;
        /// <summary>A contract has put it here (a satellite to repair or to finish): out of the formation until the player ticks it.</summary>
        public bool OfContract;
        /// <summary>Maneuver nodes on it: all, and those this mod wrote (still ahead).</summary>
        public int Nodes, OurNodes;
        public double NextOurNode;
    }

    /// <summary>Finds the relays of a body (vessels with a relay antenna, loaded or not) and counts their Δv: the engine (or
    /// RCS) with the most Δv on the propellant on board, as the stock rocket equation gives it; for a vessel not loaded — by
    /// its parts and resources in the save.</summary>
    internal static class RelayScan
    {
        const double G0 = 9.80665;
        static readonly Dictionary<Guid, (int parts, bool relay)> relayCache = new Dictionary<Guid, (int, bool)>();

        public static IEnumerable<Vessel> Candidates() =>
            FlightGlobals.Vessels.Where(v => v != null && v.vesselType != VesselType.SpaceObject && v.vesselType != VesselType.Flag
                                             && v.vesselType != VesselType.EVA && v.vesselType != VesselType.DeployedScienceController
                                             && v.vesselType != VesselType.DeployedSciencePart && v.vesselType != VesselType.DroppedPart
                                             && IsRelay(v));

        /// <summary>Bodies that have a relay about them, in the order of the game's list.</summary>
        public static List<CelestialBody> Bodies()
        {
            var with = new HashSet<CelestialBody>(Candidates().Select(v => v.mainBody).Where(b => b != null));
            return FlightGlobals.Bodies.Where(with.Contains).ToList();
        }

        public static bool IsRelay(Vessel v)
        {
            int parts = v.loaded ? v.parts.Count : v.protoVessel?.protoPartSnapshots?.Count ?? 0;
            if (relayCache.TryGetValue(v.id, out var c) && c.parts == parts) return c.relay;
            bool relay = false;
            try
            {
                if (v.loaded)
                    relay = v.parts.Any(p => p.Modules.OfType<ModuleDataTransmitter>().Any(m => m.antennaType == AntennaType.RELAY));
                else if (v.protoVessel != null)
                    relay = v.protoVessel.protoPartSnapshots.Any(pps =>
                        pps.partInfo?.partPrefab != null &&
                        pps.partInfo.partPrefab.Modules.OfType<ModuleDataTransmitter>().Any(m => m.antennaType == AntennaType.RELAY));
            }
            catch (Exception e)
            {
                // not cached: read again next time rather than hide the relay until its parts change
                Log.Warning($"relay antenna of «{v.vesselName}» not read: {e.Message}");
                return false;
            }
            relayCache[v.id] = (parts, relay);
            return relay;
        }

        public static Elements ElementsOf(Orbit o) =>
            new Elements(o.semiMajorAxis, o.eccentricity, o.inclination * Math.PI / 180, o.LAN * Math.PI / 180,
                o.argumentOfPeriapsis * Math.PI / 180, o.meanAnomalyAtEpoch, o.epoch);

        public static BodyInput BodyOf(CelestialBody b)
        {
            double terrain = b.pqsController != null ? Math.Max(0, b.pqsController.mapMaxHeight) : 0;
            double atm = b.atmosphere ? b.atmosphereDepth : 0;
            double soi = double.IsInfinity(b.sphereOfInfluence) || b.sphereOfInfluence <= 0 ? 1e18 : b.sphereOfInfluence;
            return new BodyInput
            {
                Mu = b.gravParameter,
                Radius = b.Radius,
                SafeRadius = b.Radius + Math.Max(atm, terrain) + Math.Max(5000, 0.01 * b.Radius),
                MaxRadius = 0.9 * soi,
                Moons = b.orbitingBodies.Where(m => m != null && m.orbit != null && Known(m)).Select(m => new MoonBand
                {
                    Name = m.displayName.LocalizeRemoveGender(),
                    Low = m.orbit.PeR - m.sphereOfInfluence,
                    High = m.orbit.ApR + m.sphereOfInfluence,
                }).OrderBy(m => m.Low).ToList(),
            };
        }

        /// <summary>A moon the player knows of: another mod may keep bodies undiscovered (their name unknown), and a warning would give one away.</summary>
        static bool Known(CelestialBody b) => b.DiscoveryInfo == null || b.DiscoveryInfo.HaveKnowledgeAbout(DiscoveryLevels.Name);

        public static List<RelayInfo> Find(CelestialBody body, FormationScenario.BodyPrefs prefs)
        {
            var list = new List<RelayInfo>();
            var sc = FormationScenario.Instance;
            foreach (var v in Candidates().Where(v => v.mainBody == body).OrderBy(v => v.GetDisplayName()))
            {
                var info = new RelayInfo { Vessel = v };
                var input = new RelayInput
                {
                    Id = v.persistentId.ToString(),
                    Name = v.GetDisplayName(),
                    Orbit = ElementsOf(v.orbit),
                    Included = prefs.Includes(v.persistentId, sc != null && sc.IsContractShip(v)),
                    Orbiting = v.situation == Vessel.Situations.ORBITING && v.orbit.eccentricity < 1,
                };
                info.Input = input;
                try
                {
                    Propulsion(v, info);
                }
                catch (Exception e)
                {
                    // left out of the formation with its own note: «no engine» would make it an anchor the others follow
                    Log.Warning($"engines of «{v.vesselName}» not read: {e}");
                    input.Mobility = Mobility.Unknown;
                }
                info.OfContract = sc != null && sc.IsContractShip(v);
                list.Add(info);
            }
            // relays dropped by one carrier have one name: told apart by a number, in the tables, the verdict and the alarms
            foreach (var same in list.GroupBy(r => r.Input.Name).Where(g => g.Count() > 1).ToList())
            {
                int n = 0;
                foreach (var r in same.OrderBy(r => r.Vessel.launchTime).ThenBy(r => r.Vessel.persistentId))
                    if (++n > 1) r.Input.Name += $" ({n})";
            }
            return list;
        }

        /// <summary>A ship by its persistentId; null — there is none. By the list, not by FlightGlobals.FindVessel: opening the list of saves empties the game's table of ships until
        /// the next scene.</summary>
        public static Vessel Ship(uint id) => FlightGlobals.Vessels.FirstOrDefault(v => v != null && v.persistentId == id);

        /// <summary>The engine of any ship and what it can do, loaded or not; not read (an error, in the log) — <see cref="Mobility.Unknown"/>.</summary>
        public static RelayInfo Engine(Vessel v)
        {
            var info = new RelayInfo { Vessel = v, Input = new RelayInput { Name = v.GetDisplayName() } };
            try
            {
                Propulsion(v, info);
            }
            catch (Exception e)
            {
                Log.Warning($"engines of «{v.vesselName}» not read: {e}");
                info.Input.Mobility = Mobility.Unknown;
            }
            return info;
        }

        sealed class Way
        {
            public string Title;
            public double Isp, Thrust;   // s, N
            public List<Propellant> Props;
        }

        static void Propulsion(Vessel v, RelayInfo info)
        {
            var amounts = new Dictionary<string, double>();
            double massT = 0;
            var ways = new Dictionary<string, Way>();
            bool generator = false;

            void AddAmount(string name, double amount, bool flows)
            {
                if (!flows) return;
                amounts.TryGetValue(name, out double a);
                amounts[name] = a + amount;
            }

            // proto: the saved modules of a part not loaded, to read whether an engine is switched on (the prefab always is)
            void AddModules(Part part, ProtoPartSnapshot proto)
            {
                for (int mi = 0; mi < part.Modules.Count; mi++)
                {
                    var pm = part.Modules[mi];
                    bool on = proto == null ? pm.isEnabled : SavedEnabled(proto, part, mi);
                    if (pm is ModuleEngines e && on)
                    {
                        string key = part.partInfo?.name + "/" + e.engineID;
                        if (!ways.TryGetValue(key, out var w))
                        {
                            w = new Way { Title = part.partInfo?.title ?? part.name, Isp = e.atmosphereCurve.Evaluate(0), Props = e.propellants };
                            ways[key] = w;
                        }
                        w.Thrust += e.maxThrust * 1000;
                    }
                    else if (pm is ModuleRCS r && on)
                    {
                        string key = part.partInfo?.name + "/rcs";
                        if (!ways.TryGetValue(key, out var w))
                        {
                            w = new Way { Title = "RCS", Isp = r.atmosphereCurve.Evaluate(0), Props = r.propellants };
                            ways[key] = w;
                        }
                        w.Thrust += r.thrusterPower * 1000;
                    }
                    if (!generator && MakesPower(pm, proto == null ? null : Saved(proto, part, mi)?.moduleValues)) generator = true;
                }
            }

            if (v.loaded)
            {
                foreach (var p in v.parts)
                {
                    massT += p.mass + p.GetResourceMass();
                    foreach (var r in p.Resources) AddAmount(r.resourceName, r.amount, r.flowState);
                    AddModules(p, null);
                }
            }
            else
            {
                foreach (var pps in v.protoVessel.protoPartSnapshots)
                {
                    massT += pps.mass;
                    foreach (var r in pps.resources)
                    {
                        var def = PartResourceLibrary.Instance.GetDefinition(r.resourceName);
                        if (def != null) massT += r.amount * def.density;
                        AddAmount(r.resourceName, r.amount, r.flowState);
                    }
                    if (pps.partInfo?.partPrefab != null) AddModules(pps.partInfo.partPrefab, pps);
                }
            }

            var input = info.Input;
            input.Mass = massT * 1000;
            info.HasGenerator = generator;
            amounts.TryGetValue("ElectricCharge", out double ec);
            info.PowerStored = ec;
            if (ways.Count == 0)
            {
                input.Mobility = Mobility.NoEngine;
                return;
            }

            Way best = null;
            double bestDv = 0, bestRate = 0;
            bool bestPower = false;
            foreach (var w in ways.Values)
            {
                if (w.Isp <= 0 || w.Props == null || w.Props.Count == 0) continue;
                double mixMass = 0, count = double.MaxValue, ecRatio = 0;
                foreach (var pr in w.Props)
                {
                    var def = PartResourceLibrary.Instance.GetDefinition(pr.name);
                    double density = def?.density ?? 0;
                    if (density <= 0)
                    {
                        if (pr.name == "ElectricCharge") ecRatio = pr.ratio;
                        continue;
                    }
                    mixMass += pr.ratio * density;
                    amounts.TryGetValue(pr.name, out double have);
                    count = Math.Min(count, have / pr.ratio);
                }
                if (mixMass <= 0 || count == double.MaxValue) continue;
                // an engine on charge with no generator on board burns only what the batteries hold
                if (ecRatio > 0 && !generator) count = Math.Min(count, ec / ecRatio);
                double prop = Math.Min(count * mixMass, massT * 0.999);
                double dv = w.Isp * G0 * Math.Log(massT / (massT - prop));
                if (dv > bestDv || best == null)
                {
                    best = w;
                    bestDv = dv;
                    bestPower = ecRatio > 0;
                    // mixture units a second at full thrust × charge per unit of the mixture
                    bestRate = ecRatio > 0 ? w.Thrust / (w.Isp * G0) / 1000 / mixMass * ecRatio : 0;
                }
            }
            if (best == null)
            {
                input.Mobility = Mobility.NoEngine;
                return;
            }
            info.Engine = best.Title;
            input.DvHave = bestDv;
            input.Thrust = best.Thrust;
            input.Isp = best.Isp;
            info.NeedsPower = bestPower;
            info.PowerRate = bestRate;
            if (bestDv < 0.01) input.Mobility = Mobility.NoFuel;
            else if (bestPower && ec < 1 && !generator) input.Mobility = Mobility.NoPower;
        }

        /// <summary>Whether the saved module of a part not loaded is switched on (an engine of the other mode, a failed one).
        /// The saved modules follow the prefab's order; a module not found counts as on.</summary>
        static bool SavedEnabled(ProtoPartSnapshot proto, Part prefab, int index)
        {
            string v = Saved(proto, prefab, index)?.moduleValues?.GetValue("isEnabled");
            return v == null || !v.Equals("False", StringComparison.OrdinalIgnoreCase);
        }

        static ProtoPartModuleSnapshot Saved(ProtoPartSnapshot proto, Part prefab, int index)
        {
            var name = prefab.Modules[index].moduleName;
            int nth = 0;
            for (int i = 0; i < index; i++)
                if (prefab.Modules[i].moduleName == name) nth++;
            foreach (var m in proto.modules)
            {
                if (m.moduleName != name) continue;
                if (nth-- > 0) continue;
                return m;
            }
            return null;
        }

        /// <summary>A module that makes electric charge: a solar panel, a generator of the stock (charge among its outputs),
        /// a converter making charge, a process of Kerbalism making charge, or a generator of a mod by its class name (KSPIE; its beam
        /// generators are transmitters that take charge). <paramref name="saved"/> — the module's saved values on a part not loaded.</summary>
        static bool MakesPower(PartModule pm, ConfigNode saved)
        {
            if (pm is ModuleDeployableSolarPanel) return true;
            if (pm is ModuleGenerator g) return g.resHandler?.outputResources?.Any(r => r.name == "ElectricCharge") == true;
            if (pm is ModuleResourceConverter c) return c.outputList?.Any(r => r.ResourceName == "ElectricCharge") == true;
            string cls = pm.GetType().Name;
            if (cls.StartsWith("ProcessController", StringComparison.Ordinal)) return KerbalismPower.Makes(pm, saved);
            if (cls.IndexOf("BeamGenerator", StringComparison.OrdinalIgnoreCase) >= 0) return false;
            return cls.IndexOf("SolarPanel", StringComparison.OrdinalIgnoreCase) >= 0
                   || cls.IndexOf("Generator", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>Maneuver nodes of a vessel: from its solver when it is attached, else from the flight plan it keeps.</summary>
        public static List<(double ut, Vector3d dv)> Nodes(Vessel v)
        {
            var list = new List<(double, Vector3d)>();
            if (v.patchedConicSolver != null && v.PatchedConicsAttached)
            {
                foreach (var n in v.patchedConicSolver.maneuverNodes) list.Add((n.UT, n.DeltaV));
                return list;
            }
            foreach (var n in NodeWriter.SavedPlan(v).GetNodes("MANEUVER"))
            {
                if (!double.TryParse(n.GetValue("UT"), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out double ut)) continue;
                var dv = n.HasValue("dV") ? KSPUtil.ParseVector3d(n.GetValue("dV")) : Vector3d.zero;
                list.Add((ut, dv));
            }
            return list;
        }

        public static void CountNodes(RelayInfo info, FormationScenario sc, double now)
        {
            var nodes = Nodes(info.Vessel);
            info.Nodes = nodes.Count;
            info.OurNodes = 0;
            info.NextOurNode = 0;
            if (sc == null || !sc.Writes.TryGetValue(info.Vessel.persistentId, out var w)) return;
            foreach (var n in nodes.OrderBy(x => x.ut))
                if (w.NodeUts.Any(u => Math.Abs(u - n.ut) < NodeWriter.SameUt))
                {
                    info.OurNodes++;
                    if (info.NextOurNode == 0 && n.ut > now) info.NextOurNode = n.ut;
                }
        }
    }
}
