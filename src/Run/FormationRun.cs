using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using KSP.Localization;
using RelayFormation.Core;
using UnityEngine;

namespace RelayFormation.Run
{
    /// <summary>
    /// «Fly the formation» (todo/relay-formation-autorun-tz.md, the player's word 2026-12-28): the written maneuvers of a formation one after another. The game goes to the
    /// relay of the next maneuver, MechJeb flies that one maneuver with its warp, the orbit is checked, and so on. Any doubt is a stop: a maneuver or an alarm that is not of
    /// the formation comes first, somebody else has stopped the time, a window has opened, the player has done something, the burn has failed. A maneuver whose burn has begun is
    /// always left to MechJeb to finish; only the next relay is not gone to. Lives through the scenes, for going to a ship loads one; nothing of it is in the save: a game
    /// loaded, or left, is a game in which nobody flies the formation.
    /// </summary>
    [KSPAddon(KSPAddon.Startup.MainMenu, true)]
    public class FormationRun : MonoBehaviour
    {
        enum Phase
        {
            /// <summary>Waits until the game lets go of the ship flown now.</summary>
            Leaving,
            /// <summary>The scene of the relay loads; its maneuvers, its MechJeb are not there yet.</summary>
            Coming,
            /// <summary>MechJeb has the maneuver.</summary>
            Flying,
            /// <summary>The burn is over: the engine goes silent, the orbit is looked at.</summary>
            Ending,
        }

        /// <summary>The save made before the first maneuver.</summary>
        const string SaveName = "relay_formation";
        /// <summary>How long the game may refuse to leave a ship, and a relay may take to load, real seconds.</summary>
        const float LeaveSeconds = 20, ComeSeconds = 90;
        /// <summary>A scene is left alone at its start; MechJeb and the maneuvers appear within this, real seconds.</summary>
        const float SettleSeconds = 3, FindSeconds = 8;
        /// <summary>MechJeb turns the ship from here on, s before the burn: the relay must obey. A link that comes back within this many real seconds is no loss.</summary>
        const double TurnFrom = 600;
        const float DeafSeconds = 30;
        /// <summary>MechJeb is to warp to the burn, and the time goes at its own pace for so long, real seconds.</summary>
        const float StillSeconds = 30;
        const float LookSeconds = 1;

        static FormationRun me;

        /// <summary>The formation is being flown.</summary>
        public static bool On { get; private set; }
        /// <summary>The body of the formation flown, or flown last; null — none in this game.</summary>
        public static CelestialBody Body { get; private set; }
        /// <summary>All maneuvers are flown, the window has not counted the formation again yet.</summary>
        internal static bool CountWanted;

        static string L(string key, params object[] args) => Localizer.Format("#RelayFormation_" + key, args);

        /// <summary>Why it was stopped; null — it was not.</summary>
        string reason;
        /// <summary>The game and the time of that: in another game, or in this one loaded from before, there is nothing to go on with.</summary>
        string endedIn;
        double endedAt;
        bool finished;
        int done, total;

        Phase phase;
        float since;
        Step step, next;
        /// <summary>The scene that loads is the one asked for here.</summary>
        bool switching;
        MechJeb.Executor pilot;
        bool autowarp;
        Elements plan;
        BurnWatch burn;
        /// <summary>The burn has begun: the maneuver is not to be broken off any more.</summary>
        bool begun;
        /// <summary>What is left of the maneuver, m/s.</summary>
        double left;
        float deafSince, heldSince, stillSince, lookedAt;
        /// <summary>Why nothing is flown after this maneuver.</summary>
        string pending;

        int rate;
        bool ownRate;
        string noticed;
        bool alarmRang;
        bool held;
        string pausedBy;
        readonly HashSet<int> dialogs = new HashSet<int>();
        readonly Dictionary<uint, RelayInfo> engines = new Dictionary<uint, RelayInfo>();

        // ------------------------------------------------------------------ for the window

        /// <summary>There is somebody to fly it: MechJeb is installed.</summary>
        internal static bool Possible => me != null && MechJeb.There;

        /// <summary>Stopped on the way at this body: pressed again, it goes on from there.</summary>
        internal static bool Halted(CelestialBody b) => me != null && !On && me.Ended(b) && me.reason != null && me.done > 0;

        /// <summary>Flown at this body and ended, in this very game.</summary>
        bool Ended(CelestialBody b) => Body == b && endedIn == HighLogic.SaveFolder && Planetarium.GetUniversalTime() >= endedAt - 1;

        /// <summary>The button of the window.</summary>
        internal static void Press(CelestialBody b)
        {
            if (me == null || b == null) return;
            me.Guarded(() =>
            {
                if (!On) me.Begin(b);
                else if (FlightDriver.Pause) me.pausedBy = me.pausedBy ?? L("StopPlayer");
                else me.Interrupt(L("StopPlayer"));
            });
        }

        /// <summary>Other maneuvers are written: what was flown before does not count.</summary>
        internal static void NewPlan()
        {
            if (me == null || On) return;
            me.reason = null;
            me.finished = false;
            me.done = 0;
            CountWanted = false;
        }

        /// <summary>Where it is, for the window; null — nothing to say about this body.</summary>
        internal static string Text(CelestialBody b, out bool stopped)
        {
            stopped = false;
            if (me == null || !On && !me.Ended(b)) return null;
            if (!On)
            {
                stopped = me.reason != null;
                return me.reason != null ? L("RunStopped", me.reason) + (me.done > 0 ? "\n" + L("RunDone", me.done, me.total) : "") : me.finished ? L("RunFinished") : null;
            }
            double now = Planetarium.GetUniversalTime();
            string text = L("RunNow", me.step.Name, me.done + 1, me.total,
                me.phase == Phase.Flying ? me.begun ? L("RunBurns") : L("RunIn", Delta(me.Ignition - now)) : me.phase == Phase.Ending ? L("RunEnds") : L("RunComing"));
            if (me.pending != null) text += "\n" + L("RunStopsAfter", me.pending);
            else if (me.next != null) text += "\n" + L("RunNext", me.next.Name, Delta(me.next.Start - now));
            stopped = me.pending != null;
            return text;
        }

        static string Delta(double s) => KSPUtil.PrintDateDeltaCompact(Math.Max(0, s), true, true);

        // ------------------------------------------------------------------ lifecycle

        void Awake()
        {
            DontDestroyOnLoad(gameObject);
            me = this;
            GameEvents.onGameSceneLoadRequested.Add(OnSceneAsked);
            GameEvents.onTimeWarpRateChanged.Add(OnRate);
            GameEvents.onAlarmTriggered.Add(OnAlarm);
        }

        /// <summary>Only going to the next relay is ours; any other scene, and any load, is the player's.</summary>
        void OnSceneAsked(GameScenes scene)
        {
            if (switching && On && scene == GameScenes.FLIGHT)
            {
                switching = false;
                return;
            }
            CountWanted = false;
            if (!On) return;
            Log.Info($"formation: no longer flown, another scene is loaded ({scene}); {done} of {total} flown");
            Let(false);
            // the alarms are given back in the next scene: this one is saved already
            Finish(L("StopScene"));
        }

        /// <summary>Nobody flies the formation any more; <paramref name="why"/> — null, if all of it is flown.</summary>
        void Finish(string why)
        {
            On = false;
            Hands.Take(null);
            switching = false;
            reason = why;
            finished = why == null;
            pending = noticed = pausedBy = null;
            endedIn = HighLogic.SaveFolder;
            endedAt = Planetarium.GetUniversalTime();
        }

        void Update()
        {
            if (On) Guarded(Tick);
        }

        void Guarded(Action act)
        {
            try
            {
                act();
            }
            catch (Exception e)
            {
                Log.Error($"formation: {e}");
                try
                {
                    Stop(L("StopError"));
                }
                catch (Exception again)
                {
                    On = false;
                    Hands.Take(null);
                    Log.Error($"formation: the stop has failed too: {again}");
                }
            }
        }

        void Enter(Phase p)
        {
            phase = p;
            since = Time.unscaledTime;
        }

        float InPhase => Time.unscaledTime - since;

        // ------------------------------------------------------------------ the steps

        /// <summary>The maneuvers of the formation of a body that stand in the flight plans, the soonest first (one that was not flown in its time too).</summary>
        List<Step> Steps(CelestialBody b)
        {
            var list = new List<Step>();
            var sc = FormationScenario.Instance;
            if (sc == null) return list;
            foreach (var v in FlightGlobals.Vessels)
            {
                if (v == null || v.mainBody != b || !sc.Writes.TryGetValue(v.persistentId, out var w)) continue;
                foreach (var n in RelayScan.Nodes(v))
                    if (w.NodeUts.Any(u => Math.Abs(u - n.ut) < NodeWriter.SameUt))
                        list.Add(new Step { Ship = v.persistentId, Name = v.GetDisplayName(), Ut = n.ut, Dv = n.dv.magnitude, Duration = BurnTime(v, n.dv.magnitude) });
            }
            return list.OrderBy(s => s.Ut).ToList();
        }

        /// <summary>The engine of a ship as it was at the start of the step: reading a ship that is not loaded takes time.</summary>
        RelayInfo Engine(Vessel v)
        {
            if (!engines.TryGetValue(v.persistentId, out var info)) engines[v.persistentId] = info = RelayScan.Engine(v);
            return info;
        }

        double BurnTime(Vessel v, double dv)
        {
            var i = Engine(v).Input;
            return Planner.BurnTime(i, i.Mass, dv);
        }

        /// <summary>The maneuvers of other ships and the alarms that stop the time and are not of this formation.</summary>
        List<Other> Others(List<Step> ours)
        {
            double now = Planetarium.GetUniversalTime();
            var list = new List<Other>();
            foreach (var v in FlightGlobals.Vessels)
            {
                if (v == null || v.vesselType == VesselType.Debris || v.vesselType == VesselType.Flag) continue;
                foreach (var n in RelayScan.Nodes(v))
                    if (n.ut > now && !ours.Any(s => s.Ship == v.persistentId && Math.Abs(s.Ut - n.ut) < NodeWriter.SameUt))
                        list.Add(Other.Maneuver(v.GetDisplayName(), n.ut, BurnTime(v, n.dv.magnitude), now));
            }
            foreach (var a in Alarms.Ahead()) list.Add(new Other { Name = a.title, Alarm = true, Ut = a.ut });
            return list;
        }

        static Vessel Ship(uint id) => RelayScan.Ship(id);

        /// <summary>Why the first of these maneuvers cannot be flown; null — it can.</summary>
        string Obstacle(List<Step> steps)
        {
            var s = steps[0];
            double now = Planetarium.GetUniversalTime();
            var v = Ship(s.Ship);
            if (v == null) return L("StopGone", s.Name);
            if (s.Start < now + RunRules.TurnSeconds) return L("StopMissed", s.Name);
            if (RelayScan.Nodes(v).Any(n => n.ut < s.Ut - NodeWriter.SameUt)) return L("StopNodeBefore", s.Name);
            var other = RunRules.Ahead(s, Others(steps), now);
            if (other != null) return L(other.Alarm ? "StopAlarmAhead" : "StopManeuverAhead", other.Name, Delta(other.Ut - now));
            if (!MechJeb.On(v)) return L("StopNoMechJeb", s.Name);
            var i = Engine(v).Input;
            switch (i.Mobility)
            {
                case Mobility.NoFuel: return L("StopNoFuel", s.Name);
                case Mobility.NoPower: return L("StopNoPower", s.Name);
                case Mobility.Free: break;
                case Mobility.Unknown: return L("StopUnread", s.Name);
                default: return L("StopNoEngine", s.Name);
            }
            if (i.DvHave < s.Dv) return L("StopLittleFuel", s.Name, Ms(s.Dv), Ms(i.DvHave));
            if (v.loaded && Deaf(v))
            {
                double storm = Kerbalism.Storm(v, now);
                if (storm > s.Start - now) return L("StopStorm", s.Name, Delta(storm));
            }
            return null;
        }

        static bool Deaf(Vessel v) => v.CurrentControlLevel == Vessel.ControlLevel.NONE;

        static string Ms(double v) => UI.Core.NumberFormat.Number(v, 2, RelayWindow.Ru);

        void Begin(CelestialBody b)
        {
            bool again = Halted(b);
            Body = b;
            reason = pending = noticed = pausedBy = null;
            finished = CountWanted = alarmRang = false;
            if (!again) done = 0;
            engines.Clear();
            var steps = Steps(b);
            if (steps.Count == 0)
            {
                if (done > 0) Complete();
                return;
            }
            total = done + steps.Count;
            step = steps[0];
            next = null;
            dialogs.Clear();
            foreach (var d in Dialogs()) dialogs.Add(d.GetInstanceID());
            On = true;
            Mute(true);
            Kerbalism.Forget();
            // paused, it would only wait: somebody's window is to be closed first
            string why = FlightDriver.Pause ? L("StopPause") : Obstacle(steps);
            if (why != null)
            {
                Stop(why);
                return;
            }
            Hands.Take((ship, ut) => On && FormationScenario.Instance != null && FormationScenario.Instance.Writes.TryGetValue(ship, out var w)
                                     && w.NodeUts.Any(u => Math.Abs(u - ut) < NodeWriter.SameUt));
            Log.Info($"formation at {b.bodyName}: {(again ? "flown on" : "flown")}, {steps.Count} maneuver(s), the first — «{step.Name}» at {F(step.Ut)}");
            StopWarp();   // the player may have been warping with another ship
            if (!again) SaveBefore();
            GoTo(steps);
        }

        static string F(double v) => v.ToString("F1", CultureInfo.InvariantCulture);

        void SaveBefore()
        {
            if (!HighLogic.CurrentGame.Parameters.Flight.CanQuickSave || HighLogic.LoadedSceneIsFlight && FlightGlobals.ClearToSave(false) != ClearToSaveStatus.CLEAR)
            {
                NotSaved("the game does not allow it now");
                return;
            }
            if (string.IsNullOrEmpty(GamePersistence.SaveGame(SaveName, HighLogic.SaveFolder, SaveMode.OVERWRITE))) NotSaved("the game has not made it");
        }

        /// <summary>The button promises it, and an older one of that name may be there.</summary>
        static void NotSaved(string why)
        {
            Log.Warning($"formation: no save «{SaveName}» before the first maneuver: {why}");
            ScreenMessages.PostScreenMessage(L("RunNotSaved"), 8f, ScreenMessageStyle.UPPER_CENTER);
        }

        void Mute(bool on)
        {
            var sc = FormationScenario.Instance;
            if (sc == null) return;
            foreach (var w in sc.Writes.Where(x => !on || Ship(x.Key)?.mainBody == Body).Select(x => x.Value))
                if (on) Alarms.Mute(w);
                else Alarms.Unmute(w);
        }

        void GoTo(List<Step> steps)
        {
            step = steps[0];
            next = steps.Count > 1 ? steps[1] : null;
            begun = false;
            left = step.Dv;
            pilot = null;
            deafSince = heldSince = stillSince = 0;
            Enter(HighLogic.LoadedSceneIsFlight && FlightGlobals.ActiveVessel != null && FlightGlobals.ActiveVessel.persistentId == step.Ship ? Phase.Coming : Phase.Leaving);
        }

        // ------------------------------------------------------------------ frame by frame

        void Tick()
        {
            if (FlightDriver.Pause)
            {
                Paused();
                return;
            }
            if (pausedBy != null)
            {
                noticed = noticed ?? pausedBy;
                pausedBy = null;
            }
            string why = Noticed();
            if (why != null) Interrupt(why);
            if (!On) return;
            switch (phase)
            {
                case Phase.Leaving: Leave(); break;
                case Phase.Coming: Come(); break;
                case Phase.Flying: Fly(); break;
                case Phase.Ending: End(); break;
            }
        }

        void Leave()
        {
            var v = Ship(step.Ship);
            if (v == null)
            {
                Stop(L("StopGone", step.Name));
                return;
            }
            if (HighLogic.LoadedSceneIsFlight)
            {
                // asked here first: refused, SetActiveVessel leaves the game «not ready» for good
                var status = TimeWarp.CurrentRateIndex > 0 ? ClearToSaveStatus.NOT_UNDER_ACCELERATION : FlightGlobals.ClearToSave(false);
                if (status != ClearToSaveStatus.CLEAR)
                {
                    if (InPhase > LeaveSeconds) Stop(L("StopSwitch", step.Name) + "\n" + FlightGlobals.GetNotClearToSaveStatusReason(status, ""));
                    return;
                }
            }
            Log.Info($"formation: going to «{step.Name}», maneuver {done + 1} of {total}");
            switching = true;
            Enter(Phase.Coming);
            if (HighLogic.LoadedSceneIsFlight)
            {
                if (!FlightGlobals.SetActiveVessel(v)) Stop(L("StopSwitch", step.Name));
                return;
            }
            GamePersistence.SaveGame("persistent", HighLogic.SaveFolder, SaveMode.OVERWRITE);
            FlightDriver.StartAndFocusVessel("persistent", FlightGlobals.Vessels.IndexOf(v));
        }

        /// <summary>The relay is there when it is unpacked, its first maneuver is in the solver (the game puts them in one a frame) and MechJeb is awake.</summary>
        void Come()
        {
            var v = HighLogic.LoadedSceneIsFlight && FlightGlobals.ready ? FlightGlobals.ActiveVessel : null;
            bool there = v != null && v.persistentId == step.Ship && v.loaded && !v.packed && Time.timeSinceLevelLoad > SettleSeconds;
            if (!there)
            {
                if (InPhase > ComeSeconds) Stop(L("StopNotReady", step.Name));
                return;
            }
            switching = false;
            var solver = v.patchedConicSolver;
            bool nodes = solver != null && solver.maneuverNodes.Count > 0 && solver.maneuverNodes.Any(n => Math.Abs(n.UT - step.Ut) < NodeWriter.SameUt);
            var mj = nodes ? MechJeb.Of(v) : null;
            if (mj == null)
            {
                if (Time.timeSinceLevelLoad > FindSeconds && InPhase > FindSeconds) Stop(L(nodes ? "StopNoMechJeb" : "StopNode", step.Name));
                return;
            }
            // it flies a maneuver of the player's: ours is to be told anew. Stopped by an event at that, MechJebTweaks would not let it warp until nothing flies the ship
            if (mj.Enabled) mj.Abort();
            if (mj.Enabled || Hands.Held())
            {
                if (heldSince == 0) heldSince = Time.unscaledTime;
                if (Time.unscaledTime - heldSince > FindSeconds) Stop(L("StopEvent"));
                return;
            }
            TakeOver(v, mj);
        }

        void TakeOver(Vessel v, MechJeb.Executor mj)
        {
            // everything again, now by the ship itself
            engines.Clear();
            var steps = Steps(Body);
            if (steps.Count == 0 || steps[0].Ship != step.Ship)
            {
                Stop(L("StopNode", step.Name));
                return;
            }
            string why = Obstacle(steps);
            if (why != null)
            {
                Stop(why);
                return;
            }
            step = steps[0];
            next = steps.Count > 1 ? steps[1] : null;
            var node = v.patchedConicSolver.maneuverNodes[0];
            plan = node.nextPatch != null ? RelayScan.ElementsOf(node.nextPatch) : default;
            left = step.Dv;
            burn = new BurnWatch();
            pilot = mj;
            autowarp = mj.Autowarp;
            mj.Autowarp = true;
            rate = TimeWarp.CurrentRateIndex;
            held = Hands.Held();
            mj.FlyOne(this);
            Enter(Phase.Flying);
            Log.Info($"formation: «{step.Name}», maneuver {done + 1} of {total}: node {F(step.Ut)}, {step.Dv:F3} m/s, {step.Duration:F0} s, in {F(step.Start - Planetarium.GetUniversalTime())} s; " +
                     $"before: {RelayScan.ElementsOf(v.orbit)}; to be: {plan}");
        }

        /// <summary>When the burn is to start: MechJeb counts it by the stage, this mod by the engine with the most Δv.</summary>
        double Ignition
        {
            get
            {
                double by = pilot != null ? pilot.Ignition : 0;
                return by > 0 ? by : step.Start;
            }
        }

        void Fly()
        {
            var v = FlightGlobals.ActiveVessel;
            if (v == null || v.persistentId != step.Ship)
            {
                Stop(L("StopShip"), !begun);   // left behind in the same scene, MechJeb goes on with that ship and with its warp
                return;
            }
            var nodes = v.patchedConicSolver.maneuverNodes;
            var node = nodes.Count > 0 && Math.Abs(nodes[0].UT - step.Ut) < NodeWriter.SameUt ? nodes[0] : null;
            if (!pilot.Enabled)
            {
                if (node != null) Stop(L("StopMechJeb"));
                else if (begun) Enter(Phase.Ending);
                else Stop(L("StopNode", step.Name));
                return;
            }
            // gone or moved by the player: MechJeb would take what stands there now
            if (node == null || Math.Abs(node.DeltaV.magnitude - step.Dv) > Math.Max(0.01, 0.001 * step.Dv))
            {
                Stop(L("StopNode", step.Name));
                return;
            }

            double now = Planetarium.GetUniversalTime(), ignition = Ignition;
            left = node.GetBurnVector(v.orbit).magnitude;
            bool burning = pilot.Burning;
            if (!begun && (burning || left < 0.99 * step.Dv && now > ignition - 60))
            {
                begun = true;
                Log.Info($"formation: the burn of «{step.Name}» has begun, {F(now - ignition)} s after its time");
            }

            if (!begun)
            {
                // on rails it need not obey; the physical warp is no rails (MechJebTweaks turns ships at ×4)
                bool rails = TimeWarp.CurrentRateIndex > 0 && TimeWarp.WarpMode == TimeWarp.Modes.HIGH;
                if (now > ignition - TurnFrom && !rails && Deaf(v))
                {
                    if (deafSince == 0) deafSince = Time.unscaledTime;
                    if (Time.unscaledTime - deafSince > DeafSeconds || now > ignition)
                    {
                        Stop(NoLink(v, now));
                        return;
                    }
                }
                else deafSince = 0;
                if (now < ignition - TurnFrom - 60 && TimeWarp.CurrentRateIndex == 0)
                {
                    if (stillSince == 0) stillSince = Time.unscaledTime;
                    if (Time.unscaledTime - stillSince > StillSeconds)
                    {
                        Stop(L("StopStill"));
                        return;
                    }
                }
                else stillSince = 0;
                if (now > ignition + RunRules.LateSeconds)
                {
                    Stop(Deaf(v) ? NoLink(v, now) : L("StopLate", step.Name));
                    return;
                }
                if (Time.unscaledTime - lookedAt < LookSeconds) return;
                lookedAt = Time.unscaledTime;
                double storm = Deaf(v) ? Kerbalism.Storm(v, now) : 0;
                if (storm > ignition - now)
                {
                    Stop(L("StopStorm", step.Name, Delta(storm)));   // the link will not be back in time: no need to wait for the burn
                    return;
                }
                var steps = Steps(Body);
                var other = RunRules.Ahead(step, Others(steps), now);
                if (other != null) Interrupt(L(other.Alarm ? "StopAlarmAhead" : "StopManeuverAhead", other.Name, Delta(other.Ut - now)));
                return;
            }

            if (!burn.Silent(now, left, step.Dv)) return;
            if (left > RunRules.Tolerance(step.Dv))
            {
                Stop(Silence(v, now));
                return;
            }
            // so little is left that the engine cannot give it
            Log.Info($"formation: {left:F4} m/s are left and do not go down, the maneuver is taken as flown");
            pilot.Abort();
            node.RemoveSelf();
            Enter(Phase.Ending);
        }

        /// <summary>Why the relay does not obey: a probe core without charge is as deaf as one without a link.</summary>
        string NoLink(Vessel v, double now)
        {
            var info = RelayScan.Engine(v);
            if (info.Input.Mobility != Mobility.Unknown && info.PowerStored < 1) return L("StopNoPower", step.Name);
            double storm = Kerbalism.Storm(v, now);
            return storm > 0 ? L("StopStorm", step.Name, Delta(storm)) : L("StopLink", step.Name);
        }

        /// <summary>Why the engine gives nothing.</summary>
        string Silence(Vessel v, double now)
        {
            if (Deaf(v)) return NoLink(v, now);
            engines.Clear();
            var info = Engine(v);
            if (info.NeedsPower && info.PowerStored < 1) return L("StopNoPower", step.Name);
            if (info.Input.Mobility == Mobility.NoFuel || info.Input.Mobility == Mobility.Free && info.Input.DvHave < left) return L("StopNoFuel", step.Name);
            return L("StopThrust", step.Name, Ms(left));
        }

        void End()
        {
            var v = FlightGlobals.ActiveVessel;
            if (v == null || v.persistentId != step.Ship)
            {
                Stop(L("StopShip"));
                return;
            }
            if (InPhase < 1 || (v.ctrlState.mainThrottle > 0 || v.geeForce > 0.01) && InPhase < LeaveSeconds) return;
            double off = plan.A > 0 ? RunRules.OrbitOff(plan, RelayScan.ElementsOf(v.orbit), v.mainBody.gravParameter) : 0;
            Log.Info($"formation: «{step.Name}», maneuver {done + 1} of {total} is flown: {left:F4} m/s of {step.Dv:F3} left, {off:F4} m/s off the plan; now {RelayScan.ElementsOf(v.orbit)}");
            Let(false);
            FormationScenario.Instance?.Flown(step.Ship, step.Ut);
            done++;
            string why = left > RunRules.Tolerance(step.Dv) ? L("StopShort", step.Name, Ms(left))
                : off > RunRules.OrbitTolerance(step.Dv) ? L("StopOrbit", step.Name, Ms(off)) : pending;
            if (why != null)
            {
                Stop(why);
                return;
            }
            engines.Clear();
            var steps = Steps(Body);
            if (steps.Count == 0)
            {
                Complete();
                return;
            }
            why = Obstacle(steps);
            if (why != null) Stop(why);
            else GoTo(steps);
        }

        // ------------------------------------------------------------------ the end of it

        /// <summary>Stops now, or after the maneuver if its burn has begun.</summary>
        void Interrupt(string why)
        {
            if (!On || pending != null) return;
            if (phase == Phase.Flying && begun || phase == Phase.Ending)
            {
                pending = why;
                Log.Info($"formation: stops after this maneuver: {why}");
                ScreenMessages.PostScreenMessage(L("RunStopsAfter", why), 8f, ScreenMessageStyle.UPPER_CENTER);
                return;
            }
            Stop(why);
        }

        /// <param name="abort">Takes the maneuver from MechJeb.</param>
        void Stop(string why, bool abort = true)
        {
            Log.Info($"formation: stopped at UT {F(Planetarium.GetUniversalTime())}, {done} of {total} flown ({phase}): {why}");
            Let(abort);
            StopWarp();
            Finish(why);
            Mute(false);
            ScreenMessages.PostScreenMessage(L("RunStopped", why), 12f, ScreenMessageStyle.UPPER_CENTER);
        }

        /// <summary>Not while the game is paused: a rate set then starts the clock under the pause.</summary>
        void StopWarp()
        {
            if (TimeWarp.fetch == null || TimeWarp.CurrentRateIndex == 0 || FlightDriver.Pause) return;
            ownRate = true;
            TimeWarp.fetch.CancelAutoWarp();
            TimeWarp.SetRate(0, true);
            ownRate = false;
        }

        void Complete()
        {
            Log.Info($"formation at {Body.bodyName}: all {done} maneuver(s) are flown");
            Let(false);
            Finish(null);
            CountWanted = true;
            Mute(false);
            ScreenMessages.PostScreenMessage(L("RunFinished"), 12f, ScreenMessageStyle.UPPER_CENTER);
        }

        /// <summary>Lets go of MechJeb, its setting as the player had it; <paramref name="abort"/> — takes the maneuver from it.</summary>
        void Let(bool abort)
        {
            var p = pilot;
            pilot = null;
            if (p == null) return;
            try
            {
                ownRate = true;
                if (abort && p.Enabled) p.Abort();
                if (autowarp) return;
                p.Autowarp = false;
                p.Save();
                // the ship gone to in the same scene has read the settings of the one that was left
                var other = HighLogic.LoadedSceneIsFlight ? MechJeb.Of(FlightGlobals.ActiveVessel) : null;
                if (other == null) return;
                other.Autowarp = false;
                other.Save();
            }
            catch (Exception e)
            {
                Log.Error($"formation: MechJeb is not let go: {e}");
            }
            finally
            {
                ownRate = false;
            }
        }

        // ------------------------------------------------------------------ what others do

        void OnAlarm(AlarmTypeBase a)
        {
            if (On && a != null && Alarms.StopsTime(a)) noticed = noticed ?? L("StopAlarm", a.title);
        }

        void OnRate()
        {
            int before = rate;
            rate = TimeWarp.CurrentRateIndex;
            if (!On || phase != Phase.Flying || ownRate || rate == before) return;
            try
            {
                var calls = Hands.Calls();
                var hand = RunRules.Hand(calls, out string mod);
                if (!RunRules.Stops(hand, before, rate)) return;
                Log.Info($"formation: the warp went from step {before} to {rate} by {hand}{(mod != null ? " " + mod : "")}: {string.Join(" < ", calls.Take(12))}");
                switch (hand)
                {
                    case WarpHand.Alarm: alarmRang = true; break;   // its name comes with the event of the alarm
                    case WarpHand.Player: noticed = noticed ?? L("StopWarp"); break;
                    case WarpHand.Mod: noticed = noticed ?? L("StopMod", Hands.Folder(mod)); break;
                    default: noticed = noticed ?? L("StopGame"); break;
                }
            }
            catch (Exception e)
            {
                noticed = noticed ?? L("StopGame");
                Log.Error($"formation: who changed the warp is not known: {e}");
            }
        }

        /// <summary>What has happened since the last frame that asks for the player; null — nothing.</summary>
        string Noticed()
        {
            // Kerbalism stops the warp first and says why after it
            string news = Kerbalism.News();
            string why = news != null ? L("StopKerbalism", news) : noticed ?? (alarmRang ? L("StopAlarmAny") : null);
            noticed = null;
            alarmRang = false;
            if (phase != Phase.Flying) return why ?? NewDialog();
            if (why == null && Throttled()) why = L("StopThrottle");
            if (why == null) why = NewDialog();
            // an event that would have stopped the time, at ×1 too: MechJebTweaks is told of it
            bool heldNow = Hands.Held();
            if (why == null && heldNow && !held) why = L("StopEvent");
            held = heldNow;
            return why;
        }

        static bool Throttled() => InputLockManager.IsUnlocked(ControlTypes.THROTTLE)
            && (GameSettings.THROTTLE_UP.GetKeyDown() || GameSettings.THROTTLE_DOWN.GetKeyDown() || GameSettings.THROTTLE_FULL.GetKeyDown() || GameSettings.THROTTLE_CUTOFF.GetKeyDown());

        /// <summary>The windows of the pause menu and of saving: the player's own.</summary>
        static readonly HashSet<string> Players = new HashSet<string> { "GamePaused", "Quicksave", "OverwriteSave", "InvalidSaveName" };

        static IEnumerable<PopupDialog> Dialogs()
        {
            if (PopupDialogController.Instance == null) return Enumerable.Empty<PopupDialog>();
            return PopupDialogController.PopupDialogCanvas.GetComponentsInChildren<PopupDialog>(false).Where(d => d.dialogToDisplay != null);
        }

        string NewDialog()
        {
            string title = null;
            foreach (var d in Dialogs())
                if (!Players.Contains(d.dialogToDisplay.name) && dialogs.Add(d.GetInstanceID()))
                    title = title ?? (string.IsNullOrEmpty(d.dialogToDisplay.title) ? d.dialogToDisplay.name : d.dialogToDisplay.title);
            return title != null ? L("StopDialog", Localizer.Format(title)) : null;
        }

        /// <summary>The game is paused. By the player — it goes on as it was; by somebody else — it stops when the pause ends: a rate set now would start the clock.</summary>
        void Paused()
        {
            if (PauseMenu.exists && PauseMenu.isOpen || pausedBy != null || Dialogs().Any(d => Players.Contains(d.dialogToDisplay.name))) return;
            pausedBy = NewDialog() ?? noticed ?? L("StopPause");
            noticed = null;
            Log.Info($"formation: the game is paused: {pausedBy}");
        }
    }
}
