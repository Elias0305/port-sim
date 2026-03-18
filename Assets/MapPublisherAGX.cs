using System.Collections;
using UnityEngine;
using Unity.Robotics.ROSTCPConnector;
using RosMessageTypes.Nav;
using RosMessageTypes.Std;
using RosMessageTypes.Geometry;

namespace MyGame
{
    /// <summary>
    /// 在 Unity AGX 中，用原有 GridMap 的射线+邻居传播逻辑，
    /// 并按指定时间间隔发布 nav_msgs/OccupancyGrid 到 /map。
    /// </summary>
    public class MapPublisherAGX : MonoBehaviour
    {
        [Header("网格参数")]
        public int gridWidth = 125;                        // 格子 X 数
        public int gridHeight = 125;                       // 格子 Y 数
        public float cellSize = 3.5f;                      // 单格边长（米）
        public Vector2 gridOrigin = new Vector2(-40f, -300f);

        [Header("障碍检测 (Height-based)")]
        public float baseHeight = -39f;                    // 地面高度
        public float obstacleTolerance = 1f;               // 容差

        [Header("ROS 设置")]
        [Tooltip("发布地图的间隔（秒）")]
        public float publishInterval = 5.0f;

        const string mapTopic = "/map";
        ROSConnection ros;
        public GridMap gridMap;

        void Start()
        {
            // 初始化 ROS 连接和发布者
            ros = ROSConnection.GetOrCreateInstance();
            ros.RegisterPublisher<OccupancyGridMsg>(mapTopic);

            // 构造 GridMap 实例
            gridMap = new GridMap(
                width: gridWidth,
                height: gridHeight,
                cellSize: cellSize,
                origin: gridOrigin
            );

            // 启动协程周期性发布
            StartCoroutine(PublishMapPeriodically());
        }

        /// <summary>
        /// 协程：每隔 publishInterval 更新并发布一次地图
        /// </summary>
        IEnumerator PublishMapPeriodically()
        {
            while (true)
            {
                if (gridMap != null)
                {
                    gridMap.UpdateWalkableStatusByHeight(baseHeight, obstacleTolerance);
                    PublishMap();
                }
                yield return new WaitForSeconds(publishInterval);
            }
        }

        /// <summary>
        /// 根据 gridMap.nodes 构造 OccupancyGrid 并发布
        /// </summary>
        void PublishMap()
        {
            Debug.Log($"Publishing map at time {Time.time}");

            // Header
            var header = new HeaderMsg
            {
                frame_id = "map"
            };

            // MapMetaData
            var info = new MapMetaDataMsg
            {
                resolution = gridMap.cellSize,
                width = (uint)gridMap.width,
                height = (uint)gridMap.height,
                origin = new PoseMsg(
                    new PointMsg(gridMap.origin.x, gridMap.origin.y, 0),
                    new QuaternionMsg(0, 0, 0, 1)
                )
            };

            // 数据平铺：0 可走，100 障碍
            int w = gridMap.width, h = gridMap.height;
            sbyte[] data = new sbyte[w * h];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    data[x + y * w] = gridMap.nodes[x, y].walkable ? (sbyte)0 : (sbyte)100;
                }
            }

            // 发布
            var gridMsg = new OccupancyGridMsg
            {
                header = header,
                info = info,
                data = data
            };
            ros.Publish(mapTopic, gridMsg);
        }
    }
}

