using System;
using UnityEditor;
using UnityEngine;

namespace FPVR.PhysicsLab.EditorTools
{
    public static class PhysicsExperimentModelChecks
    {
        [MenuItem("FPVR/Physics Lab/Run Theory Checks")]
        public static void Run()
        {
            RequireNear(PhysicsExperimentMath.FallClearance(10, 9.81, 1), 5.095, "Free-fall clearance");
            RequireNear(PhysicsExperimentMath.FallVelocity(9.81, 1), -9.81, "Downward vertical velocity");
            RequireNear(PhysicsExperimentMath.FallTime(10, 9.81), 1.4278431229270645, "Ten-metre fall time");
            RequireNear(PhysicsExperimentMath.FallTime(10, 4.905), 2.019275109384609, "Configured gravity in fall law");
            Require(double.IsNaN(PhysicsExperimentMath.FallTime(10, 0)), "Zero gravity has no finite fall time.");
            Require(double.IsNaN(PhysicsExperimentMath.FallTime(-1, 9.81)), "A negative fall distance is unavailable.");
            RequireNear(PhysicsExperimentMath.CrossingTime(1.4, .2, 1.42, -.2, 0), 1.41, "Interpolated collider-bottom crossing");
            RequireNear(PhysicsExperimentMath.CrossingTime(0, 0, .02, 40, 20), .01, "Rate step interpolation");
            RequireNear(PhysicsExperimentMath.VerticalAcceleration(0, .8, 9.81), -9.81, "Zero thrust");
            RequireNear(PhysicsExperimentMath.VerticalAcceleration(7.848, .8, 9.81), 0, "Hover weight");
            RequireNear(PhysicsExperimentMath.VerticalAcceleration(15.696, .8, 9.81), 9.81, "Twice-hover thrust");
            Require(double.IsNaN(PhysicsExperimentMath.VerticalAcceleration(1, 0, 9.81)), "Zero mass is unavailable.");
            RequireNear(PhysicsExperimentMath.Rmse(10, 2), Math.Sqrt(5), "Root mean square error");
            Require(double.IsNaN(PhysicsExperimentMath.Rmse(0, 0)), "No samples means unavailable RMSE.");
            RequireNear(PhysicsExperimentMath.PercentError(-8, -10), 20, "Absolute percentage of signed reference");
            Require(double.IsNaN(PhysicsExperimentMath.PercentError(1, 0)), "Zero reference has no percentage error.");
            Debug.Log("FPVR physics lab theory checks passed (free fall, configured gravity, thrust, interpolation, and error handling).");
        }

        static void RequireNear(double actual, double expected, string description) =>
            Require(Math.Abs(actual - expected) <= 1e-8, $"{description} should be {expected:R}, measured {actual:R}.");

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
