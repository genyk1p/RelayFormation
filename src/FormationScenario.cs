using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using RelayFormation.Core;
using UnityEngine;

namespace RelayFormation
{
    /// <summary>
    /// What the formation window keeps in the save: per body the relays the player took out of the formation and the
    /// fields of the window (so «count again» takes the same set), and per relay the maneuver nodes and alarms this mod
    /// wrote (they are replaced by the next plan; nodes and alarms of the player are not touched). In the space center too: a contract accepted there puts its ship
    /// into the game at once (<see cref="OnContractShip"/>).
    /// </summary>
    [KSPScenario(ScenarioCreationOptions.AddToAllGames, GameScenes.FLIGHT, GameScenes.TRACKSTATION, GameScenes.SPACECENTER)]
    public class FormationScenario : ScenarioModule
    {
        public static FormationScenario Instance { get; private set; }

        public sealed class BodyPrefs
        {
            /// <summary>Relays out of the formation (persistentId). A new relay at the body is in it.</summary>
            public readonly HashSet<uint> Excluded = new HashSet<uint>();
            /// <summary>Ships of contracts the player did tick: one is out until then (<see cref="IsContractShip"/>).</summary>
            public readonly HashSet<uint> ContractIn = new HashSet<uint>();

            public bool Includes(uint id, bool ofContract) => ofContract ? ContractIn.Contains(id) : !Excluded.Contains(id);

            public void Include(uint id, bool ofContract, bool on)
            {
                if (ofContract == on) (ofContract ? ContractIn : Excluded).Add(id);
                else (ofContract ? ContractIn : Excluded).Remove(id);
            }
            /// <summary>Altitude of the formation, km; null — the mean of the relays.</summary>
            public int? AltitudeKm;
            public int Inclination = 90;
            public int TolerancePct = 10;
            public int DriftPerYear = 5;
            public int Revolutions = 3;
            /// <summary>Planes of the formation (stage 2); 1 — one plane.</summary>
            public int Planes = 1;
            /// <summary>Angle between the planes' nodes and the phase shift between their rings, degrees; null — the window's own.</summary>
            public int? SpacingDeg, PlanePhaseDeg;
            /// <summary>The player's plane of a relay (persistentId → 0-based); a relay not here goes to the nearest plane.</summary>
            public readonly Dictionary<uint, int> PlaneOf = new Dictionary<uint, int>();
            /// <summary>The formation last written (orbit and places): counted again, the relays are led to it while the
            /// set of relays and the altitude and inclination fields stay as they were then. Null — none.</summary>
            public FixedFormation Written;
            /// <summary>The fields that make a formation when <see cref="Written"/> was written: altitude, inclination, planes.</summary>
            public int? WrittenAltitudeKm;
            public int WrittenInclination;
            public int WrittenPlanes = 1;
            public int? WrittenSpacingDeg, WrittenPlanePhaseDeg;

            /// <summary>The written formation, if the fields that make a formation are still the same.</summary>
            public FixedFormation Kept => Written != null && WrittenAltitudeKm == AltitudeKm && WrittenInclination == Inclination
                && WrittenPlanes == Planes && WrittenSpacingDeg == SpacingDeg && WrittenPlanePhaseDeg == PlanePhaseDeg ? Written : null;

            /// <summary>Remembers the fields of a formation just written.</summary>
            public void MarkWritten(FixedFormation f)
            {
                Written = f;
                WrittenAltitudeKm = AltitudeKm;
                WrittenInclination = Inclination;
                WrittenPlanes = Planes;
                WrittenSpacingDeg = SpacingDeg;
                WrittenPlanePhaseDeg = PlanePhaseDeg;
            }
        }

        public sealed class Written
        {
            /// <summary>Times of the maneuver nodes this mod wrote, s.</summary>
            public readonly List<double> NodeUts = new List<double>();
            /// <summary>Ids of the alarms this mod made in the stock alarm clock.</summary>
            public readonly List<uint> Alarms = new List<uint>();
            /// <summary>Ids of the alarms it made in Kerbal Alarm Clock.</summary>
            public readonly List<string> KerbalAlarms = new List<string>();
            /// <summary>The alarms silenced while the formation is flown by itself (<see cref="RelayFormation.Alarms.Mute"/>): of the stock clock, with what each did; of Kerbal
            /// Alarm Clock.</summary>
            public readonly Dictionary<uint, AlarmActions> Muted = new Dictionary<uint, AlarmActions>();
            public readonly HashSet<string> MutedKerbal = new HashSet<string>();

            public bool Empty => NodeUts.Count == 0 && Alarms.Count == 0 && KerbalAlarms.Count == 0;
        }

        public readonly Dictionary<string, BodyPrefs> Bodies = new Dictionary<string, BodyPrefs>();
        public readonly Dictionary<uint, Written> Writes = new Dictionary<uint, Written>();
        public string LastBody;

        float nextLook;

        /// <summary>Nobody flies the formation: its alarms ring again. Here, and not only where the flying ends: a game saved in the middle is loaded with
        /// them silent.</summary>
        void Update()
        {
            if (Run.FormationRun.On || Time.unscaledTime < nextLook) return;
            nextLook = Time.unscaledTime + 1;
            foreach (var w in Writes.Values)
                if (w.Muted.Count > 0 || w.MutedKerbal.Count > 0) RelayFormation.Alarms.Unmute(w);
        }

        /// <summary>A maneuver of the formation is flown: it is forgotten, with its alarm.</summary>
        public void Flown(uint vessel, double ut)
        {
            if (!Writes.TryGetValue(vessel, out var w)) return;
            double before = w.NodeUts.Where(u => u < ut - NodeWriter.SameUt).DefaultIfEmpty(double.MinValue).Max();
            RelayFormation.Alarms.Done(w, ut, before);
            w.NodeUts.RemoveAll(u => Math.Abs(u - ut) < NodeWriter.SameUt);
            if (w.Empty) Writes.Remove(vessel);
        }

        public override void OnAwake()
        {
            base.OnAwake();
            Instance = this;
            GameEvents.Contract.onContractPreBuiltVesselSpawned.Add(OnContractShip);
        }

        /// <summary>Root parts (flightID) of the ships stock contracts have put into the game: the contract ends, the ship stays, and docking gives a ship
        /// another number.</summary>
        readonly HashSet<uint> contractRoots = new HashSet<uint>();
        /// <summary>The contracts the save had before this was kept are looked through: once, for a contract later follows its ship into the player's.</summary>
        bool contractsRead;

        void OnContractShip(Vessel v)
        {
            uint root = RootOf(v);
            if (root != 0) contractRoots.Add(root);
        }

        static uint RootOf(Vessel v)
        {
            if (v == null) return 0;
            if (v.loaded && v.rootPart != null) return v.rootPart.flightID;
            var parts = v.protoVessel?.protoPartSnapshots;
            int root = v.protoVessel?.rootIndex ?? -1;
            return parts != null && root >= 0 && root < parts.Count ? parts[root].flightID : 0;
        }

        public bool IsContractShip(Vessel v)
        {
            if (!contractsRead && Contracts.ContractSystem.Instance != null && Contracts.ContractSystem.loaded)
            {
                contractsRead = true;
                foreach (var c in Contracts.ContractSystem.Instance.Contracts.Concat(Contracts.ContractSystem.Instance.ContractsFinished))
                {
                    uint id = c is Contracts.Templates.OrbitalConstructionContract o ? o.ConstructionVesselId
                        : c is Contracts.Templates.RoverConstructionContract r ? r.RoverVesselId
                        : c is Contracts.Templates.VesselRepairContract p ? p.RepairVesselId : 0;
                    if (id != 0) OnContractShip(RelayScan.Ship(id));
                }
            }
            uint root = RootOf(v);
            return root != 0 && contractRoots.Contains(root);
        }

        void OnDestroy()
        {
            GameEvents.Contract.onContractPreBuiltVesselSpawned.Remove(OnContractShip);
            if (Instance == this) Instance = null;
        }

        public BodyPrefs For(string body)
        {
            if (!Bodies.TryGetValue(body, out var p))
            {
                p = new BodyPrefs();
                Bodies[body] = p;
            }
            return p;
        }

        public Written WrittenFor(uint vessel)
        {
            if (!Writes.TryGetValue(vessel, out var w))
            {
                w = new Written();
                Writes[vessel] = w;
            }
            return w;
        }

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public override void OnSave(ConfigNode node)
        {
            base.OnSave(node);
            if (!string.IsNullOrEmpty(LastBody)) node.AddValue("lastBody", LastBody);
            if (contractsRead) node.AddValue("contractsRead", true);
            foreach (uint root in contractRoots) node.AddValue("contractShip", root);
            foreach (var kv in Bodies)
            {
                var n = node.AddNode("BODY");
                n.AddValue("name", kv.Key);
                var p = kv.Value;
                if (p.AltitudeKm.HasValue) n.AddValue("altitudeKm", p.AltitudeKm.Value);
                n.AddValue("inclination", p.Inclination);
                n.AddValue("tolerancePct", p.TolerancePct);
                n.AddValue("driftPerYear", p.DriftPerYear);
                n.AddValue("revolutions", p.Revolutions);
                n.AddValue("planes", p.Planes);
                if (p.SpacingDeg.HasValue) n.AddValue("spacingDeg", p.SpacingDeg.Value);
                if (p.PlanePhaseDeg.HasValue) n.AddValue("planePhaseDeg", p.PlanePhaseDeg.Value);
                foreach (var id in p.Excluded) n.AddValue("excluded", id);
                foreach (var id in p.ContractIn) n.AddValue("contractIn", id);
                foreach (var kv2 in p.PlaneOf) n.AddValue("planeOf", kv2.Key.ToString(Inv) + "," + kv2.Value.ToString(Inv));
                if (p.Written != null)
                {
                    var f = n.AddNode("FORMATION");
                    f.AddValue("a", p.Written.A.ToString("R", Inv));
                    f.AddValue("inc", p.Written.Inc.ToString("R", Inv));
                    f.AddValue("lan", p.Written.Lan.ToString("R", Inv));
                    f.AddValue("epoch", p.Written.Epoch.ToString("R", Inv));
                    if (p.WrittenAltitudeKm.HasValue) f.AddValue("altitudeKm", p.WrittenAltitudeKm.Value);
                    f.AddValue("inclination", p.WrittenInclination);
                    f.AddValue("planes", p.WrittenPlanes);
                    if (p.WrittenSpacingDeg.HasValue) f.AddValue("spacingDeg", p.WrittenSpacingDeg.Value);
                    if (p.WrittenPlanePhaseDeg.HasValue) f.AddValue("planePhaseDeg", p.WrittenPlanePhaseDeg.Value);
                    foreach (double lan in p.Written.Lans) f.AddValue("planeLan", lan.ToString("R", Inv));
                    foreach (var slot in p.Written.Slots)
                    {
                        var sn = f.AddNode("SLOT");
                        sn.AddValue("id", slot.Key);
                        sn.AddValue("phase", slot.Value.ToString("R", Inv));
                        if (p.Written.PlaneOf.TryGetValue(slot.Key, out int plane)) sn.AddValue("plane", plane);
                    }
                }
            }
            foreach (var kv in Writes)
            {
                if (kv.Value.Empty) continue;
                var n = node.AddNode("WRITTEN");
                n.AddValue("vessel", kv.Key);
                foreach (var ut in kv.Value.NodeUts) n.AddValue("node", ut.ToString("R", Inv));
                foreach (var id in kv.Value.Alarms) n.AddValue("alarm", id);
                foreach (var id in kv.Value.KerbalAlarms) n.AddValue("kerbalAlarm", id);
                foreach (var m in kv.Value.Muted)
                {
                    var mn = n.AddNode("MUTED");
                    mn.AddValue("alarm", m.Key);
                    m.Value.Save(mn);
                }
                foreach (string id in kv.Value.MutedKerbal) n.AddValue("mutedKerbalAlarm", id);
            }
        }

        public override void OnLoad(ConfigNode node)
        {
            base.OnLoad(node);
            Bodies.Clear();
            Writes.Clear();
            LastBody = node.GetValue("lastBody");
            contractRoots.Clear();
            contractsRead = node.GetValue("contractsRead") == "True";
            foreach (var s in node.GetValues("contractShip"))
                if (uint.TryParse(s, NumberStyles.Integer, Inv, out uint root)) contractRoots.Add(root);
            foreach (var n in node.GetNodes("BODY"))
            {
                string name = n.GetValue("name");
                if (string.IsNullOrEmpty(name)) continue;
                var p = For(name);
                if (int.TryParse(n.GetValue("altitudeKm"), NumberStyles.Integer, Inv, out int alt)) p.AltitudeKm = alt;
                if (int.TryParse(n.GetValue("inclination"), NumberStyles.Integer, Inv, out int inc)) p.Inclination = inc;
                if (int.TryParse(n.GetValue("tolerancePct"), NumberStyles.Integer, Inv, out int tol)) p.TolerancePct = tol;
                if (int.TryParse(n.GetValue("driftPerYear"), NumberStyles.Integer, Inv, out int drift)) p.DriftPerYear = drift;
                if (int.TryParse(n.GetValue("revolutions"), NumberStyles.Integer, Inv, out int revs)) p.Revolutions = revs;
                if (int.TryParse(n.GetValue("planes"), NumberStyles.Integer, Inv, out int planes) && planes >= 1) p.Planes = planes;
                if (int.TryParse(n.GetValue("spacingDeg"), NumberStyles.Integer, Inv, out int spacing)) p.SpacingDeg = spacing;
                if (int.TryParse(n.GetValue("planePhaseDeg"), NumberStyles.Integer, Inv, out int shift)) p.PlanePhaseDeg = shift;
                foreach (var s in n.GetValues("excluded"))
                    if (uint.TryParse(s, NumberStyles.Integer, Inv, out uint id)) p.Excluded.Add(id);
                foreach (var s in n.GetValues("contractIn"))
                    if (uint.TryParse(s, NumberStyles.Integer, Inv, out uint cid)) p.ContractIn.Add(cid);
                foreach (var s in n.GetValues("planeOf"))
                {
                    var bits = s.Split(',');
                    if (bits.Length == 2 && uint.TryParse(bits[0], NumberStyles.Integer, Inv, out uint pid)
                        && int.TryParse(bits[1], NumberStyles.Integer, Inv, out int pl) && pl >= 0)
                        p.PlaneOf[pid] = pl;
                }
                var fn = n.GetNode("FORMATION");
                if (fn != null && D(fn, "a", out double a) && D(fn, "inc", out double fInc) && D(fn, "lan", out double lan)
                    && D(fn, "epoch", out double epoch))
                {
                    var f = new FixedFormation { A = a, Inc = fInc, Lan = lan, Epoch = epoch };
                    foreach (var s in fn.GetValues("planeLan"))
                        if (double.TryParse(s, NumberStyles.Float, Inv, out double pl)) f.Lans.Add(pl);
                        else Log.Warning($"{name}: the written formation's plane node «{s}» is not a number — it will not be kept, the next count makes a new one");
                    foreach (var sn in fn.GetNodes("SLOT"))
                    {
                        string sid = sn.GetValue("id");
                        if (string.IsNullOrEmpty(sid) || !D(sn, "phase", out double ph)) continue;
                        f.Slots[sid] = ph;
                        if (int.TryParse(sn.GetValue("plane"), NumberStyles.Integer, Inv, out int spl) && spl >= 0) f.PlaneOf[sid] = spl;
                    }
                    p.Written = f;
                    p.WrittenAltitudeKm = int.TryParse(fn.GetValue("altitudeKm"), NumberStyles.Integer, Inv, out int wa) ? wa : (int?)null;
                    p.WrittenInclination = int.TryParse(fn.GetValue("inclination"), NumberStyles.Integer, Inv, out int wi) ? wi : 90;
                    p.WrittenPlanes = int.TryParse(fn.GetValue("planes"), NumberStyles.Integer, Inv, out int wp) && wp >= 1 ? wp : 1;
                    p.WrittenSpacingDeg = int.TryParse(fn.GetValue("spacingDeg"), NumberStyles.Integer, Inv, out int ws) ? ws : (int?)null;
                    p.WrittenPlanePhaseDeg = int.TryParse(fn.GetValue("planePhaseDeg"), NumberStyles.Integer, Inv, out int wph) ? wph : (int?)null;
                }
            }
            foreach (var n in node.GetNodes("WRITTEN"))
            {
                if (!uint.TryParse(n.GetValue("vessel"), NumberStyles.Integer, Inv, out uint v)) continue;
                var w = WrittenFor(v);
                foreach (var s in n.GetValues("node"))
                    if (double.TryParse(s, NumberStyles.Float, Inv, out double ut)) w.NodeUts.Add(ut);
                foreach (var s in n.GetValues("alarm"))
                    if (uint.TryParse(s, NumberStyles.Integer, Inv, out uint id)) w.Alarms.Add(id);
                foreach (var s in n.GetValues("kerbalAlarm"))
                    if (!string.IsNullOrEmpty(s)) w.KerbalAlarms.Add(s);
                foreach (var mn in n.GetNodes("MUTED"))
                {
                    if (!uint.TryParse(mn.GetValue("alarm"), NumberStyles.Integer, Inv, out uint id)) continue;
                    var actions = new AlarmActions();
                    actions.Load(mn);
                    w.Muted[id] = actions;
                }
                foreach (string id in n.GetValues("mutedKerbalAlarm")) w.MutedKerbal.Add(id);
            }
        }

        static bool D(ConfigNode n, string key, out double v) => double.TryParse(n.GetValue(key), NumberStyles.Float, Inv, out v);

        /// <summary>Forgets what was written for vessels that are gone (docked, crashed), with their alarms, and nodes long past. Alarms of a clock that does
        /// not run now cannot be deleted: the record stays for them.</summary>
        public void Prune(double now)
        {
            foreach (var key in Writes.Keys.ToList())
            {
                if (RelayScan.Ship(key) != null) continue;
                var gone = Writes[key];
                RelayFormation.Alarms.Clear(gone);
                gone.NodeUts.Clear();
                if (gone.Empty) Writes.Remove(key);
            }
            foreach (var w in Writes.Values) w.NodeUts.RemoveAll(ut => ut < now - 86400 * 30);
        }
    }
}
