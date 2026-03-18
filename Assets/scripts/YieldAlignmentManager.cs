// YieldAlignmentManager.cs
using UnityEngine;
using System.Collections.Generic;

namespace MyGame.VehicleControl
{
    public class YieldAlignmentManager
    {
        public float yieldDistance;
        public float yieldFactor;
        public float sensorWeight;
        public float alignmentWeight;
        public float truckAvoidanceDistance;
        public float truckRepulsionCoefficient;

        public YieldAlignmentManager(float yieldDistance, float yieldFactor, float sensorWeight,
                                     float alignmentWeight, float truckAvoidanceDistance, float truckRepulsionCoefficient)
        {
            this.yieldDistance = yieldDistance;
            this.yieldFactor = yieldFactor;
            this.sensorWeight = sensorWeight;
            this.alignmentWeight = alignmentWeight;
            this.truckAvoidanceDistance = truckAvoidanceDistance;
            this.truckRepulsionCoefficient = truckRepulsionCoefficient;
        }

        public Vector2 ComputeYieldAdjustment(Vector2 pos2D, Vector2 dest, List<AutoDriveWithReverseAndSlowDown> trucks, AutoDriveWithReverseAndSlowDown currentTruck, out float speedModifier)
        {
            Vector2 yieldVec = Vector2.zero;
            speedModifier = 1f;
            float myDist = Vector2.Distance(pos2D, dest);
            foreach (var other in trucks)
            {
                if (other == currentTruck) continue;
                Vector2 otherPos = new Vector2(other.runkoBody.transform.position.x, other.runkoBody.transform.position.z);
                float d = Vector2.Distance(pos2D, otherPos);
                if (d < yieldDistance)
                {
                    float otherDist = Vector2.Distance(otherPos, dest);
                    if (myDist >= otherDist)
                    {
                        yieldVec += (pos2D - otherPos).normalized * ((yieldDistance - d) / yieldDistance);
                        speedModifier = 0.5f;
                    }
                }
            }
            return yieldVec;
        }

        public float ComputeAlignmentAngle(List<AutoDriveWithReverseAndSlowDown> trucks, AutoDriveWithReverseAndSlowDown currentTruck)
        {
            float sumAngle = 0f;
            int count = 0;
            foreach (var other in trucks)
            {
                if (other == currentTruck) continue;
                sumAngle += other.CurrentSteeringAngle;
                count++;
            }
            return (count > 0) ? (sumAngle / count) : 0f;
        }
    }
}
