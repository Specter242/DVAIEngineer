using System;
using System.Collections.Generic;
using AIEngineer.Core.Driving;
using UnityEngine;

namespace AIEngineer.Game
{
    internal sealed partial class Session
    {
        private sealed class Rescue
        {
            public TrainCar Lead;
            public Trainset Target, Joined, Light;
            public Coupler A, B, Joint, Mate;
            public CutEnd EndA, EndB;
            public Waypoint Home;
            public RescueMission Mission;
            // A way can close for a moment (another train on it): no route must last before the rescue ends.
            public readonly OrderStall NoRoute = new OrderStall(45);

            public bool JointIntact => Joint != null && Mate != null && Joint.coupledTo == Mate && Mate.coupledTo == Joint
                && Joined != null && Joint.train.trainset == Joined && Lead != null && Lead.trainset == Joined
                && PickupAirAction(Joint.hoseAndCock, Mate.hoseAndCock) == AirJoint.Leave;
        }

        private Rescue rescue;
        private bool joiningRescue;
        internal bool Rescuing => rescue != null;
        internal bool RescueHelping => rescue?.Mission.Phase == RescuePhase.Helping;

        public static bool CanOfferRescue(TrainCar loco, TrainCar lead)
        {
            if (loco == null || lead == null || loco == lead || !lead.IsLoco || !loco.IsLoco || PlayerManager.Car != lead
                || lead.trainset == null || loco.trainset == null || loco.trainset.cars.Count != 1 || loco.trainset == lead.trainset)
                return false;
            var crew = Host.SessionFor(loco, false);
            return crew == null || (crew.Engineer.Mode == EngineerMode.Off && !crew.ConductorWorking && crew.Unsupported == null);
        }

        private static bool Parked(TrainCar car) => car != null && car.rb != null && !car.derailed
            && Math.Abs(car.GetForwardSpeed()) < Engineer.StandingSpeed;

        private static bool LeadSecured(TrainCar lead) => Parked(lead) && lead.brakeSystem != null
            && lead.brakeSystem.hasHandbrake && lead.brakeSystem.handbrakePosition >= 0.95f
            && lead.SimController?.controlsOverrider?.Throttle != null && lead.SimController.controlsOverrider.Throttle.Value <= 0.01f;

        private bool IndependentLocomotive()
        {
            MultipleUnitLink.CollectGroup(Loco, helperMuGroup);
            return helperMuGroup.Count == 1 && helperMuGroup[0] == Loco
                && MultipleUnitLink.WirelessTransmitterOf(Loco) == null
                && Loco.SimController?.remoteController?.IsPaired != true;
        }

        internal string StartRescue(TrainCar lead)
        {
            if (!MultiplayerGate.MayDriveLoco(Loco) || !CanOfferRescue(Loco, lead) || Rescuing || !Parked(Loco)
                || !Controls.Usable || !Controls.HasLocoBrake || !Controls.HasTrainBrakeControl
                || Loco.SimController?.controlsOverrider?.BrakeCutout == null || Dispatch.Unrestored(Loco)
                || Loco.preventCouple || !IndependentLocomotive())
                return "Choose a stopped, available single loco with independent brakes, no MU or remote.";
            if (!LeadSecured(lead) || lead.trainset.locoIndices.Count != 1 || Host.EngineerOn(lead.trainset))
                return "In the only lead cab, stop, shut the throttle and fully set its handbrake.";
            if (!new Helper(this, lead).Usable)
                return "The helper cannot read the lead's levers or whistle.";
            foreach (var crew in Host.Sessions)
                if (crew.rescue?.Lead == lead)
                    return "A rescue is already assigned to this train.";
            world.ScanCars();
            if (world.Occupancy.ScanIncomplete)
                return "Cannot verify car positions.";
            var target = lead.trainset;
            var a = target.GetEndmost(true);
            var b = target.GetEndmost(false);
            if (!world.TryPlace(a, out var pa, out var oa) || !world.TryPlace(b, out var pb, out var ob)
                || !world.TryPlace(Loco.frontCoupler, out var front, out var forward)
                || !world.TryPlace(Loco.rearCoupler, out var rear, out var backward))
                return "Cannot locate both trains' ends.";
            var run = new Rescue
            {
                Lead = lead, Target = target, Light = Loco.trainset, A = a, B = b,
                EndA = new CutEnd(pa, oa), EndB = new CutEnd(pb, ob),
                Home = new Waypoint(new[] { new WaypointGoal(front, forward), new WaypointGoal(rear, backward) })
                    { Label = "rescue starting point" },
            };
            if (!TargetStillParked(run))
                return "The target must be stationary, on the rails and secured.";
            var pickup = OrderGoals.PickUp(world.Graph, new[] { run.EndA, run.EndB }, target.id, null, null,
                world.SelectedBranchFunc, Arrival.Any, $"rescue {lead.ID}");
            run.Mission = new RescueMission(pickup);
            GiveOrder(pickup, false);
            rescue = run;
            return null;
        }

        private bool TargetStillParked(Rescue run)
        {
            // Its handbrake holds it: the player may leave the cab meanwhile.
            if (run.Lead == null || run.Lead.trainset != run.Target
                || !LeadSecured(run.Lead) || Host.EngineerOn(run.Target) || run.A == null || run.B == null
                || run.Target.GetEndmost(true) != run.A || run.Target.GetEndmost(false) != run.B)
                return false;
            foreach (var car in run.Target.cars)
                if (!Parked(car))
                    return false;
            return SameEnd(run.A, run.EndA) && SameEnd(run.B, run.EndB);
        }

        private bool SameEnd(Coupler coupler, CutEnd end) => !coupler.IsCoupled() && !coupler.train.preventCouple
            && world.TryPlace(coupler, out var position, out var outward) && outward == end.Outward
            && position.Track == end.Position.Track && Math.Abs(position.Offset - end.Position.Offset) <= 0.5;

        private void CancelRescue()
        {
            var run = rescue;
            if (run == null)
                return;
            rescue = null;
            run.Mission.Cancel();
            for (var i = Engineer.Queue.Count - 1; i >= 0; i--)
                if (Engineer.Queue[i] == run.Mission.Move)
                    Engineer.RemoveAt(i);
        }

        private bool FailRescue(string why)
        {
            // Never apply a train brake to an unexpectedly joined consist.
            var unexpected = Helper == null && Loco.trainset?.cars.Count != 1;
            if (unexpected)
                Controls.SecureHelper(Time.time);
            if (Loco.trainset?.cars.Count > 1)
                why += ". Still coupled. Check brakes and detach manually";
            Stop(secure: !unexpected);
            if (Controls.RescueValveIsolated)
                why += ". Its brake valve is cut out until you uncouple it";
            RecordEvent("Rescue stopped: " + why);
            Main.Notify($"AI engineer: {Name} rescue stopped: {why}.");
            return false;
        }

        private bool CheckRescue()
        {
            var run = rescue;
            if (!IndependentLocomotive() || Loco.derailed || Loco.trainset == null)
                return FailRescue("the helper is no longer independent or on the rails");
            if (RescueHelping)
            {
                // The helper follows the lead's levers and whistle, wherever the player stands.
                if (Helper == null || Helper.Lead != run.Lead || !run.JointIntact
                    || Host.EngineerOn(run.Joined))
                    return FailRescue("the lead, coupling or crew changed");
                return true;
            }
            if (Loco.trainset != run.Light || Loco.trainset.cars.Count != 1 || Engineer.Mode != EngineerMode.Waypoints
                || Engineer.Queue.Count != 1 || Engineer.Queue[0] != run.Mission.Move)
                return FailRescue("train or rescue order changed");
            if (run.Mission.Phase == RescuePhase.Approach && !TargetStillParked(run))
                return FailRescue("the lead moved, released its handbrake or changed");
            return true;
        }

        private bool CheckRescueMove()
        {
            var mission = rescue.Mission;
            if (!mission.CheckMove(Engineer.Queue.Count == 1 && Engineer.Queue[0] == mission.Move,
                rescue.NoRoute.Expired(mission.Move, Engineer.RouteUnavailable, Time.time) || Engineer.Reason == EngineerReason.BadTrack || Engineer.Reason == EngineerReason.OffTrack))
                return FailRescue("the route or rendezvous failed");
            if (mission.Phase != RescuePhase.Complete)
                return true;
            Stop(secure: true);
            RecordEvent("Rescue returned home");
            Main.Notify($"AI engineer: {Name} returned to its rescue starting point.");
            return false;
        }

        private void CoupleRescue(Coupler joint, Coupler target, int owner)
        {
            var run = rescue;
            var speed = Loco.GetForwardSpeed();
            var otherSpeed = target.train.GetForwardSpeed();
            var air = PickupAirAction(joint.hoseAndCock, target.hoseAndCock);
            if (!run.Mission.MayCouple(owner, speed, otherSpeed))
            {
                FailRescue(owner != run.Mission.Owner ? "unexpected train"
                    : run.Mission.Phase != RescuePhase.Approach || run.Mission.Move.Outcome != OrderOutcome.None
                        ? "rescue approach is no longer active"
                    : $"check coupling speeds (helper {speed:F2}, target {otherSpeed:F2} m/s)");
                return;
            }
            if ((target != run.A && target != run.B) || !TargetStillParked(run) || Loco.preventCouple
                || air != AirJoint.Connect)
            {
                FailRescue(air != AirJoint.Connect ? $"check the air hoses ({air})"
                    : Loco.preventCouple ? "helper coupling is disabled" : "target coupling changed or unsecured");
                return;
            }
            // Stock CoupleTo connects the new hose. Never release the player's
            // handbrakes, link MU, open other cocks or release other locos.
            Controls.SecureHelper(Time.time);
            // Trainset.Merge empties the target list before creating the joined set.
            var expected = run.Target.cars.Count + 1;
            if (!Controls.IsolateRescueValve())
            {
                FailRescue("cannot isolate the helper brake valve");
                return;
            }
            joint.CoupleTo(target);
            run.Joint = joint;
            run.Mate = target;
            run.Joined = Loco.trainset;
            TrainChanged(run.Light.id);
            if (!run.Mission.Joined(run.JointIntact && run.Joined.cars.Count == expected && Controls.IsolateRescueValve()))
            {
                FailRescue("coupling was not verified");
                return;
            }
            // SetHelper stands down the route crew. Preserve this verified
            // mission only across that deliberate change of mode.
            rescue = null;
            joiningRescue = true;
            var why = SetHelper(run.Lead);
            joiningRescue = false;
            rescue = run;
            if (why != null)
            {
                FailRescue(why);
                return;
            }
            if (!Controls.IsolateRescueValve())
            {
                FailRescue("check the helper brake valve");
                return;
            }
        }

        // Stock vertical kinks move the sampled positions but preserve the
        // underlying curve directions. Include both ends of each interpolation.
        internal static double SteepestRail(RailTrack track, double from, double to)
        {
            var set = track?.GetKinkedPointSet();
            if (set?.points == null || set.points.Length < 2 || !World.FiniteSpan(from, to)
                || !(Math.Min(from, to) >= 0 && Math.Max(from, to) <= set.span))
                return double.PositiveInfinity;
            var first = set.GetPointIndexForSpan(Math.Min(from, to));
            var last = Math.Min(set.points.Length - 1, set.GetPointIndexForSpan(Math.Max(from, to)) + 1);
            double grade = 0;
            for (var i = first; i <= last; i++)
            {
                var tangent = set.points[i].forward;
                grade = Math.Max(grade, RescueMission.RailGrade(tangent.x, tangent.y, tangent.z));
            }
            return grade;
        }

        internal string ReturnFromRescue()
        {
            var run = rescue;
            if (!RescueHelping || !MultiplayerGate.MayDriveLoco(Loco) || Helper == null || !run.JointIntact
                || PlayerManager.Car != run.Lead || !IndependentLocomotive() || Host.EngineerOn(run.Joined)
                || Controls.MovedByAnother(Time.time) != null)
                return "Check the crew, coupling and controls. No cars detached.";
            double grade = 0;
            var spans = new List<(int Track, double From, double To)>();
            foreach (var car in run.Joined.cars)
            {
                if (!Parked(car))
                    return "Stop the entire train first.";
                if (car != Loco && car != run.Lead && (car.brakeSystem == null ||
                    !(car.brakeSystem.brakingFactor >= 0.5f || car.brakeSystem.handbrakePosition >= 0.95f)))
                    return "Apply the train brakes throughout the consist first.";
                if (car.Bogies == null || car.Bogies.Length < 2)
                    return "Cannot verify the track grade.";
                foreach (var bogie in car.Bogies)
                {
                    if (bogie == null || !bogie.fullyInitialized || bogie.track == null || bogie.traveller == null)
                        return "Cannot verify the track grade.";
                    var tangent = bogie.traveller.worldForward;
                    grade = Math.Max(grade, RescueMission.RailGrade(tangent.x, tangent.y, tangent.z));
                }
                spans.Clear();
                world.SpansOf(car, spans);
                if (spans.Count == 0)
                    return "Cannot verify the track grade.";
                foreach (var span in spans)
                    grade = Math.Max(grade, SteepestRail(world.Network.Tracks[span.Track], span.From, span.To));
                if (double.IsNaN(grade) || double.IsInfinity(grade))
                    return "Cannot verify the track grade.";
            }
            var secured = Helper.AwaitingSignal && Loco.brakeSystem != null && Loco.brakeSystem.brakingFactor >= 0.5f && Controls.Throttle <= 0.01f;
            var leadSecured = LeadSecured(run.Lead);
            if (!run.Mission.MayDetach(run.JointIntact, leadSecured, secured, Loco.GetForwardSpeed(), grade))
            {
                if (!(grade <= RescueMission.MaxDetachGrade))
                    return $"Move the whole train to level track (0.2% max). Measured grade {grade * 100:F3}%.";
                if (!leadSecured)
                    return "Close the lead throttle and fully set its handbrake.";
                if (!secured)
                    return "Sound one short and wait for the helper to close its throttle and apply its brake.";
                return "Check the rescue coupling and stop the entire train.";
            }
            world.ScanCars();
            if (world.Occupancy.ScanIncomplete)
                return "Cannot verify car positions.";
            var was = run.Joined.id;
            var expected = run.Joined.cars.Count - 1;
            Uncouple(run.Joint);
            // Reservations made for the joined train belong to the player's lead.
            var leadSet = run.Lead.trainset;
            if (leadSet != null && leadSet.id != was && leadSet != Loco.trainset)
                world.HandOn(was, leadSet.id);
            world.ScanCars();
            run.Light = Loco.trainset;
            if (!run.Mission.Detached(run.Light != null && run.Light.cars.Count == 1 && run.Lead.trainset != run.Light
                && run.Lead.trainset?.cars.Count == expected && run.Mate.train.trainset == run.Lead.trainset
                && !run.Joint.IsCoupled() && !run.Mate.IsCoupled() && !run.Joint.hoseAndCock.IsHoseConnected
                && !run.Mate.hoseAndCock.IsHoseConnected && !world.Occupancy.ScanIncomplete, run.Home))
            {
                FailRescue("separation not verified");
                return "Check the coupling. Return canceled.";
            }
            rescue = null;
            Stop(secure: true);
            GiveOrder(run.Home, false);
            rescue = run;
            return null;
        }
    }
}
