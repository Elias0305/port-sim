using System.Collections.Generic;
using UnityEngine;
using Unity.Robotics.ROSTCPConnector;
using RosMessageTypes.Nav;               // OdometryMsg, PathMsg
using RosMessageTypes.Sensor;            // LaserScanMsg
using RosMessageTypes.Geometry;          // TwistMsg, PoseStampedMsg, PointMsg...
using RosMessageTypes.Std;               // HeaderMsg
using RosMessageTypes.BuiltinInterfaces; // TimeMsg
using AGXUnity;                          // AGXUnity.RigidBody, Constraint

namespace MyGame
{
    public class TruckRosBridgeAGX : MonoBehaviour
    {
        #region === Vehicle & Constraints ===
        [Header("=== Vehicle & Constraints ===")]
        public AGXUnity.RigidBody runkoBody;             // AGX 刚体
        public Constraint frontAxleLockConstraint;       // 转向约束
        public List<Constraint> speedConstraints;        // 驱动轮速度约束
        #endregion

        #region === Destination & Geometry ===
        [Header("=== Destination & Geometry ===")]
        [Tooltip("目标点 (X, Y)，与 rigid.cs 保持一致")]
        public Vector2 destination2D = new Vector2(90f, -180f);
        [Tooltip("若模型前向不是 +Z，用此 Euler 修正 (度)")]
        public Vector3 forwardCorrectionEuler = new Vector3(0, 270f, 0);
        [Tooltip("摄像机中“Destination 2D”面板对应 X、Y")]
        #endregion

        #region === Sensor Settings ===
        [Header("=== Sensor & Avoidance Params ===")]
        public float frontPivotZ = 5f;
        public float frontPivotHeight = 1f;
        public float rearPivotZ = 3f;
        public float rearPivotHeight = 0.5f;
        [Tooltip("射线最大距离 (米)")]
        public float sensorDistance = 20f;
        [Tooltip("射线角度数组 (度)，如 [-60,-30,0,30,60]")]
        public float[] sensorAngles;
        public LayerMask obstacleLayerMask;
        #endregion

        

        #region === ROS Topics ===
        [Header("=== ROS Topics ===")]
        public string cmdVelTopic = "/cmd_vel/robot1";
        public string odomTopic = "/odom/robot1";
        public string scanTopic = "/scan/robot1";
        public string goalTopic = "/goal/robot1";
        public string pathTopic = "/planned_path/robot1";
        [Tooltip("激光数据的 frame_id，需与 TF 一致")]
        public string laserFrame = "base_laser";
        #endregion

        [Header("=== Map Publisher Reference ===")]
        // 拖入挂有 MapPublisherAGX 的 GameObject
        public MapPublisherAGX mapPublisher;

        // 缓存一下，方便调用
        GridMap gridMap { get { return mapPublisher != null ? mapPublisher.gridMap : null; } }
        // ROS 连接和状态
        ROSConnection ros;
        float cmdSpeed, cmdSteerAngle;
        List<Vector2> plannedPath = new List<Vector2>();

        // 便于速度读取
        Vector3 GetVelocityDirection()
        {
            var rb = runkoBody.GetComponent<Rigidbody>();
            if (rb == null)
                return CorrectedForward;
            Vector3 vel = rb.linearVelocity;
            // 若速度太小，则用修正后的 forward
            return vel.magnitude > 0.1f ? vel.normalized : CorrectedForward;
        }

        // 依据 rigid.cs 定义 :contentReference[oaicite:8]{index=8}:contentReference[oaicite:9]{index=9}
        Vector3 CorrectedForward =>
            runkoBody.transform.rotation
            * Quaternion.Euler(forwardCorrectionEuler)
            * Vector3.forward;
        

        void Start()
        {
            if (mapPublisher == null)
                mapPublisher = FindObjectOfType<MapPublisherAGX>();

            if (mapPublisher == null)
                Debug.LogError("请在 TruckRosBridgeAGX.mapPublisher 拖入 MapPublisherAGX 实例!");
            ros = ROSConnection.GetOrCreateInstance();
            ros.Subscribe<TwistMsg>(cmdVelTopic, OnCmdVelReceived);
            ros.RegisterPublisher<OdometryMsg>(odomTopic);
            ros.RegisterPublisher<LaserScanMsg>(scanTopic);
            ros.RegisterPublisher<PoseStampedMsg>(goalTopic);
            ros.Subscribe<PathMsg>(pathTopic, OnPathReceived);


            if (mapPublisher != null && mapPublisher.gridMap != null)
            {
                var gm = mapPublisher.gridMap;
                // gm.origin.x is Unity world X; gm.origin.y is Unity world Z
                Debug.Log($"[Bridge] Grid Origin (world coords): X={gm.origin.x:F2}, Z={gm.origin.y:F2}");
                Debug.Log($"[Bridge] Cell Size: {gm.cellSize:F2}m, Grid Size: {gm.width}×{gm.height}");
            }
            else
            {
                Debug.LogError("[Bridge] mapPublisher or gridMap is null in Start()");
            }
        }

        void OnCmdVelReceived(TwistMsg msg)
        {
            cmdSpeed = (float)msg.linear.x;
            cmdSteerAngle = (float)msg.angular.z;
        }

        void OnPathReceived(PathMsg path)
        {
            plannedPath.Clear();
            Vector3 p0 = runkoBody.transform.position;
            plannedPath.Add(new Vector2(p0.x, p0.z));
            // 1) sanity
            if (mapPublisher == null || mapPublisher.gridMap == null)
            {
                Debug.LogError("Missing MapPublisher or gridMap!");
                return;
            }
            var gm = mapPublisher.gridMap;
            var poses = path.poses;

            // 2) for each pose in the incoming ROS Path
            for (int i = 0; i < poses.Length; ++i)
            {
                var ps = poses[i];
                float worldX = (float)ps.pose.position.x;
                float worldZ = (float)ps.pose.position.y;
                plannedPath.Add(new Vector2(worldX, worldZ));
            }
            plannedPath.Add(new Vector2(destination2D.x, destination2D.y));

            if (plannedPath.Count > 0)
            {
                // Convert the first 2D point into a full 3D world‐space Vector3
                Vector3 startPoint = new Vector3(
                    plannedPath[0].x,
                    runkoBody.transform.position.y,
                    plannedPath[0].y
                );
                Debug.Log($"[Bridge] Start point in Unity world coords: {startPoint}");
            }

            Debug.Log($"[Bridge] Converted {plannedPath.Count} pts via GridToWorld");
        }


        void FixedUpdate()
        {
            ApplyDriveConstraints();
            PublishOdom();
        }

        void Update()
        {
            PublishLaserScan();
            PublishGoal();
        }

        void ApplyDriveConstraints()
        {
            // 转向：角度单位为度转弧度 :contentReference[oaicite:10]{index=10}:contentReference[oaicite:11]{index=11}
            if (frontAxleLockConstraint != null)
            {
                var lc = frontAxleLockConstraint
                    .GetController<LockController>(Constraint.ControllerType.Rotational);
                if (lc != null)
                {
                    lc.Enable = true;
                    lc.Position = cmdSteerAngle;
                }
            }
            // 速度
            foreach (var c in speedConstraints)
            {
                if (c == null) continue;
                var sc = c.GetController<TargetSpeedController>();
                if (sc != null)
                {
                    sc.Enable = true;
                    sc.Speed = cmdSpeed;
                }
            }
        }

        void PublishOdom()
        {
            if (runkoBody == null)
                return;

            // 1) Read world‐pose from AGX RigidBody’s Transform
            Vector3 pos = runkoBody.transform.position;
            Quaternion rot = runkoBody.transform.rotation;

            // 2) Grab Unity's Rigidbody component (added to the same GameObject)
            var unityRb = runkoBody.GetComponent<UnityEngine.Rigidbody>();
            Vector3 linVel = Vector3.zero;
            Vector3 angVel = Vector3.zero;
            if (unityRb != null)
            {
                linVel = unityRb.linearVelocity;             // UnityEngine.Rigidbody.velocity
                angVel = unityRb.angularVelocity;      // UnityEngine.Rigidbody.angularVelocity
            }

            // 3) Build the ROS message
            var header = new HeaderMsg
            {
                stamp = new TimeMsg(0, 0),
                frame_id = "odom"
            };
            var poseMsg = new PoseWithCovarianceMsg
            {
                pose = new PoseMsg(
                    new PointMsg(pos.x, pos.z, 0.0f),
                    new QuaternionMsg(rot.x, rot.y, rot.z, rot.w))
            };
            var twistMsg = new TwistWithCovarianceMsg
            {
                twist = new TwistMsg(
                    new Vector3Msg(linVel.x, linVel.y, linVel.z),
                    new Vector3Msg(angVel.x, angVel.y, angVel.z))
            };
            ros.Publish(odomTopic, new OdometryMsg
            {
                header = header,
                child_frame_id = "base_link",
                pose = poseMsg,
                twist = twistMsg
            });
        }

        void PublishLaserScan()
        {
            if (runkoBody == null || sensorAngles == null) return;
            int n = sensorAngles.Length;
            var scan = new LaserScanMsg
            {
                header = new HeaderMsg
                {
                    stamp = new TimeMsg(0, 0),
                    frame_id = laserFrame
                },
                angle_min = sensorAngles[0] * Mathf.Deg2Rad,
                angle_max = sensorAngles[n - 1] * Mathf.Deg2Rad,
                angle_increment = (sensorAngles[n - 1] - sensorAngles[0]) *
                                  Mathf.Deg2Rad / (n - 1),
                range_min = 0.01f,
                range_max = sensorDistance,
                ranges = new float[n]
            };

            // 前向射线 :contentReference[oaicite:12]{index=12}:contentReference[oaicite:13]{index=13}
            Vector3 frontPivot = runkoBody.transform.position
                                + CorrectedForward * frontPivotZ
                                + runkoBody.transform.forward * frontPivotHeight;
            for (int i = 0; i < n; ++i)
            {
                Vector3 dir = Quaternion.Euler(0f, sensorAngles[i], 0f)
                              * CorrectedForward;
                scan.ranges[i] = Physics.Raycast(frontPivot, dir,
                    out var hit, sensorDistance, obstacleLayerMask)
                    ? hit.distance : sensorDistance;
            }

            ros.Publish(scanTopic, scan);
        }

        void PublishGoal()
        {
            // 仅发二维坐标 (x,y)，z=0 :contentReference[oaicite:14]{index=14}:contentReference[oaicite:15]{index=15}
            var pt = destination2D;
            var header = new HeaderMsg
            {
                stamp = new TimeMsg(0, 0),
                frame_id = "map"
            };
            var pose = new PoseMsg(
                new PointMsg(pt.x, pt.y, 0f),
                new QuaternionMsg(0, 0, 0, 1));
            ros.Publish(goalTopic, new PoseStampedMsg
            {
                header = header,
                pose = pose
            });
        }

        void OnDrawGizmos()
        {
            if (runkoBody == null || sensorAngles == null)
                return;

            // —— 前向射线 —— 
            Vector3 frontPivot = runkoBody.transform.position
                                + CorrectedForward * frontPivotZ
                                + runkoBody.transform.forward * frontPivotHeight;
            foreach (var ang in sensorAngles)
            {
                // 计算方向
                Vector3 dir = Quaternion.Euler(0, ang, 0) * CorrectedForward;
                // 射线检测
                bool hit = Physics.Raycast(frontPivot, dir, out var info, sensorDistance, obstacleLayerMask);
                // 默认绿色，命中障碍时红色
                Gizmos.color = hit ? Color.red : Color.green;
                Gizmos.DrawLine(frontPivot, frontPivot + dir * sensorDistance);
            }

            // —— 后向射线（如果需要）—— 
            Vector3 rearPivot = runkoBody.transform.position
                               - runkoBody.transform.right * rearPivotZ
                               + runkoBody.transform.forward * rearPivotHeight;
            foreach (var ang in sensorAngles)
            {
                Vector3 dir = Quaternion.Euler(0, ang, 0) * CorrectedForward;
                bool hit = Physics.Raycast(rearPivot, dir, out var info, sensorDistance, obstacleLayerMask);
                Gizmos.color = hit ? Color.red : Color.green;
                Gizmos.DrawLine(rearPivot, rearPivot + dir * sensorDistance);
            }

            // —— 路径可视化 —— 
            if (plannedPath != null && plannedPath.Count > 1)
            {
                

                Gizmos.color = Color.blue;
                float y = runkoBody.transform.position.y;
                for (int i = 0; i < plannedPath.Count - 1; i++)
                {
                    Vector3 p1 = new Vector3(plannedPath[i].x, y+10, plannedPath[i].y);
                    Vector3 p2 = new Vector3(plannedPath[i + 1].x, y+10, plannedPath[i + 1].y);
                    Gizmos.DrawLine(p1, p2);
                }
            }
        }
    }
}
