using UnityEngine;
using AGXUnity;
using System.Collections.Generic;
using MyGame; // or whatever namespace you used
using System.IO;
using System.Collections;
using UnityEngine.SceneManagement;
// DemoStandalone.cs —— 独立模式：手动给终点（可选期望朝向）



public class AutoDriveWithReverseAndSlowDown : MonoBehaviour
{
    #region === MonoBehaviour Methods ===
    static readonly Color[] s_PathColors = new Color[]
    {
        Color.blue,
        Color.magenta,
        Color.yellow,
        Color.cyan,
        new Color(0f, 0.7f, 0f),
    };

    Color GetPathColorForThisTruck()
    {
        int idx;
        if (!int.TryParse(carName, out idx))
            idx = Mathf.Abs(gameObject.GetInstanceID());

        idx = Mathf.Abs(idx) % s_PathColors.Length;
        return s_PathColors[idx];
    }

    public event System.Action<AutoDriveWithReverseAndSlowDown> OnArrived;
    // 运行模式：与起重机联合 or 独立运行
    public enum OperationMode { CraneIntegrated, Standalone }

    [Header("Operation Mode")]
    public OperationMode operationMode = OperationMode.CraneIntegrated;

    [Tooltip("独立模式下是否仍启用‘回正(锁定朝向)’，不依赖起重机斜率。")]
    public bool standaloneEnableGoalSnap = true;

    [Tooltip("独立模式下是否启用Docking(直线微挪)。默认关闭。")]
    public bool standaloneEnableDocking = false;


    [Header("=== AutoStart (optional) ===")]
    [Tooltip("勾选后，Start() 自动以独立模式前往 standaloneTarget")]
    public bool autoStartStandalone = false;
    public Transform standaloneTarget;
    public bool standaloneSetHeading = false;
    [Range(-180f, 180f)]
    public float standaloneDesiredHeadingDeg = 0f;

    private bool IsCraneIntegrated => operationMode == OperationMode.CraneIntegrated;

    // 独立模式下，可选的“期望朝向”（度）。若为空则用 当前位置->终点 的方位角。
    private float? standaloneDesiredHeadingDegOpt = null;

    // 可选：对外暴露一个切换函数（Inspector或外部脚本都能调）
    public void SetOperationMode(OperationMode mode) => operationMode = mode;

    private Queue<Vector2> destinationQueue = new Queue<Vector2>();
    private bool isDrivingCommand = false;
    #endregion

    #region === Vehicle & Constraints ===
    [Header("=== Vehicle & Constraints ===")]
    public RigidBody runkoBody;
    public Constraint frontAxleLockConstraint;
    [Tooltip("驱动轮速度控制 (TargetSpeedController)")]
    public List<Constraint> speedConstraints = new List<Constraint>();
    #endregion

    #region === Destination & Geometry ===
    [Header("=== Destination & Geometry ===")]
    private Vector2 destination2D;
    [Tooltip("车辆长度(米)")]
    public float carLength = 12f;
    [Tooltip("车辆宽度(米)")]
    public float carWidth = 2.5f;
    #endregion

    #region === Driving & Update Params ===
    [Header("=== Driving & Update Params ===")]
    [Tooltip("最大转向角 (度)")]
    public float maxSteerAngle = 30f;
    [Tooltip("起点x坐标")]
    public float originXmap = -20f;
    [Tooltip("起点z坐标")]
    public float originZmap = -20f;
    [Tooltip("地面是否是平面")]
    public bool map2Dplane = false;
    [Tooltip("正常行驶速度 (rad/s)")]
    public float driveSpeedFast = 5f;
    [Tooltip("慢速行驶速度 (rad/s)")]
    public float driveSpeedSlow = 1f;
    [Tooltip("到达目标点距离阈值 (米)")]
    public float arriveThreshold = 2f;
    [Tooltip("进入 final approach 时采用慢速行驶")]
    public float finalApproachThreshold = 10f;
    [Tooltip("更新控制指令的间隔 (秒)")]
    public float updateInterval = 0.5f;
    [Tooltip("若车速低于此阈值 (m/s)，则用 transform.forward 代替 velocity 方向")]
    public float minSpeedThreshold = 0.1f;
    [Tooltip("转向角每帧最多变化量(度)")]
    public float maxSteeringStep = 5f;
    [Tooltip("转向平滑因子 (0~1)")]
    public float steeringSmoothing = 0.2f;
    [Tooltip("启动后缓慢行驶的时间（秒）")]
    public float startupSlowTime = 5f;
    private float startupTimer = 0f;
    [Header("=== Mode Speed Offset ===")]
    [Tooltip("独立模式 或 车上有箱子 时，前进+，倒车-")]
    public float standaloneOrLoadedDelta = 4f;
    [Header("=== Vehicle Kinematics ===")]
    [Tooltip("车辆轴距 (前后桥距离, 米)")]
    public float wheelBase = 6f;   // 根据你的车模型，5~7m 都可以
    private static int _globalPlanFrame = -1;



    [Header("=== Path Tracking ===")]
    public float minLookAhead = 4f;
    public float maxLookAhead = 10f;
    [Tooltip("曲率越大，前瞻越小；0.0~1.0")]
    public float lookAheadCurvatureGain = 1.0f;
    [Tooltip("平滑迭代次数（Chaikin）")]
    public int smoothIterations = 2;
    [Tooltip("重采样步长（米）")]
    public float resampleStep = 2.0f;
    private Vector2 _navGoal2D;
    private bool _navGoalValid = false;
    [Header("=== Planner Performance Guard ===")]
    public int targetPathPointCount = 260;      // 你希望最终路径大概多少点
    public int hardMaxPathPointCount = 450;     // 绝对上限，防止极端情况
    public float minSampleStep = 2.0f;          // 最密也别小于它
    public float maxSampleStep = 8.0f;          // 路径太长就加大间距

    #endregion

    #region === Sensor & Avoidance Params ===
    [Header("=== Sensor & Avoidance Params ===")]
    public float frontPivotZ = 5f;
    public float frontPivotHeight = 1f;
    public float rearPivotZ = 3f;
    public float rearPivotHeight = 0.5f;
    [Tooltip("传感器最大探测距离(米)")]
    public float sensorDistance = 20f;
    [Tooltip("射线角度数组(度)，默认 [-60, -30, 0, 30, 60]（可包含 -90 和 90）")]
    public float[] sensorAngles;
    [Tooltip("连续多少帧检测到障碍视为命中")]
    public int hitRequiredFrames = 2;
    [Tooltip("若本帧未检测到障碍则减少计数")]
    public int noHitReducePerFrame = 1;
    [Tooltip("安全距离(米)，若射线距离 < safeDistance 则产生排斥力")]
    public float safeDistance = 5f;
    [Tooltip("障碍排斥基准系数")]
    public float repulsionCoefficient = 10f;
    [Tooltip("额外转向修正因子")]
    public float extraTurnFactor = 15f;
    [Tooltip("避障权重 (0~1)")]
    public float avoidWeight = 0.7f;
    #endregion

    #region === Escape Reverse Mode ===
    [Header("=== Escape Reverse Mode ===")]
    [Tooltip("当检测到障碍物距离 < escapeDistance 时触发倒车")]
    public float escapeDistance = 2f;
    [Tooltip("倒车速度 (rad/s)")]
    public float driveSpeedReverse = -1f;
    private bool escapeReverseMode = false;
    private float escapeReverseTimer = 0f;
    private bool reverseDueToProgressFailure = false;
    [Tooltip("倒车过程中，当车头与目标对齐到该角度以内时退出倒车 (度)")]
    public float reverseExitAngleThreshold = 30f;
    // 在类级别增加：
    private int consecutiveAlignedFrames = 0;
    [Tooltip("连续多少帧保持目标对齐，才退出倒车模式")]
    public int framesToExitReverse = 3;
    [Header("=== Reverse Gate & Sectors ===")]
    [Tooltip("触发‘前向被挡’的角扇区半宽 (度)")]
    public float sectorForwardHalfAngle = 20f;
    [Tooltip("侧向贴墙时限制转向的角扇区半宽 (度)")]
    public float sectorSideHalfAngle = 25f;

    [Tooltip("仅前向扇区使用的倒车触发阈值 (米)")]
    public float reverseEnterForward = 2.0f;

    [Tooltip("贴墙时的侧向距离阈值 (米)，低于此不允许朝墙那一侧打角")]
    public float sideSteerClampDist = 3.0f;

    [Tooltip("退出倒车后的冷却时间(秒)，冷却内不允许再次因障碍触发倒车")]
    public float reverseReentryCooldown = 2.0f;
    private float reverseCooldownUntil = 0f;



    #endregion

    #region === Reverse Exit ===
    [Header("=== Reverse Exit ===")]
    [Tooltip("倒车过程中，前排射线达到此阈值时退出倒车")]
    public float reverseExitThreshold = 5f;
    [Tooltip("倒车最长时间(秒)")]
    public float maxReverseDuration = 10f;
    private bool plannedReversePrefixActive = false;

    #endregion

    #region === Communication Parameters ===
    [Header("=== Communication Parameters ===")]
    [Tooltip("当与其他卡车距离 < 此值时产生排斥作用 (米)")]
    public float truckAvoidanceDistance = 10f;
    [Tooltip("卡车间避让排斥系数")]
    public float truckRepulsionCoefficient = 5f;
    #endregion

    #region === Swarm Intelligence & Group Learning ===
    [Header("=== Swarm Intelligence & Group Learning ===")]
    [Tooltip("是否启用群体学习，车辆共享学习样本统一训练")]
    public bool enableGroupLearning = true;
    [Tooltip("当车辆间距离 < yieldDistance 时触发让路")]
    public float yieldDistance = 10f;
    [Tooltip("传感器避障权重")]
    public float sensorWeight = 0.5f;
    [Tooltip("让路因子，用于调整让路时的转向修正")]
    public float yieldFactor = 0.5f;
    [Tooltip("车辆对齐权重")]
    public float alignmentWeight = 0.3f;
    #endregion

    #region === 新增：车间冲突参数 ===
    [Header("=== Vehicle Conflict Parameters ===")]
    [Tooltip("卡车之间最小允许距离 (米)，低于此值则视为冲突")]
    public float minTruckDistance = 5f;

    [Tooltip("冲突状态持续时间 (秒)，在该时间内本车保持让路/倒车状态")]
    public float conflictStopDuration = 5f;

    [Tooltip("终点附近的优先半径(米)，用于区分处于 final-approach 的车辆")]
    public float goalPriorityRadius = 12f;

    [Tooltip("同一对车辆持续冲突超过该时间(秒)时，不再继续让路，用于打破死锁")]
    public float conflictDeadlockTime = 15f;

    // 记录冲突状态及结束时间
    private bool inConflictState = false;
    private float conflictStateEndTime = 0f;

    // 记录最近一次让路的对象与时间（用于 deadlock 处理）
    private AutoDriveWithReverseAndSlowDown lastConflictPartner = null;
    private float lastConflictStartTime = -999f;
    // Add near the top of the class
    private List<Vector2> _currentPlannedPath2D;

    /// <summary>
    /// Latest global path for this truck, in world coordinates.
    /// Used by TruckCommunicationManager to reserve corridors.
    /// </summary>
    public List<Vector2> CurrentPlannedPath => _currentPlannedPath2D;
    [Header("=== Improved Conflict Resolution ===")]
    [Tooltip("head-on冲突时双方最小后退距离(米)")]
    public float headOnMinBackoffDist = 3.0f;

    [Tooltip("冲突解决后的冷却时间(秒)，期间不与同一车辆再次进入冲突")]
    public float conflictCooldownTime = 2.0f;

    // 冲突冷却记录：防止刚分开又立刻进入冲突
    private Dictionary<AutoDriveWithReverseAndSlowDown, float> conflictCooldownUntil =
        new Dictionary<AutoDriveWithReverseAndSlowDown, float>();

    // head-on开始时的位置，用于确保后退足够距离
    private Vector2 headOnStartPos;
    private bool headOnBackoffComplete = false;

    private bool _goingToStaging = false;  // 是否正在去中转站
    private bool _goingToStagingWithLoad = false;  // 带货去中转站

    #endregion

    #region === Orientation & Online Learning ===
    [Header("=== Orientation & Online Learning ===")]
    public LayerMask obstacleLayerMask;
    [Tooltip("若车辆模型朝 +Y，则设为(-90,0,0)使车辆前向=+Z")]
    public Vector3 forwardCorrectionEuler = new Vector3(-90f, 0f, 0f);
    [Tooltip("是否启用在线学习（神经网络）")]
    public bool enableNNLearning = true;
    [Tooltip("神经网络学习率")]
    public float mlLearningRate = 0.01f;
    [Tooltip("样本阈值")]
    public int sampleThreshold = 5;
    [Tooltip("神经网络隐藏层大小")]
    public int hiddenSize = 8;
    #endregion

    #region === Internal Fields & Identification ===
    [Header("=== Identification ===")]
    [Tooltip("车辆名称（默认使用 GameObject 的名称）")]
    public string carName;
    private float currentSteeringAngle = 0f;
    private float lastUpdateTime = 0f;
    private bool hasArrived = false;
    private float accumulatedTime = 0f;



    // === Final Approach 期望朝向 ===
    private bool _hasPreferredHeading = false;
    private float _preferredHeadingDeg = 0f;


    // 可选：给中控设置路由上下文（你已有 _enRouteToPickup，按需保留）
    public void SetRouteContext(bool enRouteToPickup, int craneId)
    {
        _enRouteToPickup = enRouteToPickup;
        _assignedCraneID = craneId;
    }

    // 传感器数据
    private bool[] sensorHitFront, sensorHitRear;
    private float[] sensorDistFront, sensorDistRear;
    private int[] sensorCountFront, sensorCountRear;
    private float[] prevSensorDistFront, prevSensorDistRear;
    // 学习数据（非群体学习时使用）
    private List<LearningData> learningDataList = new List<LearningData>();
    private float oldGoalDist = 999f;
    private int featureDim;
    private SimpleNN nn;
    // 退步检测
    private float previousNonAvoidanceDistance = float.MaxValue;
    private int consecutiveIncreasingDistanceFrames = 0;
    [Tooltip("Final Approach 前连续多少帧退步后触发倒车")]
    public int framesToTriggerReverseBeforeFinalApproach = 10;
    [Tooltip("Final Approach 后连续多少帧退步后触发倒车")]
    public int framesToTriggerReverseAfterFinalApproach = 3;
    [Tooltip("倒车时连续多少帧目标距离增大则认为倒车无效")]
    public int ineffectiveReverseFramesThreshold = 5;
    private float previousReverseDistance = -1f;
    private float lastFinalApproachDist = 0f;
    private bool reverseafterfinalapproach = false;
    private int ineffectiveReverseCounter = 0;
    private int obstacleAvoidanceCount = 0;
    private float totalSimulationTime = 0f;
    // === Path-tracking KPI（只读给外部，自动计算） ===
    [Header("=== Tracking KPI (auto) ===")]
    [Tooltip("稳定路径跟踪阶段的平均横向误差 (m)")]
    public float meanLatErr;
    [Tooltip("稳定路径跟踪阶段的最大横向误差 (m)")]
    public float maxLatErr;
    [Tooltip("稳定路径跟踪阶段的平均航向误差 (deg)")]
    public float meanHeadErr;
    [Tooltip("稳定路径跟踪阶段的最大航向误差 (deg)")]
    public float maxHeadErr;

    // RMS & 归一化综合指标（可以在 CSV 里额外打一两列）
    [Tooltip("横向误差的均方根值 (m)")]
    public float rmsLatErr;
    [Tooltip("航向误差的均方根值 (deg)")]
    public float rmsHeadErr;
    [Tooltip("综合路径跟踪评分(越小越好)")]
    public float trackingScore;

    // 内部累积量
    private float kpiLatSum = 0f;
    private float kpiHeadSum = 0f;
    private float kpiLatSqSum = 0f;
    private float kpiHeadSqSum = 0f;
    private float kpiLatMax = 0f;
    private float kpiHeadMax = 0f;
    private int kpiSampleCount = 0;

    // KPI 过滤条件
    [Tooltip("统计误差所需的最小车速(m/s)，低于此认为在起步/停车，不计入KPI")]
    public float kpiMinSpeed = 0.2f;
    [Tooltip("距离终点小于该值(米)时不再统计误差，用于排除泊车/对位阶段")]
    public float kpiIgnoreGoalRadius = 4f;

    // === KPI 统计 ===
    // 实际行驶路程
    private float kpiPathLength = 0f;
    private Vector3 kpiLastPos;
    private bool kpiHasLastPos = false;

    // 路径跟踪误差
    private float kpiLatErrSqSum = 0f;
    private float kpiHeadErrSqSum = 0f;
    private float kpiLatErrSum = 0f;
    private float kpiLatErrMax = 0f;
    private float kpiHeadErrSum = 0f;
    private float kpiHeadErrMax = 0f;
    private int kpiErrSamples = 0;
    // === Tracking KPI (auto) === // 下面加：
    private static StreamWriter fullKpiWriter = null;
    private static string fullKpiFilePath = null;


    // 只在“正常跟踪路径”阶段计 KPI
    private bool kpiTrackingActive = false;
    public float kpiWarmupTime = 5f;          // 起步后前 5s 不计入
    public float kpiStopNearGoalDist = 8f;    // 距终点很近/回正阶段不计
    // 多车冲突统计
    private int kpiConflictEvents = 0;
    private float kpiConflictStopTime = 0f;
    private float kpiMinInterTruckDist = float.MaxValue;

    // 实验标签（在 Inspector 里填，比如 "Full", "NoNN", "AStar"）
    [Header("=== Experiment Settings ===")]
    public string experimentTag = "Full";




    // New fields for path planning
    private int currentWaypointIndex = 0;
    private MyGame.GridMap grid;

    [Tooltip("Pure Pursuit 前瞻距离 (米)")]
    public float lookAheadDistance = 10f;

    // === Events ===
    public event System.Action<int> OnArrivedAtPickup;   // truckID
    public event System.Action<int> OnArrivedAtDropoff;  // truckID
    private int _truckID = -1;
    private bool _registeredToDispatcher = false;
    private Coroutine _registerRoutine = null;

    // === Runtime state ===
    private bool _enRouteToPickup;   // true: 当前是去取货点；false: 去卸货点
    private int _assignedCraneID = -1;

    private List<Vector2> lastGoodPath = null;
    private float lastReverseEndTime = -999f;


    [SerializeField] private TruckCargoVisual cargoVisual;

    [SerializeField] private bool loaded = false;
    [SerializeField] private int loadedContainerID = -1;

    public bool IsLoaded() => loaded;
    public int LoadedContainerID => loadedContainerID;

    public void SetLoaded(bool on, int containerId = -1)
    {
        loaded = on;
        loadedContainerID = on ? containerId : -1;
        if (cargoVisual != null) cargoVisual.SetVisible(on);
    }



    #endregion

    #region === Data Structures ===
    public class LearningData
    {
        public float[] x;      // 特征向量
        public float[] target; // [DeltaAvoid, DeltaExtra]
    }
    #endregion

    #region === Simple Neural Network ===
    private class SimpleNN
    {
        public int inputDim, hiddenSize, outputDim;
        public float[,] W1;
        public float[] b1;
        public float[,] W2;
        public float[] b2;
        public float learningRate;
        public SimpleNN(int inputDim, int hiddenSize, int outputDim, float learningRate)
        {
            this.inputDim = inputDim;
            this.hiddenSize = hiddenSize;
            this.outputDim = outputDim;
            this.learningRate = learningRate;
            W1 = new float[hiddenSize, inputDim];
            b1 = new float[hiddenSize];
            W2 = new float[outputDim, hiddenSize];
            b2 = new float[outputDim];
            InitWeights();
        }
        private void InitWeights()
        {
            System.Random rand = new System.Random();
            for (int i = 0; i < hiddenSize; i++)
            {
                for (int j = 0; j < inputDim; j++)
                    W1[i, j] = (float)(rand.NextDouble() * 0.1 - 0.05);
                b1[i] = 0f;
            }
            for (int i = 0; i < outputDim; i++)
            {
                for (int j = 0; j < hiddenSize; j++)
                    W2[i, j] = (float)(rand.NextDouble() * 0.1 - 0.05);
                b2[i] = 0f;
            }
        }
        public float[] Forward(float[] x)
        {
            float[] hidden = new float[hiddenSize];
            for (int i = 0; i < hiddenSize; i++)
            {
                float sum = 0f;
                for (int j = 0; j < inputDim; j++)
                    sum += W1[i, j] * x[j];
                sum += b1[i];
                hidden[i] = Mathf.Max(0, sum);
            }
            float[] output = new float[outputDim];
            for (int i = 0; i < outputDim; i++)
            {
                float sum = 0f;
                for (int j = 0; j < hiddenSize; j++)
                    sum += W2[i, j] * hidden[j];
                sum += b2[i];
                output[i] = sum;
            }
            return output;
        }
        public void Train(float[] x, float[] target)
        {
            float[] z1 = new float[hiddenSize];
            float[] hidden = new float[hiddenSize];
            for (int i = 0; i < hiddenSize; i++)
            {
                float sum = 0f;
                for (int j = 0; j < inputDim; j++)
                    sum += W1[i, j] * x[j];
                sum += b1[i];
                z1[i] = sum;
                hidden[i] = Mathf.Max(0, sum);
            }
            float[] output = new float[outputDim];
            for (int i = 0; i < outputDim; i++)
            {
                float sum = 0f;
                for (int j = 0; j < hiddenSize; j++)
                    sum += W2[i, j] * hidden[j];
                sum += b2[i];
                output[i] = sum;
            }
            float[] dOut = new float[outputDim];
            for (int i = 0; i < outputDim; i++)
                dOut[i] = 2f * (output[i] - target[i]);
            float[,] dW2 = new float[outputDim, hiddenSize];
            float[] db2 = new float[outputDim];
            for (int i = 0; i < outputDim; i++)
            {
                for (int j = 0; j < hiddenSize; j++)
                    dW2[i, j] = dOut[i] * hidden[j];
                db2[i] = dOut[i];
            }
            float[] dHidden = new float[hiddenSize];
            for (int i = 0; i < hiddenSize; i++)
            {
                float sum = 0f;
                for (int j = 0; j < outputDim; j++)
                    sum += W2[j, i] * dOut[j];
                dHidden[i] = (z1[i] > 0) ? sum : 0f;
            }
            float[,] dW1 = new float[hiddenSize, inputDim];
            float[] db1_ = new float[hiddenSize];
            for (int i = 0; i < hiddenSize; i++)
            {
                for (int j = 0; j < inputDim; j++)
                    dW1[i, j] = dHidden[i] * x[j];
                db1_[i] = dHidden[i];
            }
            for (int i = 0; i < outputDim; i++)
            {
                for (int j = 0; j < hiddenSize; j++)
                    W2[i, j] -= learningRate * dW2[i, j];
                b2[i] -= learningRate * db2[i];
            }
            for (int i = 0; i < hiddenSize; i++)
            {
                for (int j = 0; j < inputDim; j++)
                    W1[i, j] -= learningRate * dW1[i, j];
                b1[i] -= learningRate * db1_[i];
            }
        }
    }
    #endregion



    #region

    void Awake()
    {
        Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);
        Debug.unityLogger.logEnabled = false;

        SetLoaded(false);

        if (string.IsNullOrEmpty(carName))
            carName = gameObject.name;
        if (sensorAngles == null || sensorAngles.Length == 0)
        {
            Debug.LogWarning($"[AutoDrive - {carName}] sensorAngles not set, using default [-60, -30, 0, 30, 60]");
            sensorAngles = new float[] { -60f, -30f, 0f, 30f, 60f };
        }
        int n = sensorAngles.Length;
        sensorHitFront = new bool[n];
        sensorDistFront = new float[n];
        sensorCountFront = new int[n];
        prevSensorDistFront = new float[n];
        sensorHitRear = new bool[n];
        sensorDistRear = new float[n];
        sensorCountRear = new int[n];
        prevSensorDistRear = new float[n];
        for (int i = 0; i < n; i++)
        {
            sensorHitFront[i] = false;
            sensorDistFront[i] = sensorDistance;
            sensorCountFront[i] = 0;
            prevSensorDistFront[i] = sensorDistance;
            sensorHitRear[i] = false;
            sensorDistRear[i] = sensorDistance;
            sensorCountRear[i] = 0;
            prevSensorDistRear[i] = sensorDistance;
        }
        featureDim = n * 6 + 3;
        if (!enableGroupLearning && enableNNLearning)
            nn = new SimpleNN(featureDim, hiddenSize, 2, mlLearningRate);
        if (TruckCommunicationManager.Instance != null)
            TruckCommunicationManager.Instance.RegisterTruck(this);
        
        // === Truck identity must be ready before any arrival events ===
        var idComp = GetComponent<truckIdentifier>();
        _truckID = (idComp != null) ? idComp.truckID : -1;

        if (_truckID < 0)
        {
            Debug.LogError($"[Truck {carName}] truckIdentifier missing or truckID invalid. _truckID={_truckID}");
        }
        else
        {
            Debug.Log($"[Truck {carName}] Local truckID = {_truckID}");
        }

        // Try register to dispatcher (dispatcher may awake later)
        TryRegisterWithCentralDispatcher();
        if (!_registeredToDispatcher)
        {
            _registerRoutine = StartCoroutine(RegisterWhenDispatcherReadyCoroutine());
        }

        // 载入持久化参数（如果存在）
        if (enableNNLearning && enableGroupLearning)
        {
            if (PlayerPrefs.HasKey("avoidWeight"))
                avoidWeight = PlayerPrefs.GetFloat("avoidWeight");
            if (PlayerPrefs.HasKey("extraTurnFactor"))
                extraTurnFactor = PlayerPrefs.GetFloat("extraTurnFactor");
        }

        replanTimer = Random.Range(0f, replanInterval);




    }
    // === 新增：中控调用以清空旧目标并设置新任务 ===

    void Start()
    {
        if (!autoStartStandalone) return;                // 默认不触发，完全不影响原逻辑
        if (standaloneTarget == null)
        {
            Debug.LogWarning("[AutoStart] standaloneTarget 为空，忽略自动启动。");
            return;
        }

        SetOperationMode(OperationMode.Standalone);      // 切到独立模式
        GoToStandalone(
            standaloneTarget.position,
            standaloneSetHeading ? (float?)standaloneDesiredHeadingDeg : null
        );
        Debug.Log("[AutoStart] Standalone 启动完成。");
    }
    private void TryRegisterWithCentralDispatcher()
    {
        if (_registeredToDispatcher) return;
        if (CentralDispatcher.Instance == null) return;

        if (_truckID < 0)
        {
            Debug.LogError($"[Truck {carName}] Cannot register to dispatcher: invalid _truckID={_truckID}");
            return;
        }

        CentralDispatcher.Instance.RegisterTruck(this, _truckID);
        _registeredToDispatcher = true;
    }

    // --- Register to dispatcher when it's ready (Unity coroutine) ---
    private System.Collections.IEnumerator RegisterWhenDispatcherReadyCoroutine()
    {
        // try for ~60 frames
        for (int i = 0; i < 60; i++)
        {
            TryRegisterWithCentralDispatcher();
            if (_registeredToDispatcher)
            {
                _registerRoutine = null;
                yield break;
            }
            yield return null;
        }

        Debug.LogWarning($"[Truck {carName}] CentralDispatcher not found after 60 frames. Truck not registered.");
        _registerRoutine = null;
    }


    public void SetDestination(Vector2 dest)
    {
        destinationQueue.Clear();              // 清空旧命令，仅保留最新
        destinationQueue.Enqueue(dest);
        isDrivingCommand = false;
        TryStartNextCommand();
        Debug.Log($"[Truck {carName}] 收到新目的地指令: {dest}");

    }

    // === 新增：允许在当前任务基础上追加新的目标点 ===
    public void EnqueueDestination(Vector2 dest)
    {
        destinationQueue.Enqueue(dest);
        TryStartNextCommand();
    }

    // === 新增：尝试从队列中取出下一个目标 ===
    private void TryStartNextCommand()
    {
        if (!isDrivingCommand && destinationQueue.Count > 0)
        {
            _hasPreferredHeading = false;
            ResetPath(true);
            destination2D = destinationQueue.Dequeue();
            Debug.Log($"[{carName}] CESHI destination2D = {destination2D}");
            isDrivingCommand = true;
            hasArrived = false;
            arrivedNotified = false;// 重置到达状态
            currentWaypointIndex = 0;            // 重置路径跟踪
            if (_globalPlanFrame == Time.frameCount) return;
            _globalPlanFrame = Time.frameCount;
            // 可选：重新规划网格或路径
            ReplanPath();
        }
    }

    private float replanInterval = 5f; // 每2秒重新规划一次
    private float replanTimer = 2f;
    // ==== Replan 抑抖参数（新增） ====
    [Header("=== Replan Hysteresis ===")]
    [Tooltip("两次重规划的最小时间间隔(秒)")]
    public float minReplanInterval = 1.0f;
    [Tooltip("与现有路径差异(米)超过该值才触发重规划")]
    public float minPathDeltaMeters = 3.0f;
    // 记录上次重规划时刻
    private float lastReplanTime = -999f;
    [Tooltip("点击 Play 后，延迟多少秒卡车才允许开始行驶")]
    public float startDelayAfterPlay = 2f;   // 你之前用的就是 2 秒

    private bool startDelayDone = false;     // 延时是否结束
    private float startDelayTimer = 0f;      // 延时计时器
    private List<Vector2> plannedPath = new List<Vector2>();

    // 粗网格路径（Vector2）

    // 阿克曼可行轨迹（带姿态）
    private List<MyGame.Pose2D> kinematicPath = null;

    // 计算“当前位置到现有折线”的最近距离（用于滞回判定）
    private float DistanceToPolyline(Vector2 p, List<Vector2> poly)
    {
        if (poly == null || poly.Count < 2) return float.MaxValue;
        float best = float.MaxValue;
        for (int i = 0; i < poly.Count - 1; i++)
        {
            Vector2 a = poly[i], b = poly[i + 1];
            Vector2 ab = b - a;
            float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / Mathf.Max(ab.sqrMagnitude, 1e-6f));
            best = Mathf.Min(best, Vector2.Distance(p, a + t * ab));
        }
        return best;
    }

    // 是否该重规划（限频 + 与旧路差异滞回）
    private bool ShouldReplan(Vector2 startPos, List<Vector2> curPath)
    {
        // ==== 放开门槛：遇到这些状态，直接允许重规划 ====
        if (escapeReverseMode) return true;                // 正在倒车避障
        if (reverseDueToProgressFailure) return true;      // 因退步触发倒车
        if (consecutiveIncreasingDistanceFrames >= 3) return true; // 朝目标越走越远

        // 限频
        if (Time.time - lastReplanTime < minReplanInterval) return false;
        if (escapeReverseTimer >= maxReverseDuration * 0.5f) return true;
        if (ineffectiveReverseCounter >= 3) return true;

        if (Time.time - lastReplanTime < minReplanInterval) return false;
        // 与当前路径太接近 → 不重算
        if (curPath != null && curPath.Count > 1)
        {
            float d = DistanceToPolyline(startPos, curPath);
            if (d < minPathDeltaMeters) return false;
        }
        return true;
    }
    private bool TrySnapToNearestWalkable(MyGame.GridMap grid, Vector2Int from, int maxR, out Vector2Int snapped)
    {
        snapped = from;
        if (grid == null) return false;

        int w = grid.width;
        int h = grid.height;

        bool InBounds(Vector2Int g) => g.x >= 0 && g.y >= 0 && g.x < w && g.y < h;

        // 从近到远扩圈搜索
        for (int r = 1; r <= maxR; r++)
        {
            // 只扫“边框”，避免扫满整个正方形（更快）
            for (int dx = -r; dx <= r; dx++)
            {
                int dy1 = r, dy2 = -r;

                Vector2Int g1 = new Vector2Int(from.x + dx, from.y + dy1);
                if (InBounds(g1) && grid.nodes[g1.x, g1.y].walkable) { snapped = g1; return true; }

                Vector2Int g2 = new Vector2Int(from.x + dx, from.y + dy2);
                if (InBounds(g2) && grid.nodes[g2.x, g2.y].walkable) { snapped = g2; return true; }
            }

            for (int dy = -r + 1; dy <= r - 1; dy++)
            {
                int dx1 = r, dx2 = -r;

                Vector2Int g1 = new Vector2Int(from.x + dx1, from.y + dy);
                if (InBounds(g1) && grid.nodes[g1.x, g1.y].walkable) { snapped = g1; return true; }

                Vector2Int g2 = new Vector2Int(from.x + dx2, from.y + dy);
                if (InBounds(g2) && grid.nodes[g2.x, g2.y].walkable) { snapped = g2; return true; }
            }
        }

        return false;
    }

    void FixedUpdate()
    {
        Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);
        Debug.unityLogger.logEnabled = false;

        if (!startDelayDone)
        {
            startDelayTimer += Time.deltaTime;
            if (startDelayTimer < startDelayAfterPlay)
            {
                // 这段时间内强制停车
                StopCar();
                return;
            }
            // 延时结束，以后不再进入这个分支
            startDelayDone = true;
        }
        TryStartNextCommand();

        if (!isDrivingCommand)
            return;

        if (hasArrived && !arrivedNotified)
        {
            ArriveNow();
            StopCar();
            return;
        }

        if (Time.time - lastUpdateTime < updateInterval)
            return;
        lastUpdateTime = Time.time;
        accumulatedTime += updateInterval;

        startupTimer += updateInterval;
        // 如果还在启动缓慢行驶期，且当前不在倒车状态，则保持慢速行驶
        if (startupTimer < startupSlowTime && !escapeReverseMode && !doingGoalSnap)
        {
            Vector2 pos2D = new Vector2(runkoBody.transform.position.x, runkoBody.transform.position.z);
            Vector2 tar = GetPathTarget(pos2D);
            Vector2 fwd2D = new Vector2(CorrectedForward.x, CorrectedForward.z).normalized;
            float ang = Mathf.Clamp(Vector2.SignedAngle(fwd2D, (tar - pos2D).normalized), -maxSteerAngle, maxSteerAngle);
            currentSteeringAngle = SmoothSteeringAngle(currentSteeringAngle, ang);
            // === 插入开始：让车头按“爪子斜率”对齐（只在 finalApproach 阶段微调 currentSteeringAngle） ===
            float steerPH, headingNowPH, deltaPH;
            if (TryGetPreferredFinalApproachSteer(out steerPH, out headingNowPH, out deltaPH))
            {
                // 用“期望朝向”微调你已经算好的 currentSteeringAngle（不推翻，只覆盖为贴靠所需）
                currentSteeringAngle = SmoothSteeringAngle(currentSteeringAngle, steerPH);
                Debug.Log($"[FinalApproachPH] now={headingNowPH:F1}° pref={_preferredHeadingDeg:F1}° delta={deltaPH:F1}° steer={steerPH:F1}°");
            }
            // === 插入结束 ===

            SetFrontAxleAngle(currentSteeringAngle);

            SetAllWheelSpeed(driveSpeedSlow);
            Debug.Log($"[Startup] slow heading ang={ang:F1}°");
            return;
        }
        // 实时输出卡车之间的距离
        LogDistancesToOtherTrucks();
        // === KPI 开关 ===
        Vector2 pos2DCurrent = new Vector2(runkoBody.transform.position.x,
                                           runkoBody.transform.position.z);
        float distToGoalNow = Vector2.Distance(pos2DCurrent, destination2D);

        // 1) 满足条件才“打开”计数：
        //    - 有规划路径
        //    - 不在倒车逃逸、不在回正/对接
        //    - 经过了一段预热时间（避开起步大角度）
        if (!kpiTrackingActive)
        {
            if (plannedPath != null && plannedPath.Count >= 2 &&
                !escapeReverseMode && !doingGoalSnap && !dockingActive &&
                accumulatedTime > kpiWarmupTime)
            {
                kpiTrackingActive = true;
            }
        }

        // 2) 接近终点 / 进入回正或对接时立即停止统计
        if (kpiTrackingActive)
        {
            if (distToGoalNow < kpiStopNearGoalDist ||
                doingGoalSnap || dockingActive || hasArrived)
            {
                kpiTrackingActive = false;
            }
        }

        // 检查是否处于车间冲突状态（若进入冲突状态，则按冲突处理逻辑行驶）
        if (inConflictState)
        {
            if (Time.time >= conflictStateEndTime)
            {
                inConflictState = false;
                Debug.Log($"[Conflict] {carName} conflict state ended, resuming normal drive.");
            }
            else
            {
                kpiConflictStopTime += updateInterval;

                float tYield = Time.time - lastConflictStartTime;
                const float backoffSec = 0.8f;

                // 后方太挤就别倒，直接停
                float myRearMin = sensorDistance;
                for (int i = 0; i < sensorAngles.Length; i++)
                    myRearMin = Mathf.Min(myRearMin, sensorDistRear[i]);

                bool canReverse = myRearMin > 1.5f; // 你可按车长微调

                SetFrontAxleAngle(0f);

                // 计算当前是否仍 head-on（用 lastConflictPartner 现算，不新增字段）
                bool headOnNow = false;
                if (lastConflictPartner != null)
                {
                    Vector2 myPos = new Vector2(runkoBody.transform.position.x, runkoBody.transform.position.z);
                    Vector2 op = new Vector2(lastConflictPartner.runkoBody.transform.position.x, lastConflictPartner.runkoBody.transform.position.z);

                    Vector2 myFwd2 = new Vector2(CorrectedForward.x, CorrectedForward.z).normalized;
                    Vector2 othFwd2 = new Vector2(lastConflictPartner.CorrectedForward.x, lastConflictPartner.CorrectedForward.z).normalized;
                    Vector2 toOther = (op - myPos);
                    if (toOther.sqrMagnitude > 1e-6f) toOther.Normalize();

                    headOnNow = (Vector2.Dot(myFwd2, othFwd2) < -0.6f) && (Vector2.Dot(myFwd2, toOther) > 0.4f);
                }

                SetFrontAxleAngle(0f);

                if (headOnNow)
                {
                    // head-on：冲突态期间持续倒退（倒不动就停）
                    SetAllWheelSpeed(canReverse ? (driveSpeedReverse * 0.5f) : 0f);
                }
                else
                {
                    // 非 head-on：短倒 + 停等
                    if (tYield < backoffSec && canReverse) SetAllWheelSpeed(driveSpeedReverse*0.5f);
                    else SetAllWheelSpeed(0f);
                }


                // 你原本的“拉开距离提前结束”逻辑保留
                if (lastConflictPartner != null)
                {
                    Vector2 myPos = new Vector2(runkoBody.transform.position.x, runkoBody.transform.position.z);
                    Vector2 op = new Vector2(lastConflictPartner.runkoBody.transform.position.x, lastConflictPartner.runkoBody.transform.position.z);
                    float clearDist = headOnNow
                        ? (yieldDistance * 1.2f)
                        : Mathf.Max(minTruckDistance + 1.0f, yieldDistance * 0.6f);
                    if (Vector2.Distance(myPos, op) > clearDist)
                    {
                        inConflictState = false;
                        replanTimer = replanInterval; // 退出后立刻触发一次重规划，避免又撞回同一段
                        Debug.Log($"[Conflict] {carName} opened gap, exit conflict early.");
                    }
                }

                return;

            }
        }
        totalSimulationTime += updateInterval;
        // 定时重新规划路径
        replanTimer += updateInterval;
        if (!doingGoalSnap && !dockingActive && replanTimer >= replanInterval)
        {
            Vector2 startPos2D = new Vector2(transform.position.x, transform.position.z);

            // 仅当“到达重算时间点”且“满足限频+滞回”才真的重规划
            if (replanTimer >= replanInterval)
            {
                if (ShouldReplan(startPos2D, plannedPath))
                {
                    lastReplanTime = Time.time;
                    if (_globalPlanFrame == Time.frameCount) return;
                    _globalPlanFrame = Time.frameCount;
                    ReplanPath();                 // 真正重算
                }
                else if (lastGoodPath != null && lastGoodPath.Count > 0)
                {
                    // 不满足条件：沿用旧路，避免一帧反复牵引
                    plannedPath = new List<Vector2>(lastGoodPath);
                }
                replanTimer = 0f;
            }
            replanTimer = 0f;
        }




        HandleDrivingLogic();
    }
    private void ReplanPath()
    {
        // 记录当前位置
        Vector2 pos = new Vector2(runkoBody.transform.position.x, runkoBody.transform.position.z);

        // 重新生成路径
        CreateGrid();

        // 如果有新路径，则把索引跳到“离车最近”的点（而不是强制回 0）
        if (plannedPath != null && plannedPath.Count > 0)
        {
            float best = float.MaxValue;
            int bestIdx = 0;
            for (int i = 0; i < plannedPath.Count; i++)
            {
                float d = Vector2.Distance(pos, plannedPath[i]);
                if (d < best) { best = d; bestIdx = i; }
            }
            currentWaypointIndex = bestIdx;
        }
    }
    private void CreateGrid()
    {
        // ---- 新增：创建网格地图并进行障碍检测与路径规划 ----
        int gridWidth = 200;   // 从 -200 到 200，宽度400
        int gridHeight = 150;  // 同样，垂直方向400个单元
        float cellSize = 2.5f;

        // 设置原点为 (-200, -200)
        Vector2 gridOrigin = new Vector2(originXmap, originZmap);
        grid = new MyGame.GridMap(gridWidth, gridHeight, cellSize, gridOrigin);
        if (map2Dplane)
        {
            // 根据高度检测障碍物，假设平面高度为 -39，如果检测高度高于 -39 + tolerance 则认为不可通行
            float baseHeight = 21.50f;
            float obstacleTolerance = 0.5f;
            grid.UpdateWalkableStatusByHeight(baseHeight, obstacleTolerance);
        }
        else
        {
            // 基于“本地地面高度”的障碍判定
            // === 替换你原来固定 -39 的判障调用 ===
            var provider = FindObjectOfType<TerrainHeightProvider>();
            if (provider == null)
            {
                Debug.LogError("cannot find TerrainHeightProvider");
                return;
            }

            float rayStartY = 120f;         // 射线从较高处向下
            float rayLen = 300f;         // 够长，能打到最低处
            float tolerance = 0.5f;         // 你原来的容差

            // 你不打算建 obstacle 层，就用 Everything；如果想排除 Ignore Raycast：~LayerMask.GetMask("Ignore Raycast")
            LayerMask topMask = ~0;

            grid.UpdateWalkableUsingProvider(provider, rayStartY, rayLen, topMask, tolerance);
        }




        Vector2 startPos = new Vector2(runkoBody.transform.position.x, runkoBody.transform.position.z);
        Vector2Int startGrid = grid.WorldToGrid(startPos);

        Vector2Int goalGrid = grid.WorldToGrid(destination2D);

        Debug.Log($"[{carName}] StartGrid = {startGrid}, GoalGrid = {goalGrid}");

        // Also check if they’re in range:
        bool startInBounds = (startGrid.x >= 0 && startGrid.x < grid.width && startGrid.y >= 0 && startGrid.y < grid.height);
        bool goalInBounds = (goalGrid.x >= 0 && goalGrid.x < grid.width && goalGrid.y >= 0 && goalGrid.y < grid.height);
        Debug.Log($"[{carName}] startInBounds={startInBounds}, goalInBounds={goalInBounds}");

        // If in bounds, check walkable:
        if (startInBounds && goalInBounds)
        {
            bool startWalkable = grid.nodes[startGrid.x, startGrid.y].walkable;
            bool goalWalkable = grid.nodes[goalGrid.x, goalGrid.y].walkable;
            Debug.Log($"[{carName}] startWalkable={startWalkable}, goalWalkable={goalWalkable}");
            // --- Snap start cell if start is not walkable (simple escape) ---



        }

        // 从车辆的 transform.forward 计算初始朝向（转为角度）
        float startHeading = Mathf.Atan2(runkoBody.transform.forward.z, runkoBody.transform.forward.x) * Mathf.Rad2Deg;



        // rigid.cs → CreateGrid() 里调用 Planner 之前
        Vector2 startHead2D = new Vector2(CorrectedForward.x, CorrectedForward.z).normalized;
        if (escapeReverseMode || reverseDueToProgressFailure)
            startHead2D = -startHead2D;
        Vector2 toGoal2D = (destination2D - startPos).normalized;
        float ang = Vector2.Angle(startHead2D, toGoal2D); // 0..180

        // 估计前方直线可走格数（freeF），你现在是用 path 长度 count 粗估
        float freeF = ProbeForwardFreeDist(startPos, startHead2D, grid, 15f);


        // 新的 headBias：角度小 & 前方空旷 → 允许 8~12m 起步直线
        float headBias = 0f;
        if (ang <= 45f && freeF >= 3) headBias = 10f;
        if (ang <= 20f && freeF >= 5) headBias = 15f;

        // 有旧路径时稍微衰减，避免频繁“拉回刚起步那条线”
        if (lastGoodPath != null) headBias *= 0.5f;

        // 角度太大就不要强行直行
        if (ang >= 80f) headBias = 0f;
        string tag = $"Truck{_truckID}";  // 或 carName / 你自己的编号字段

        // 传给规划器
        //var reservedPaths = TruckCommunicationManager.Instance.BuildReservedPaths(this);
        var reservedPaths = (List<List<Vector2>>)null;
        float extraCorridorMargin = 0.005f; // metres; tune as needed
        var newPath = MyGame.ImprovedPathPlanner.PlanPathWithHeading(
            startPos, destination2D, grid, 6f, 0.75f, startHead2D, headBias,false, reservedPaths,extraCorridorMargin,false ,4,tag
        );

        if (newPath != null && newPath.Count >= 2)
        {
            // === 新增：首段朝向与当前行驶状态的兼容性审查 ===
            const float angleTol = 45f;          // 平行容差（原来是 25）
            const float midLo = 35f, midHi = 145f; // 禁止的“中间角区间”
            bool recentlyEscaped = (Time.time - lastReverseEndTime) < 3f;  // 倒车结束后 3 秒内

            Vector2 startHeadUsed = (escapeReverseMode || reverseDueToProgressFailure)
                                    ? -new Vector2(CorrectedForward.x, CorrectedForward.z).normalized
                                    : new Vector2(CorrectedForward.x, CorrectedForward.z).normalized;

            Vector2 seg0 = (newPath[1] - newPath[0]).normalized;
            float ang0 = Mathf.Abs(Vector2.SignedAngle(startHeadUsed, seg0));

            bool nearParallel = (ang0 <= angleTol) || (ang0 >= 180f - angleTol);
            bool midAngleBad = (ang0 >= midLo && ang0 <= midHi);
            bool clearlyStuck = (consecutiveIncreasingDistanceFrames >= 6)
                                 || (escapeReverseTimer >= maxReverseDuration * 0.5f)
                                 || (ineffectiveReverseCounter >= 3);
            bool skipRejectBecauseTargetIsSide = (ang > 60f && ang < 120f);

            // === Soft Reject: 没有 fallback 时不要 return，避免“本次规划直接没路” ===
            bool rejectByAngle =
                !skipRejectBecauseTargetIsSide &&
                ((!recentlyEscaped && (!clearlyStuck && midAngleBad)) || (clearlyStuck && !nearParallel));

            if (rejectByAngle)
            {
                Debug.LogWarning($"[{carName}] Reject path by angle: ang0={ang0:F1}°, stuck={clearlyStuck}");

                if (lastGoodPath != null && lastGoodPath.Count > 1)
                {
                    // 用旧路代替 newPath（推荐：让后面的 Resample/Smooth/Kinematic 仍然统一处理）
                    newPath = new List<Vector2>(lastGoodPath);
                    Debug.LogWarning($"[{carName}] Use lastGoodPath as fallback (soft reject).");
                }
                else
                {
                    // 关键：没有 lastGoodPath 时，别 return，继续用 newPath 走完整流程
                    Debug.LogWarning($"[{carName}] No lastGoodPath. Soft-accept newPath to avoid empty path.");
                }
            }


            //  直接对 newPath 做重采样和平滑，然后赋值给 plannedPath
            // 1) 先估计长度，决定“希望的采样间距”
            float L0 = PolylineLength(newPath);

            // 目标点数 -> 间距 ≈ 总长/目标点数
            float adaptiveStep = (targetPathPointCount > 0) ? (L0 / targetPathPointCount) : resampleStep;
            adaptiveStep = Mathf.Clamp(adaptiveStep, minSampleStep, maxSampleStep);

            // 不要比你 inspector 里的 resampleStep 更密（更密只会更卡）
            float stepUsed = Mathf.Max(resampleStep, adaptiveStep);

            // 2) 用 stepUsed 重采样 + 平滑
            newPath = ResampleByStep(newPath, stepUsed);
            newPath = ChaikinSmooth(newPath, smoothIterations, 0.6f);

            // 3) 生成阿克曼可行轨迹：arcStep 用同一个 stepUsed（关键！）
            float maxSteerRad = maxSteerAngle * Mathf.Deg2Rad;
            float minTurnRadius = wheelBase / Mathf.Tan(maxSteerRad);

            float arcStep = stepUsed;

            var kin = MyGame.ImprovedPathPlanner.GenerateKinematicPath(
                          newPath,
                          minTurnRadius,
                          arcStep,
                          50f,
                          24,
                          hardMaxPathPointCount
                      );


            if (kin != null && kin.Count > 1)
            {
                kinematicPath = kin;

                // 用 kinematicPath 的 pos 列表作为最终 plannedPath（画蓝线、跟踪都用它）
                plannedPath = new List<Vector2>(kinematicPath.Count);
                foreach (var pose in kinematicPath)
                    plannedPath.Add(pose.pos);

               // lastGoodPath = new List<Vector2>(plannedPath);
                Debug.Log($"[{carName}] Kinematic path planned: {plannedPath.Count} points, Rmin={minTurnRadius:F1}m");
            }
            else
            {
                // 退化：还是用几何平滑后的 newPath
                plannedPath = newPath;
               // lastGoodPath = new List<Vector2>(newPath);
                Debug.LogWarning($"[{carName}] GenerateKinematicPath failed, fall back to geometric path.");
            }
            /*plannedPath = newPath;
            lastGoodPath = new List<Vector2>(newPath); */
        }
        else if (lastGoodPath != null && lastGoodPath.Count > 0)
        {
            plannedPath = new List<Vector2>(lastGoodPath);
            Debug.LogWarning($"[{carName}] Replan failed, fallback to last path ({plannedPath.Count} pts).");
        }
        else
        {
            plannedPath = new List<Vector2>(); // 
            Debug.LogError($"[{carName}] Replan failed and no fallback path.");
        }
        if (plannedPath != null && plannedPath.Count > 0)
        {
            float endDelta = Vector2.Distance(plannedPath[plannedPath.Count - 1], destination2D);

            // 认为：末端离目标太远 = ESCAPE/临时路径
            if (endDelta > 6f)
            {
                _navGoalValid = false; // 保持以 destination2D 作为“真正终点”
                Debug.LogWarning($"[{carName}] ESCAPE-like path: endΔ={endDelta:F1}m, keep destination2D as goal (do NOT snap navGoal).");

                // 可选：让它更快重规划（脱困走几步就再算）
                replanTimer = replanInterval;
            }
            else
            {
                _navGoal2D = plannedPath[plannedPath.Count - 1];
                _navGoalValid = true;

                float snapDist = Vector2.Distance(_navGoal2D, destination2D);
                if (snapDist > 0.5f)
                    Debug.LogWarning($"[{carName}] Nav goal snapped: dest={destination2D} -> navGoal={_navGoal2D}, Δ={snapDist:F2}m");

                if (snapDist > 0.5f && snapDist < 6f)
                {
                    plannedPath.Add(destination2D);
                    _navGoal2D = destination2D;
                    Debug.Log($"[{carName}] Append true destination after snap: dest={destination2D}");
                }
            }
        }
        else
        {
            _navGoalValid = false;
        }


        // 在 CreateGrid() 的末尾（所有 plannedPath 分支之后）统一同步给通信管理器
        if (plannedPath != null && plannedPath.Count > 1)
        {
            float endDelta = Vector2.Distance(plannedPath[plannedPath.Count - 1], destination2D);
            if (endDelta <= 6f)
                lastGoodPath = new List<Vector2>(plannedPath);
            // 拷贝一份，避免外面意外修改内部列表
            _currentPlannedPath2D = new List<Vector2>(plannedPath);
        }
        else
        {
            _currentPlannedPath2D = null;
        }

    }
    private static float PolylineLength(List<Vector2> pts)
    {
        if (pts == null || pts.Count < 2) return 0f;
        float sum = 0f;
        for (int i = 1; i < pts.Count; i++)
            sum += Vector2.Distance(pts[i - 1], pts[i]);
        return sum;
    }

    private float ProbeForwardFreeDist(Vector2 startWorld, Vector2 head2D, GridMap grid, float maxMeters = 15f)
    {
        Vector2 u = (head2D.sqrMagnitude > 1e-6f) ? head2D.normalized : new Vector2(1, 0);
        float step = Mathf.Max(grid.cellSize, 0.5f);
        float walked = 0f;

        while (walked < maxMeters)
        {
            walked += step;
            Vector2 p = startWorld + u * walked;
            Vector2Int g = grid.WorldToGrid(p);
            if (g.x < 0 || g.y < 0 || g.x >= grid.width || g.y >= grid.height) break;
            if (!grid.nodes[g.x, g.y].walkable) break;
        }
        return walked;
    }

    /// <summary>
    /// 输出与其他卡车的距离，用于调试
    /// </summary>
    private void LogDistancesToOtherTrucks()
    {
        if (TruckCommunicationManager.Instance == null) return;
        Vector3 myPos = (runkoBody != null) ? runkoBody.transform.position : transform.position;
        foreach (var other in TruckCommunicationManager.Instance.trucks)
        {
            if (other == this) continue;
            Vector3 otherPos = (other.runkoBody != null) ? other.runkoBody.transform.position : other.transform.position;
            float dist = Vector3.Distance(myPos, otherPos);
            Debug.Log($"[TruckDist] {carName} => {other.carName} = {dist:F2}m");
        }
    }
    // 清空当前规划与状态；clearFallback=true 时连同 lastGoodPath 一并清空
    private void ResetPath(bool clearFallback = false)
    {
        if (plannedPath != null) plannedPath.Clear();
        currentWaypointIndex = 0;
        if (clearFallback) lastGoodPath = null;
        _currentPlannedPath2D = null;
        _navGoalValid = false;
        // 同步重置与路径有关的状态（防止把旧状态带到下个任务）
        escapeReverseMode = false;
        reverseDueToProgressFailure = false;
        reverseafterfinalapproach = false;
        consecutiveIncreasingDistanceFrames = 0;
        ineffectiveReverseCounter = 0;
        previousReverseDistance = -1f;
        lastFinalApproachDist = 0f;

        // 让下一次立刻重规划
        replanTimer = (_truckID * 0.37f) % replanInterval;  // 或 Random.Range(0f, replanInterval)
        plannedReversePrefixActive = false;



    }
    // === 到点后的“原地小范围摆头回正”参数 ===
    [Header("=== Goal Snap (in-place heading align) ===")]
    public bool enableGoalHeadingSnap = true;         // 开关：到点后是否做摆头回正
    [Tooltip("回正时最大方向盘角(度)，小范围即可")]
    public float goalSnapMaxSteer = 38f;
    [Tooltip("回正时车轮慢速(rad/s)，越小越不挪车身")]
    public float goalSnapSpeed = 5.6f;
    [Tooltip("回正死区(度)，小于此角度视为已对正")]
    public float goalSnapDeadband = 20f;
    [Tooltip("回正最长持续时间(秒)，超时就放弃")]
    public float goalSnapTimeout = 20.0f;
    [Tooltip("回正时允许的最大外移(米)，超过就停止回正")]
    public float goalSnapMaxDrift = 0.8f;

    private bool doingGoalSnap = false;
    private float goalSnapTimer = 0f;
    private float goalSnapLastDist = float.MaxValue;

    // === 摆头脉冲（前进/倒车） ===
    [Tooltip("回正阶段：前进脉冲时长(秒)")]
    public float goalSnapPulseForward = 0.8f;
    [Tooltip("回正阶段：倒车脉冲时长(秒)")]
    public float goalSnapPulseReverse = 0.8f;
    [Tooltip("回正阶段：倒车轮速(rad/s，负值)")]
    public float goalSnapReverseSpeed = -2.4f;   // 与 goalSnapSpeed 同量级的负数
    [Header("=== Docking to Crane Markers ===")]
    public bool enableDockingNudge = true;   // 开回正后“锚点直线微挪”
    public string pickupDockNodeName = "pickup011"; // A起重机上的锚点
    public string dropDockNodeName = "drop011";   // B起重机上的锚点
    public string trailerCubeName = "cube";      // 挂车中心在本车层级中的名字（不区分大小写）
    public string containerLeftRef = "leftrefcon";
    public string containerRightRef = "rightrefcon";
    public float dockingPulse = 0.7f;   // 单次微挪时长（秒）
    public float dockingMaxTime = 6f;     // 总时长上限（秒）
    public float dockingSpeedFwd = 2.2f;   // 前进速度（rad/s）
    public float dockingSpeedRev = -2.0f;  // 倒车速度（rad/s）
    private Transform _rearRayRefCached;
    private bool _rearRayRefSearched;
    // 运行态
    private bool dockingActive = false;
    private float dockingTimer = 0f;
    private float dockingPhaseTimer = 0f;
    private bool dockingForward = true;   // 当前相位是前进还是倒车
    private Vector2 dockingTarget2D;       // 锚点世界坐标（XZ）


    // 内部相位状态
    private bool goalSnapPhaseForward = true;
    private float goalSnapPhaseTimer = 0f;

    // 锚点：进入回正时与终点的距离，用于限制外移
    private float goalSnapAnchorDist = 0f;

    // === 新增：回正时的“锁定朝向”和“连续帧计数” ===
    private bool goalSnapHasHeading = false;
    private float goalSnapHeadingDeg = 0f;
    private int goalSnapAlignedCount = 0;
    private float goalSnapPrevErr = 0f;  // 上一帧角误差
    private int goalSnapSteerSign = +1; // 前进相位下“正误差→正打角”的映射（自适应翻转）

    [Tooltip("爪子为原点，目标与车(或箱)中心的夹角阈值（度），小于此认为共线")]
    public float dockingCollinearAngleTolDeg = 3f;
    [Tooltip("连续多少帧满足夹角阈值才判定完成")]
    public int dockingCollinearStableFrames = 2;
    private int dockingCollinearCount = 0;   // 运行态计数

    private bool trailerAlignAvoiding = false;
    private float trailerAlignAvoidUntil = 0f;

    private bool DoGoalHeadingSnapStep(Vector2 pos2DCurrent)
    {

        if (!enableGoalHeadingSnap) return false;
        // —— 若已进入“直线微挪”阶段：只做直线前/倒车逼近，不打方向 —— //
        // === 锚点 Docking 阶段：不打方向，只做前/倒车脉冲 ===
        if (dockingActive)
        {
            SetFrontAxleAngle(0f);


            /* 1) 脉冲起点：用角度规则决定 FWD / REV */
            if (dockingPhaseTimer <= 0f)
            {
                if (!TryGetGripperCenter2D(out var O)) { SetAllWheelSpeed(0f); dockingActive = false; doingGoalSnap = false; goalSnapHasHeading = false; dockingCollinearCount = 0; return false; }

                Vector2 vT = dockingTarget2D - O; if (vT.sqrMagnitude < 1e-6f) vT = new Vector2(1, 0);
                Vector2 vC = GetFocusPoint2D() - O;   // 拖车/箱体中心
                Vector2 vH = GetTruckHead2D() - O;    // 车头点

                float thetaC = -Vector2.SignedAngle(vT, vC);  // 顺时针为正
                float thetaH = -Vector2.SignedAngle(vT, vH);

                bool sameSign = (thetaC * thetaH) >= 0f;      // 同号（含0）
                dockingForward = sameSign ? (Mathf.Abs(thetaC) > Mathf.Abs(thetaH)) : true;

                if ((Time.frameCount & 7) == 0)
                    Debug.Log($"[GoalDock-AngChoose] θC={thetaC:F1}°, θH={thetaH:F1}° -> {(dockingForward ? "FWD" : "REV")}");

                dockingPhaseTimer = dockingPulse;
            }
            dockingPhaseTimer -= updateInterval;

            /* 2) 角度判停：只看 |θC| 连续达标或超时 */
            if (!TryGetGripperCenter2D(out var O2)) { SetAllWheelSpeed(0f); dockingActive = false; doingGoalSnap = false; goalSnapHasHeading = false; dockingCollinearCount = 0; return false; }

            Vector2 vT2 = dockingTarget2D - O2;
            Vector2 vC2 = GetFocusPoint2D() - O2;
            float thetaC2 = -Vector2.SignedAngle(vT2, vC2);
            float angAbs = Mathf.Abs(thetaC2);

            if (angAbs <= dockingCollinearAngleTolDeg) dockingCollinearCount++;
            else dockingCollinearCount = 0;

            if ((Time.frameCount & 7) == 0)
                Debug.Log($"[GoalDock-Ang {carName} ] |θC|={angAbs:F2}° (tol={dockingCollinearAngleTolDeg}°) cnt={dockingCollinearCount}/{dockingCollinearStableFrames}");

            dockingTimer += updateInterval;
            if (dockingCollinearCount >= dockingCollinearStableFrames || dockingTimer >= dockingMaxTime)
            {
                SetAllWheelSpeed(0f);
                SetFrontAxleAngle(0f);
                dockingActive = false;
                doingGoalSnap = false;
                goalSnapHasHeading = false;
                dockingCollinearCount = 0;
                Debug.Log(dockingTimer >= dockingMaxTime ? $"[GoalDock {carName} ] stop by TIMEOUT." : $"[GoalDock {carName}] stop by ANGLE.");
                return false;
            }

            SetFrontAxleAngle(0f);


            /* 3) 下发一次直线速度 + 短路返回 */
            SetAllWheelSpeed(dockingForward ? dockingSpeedFwd : dockingSpeedRev);
            return true;


        }
        // —— 启动：锚点=进入回正那一刻的到终点距离；脉冲相位复位 —— //
        if (!doingGoalSnap)
        {
            doingGoalSnap = true;
            goalSnapTimer = 0f;
            goalSnapLastDist = Vector2.Distance(pos2DCurrent, destination2D); // 锚点
            goalSnapPhaseForward = true;
            goalSnapPhaseTimer = goalSnapPulseForward;
            goalSnapHasHeading = false;       // 本次锁定
            goalSnapPrevErr = 0f;
            goalSnapSteerSign = +1;          // 先假设“正误差→正打角”
                                             // 新增：一进入回正就彻底停用路径
            ResetPath(true);        // 清 plannedPath/currentWaypointIndex/lastGoodPath
            replanTimer = 0f;       // 防止立即触发一次 ReplanPath
        }

        // —— 期望朝向：锁一次爪子/箱体斜率（拿不到再用当前→终点） —— //
        // —— 期望朝向：按模式分流锁一次 —— //
        if (!goalSnapHasHeading)
        {
            float hd;
            if (operationMode == OperationMode.CraneIntegrated)
            {
                // 维持你原有的集成逻辑
                int craneId = -1;
                if (_enRouteToPickup) craneId = _assignedCraneID;
                else if (CentralDispatcher.Instance != null &&
                         CentralDispatcher.Instance.TryGetMappedCraneForTruck(_truckID, out var mapped)) craneId = mapped;

                if (craneId != -1 && TryComputeCraneGripperHeading(craneId, out hd))
                {
                    goalSnapHeadingDeg = hd;
                }
                else
                {
                    Vector2 fb = (destination2D - pos2DCurrent).normalized;
                    goalSnapHeadingDeg = Mathf.Atan2(fb.y, fb.x) * Mathf.Rad2Deg;
                }
            }
            else // Standalone：不依赖任何起重机
            {
                if (standaloneDesiredHeadingDegOpt.HasValue)
                    hd = standaloneDesiredHeadingDegOpt.Value;
                else
                {
                    Vector2 fb = (destination2D - pos2DCurrent).normalized;
                    hd = Mathf.Atan2(fb.y, fb.x) * Mathf.Rad2Deg;
                }

                // 与当前车头“选最近的平行方向”
                Vector2 fwd2D = new Vector2(CorrectedForward.x, CorrectedForward.z).normalized;
                float now = Mathf.Atan2(fwd2D.y, fwd2D.x) * Mathf.Rad2Deg;
                float a = Mathf.Abs(Mathf.DeltaAngle(now, hd));
                float b = Mathf.Abs(Mathf.DeltaAngle(now, hd + 180f));
                if (b < a) hd += 180f;

                goalSnapHeadingDeg = hd;
            }

            goalSnapHasHeading = true;
            Debug.Log($"[GoalSnap] lock={goalSnapHeadingDeg:F1}° src={(operationMode == OperationMode.CraneIntegrated ? "CRANE" : "STANDALONE")}");
        }

        // —— 当前角/误差 —— //
        Vector2 fwd = new Vector2(CorrectedForward.x, CorrectedForward.z).normalized;
        float headNow = Mathf.Atan2(fwd.y, fwd.x) * Mathf.Rad2Deg;
        float err = Mathf.DeltaAngle(headNow, goalSnapHeadingDeg); // (-180,180)
        goalSnapTimer += updateInterval;

        Debug.Log($"[GoalSnap] headNow={headNow:F1}°, lock={goalSnapHeadingDeg:F1}°, err={err:F1}°, t={goalSnapTimer:F1}s (snap)");
        // === 就地避障切换（GoalSnap 也要遵守安全距离）===
        // 目标：避免“前方有障碍时一帧FWD一帧REV”的抖动
        // 规则：
        // 1) 两侧都近 -> 刹停等待（不前不后，避免反复撞）
        // 2) 前进相位且前方过近 -> 强制切倒车，并锁定一小段时间
        // 3) 倒车相位且后方过近 -> 强制切前进（避免后顶）
        // 4) 使用 enter/exit 滞回（exit > enter），避免刚刚离开阈值又反复触发

        PerformSensorDetectionFront();
        PerformSensorDetectionRear();

        // 进入阈值：复用你已有 reverseEnterForward
        float enter = reverseEnterForward;
        // 退出阈值：比 enter 大一点（滞回），防止抖动
        float exit = reverseEnterForward + 0.60f;   // 你可调：0.4~1.0m

        float nearFwd = MinFrontDistSector(0f, sectorForwardHalfAngle);
        float nearRear = MinRearDistSector(0f, sectorForwardHalfAngle);

        // (0) 两边都太近：直接刹停等待（GoalSnap仍保持中）
        if (nearFwd < enter && nearRear < enter)
        {
            SetFrontAxleAngle(0f);
            SetAllWheelSpeed(0f);

            if ((Time.frameCount & 7) == 0)
                Debug.Log($"[GoalSnap-HOLD] blocked both sides: fwd={nearFwd:F2}, rear={nearRear:F2}, enter={enter:F2}");
            return true;
        }

        // (1) 当前前进相位且前方太近：强制切倒车，并锁定一段时间
        if (goalSnapPhaseForward && nearFwd < enter)
        {
            // 可选：如果你有 reverseCooldownUntil，就用它防止瞬间反复切
            if (Time.time < reverseCooldownUntil)
            {
                // 冷却期内就别切相位了，先刹停一帧
                SetFrontAxleAngle(0f);
                SetAllWheelSpeed(0f);
                return true;
            }

            goalSnapPhaseForward = false;
            goalSnapPhaseTimer = Mathf.Max(goalSnapPhaseTimer, goalSnapPulseReverse);

            SetFrontAxleAngle(0f);
            SetAllWheelSpeed(goalSnapReverseSpeed);

            // 给一个短冷却，避免下一帧又被其它逻辑拉回前进
            reverseCooldownUntil = Time.time + 0.25f;

            Debug.Log($"[GoalSnap-ForceREV] fwd={nearFwd:F2} < {enter:F2} -> REV (lock {goalSnapPhaseTimer:F2}s)");
            return true;
        }

        // (2) 当前倒车相位且后方太近：强制切前进（避免继续后顶）
        if (!goalSnapPhaseForward && nearRear < enter)
        {
            goalSnapPhaseForward = true;
            goalSnapPhaseTimer = Mathf.Max(goalSnapPhaseTimer, goalSnapPulseForward);

            SetFrontAxleAngle(0f);
            SetAllWheelSpeed(goalSnapSpeed);

            Debug.Log($"[GoalSnap-ForceFWD] rear={nearRear:F2} < {enter:F2} -> FWD (lock {goalSnapPhaseTimer:F2}s)");
            return true;
        }

    
        // —— 结束：进死区 或 超时 —— //
        float distNow = Vector2.Distance(pos2DCurrent, destination2D);

        // 连续对正计数：只有“稳定进入死区”才算对正成功
        if (Mathf.Abs(err) <= goalSnapDeadband || Mathf.Abs(err) >= (180f - goalSnapDeadband)) goalSnapAlignedCount++;
        else goalSnapAlignedCount = 0;

        bool timeout = goalSnapTimer >= goalSnapTimeout;
        bool alignedStable = goalSnapAlignedCount >= 3;   // 至少 3 帧在死区内

        if (alignedStable || timeout)
        {
            



            // === 拉直拖车：回正完成但铰接角不为0 → 先小角度前进把角度拉直 ===
            if (alignedStable && TryGetTrailerForward2D(out var tf2D))
            {
                Vector2 truckFwd2D = new Vector2(CorrectedForward.x, CorrectedForward.z).normalized;

                // 拖车朝向相对卡车朝向的“签名夹角”（-180,180）
                float artErr = Vector2.SignedAngle(truckFwd2D, tf2D);
                float artAbs = Mathf.Abs(artErr);

                // 阈值直接复用“Docking 三点共线判据”的角容差，避免新增参数
                float trailerTolDeg = Mathf.Max(dockingCollinearAngleTolDeg, 2.0f); // TrailerAlign 至少允许 2°
                if (artAbs > trailerTolDeg)
                {
                    // 只做“轻微前进 + 小角度转向”，把铰接角拉回 0 左右
                    // 经验法：朝“铰接角的同号方向”轻打角，前进一小步会自然拉直
                    float steerForStraighten = Mathf.Clamp(artErr, -goalSnapMaxSteer * 0.6f, goalSnapMaxSteer * 0.6f);
                    currentSteeringAngle = SmoothSteeringAngle(currentSteeringAngle, steerForStraighten);
                    SetFrontAxleAngle(currentSteeringAngle);

                    // ===== TrailerAlign 专用：前方障碍滞回 + 倒车锁定，避免一帧FWD一帧REV =====
                    float taEnter = reverseEnterForward;
                    float taExit = reverseEnterForward + 0.60f;   // 滞回：可调 0.4~1.0m

                    float taFwdClear = MinFrontDistSector(0f, sectorForwardHalfAngle);

                    // 1) 进入避障：前方太近 -> 进入“避障倒车”状态，并至少持续一小段时间
                    if (taFwdClear < taEnter)
                    {
                        trailerAlignAvoiding = true;
                        trailerAlignAvoidUntil = Mathf.Max(trailerAlignAvoidUntil, Time.time + 0.35f); // 倒车至少0.35s
                    }

                    // 2) 若在避障状态：未到最短倒车时间 或 前方仍未到 exit -> 继续倒车（不再尝试前进拉直）
                    if (trailerAlignAvoiding)
                    {
                        if (Time.time < trailerAlignAvoidUntil || taFwdClear < taExit)
                        {
                            SetFrontAxleAngle(0f);
                            SetAllWheelSpeed(goalSnapReverseSpeed);

                            if ((Time.frameCount & 7) == 0)
                                Debug.Log($"[TrailerAlign-Avoid] fwd={taFwdClear:F2} (<exit {taExit:F2}) -> keep REV");

                            return true;
                        }

                        // 前方已“退出阈值”，结束避障，允许恢复前进拉直
                        trailerAlignAvoiding = false;
                    }

                    // 3) 前方够开阔：执行“前进+小角度”拉直
                    float taSteerForStraighten = Mathf.Clamp(artErr, -goalSnapMaxSteer * 0.6f, goalSnapMaxSteer * 0.6f);
                    currentSteeringAngle = SmoothSteeringAngle(currentSteeringAngle, taSteerForStraighten);
                    SetFrontAxleAngle(currentSteeringAngle);

                    SetAllWheelSpeed(goalSnapSpeed);

                    if ((Time.frameCount & 7) == 0)
                        Debug.Log($"[TrailerAlign] artErr={artErr:F1}°, steer={taSteerForStraighten:F1}°, fwdClear={taFwdClear:F2} -> straighten");

                    return true;


                }
            }



            // ① 清掉残余路径锚点，避免对后续微挪的干扰
            if (plannedPath != null && currentWaypointIndex < plannedPath.Count)
            {
                ResetPath(true);
                Debug.Log("[GoalSnap] cleared remaining path anchors.");
            }

            // ② 对齐完成 → 进入“直线微挪”阶段（不打方向，仅前/倒车）
            bool hasDock = TryResolveDockTarget2D(out dockingTarget2D);

            if (IsCraneIntegrated && enableDockingNudge && hasDock)
            {
                dockingActive = true;
                dockingTimer = 0f;
                dockingPhaseTimer = 0f;

                doingGoalSnap = false;
                goalSnapHasHeading = false;
                SetFrontAxleAngle(0f);
                Debug.Log($"[GoalSnap] heading aligned → GoalDock start @ {dockingTarget2D}");
                return true;
            }

            // 关键：把“不进 docking 的原因”打印出来
            if ((Time.frameCount & 7) == 0)
            {
                Debug.LogWarning(
                    $"[GoalSnap] Dock NOT started: IsCraneIntegrated={IsCraneIntegrated}, " +
                    $"enableDockingNudge={enableDockingNudge}, hasDockTarget={hasDock}, " +
                    $"enRoutePickup={_enRouteToPickup}, truckID={_truckID}"
                );
            }


            // ③ 没开微挪则直接结束回正
            SetAllWheelSpeed(0f);
            SetFrontAxleAngle(0f);
            doingGoalSnap = false;
            goalSnapHasHeading = false;
            Debug.Log($"[GoalSnap] finish: err={err:F1}°, t={goalSnapTimer:F1}s, dist={distNow:F2}m");
            return false;
        }


        // —— 偏移过锚点窗口：强制把当前相位设成“朝终点靠近”的方向 —— //
        float drift = distNow - goalSnapLastDist;

        // 只有在前后都不紧张时，才允许 drift 强制改相位；否则容易造成 FWD/REV 反复
        if (Mathf.Abs(drift) > goalSnapMaxDrift * 0.9f &&
            MinFrontDistSector(0f, sectorForwardHalfAngle) > (reverseEnterForward + 0.60f) &&
            MinRearDistSector(0f, sectorForwardHalfAngle) > (reverseEnterForward + 0.60f))
        {
            goalSnapPhaseForward = (drift < 0f);
            goalSnapPhaseTimer = goalSnapPhaseForward ? goalSnapPulseForward : goalSnapPulseReverse;
        }

        // === GoalSnap：就地避障相位切换（无新变量） ===
        PerformSensorDetectionFront();
        PerformSensorDetectionRear();



        // 情况1：前进相位 + 前方过近 → 立即切倒车，相位计时器“加锁”若干帧，并当帧 return
        if (goalSnapPhaseForward && (nearFwd < reverseEnterForward) && Time.time >= reverseCooldownUntil)
        {
            goalSnapPhaseForward = false;
            goalSnapPhaseTimer = Mathf.Max(goalSnapPhaseTimer, goalSnapPulseReverse);
            SetFrontAxleAngle(0f);
            SetAllWheelSpeed(goalSnapReverseSpeed);
            reverseCooldownUntil = Time.time + 0.3f;   // 复用已有冷却字段，防止外层瞬间翻回
            Debug.Log($"[GoalSnap-ForceREV] nearFwd={nearFwd:F2} → REV");
            return true;
        }

        // 情况2：倒车相位 + 后方过近 → 立即切前进，加锁，并当帧 return
        if (!goalSnapPhaseForward && (nearRear < reverseEnterForward))
        {
            goalSnapPhaseForward = true;
            goalSnapPhaseTimer = Mathf.Max(goalSnapPhaseTimer, goalSnapPulseForward);
            SetFrontAxleAngle(0f);
            SetAllWheelSpeed(goalSnapSpeed);
            Debug.Log($"[GoalSnap-ForceFWD] nearRear={nearRear:F2} → FWD");
            return true;
        }

        goalSnapPrevErr = err;

        // —— 脉冲相位：前进↔倒车 —— //
        // —— 脉冲相位：前进↔倒车（角度优先、最小改动）—— //
        if (goalSnapPhaseTimer <= 0f)
        {
            bool bigErr = Mathf.Abs(err) > goalSnapDeadband;   // 角度还没进死区
            if (!goalSnapPhaseForward && bigErr)
            {
                // 仍在倒车且角度未收敛：继续倒车，不立刻翻回前进
                goalSnapPhaseTimer = goalSnapPulseReverse;
            }
            else if (goalSnapPhaseForward && (drift > 0f))
            {
                // 正在前进但“离目标更远”（drift>0）：切回倒车
                goalSnapPhaseForward = false;
                goalSnapPhaseTimer = goalSnapPulseReverse;
            }
            else
            {
                // 其他情况才正常翻相
                goalSnapPhaseForward = !goalSnapPhaseForward;
                goalSnapPhaseTimer = goalSnapPhaseForward ? goalSnapPulseForward : goalSnapPulseReverse;
            }
        }
        goalSnapPhaseTimer -= updateInterval;

        // —— 计算打角与速度 —— //
        float steerCmd = Mathf.Clamp(goalSnapPhaseForward ? err : -err, -goalSnapMaxSteer, goalSnapMaxSteer);


        currentSteeringAngle = SmoothSteeringAngle(currentSteeringAngle, steerCmd);
        SetFrontAxleAngle(currentSteeringAngle);

        float speed = goalSnapPhaseForward ? goalSnapSpeed : goalSnapReverseSpeed;
        SetAllWheelSpeed(speed);

        goalSnapTimer += updateInterval;

        Debug.Log($"[GoalSnap] headNow={headNow:F1}°, lock={goalSnapHeadingDeg:F1}°, err={err:F1}°, steer={steerCmd:F1}°, " +
                  $"phase={(goalSnapPhaseForward ? "FWD" : "REV")}, v={speed:F2}, drift={drift:F2}, sign={goalSnapSteerSign}, t={goalSnapTimer:F1}s");
        return true;
    }
    // rigid.cs

    // rear 版的“扇区最小距离”，与 MinFrontDistSector 一样，但读 rear 数组
    private float MinRearDistSector(float centerDeg, float halfWidthDeg)
    {
        float minD = sensorDistance;
        if (sensorAngles == null) return minD;
        for (int i = 0; i < sensorAngles.Length; i++)
        {
            float a = sensorAngles[i];
            if (Mathf.Abs(Mathf.DeltaAngle(a, centerDeg)) <= halfWidthDeg)
                minD = Mathf.Min(minD, sensorDistRear[i]);
        }
        return minD;
    }
    // 拖车前向（2D），优先 cube 下的 "Cube down" 指示轴，退化用 cube.forward
    private bool TryGetTrailerForward2D(out Vector2 tfwd2D)
    {
        tfwd2D = Vector2.zero;
        var cube = FindDeepChildCI(transform, trailerCubeName);  // 默认 "cube"
        if (cube == null) return false;

        Vector3 f3 = cube.forward;
        var down = FindDeepChildCI(cube, "Cube down");           // 若你场景里名称不同，按需替换
        if (down != null) f3 = (down.position - cube.position);

        Vector2 f2 = new Vector2(f3.x, f3.z);
        if (f2.sqrMagnitude < 1e-6f) return false;

        tfwd2D = f2.normalized;
        return true;
    }

    // 深搜找子节点（大小写不敏感）
    // 深搜找子节点（大小写不敏感）+ 只在找到时打一次日志
    // 以起重机爪子中心作为“原点”，返回世界 2D (x,z)
    private bool TryGetGripperCenter2D(out Vector2 g2D)
    {
        g2D = Vector2.zero;

        if (CentralDispatcher.Instance == null) return false;
        if (!CentralDispatcher.Instance.TryGetMappedCraneForTruck(_truckID, out var craneId)) return false;
        if (!CentralDispatcher.Instance.TryGetCrane(craneId, out var crane)) return false;

        // CraneAutoOperationManage 里有 leftGripperRef / rightGripperRef
        Transform L = crane.leftGripperRef;
        Transform R = crane.rightGripperRef;

        Vector3 p;
        if (L && R) p = 0.5f * (L.position + R.position);
        else p = crane.transform.position; // 兜底

        g2D = new Vector2(p.x, p.z);
        return true;
    }

    private Transform FindDeepChildCI(Transform root, string nameCI)
    {
        if (!root)
        {
            Debug.LogWarning($"[Dbg.Find] root is null when searching \"{nameCI}\"");
            return null;
        }
        if (string.Equals(root.name, nameCI, System.StringComparison.OrdinalIgnoreCase))
        {
            Debug.Log($"[Dbg.Find] FOUND \"{nameCI}\" at \"{root.name}\"");
            return root;
        }
        foreach (Transform c in root)
        {
            var t = FindDeepChildCI(c, nameCI);
            if (t)
            {
                Debug.Log($"[Dbg.Find] FOUND \"{nameCI}\" under \"{root.name}\" -> \"{t.name}\"");
                return t;
            }
        }
        return null;
    }
    // 车头世界坐标（顶点的一个近似）：车体中心 + 车头朝向 * (车长的一半)
    // 车头世界坐标（近似）：车体中心 + 前向 * 半车长
    // 车头世界坐标（优先用挂车 cube/down；找不到再退到“中心+前向*半车长”）
    private Vector2 GetTruckHead2D()
    {
        // cube：挂车中心；down：你场景里“车头”标记（大小写不敏感）
        var cube = FindDeepChildCI(transform, trailerCubeName);       // 默认 "cube"
        Transform down = cube ? FindDeepChildCI(cube, "Cube down") : null; // 默认 "down"

        Vector3 p3;
        string use;

        if (down) { p3 = down.position; use = "cube/down"; }
        else if (cube) { p3 = cube.position + CorrectedForward * (carLength * 0.5f); use = "cube+fwd"; }
        else { p3 = runkoBody.transform.position + CorrectedForward * (carLength * 0.5f); use = "body+fwd"; }

        Vector2 head2D = new Vector2(p3.x, p3.z);
        Debug.Log($"[Dbg.Head] use={use}, head=({head2D.x:F2},{head2D.y:F2})");
        return head2D;
    }


    // “小步长”预测：给定当前箱子中心 focus、轴向 u、步长 step(米)，返回预测后的 focus

    // 取“聚焦点”——只看它与锚点的距离：
    // 取货：挂车的 cube 中心；卸货：车上集装箱的中心（找 leftrefcon/rightrefcon，退化用 Transform）
    // 取“聚焦点”用于对齐：取货=挂车cube中心；卸货=车上箱子中心（优先左右参照点）
    private Vector2 GetFocusPoint2D()
    {
        // 取货：用本车层级里的 trailer cube
        if (_enRouteToPickup)
        {
            var cube = FindDeepChildCI(transform, trailerCubeName);
            Vector3 p3 = cube ? cube.position : runkoBody.transform.position;
            Vector2 p = new Vector2(p3.x, p3.z);
            Debug.Log($"[Dbg.Focus] PICKUP: {(cube ? $"cube=\"{cube.name}\"" : "fallback car center")} -> ({p.x:F2},{p.y:F2})");
            return p;
        }

        // 卸货：找车上的 ContainerIdentifier（若有，优先左右参照点）
        var ci = GetComponentInChildren<ContainerIdentifier>();
        if (ci)
        {
            Transform L = FindDeepChildCI(ci.transform, containerLeftRef);
            Transform R = FindDeepChildCI(ci.transform, containerRightRef);
            Vector3 c3;
            if (L && R)
            {
                c3 = 0.5f * (L.position + R.position);
                Debug.Log($"[Dbg.Focus] DROP: using refs L=\"{L.name}\", R=\"{R.name}\"");
            }
            else
            {
                c3 = ci.transform.position;
                Debug.Log($"[Dbg.Focus] DROP: no refs, use container transform \"{ci.name}\"");
            }
            Vector2 p = new Vector2(c3.x, c3.z);
            Debug.Log($"[Dbg.Focus] DROP result -> ({p.x:F2},{p.y:F2})");
            return p;
        }

        // 兜底：仍用本车的 trailer cube（或车中心）
        {
            var cube = FindDeepChildCI(transform, trailerCubeName);
            Vector3 p3 = cube ? cube.position : runkoBody.transform.position;
            Vector2 p = new Vector2(p3.x, p3.z);
            Debug.Log($"[Dbg.Focus] DROP fallback: {(cube ? $"cube=\"{cube.name}\"" : "car center")} -> ({p.x:F2},{p.y:F2})");
            return p;
        }
    }


    // 解析“锚点世界坐标”：从映射的起重机里找 pickup011 / drop011
    // 解析“停靠锚点”的世界坐标（pickup011 / drop011），并输出详细调试
    private bool TryResolveDockTarget2D(out Vector2 tgt2D)
    {
        // 1) 先给 out 参数一个默认值，避免任何早退分支导致未赋值
        tgt2D = Vector2.zero;

        // 2) 非联合模式直接早退（Standalone 不解析锚点）
        if (!IsCraneIntegrated) return false;
        // 1) 中控是否可用
        if (CentralDispatcher.Instance == null)
        {
            Debug.LogWarning("[GoalDock-Resolve] CentralDispatcher.Instance == null");
            return false;
        }

        // 2) 这辆车当前映射到哪台起重机
        if (!CentralDispatcher.Instance.TryGetMappedCraneForTruck(_truckID, out var craneId))
        {
            Debug.LogWarning($"[GoalDock-Resolve] truck={_truckID} has NO mapped crane (route={(_enRouteToPickup ? "PICKUP" : "DROPOFF")})");
            return false;
        }

        if (!CentralDispatcher.Instance.TryGetCrane(craneId, out var crane))
        {
            Debug.LogWarning($"[GoalDock-Resolve] mapped crane {craneId} NOT found for truck={_truckID}");
            return false;
        }

        // 3) 要找的节点名（大小写不敏感）
        string node = _enRouteToPickup ? pickupDockNodeName : dropDockNodeName;
        if (string.IsNullOrEmpty(node)) node = _enRouteToPickup ? "pickup011" : "drop011";

        // 4) 在起重机层级里找锚点
        var mark = FindDeepChildCI(crane.transform, node);
        if (mark == null)
        {
            Debug.LogWarning($"[GoalDock-Resolve] crane={craneId} has NO marker \"{node}\" (truck={_truckID})");
            return false;
        }

        // 5) 解析为 2D 目标并打印
        tgt2D = new Vector2(mark.position.x, mark.position.z);
        Debug.Log(
            $"[GoalDock-Resolve] truck={_truckID}, crane={craneId}, route={(_enRouteToPickup ? "PICKUP" : "DROPOFF")}, " +
            $"node=\"{mark.name}\", world=({mark.position.x:F2},{mark.position.y:F2},{mark.position.z:F2}) -> " +
            $"target2D=({tgt2D.x:F2},{tgt2D.y:F2})"
        );
        return true;
    }

    /// 核心驾驶逻辑，包含正向行驶、倒车、冲突处理和车头大偏离的激进转向
    /// </summary>
    private void HandleDrivingLogic()
    {
        // 更新车辆当前位置及目标距离
        Vector3 pos3DCurrent = runkoBody.transform.position;
        Vector2 pos2DCurrent = new Vector2(pos3DCurrent.x, pos3DCurrent.z);
        //float distToDest = Vector2.Distance(pos2DCurrent, destination2D);
        Vector2 goal2D = _navGoalValid ? _navGoal2D : destination2D;
        float distToDest = Vector2.Distance(pos2DCurrent, goal2D);

        Vector2 temporaryTarget = goal2D; // 默认目标改成“导航终点”

        // === KPI: 累计实际行驶路程 ===
        if (kpiHasLastPos)
            kpiPathLength += Vector3.Distance(pos3DCurrent, kpiLastPos);
        kpiLastPos = pos3DCurrent;
        kpiHasLastPos = true;

        // ---- New: Use planned path if available ----
        //Vector2 temporaryTarget = destination2D; // 默认目标

        // 如果已接近目标，直接停止车辆
        if (dockingActive || doingGoalSnap || distToDest < arriveThreshold)
        {
            if (enableGoalHeadingSnap && DoGoalHeadingSnapStep(pos2DCurrent))
                return;
            ArriveNow();
            return;
        }


        if (plannedPath != null && plannedPath.Count > 0 && currentWaypointIndex < plannedPath.Count)
        {


            temporaryTarget = GetPathTarget(pos2DCurrent);
            Debug.Log($"[PathFollow] wpTarget={temporaryTarget}, my=({pos2DCurrent.x:F2},{pos2DCurrent.y:F2}), dist={Vector2.Distance(pos2DCurrent, temporaryTarget):F2}m");


        }
        bool hasGlobalPath = (plannedPath != null && plannedPath.Count > 1);


        bool finalApproach = (distToDest < finalApproachThreshold);

        // 更新前后传感器检测
        PerformSensorDetectionFront();
        PerformSensorDetectionRear();
        float forwardMin = MinFrontDistSector(0f, sectorForwardHalfAngle);
        // 后方扇区最近距离（沿用现有阈值 reverseEnterForward）
        float rearMin = MinRearDistSector(0f, sectorForwardHalfAngle);
        bool frontDanger = forwardMin < reverseEnterForward;  // 前方太近
        bool rearDanger = rearMin < reverseEnterForward;       // 后方太近

        // ★ 优先级处理：后方有障碍时，如果正在倒车，必须停止倒车
        if (rearDanger && (escapeReverseMode || reverseDueToProgressFailure || reverseafterfinalapproach))
        {
            // 后方危险 + 正在倒车模式 → 立刻停止倒车

            if (frontDanger)
            {
                // 前后都危险 → 停车等待
                SetAllWheelSpeed(0f);
                SetFrontAxleAngle(0f);
                Debug.Log($"[{carName}] TRAPPED: front={forwardMin:F2}m, rear={rearMin:F2}m - STOP and wait");
                return;
            }
            else
            {
                // 前方安全，后方危险，正在倒车 → 强制切换到前进
                escapeReverseMode = false;
                reverseDueToProgressFailure = false;
                reverseafterfinalapproach = false;
                consecutiveAlignedFrames = 0;
                plannedReversePrefixActive = false;

                // 计算前进方向
                Vector2 fwd2D = new Vector2(CorrectedForward.x, CorrectedForward.z).normalized;
                Vector2 wp = (plannedPath != null && plannedPath.Count > 0) ? GetPathTarget(pos2DCurrent) : destination2D;
                float steer = Mathf.Clamp(Vector2.SignedAngle(fwd2D, (wp - pos2DCurrent).normalized), -maxSteerAngle, maxSteerAngle);
                currentSteeringAngle = SmoothSteeringAngle(currentSteeringAngle, steer);
                SetFrontAxleAngle(currentSteeringAngle);
                SetAllWheelSpeed(Mathf.Abs(driveSpeedSlow));

                Debug.Log($"[{carName}] REAR_BLOCKED_WHILE_REVERSING: switching to forward, rear={rearMin:F2}m");
                return;
            }
        }

        // ----------【新增：倒车模式持续处理】----------
        // ----------【倒车模式持续处理】----------
        if (escapeReverseMode && !hasArrived)
        {
            // 更新倒车计时器
            escapeReverseTimer += updateInterval;
            float minFrontDist = sensorDistance;
            for (int i = 0; i < sensorAngles.Length; i++)
                minFrontDist = Mathf.Min(minFrontDist, sensorDistFront[i]);

            // 计算车头与目标方向的角误差，仅在对齐模式下使用
            Vector2 forwardDir = new Vector2(CorrectedForward.x, CorrectedForward.z).normalized;
            Vector2 targetDir = (temporaryTarget - pos2DCurrent).normalized;

            float angleError = Mathf.Abs(Vector2.SignedAngle(forwardDir, targetDir));

            if (reverseDueToProgressFailure && !finalApproach)
            {
                // 如果是因车头对齐问题而倒车，则要求连续多帧对齐后才能退出倒车
                if (angleError < reverseExitAngleThreshold || angleError > 360f - reverseExitAngleThreshold)
                    consecutiveAlignedFrames++;
                else
                    consecutiveAlignedFrames = 0;

                if (consecutiveAlignedFrames >= framesToExitReverse)
                {
                    escapeReverseMode = false;
                    consecutiveAlignedFrames = 0;
                    Debug.Log($"[ReverseMode - {carName}] Exiting alignment reverse mode after stable alignment: angleError={angleError:F2}°");
                    SetAllWheelSpeed(driveSpeedSlow);
                    reverseDueToProgressFailure = false;
                    reverseCooldownUntil = Time.time + reverseReentryCooldown;

                    return;

                }
            }
            else
            {
                // 如果是因避障而倒车，则只要倒车时间或前排安全距离达到要求就退出倒车
                if (minFrontDist >= reverseExitThreshold || escapeReverseTimer >= maxReverseDuration && !reverseafterfinalapproach)
                {
                    escapeReverseMode = false;
                    Debug.Log($"[ReverseMode - {carName}] Exiting obstacle avoidance reverse mode: minFrontDist={minFrontDist:F2}, timer={escapeReverseTimer:F2}s");

                    SetAllWheelSpeed(driveSpeedSlow);
                    reverseCooldownUntil = Time.time + reverseReentryCooldown;   // ← 补上

                    return;
                }
            }

            // 继续倒车：根据传感器数据计算倒车时的转向角
            float revAngle = ComputeEscapeSteeringAngle();
            if (reverseDueToProgressFailure && !finalApproach)
            { currentSteeringAngle = 0 * SmoothSteeringAngle(currentSteeringAngle, revAngle); }
            else
            {
                currentSteeringAngle = 0 * SmoothSteeringAngle(currentSteeringAngle, revAngle);
            }
            SetFrontAxleAngle(currentSteeringAngle);
            SetAllWheelSpeed(driveSpeedReverse);
            Debug.Log($"[ReverseMode - {carName}] dist={distToDest:F2}, Continuing reverse: revAngle={revAngle:F2}, minFrontDist={minFrontDist:F2}, angleError={angleError:F2}°, timer={escapeReverseTimer:F2}s");
            return;
        }

        // ----------【结束倒车模式持续处理】----------

        // ----------【步骤1：避障判断】----------
        bool anyObstacle = false;
        float minObsDist = sensorDistance;
        for (int i = 0; i < sensorAngles.Length; i++)
        {
            if (sensorHitFront[i] || sensorHitRear[i])
                anyObstacle = true;
            reverseDueToProgressFailure = false;
            minObsDist = Mathf.Min(minObsDist, sensorDistFront[i], sensorDistRear[i]);
        }
        if (anyObstacle && minObsDist < escapeDistance && !hasArrived)
        {
            obstacleAvoidanceCount++;
            escapeReverseMode = true;
            reverseDueToProgressFailure = false;
            escapeReverseTimer = 0f;
            Debug.Log($"[AutoDrive - {carName}] Triggering escape reverse due to obstacle: minObsDist={minObsDist:F2}");
            return;
        }


        // ----------【新增：狭小空间判断】----------
        if (!hasGlobalPath && IsInNarrowSpace())
        {
            escapeReverseMode = true;
            reverseDueToProgressFailure = false;
            escapeReverseTimer = 0f;
            Debug.Log($"[NarrowSpace - {carName}] Detected narrow space, triggering reverse to escape narrow space.");
            return;
        }

        // ----------【步骤2：车间冲突判断】----------
        // ----------【步骤2：车间冲突判断（改进版）】----------
        if (TruckCommunicationManager.Instance != null && !hasArrived)
        {
            foreach (var other in TruckCommunicationManager.Instance.trucks)
            {
                if (other == null || other == this)
                    continue;

                Vector2 otherPos = new Vector2(
                    other.runkoBody.transform.position.x,
                    other.runkoBody.transform.position.z);

                float d = Vector2.Distance(pos2DCurrent, otherPos);

                // ★ 更新 KPI：记录最小车间距离
                if (d < kpiMinInterTruckDist)
                    kpiMinInterTruckDist = d;

                // --- 如果对方已经在让行中，不要继续顶着走 ---
                if (other.inConflictState && d < yieldDistance)
                {
                    SetFrontAxleAngle(currentSteeringAngle);
                    if (d < (minTruckDistance + 0.5f))
                        SetAllWheelSpeed(0f);
                    else
                        SetAllWheelSpeed(driveSpeedSlow);
                    return;
                }

                // 计算面对面 head-on
                Vector2 myFwd2 = new Vector2(CorrectedForward.x, CorrectedForward.z).normalized;
                Vector2 othFwd2 = new Vector2(other.CorrectedForward.x, other.CorrectedForward.z).normalized;

                Vector2 toOther2 = (otherPos - pos2DCurrent);
                if (toOther2.sqrMagnitude > 1e-6f) toOther2.Normalize();

                float meSeesOther = Vector2.Dot(myFwd2, toOther2);
                float otherSeesMe = Vector2.Dot(othFwd2, -toOther2);

                bool headOn =
                    Vector2.Dot(myFwd2, othFwd2) < -0.6f &&
                    meSeesOther > 0.4f &&
                    otherSeesMe > 0.4f;

                bool closeEnough = headOn ? (d < yieldDistance) : (d < minTruckDistance);

                if (closeEnough)
                {
                    // --- Head-on: 双方都需要后退 ---
                    if (headOn)
                    {
                        float myDist02 = distToDest;
                        float otherDist02 = Vector2.Distance(otherPos, other.destination2D);

                        bool iYield = ShouldYieldTo(other, myDist02, otherDist02);

                        // ★ 记录head-on开始位置
                        headOnStartPos = pos2DCurrent;
                        headOnBackoffComplete = false;

                        // 双方都倒：赢家短倒，输家长倒
                        float shortBackoff = Mathf.Max(2.0f, 4f * updateInterval);
                        float t = iYield ? conflictStopDuration : Mathf.Min(shortBackoff, conflictStopDuration);
                        t = Mathf.Max(t, 4f * updateInterval);

                        inConflictState = true;
                        conflictStateEndTime = Time.time + t;
                        lastConflictPartner = other;
                        lastConflictStartTime = Time.time;
                        kpiConflictEvents++;

                        Debug.Log($"[HeadOn] {carName} {(iYield ? "YIELD(long back)" : "BACKOFF(short)")} vs {other.carName}, t={t:F2}s, d={d:F2}m");
                        return;
                    }

                    // 检查冷却期
                    if (conflictCooldownUntil.TryGetValue(other, out float cooldown) && Time.time < cooldown)
                    {
                        // 冷却期内，只减速不进入冲突状态
                        SetFrontAxleAngle(currentSteeringAngle);
                        SetAllWheelSpeed(d < (minTruckDistance + 1.0f) ? driveSpeedSlow * 0.5f : driveSpeedSlow);
                        return;
                    }

                    // 对方已在让行中，不要继续顶着走
                    if (other.inConflictState)
                    {
                        SetFrontAxleAngle(currentSteeringAngle);
                        SetAllWheelSpeed(d < (minTruckDistance + 0.5f) ? 0f : driveSpeedSlow);
                        return;
                    }

                    float myDist = distToDest;
                    float otherDist = Vector2.Distance(otherPos, other.destination2D);
                    bool syt = ShouldYieldTo(other, myDist, otherDist);

                    if (syt)
                    {
                        inConflictState = true;
                        lastConflictPartner = other;
                        lastConflictStartTime = Time.time;
                        conflictStateEndTime = Time.time + conflictStopDuration;
                        kpiConflictEvents++;

                        Debug.Log($"[Conflict] {carName} yields to {other.carName} (headOn={headOn}, d={d:F2}m)");
                        return;
                    }
                    else
                    {
                        // 我不让行：head-on 且很近时稍微减速
                        if (headOn && d < (minTruckDistance + 1.0f))
                        {
                            SetFrontAxleAngle(currentSteeringAngle);
                            SetAllWheelSpeed(driveSpeedSlow);
                            return;
                        }
                    }
                }
            }
        }

        // ----------【步骤3：Final Approach 判断】----------

        if (finalApproach && !hasArrived)
        {
            reverseDueToProgressFailure = false;
            // If not currently in reverse mode, check for consecutive distance increase.
            if (!escapeReverseMode && !reverseafterfinalapproach)
            {
                // On the first final approach frame, initialize lastFinalApproachDist.
                if (lastFinalApproachDist == 0f)
                    lastFinalApproachDist = distToDest;

                // Increase the counter if we are moving away from the target.
                if (distToDest > lastFinalApproachDist)
                    consecutiveIncreasingDistanceFrames++;
                else
                    consecutiveIncreasingDistanceFrames = 0;

                // Update the last distance measurement.
                lastFinalApproachDist = distToDest;

                // Check if we've seen the distance increase for enough consecutive frames.
                if (consecutiveIncreasingDistanceFrames >= framesToTriggerReverseAfterFinalApproach)
                {
                    escapeReverseMode = true;
                    reverseafterfinalapproach = true;
                    ineffectiveReverseCounter = 0;   // Reset the reverse ineffectiveness counter.
                    previousReverseDistance = distToDest; // Store the distance at which reverse started.
                    Debug.Log($"[FinalApproach - {carName}] Triggering reverse: distance increased for {consecutiveIncreasingDistanceFrames} consecutive frames.");
                    return; // Exit early so that the reverse logic (below) takes over.
                }

                // If not triggering reverse, perform normal final approach behavior.
                SetFrontAxleAngle(currentSteeringAngle);
                SetAllWheelSpeed(driveSpeedSlow);
                Debug.Log($"[FinalApproach - {carName}] Final approach: dist={distToDest:F2}");
                for (int i = 0; i < sensorAngles.Length; i++)
                {
                    prevSensorDistFront[i] = sensorDistFront[i];
                    prevSensorDistRear[i] = sensorDistRear[i];
                }
                AddLearningRecord(distToDest);
                MaybeTrainLearning();
                return;
            }
            else // Already in reverse mode.
            {
                // Monitor the effectiveness of the reverse:
                // If the distance continues to increase compared to the previous reverse frame, count it as ineffective.
                if (distToDest > previousReverseDistance)
                    ineffectiveReverseCounter++;
                else
                    ineffectiveReverseCounter = 0;

                previousReverseDistance = distToDest;

                // If reverse is ineffective for too many frames, exit reverse mode.
                if (ineffectiveReverseCounter >= ineffectiveReverseFramesThreshold)
                {
                    escapeReverseMode = false;
                    reverseafterfinalapproach = false;
                    consecutiveIncreasingDistanceFrames = 0;
                    ineffectiveReverseCounter = 0;
                    lastFinalApproachDist = 0f; // Reset to allow fresh distance measurement.
                    Debug.Log($"[FinalApproach - {carName}] Reverse ineffective for {ineffectiveReverseFramesThreshold} frames, resuming normal approach.");
                    return; // After exiting reverse, the normal final approach branch will take over on the next frame.
                }

                // In reverse mode, compute reverse steering and reverse speed.
                float revAngle = ComputeEscapeSteeringAngle();
                currentSteeringAngle = SmoothSteeringAngle(currentSteeringAngle, revAngle);
                SetFrontAxleAngle(currentSteeringAngle);
                SetAllWheelSpeed(driveSpeedReverse);
                Debug.Log($"[ReverseMode - {carName}] In reverse mode: dist={distToDest:F2}, ineffectiveCount={ineffectiveReverseCounter}");
                return;
            }
        }



        // ----------【步骤4：车头调转判断】----------
        Vector2 forwardDir2D = new Vector2(CorrectedForward.x, CorrectedForward.z).normalized;
        Vector2 targetDir2D = (temporaryTarget - pos2DCurrent).normalized;
        float signedAngle = Vector2.SignedAngle(forwardDir2D, targetDir2D); // 范围 -180~180
        float cwAngle = (signedAngle < 0) ? -signedAngle : 360f - signedAngle;
        if ((cwAngle > 145f) && (cwAngle < 235f) && !finalApproach)
        {
            escapeReverseMode = true;
            reverseDueToProgressFailure = true;
            escapeReverseTimer = 0f;
            ineffectiveReverseCounter = 0;
            previousReverseDistance = -1f;
            float desiredSteering = -Mathf.Sign(Vector2.SignedAngle(forwardDir2D, targetDir2D));
            currentSteeringAngle = desiredSteering;
            SetFrontAxleAngle(currentSteeringAngle);
            SetAllWheelSpeed(driveSpeedReverse);
            Debug.Log($"[AggressiveReorient - {carName}] cwAngle={cwAngle:F2}°, setting steering={desiredSteering:F2} and reversing aggressively.");
            lastReverseEndTime = Time.time;

            return;
        }



        float steerCmdDeg;
        // 计算当前车头与目标方向的航向误差（度）
        float headingErr = 0f;   // 先声明一个外层变量，后面两种情况都会给它赋值
                                 // 当前车速（只算地面投影速度）
        float forwardSpeed = 0f;
        if (runkoBody != null)
        {
            // AGX RigidBody 通常是 LinearVelocity；如果你项目里是别的名字，比如 Velocity，就把这一行改一下
            Vector3 v = runkoBody.LinearVelocity;
            Vector2 v2 = new Vector2(v.x, v.z);
            forwardSpeed = v2.magnitude;
        }

        // 如果有规划路径：用阿克曼纯跟踪（前轴转向）
        if (plannedPath != null && plannedPath.Count > 1)
        {
            // === Reverse-prefix follow: if next waypoint is behind the truck, follow it in reverse ===
            Vector2 fwd2D = new Vector2(CorrectedForward.x, CorrectedForward.z).normalized;
            int nextIdx = Mathf.Clamp(currentWaypointIndex + 1, 0, plannedPath.Count - 1);
            Vector2 nextWp = plannedPath[nextIdx];
            Vector2 toNext = nextWp - pos2DCurrent;

            bool nextIsBehind =
                (toNext.sqrMagnitude > 0.25f) && (Vector2.Dot(toNext.normalized, fwd2D) < -0.2f);

            // 只在正常跟踪阶段允许“按路径倒车”，避免跟 goalSnap / docking / emergency reverse 打架
            if (!finalApproach && !doingGoalSnap && !dockingActive && !escapeReverseMode && !inConflictState)
            {
                if (nextIsBehind) plannedReversePrefixActive = true;
                if (plannedReversePrefixActive && !nextIsBehind) plannedReversePrefixActive = false;
            }

            if (plannedReversePrefixActive)
            {
                // 倒车时，把“车辆前向轴”换成 -fwd，当作“向后前进”
                Vector2 revFwd = -fwd2D;

                Vector2 lookPt01 = GetPathTarget(pos2DCurrent);
                Vector2 toTarget01 = lookPt01 - pos2DCurrent;

                float xLocal01 = Vector2.Dot(toTarget01, revFwd); // “倒车方向”的前向距离
                Vector2 left2D01 = new Vector2(-revFwd.y, revFwd.x);
                float yLocal01 = Vector2.Dot(toTarget01, left2D01);

                if (xLocal01 < 0.5f) xLocal01 = 0.5f;

                float wb01 = wheelBase;
                float curvature01 = 2f * yLocal01 / (xLocal01 * xLocal01 + yLocal01 * yLocal01);

                // 关键：倒车时 yaw 方向符号反了，所以 steer 取反
                float steerCmdDeg01 = -Mathf.Atan(wb01 * curvature01) * Mathf.Rad2Deg;

                steerCmdDeg01 = Mathf.Clamp(steerCmdDeg01, -maxSteerAngle, maxSteerAngle);
                currentSteeringAngle = SmoothSteeringAngle(currentSteeringAngle, steerCmdDeg01);
                SetFrontAxleAngle(currentSteeringAngle);

                SetAllWheelSpeed(driveSpeedReverse);
                Debug.Log($"[ReversePrefix - {carName}] reversing along planned path, nextIdx={nextIdx}, xLocal={xLocal01:F2}, yLocal={yLocal01:F2}, steer={steerCmdDeg01:F1}");

                // 让路段走完：靠近 nextWp 就推进索引（否则会一直盯着同一个点）
                if (Vector2.Distance(pos2DCurrent, nextWp) < 1.2f && currentWaypointIndex < plannedPath.Count - 2)
                    currentWaypointIndex++;

                return;
            }



            // 1) 取一个前瞻点，继续沿用你已有的 GetPathTarget
            Vector2 lookPt = GetPathTarget(pos2DCurrent);

            // 2) 车头方向（前轴方向），以车辆当前中心点近似前轴
            Vector2 fwd2D02 = new Vector2(CorrectedForward.x, CorrectedForward.z).normalized;

            // 3) 将目标点投到车辆车体坐标系：x 前、y 左
            Vector2 toTarget = lookPt - pos2DCurrent;
            float xLocal = Vector2.Dot(toTarget, fwd2D02);                         // 前向距离
            Vector2 left2D = new Vector2(-fwd2D02.y, fwd2D02.x);
            float yLocal = Vector2.Dot(toTarget, left2D);                         // 横向偏差（左+右-）

            // 防止目标在车后/太近导致除零
            if (xLocal < 0.5f) xLocal = 0.5f;

            // 4) 纯跟踪公式：κ = 2*y / (x^2 + y^2)，前轴转角 δ = atan( L * κ )
            // 用 Inspector 里配置的 wheelBase，和 GenerateKinematicPath 一致
            float wb = wheelBase;
            float curvature = 2f * yLocal / (xLocal * xLocal + yLocal * yLocal);
            steerCmdDeg = Mathf.Atan(wb * curvature) * Mathf.Rad2Deg;
            // 5) 这里算“车头相对于路径方向”的航向误差，用于 KPI
            Vector2 closestOnPath, pathTan;
            ClosestPointAndTangentOnPath(pos2DCurrent, out closestOnPath, out pathTan);
            pathTan = pathTan.normalized;

            Vector2 leftNormal = new Vector2(-pathTan.y, pathTan.x);
            float crossTrack = Vector2.Dot((pos2DCurrent - closestOnPath), leftNormal);
            float carYawDeg = Mathf.Atan2(fwd2D.y, fwd2D.x) * Mathf.Rad2Deg;
            float pathYawDeg = Mathf.Atan2(pathTan.y, pathTan.x) * Mathf.Rad2Deg;
            headingErr = Mathf.DeltaAngle(carYawDeg, pathYawDeg);   // -180 ~ 180

            // 只在正常跟踪阶段统计 KPI（如果你有 kpiTrackingActive 开关就加上它）
            if (kpiTrackingActive)
                UpdateTrackingKPI(yLocal, headingErr, distToDest, forwardSpeed);
        }
        else
        {
            // 没有路径时，退回你原来的“指向 temporaryTarget”的方法
            Vector2 fwd2D = new Vector2(CorrectedForward.x, CorrectedForward.z).normalized;
            Vector2 toTar = (temporaryTarget - pos2DCurrent).normalized;
            headingErr = Mathf.Clamp(Vector2.SignedAngle(fwd2D, toTar), -maxSteerAngle, maxSteerAngle);
            steerCmdDeg = headingErr;
        }

        // 5) 统一限幅 + 平滑 + 下发
        steerCmdDeg = Mathf.Clamp(steerCmdDeg, -maxSteerAngle, maxSteerAngle);
        currentSteeringAngle = SmoothSteeringAngle(currentSteeringAngle, steerCmdDeg);
        SetFrontAxleAngle(currentSteeringAngle);

        // 6) 用“当前打角大小”来调节速度（沿用你原来的思路）
        float angAbs = Mathf.Abs(currentSteeringAngle);
        float speedScale = Mathf.Clamp01(1f - angAbs / maxSteerAngle);
        float baseSpeed = (Vector2.Distance(pos2DCurrent, destination2D) < finalApproachThreshold) ? driveSpeedSlow : driveSpeedFast;
        float cmdSpeed = Mathf.Lerp(driveSpeedSlow, baseSpeed, speedScale);
        if (Time.time < reverseCooldownUntil)
            cmdSpeed = Mathf.Min(cmdSpeed, driveSpeedSlow);


        // 车间提前让行：进入 yieldDistance 就先降速（不倒车）
        float nearestTruck = float.MaxValue;
        if (TruckCommunicationManager.Instance != null)
        {
            foreach (var other in TruckCommunicationManager.Instance.trucks)
            {
                if (other == null || other == this) continue;
                float d = Vector2.Distance(pos2DCurrent, new Vector2(other.runkoBody.transform.position.x, other.runkoBody.transform.position.z));
                if (d < nearestTruck) nearestTruck = d;
            }
        }
        



        SetAllWheelSpeed(cmdSpeed);


        bool inRecovery = escapeReverseMode || reverseDueToProgressFailure || inConflictState; // 如果你有紧急制动之类的标志

        bool nearEndpoints = Vector2.Distance(pos2DCurrent, plannedPath[0]) < 5f || Vector2.Distance(pos2DCurrent, destination2D) < 5f;       // 终点附近 5m 内
                                                                                                                                              // === KPI: 路径跟踪误差统计（不影响控制，只统计） ===
        /* if (plannedPath != null && plannedPath.Count > 1 && !escapeReverseMode && !reverseafterfinalapproach && !inRecovery && !nearEndpoints)
         {
             // 最近路径点 + 切线
             ClosestPointAndTangentOnPath(pos2DCurrent, out var closestOnPath, out var pathTan);
             pathTan = pathTan.normalized;

             // 横向误差（取绝对值）
             Vector2 leftNormal = new Vector2(-pathTan.y, pathTan.x);
             float crossTrack = Vector2.Dot((pos2DCurrent - closestOnPath), leftNormal);
             float crossTrackAbs = Mathf.Abs(crossTrack);

             // 航向误差（度，绝对值）
             Vector2 fwd2D01 = new Vector2(CorrectedForward.x, CorrectedForward.z).normalized;
             Vector2 pathDir = pathTan.normalized;


             float carYawDeg = Mathf.Atan2(fwd2D01.y, fwd2D01.x) * Mathf.Rad2Deg;
             float pathYawDeg = Mathf.Atan2(pathDir.y, pathDir.x) * Mathf.Rad2Deg;
             float err1 = Mathf.DeltaAngle(carYawDeg, pathYawDeg);
             float err2 = Mathf.DeltaAngle(carYawDeg + 180f, pathYawDeg);

             // 取绝对值里最小的一个
             float headErrAbs = Mathf.Min(Mathf.Abs(err1), Mathf.Abs(err2));


             kpiLatErrSum += crossTrackAbs;
             kpiLatErrSqSum += crossTrackAbs * crossTrackAbs;

             kpiHeadErrSum += headErrAbs;
             kpiHeadErrSqSum += headErrAbs * headErrAbs;

             kpiErrSamples++;

             if (crossTrackAbs > kpiLatErrMax) kpiLatErrMax = crossTrackAbs;
             if (headErrAbs > kpiHeadErrMax) kpiHeadErrMax = headErrAbs;
         }
        */




        // 更新传感器记录、学习数据等
        for (int i = 0; i < sensorAngles.Length; i++)
        {
            prevSensorDistFront[i] = sensorDistFront[i];
            prevSensorDistRear[i] = sensorDistRear[i];
        }
        AddLearningRecord(distToDest);
        MaybeTrainLearning();
        Debug.Log($"[AutoDrive - {carName}] dist={distToDest:F2}, angle={currentSteeringAngle:F2}, speed={cmdSpeed:F2}, minObsDist={forwardMin:F2}");
    }
    // 把当前根据路径算出的转向角，与“目标朝向”融合（仅在接近终点时）
    /// <summary>
    /// 基于“目标优先级 + 距离 + 时间”的规则判断当前车辆在与 other 冲突时是否应该让路。
    /// 该函数是对称的：同一对车辆只会有一辆返回 true，从而避免双方同时倒车或同时前进。
    /// </summary>
    private bool ShouldYieldTo(
    AutoDriveWithReverseAndSlowDown other,
    float myDistToGoal,
    float otherDistToGoal)
    {
        // 1) 对方已经到达终点：视为静态障碍，本车不再为其让路
        //    由路径规划 + 局部避障去绕过它，避免等待一辆永远不会动的车。
        if (other.hasArrived)
            return false;

        // 2) 冷却期内，不再与同一车辆进入让行状态（防止反复冲突）
        if (conflictCooldownUntil.TryGetValue(other, out float cooldownEnd) && Time.time < cooldownEnd)
            return false;

        bool iInGoalZone = myDistToGoal < goalPriorityRadius;
        bool otherInGoalZone = otherDistToGoal < goalPriorityRadius;

        // 3) goal-zone 优先：处于 final-approach 区域的车辆具有路权
        if (iInGoalZone && !otherInGoalZone)
            return false;      // 自己在终点附近，对方不在 → 自己优先，不让路
        if (!iInGoalZone && otherInGoalZone)
            return true;       // 对方在终点附近 → 自己让路

        // 4) 已载货的车辆优先（避免装了货的车反复让行导致效率低下）
        bool iLoaded = IsLoaded();
        bool otherLoaded = other.IsLoaded();
        if (iLoaded && !otherLoaded)
            return false;  // 我载货，对方空车 → 我优先
        if (!iLoaded && otherLoaded)
            return true;   // 对方载货，我空车 → 我让

        // 5) deadlock 处理：如果之前已经为同一辆车让路超过一定时间，
        //    则提升自己的优先级，不再继续后退，以打破"互相等待"的死局。
        if (lastConflictPartner == other &&
            Time.time - lastConflictStartTime > conflictDeadlockTime)
        {
            TruckCommunicationManager.Instance?.ReportDeadlockBreak(this, other);
            return false;
        }

        // 6) 距离优先：距离自己目标更远者让路（与你原来的规则兼容）
        const float epsilon = 1.0f; // 1m 容差，避免抖动
        if (myDistToGoal > otherDistToGoal + epsilon)
            return true;    // 我更远 → 我让路
        if (otherDistToGoal > myDistToGoal + epsilon)
            return false;   // 对方更远 → 我不让

        // 7) 若距离几乎一样，用车辆ID作为稳定的 tie-breaker，
        //    确保不会出现双方都让/都不让。
        return _truckID > other._truckID;
    }

    // === 根据“期望朝向(_preferredHeadingDeg)”算出一帧该打的方向盘（度），只读世界坐标 ===
    private bool TryGetPreferredFinalApproachSteer(out float steerDeg, out float headingNowDeg, out float deltaDeg)
    {
        steerDeg = 0f; headingNowDeg = 0f; deltaDeg = 0f;
        if (!_hasPreferredHeading) return false;

        // 当前车头朝向（世界）
        Vector2 fwd2D = new Vector2(CorrectedForward.x, CorrectedForward.z).normalized;
        headingNowDeg = Mathf.Atan2(fwd2D.y, fwd2D.x) * Mathf.Rad2Deg;

        // 与期望朝向的差（-180~+180）
        deltaDeg = Mathf.DeltaAngle(headingNowDeg, _preferredHeadingDeg);

        // 限幅到车辆允许的最大转角
        steerDeg = Mathf.Clamp(deltaDeg, -maxSteerAngle, maxSteerAngle);
        return true;
    }

    private float FirstTangentDeg(List<Vector2> path)
    {
        if (path == null || path.Count < 2) return 0f;
        Vector2 d = (path[1] - path[0]).normalized;
        return Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg;
    }
    private float PrefixPolylineGap(List<Vector2> a, List<Vector2> b, float horizon)
    {
        // 两条折线“沿弧长前 horizon 米”的平均点到线距离
        List<Vector2> sA = ResampleByStep(a, 1.0f);
        List<Vector2> sB = ResampleByStep(b, 1.0f);
        float L = 0f, sum = 0f; int cnt = 0;
        int n = Mathf.Min(sA.Count, sB.Count);
        for (int i = 0; i < n; i++)
        {
            if (i > 0) L += Vector2.Distance(sA[i], sA[i - 1]);
            if (L > horizon) break;
            sum += Mathf.Min(PointToPolylineDist(sA[i], sB), PointToPolylineDist(sB[i], sA));
            cnt++;
        }
        return (cnt > 0) ? (sum / cnt) : float.MaxValue;
    }
    private float PointToPolylineDist(Vector2 p, List<Vector2> poly)
    {
        float best = float.MaxValue;
        for (int i = 0; i < poly.Count - 1; i++)
        {
            best = Mathf.Min(best, DistPointToSeg(p, poly[i], poly[i + 1]));
        }
        return best;
    }
    private float DistPointToSeg(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / Mathf.Max(ab.sqrMagnitude, 1e-6f));
        return Vector2.Distance(p, a + t * ab);
    }
    // 统一从 plannedPath 里取“当前目标”并推进索引，带前瞻距离
    // 计算当前位置在路径上的最近投影点，再沿路径前进 lookAhead 取目标
    /*private Vector2 GetPathTarget(Vector2 pos)
    {
        if (plannedPath == null || plannedPath.Count == 0) return destination2D;
        if (plannedPath.Count == 1) return plannedPath[0];

        // 1) 找最近的“线段投影”
        float bestSqr = float.MaxValue;
        int bestSeg = 0;
        float bestT = 0f;   // 段内 0..1
        float accumLenToSeg = 0f; // 到该段起点的弧长
        float walkLen = 0f;

        for (int i = 0; i < plannedPath.Count - 1; i++)
        {
            Vector2 a = plannedPath[i], b = plannedPath[i + 1];
            Vector2 ab = b - a;
            float L2 = Vector2.Dot(ab, ab);
            if (L2 < 1e-6f) continue;
            float t = Mathf.Clamp01(Vector2.Dot(pos - a, ab) / L2);
            Vector2 p = a + t * ab;
            float d2 = (pos - p).sqrMagnitude;
            if (d2 < bestSqr)
            {
                bestSqr = d2;
                bestSeg = i;
                bestT = t;
                accumLenToSeg = walkLen;
            }
            walkLen += Mathf.Sqrt(L2);
        }

        // 2) 根据局部曲率调整前瞻距离
        float curv = CurvatureAt(bestSeg);               // 0~180 度
        float k = Mathf.Clamp01(curv / 90f * lookAheadCurvatureGain);
        float look = Mathf.Lerp(maxLookAhead, minLookAhead, k);

        // 3) 从投影点沿路径前进 look 米，得到目标点
        float s = accumLenToSeg + bestT * Vector2.Distance(plannedPath[bestSeg], plannedPath[bestSeg + 1]) + look;
        // 沿路径行走 s，落在某段内做线性插值
        float accum = 0f;
        for (int i = 0; i < plannedPath.Count - 1; i++)
        {
            Vector2 a = plannedPath[i], b = plannedPath[i + 1];
            float L = Vector2.Distance(a, b);
            if (accum + L >= s)
            {
                float t = Mathf.InverseLerp(accum, accum + L, s);
                return Vector2.Lerp(a, b, t);
            }
            accum += L;
        }
        return plannedPath[plannedPath.Count - 1]; // 超过末端就返回终点
    }*/

    public float lookAheadDist = 8f;      // 6~10 都可以试
    public float nearGoalLookAhead = 4f;  // 靠近终点时缩短

    private Vector2 GetPathTarget(Vector2 pos2D)
    {
        if (plannedPath == null || plannedPath.Count < 2)
            return _navGoalValid ? _navGoal2D : destination2D;

        Vector2 goal2D = _navGoalValid ? _navGoal2D : destination2D;

        // 很接近终点：直接追终点（避免在最后几个点之间抖）
        float distToGoal = Vector2.Distance(pos2D, goal2D);
        float L = (distToGoal < 12f) ? nearGoalLookAhead : lookAheadDist;

        // 1) 找到离车最近的“路径段投影点”和段索引
        int bestSeg = 0;
        float bestD2 = float.MaxValue;
        float bestT = 0f;

        for (int i = 0; i < plannedPath.Count - 1; i++)
        {
            Vector2 a = plannedPath[i];
            Vector2 b = plannedPath[i + 1];
            Vector2 ab = b - a;
            float ab2 = Vector2.Dot(ab, ab);
            if (ab2 < 1e-6f) continue;

            float t = Mathf.Clamp01(Vector2.Dot(pos2D - a, ab) / ab2);
            Vector2 p = a + t * ab;
            float d2 = (pos2D - p).sqrMagnitude;
            if (d2 < bestD2)
            {
                bestD2 = d2;
                bestSeg = i;
                bestT = t;
            }
        }

        // 2) 从投影点开始，沿路径累计距离，找前方 L 米处的点
        Vector2 cur = Vector2.Lerp(plannedPath[bestSeg], plannedPath[bestSeg + 1], bestT);
        float remain = L;

        for (int i = bestSeg; i < plannedPath.Count - 1; i++)
        {
            Vector2 a = (i == bestSeg) ? cur : plannedPath[i];
            Vector2 b = plannedPath[i + 1];
            float segLen = Vector2.Distance(a, b);

            if (segLen >= remain)
            {
                Vector2 dir = (b - a).normalized;
                Vector2 target = a + dir * remain;

                // index 单调前进，避免回跳
                currentWaypointIndex = Mathf.Max(currentWaypointIndex, i);
                return target;
            }
            else
            {
                remain -= segLen;
            }
        }

        // 走到末端了
        currentWaypointIndex = plannedPath.Count - 1;
        return plannedPath[plannedPath.Count - 1];
    }

    // 计算：车辆到当前规划折线的最近点 + 该段的切线方向
    // 计算：车辆到“参考路径”的最近点 + 该段的切线方向
    // 优先使用 kinematicPath（阿克曼可行路径），若不存在再退回 plannedPath
    // 计算：车辆到当前规划折线的最近点 + 该段的切线方向
    private void ClosestPointAndTangentOnPath(Vector2 pos, out Vector2 closest, out Vector2 tangent)
    {
        closest = (plannedPath != null && plannedPath.Count > 0) ? plannedPath[0] : pos;
        tangent = new Vector2(1, 0);

        if (plannedPath == null || plannedPath.Count < 2)
            return;

        float bestSq = float.MaxValue;
        for (int i = 0; i < plannedPath.Count - 1; i++)
        {
            Vector2 a = plannedPath[i];
            Vector2 b = plannedPath[i + 1];
            Vector2 ab = b - a;
            float L2 = Vector2.Dot(ab, ab);
            if (L2 < 1e-4f) continue;

            float t = Mathf.Clamp01(Vector2.Dot(pos - a, ab) / L2);
            Vector2 p = a + t * ab;               // 到该线段的投影点
            float d2 = (pos - p).sqrMagnitude;
            if (d2 < bestSq)
            {
                bestSq = d2;
                closest = p;
                tangent = ab.normalized;          // 该段的切线方向
            }
        }
    }



    /// <summary>
    /// 判断车头与目标方向夹角（顺时针）的大小，若大于设定阈值则触发倒车转向
    /// </summary>
    private bool CheckShouldReverseForReorientation(Vector2 pos2DCurrent)
    {

        Vector2 forwardDir2D = new Vector2(CorrectedForward.x, CorrectedForward.z).normalized;
        Vector2 tar = GetPathTarget(pos2DCurrent);
        Vector2 targetDir2D = (tar - pos2DCurrent).normalized;
        float signedAngle = Vector2.SignedAngle(forwardDir2D, targetDir2D); // 范围 -180~180
        float cwAngle = (signedAngle < 0) ? -signedAngle : 360f - signedAngle;
        float rearMin = MinRearDistSector(0f, sectorForwardHalfAngle);
        bool rearSafe = rearMin > 4.0f;  // 仍用你现有的后向进入阈值
        Debug.Log($"[CheckReverse - {carName}] cwAngle={cwAngle:F2}");
        return ((cwAngle > 150f) && (cwAngle < 210f) && rearSafe);
    }
    #endregion

    #region === Yield & Alignment Functions ===
    private Vector2 ComputeYieldAdjustment(Vector2 pos2D, Vector2 dest, out float speedModifier)
    {
        Vector2 yieldVec = Vector2.zero;
        speedModifier = 1f;
        float myDist = Vector2.Distance(pos2D, dest);
        if (TruckCommunicationManager.Instance != null)
        {
            foreach (var other in TruckCommunicationManager.Instance.trucks)
            {
                if (other == this) continue;
                Vector2 otherPos = new Vector2(other.runkoBody.transform.position.x, other.runkoBody.transform.position.z);
                float d = Vector2.Distance(pos2D, otherPos);
                Debug.Log($"[TruckDist][YieldCheck] {carName} => {other.carName} = {d:F2}m");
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
        }
        return yieldVec;
    }

    private float ComputeAlignmentAngle()
    {
        float sumAngle = 0f;
        int count = 0;
        if (TruckCommunicationManager.Instance != null)
        {
            foreach (var other in TruckCommunicationManager.Instance.trucks)
            {
                if (other == this) continue;
                sumAngle += other.CurrentSteeringAngle;
                count++;
            }
        }
        return (count > 0) ? (sumAngle / count) : 0f;
    }
    #endregion

    #region === Narrow Space Detection ===
    [Tooltip("狭小空间判定阈值 (米)")]
    public float narrowSpaceThreshold = 3f;
    private bool IsInNarrowSpace()
    {
        float leftMin = sensorDistance, rightMin = sensorDistance;
        for (int i = 0; i < sensorAngles.Length; i++)
        {
            if (sensorAngles[i] >= -100f && sensorAngles[i] <= -80f)
                leftMin = Mathf.Min(leftMin, sensorDistFront[i], sensorDistRear[i]);
            if (sensorAngles[i] >= 80f && sensorAngles[i] <= 100f)
                rightMin = Mathf.Min(rightMin, sensorDistFront[i], sensorDistRear[i]);
        }
        return (leftMin < narrowSpaceThreshold && rightMin < narrowSpaceThreshold);
    }
    #endregion

    #region === Sensor Detection ===
    private void PerformSensorDetectionFront()
    {
        if (runkoBody == null || sensorAngles == null || sensorAngles.Length == 0)
            return;
        Vector3 pivotPos = runkoBody.transform.position + CorrectedForward * frontPivotZ + runkoBody.transform.forward * frontPivotHeight;
        for (int i = 0; i < sensorAngles.Length; i++)
        {
            float ang = sensorAngles[i];
            Vector3 dir = Quaternion.Euler(0f, ang, 0f) * CorrectedForward;


            bool hit = Physics.Raycast(pivotPos, dir, sensorDistance, obstacleLayerMask);
            sensorCountFront[i] = UpdateHitCount(sensorCountFront[i], hit);
            sensorHitFront[i] = (sensorCountFront[i] >= hitRequiredFrames);
            if (hit)
            {
                RaycastHit hitInfo;
                if (Physics.Raycast(pivotPos, dir, out hitInfo, sensorDistance, obstacleLayerMask))
                    sensorDistFront[i] = hitInfo.distance;
            }
            else
            {
                sensorDistFront[i] = sensorDistance;
            }
        }
    }
    private void PerformSensorDetectionRear()
    {
        if (runkoBody == null || sensorAngles == null || sensorAngles.Length == 0)
            return;
        Transform rearRef = GetRearRayRef();
        Vector3 rearFwd = rearRef.rotation * Quaternion.Euler(forwardCorrectionEuler) * Vector3.forward;
        Vector3 pivotPos = rearRef.position - rearRef.right * rearPivotZ + rearRef.forward * rearPivotHeight;
        for (int i = 0; i < sensorAngles.Length; i++)
        {
            float ang = sensorAngles[i];
            Vector3 dir = Quaternion.Euler(0f, ang + 180f, 0f) * rearFwd;



            bool hit = Physics.Raycast(pivotPos, dir, sensorDistance, obstacleLayerMask);
            sensorCountRear[i] = UpdateHitCount(sensorCountRear[i], hit);
            sensorHitRear[i] = (sensorCountRear[i] >= hitRequiredFrames);
            if (hit)
            {
                RaycastHit hitInfo;
                if (Physics.Raycast(pivotPos, dir, out hitInfo, sensorDistance, obstacleLayerMask))
                    sensorDistRear[i] = hitInfo.distance;
            }
            else
            {
                sensorDistRear[i] = sensorDistance;
            }
        }
    }

    private Transform GetRearRayRef()
    {
        // 只找一次，避免每帧递归查找 + Debug.Log 爆炸
        if (!_rearRayRefSearched)
        {
            _rearRayRefSearched = true;
            _rearRayRefCached = FindDeepChildCI(transform, trailerCubeName); // 大小写不敏感
        }

        // 找不到就退回车体
        if (_rearRayRefCached) return _rearRayRefCached;
        if (runkoBody) return runkoBody.transform;
        return transform;
    }
    private int UpdateHitCount(int oldCount, bool hit)
    {
        int newCount = oldCount;
        if (hit) newCount++;
        else newCount -= noHitReducePerFrame;
        return (newCount < 0) ? 0 : newCount;
    }
    #endregion

    #region === Escape Reverse Mode: Sensor-based Steering ===
    private float ComputeEscapeSteeringAngle()
    {
        Vector3 baseDir = CorrectedForward;
        Vector2 baseDir2D = new Vector2(baseDir.x, baseDir.z).normalized;
        Vector2 repVec = Vector2.zero;
        int n = sensorAngles.Length;
        for (int i = 0; i < n; i++)
        {
            if (sensorHitRear[i] && sensorDistRear[i] < safeDistance)
            {
                float w = (safeDistance - sensorDistRear[i]) / safeDistance;
                float repMag = repulsionCoefficient * (1f / Mathf.Max(sensorDistRear[i], 0.1f) - 1f / safeDistance) * w;
                Vector3 sensorDir3D = Quaternion.Euler(0f, sensorAngles[i], 0f) * baseDir;
                repVec += -repMag * new Vector2(sensorDir3D.x, sensorDir3D.z).normalized;
            }
        }
        for (int i = 0; i < n; i++)
        {
            if (sensorHitFront[i] && sensorDistFront[i] < safeDistance)
            {
                float w = (safeDistance - sensorDistFront[i]) / safeDistance;
                float repMag = repulsionCoefficient * (1f / Mathf.Max(sensorDistFront[i], 0.1f) - 1f / safeDistance) * w;
                Vector3 sensorDir3D = Quaternion.Euler(0f, sensorAngles[i], 0f) * baseDir;
                repVec += -0.5f * repMag * new Vector2(sensorDir3D.x, sensorDir3D.z).normalized;
            }
        }
        if (repVec.magnitude < 0.001f)
        {
            float leftSum = 0f, rightSum = 0f;
            int leftCount = 0, rightCount = 0;
            for (int i = 0; i < n; i++)
            {
                if (sensorAngles[i] < 0) { leftSum += sensorDistRear[i]; leftCount++; }
                else if (sensorAngles[i] > 0) { rightSum += sensorDistRear[i]; rightCount++; }
            }
            float avgLeft = (leftCount > 0) ? leftSum / leftCount : sensorDistance;
            float avgRight = (rightCount > 0) ? rightSum / rightCount : sensorDistance;
            return (avgLeft > avgRight) ? -maxSteerAngle : maxSteerAngle;
        }
        repVec.Normalize();
        /*float angle = Vector2.SignedAngle(baseDir2D, repVec);
        if (escapeReverseMode)
            angle = -angle;
        return Mathf.Clamp(angle, -maxSteerAngle, maxSteerAngle);*/

        Vector2 refDir = escapeReverseMode ? -baseDir2D : baseDir2D;
        float angle = Vector2.SignedAngle(refDir, repVec);
        return Mathf.Clamp(angle, -maxSteerAngle, maxSteerAngle);
    }
    #endregion

    #region === Desired Angle Computation ===
    private float ComputeDesiredAngle(Vector2 pos2D)
    {

        Vector2 temporaryTarget = destination2D; // 默认目标
        if (plannedPath != null && plannedPath.Count > 0 && currentWaypointIndex < plannedPath.Count)
        {
            temporaryTarget = plannedPath[currentWaypointIndex];
            Vector2 currentPos2D = new Vector2(runkoBody.transform.position.x, runkoBody.transform.position.z);
            if (Vector2.Distance(currentPos2D, temporaryTarget) < 2f) // 当距离小于阈值时，切换到下一个路径点
            {
                currentWaypointIndex++;
                if (currentWaypointIndex < plannedPath.Count)
                    temporaryTarget = plannedPath[currentWaypointIndex];
                else
                    temporaryTarget = destination2D;
            }
        }

        Vector2 targetVec = (temporaryTarget - pos2D).normalized;
        Vector3 baseDir = CorrectedForward;
        Vector2 baseDir2D = new Vector2(baseDir.x, baseDir.z).normalized;
        Vector2 repulsiveVec = Vector2.zero;
        int n = sensorAngles.Length;
        // 前传感器
        for (int i = 0; i < n; i++)
        {
            if (sensorHitFront[i] && sensorDistFront[i] < safeDistance)
            {
                float w = (safeDistance - sensorDistFront[i]) / safeDistance;
                float repMag = repulsionCoefficient * (1f / Mathf.Max(sensorDistFront[i], 0.1f) - 1f / safeDistance) * w;
                Vector3 sensorDir3D = Quaternion.Euler(0f, sensorAngles[i], 0f) * baseDir;
                repulsiveVec -= repMag * new Vector2(sensorDir3D.x, sensorDir3D.z).normalized;
            }
        }
        // 后传感器
        for (int i = 0; i < n; i++)
        {
            if (sensorHitRear[i] && sensorDistRear[i] < safeDistance)
            {
                float w = (safeDistance - sensorDistRear[i]) / safeDistance;
                float repMag = repulsionCoefficient * (1f / Mathf.Max(sensorDistRear[i], 0.1f) - 1f / safeDistance) * w;
                Vector3 sensorDir3D = Quaternion.Euler(0f, sensorAngles[i], 0f) * baseDir;
                repulsiveVec -= 0.5f * repMag * new Vector2(sensorDir3D.x, sensorDir3D.z).normalized;
            }
        }
        Vector2 combinedVec = (1f - avoidWeight) * targetVec + avoidWeight * repulsiveVec * extraTurnFactor;
        Vector2 truckRepulsion = Vector2.zero;
        if (TruckCommunicationManager.Instance != null)
        {
            foreach (var other in TruckCommunicationManager.Instance.trucks)
            {
                if (other == this) continue;
                Vector2 otherPos = new Vector2(other.runkoBody.transform.position.x, other.runkoBody.transform.position.z);
                float d = Vector2.Distance(pos2D, otherPos);
                Debug.Log($"[TruckDist][ComputeAngle] {carName} => {other.carName} = {d:F2}m");
                if (d < truckAvoidanceDistance && d > 0.01f)
                {
                    float repForce = truckRepulsionCoefficient * (truckAvoidanceDistance - d) / truckAvoidanceDistance;

                    // 我车朝向
                    Vector2 myFwd = new Vector2(CorrectedForward.x, CorrectedForward.z).normalized;

                    // 对方朝向（同一个 rigid 类里，即使 CorrectedForward 是 private 也能访问 other.CorrectedForward）
                    Vector3 otherFwd3 = other.CorrectedForward;
                    Vector2 otherFwd = new Vector2(otherFwd3.x, otherFwd3.z).normalized;

                    Vector2 toOther = (otherPos - pos2D);
                    Vector2 dirToOther = toOther.normalized;

                    // facing: >0 同向；<0 反向
                    float facing = Vector2.Dot(myFwd, otherFwd);

                    // other 是否在我前方
                    float otherInFront = Vector2.Dot(myFwd, dirToOther);

                    // 是否“迎面会车”：两车朝向相反，且互相都把对方看作前方
                    bool headOn =
                        (facing < -0.5f) &&
                        (otherInFront > 0.2f) &&
                        (Vector2.Dot(otherFwd, -dirToOther) > 0.2f);

                    if (headOn)
                    {
                        // 迎面：给强“侧向”绕开（而不是简单往后推）
                        Vector2 left = new Vector2(-myFwd.y, myFwd.x); // 我车左侧单位向量
                        float side = Mathf.Sign(Vector2.SignedAngle(myFwd, dirToOther)); // + 表示对方在左侧
                        Vector2 steerAway = (side > 0f) ? -left : left; // 对方在左 -> 我往右躲
                        truckRepulsion += repForce * steerAway;
                    }
                    else if (facing > 0.5f && otherInFront > 0.2f)
                    {
                        // 同向且对方在前：不要用“前后推开”导致怪走位
                        // 只保留侧向分量（很弱），主要交给速度控制（下一步B）
                        Vector2 away = (pos2D - otherPos).normalized;
                        Vector2 lat = away - Vector2.Dot(away, myFwd) * myFwd; // 去掉纵向分量
                        if (lat.sqrMagnitude > 1e-6f)
                            truckRepulsion += (0.4f * repForce) * lat.normalized;
                    }
                    else
                    {
                        // 其它情况（交叉/侧向接近）：按原来的“推开”即可
                        truckRepulsion += repForce * (pos2D - otherPos).normalized;
                    }
                }

            }
        }
        combinedVec += truckRepulsion;
        if (combinedVec.magnitude < 0.001f)
            combinedVec = targetVec;
        combinedVec.Normalize();
        float deviation = Vector2.Angle(combinedVec, targetVec);
        if (deviation > 90f)
            combinedVec = Vector2.Lerp(combinedVec, targetVec, 0.5f).normalized;
        float sensorAngle = Vector2.SignedAngle(baseDir2D, combinedVec);
        float rearCorrection = 0f;
        if (sensorAngle < 0)
        {
            for (int i = 0; i < n; i++)
            {
                if (sensorHitRear[i] && sensorAngles[i] < 0 && sensorDistRear[i] < safeDistance)
                    rearCorrection += (safeDistance - sensorDistRear[i]) / safeDistance;
            }
        }
        else if (sensorAngle > 0)
        {
            for (int i = 0; i < n; i++)
            {
                if (sensorHitRear[i] && sensorAngles[i] > 0 && sensorDistRear[i] < safeDistance)
                    rearCorrection -= (safeDistance - sensorDistRear[i]) / safeDistance;
            }
        }
        float correctionAngle = rearCorrection * 5f;
        return Mathf.Clamp(sensorAngle + correctionAngle, -maxSteerAngle, maxSteerAngle);
    }
    #endregion

    #region === Tools ===
    // 前向扇区最小距离（只看前传感器）
    private float MinFrontDistSector(float centerDeg, float halfWidthDeg)
    {
        float minD = sensorDistance;
        if (sensorAngles == null) return minD;
        for (int i = 0; i < sensorAngles.Length; i++)
        {
            float a = sensorAngles[i];
            if (Mathf.Abs(Mathf.DeltaAngle(a, centerDeg)) <= halfWidthDeg)
            {
                minD = Mathf.Min(minD, sensorDistFront[i]);
            }
        }
        return minD;
    }

    // 贴墙时限制打角：若左墙近，则不许再向左打角；右同理
    // rigid.cs 原 ClampSteerForSideWalls() 替换
    private float ClampSteerForSideWalls(float desiredSteerDeg)
    {
        float leftMin = MinFrontDistSector(-90f, sectorSideHalfAngle);
        float rightMin = MinFrontDistSector(90f, sectorSideHalfAngle);

        const float wallStop = 1.0f; // ≤1m 视为几乎贴墙
        if (desiredSteerDeg < 0f && leftMin < sideSteerClampDist)
        {
            float t = Mathf.InverseLerp(wallStop, sideSteerClampDist, leftMin);
            desiredSteerDeg *= Mathf.Clamp01(t);     // 距墙越近，左打角越小，但不是 0
        }
        if (desiredSteerDeg > 0f && rightMin < sideSteerClampDist)
        {
            float t = Mathf.InverseLerp(wallStop, sideSteerClampDist, rightMin);
            desiredSteerDeg *= Mathf.Clamp01(t);
        }
        return desiredSteerDeg;
    }

    // 独立模式：直接给世界坐标终点（可选设定期望朝向）
    public void GoToStandalone(Vector3 worldPos, float? desiredHeadingDeg = null)
    {
        operationMode = OperationMode.Standalone;

        ResetPath(true);                // 清路径/锚点等
        Vector2 dest2D = new Vector2(worldPos.x, worldPos.z);
        destination2D = dest2D;

        // 清联合相关的上下文
        _enRouteToPickup = false;
        // _enRouteToDropoff = false; // 需要的话可一并清
        dockingActive = false;

        // 仅在独立模式下生效的“回正/朝向”
        standaloneDesiredHeadingDegOpt = desiredHeadingDeg;
        doingGoalSnap = standaloneEnableGoalSnap;

        // 立刻规划（与 FixedUpdate 的 replan 机制兼容）
        replanTimer = replanInterval;
        if (_globalPlanFrame == Time.frameCount) return;
        _globalPlanFrame = Time.frameCount;
        ReplanPath();
        isDrivingCommand = true;
        hasArrived = false;
        arrivedNotified = false;
        currentWaypointIndex = 0;
        Debug.Log($"[Standalone] dest=({dest2D.x:0.00},{dest2D.y:0.00}), heading=" +
          (standaloneDesiredHeadingDegOpt.HasValue ? $"{standaloneDesiredHeadingDegOpt.Value:0.0}°" : "(auto)"));

    }

    private Vector3 GetVelocityDirection()
    {
        if (runkoBody == null) return Vector3.forward;
        var rb = runkoBody.GetComponent<Rigidbody>();
        if (rb == null) return Vector3.forward;
        Vector3 vel = rb.linearVelocity;
        return (vel.magnitude > minSpeedThreshold) ? vel.normalized : runkoBody.transform.rotation * Quaternion.Euler(forwardCorrectionEuler) * Vector3.forward;
    }
    private Vector3 CorrectedForward
    {
        get
        {
            if (runkoBody == null) return Vector3.forward;
            return runkoBody.transform.rotation * Quaternion.Euler(forwardCorrectionEuler) * Vector3.forward;
        }
    }
    private void StopCar()
    {
        SetFrontAxleAngle(0f);
        SetAllWheelSpeed(0f);

    }
    private void SetFrontAxleAngle(float angleDeg)
    {
        if (frontAxleLockConstraint == null) return;
        var lockCtrl = frontAxleLockConstraint.GetController<LockController>(Constraint.ControllerType.Rotational);
        if (lockCtrl != null)
        {
            lockCtrl.Enable = true;
            lockCtrl.Position = angleDeg * Mathf.Deg2Rad;
        }
    }

    private bool HasContainerOnTruck()
    {
        return GetComponentInChildren<ContainerIdentifier>() != null;
    }
    // rigid.cs (AutoDriveWithReverseAndSlowDown) 内
    

    private void SetAllWheelSpeed(float speed)
    {
        // 0 速不偏置（避免停车时抖动）
        float s = Mathf.Approximately(speed, 0f) ? 0f : speed;

        // 满足下面任一条件 → 应用偏置：前进 +Δ / 倒车 -Δ
        bool standalone = (operationMode == OperationMode.Standalone);
       
        if ((standalone || loaded) && !Mathf.Approximately(s, 0f))
        {
            float delta = (s > 0f ? +standaloneOrLoadedDelta : -standaloneOrLoadedDelta);
            s += delta;
        }

        foreach (var c in speedConstraints)
        {
            if (c == null) continue;
            var speedCtrl = c.GetController<TargetSpeedController>();
            if (speedCtrl != null)
            {
                speedCtrl.Enable = true;
                speedCtrl.Speed = s;
            }
        }
    }
    private float SmoothSteeringAngle(float currentAngle, float desiredAngle)
    {
        float delta = desiredAngle - currentAngle;
        float factor = escapeReverseMode ? 1.0f : steeringSmoothing;
        float maxDelta = maxSteeringStep * factor;
        return currentAngle + Mathf.Clamp(delta, -maxDelta, maxDelta);
    }

    // === 从 B/A 起重机读取期望斜率：优先集装箱(左右参照点)，否则爪子(左右抓手) ===
    // === 从起重机读取斜率：优先容器(左右参照点)，否则爪子(左右抓手)；只用世界坐标 ===
    // 增加 preferGripper：true=优先爪子，false=保持原先优先container 的策略
    private bool TryComputeCraneGripperHeading(int craneID, out float headingDeg)
    {
        headingDeg = 0f;

        // 取起重机对象
        if (CentralDispatcher.Instance == null ||
            !CentralDispatcher.Instance.TryGetCrane(craneID, out var crane))
            return false;

        Transform L = null, R = null;
        string src = "?";

        // ★ 关键：A 机优先容器；B 机优先爪子（不改函数签名/调用点）
        bool preferGripper = (crane.craneClass == CraneAutoOperationManager.CraneClass.B);

        if (preferGripper)
        {
            if (crane.leftGripperRef && crane.rightGripperRef)
            { L = crane.leftGripperRef; R = crane.rightGripperRef; src = "GRIPPER"; }
            else if (crane.leftContainerRef && crane.rightContainerRef)
            { L = crane.leftContainerRef; R = crane.rightContainerRef; src = "CONTAINER"; }
            else return false;
        }
        else
        {
            if (crane.leftContainerRef && crane.rightContainerRef)
            { L = crane.leftContainerRef; R = crane.rightContainerRef; src = "CONTAINER"; }
            else if (crane.leftGripperRef && crane.rightGripperRef)
            { L = crane.leftGripperRef; R = crane.rightGripperRef; src = "GRIPPER"; }
            else return false;
        }

        // 计算朝向（世界坐标）
        Vector3 d = R.position - L.position;
        if (d.sqrMagnitude < 1e-6f) return false;

        headingDeg = Mathf.Atan2(d.z, d.x) * Mathf.Rad2Deg;

        // 取与当前车头最近的平行方向（避免 180° 反向）
        Vector2 fwd2D = new Vector2(CorrectedForward.x, CorrectedForward.z).normalized;
        float now = Mathf.Atan2(fwd2D.y, fwd2D.x) * Mathf.Rad2Deg;
        float a = Mathf.Abs(Mathf.DeltaAngle(now, headingDeg));
        float b = Mathf.Abs(Mathf.DeltaAngle(now, headingDeg + 180f));
        if (b < a) headingDeg += 180f;

        Debug.Log($"[PrefHeading] crane={craneID}, class={crane.craneClass}, src={src}, hdg={headingDeg:F1}°");
        return true;
    }

    #endregion

    #region === OnDrawGizmos ===
    private void OnDrawGizmos()
    {
        if (runkoBody == null || sensorAngles == null || sensorAngles.Length == 0)
            return;
        Vector3 frontPivot = runkoBody.transform.position + CorrectedForward * frontPivotZ + runkoBody.transform.forward * frontPivotHeight;
        for (int i = 0; i < sensorAngles.Length; i++)
        {
            float ang = sensorAngles[i];
            Vector3 dir = Quaternion.Euler(0f, ang, 0f) * CorrectedForward;



            bool hit = Physics.Raycast(frontPivot, dir, sensorDistance, obstacleLayerMask);
            Gizmos.color = hit ? Color.red : Color.green;
            Gizmos.DrawLine(frontPivot, frontPivot + dir * sensorDistance);
        }
        Transform rearRef = GetRearRayRef();
        Vector3 rearFwd = rearRef.rotation * Quaternion.Euler(forwardCorrectionEuler) * Vector3.forward;
        Vector3 rearPivot = rearRef.position - rearRef.right * rearPivotZ + rearRef.forward * rearPivotHeight;
        for (int i = 0; i < sensorAngles.Length; i++)
        {
            float ang = sensorAngles[i];
            Vector3 dir = Quaternion.Euler(0f, ang + 180f, 0f) * rearFwd;



            bool hit = Physics.Raycast(rearPivot, dir, sensorDistance, obstacleLayerMask);
            Gizmos.color = hit ? Color.red : Color.cyan;
            Gizmos.DrawLine(rearPivot, rearPivot + dir * sensorDistance);
        }
        //
        //if (carLength > 0f && carWidth > 0f)
        //{
        // Gizmos.matrix = runkoBody.transform.localToWorldMatrix;
        // Gizmos.color = new Color(1f, 1f, 0f, 0.3f);
        // Gizmos.DrawWireCube(new Vector3(0f, 0.5f, 0f), new Vector3(carWidth, 1f, carLength));
        // Gizmos.matrix = Matrix4x4.identity;
        //}

        Vector2 gridOrigin = new Vector2(-20f, -20f);
        int gridWidth = 200;   // 从 -200 到 200，宽度400
        int gridHeight = 150;  // 同样，垂直方向400个单元
        float cellSize = 2.5f;

        if (grid != null)
        {

            /*
            for (int x = 0; x < grid.width; x++)
            {
                for (int y = 0; y < grid.height; y++)
                {
                    Vector2 cellCenter = grid.GridToWorld(new Vector2Int(x, y));
                    Vector3 pos = new Vector3(cellCenter.x, 34f, cellCenter.y);
                    Gizmos.color = grid.nodes[x, y].walkable ? Color.green : Color.red;
                    Gizmos.DrawCube(pos, new Vector3(cellSize * 0.9f, 0.2f, cellSize * 0.9f));
                }
            }

            // 绘制网格线
            Gizmos.color = Color.black;
            for (int x = 0; x <= grid.width; x++)
            {
                Vector3 start = new Vector3(gridOrigin.x + x * cellSize, 34f, gridOrigin.y);
                Vector3 end = new Vector3(gridOrigin.x + x * cellSize, 34f, gridOrigin.y + grid.height * cellSize);
                Gizmos.DrawLine(start, end);
            }
            for (int y = 0; y <= grid.height; y++)
            {
                Vector3 start = new Vector3(gridOrigin.x, 34f, gridOrigin.y + y * cellSize);
                Vector3 end = new Vector3(gridOrigin.x + grid.width * cellSize, 34f, gridOrigin.y + y * cellSize);
                Gizmos.DrawLine(start, end);
            }
            */
            float h = map2Dplane ? 24f : 34f;
            // 绘制规划路径
            if (plannedPath != null && plannedPath.Count > 0)
            {
                Gizmos.color = GetPathColorForThisTruck();
                for (int i = 0; i < plannedPath.Count - 1; i++)
                {
                    Vector3 p1 = new Vector3(plannedPath[i].x, h, plannedPath[i].y);
                    Vector3 p2 = new Vector3(plannedPath[i + 1].x, h, plannedPath[i + 1].y);
                    Gizmos.DrawLine(p1, p2);
                }
            }

        }
        // 不同车辆的路径颜色



    }
    #endregion

    #region === Online Learning ===
    private void AddLearningRecord(float distToGoal)
    {
        int n = sensorAngles.Length;
        float[] x = new float[n * 6 + 3];
        int idx = 0;
        for (int i = 0; i < n; i++)
        {
            x[idx++] = sensorAngles[i];
            x[idx++] = sensorDistFront[i];
            float dFront = sensorDistFront[i] - prevSensorDistFront[i];
            x[idx++] = dFront;
        }
        for (int i = 0; i < n; i++)
        {
            x[idx++] = sensorAngles[i];
            x[idx++] = sensorDistRear[i];
            float dRear = sensorDistRear[i] - prevSensorDistRear[i];
            x[idx++] = dRear;
        }
        x[idx++] = distToGoal;
        float dd = distToGoal - oldGoalDist;
        x[idx++] = dd;
        x[idx++] = accumulatedTime;
        var rec = new LearningData() { x = x, target = new float[2] };
        float leftSum = 0f, rightSum = 0f;
        int leftCount = 0, rightCount = 0;
        for (int i = 0; i < n; i++)
        {
            if (sensorAngles[i] < 0)
            {
                leftSum += sensorDistFront[i] + sensorDistRear[i];
                leftCount += 2;
            }
            else if (sensorAngles[i] > 0)
            {
                rightSum += sensorDistFront[i] + sensorDistRear[i];
                rightCount += 2;
            }
        }
        float avgLeft = (leftCount > 0) ? leftSum / leftCount : sensorDistance;
        float avgRight = (rightCount > 0) ? rightSum / rightCount : sensorDistance;
        float finalDelta = (avgRight - avgLeft);
        rec.target[0] = mlLearningRate * finalDelta * (1f + accumulatedTime * 0.01f);
        rec.target[1] = mlLearningRate * 2f * finalDelta * (1f + accumulatedTime * 0.01f);
        if (enableGroupLearning && TruckCommunicationManager.Instance != null)
            TruckCommunicationManager.Instance.AddLearningSample(rec);
        else if (enableNNLearning)
        {
            // 限制内存中学习数据的最大数量，超过后移除最老的记录
            int maxMemorySamples = 100;
            if (learningDataList.Count >= maxMemorySamples)
                learningDataList.RemoveAt(0);
            learningDataList.Add(rec);
        }
        oldGoalDist = distToGoal;
    }
    private void MaybeTrainLearning()
    {
        if (enableGroupLearning && TruckCommunicationManager.Instance != null)
        {
            if (TruckCommunicationManager.Instance.GetLearningSampleCount() >= sampleThreshold)
            {
                TruckCommunicationManager.Instance.TrainGlobalModel();
                avoidWeight = TruckCommunicationManager.Instance.globalAvoidWeight;
                extraTurnFactor = TruckCommunicationManager.Instance.globalExtraTurnFactor;
            }
        }
        else if (enableNNLearning)
        {
            if (learningDataList.Count >= sampleThreshold)
            {
                TrainLearningModel();
                learningDataList.Clear();
            }
        }
    }
    private void TrainLearningModel()
    {
        Debug.Log($"[ML - {carName}] Training with {learningDataList.Count} samples");
        foreach (var rec in learningDataList)
            nn.Train(rec.x, rec.target);
        float[] avgPred = new float[2];
        for (int i = 0; i < learningDataList.Count; i++)
        {
            float[] pred = nn.Forward(learningDataList[i].x);
            avgPred[0] += pred[0];
            avgPred[1] += pred[1];
        }
        avgPred[0] /= learningDataList.Count;
        avgPred[1] /= learningDataList.Count;
        avoidWeight += avgPred[0];
        extraTurnFactor += avgPred[1];
        avoidWeight = Mathf.Clamp(avoidWeight, 0.2f, 1f);
        extraTurnFactor = Mathf.Clamp(extraTurnFactor, 5f, 20f);
        Debug.Log($"[ML - {carName}] after train => avoidWeight={avoidWeight:F2}, extraTF={extraTurnFactor:F2}");
        // 保存关键记忆参数，防止每次重启时丢失
        PlayerPrefs.SetFloat("avoidWeight", avoidWeight);
        PlayerPrefs.SetFloat("extraTurnFactor", extraTurnFactor);
        PlayerPrefs.Save();
    }
    void OnGUI()
    {
        int offsetY = 0;
        if (TruckCommunicationManager.Instance != null)
        {
            // 获取当前车辆在列表中的索引
            int index = TruckCommunicationManager.Instance.trucks.IndexOf(this);
            offsetY = index * 40;  // 每辆车垂直偏移40个像素（可根据需要调整）
        }
        // 创建一个自定义的样式
        GUIStyle customStyle = new GUIStyle(GUI.skin.label);
        customStyle.normal.textColor = Color.green;   // 设置文本颜色为绿色
        customStyle.fontSize = 16;                      // 设置字体大小
        GUI.Label(new Rect(10, 10 + offsetY, 300, 20), $"[{carName}] Time: {totalSimulationTime:F2}s", customStyle);
        GUI.Label(new Rect(10, 30 + offsetY, 300, 20), $"[{carName}] Obstacle Avoidance Count: {obstacleAvoidanceCount}", customStyle);






    }
    private List<Vector2> ResampleByStep(List<Vector2> path, float step)
    {
        if (path == null || path.Count < 2) return path;
        List<Vector2> outPts = new List<Vector2>();
        outPts.Add(path[0]);
        float carry = 0f;
        for (int i = 0; i < path.Count - 1; i++)
        {
            Vector2 a = path[i], b = path[i + 1];
            float L = Vector2.Distance(a, b);
            Vector2 dir = (b - a).normalized;
            float dist = carry;
            while (dist + step <= L + 1e-4f)
            {
                outPts.Add(a + (dist + step) * dir);
                dist += step;
            }
            carry = L - dist;
        }
        if (outPts[outPts.Count - 1] != path[path.Count - 1])
            outPts.Add(path[path.Count - 1]);
        return outPts;
    }

    private List<Vector2> ChaikinSmooth(List<Vector2> path, int iterations, float w = 0.6f)
    {
        if (path == null || path.Count < 3) return path;
        List<Vector2> cur = new List<Vector2>(path);
        for (int it = 0; it < iterations; it++)
        {
            List<Vector2> nxt = new List<Vector2>();
            nxt.Add(cur[0]);
            for (int i = 0; i < cur.Count - 1; i++)
            {
                Vector2 p = cur[i];
                Vector2 q = cur[i + 1];
                Vector2 p1 = Vector2.Lerp(p, q, w * 0.25f);
                Vector2 p2 = Vector2.Lerp(p, q, 1f - w * 0.25f);
                nxt.Add(p1); nxt.Add(p2);
            }
            nxt.Add(cur[cur.Count - 1]);
            cur = nxt;
        }
        return cur;
    }

    private float CurvatureAt(int idx)
    {
        if (plannedPath == null || plannedPath.Count < 3) return 0f;
        int i0 = Mathf.Clamp(idx - 1, 0, plannedPath.Count - 1);
        int i1 = Mathf.Clamp(idx, 0, plannedPath.Count - 1);
        int i2 = Mathf.Clamp(idx + 1, 0, plannedPath.Count - 1);
        Vector2 a = plannedPath[i1] - plannedPath[i0];
        Vector2 b = plannedPath[i2] - plannedPath[i1];
        if (a.sqrMagnitude < 1e-6f || b.sqrMagnitude < 1e-6f) return 0f;
        float ang = Vector2.Angle(a, b);         // 0~180
        return ang;
    }

    public void GoToStaging(Vector3 worldPos)
    {
        Debug.Log($"[Truck {carName}] GoToStaging -> {worldPos}");

        _goingToStaging = true;
        _enRouteToPickup = false;

        ResetPath(true);
        SetDestination(new Vector2(worldPos.x, worldPos.z));
    }
    public void GoToStagingWithLoad(Vector3 worldPos)
    {
        Debug.Log($"[Truck {carName}] GoToStagingWithLoad -> {worldPos}");

        _goingToStaging = true;
        _goingToStagingWithLoad = true;  // 标记是带货的
        _enRouteToPickup = false;

        ResetPath(true);
        SetDestination(new Vector2(worldPos.x, worldPos.z));
    }

    public void GoToPickup(Vector3 worldPos, int craneID)
    {
        if (operationMode == OperationMode.Standalone)
        {
            GoToStandalone(worldPos, null);
            return;
        }

        // ★ 取消去中转站
        _goingToStaging = false;

        _enRouteToPickup = true;
        ResetPath(true);
        _assignedCraneID = craneID;
        SetDestination(new Vector2(worldPos.x, worldPos.z));
        SetRouteContext(true, craneID);
        if (TryComputeCraneGripperHeading(craneID, out var hdg))
            Debug.Log($"[Truck {carName}] GoToPickup -> {worldPos}, crane={craneID}");
    }

    public void GoToDropoff(Vector3 worldPos)
    {
        if (operationMode == OperationMode.Standalone)
        {
            GoToStandalone(worldPos, null);
            return;
        }

        // ★ 取消去中转站
        _goingToStaging = false;
        _goingToStagingWithLoad = false;

        _enRouteToPickup = false;
        ResetPath(true);
        SetDestination(new Vector2(worldPos.x, worldPos.z));

        if (CentralDispatcher.Instance != null &&
            CentralDispatcher.Instance.TryGetMappedCraneForTruck(_truckID, out var bId) &&
            TryComputeCraneGripperHeading(bId, out var hdg))
        {
            SetRouteContext(false, bId);
        }
        Debug.Log($"[Truck {carName}] GoToDropoff -> {worldPos}");
    }

    // —— 到达终点（统一入口）——
    private bool arrivedNotified = false;

    private void ArriveNow()
    {
        // 1) 物理刹停
        StopCar();

        isDrivingCommand = false;
        hasArrived = true;
        TruckCommunicationManager.Instance?.ReportTaskCompleted(this);

        arrivedNotified = true;

        // ★ 检查是否到达中转站
        if (_goingToStaging)
        {

            bool wasWithLoad = _goingToStagingWithLoad;
            _goingToStaging = false;
            _goingToStagingWithLoad = false;
            Debug.Log($"[Truck {carName}] Arrived at STAGING");

            if (wasWithLoad)
            {
                // 带货到达中转站，等待 B 分配
                Debug.Log($"[Truck {carName}] Arrived at STAGING (with load, waiting for B)");
                // 不需要通知，因为卡车已经在 pendingDropoffs 队列中
            }
            else
            {
                // 空载到达中转站
                Debug.Log($"[Truck {carName}] Arrived at STAGING (empty)");
                if (CentralDispatcher.Instance != null)
                {
                    CentralDispatcher.Instance.NotifyTruckArrivedAtStaging(_truckID);
                }
            }
            return;  // 不触发 pickup/dropoff 事件
        }

        Debug.Log($"[Truck {carName}] Arrived at {(_enRouteToPickup ? "PICKUP" : "DROPOFF")}");
        DumpKPIToCsv();

        if (_truckID < 0)
        {
            Debug.LogError($"[Truck {carName}] ArriveNow but _truckID invalid: {_truckID}");
        }
        else
        {
            if (_enRouteToPickup)
            {
                OnArrivedAtPickup?.Invoke(_truckID);
                Debug.Log($"[Truck {carName}] Fired OnArrivedAtPickup({_truckID})");
            }
            else
            {
                OnArrivedAtDropoff?.Invoke(_truckID);
                Debug.Log($"[Truck {carName}] Fired OnArrivedAtDropoff({_truckID})");
            }
        }


        // 3.5) 计算本次任务的统计误差（仅使用稳定跟踪阶段的采样）
        if (kpiSampleCount > 0)
        {
            meanLatErr = kpiLatSum / kpiSampleCount;
            meanHeadErr = kpiHeadSum / kpiSampleCount;
            maxLatErr = kpiLatMax;
            maxHeadErr = kpiHeadMax;
            rmsLatErr = Mathf.Sqrt(kpiLatSqSum / kpiSampleCount);
            rmsHeadErr = Mathf.Sqrt(kpiHeadSqSum / kpiSampleCount);

            // 简单综合评分：各项归一化后加权和（你可以在论文里说明权重怎么选）
            float normLat = rmsLatErr / 1.0f;  // 1m 以内视为比较好
            float normHead = rmsHeadErr / 10.0f; // 10° 以内视为比较好
            trackingScore = 0.5f * normLat + 0.5f * normHead;
        }
        else
        {
            // 没有有效样本，全部置零
            meanLatErr = maxLatErr = 0f;
            meanHeadErr = maxHeadErr = 0f;
            rmsLatErr = rmsHeadErr = 0f;
            trackingScore = 0f;
        }


        // 4) 清路径与“回正/微挪”运行态（防止残留影响下个任务）
        ResetPath(true);             // 清 plannedPath / 索引
        doingGoalSnap = false;
        goalSnapHasHeading = false;
        dockingActive = false;
        dockingCollinearCount = 0;

        // 5) 清路由上下文
        _enRouteToPickup = false;
        _hasPreferredHeading = false;
        _assignedCraneID = -1;
        standaloneDesiredHeadingDegOpt = null;

    }

    // 把本次实验的数据追加到 CSV 文件
    private void DumpKPIToCsv()
    {
        // 保护：避免除零
        float meanLatErr = (kpiErrSamples > 0) ? (kpiLatErrSum / kpiErrSamples) : 0f;
        float meanHeadErr = (kpiErrSamples > 0) ? (kpiHeadErrSum / kpiErrSamples) : 0f;
        float minDist = (kpiMinInterTruckDist == float.MaxValue) ? 0f : kpiMinInterTruckDist;
        float rmsLatErr = (kpiErrSamples > 0) ? Mathf.Sqrt(kpiLatErrSqSum / kpiErrSamples) : 0f;
        float rmsHeadErr = (kpiErrSamples > 0) ? Mathf.Sqrt(kpiHeadErrSqSum / kpiErrSamples) : 0f;

        string sceneName = SceneManager.GetActiveScene().name;
        string dir = Path.Combine(Application.persistentDataPath, "TruckLogs");
        if (!Directory.Exists(dir))
            Directory.CreateDirectory(dir);

        string filePath = Path.Combine(dir, "kpi_log.csv");
        bool exists = File.Exists(filePath);

        using (var sw = new StreamWriter(filePath, true))
        {
            if (!exists)
            {
                sw.WriteLine("dateTime,scene,experimentTag,carName," +
                             "travelTime,pathLength,obstacleAvoidCount," +
                             "conflictEvents,conflictStopTime,minInterTruckDist," +
                             "meanLatErr,maxLatErr,meanHeadErr,maxHeadErr," +
                             "rmsLatErr, rmsHeadErr");
            }

            string line = string.Format(
                "{0},{1},{2},{3},{4:F2},{5:F2},{6},{7},{8:F2},{9:F2},{10:F3},{11:F3},{12:F3},{13:F3},{14:F3},{15:F3}",
                System.DateTime.Now.ToString("O"),
                sceneName,
                experimentTag,
                carName,
                totalSimulationTime,
                kpiPathLength,
                obstacleAvoidanceCount,
                kpiConflictEvents,
                kpiConflictStopTime,
                minDist,
                meanLatErr,
                kpiLatErrMax,
                meanHeadErr,
                kpiHeadErrMax,
                rmsLatErr,
                rmsHeadErr
            );
            sw.WriteLine(line);
        }

        Debug.Log($"[KPI] {carName} wrote KPI log to {filePath}");
    }



    // === KPI: 路径跟踪误差统计（不影响控制，只统计） ===
    // === KPI: 路径跟踪误差统计（不影响控制，只统计） ===
    private void UpdateTrackingKPI(float latErrLocal, float headingErrDeg, float distToDest, float forwardSpeed)
    {
        // 0) 双保险：如果外层没激活，就直接不计
        if (!kpiTrackingActive)
            return;
        

        // ---------- B. 原来的“稳态 KPI”过滤 + 统计，保持不变 ----------
        // 1) 只在“正常前进 + 有路径 + 非倒车/非冲突”阶段统计
        if (escapeReverseMode || reverseDueToProgressFailure || reverseafterfinalapproach)
            return;
        if (doingGoalSnap || dockingActive)
            return;
        if (inConflictState)                // ★ 新增：车间冲突让路阶段不计
            return;

        // 2) 过滤起步 / 减速等非稳态
        if (forwardSpeed < 1.0f)           // 比之前 0.5 再苛刻一点，只算 >1 m/s
            return;

        // 使用已有参数，靠近终点/回正阶段不计
        if (distToDest < kpiStopNearGoalDist)
            return;

        // 3) 误差本身太大时认为是“瞬态”，也不计（只统计稳态 tracking）
        float latAbs = Mathf.Abs(latErrLocal);
        float headAbs = Mathf.Abs(headingErrDeg);

        // 例如：横向偏差 >5 m 或 航向误差 >45° 的样本直接丢弃
        if (latAbs > 5f || headAbs > 20f)
            return;

        // 用一个截断后的航向误差参与统计，避免个别尖峰把 RMS/Max 拉爆
        float headForStat = Mathf.Clamp(headAbs, 0f, 20f);

        // 4) 新 KPI 累积量（写入 CSV 的这一套）
        kpiLatErrSum += latAbs;
        kpiHeadErrSum += headForStat;
        kpiLatErrSqSum += latAbs * latAbs;
        kpiHeadErrSqSum += headForStat * headForStat;

        if (latAbs > kpiLatErrMax) kpiLatErrMax = latAbs;
        if (headForStat > kpiHeadErrMax) kpiHeadErrMax = headForStat;

        kpiErrSamples++;

        // 5) 同时驱动旧的那一套（ArriveNow 里用来算 mean/max/rms 和 trackingScore）
        kpiLatSum += latAbs;
        kpiHeadSum += headForStat;
        kpiLatSqSum += latAbs * latAbs;
        kpiHeadSqSum += headForStat * headForStat;

        if (latAbs > kpiLatMax) kpiLatMax = latAbs;
        if (headForStat > kpiHeadMax) kpiHeadMax = headForStat;

        kpiSampleCount++;
        LogFullTrackingSample(latAbs, headAbs);

    }
    private void EnsureFullKpiWriter()
    {
        if (fullKpiWriter != null) return;

        string sceneName = SceneManager.GetActiveScene().name;
        string dateStr = System.DateTime.Now.ToString("yyyyMMdd_HHmmss");

        string dir = Path.Combine(Application.persistentDataPath, "KPI");
        Directory.CreateDirectory(dir);

        fullKpiFilePath = Path.Combine(
            dir,
            $"fullTracking_{sceneName}_{experimentTag}_{dateStr}.csv"
        );

        Debug.Log($"[KPI] full tracking log path = {fullKpiFilePath}");

        bool needHeader = !File.Exists(fullKpiFilePath);
        fullKpiWriter = new StreamWriter(fullKpiFilePath, true, System.Text.Encoding.UTF8);

        if (needHeader)
        {
            fullKpiWriter.WriteLine("time,scene,experiment,carName,latErr,headErr");
            fullKpiWriter.Flush();
        }
    }
    private void LogFullTrackingSample(float latErrAbs, float headErrAbs)
    {
        EnsureFullKpiWriter();

        float t = totalSimulationTime;   // 也可以用 Time.time
        string sceneName = SceneManager.GetActiveScene().name;

        fullKpiWriter.WriteLine(
            $"{t:F2},{sceneName},{experimentTag},{carName},{latErrAbs:F3},{headErrAbs:F3}"
        );
    }
    private void OnDestroy()
    {
        if (fullKpiWriter != null)
        {
            fullKpiWriter.Flush();
            fullKpiWriter.Close();
            fullKpiWriter = null;
        }
    }

    #endregion

    public float CurrentSteeringAngle { get { return currentSteeringAngle; } }

}




