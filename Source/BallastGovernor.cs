using System;
using System.Collections.Generic;
using UnityEngine;

namespace Ballast
{
    public class BallastWakeHook : MonoBehaviour
    {
        public PersonBehaviour OwnerPerson;
        public Rigidbody2D OwnerRb;

        private static readonly ContactPoint2D[] _contacts = new ContactPoint2D[8];

        private void WakeOwner()
        {
            if (BallastGovernor.Instance != null && OwnerPerson != null)
                BallastGovernor.Instance.WakeFrozenPerson(OwnerPerson);
        }

        private void OnCollisionEnter2D(Collision2D collision)
        {
            HandleCollisionImpact(collision, 0.45f);
        }

        private void OnCollisionStay2D(Collision2D collision)
        {
            HandleCollisionImpact(collision, 2.25f);
        }

        private void HandleCollisionImpact(Collision2D collision, float minRelVelSq)
        {
            if (BallastGovernor.Instance == null || collision == null) return;
            if (collision.relativeVelocity.sqrMagnitude <= minRelVelSq) return;

            Rigidbody2D myRb = OwnerRb != null ? OwnerRb : GetComponent<Rigidbody2D>();
            Rigidbody2D otherRb = collision.rigidbody;
            bool otherDynamic = (otherRb != null && otherRb.bodyType == RigidbodyType2D.Dynamic);
            bool wasKinematic = (myRb != null && myRb.bodyType == RigidbodyType2D.Kinematic);

            // In Unity/Box2D, a single dynamic object hitting multiple limbs of a frozen corpse dispatches
            // OnCollisionEnter2D sequentially. The first limb switches all limbs to Dynamic, so subsequent
            // limbs in the same PhysicsFixedTick must still transfer their Kinematic-solved normalImpulse.
            bool multiLimbSameHit = (!wasKinematic && otherDynamic && OwnerPerson != null &&
                BallastGovernor.Instance.WasPersonCollisionWokenBy(OwnerPerson, otherRb.GetInstanceID()));

            if (wasKinematic || multiLimbSameHit)
            {
                int count = collision.GetContacts(_contacts);
                Vector2 relVel = collision.relativeVelocity;

                if (wasKinematic)
                {
                    if (otherDynamic && OwnerPerson != null)
                        BallastGovernor.Instance.MarkPersonCollisionWake(OwnerPerson, otherRb.GetInstanceID());
                    WakeOwner();
                }

                if (myRb != null && myRb.bodyType == RigidbodyType2D.Dynamic && count > 0)
                {
                    float myMass = Mathf.Max(0.001f, myRb.mass);
                    float otherMass = otherDynamic ? Mathf.Max(0.001f, otherRb.mass) : 0f;
                    float scale = otherDynamic ? (myMass / (myMass + otherMass)) : 1f;
                    Vector2 myCom = myRb.worldCenterOfMass;

                    // Clamp total transferred impulse to the physical momentum lost by otherRb
                    // (Unity 2020.3 Box2D ContactPoint2D.normalImpulse can over-report against Kinematic bodies).
                    // Orient contact normal along incoming relativeVelocity (other -> me), NOT (myCom - c.point),
                    // because a fast dynamic box can overlap past a thin limb's center of mass and invert the normal 180 deg.
                    float totalNormImp = 0f;
                    Vector2 avgNormal = Vector2.zero;
                    for (int i = 0; i < count; i++)
                    {
                        float ni = _contacts[i].normalImpulse;
                        if (ni <= 0.001f) continue;
                        Vector2 cn = _contacts[i].normal;
                        float rvDot = Vector2.Dot(cn, relVel);
                        if (Mathf.Abs(rvDot) > 1e-4f)
                        {
                            if (rvDot < 0f) cn = -cn;
                        }
                        else if (Vector2.Dot(cn, myCom - _contacts[i].point) < 0f)
                        {
                            cn = -cn;
                        }
                        totalNormImp += ni;
                        avgNormal += cn * ni;
                    }

                    float impClampScale = 1f;
                    if (otherDynamic && totalNormImp > 0.001f)
                    {
                        Vector2 nAvg = avgNormal.sqrMagnitude > 1e-6f ? avgNormal.normalized : Vector2.right;
                        Vector2 dvOther = relVel - otherRb.velocity;
                        float maxImp = otherMass * Mathf.Max(0f, Vector2.Dot(dvOther, nAvg));
                        if (totalNormImp > maxImp)
                            impClampScale = maxImp > 0.001f ? (maxImp / totalNormImp) : 0f;
                    }

                    for (int i = 0; i < count; i++)
                    {
                        ContactPoint2D c = _contacts[i];
                        float normImp = c.normalImpulse * impClampScale;
                        if (normImp <= 0.001f) continue;

                        Vector2 n = c.normal;
                        float rvDot = Vector2.Dot(n, relVel);
                        if (Mathf.Abs(rvDot) > 1e-4f)
                        {
                            if (rvDot < 0f) n = -n;
                        }
                        else if (Vector2.Dot(n, myCom - c.point) < 0f)
                        {
                            n = -n;
                        }

                        float jDyn = normImp * scale;
                        myRb.AddForceAtPosition(n * jDyn, c.point, ForceMode2D.Impulse);

                        if (otherDynamic)
                        {
                            float jCorr = normImp - jDyn;
                            if (jCorr > 0.001f)
                                otherRb.AddForceAtPosition(n * jCorr, c.point, ForceMode2D.Impulse);
                        }
                    }
                }
            }
            else
            {
                WakeOwner();
            }
        }

        private void Shot(Shot shot) { WakeOwner(); }
        private void Stabbed(Stabbing stab) { WakeOwner(); }
        private void Slice() { WakeOwner(); }
        private void Break(Vector2 velocity) { WakeOwner(); }
        private void OnEMPHit() { WakeOwner(); }
        private void Ignite() { WakeOwner(); }
        private void Use(ActivationPropagation activation) { WakeOwner(); }
        private void OnBeforeSerialise() { WakeOwner(); }
    }

    public class BallastDismemberWakeHook : MonoBehaviour
    {
        public PersonBehaviour OwnerPerson;
        public LimbBehaviour Limb;

        private void TriggerWake(bool forceForThisLimb)
        {
            if (BallastGovernor.Instance == null || OwnerPerson == null) return;
            BallastGovernor.Instance.WakeDismemberBleedersForPerson(OwnerPerson, forceForThisLimb ? Limb : null);
        }

        private void OnJointBreak2D(Joint2D brokenJoint)
        {
            if (Limb != null && (brokenJoint == null || brokenJoint == Limb.Joint))
                TriggerWake(true);
            else
                TriggerWake(false);
        }

        private void Slice() { TriggerWake(true); }

        private void OnDisable()
        {
            if (Limb != null && Limb.PhysicalBehaviour != null && Limb.PhysicalBehaviour.isDisintegrated)
                TriggerWake(true);
        }
    }

    public class BallastGovernor : MonoBehaviour
    {
        private class BodyState
        {
            public PhysicalBehaviour Phys;
            public Rigidbody2D Rb;
            public LimbBehaviour Limb;
            public CirculationBehaviour Circulation;
            public SkinMaterialHandler SkinHandler;
            public GForceMeasureBehaviour GForce;
            public GoreStringBehaviour[] GoreStrings;
            public GripBehaviour Grip;
            public bool IsDebris;

            public bool ComponentsCached;
            public ParticleSystem[] Particles;
            public BleedingParticleBehaviour[] Bleeders;
            public BleedingParticleBehaviour[] DismemBleeders;
            public FancyBloodSplatController[] FancyBloods;
            public float[] OriginalBleedRates;
            public float CurrentBleedScale = 1f;
            public bool DismemBleedersStopped;
            public BallastDismemberWakeHook DismemHook;

            public CollisionDetectionMode2D OriginalCollisionMode;
            public bool HasOriginalCollisionMode;
            public bool DowngradedCollision;

            public bool OriginalSimTemp;
            public bool SuspendedSimTemp;
            public bool SuspendedCirculation;
            public bool SuspendedLimb;
            public bool SuspendedSkin;
            public bool SuspendedBleeders;
            public bool SuspendedFancyBlood;
            public bool SuspendedPhys;
            public bool SuspendedGForce;
            public bool SuspendedGoreStrings;
            public bool SuspendedGrip;

            public bool KinematicFrozenByMod;
            public BallastWakeHook WakeHook;
            public bool OffscreenParticlesCulled;
            public bool IdleFxStopped;
            public float DeadSinceTime;
            public bool DeadFxRecached;
        }

        private class FrozenPersonInfo
        {
            public PersonBehaviour Person;
            public float NextSupportCheckTime;
            public float LastRotTime;
            public Vector2 ApproxCenter;
            public bool SuspendedPerson;
        }

        public static BallastGovernor Instance { get; private set; }
        public static bool ActiveAndLoaded { get; private set; }
        public static float LivePressure { get; private set; }
        public static int PhysicsFixedTick { get; private set; }
        public static bool RuntimeHooksActive = false;

        private bool _enabled = true;
        private bool _showHud = false;
        private bool _mtPhysicsActive = false;
        private bool _origMtDefault = false;
        private float _mtLowPressureSince = -1f;

        public bool IsOptimizationEnabled { get { return _enabled; } }
        public bool IsMultithreadingActive { get { return _mtPhysicsActive; } }
        public bool OriginalMultithreadingDefault { get { return _origMtDefault; } }

        private static readonly HashSet<int> _frozenPhysIds = new HashSet<int>();

        public static bool IsPhysFrozen(int physInstanceId)
        {
            return _frozenPhysIds.Count > 0 && _frozenPhysIds.Contains(physInstanceId);
        }

        public void SetOptimizationEnabled(bool enabled)
        {
            if (_enabled == enabled) return;
            _enabled = enabled;
            ActiveAndLoaded = _enabled;
            if (_enabled)
            {
                CaptureOriginalSettings();
                CaptureIterationBaseline();
                try { Physics2D.reuseCollisionCallbacks = true; } catch { }
            }
            else
            {
                RestoreAllObjects();
                RestoreOriginalSettings();
                _pressure = 0f;
                LivePressure = 0f;
                _mtLowPressureSince = -1f;
                _cullFxActive = false;
                _hasActiveWorkLatch = false;
                _hudTextDirty = true;
            }
        }

        public void ForceMultithreadingForTest(bool enable)
        {
            SetMultithreadedPhysics(enable);
        }

        public string GetDiagnosticSummary()
        {
            return string.Format("en={0} mt={1} (origMt={2}) press={3:0.00} bodies={4} frozen={5} iter={6}/{7}(pos={8}) ccd={9} fx={10} deep={11} deb={12}(-{13}) hooks={14}",
                _enabled, _mtPhysicsActive, _origMtDefault, _pressure, _statTotalBodies, _statFrozenBodies,
                _currentVelIter, _origVelIterations, _currentPosIter, _statDowngradedCcd, _statCulledFx,
                _statDeepSlept, _statActiveDebris, _statCleanedDebris, RuntimeHooksActive);
        }

        private PhysicsJobOptions2D _origJobOptions;
        private bool _origReuseCollisionCallbacks = true;
        private int _origVelIterations;
        private int _origPosIterations;
        private float _origPosToVelRatio = 1.0f;
        private float _origTimeToSleep;
        private float _origLinearSleepTol;
        private float _origAngularSleepTol;
        private float _origDynamicSqrdThreshold;
        private bool _capturedOriginals = false;
        private bool _finalizedIterBaseline = false;

        private float _emaFrameMs = 16.67f;
        private float _pressure = 0f;
        private float _targetFps = 60f;
        private float _nextGovernorUpdateTime = 0f;
        private float _lastGovernorUpdateTime = 0f;
        private float _nextDebrisSweepTime = 0f;
        private float _nextPruneTime = 0f;
        private float _nextTargetFpsCheckTime = 0f;
        private float _nextPausedStatsTime = 0f;
        private int _skipDtFrames = 3;
        private float _nextIterChangeTime = 0f;
        private float _nextBgStatsTime = 0f;
        private bool _cullFxActive = false;
        private bool _hasActiveWorkLatch = false;
        private int _deadPersonCount = 0;
        private SelectionController _subscribedSelectionController = null;
        private bool _selectionDirty = true;

        private float _hudAccumTime = 0f;
        private int _hudAccumFrames = 0;
        private float _hudDisplayFps = 60f;
        private float _hudDisplayMs = 16.67f;
        private float _nextHudRefreshTime = 0f;
        private bool _hudTextDirty = true;
        private string _hudLineHeader = "";
        private string _hudLineFps = "";
        private string _hudLineBodies = "";
        private string _hudLineSolver = "";
        private string _hudLineFreeze = "";
        private string _hudLineLimbs = "";
        private string _hudLineKeys = "";

        private readonly Dictionary<int, BodyState> _states = new Dictionary<int, BodyState>(512);
        private readonly Dictionary<int, int> _personCalmTicks = new Dictionary<int, int>(128);
        private readonly Dictionary<int, int> _personLastCalmTick = new Dictionary<int, int>(128);
        private readonly Dictionary<int, float> _personCalmSinceTime = new Dictionary<int, float>(128);
        private readonly Dictionary<int, float> _personRefreezeBlockedUntil = new Dictionary<int, float>(128);
        private readonly Dictionary<int, int> _personCollisionWakeTick = new Dictionary<int, int>(32);
        private readonly Dictionary<int, int> _personCollisionWakeOtherId = new Dictionary<int, int>(32);
        private readonly Dictionary<int, FrozenPersonInfo> _frozenPersons = new Dictionary<int, FrozenPersonInfo>(128);
        private readonly Dictionary<int, float> _externalAttachedRbs = new Dictionary<int, float>(128);
        private readonly List<int> _pruneKeys = new List<int>(128);
        private readonly List<PersonBehaviour> _wakeBatch = new List<PersonBehaviour>(32);
        private readonly List<DebrisComponent> _trackedDebris = new List<DebrisComponent>(256);
        private readonly HashSet<int> _trackedDebrisIds = new HashSet<int>();
        private readonly HashSet<int> _selectedIds = new HashSet<int>();
        private readonly List<PersonBehaviour> _trackedPersons = new List<PersonBehaviour>(128);
        private readonly HashSet<int> _trackedPersonIds = new HashSet<int>();
        private readonly HashSet<int> _personRbIds = new HashSet<int>();
        private int _physCursor = 0;
        private int _personCursor = 0;

        private readonly List<ParticleSystem> _tmpParticles = new List<ParticleSystem>(16);
        private readonly List<BleedingParticleBehaviour> _tmpBleeders = new List<BleedingParticleBehaviour>(8);
        private readonly List<BleedingParticleBehaviour> _tmpDismemBleeders = new List<BleedingParticleBehaviour>(8);
        private readonly List<FancyBloodSplatController> _tmpFancyBloods = new List<FancyBloodSplatController>(4);
        private readonly List<GoreStringBehaviour> _tmpGoreStrings = new List<GoreStringBehaviour>(4);
        private readonly List<DebrisComponent> _tmpDebris = new List<DebrisComponent>(16);
        private readonly List<Joint2D> _tmpJoints = new List<Joint2D>(8);
        private readonly List<SpriteRenderer> _tmpRemovedRenderers = new List<SpriteRenderer>(16);
        private readonly List<PersonBehaviour> _pendingDismemRecheck = new List<PersonBehaviour>(16);
        private readonly RaycastHit2D[] _supportHits = new RaycastHit2D[12];
        private readonly Queue<PhysicalBehaviour> _supportQueue = new Queue<PhysicalBehaviour>(8);
        private readonly HashSet<int> _supportVisitedRoots = new HashSet<int>();

        private float _camMinX, _camMaxX, _camMinY, _camMaxY;
        private bool _hasCamBounds = false;
        private int _supportMask = 0;

        private int _statTotalBodies;
        private int _statAwakeBodies;
        private int _statFrozenBodies;
        private int _statDowngradedCcd;
        private int _statCulledFx;
        private int _statDeepSlept;
        private int _statCleanedDebris;
        private int _statActiveDebris;
        private int _statLimbs;
        private int _currentVelIter;
        private int _currentPosIter;

        private GUIStyle _boxStyle;
        private GUIStyle _headerStyle;
        private GUIStyle _textStyle;
        private GUIStyle _dimStyle;
        private Texture2D _bgTex;
        private bool _hudInitialized = false;

        private void Start()
        {
            // Prevent duplicate governor even across separate assemblies (BepInEx + Mods Folder)
            if (Instance != null && Instance != this)
            {
                Destroy(this);
                return;
            }
            MonoBehaviour[] existing = FindObjectsOfType<MonoBehaviour>();
            for (int i = 0; i < existing.Length; i++)
            {
                MonoBehaviour mb = existing[i];
                if (mb != null && mb != this && mb.GetType().FullName == "Ballast.BallastGovernor")
                {
                    Destroy(this);
                    return;
                }
            }

            Instance = this;
            ActiveAndLoaded = _enabled;
            LivePressure = 0f;
            _frozenPhysIds.Clear();
            _skipDtFrames = 3;
            _cullFxActive = false;
            _hasActiveWorkLatch = false;
            _hudTextDirty = true;

            _supportMask = (1 << 0) | (1 << 9) | (1 << 11) | (1 << 13);

            CaptureOriginalSettings();
            try { Physics2D.reuseCollisionCallbacks = true; } catch { }
            DetermineTargetFps();
            SubscribeEvents();

            _nextGovernorUpdateTime = Time.unscaledTime + 0.5f;
            _lastGovernorUpdateTime = Time.unscaledTime;
            _nextDebrisSweepTime = Time.unscaledTime + 3.0f;
            _nextPruneTime = Time.unscaledTime + 6.0f;
        }

        public void RegisterDebris(DebrisComponent d)
        {
            if (d == null) return;
            int id = d.GetInstanceID();
            if (_trackedDebrisIds.Add(id))
                _trackedDebris.Add(d);
        }

        private void FixedUpdate()
        {
            PhysicsFixedTick++;
        }

        private void OnDestroy()
        {
            if (Instance == this)
            {
                Instance = null;
                ActiveAndLoaded = false;
                LivePressure = 0f;
                _frozenPhysIds.Clear();
            }
            UnsubscribeEvents();
            RestoreAllObjects();
            RestoreOriginalSettings();

            if (_bgTex != null)
            {
                Destroy(_bgTex);
                _bgTex = null;
            }
        }

        private void SubscribeEvents()
        {
            ModAPI.OnItemSpawned += HandleItemSpawned;
            ModAPI.OnItemRemoved += HandleItemRemoved;
            ModAPI.OnItemSelected += HandleItemSelected;
            ModAPI.OnItemActivated += HandleItemActivated;
            ModAPI.OnGunShot += HandleGunShot;
            ModAPI.OnDeath += HandlePersonDeath;
            EnsureSelectionSubscription();
        }

        private void UnsubscribeEvents()
        {
            ModAPI.OnItemSpawned -= HandleItemSpawned;
            ModAPI.OnItemRemoved -= HandleItemRemoved;
            ModAPI.OnItemSelected -= HandleItemSelected;
            ModAPI.OnItemActivated -= HandleItemActivated;
            ModAPI.OnGunShot -= HandleGunShot;
            ModAPI.OnDeath -= HandlePersonDeath;
            if (_subscribedSelectionController != null)
            {
                _subscribedSelectionController.SelectionChanged -= HandleSelectionChanged;
                _subscribedSelectionController = null;
            }
        }

        private void EnsureSelectionSubscription()
        {
            SelectionController cur = SelectionController.Main;
            if (cur == _subscribedSelectionController) return;
            if (_subscribedSelectionController != null)
                _subscribedSelectionController.SelectionChanged -= HandleSelectionChanged;
            _subscribedSelectionController = cur;
            if (_subscribedSelectionController != null)
            {
                _subscribedSelectionController.SelectionChanged += HandleSelectionChanged;
                _selectionDirty = true;
            }
        }

        private void HandleSelectionChanged(object sender, EventArgs e)
        {
            _selectionDirty = true;
        }

        private void RefreshSelectedIdsIfDirty()
        {
            EnsureSelectionSubscription();
            if (!_selectionDirty) return;
            _selectionDirty = false;
            _selectedIds.Clear();
            if (_subscribedSelectionController == null) return;
            var sel = _subscribedSelectionController.SelectedObjects;
            if (sel == null) return;
            for (int i = 0; i < sel.Count; i++)
            {
                if (sel[i] != null)
                    _selectedIds.Add(sel[i].GetInstanceID());
            }
        }

        private void CaptureOriginalSettings()
        {
            if (_capturedOriginals) return;
            _capturedOriginals = true;

            try
            {
                _origJobOptions = Physics2D.jobOptions;
                _origMtDefault = _origJobOptions.useMultithreading;
                _origReuseCollisionCallbacks = Physics2D.reuseCollisionCallbacks;
            }
            catch { }

            _origTimeToSleep = Physics2D.timeToSleep;
            _origLinearSleepTol = Physics2D.linearSleepTolerance;
            _origAngularSleepTol = Physics2D.angularSleepTolerance;

            CaptureIterationBaseline();

            if (Global.main != null && Global.main.DynamicSqrdVelocityThreshold > 0f)
                _origDynamicSqrdThreshold = Global.main.DynamicSqrdVelocityThreshold;
            else
                _origDynamicSqrdThreshold = 4f;
        }

        private void CaptureIterationBaseline()
        {
            _origVelIterations = Mathf.Max(1, Physics2D.velocityIterations);
            _origPosIterations = Mathf.Max(1, Physics2D.positionIterations);
            _origPosToVelRatio = (float)_origPosIterations / (float)_origVelIterations;
            _currentVelIter = _origVelIterations;
            _currentPosIter = _origPosIterations;
        }

        private void DetermineTargetFps()
        {
            int refresh = Screen.currentResolution.refreshRate;
            if (refresh <= 0) refresh = 60;

            _targetFps = Mathf.Clamp(refresh * 0.85f, 52f, 60f);

            if (UserPreferenceManager.Current != null && UserPreferenceManager.Current.FramerateLimit > 0)
            {
                float userCap = UserPreferenceManager.Current.FramerateLimit;
                if (userCap <= _targetFps)
                    _targetFps = Mathf.Max(30f, userCap * 0.9f);
            }
        }

        private void SetMultithreadedPhysics(bool enable)
        {
            try
            {
                if (enable)
                {
                    // Adaptive batch sizing: balanced Unity defaults for medium scenes (250-500 bodies),
                    // coarser batches for massive scenes (500+ bodies) to cut barrier overhead.
                    bool useCoarse = _statTotalBodies >= 500;
                    PhysicsJobOptions2D cur = Physics2D.jobOptions;
                    if (_mtPhysicsActive && (useCoarse ? cur.islandSolverBodiesPerJob >= 160 : cur.islandSolverBodiesPerJob <= _origJobOptions.islandSolverBodiesPerJob))
                        return;

                    PhysicsJobOptions2D opts = _origJobOptions;
                    opts.useMultithreading = true;
                    opts.useConsistencySorting = false;
                    if (useCoarse)
                    {
                        opts.islandSolverCostThreshold = Mathf.Max(opts.islandSolverCostThreshold, 200);
                        opts.islandSolverBodiesPerJob = Mathf.Max(opts.islandSolverBodiesPerJob, 160);
                        opts.islandSolverContactsPerJob = Mathf.Max(opts.islandSolverContactsPerJob, 160);
                        opts.collideContactsPerJob = Mathf.Max(opts.collideContactsPerJob, 160);
                        opts.newContactsPerJob = Mathf.Max(opts.newContactsPerJob, 80);
                    }
                    Physics2D.jobOptions = opts;
                    _mtPhysicsActive = Physics2D.jobOptions.useMultithreading;
                }
                else
                {
                    if (!_mtPhysicsActive && Physics2D.jobOptions.useMultithreading == _origMtDefault) return;
                    Physics2D.jobOptions = _origJobOptions;
                    _mtPhysicsActive = Physics2D.jobOptions.useMultithreading;
                }
            }
            catch
            {
                _mtPhysicsActive = false;
            }
        }

        private void RestoreOriginalSettings()
        {
            if (!_capturedOriginals) return;

            try
            {
                Physics2D.jobOptions = _origJobOptions;
                Physics2D.reuseCollisionCallbacks = _origReuseCollisionCallbacks;
            }
            catch { }
            _mtPhysicsActive = _origMtDefault;

            if (UserPreferenceManager.Current != null && UserPreferenceManager.Current.PhysicsIterations > 0)
            {
                _origVelIterations = UserPreferenceManager.Current.PhysicsIterations;
                _origPosIterations = Mathf.Max(4, Mathf.RoundToInt(_origVelIterations * _origPosToVelRatio));
            }

            Physics2D.velocityIterations = _origVelIterations;
            Physics2D.positionIterations = _origPosIterations;
            Physics2D.timeToSleep = _origTimeToSleep;
            Physics2D.linearSleepTolerance = _origLinearSleepTol;
            Physics2D.angularSleepTolerance = _origAngularSleepTol;

            if (Global.main != null && _origDynamicSqrdThreshold > 0f)
                Global.main.DynamicSqrdVelocityThreshold = _origDynamicSqrdThreshold;

            _currentVelIter = _origVelIterations;
            _currentPosIter = _origPosIterations;
        }

        private void RestoreAllObjects()
        {
            foreach (var kv in _frozenPersons)
            {
                FrozenPersonInfo info = kv.Value;
                if (info != null && info.SuspendedPerson && info.Person != null)
                {
                    info.Person.enabled = true;
                    info.SuspendedPerson = false;
                }
            }
            _frozenPersons.Clear();
            _personCalmTicks.Clear();
            _personLastCalmTick.Clear();
            _personCalmSinceTime.Clear();
            _personRefreezeBlockedUntil.Clear();
            _personCollisionWakeTick.Clear();
            _personCollisionWakeOtherId.Clear();
            _frozenPhysIds.Clear();

            foreach (var kv in _states)
            {
                BodyState st = kv.Value;
                if (st == null || st.Phys == null) continue;
                RestoreBodyState(st);
            }

            // Reset any stale selection outlines across all world objects
            if (Global.main != null && Global.main.PhysicalObjectsInWorld != null)
            {
                bool prefOutlines = UserPreferenceManager.Current != null && UserPreferenceManager.Current.ShowOutlines;
                List<PhysicalBehaviour> worldObjs = Global.main.PhysicalObjectsInWorld;
                for (int i = 0; i < worldObjs.Count; i++)
                {
                    PhysicalBehaviour pb = worldObjs[i];
                    if (pb == null) continue;
                    GameObject outline = pb.selectionOutlineObject;
                    if (outline != null)
                    {
                        bool want = prefOutlines && pb.HasOutline && pb.ShowOutline;
                        if (outline.activeSelf != want)
                            outline.SetActive(want);
                    }
                }
            }

            _statFrozenBodies = 0;
            _statDeepSlept = 0;
            _statCulledFx = 0;
            _statDowngradedCcd = 0;
        }

        private void RestoreBodyState(BodyState st)
        {
            if (st.KinematicFrozenByMod)
                UnfreezeLimbBody(st);

            if (st.DowngradedCollision && st.HasOriginalCollisionMode && st.Rb != null)
            {
                st.Rb.collisionDetectionMode = st.OriginalCollisionMode;
                st.DowngradedCollision = false;
            }

            if (st.OffscreenParticlesCulled)
                SetParticlesCulled(st, false);

            if (st.SuspendedSimTemp && st.Phys != null)
            {
                st.Phys.SimulateTemperature = st.OriginalSimTemp;
                st.SuspendedSimTemp = false;
            }

            if (st.SuspendedCirculation && st.Circulation != null)
            {
                st.Circulation.enabled = true;
                st.SuspendedCirculation = false;
            }

            if (st.SuspendedLimb && st.Limb != null)
            {
                st.Limb.enabled = true;
                st.SuspendedLimb = false;
            }

            if (st.SuspendedSkin && st.SkinHandler != null)
            {
                st.SkinHandler.enabled = true;
                st.SuspendedSkin = false;
            }

            if (st.SuspendedBleeders)
            {
                if (st.Bleeders != null)
                {
                    for (int i = 0; i < st.Bleeders.Length; i++)
                    {
                        BleedingParticleBehaviour bl = st.Bleeders[i];
                        if (bl != null)
                        {
                            bl.enabled = true;
                            if (bl.BloodParticleSystem != null && !bl.BloodParticleSystem.isPlaying)
                                bl.BloodParticleSystem.Play(false);
                        }
                    }
                }
                st.SuspendedBleeders = false;
            }

            if (st.DismemBleedersStopped)
                RestoreDismemBleeders(st, true);

            if (st.DismemHook != null)
            {
                Destroy(st.DismemHook);
                st.DismemHook = null;
            }
            else if (st.Limb != null && st.Phys != null)
            {
                BallastDismemberWakeHook orphanHook = st.Phys.GetComponent<BallastDismemberWakeHook>();
                if (orphanHook != null) Destroy(orphanHook);
            }

            if (st.SuspendedFancyBlood)
            {
                if (st.FancyBloods != null)
                {
                    for (int i = 0; i < st.FancyBloods.Length; i++)
                        if (st.FancyBloods[i] != null) st.FancyBloods[i].enabled = true;
                }
                st.SuspendedFancyBlood = false;
            }

            if (st.SuspendedGForce && st.GForce != null)
            {
                st.GForce.enabled = true;
                st.SuspendedGForce = false;
            }

            if (st.SuspendedGoreStrings)
            {
                if (st.GoreStrings != null)
                {
                    for (int i = 0; i < st.GoreStrings.Length; i++)
                        if (st.GoreStrings[i] != null) st.GoreStrings[i].enabled = true;
                }
                st.SuspendedGoreStrings = false;
            }

            if (st.SuspendedGrip && st.Grip != null)
            {
                st.Grip.enabled = true;
                st.SuspendedGrip = false;
            }

            if (st.SuspendedPhys && st.Phys != null)
            {
                st.Phys.enabled = true;
                st.SuspendedPhys = false;
            }

            if (st.IdleFxStopped)
                RestoreIdleFx(st);

            if (st.CurrentBleedScale < 0.99f)
                ApplyBleedScale(st, 1.0f);
        }

        private void UnfreezeLimbBody(BodyState st)
        {
            st.KinematicFrozenByMod = false;

            if (st.WakeHook != null)
            {
                Destroy(st.WakeHook);
                st.WakeHook = null;
            }
            if (st.Rb != null && st.Rb.bodyType == RigidbodyType2D.Kinematic)
            {
                st.Rb.bodyType = RigidbodyType2D.Dynamic;
                st.Rb.WakeUp();
            }
            if (st.SuspendedPhys && st.Phys != null)
            {
                st.Phys.enabled = true;
                st.SuspendedPhys = false;
            }
            if (st.Phys != null)
                _frozenPhysIds.Remove(st.Phys.GetInstanceID());

            if (st.SuspendedLimb && st.Limb != null)
            {
                st.Limb.enabled = true;
                st.SuspendedLimb = false;
            }
            if (st.SuspendedSkin && st.SkinHandler != null)
            {
                st.SkinHandler.enabled = true;
                st.SuspendedSkin = false;
            }
            if (st.SuspendedCirculation && st.Circulation != null)
            {
                st.Circulation.enabled = true;
                st.SuspendedCirculation = false;
            }
            if (st.SuspendedGForce && st.GForce != null)
            {
                st.GForce.enabled = true;
                st.SuspendedGForce = false;
            }
            if (st.SuspendedGoreStrings)
            {
                if (st.GoreStrings != null)
                {
                    for (int i = 0; i < st.GoreStrings.Length; i++)
                        if (st.GoreStrings[i] != null) st.GoreStrings[i].enabled = true;
                }
                st.SuspendedGoreStrings = false;
            }
            if (st.SuspendedGrip && st.Grip != null)
            {
                st.Grip.enabled = true;
                st.SuspendedGrip = false;
            }
            if (st.SuspendedBleeders)
            {
                if (st.Bleeders != null)
                {
                    for (int i = 0; i < st.Bleeders.Length; i++)
                    {
                        BleedingParticleBehaviour bl = st.Bleeders[i];
                        if (bl != null && (bl.PushingTo == null || bl.PushingTo.IsDisconnected))
                        {
                            bl.enabled = true;
                            if (bl.BloodParticleSystem != null && !bl.BloodParticleSystem.isPlaying)
                                bl.BloodParticleSystem.Play(false);
                        }
                    }
                }
                st.SuspendedBleeders = false;
            }
            if (st.SuspendedFancyBlood)
            {
                if (st.FancyBloods != null)
                {
                    for (int i = 0; i < st.FancyBloods.Length; i++)
                    {
                        FancyBloodSplatController fb = st.FancyBloods[i];
                        if (fb != null)
                        {
                            // Keep intact dismemberment splat controllers paused while still attached
                            bool attachedDismem = false;
                            if (st.DismemBleedersStopped && st.DismemBleeders != null)
                            {
                                for (int d = 0; d < st.DismemBleeders.Length; d++)
                                {
                                    BleedingParticleBehaviour dbl = st.DismemBleeders[d];
                                    if (dbl != null && dbl.BloodSplatController == fb && dbl.PushingTo != null && !dbl.PushingTo.IsDisconnected)
                                    {
                                        attachedDismem = true;
                                        break;
                                    }
                                }
                            }
                            if (!attachedDismem)
                                fb.enabled = true;
                        }
                    }
                }
                st.SuspendedFancyBlood = false;
            }
            if (st.SuspendedSimTemp && st.Phys != null)
            {
                st.Phys.SimulateTemperature = st.OriginalSimTemp;
                st.SuspendedSimTemp = false;
            }
        }

        private void StopIdleDismemBleeders(BodyState st)
        {
            if (st == null || st.DismemBleeders == null || st.DismemBleeders.Length == 0) return;

            bool anyStopped = false;
            for (int i = 0; i < st.DismemBleeders.Length; i++)
            {
                BleedingParticleBehaviour bl = st.DismemBleeders[i];
                if (bl == null) continue;

                if (bl.PushingTo != null && !bl.PushingTo.IsDisconnected)
                {
                    if (bl.enabled) bl.enabled = false;
                    ParticleSystem ps = bl.BloodParticleSystem;
                    if (ps != null && ps.isPlaying && ps.particleCount == 0)
                        ps.Stop(false, ParticleSystemStopBehavior.StopEmitting);
                    FancyBloodSplatController fb = bl.BloodSplatController;
                    if (fb != null)
                    {
                        fb.SpawningChance = 0f;
                        if (fb.enabled) fb.enabled = false;
                    }
                    anyStopped = true;
                }
                else
                {
                    if (!bl.enabled) bl.enabled = true;
                    ParticleSystem ps = bl.BloodParticleSystem;
                    if (ps != null && !ps.isPlaying)
                        ps.Play(false);
                    FancyBloodSplatController fb = bl.BloodSplatController;
                    if (fb != null && !fb.enabled)
                        fb.enabled = true;
                }
            }

            st.DismemBleedersStopped = anyStopped;

            if (anyStopped)
            {
                if (st.DismemHook == null && st.Limb != null && st.Limb.Person != null && st.Phys != null)
                {
                    st.DismemHook = st.Phys.gameObject.AddComponent<BallastDismemberWakeHook>();
                    st.DismemHook.hideFlags = HideFlags.DontSave;
                    st.DismemHook.OwnerPerson = st.Limb.Person;
                    st.DismemHook.Limb = st.Limb;
                }
                for (int i = 0; i < st.DismemBleeders.Length; i++)
                {
                    BleedingParticleBehaviour bl = st.DismemBleeders[i];
                    if (bl == null || bl.PushingTo == null || bl.PushingTo.Limb == null || bl.PushingTo.Limb.PhysicalBehaviour == null) continue;
                    LimbBehaviour childLimb = bl.PushingTo.Limb;
                    int cid = childLimb.PhysicalBehaviour.GetInstanceID();
                    BodyState cst;
                    if (_states.TryGetValue(cid, out cst) && cst.DismemHook == null && childLimb.Person != null)
                    {
                        cst.DismemHook = childLimb.PhysicalBehaviour.gameObject.AddComponent<BallastDismemberWakeHook>();
                        cst.DismemHook.hideFlags = HideFlags.DontSave;
                        cst.DismemHook.OwnerPerson = childLimb.Person;
                        cst.DismemHook.Limb = childLimb;
                    }
                    else if (childLimb.PhysicalBehaviour.GetComponent<BallastDismemberWakeHook>() == null && childLimb.Person != null)
                    {
                        BallastDismemberWakeHook h = childLimb.PhysicalBehaviour.gameObject.AddComponent<BallastDismemberWakeHook>();
                        h.hideFlags = HideFlags.DontSave;
                        h.OwnerPerson = childLimb.Person;
                        h.Limb = childLimb;
                    }
                }
            }
        }

        private void RestoreDismemBleeders(BodyState st, bool forceAll)
        {
            if (st == null || st.DismemBleeders == null) { if (st != null) st.DismemBleedersStopped = false; return; }
            bool stillStopped = false;
            for (int i = 0; i < st.DismemBleeders.Length; i++)
            {
                BleedingParticleBehaviour bl = st.DismemBleeders[i];
                if (bl == null) continue;
                if (forceAll || bl.PushingTo == null || bl.PushingTo.IsDisconnected)
                {
                    if (!bl.enabled) bl.enabled = true;
                    ParticleSystem ps = bl.BloodParticleSystem;
                    if (ps != null && !ps.isPlaying)
                        ps.Play(false);
                    FancyBloodSplatController fb = bl.BloodSplatController;
                    if (fb != null && !fb.enabled)
                        fb.enabled = true;
                }
                else
                {
                    stillStopped = true;
                }
            }
            st.DismemBleedersStopped = stillStopped;
        }

        public void WakeDismemberBleedersForPerson(PersonBehaviour person, LimbBehaviour breakingLimb)
        {
            if (person == null) return;
            LimbBehaviour[] limbs = person.Limbs;
            if (limbs == null) return;

            CirculationBehaviour breakingCirc = breakingLimb != null ? breakingLimb.CirculationBehaviour : null;

            for (int i = 0; i < limbs.Length; i++)
            {
                LimbBehaviour l = limbs[i];
                if (l == null || l.PhysicalBehaviour == null) continue;
                BodyState st;
                if (!_states.TryGetValue(l.PhysicalBehaviour.GetInstanceID(), out st)) continue;
                if (!st.DismemBleedersStopped || st.DismemBleeders == null) continue;

                bool stillStopped = false;
                for (int b = 0; b < st.DismemBleeders.Length; b++)
                {
                    BleedingParticleBehaviour bl = st.DismemBleeders[b];
                    if (bl == null) continue;
                    bool shouldWake = (bl.PushingTo == null) || bl.PushingTo.IsDisconnected ||
                        (breakingCirc != null && (bl.PushingTo == breakingCirc || bl.CirculationBehaviour == breakingCirc));
                    if (shouldWake)
                    {
                        if (!bl.enabled) bl.enabled = true;
                        ParticleSystem ps = bl.BloodParticleSystem;
                        if (ps != null && !ps.isPlaying)
                            ps.Play(false);
                        FancyBloodSplatController fb = bl.BloodSplatController;
                        if (fb != null && !fb.enabled)
                            fb.enabled = true;
                    }
                    else
                    {
                        stillStopped = true;
                    }
                }
                st.DismemBleedersStopped = stillStopped;
            }

            if (_pendingDismemRecheck.Count < 32 && !_pendingDismemRecheck.Contains(person))
                _pendingDismemRecheck.Add(person);
        }

        private void RestoreIdleFx(BodyState st)
        {
            st.IdleFxStopped = false;
            if (st.Particles == null) return;
            for (int i = 0; i < st.Particles.Length; i++)
            {
                ParticleSystem ps = st.Particles[i];
                if (ps == null) continue;
                if (IsDismemParticleSystem(st, ps)) continue;
                if (!ps.isPlaying)
                    ps.Play(false);
            }
        }

        private bool IsDismemParticleSystem(BodyState st, ParticleSystem ps)
        {
            if (st.DismemBleeders == null) return false;
            for (int i = 0; i < st.DismemBleeders.Length; i++)
            {
                BleedingParticleBehaviour bl = st.DismemBleeders[i];
                if (bl != null && (bl.BloodParticleSystem == ps || bl.WaterPuffSystem == ps))
                    return true;
            }
            return false;
        }

        public void MarkPersonCollisionWake(PersonBehaviour person, int otherRbId)
        {
            if (person == null) return;
            int pid = person.GetInstanceID();
            _personCollisionWakeTick[pid] = PhysicsFixedTick;
            _personCollisionWakeOtherId[pid] = otherRbId;
        }

        public bool WasPersonCollisionWokenBy(PersonBehaviour person, int otherRbId)
        {
            if (person == null) return false;
            int pid = person.GetInstanceID();
            int wakeTick;
            if (!_personCollisionWakeTick.TryGetValue(pid, out wakeTick) || wakeTick != PhysicsFixedTick)
                return false;
            int wakeOtherId;
            return _personCollisionWakeOtherId.TryGetValue(pid, out wakeOtherId) && wakeOtherId == otherRbId;
        }

        public void WakeFrozenPerson(PersonBehaviour person)
        {
            if (person == null) return;
            int pid = person.GetInstanceID();
            _personCalmTicks[pid] = 0;
            _personLastCalmTick.Remove(pid);
            _personCalmSinceTime.Remove(pid);
            _personRefreezeBlockedUntil[pid] = Time.fixedTime + 0.55f;

            FrozenPersonInfo info;
            if (_frozenPersons.TryGetValue(pid, out info))
            {
                if (info != null && info.SuspendedPerson)
                {
                    person.enabled = true;
                    info.SuspendedPerson = false;
                }
                _frozenPersons.Remove(pid);
            }
            else if (!person.enabled)
            {
                person.enabled = true;
            }

            LimbBehaviour[] limbs = person.Limbs;
            if (limbs == null) return;

            for (int i = 0; i < limbs.Length; i++)
            {
                LimbBehaviour l = limbs[i];
                if (l == null || l.PhysicalBehaviour == null) continue;
                int bid = l.PhysicalBehaviour.GetInstanceID();
                _frozenPhysIds.Remove(bid);

                BodyState st;
                if (_states.TryGetValue(bid, out st))
                {
                    if (st.KinematicFrozenByMod || st.SuspendedLimb || st.SuspendedSkin || st.SuspendedBleeders || st.SuspendedFancyBlood)
                        UnfreezeLimbBody(st);
                }
            }
        }

        public void WakeBodiesInRadius(Vector2 center, float radius)
        {
            if (_frozenPersons.Count == 0) return;
            float rSq = radius * radius;
            _wakeBatch.Clear();

            foreach (var kv in _frozenPersons)
            {
                FrozenPersonInfo info = kv.Value;
                if (info == null || info.Person == null) continue;
                Vector2 d = info.ApproxCenter - center;
                if (d.x * d.x + d.y * d.y <= rSq)
                    _wakeBatch.Add(info.Person);
            }

            for (int i = 0; i < _wakeBatch.Count; i++)
                WakeFrozenPerson(_wakeBatch[i]);
        }

        public void WakePersonOrBody(PhysicalBehaviour phys)
        {
            if (phys == null) return;
            LimbBehaviour limb = phys.GetComponent<LimbBehaviour>();
            if (limb != null && limb.Person != null)
            {
                WakeFrozenPerson(limb.Person);
                return;
            }
            WakeImmediate(phys);
        }

        private void Update()
        {
            HandleHotkeys();

            if (Global.main == null) return;

            float now = Time.unscaledTime;
            bool canMeasure = !Global.main.Paused && (Application.isFocused || Application.runInBackground);
            if (!canMeasure)
            {
                _skipDtFrames = 2;
                _hudAccumTime = 0f;
                _hudAccumFrames = 0;
            }
            else if (_skipDtFrames > 0)
            {
                _skipDtFrames--;
            }
            else
            {
                float rawDt = Time.unscaledDeltaTime;
                float dtMs = Mathf.Clamp(rawDt * 1000f, 0.1f, 500f);

                // Never go blind below 2 FPS (e.g. massive collapsing contraptions): fast-track severe frame times
                if (dtMs >= 250f)
                {
                    _emaFrameMs = Mathf.Max(Mathf.Lerp(_emaFrameMs, dtMs, 0.55f), dtMs * 0.75f);
                }
                else
                {
                    // Time-based EMA (~0.35s time constant regardless of 15 FPS vs 900 FPS)
                    float alpha = 1f - Mathf.Exp(-Mathf.Clamp(rawDt, 0.0001f, 0.25f) / 0.35f);
                    _emaFrameMs = Mathf.Lerp(_emaFrameMs, dtMs, alpha);
                }

                _hudAccumTime += rawDt;
                _hudAccumFrames++;
                if (_hudAccumTime >= 0.25f)
                {
                    _hudDisplayFps = _hudAccumFrames / _hudAccumTime;
                    _hudDisplayMs = (_hudAccumTime * 1000f) / _hudAccumFrames;
                    _hudAccumTime = 0f;
                    _hudAccumFrames = 0;
                    _hudTextDirty = true;
                }
            }

            if (_showHud && (_hudTextDirty || now >= _nextHudRefreshTime))
            {
                _nextHudRefreshTime = now + 0.25f;
                _hudTextDirty = false;
                RefreshHudStrings();
            }

            if (!_enabled || Global.main.Paused)
            {
                ActiveAndLoaded = _enabled;
                if (_showHud && now >= _nextPausedStatsTime)
                {
                    _nextPausedStatsTime = now + 0.25f;
                    RefreshPausedHudStats();
                    _hudTextDirty = true;
                }
                return;
            }

            ActiveAndLoaded = true;

            if (now >= _nextTargetFpsCheckTime)
            {
                _nextTargetFpsCheckTime = now + 2.0f;
                DetermineTargetFps();
            }

            if (now >= _nextGovernorUpdateTime)
            {
                if (!_finalizedIterBaseline)
                {
                    _finalizedIterBaseline = true;
                    CaptureIterationBaseline();
                }

                _nextGovernorUpdateTime = now + 0.25f;
                UpdatePressureAndGlobalPhysics(now);
            }

            if (_pendingDismemRecheck.Count > 0)
            {
                for (int i = 0; i < _pendingDismemRecheck.Count; i++)
                {
                    PersonBehaviour rp = _pendingDismemRecheck[i];
                    if (rp != null && rp.Limbs != null)
                    {
                        for (int j = 0; j < rp.Limbs.Length; j++)
                        {
                            LimbBehaviour rl = rp.Limbs[j];
                            BodyState rst;
                            if (rl != null && rl.PhysicalBehaviour != null && _states.TryGetValue(rl.PhysicalBehaviour.GetInstanceID(), out rst))
                            {
                                if (rst.DismemBleedersStopped)
                                    RestoreDismemBleeders(rst, false);
                            }
                        }
                    }
                }
                _pendingDismemRecheck.Clear();
            }

            RefreshSelectedIdsIfDirty();
            CheckSelectionWakeups();

            if (_frozenPersons.Count > 0)
                CheckFrozenCorpseSupport(now);

            bool hasActiveWork = _hasActiveWorkLatch || _statCulledFx > 0 || _statDowngradedCcd > 0 || _statDeepSlept > 0 || _frozenPersons.Count > 0;
            if (!hasActiveWork)
            {
                // Always run lightweight pass so newly spawned living humans immediately stop idle dismemberment bleeders
                ProcessPhysicalObjectsSlice(now, 24);
                return;
            }

            UpdateCameraBounds();
            ProcessPhysicalObjectsSlice(now, 0);
            ProcessDeadRagdollFreezeSlice(now);

            if (now >= _nextDebrisSweepTime)
            {
                _nextDebrisSweepTime = now + (_pressure > 0.45f ? 1.5f : 3.5f);
                MaintainDebrisBudget();
            }

            if (now >= _nextPruneTime)
            {
                _nextPruneTime = now + 5.0f;
                PruneDeadStates(now);
            }
        }

        private void RefreshPausedHudStats()
        {
            List<PhysicalBehaviour> list = Global.main.PhysicalObjectsInWorld;
            int total = list != null ? list.Count : 0;
            int awake = 0;
            if (list != null)
            {
                for (int i = 0; i < total; i++)
                {
                    PhysicalBehaviour p = list[i];
                    if (p != null && p.rigidbody != null && p.rigidbody.bodyType == RigidbodyType2D.Dynamic && !p.rigidbody.IsSleeping())
                        awake++;
                }
            }
            _statTotalBodies = total;
            _statAwakeBodies = awake;
            _statFrozenBodies = _frozenPhysIds.Count;
            _statLimbs = LimbBehaviourManager.Limbs != null ? LimbBehaviourManager.Limbs.Count : 0;
            _statActiveDebris = _trackedDebris.Count;
        }

        private void CheckSelectionWakeups()
        {
            if (_frozenPersons.Count == 0 || SelectionController.Main == null) return;

            PhysicalBehaviour hovered = SelectionController.Main.CurrentlyUnderMouse;
            if (hovered != null)
            {
                BodyState st;
                if (_states.TryGetValue(hovered.GetInstanceID(), out st) && st.KinematicFrozenByMod && st.Limb != null && st.Limb.Person != null)
                    WakeFrozenPerson(st.Limb.Person);
            }

            if (_selectedIds.Count > 0)
            {
                foreach (int sid in _selectedIds)
                {
                    BodyState st;
                    if (_states.TryGetValue(sid, out st) && st.KinematicFrozenByMod && st.Limb != null && st.Limb.Person != null)
                        WakeFrozenPerson(st.Limb.Person);
                }
            }
        }

        private void CheckFrozenCorpseSupport(float now)
        {
            _wakeBatch.Clear();
            int checkedCount = 0;
            bool ambientTransferOn = UserPreferenceManager.Current != null && UserPreferenceManager.Current.AmbientTemperatureTransfer;
            float simNow = Time.time;

            foreach (var kv in _frozenPersons)
            {
                FrozenPersonInfo info = kv.Value;
                if (info == null || info.Person == null) continue;
                if (now < info.NextSupportCheckTime) continue;

                info.NextSupportCheckTime = now + 0.50f;
                checkedCount++;

                PersonBehaviour person = info.Person;
                if (ambientTransferOn || person.IsAlive())
                {
                    _wakeBatch.Add(person);
                    continue;
                }

                LimbBehaviour[] limbs = person.Limbs;
                if (limbs == null || limbs.Length == 0) continue;

                float rotDt = Mathf.Max(0f, simNow - info.LastRotTime);
                info.LastRotTime = simNow;

                bool needWake = false;
                bool hasSupport = false;
                Vector2 sum = Vector2.zero;
                int valid = 0;

                for (int i = 0; i < limbs.Length; i++)
                {
                    LimbBehaviour l = limbs[i];
                    if (l == null || l.PhysicalBehaviour == null) continue;
                    PhysicalBehaviour pb = l.PhysicalBehaviour;
                    if (pb.beingHeldByGripper || pb.OnFire || pb.IsInLava || pb.charge > 2.5f || pb.IsWeightless ||
                        pb.IsBeingStabbed || (pb.penetrations != null && pb.penetrations.Count > 0) ||
                        (pb.SlashConnections != null && pb.SlashConnections.Count > 0) ||
                        (pb.SimulateTemperature && (pb.Temperature < 0f || pb.Temperature > 40f)))
                    {
                        needWake = true;
                        break;
                    }

                    if (pb.rigidbody != null)
                    {
                        float attachTime;
                        if (_externalAttachedRbs.TryGetValue(pb.rigidbody.GetInstanceID(), out attachTime) && (now - attachTime) < 5.0f)
                        {
                            needWake = true;
                            break;
                        }
                    }

                    // Advance rotting on rare tick to match vanilla SkinMaterialHandler.LateUpdate without enabling SkinMaterialHandler
                    if (rotDt > 0.001f && l.SpeciesIdentity != "Android" && pb.Temperature >= -50f)
                    {
                        SkinMaterialHandler skin = l.SkinMaterialHandler;
                        if (skin != null && skin.ShouldRot)
                        {
                            float dRot = 0f;
                            if (l.Health < 0.05f)
                                dRot += rotDt * 0.001f;
                            if (l.IsZombie && skin.RottenProgress < 0.5f)
                                dRot += rotDt * 0.02f;
                            if (dRot > 0f)
                                skin.RottenProgress += dRot;
                        }
                    }

                    Vector2 pos = pb.transform.position;
                    sum += pos;
                    valid++;

                    if (l.IsDismembered)
                    {
                        if (!HasSupportBelow(pb, l.transform.root))
                        {
                            needWake = true;
                            break;
                        }
                        hasSupport = true;
                    }
                    else if (!hasSupport && (i % 3 == 0))
                    {
                        if (HasSupportBelow(pb, person.transform.root))
                            hasSupport = true;
                    }
                }

                if (valid > 0)
                    info.ApproxCenter = sum / valid;

                if (needWake || !hasSupport)
                    _wakeBatch.Add(person);

                if (checkedCount >= 4) break;
            }

            for (int i = 0; i < _wakeBatch.Count; i++)
                WakeFrozenPerson(_wakeBatch[i]);
        }

        private Vector2 GetSupportRayOrigin(PhysicalBehaviour pb)
        {
            Vector2 origin = pb.transform.position;
            Collider2D[] cols = pb.colliders;
            if (cols != null && cols.Length > 0)
            {
                bool found = false;
                float minY = float.MaxValue;
                float sumX = 0f;
                int cnt = 0;
                for (int i = 0; i < cols.Length; i++)
                {
                    Collider2D c = cols[i];
                    if (c == null || !c.enabled || c.isTrigger) continue;
                    Bounds b = c.bounds;
                    if (b.min.y < minY) minY = b.min.y;
                    sumX += b.center.x;
                    cnt++;
                    found = true;
                }
                if (found)
                {
                    origin.x = sumX / cnt;
                    origin.y = minY + 0.04f;
                }
            }
            return origin;
        }

        private bool HasSupportBelow(PhysicalBehaviour startPb, Transform startIgnoreRoot)
        {
            if (startPb == null) return false;
            _supportQueue.Clear();
            _supportVisitedRoots.Clear();
            _supportQueue.Enqueue(startPb);
            if (startIgnoreRoot != null)
                _supportVisitedRoots.Add(startIgnoreRoot.GetInstanceID());

            int iterations = 0;
            while (_supportQueue.Count > 0 && iterations < 6)
            {
                iterations++;
                PhysicalBehaviour cur = _supportQueue.Dequeue();
                if (cur == null) continue;

                Transform curRoot = cur.transform.root;
                Vector2 origin = GetSupportRayOrigin(cur);
                int hits = Physics2D.RaycastNonAlloc(origin, Vector2.down, _supportHits, 0.24f, _supportMask);
                for (int h = 0; h < hits; h++)
                {
                    Collider2D col = _supportHits[h].collider;
                    if (col == null || col.isTrigger) continue;
                    Transform hitRoot = col.transform.root;
                    if (hitRoot == curRoot || (startIgnoreRoot != null && hitRoot == startIgnoreRoot))
                        continue;

                    PhysicalBehaviour hitPb = col.GetComponent<PhysicalBehaviour>();
                    if (hitPb != null && IsPhysFrozen(hitPb.GetInstanceID()))
                    {
                        // Do not blindly trust another frozen corpse as permanent support:
                        // trace downward until reaching floor / static / non-frozen support.
                        int rootId = hitRoot.GetInstanceID();
                        if (_supportVisitedRoots.Add(rootId) && _supportQueue.Count < 6)
                            _supportQueue.Enqueue(hitPb);
                        continue;
                    }

                    return true;
                }
            }
            return false;
        }

        private void HandleHotkeys()
        {
            if (DialogBox.IsAnyDialogboxOpen || Global.ActiveUiBlock || TriggerEditorBehaviour.IsBeingEdited)
                return;

            bool hudPressed = InputSystem.Has(BallastMod.HudToggleKey)
                ? InputSystem.Down(BallastMod.HudToggleKey)
                : Input.GetKeyDown(KeyCode.F8);

            bool activePressed = InputSystem.Has(BallastMod.ActiveToggleKey)
                ? InputSystem.Down(BallastMod.ActiveToggleKey)
                : Input.GetKeyDown(KeyCode.F9);

            if (hudPressed)
            {
                _showHud = !_showHud;
                _hudTextDirty = true;
            }

            if (activePressed)
            {
                SetOptimizationEnabled(!_enabled);
                _hudTextDirty = true;
                try { ModAPI.Notify(_enabled ? "Ballast 2.6: ON" : "Ballast 2.6: OFF (Vanilla restored)"); } catch { }
            }
        }

        private void UpdateCameraBounds()
        {
            Camera cam = Global.main.camera;
            if (cam == null)
            {
                _hasCamBounds = false;
                return;
            }

            float halfH = cam.orthographicSize;
            float halfW = halfH * cam.aspect;

            float padFactor = Mathf.Lerp(0.32f, 0.14f, _pressure);
            float padX = Mathf.Max(3.5f, halfW * padFactor);
            float padY = Mathf.Max(2.5f, halfH * padFactor);

            Vector3 cp = cam.transform.position;
            _camMinX = cp.x - halfW - padX;
            _camMaxX = cp.x + halfW + padX;
            _camMinY = cp.y - halfH - padY;
            _camMaxY = cp.y + halfH + padY;
            _hasCamBounds = true;
        }

        private void UpdatePressureAndGlobalPhysics(float now)
        {
            List<PhysicalBehaviour> list = Global.main.PhysicalObjectsInWorld;
            int total = list != null ? list.Count : 0;
            _statTotalBodies = total;
            _statLimbs = LimbBehaviourManager.Limbs != null ? LimbBehaviourManager.Limbs.Count : 0;

            int deadCount = 0;
            for (int i = 0; i < _trackedPersons.Count; i++)
            {
                PersonBehaviour tp = _trackedPersons[i];
                if (tp != null && !tp.IsAlive())
                    deadCount++;
            }
            _deadPersonCount = deadCount;

            if (_showHud || now >= _nextBgStatsTime)
            {
                _nextBgStatsTime = now + 1.0f;
                int awake = 0, frozen = 0, downgraded = 0, culled = 0, deepSlept = 0;
                foreach (var kv in _states)
                {
                    BodyState st = kv.Value;
                    if (st == null || st.Phys == null || st.Rb == null) continue;
                    if (st.KinematicFrozenByMod) frozen++;
                    else if (!st.Rb.IsSleeping()) awake++;
                    if (st.DowngradedCollision) downgraded++;
                    if (st.OffscreenParticlesCulled) culled++;
                    if (st.SuspendedCirculation || st.SuspendedSimTemp || st.SuspendedLimb) deepSlept++;
                }
                _statAwakeBodies = awake;
                _statFrozenBodies = frozen;
                _statDowngradedCcd = downgraded;
                _statCulledFx = culled;
                _statDeepSlept = deepSlept;
            }
            _statActiveDebris = _trackedDebris.Count;

            float fps = 1000f / Mathf.Max(0.1f, _emaFrameMs);

            float desiredPressure = 0f;
            float engageFps = _targetFps - 3f;
            if (fps < engageFps)
            {
                float span = Mathf.Max(15f, engageFps - 16f);
                desiredPressure = Mathf.Clamp01((engageFps - fps) / span);
            }

            float elapsed = Mathf.Clamp(now - _lastGovernorUpdateTime, 0.05f, 5.0f);
            _lastGovernorUpdateTime = now;
            float rate = desiredPressure > _pressure
                ? (1f - Mathf.Exp(-elapsed / 0.55f))
                : (1f - Mathf.Exp(-elapsed / 1.95f));
            if (fps < 10f && desiredPressure > _pressure)
                rate = Mathf.Max(rate, 0.85f);
            _pressure = Mathf.Lerp(_pressure, desiredPressure, rate);
            if (_pressure < 0.01f) _pressure = 0f;
            LivePressure = _pressure;

            // Hysteresis latches to prevent oscillation/thrashing across thresholds
            if (!_hasActiveWorkLatch && _pressure > 0.05f) _hasActiveWorkLatch = true;
            else if (_hasActiveWorkLatch && _pressure < 0.015f) _hasActiveWorkLatch = false;

            if (!_cullFxActive && _pressure > 0.16f) _cullFxActive = true;
            else if (_cullFxActive && _pressure < 0.07f) _cullFxActive = false;

            // Enable multithreaded Physics2D only under genuinely heavy scene load (avoids VSync jitter on medium scenes)
            if (!_mtPhysicsActive)
            {
                bool heavyLoad = (_pressure > 0.28f || fps < 45f) && total >= 250;
                bool emergencyLoad = fps < 20f && total >= 100;
                if (heavyLoad || emergencyLoad)
                {
                    SetMultithreadedPhysics(true);
                    _mtLowPressureSince = -1f;
                }
            }
            else if (!_origMtDefault)
            {
                bool calm = (_pressure < 0.08f && fps >= _targetFps - 1f) || (total < 180 && _pressure < 0.12f);
                if (calm)
                {
                    if (_mtLowPressureSince < 0f) _mtLowPressureSince = now;
                    else if (now - _mtLowPressureSince > 2.5f)
                    {
                        SetMultithreadedPhysics(false);
                        _mtLowPressureSince = -1f;
                    }
                }
                else
                {
                    _mtLowPressureSince = -1f;
                    SetMultithreadedPhysics(true);
                }
            }

            // Preserve safe solver floor: leave <=16 untouched, gently cap higher settings at 16/14 with rate-limited hysteresis
            int userBaseIter = _origVelIterations;
            if (UserPreferenceManager.Current != null && UserPreferenceManager.Current.PhysicsIterations > 0)
            {
                userBaseIter = UserPreferenceManager.Current.PhysicsIterations;
                _origVelIterations = userBaseIter;
            }
            int userBasePos = Mathf.Max(4, Mathf.RoundToInt(userBaseIter * _origPosToVelRatio));
            _origPosIterations = userBasePos;

            int targetVelIter;
            int targetPosIter;
            if (_pressure <= 0.25f || userBaseIter <= 16)
            {
                targetVelIter = userBaseIter;
                targetPosIter = userBasePos;
            }
            else
            {
                float t = Mathf.Clamp01((_pressure - 0.25f) / 0.75f);
                int minVel = Mathf.Min(userBaseIter, 16);
                int minPos = Mathf.Min(userBasePos, 14);
                targetVelIter = Mathf.RoundToInt(Mathf.Lerp(userBaseIter, minVel, t));
                targetPosIter = Mathf.RoundToInt(Mathf.Lerp(userBasePos, minPos, t));
            }

            bool emergencyDrop = (fps < 15f && targetVelIter < _currentVelIter);
            bool restoringBaseline = (targetVelIter == userBaseIter && (_currentVelIter != userBaseIter || _currentPosIter != userBasePos) && _pressure < 0.18f);
            bool significantChange = (Mathf.Abs(targetVelIter - _currentVelIter) >= 2 || Mathf.Abs(targetPosIter - _currentPosIter) >= 2);
            if (emergencyDrop || restoringBaseline || (now >= _nextIterChangeTime && significantChange))
            {
                _currentVelIter = targetVelIter;
                _currentPosIter = targetPosIter;
                _nextIterChangeTime = now + 0.75f;
            }

            if (Physics2D.velocityIterations != _currentVelIter)
                Physics2D.velocityIterations = _currentVelIter;
            if (Physics2D.positionIterations != _currentPosIter)
                Physics2D.positionIterations = _currentPosIter;

            Physics2D.timeToSleep = Mathf.Lerp(_origTimeToSleep, Mathf.Min(_origTimeToSleep, 0.22f), _pressure);
            Physics2D.linearSleepTolerance = Mathf.Lerp(_origLinearSleepTol, Mathf.Max(_origLinearSleepTol, 0.055f), _pressure);
            Physics2D.angularSleepTolerance = Mathf.Lerp(_origAngularSleepTol, Mathf.Max(_origAngularSleepTol, 5.5f), _pressure);

            if (_origDynamicSqrdThreshold > 0f)
            {
                float boost = Mathf.Lerp(1.0f, 3.0f, _pressure);
                Global.main.DynamicSqrdVelocityThreshold = _origDynamicSqrdThreshold * boost;
            }

            if (_showHud) _hudTextDirty = true;
        }

        private void ProcessPhysicalObjectsSlice(float now, int overrideSliceSize)
        {
            List<PhysicalBehaviour> objects = Global.main.PhysicalObjectsInWorld;
            if (objects == null || objects.Count == 0) return;

            PhysicalBehaviour hovered = SelectionController.Main != null ? SelectionController.Main.CurrentlyUnderMouse : null;

            int count = objects.Count;
            if (_physCursor >= count) _physCursor = 0;

            int sliceSize = overrideSliceSize > 0 ? overrideSliceSize : Mathf.Clamp(count / 10, 32, 96);
            if (sliceSize > count) sliceSize = count;

            bool userWantsContinuous = UserPreferenceManager.Current != null &&
                UserPreferenceManager.Current.CollisionQuality == CollisionQuality.Continuous;

            float ambientTemp = PhysicalBehaviour.AmbientTemperature;

            for (int n = 0; n < sliceSize; n++)
            {
                if (_physCursor >= count) _physCursor = 0;
                PhysicalBehaviour phys = objects[_physCursor++];
                if (phys == null) continue;

                Rigidbody2D rb = phys.rigidbody;
                if (rb == null) continue;

                int id = phys.GetInstanceID();
                BodyState st;
                if (!_states.TryGetValue(id, out st))
                {
                    st = CreateBodyState(phys, rb);
                    _states[id] = st;
                }

                // Always keep attached dismemberment bleeders stopped (even at press == 0), wake immediately on disconnect
                if (st.DismemBleeders != null)
                {
                    StopIdleDismemBleeders(st);
                }

                if (overrideSliceSize > 0)
                    continue;

                // Track incoming Joint2D from contraptions/vehicles/ropes pointing to limbs (only when dead persons exist)
                if (st.Limb == null && _deadPersonCount > 0)
                {
                    _tmpJoints.Clear();
                    phys.GetComponents<Joint2D>(_tmpJoints);
                    for (int j = 0; j < _tmpJoints.Count; j++)
                    {
                        Joint2D jt = _tmpJoints[j];
                        if (jt != null && jt.enabled && jt.connectedBody != null)
                            _externalAttachedRbs[jt.connectedBody.GetInstanceID()] = now;
                    }
                }

                bool isHeldOrSelected = phys.beingHeldByGripper || phys == hovered || _selectedIds.Contains(id);

                bool isOffscreen = false;
                if (_hasCamBounds)
                {
                    Vector3 pos = phys.transform.position;
                    isOffscreen = pos.x < _camMinX || pos.x > _camMaxX || pos.y < _camMinY || pos.y > _camMaxY;
                }

                if (st.Limb != null)
                {
                    bool isDeadLimb = st.Limb.IsDismembered || (st.Limb.Person != null && !st.Limb.Person.IsAlive());
                    if (isDeadLimb)
                    {
                        if (st.DeadSinceTime <= 0f) st.DeadSinceTime = now;
                        float deadAge = now - st.DeadSinceTime;

                        if (!st.DeadFxRecached && deadAge > 3f)
                        {
                            st.DeadFxRecached = true;
                            RefreshDynamicFx(st);
                            if (st.OffscreenParticlesCulled)
                                SetParticlesCulled(st, true);
                        }

                        if (st.Bleeders != null && st.Bleeders.Length > 0)
                        {
                            if (deadAge > 10f && (_pressure > 0.15f || isOffscreen))
                            {
                                float factor = isOffscreen
                                    ? 0.05f
                                    : Mathf.Lerp(1.0f, 0.25f, Mathf.Clamp01((deadAge - 10f) / 20f) * _pressure);
                                ApplyBleedScale(st, factor);
                            }
                            else if (st.CurrentBleedScale < 0.99f && !isOffscreen && _pressure <= 0.10f)
                            {
                                ApplyBleedScale(st, 1.0f);
                            }
                        }

                        if (st.Circulation != null && !st.KinematicFrozenByMod)
                        {
                            bool canSuspendCirc = isOffscreen && !isHeldOrSelected && deadAge > 8f &&
                                !st.Circulation.HasBloodFlow && _pressure > 0.10f;

                            if (canSuspendCirc && !st.SuspendedCirculation)
                            {
                                st.Circulation.enabled = false;
                                st.SuspendedCirculation = true;
                            }
                            else if (!canSuspendCirc && st.SuspendedCirculation)
                            {
                                st.Circulation.enabled = true;
                                st.SuspendedCirculation = false;
                            }
                        }
                    }
                    else if (st.DeadSinceTime > 0f || st.SuspendedCirculation || st.KinematicFrozenByMod)
                    {
                        st.DeadSinceTime = 0f;
                        st.DeadFxRecached = false;
                        if (st.KinematicFrozenByMod && st.Limb.Person != null)
                            WakeFrozenPerson(st.Limb.Person);
                        if (st.SuspendedCirculation && st.Circulation != null)
                        {
                            st.Circulation.enabled = true;
                            st.SuspendedCirculation = false;
                        }
                        if (st.CurrentBleedScale < 0.99f)
                            ApplyBleedScale(st, 1.0f);
                    }
                }

                if (_hasCamBounds)
                {
                    bool wantCullParticles = isOffscreen && !isHeldOrSelected && _cullFxActive;
                    if (wantCullParticles)
                    {
                        if (!st.OffscreenParticlesCulled)
                            SetParticlesCulled(st, true);
                        else
                            EnsureOffscreenParticlesPaused(st);
                    }
                    else if (st.OffscreenParticlesCulled)
                    {
                        SetParticlesCulled(st, false);
                    }
                }

                if (!st.KinematicFrozenByMod)
                {
                    bool canSuspendTemp = isOffscreen && !isHeldOrSelected && rb.IsSleeping() &&
                        !phys.OnFire && !phys.IsInLava && st.OriginalSimTemp &&
                        Mathf.Abs(phys.Temperature - ambientTemp) < 1.5f && _pressure > 0.15f;

                    if (canSuspendTemp && !st.SuspendedSimTemp)
                    {
                        phys.SimulateTemperature = false;
                        st.SuspendedSimTemp = true;
                    }
                    else if (!canSuspendTemp && st.SuspendedSimTemp)
                    {
                        phys.SimulateTemperature = st.OriginalSimTemp;
                        st.SuspendedSimTemp = false;
                    }
                }

                if (rb.bodyType != RigidbodyType2D.Dynamic || !rb.simulated) continue;

                if (isHeldOrSelected)
                {
                    if (st.DowngradedCollision && st.HasOriginalCollisionMode)
                    {
                        rb.collisionDetectionMode = st.OriginalCollisionMode;
                        st.DowngradedCollision = false;
                    }
                    continue;
                }

                // Stop extinguished/discharged idle Fire/Charged/Smoke ParticleSystems (0 particles, 0 emission), restore if active again
                if (st.Particles != null && st.Particles.Length > 0)
                {
                    bool calmFxState = !phys.OnFire && phys.BurnIntensity <= 0.01f && phys.Charge <= 0.001f && phys.Wetness <= 0.01f;
                    if (calmFxState && !st.OffscreenParticlesCulled)
                    {
                        bool anyStopped = false;
                        for (int pi = 0; pi < st.Particles.Length; pi++)
                        {
                            ParticleSystem ps = st.Particles[pi];
                            if (ps == null || ps.gameObject == phys.gameObject) continue;
                            if (IsDismemParticleSystem(st, ps)) continue;
                            if (ps.isPlaying && ps.particleCount == 0)
                            {
                                var em = ps.emission;
                                if (!em.enabled || (em.rateOverTimeMultiplier <= 0.001f && em.rateOverDistanceMultiplier <= 0.001f))
                                {
                                    ps.Stop(false, ParticleSystemStopBehavior.StopEmitting);
                                    anyStopped = true;
                                }
                            }
                        }
                        if (anyStopped) st.IdleFxStopped = true;
                    }
                    else if (!calmFxState && st.IdleFxStopped)
                    {
                        RestoreIdleFx(st);
                    }
                }

                // Respect user's explicit CollisionQuality=Continuous setting: never downgrade dynamic bodies
                // to Discrete, because sudden acceleration inside FixedUpdate() can tunnel thin walls before Update() runs.
                if (st.DowngradedCollision)
                {
                    if (st.HasOriginalCollisionMode)
                        rb.collisionDetectionMode = st.OriginalCollisionMode;
                    else if (userWantsContinuous)
                        rb.collisionDetectionMode = CollisionDetectionMode2D.Continuous;
                    st.DowngradedCollision = false;
                }
            }
        }

        private void ProcessDeadRagdollFreezeSlice(float now)
        {
            if (Global.main.SlowMotion || _trackedPersons.Count == 0 || _pressure < 0.08f) return;
            if (UserPreferenceManager.Current != null && UserPreferenceManager.Current.AmbientTemperatureTransfer) return;

            int pCount = _trackedPersons.Count;
            if (_personCursor >= pCount) _personCursor = 0;

            int slice = _pressure > 0.35f ? Mathf.Clamp(pCount / 2, 16, 40) : Mathf.Min(pCount, 16);
            float linLimit = Mathf.Lerp(0.05f, 0.30f, _pressure);
            float angLimit = Mathf.Lerp(6.0f, 24.0f, _pressure);
            int checksNeeded = _pressure > 0.35f ? 3 : 5;
            float minCalmSeconds = _pressure > 0.35f ? 0.30f : 0.50f;
            float fixedNow = Time.fixedTime;
            float simNow = Time.time;
            int curTick = PhysicsFixedTick;

            for (int n = 0; n < slice; n++)
            {
                if (_personCursor >= _trackedPersons.Count) _personCursor = 0;
                PersonBehaviour person = _trackedPersons[_personCursor++];
                if (person == null) continue;

                int pid = person.GetInstanceID();
                if (_frozenPersons.ContainsKey(pid)) continue;
                if (person.IsAlive()) continue;

                float blockedUntil;
                if (_personRefreezeBlockedUntil.TryGetValue(pid, out blockedUntil) && fixedNow < blockedUntil)
                {
                    _personCalmTicks[pid] = 0;
                    _personLastCalmTick.Remove(pid);
                    _personCalmSinceTime.Remove(pid);
                    continue;
                }

                LimbBehaviour[] limbs = person.Limbs;
                if (limbs == null || limbs.Length == 0) continue;

                _personRbIds.Clear();
                for (int i = 0; i < limbs.Length; i++)
                {
                    if (limbs[i] != null && limbs[i].PhysicalBehaviour != null && limbs[i].PhysicalBehaviour.rigidbody != null)
                        _personRbIds.Add(limbs[i].PhysicalBehaviour.rigidbody.GetInstanceID());
                }

                bool anyDynamic = false;
                bool anySupported = person.IsTouchingFloor;
                bool canFreezeAll = true;
                Vector2 centerSum = Vector2.zero;
                int validCount = 0;

                for (int i = 0; i < limbs.Length; i++)
                {
                    LimbBehaviour l = limbs[i];
                    if (l == null || l.PhysicalBehaviour == null) continue;
                    PhysicalBehaviour pb = l.PhysicalBehaviour;
                    Rigidbody2D rb = pb.rigidbody;
                    if (rb == null || !rb.simulated) continue;
                    if (rb.bodyType == RigidbodyType2D.Static) continue;

                    if (pb.beingHeldByGripper || pb.OnFire || pb.IsInLava || pb.IsUnderWater || pb.charge > 2.5f ||
                        pb.IsWeightless || rb.gravityScale <= 0.05f || _selectedIds.Contains(pb.GetInstanceID()) ||
                        pb.IsBeingStabbed || (pb.penetrations != null && pb.penetrations.Count > 0) ||
                        (pb.SlashConnections != null && pb.SlashConnections.Count > 0) ||
                        (pb.SimulateTemperature && (pb.Temperature < 0f || pb.Temperature > 40f)))
                    {
                        canFreezeAll = false;
                        break;
                    }

                    // Check incoming joints from vehicles/contraptions/ropes
                    float attachTime;
                    if (_externalAttachedRbs.TryGetValue(rb.GetInstanceID(), out attachTime) && (now - attachTime) < 5.0f)
                    {
                        canFreezeAll = false;
                        break;
                    }

                    // Check outgoing joints from limbs to external contraptions/vehicles
                    _tmpJoints.Clear();
                    pb.GetComponents<Joint2D>(_tmpJoints);
                    for (int j = 0; j < _tmpJoints.Count; j++)
                    {
                        Joint2D jt = _tmpJoints[j];
                        if (jt != null && jt.enabled && jt.connectedBody != null && !_personRbIds.Contains(jt.connectedBody.GetInstanceID()))
                        {
                            canFreezeAll = false;
                            break;
                        }
                    }
                    if (!canFreezeAll) break;

                    if (pb.IsTouchingSomething || l.IsOnFloor)
                        anySupported = true;

                    if (rb.bodyType == RigidbodyType2D.Dynamic)
                    {
                        anyDynamic = true;
                        Vector2 v = rb.velocity;
                        if (v.x * v.x + v.y * v.y > linLimit || Mathf.Abs(rb.angularVelocity) > angLimit)
                        {
                            canFreezeAll = false;
                            break;
                        }
                    }

                    centerSum += (Vector2)pb.transform.position;
                    validCount++;
                }

                if (!anyDynamic || !canFreezeAll || !anySupported || validCount == 0)
                {
                    _personCalmTicks[pid] = 0;
                    _personLastCalmTick.Remove(pid);
                    _personCalmSinceTime.Remove(pid);
                    continue;
                }

                int lastTick;
                if (_personLastCalmTick.TryGetValue(pid, out lastTick) && lastTick == curTick)
                    continue; // Count at most once per PhysicsFixedTick, independent of render FPS
                _personLastCalmTick[pid] = curTick;

                float calmSince;
                if (!_personCalmSinceTime.TryGetValue(pid, out calmSince))
                {
                    calmSince = fixedNow;
                    _personCalmSinceTime[pid] = calmSince;
                }

                int ticks = 0;
                _personCalmTicks.TryGetValue(pid, out ticks);
                ticks++;
                if (ticks < checksNeeded || (fixedNow - calmSince) < minCalmSeconds)
                {
                    _personCalmTicks[pid] = ticks;
                    continue;
                }

                // Deep-freeze physics (Kinematic) + limb/skin/circulation/person scripts
                for (int i = 0; i < limbs.Length; i++)
                {
                    LimbBehaviour l = limbs[i];
                    if (l == null || l.PhysicalBehaviour == null) continue;
                    PhysicalBehaviour pb = l.PhysicalBehaviour;
                    Rigidbody2D rb = pb.rigidbody;
                    if (rb == null || rb.bodyType != RigidbodyType2D.Dynamic || !rb.simulated) continue;

                    int bid = pb.GetInstanceID();
                    BodyState st;
                    if (!_states.TryGetValue(bid, out st))
                    {
                        st = CreateBodyState(pb, rb);
                        _states[bid] = st;
                    }

                    rb.velocity = Vector2.zero;
                    rb.angularVelocity = 0f;
                    rb.bodyType = RigidbodyType2D.Kinematic;
                    st.KinematicFrozenByMod = true;
                    _frozenPhysIds.Add(bid);

                    if (st.WakeHook == null)
                    {
                        st.WakeHook = pb.gameObject.AddComponent<BallastWakeHook>();
                        st.WakeHook.hideFlags = HideFlags.DontSave;
                        st.WakeHook.OwnerPerson = person;
                        st.WakeHook.OwnerRb = rb;
                    }

                    if (st.Circulation != null && !st.SuspendedCirculation)
                    {
                        st.Circulation.enabled = false;
                        st.SuspendedCirculation = true;
                    }

                    if (st.Limb != null && st.Limb.enabled && !st.SuspendedLimb)
                    {
                        st.Limb.enabled = false;
                        st.SuspendedLimb = true;
                    }

                    if (st.SkinHandler != null && st.SkinHandler.enabled && !st.SuspendedSkin)
                    {
                        st.SkinHandler.enabled = false;
                        st.SuspendedSkin = true;
                    }

                    if (!st.DeadFxRecached)
                    {
                        st.DeadFxRecached = true;
                        RefreshDynamicFx(st);
                    }

                    if (!st.SuspendedBleeders && st.Bleeders != null)
                    {
                        bool anyDisabled = false;
                        for (int b = 0; b < st.Bleeders.Length; b++)
                        {
                            BleedingParticleBehaviour bl = st.Bleeders[b];
                            if (bl == null) continue;
                            bool notBleeding = st.Circulation == null ||
                                st.Circulation.BloodFlow <= 0.02f ||
                                (st.Circulation.BleedingRate <= 0.05f && st.Circulation.InternalBleedingIntensity <= 0.05f) ||
                                st.Circulation.ScaledLiquidAmount <= 0.05f ||
                                (bl.PushingTo != null && !bl.PushingTo.IsDisconnected);
                            if (notBleeding)
                            {
                                ParticleSystem ps = bl.BloodParticleSystem;
                                if (ps != null && ps.isPlaying && ps.particleCount == 0)
                                    ps.Stop(false, ParticleSystemStopBehavior.StopEmitting);
                                if (bl.enabled && (ps == null || !ps.isPlaying))
                                {
                                    bl.enabled = false;
                                    anyDisabled = true;
                                }
                            }
                        }
                        if (anyDisabled) st.SuspendedBleeders = true;
                    }

                    if (!st.SuspendedFancyBlood && st.FancyBloods != null)
                    {
                        float deadAge = st.DeadSinceTime > 0f ? (now - st.DeadSinceTime) : 0f;
                        bool anyDisabled = false;
                        for (int f = 0; f < st.FancyBloods.Length; f++)
                        {
                            FancyBloodSplatController fb = st.FancyBloods[f];
                            if (fb == null || !fb.enabled) continue;
                            bool safeBurst = !fb.Continuous && !fb.DestroyWhenNoParticles;
                            bool safeContinuous = fb.Continuous && fb.SpawningChance <= 0.0001f && deadAge > 2.5f;
                            if (safeBurst || safeContinuous)
                            {
                                fb.enabled = false;
                                anyDisabled = true;
                            }
                        }
                        if (anyDisabled) st.SuspendedFancyBlood = true;
                    }

                    if (st.GForce != null && st.GForce.enabled && !st.SuspendedGForce)
                    {
                        st.GForce.enabled = false;
                        st.SuspendedGForce = true;
                    }

                    if (st.GoreStrings != null && !st.SuspendedGoreStrings)
                    {
                        bool anyDisabled = false;
                        for (int g = 0; g < st.GoreStrings.Length; g++)
                        {
                            GoreStringBehaviour gs = st.GoreStrings[g];
                            if (gs != null && gs.enabled && gs.Joint == null)
                            {
                                gs.enabled = false;
                                anyDisabled = true;
                            }
                        }
                        if (anyDisabled) st.SuspendedGoreStrings = true;
                    }

                    if (st.Grip != null && st.Grip.enabled && !st.Grip.isHolding && !st.SuspendedGrip)
                    {
                        st.Grip.enabled = false;
                        st.SuspendedGrip = true;
                    }

                    // Keep SimulateTemperature true on frozen corpses (pb.enabled=false already stops self-simulation)
                    // so external hot/cold contact conduction via Utils.AverageTemperature can still change Temperature and wake them.

                    if (pb.enabled && !st.SuspendedPhys &&
                        !pb.OnFire && !pb.IsInLava && !pb.IsUnderWater && pb.charge < 0.05f &&
                        pb.Wetness <= 0.01f && pb.BurnIntensity <= 0.01f &&
                        !pb.beingHeldByGripper && !pb.IsBeingStabbed &&
                        (pb.MainAudioSource == null || !pb.MainAudioSource.isPlaying) &&
                        (pb.slidingAudioSource == null || !pb.slidingAudioSource.isPlaying))
                    {
                        pb.enabled = false;
                        st.SuspendedPhys = true;
                    }
                }

                bool suspendedPerson = false;
                if (person.enabled)
                {
                    person.enabled = false;
                    suspendedPerson = true;
                }

                _frozenPersons[pid] = new FrozenPersonInfo
                {
                    Person = person,
                    NextSupportCheckTime = now + 0.55f,
                    LastRotTime = simNow,
                    ApproxCenter = centerSum / validCount,
                    SuspendedPerson = suspendedPerson
                };
                _personCalmTicks[pid] = 0;
                _personLastCalmTick.Remove(pid);
                _personCalmSinceTime.Remove(pid);
            }
        }

        private BodyState CreateBodyState(PhysicalBehaviour phys, Rigidbody2D rb)
        {
            DebrisComponent debris = phys.GetComponent<DebrisComponent>();
            if (debris != null)
            {
                int did = debris.GetInstanceID();
                if (_trackedDebrisIds.Add(did))
                    _trackedDebris.Add(debris);
            }

            LimbBehaviour limb = phys.GetComponent<LimbBehaviour>();
            if (limb != null && limb.Person != null)
            {
                int pid = limb.Person.GetInstanceID();
                if (_trackedPersonIds.Add(pid))
                    _trackedPersons.Add(limb.Person);
            }

            SkinMaterialHandler skin = limb != null ? phys.GetComponent<SkinMaterialHandler>() : null;
            GForceMeasureBehaviour gforce = limb != null ? phys.GetComponent<GForceMeasureBehaviour>() : null;
            GripBehaviour grip = limb != null ? phys.GetComponent<GripBehaviour>() : null;
            GoreStringBehaviour[] goreStrings = null;
            if (limb != null)
            {
                _tmpGoreStrings.Clear();
                phys.GetComponents<GoreStringBehaviour>(_tmpGoreStrings);
                if (_tmpGoreStrings.Count > 0) goreStrings = _tmpGoreStrings.ToArray();
            }

            BodyState st = new BodyState
            {
                Phys = phys,
                Rb = rb,
                Limb = limb,
                Circulation = limb != null ? limb.CirculationBehaviour : null,
                SkinHandler = skin,
                GForce = gforce,
                GoreStrings = goreStrings,
                Grip = grip,
                IsDebris = debris != null,
                OriginalCollisionMode = rb.collisionDetectionMode,
                HasOriginalCollisionMode = true,
                OriginalSimTemp = phys.SimulateTemperature
            };

            CacheSubComponents(st);
            if (st.DismemBleeders != null)
                StopIdleDismemBleeders(st);
            return st;
        }

        private void CacheSubComponents(BodyState st)
        {
            if (st.ComponentsCached || st.Phys == null) return;
            st.ComponentsCached = true;
            RefreshDynamicFx(st);
        }

        private void RefreshDynamicFx(BodyState st)
        {
            if (st == null || st.Phys == null) return;

            _tmpParticles.Clear();
            st.Phys.GetComponentsInChildren<ParticleSystem>(true, _tmpParticles);
            st.Particles = _tmpParticles.Count > 0 ? _tmpParticles.ToArray() : null;

            if (st.Limb == null)
            {
                st.Bleeders = null;
                st.DismemBleeders = null;
                st.OriginalBleedRates = null;
                st.FancyBloods = null;
                return;
            }

            _tmpBleeders.Clear();
            _tmpDismemBleeders.Clear();
            st.Phys.GetComponentsInChildren<BleedingParticleBehaviour>(true, _tmpBleeders);
            if (_tmpBleeders.Count > 0)
            {
                st.Bleeders = _tmpBleeders.ToArray();
                st.OriginalBleedRates = new float[st.Bleeders.Length];
                for (int i = 0; i < st.Bleeders.Length; i++)
                {
                    BleedingParticleBehaviour bl = st.Bleeders[i];
                    st.OriginalBleedRates[i] = bl != null ? bl.RateMultiplier : 1f;
                    if (bl != null && bl.PushingTo != null)
                        _tmpDismemBleeders.Add(bl);
                }
                st.DismemBleeders = _tmpDismemBleeders.Count > 0 ? _tmpDismemBleeders.ToArray() : null;
                st.CurrentBleedScale = 1f;
            }
            else
            {
                st.Bleeders = null;
                st.DismemBleeders = null;
                st.OriginalBleedRates = null;
            }

            _tmpFancyBloods.Clear();
            st.Phys.GetComponentsInChildren<FancyBloodSplatController>(true, _tmpFancyBloods);
            st.FancyBloods = _tmpFancyBloods.Count > 0 ? _tmpFancyBloods.ToArray() : null;
        }

        private void SetParticlesCulled(BodyState st, bool cull)
        {
            st.OffscreenParticlesCulled = cull;
            if (st.Particles == null) return;

            for (int i = 0; i < st.Particles.Length; i++)
            {
                ParticleSystem ps = st.Particles[i];
                if (ps == null) continue;
                if (IsDismemParticleSystem(st, ps) && st.DismemBleedersStopped) continue;
                if (cull)
                {
                    if (ps.isPlaying && ps.main.loop) ps.Pause(false);
                }
                else
                {
                    if (ps.isPaused) ps.Play(false);
                }
            }
        }

        private void EnsureOffscreenParticlesPaused(BodyState st)
        {
            if (st.Particles == null) return;
            for (int i = 0; i < st.Particles.Length; i++)
            {
                ParticleSystem ps = st.Particles[i];
                if (ps == null) continue;
                if (IsDismemParticleSystem(st, ps) && st.DismemBleedersStopped) continue;
                if (ps.isPlaying && ps.main.loop)
                    ps.Pause(false);
            }
        }

        private void ApplyBleedScale(BodyState st, float scale)
        {
            if (Mathf.Abs(st.CurrentBleedScale - scale) < 0.04f) return;
            st.CurrentBleedScale = scale;

            if (st.Bleeders == null || st.OriginalBleedRates == null) return;
            for (int i = 0; i < st.Bleeders.Length; i++)
            {
                if (st.Bleeders[i] != null)
                    st.Bleeders[i].RateMultiplier = st.OriginalBleedRates[i] * scale;
            }
        }

        private void MaintainDebrisBudget()
        {
            for (int i = _trackedDebris.Count - 1; i >= 0; i--)
            {
                if (_trackedDebris[i] == null)
                    _trackedDebris.RemoveAt(i);
            }

            int maxDebris = Mathf.RoundToInt(Mathf.Lerp(260f, 65f, _pressure));
            if (_trackedDebris.Count <= maxDebris) return;

            int toRemove = _trackedDebris.Count - maxDebris;
            int removed = 0;

            for (int i = 0; i < _trackedDebris.Count && removed < toRemove; )
            {
                DebrisComponent d = _trackedDebris[i];
                if (d == null)
                {
                    _trackedDebris.RemoveAt(i);
                    continue;
                }

                if (_hasCamBounds && IsPointOffscreen(d.transform.position) && !IsDebrisSelected(d))
                {
                    Destroy(d.gameObject);
                    _trackedDebris.RemoveAt(i);
                    removed++;
                    _statCleanedDebris++;
                }
                else i++;
            }

            if (removed < toRemove && _pressure > 0.65f)
            {
                for (int i = 0; i < _trackedDebris.Count && removed < toRemove; )
                {
                    DebrisComponent d = _trackedDebris[i];
                    if (d == null)
                    {
                        _trackedDebris.RemoveAt(i);
                        continue;
                    }

                    if (!IsDebrisSelected(d))
                    {
                        Destroy(d.gameObject);
                        _trackedDebris.RemoveAt(i);
                        removed++;
                        _statCleanedDebris++;
                    }
                    else i++;
                }
            }
        }

        private bool IsPointOffscreen(Vector3 pos)
        {
            return pos.x < _camMinX || pos.x > _camMaxX || pos.y < _camMinY || pos.y > _camMaxY;
        }

        private bool IsDebrisSelected(DebrisComponent d)
        {
            PhysicalBehaviour pb = d.GetComponent<PhysicalBehaviour>();
            if (pb == null) return false;
            return pb.beingHeldByGripper || _selectedIds.Contains(pb.GetInstanceID());
        }

        private void PruneDeadStates(float now)
        {
            _pruneKeys.Clear();
            foreach (var kv in _states)
            {
                if (kv.Value == null || kv.Value.Phys == null)
                    _pruneKeys.Add(kv.Key);
            }
            for (int i = 0; i < _pruneKeys.Count; i++)
            {
                _states.Remove(_pruneKeys[i]);
                _frozenPhysIds.Remove(_pruneKeys[i]);
            }

            _pruneKeys.Clear();
            foreach (var kv in _frozenPersons)
            {
                if (kv.Value == null || kv.Value.Person == null)
                    _pruneKeys.Add(kv.Key);
            }
            for (int i = 0; i < _pruneKeys.Count; i++)
                _frozenPersons.Remove(_pruneKeys[i]);

            _pruneKeys.Clear();
            foreach (var kv in _externalAttachedRbs)
            {
                if (now - kv.Value > 10.0f)
                    _pruneKeys.Add(kv.Key);
            }
            for (int i = 0; i < _pruneKeys.Count; i++)
                _externalAttachedRbs.Remove(_pruneKeys[i]);

            float fixedNow = Time.fixedTime;
            _pruneKeys.Clear();
            foreach (var kv in _personRefreezeBlockedUntil)
            {
                if (fixedNow >= kv.Value)
                    _pruneKeys.Add(kv.Key);
            }
            for (int i = 0; i < _pruneKeys.Count; i++)
                _personRefreezeBlockedUntil.Remove(_pruneKeys[i]);

            _pruneKeys.Clear();
            int curTick = PhysicsFixedTick;
            foreach (var kv in _personCollisionWakeTick)
            {
                if (kv.Value != curTick)
                    _pruneKeys.Add(kv.Key);
            }
            for (int i = 0; i < _pruneKeys.Count; i++)
            {
                _personCollisionWakeTick.Remove(_pruneKeys[i]);
                _personCollisionWakeOtherId.Remove(_pruneKeys[i]);
            }

            for (int i = _trackedPersons.Count - 1; i >= 0; i--)
            {
                if (_trackedPersons[i] == null)
                    _trackedPersons.RemoveAt(i);
            }
            if (_trackedPersonIds.Count > _trackedPersons.Count + 64)
            {
                _trackedPersonIds.Clear();
                _personCalmTicks.Clear();
                _personLastCalmTick.Clear();
                _personCalmSinceTime.Clear();
                for (int i = 0; i < _trackedPersons.Count; i++)
                {
                    if (_trackedPersons[i] != null)
                        _trackedPersonIds.Add(_trackedPersons[i].GetInstanceID());
                }
            }

            if (_trackedDebrisIds.Count > _trackedDebris.Count + 128)
            {
                _trackedDebrisIds.Clear();
                for (int i = 0; i < _trackedDebris.Count; i++)
                {
                    if (_trackedDebris[i] != null)
                        _trackedDebrisIds.Add(_trackedDebris[i].GetInstanceID());
                }
            }
        }

        private void HandleItemSpawned(object sender, UserSpawnEventArgs args)
        {
            if (args == null || args.Instance == null) return;

            PersonBehaviour p = args.Instance.GetComponent<PersonBehaviour>();
            if (p != null)
            {
                int pid = p.GetInstanceID();
                if (_trackedPersonIds.Add(pid))
                    _trackedPersons.Add(p);
            }

            _tmpDebris.Clear();
            args.Instance.GetComponentsInChildren<DebrisComponent>(true, _tmpDebris);
            for (int i = 0; i < _tmpDebris.Count; i++)
            {
                DebrisComponent d = _tmpDebris[i];
                if (d == null) continue;
                int id = d.GetInstanceID();
                if (_trackedDebrisIds.Add(id))
                    _trackedDebris.Add(d);
            }
        }

        private void HandleItemRemoved(object sender, UserSpawnEventArgs args)
        {
            if (_frozenPersons.Count == 0 || args == null || args.Instance == null) return;

            Transform tr = args.Instance.transform;
            Vector2 pos = tr.position;
            float halfW = 1.8f;
            float halfH = 1.0f;

            SpriteRenderer sr = args.Instance.GetComponent<SpriteRenderer>();
            if (sr != null)
            {
                Bounds b = sr.bounds;
                pos = b.center;
                halfW = Mathf.Max(halfW, b.extents.x + 1.2f);
                halfH = Mathf.Max(halfH, b.extents.y + 0.8f);
            }
            else
            {
                // Compound / root-less-sprite objects (e.g. mod platforms or PersonBehaviour root):
                // encapsulate child SpriteRenderers so offset child platforms still wake corpses resting on them.
                _tmpRemovedRenderers.Clear();
                args.Instance.GetComponentsInChildren<SpriteRenderer>(false, _tmpRemovedRenderers);
                bool hasBounds = false;
                Bounds combined = new Bounds();
                int limit = Mathf.Min(_tmpRemovedRenderers.Count, 64);
                for (int i = 0; i < limit; i++)
                {
                    SpriteRenderer csr = _tmpRemovedRenderers[i];
                    if (csr == null) continue;
                    if (!hasBounds)
                    {
                        combined = csr.bounds;
                        hasBounds = true;
                    }
                    else
                    {
                        combined.Encapsulate(csr.bounds);
                    }
                }
                _tmpRemovedRenderers.Clear();
                if (hasBounds)
                {
                    pos = combined.center;
                    halfW = Mathf.Max(halfW, combined.extents.x + 1.2f);
                    halfH = Mathf.Max(halfH, combined.extents.y + 0.8f);
                }
            }

            _wakeBatch.Clear();
            foreach (var kv in _frozenPersons)
            {
                FrozenPersonInfo info = kv.Value;
                if (info == null || info.Person == null) continue;
                Vector2 c = info.ApproxCenter;
                // Wake corpses near or stacked above the removed object
                if (Mathf.Abs(c.x - pos.x) <= halfW &&
                    c.y >= pos.y - halfH &&
                    c.y <= pos.y + halfH + 4.0f)
                {
                    _wakeBatch.Add(info.Person);
                }
            }

            for (int i = 0; i < _wakeBatch.Count; i++)
                WakeFrozenPerson(_wakeBatch[i]);
        }

        private void HandleItemSelected(object sender, PhysicalBehaviour phys)
        {
            WakePersonOrBody(phys);
        }

        private void HandleItemActivated(object sender, PhysicalBehaviour phys)
        {
            WakePersonOrBody(phys);
        }

        private void HandleGunShot(object sender, FirearmBehaviour firearm)
        {
        }

        private void HandlePersonDeath(object sender, PersonBehaviour person)
        {
            if (person == null || person.Limbs == null) return;
            _deadPersonCount++;
            float now = Time.unscaledTime;
            for (int i = 0; i < person.Limbs.Length; i++)
            {
                LimbBehaviour limb = person.Limbs[i];
                if (limb == null || limb.PhysicalBehaviour == null) continue;
                BodyState st;
                if (_states.TryGetValue(limb.PhysicalBehaviour.GetInstanceID(), out st))
                {
                    if (st.DeadSinceTime <= 0f) st.DeadSinceTime = now;
                }
            }
        }

        private void WakeImmediate(PhysicalBehaviour phys)
        {
            if (phys == null) return;
            BodyState st;
            if (_states.TryGetValue(phys.GetInstanceID(), out st))
            {
                if (st.KinematicFrozenByMod || st.SuspendedLimb || st.SuspendedSkin || st.SuspendedBleeders || st.SuspendedFancyBlood)
                    UnfreezeLimbBody(st);
                if (st.DowngradedCollision && st.HasOriginalCollisionMode && st.Rb != null)
                {
                    st.Rb.collisionDetectionMode = st.OriginalCollisionMode;
                    st.DowngradedCollision = false;
                }
                if (st.OffscreenParticlesCulled)
                    SetParticlesCulled(st, false);
                if (st.SuspendedSimTemp)
                {
                    phys.SimulateTemperature = st.OriginalSimTemp;
                    st.SuspendedSimTemp = false;
                }
                if (st.SuspendedCirculation && st.Circulation != null)
                {
                    st.Circulation.enabled = true;
                    st.SuspendedCirculation = false;
                }
            }
            if (phys.rigidbody != null && phys.rigidbody.bodyType == RigidbodyType2D.Dynamic)
                phys.rigidbody.WakeUp();
        }

        private void EnsureHudStyles()
        {
            if (_hudInitialized) return;
            _hudInitialized = true;

            _bgTex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            _bgTex.SetPixel(0, 0, new Color(0.06f, 0.07f, 0.09f, 0.86f));
            _bgTex.Apply();

            _boxStyle = new GUIStyle(GUI.skin.box);
            _boxStyle.normal.background = _bgTex;
            _boxStyle.padding = new RectOffset(10, 10, 8, 8);

            _headerStyle = new GUIStyle(GUI.skin.label);
            _headerStyle.fontSize = 13;
            _headerStyle.fontStyle = FontStyle.Bold;
            _headerStyle.richText = true;
            _headerStyle.normal.textColor = new Color(0.92f, 0.96f, 1f, 1f);

            _textStyle = new GUIStyle(GUI.skin.label);
            _textStyle.fontSize = 11;
            _textStyle.normal.textColor = new Color(0.78f, 0.84f, 0.88f, 1f);

            _dimStyle = new GUIStyle(GUI.skin.label);
            _dimStyle.fontSize = 10;
            _dimStyle.normal.textColor = new Color(0.55f, 0.62f, 0.68f, 1f);
        }

        private void RefreshHudStrings()
        {
            string tierName = !_enabled ? "PAUSED" :
                (_pressure < 0.15f ? "IDLE" :
                (_pressure < 0.45f ? "ACTIVE" :
                (_pressure < 0.75f ? "HEAVY" : "OVERLOAD")));

            string hudKey = InputSystem.Has(BallastMod.HudToggleKey) ? InputSystem.GetDisplayText(BallastMod.HudToggleKey) : "F8";
            string toggleKey = InputSystem.Has(BallastMod.ActiveToggleKey) ? InputSystem.GetDisplayText(BallastMod.ActiveToggleKey) : "F9";

            string statusColor = _enabled ? (_pressure > 0.6f ? "#F2A65A" : "#6EE7B7") : "#F87171";
            string modeTag = RuntimeHooksActive ? "BepInEx" : "Mods";

            _hudLineHeader = string.Format("BALLAST 2.6 ({0}) <color={1}>[{2}]</color> MT: {3}", modeTag, statusColor, tierName, _mtPhysicsActive ? "ON" : "OFF");
            _hudLineFps = string.Format("FPS: {0:0} ({1:0.0} ms)   Pressure: {2:0}%", _hudDisplayFps, _hudDisplayMs, _pressure * 100f);
            _hudLineBodies = string.Format("Bodies: {0}  (Active: {1}  Frozen: {2})", _statTotalBodies, _statAwakeBodies, _statFrozenBodies);
            _hudLineSolver = string.Format("Solver: {0}/{1} (pos {2})   CCD->Disc: {3}", _currentVelIter, _origVelIterations, _currentPosIter, _statDowngradedCcd);
            _hudLineFreeze = string.Format("DeepFreeze: {0}   Culled FX: {1}", _statDeepSlept, _statCulledFx);
            _hudLineLimbs = string.Format("Limbs: {0}   Debris: {1} (cleaned {2})", _statLimbs, _statActiveDebris, _statCleanedDebris);
            _hudLineKeys = string.Format("[{0}] Hide HUD    [{1}] A/B Pause/Resume", hudKey, toggleKey);
        }

        private void OnGUI()
        {
            if (!_showHud || (Global.main != null && !Global.main.UiEnabled)) return;
            EnsureHudStyles();
            if (string.IsNullOrEmpty(_hudLineHeader)) RefreshHudStrings();

            Rect box = new Rect(14f, 14f, 340f, 174f);
            GUI.Box(box, GUIContent.none, _boxStyle);

            float x = box.x + 10f;
            float y = box.y + 8f;
            float w = box.width - 20f;

            GUI.Label(new Rect(x, y, w, 19f), _hudLineHeader, _headerStyle);
            y += 22f;
            GUI.Label(new Rect(x, y, w, 18f), _hudLineFps, _textStyle);
            y += 19f;
            GUI.Label(new Rect(x, y, w, 18f), _hudLineBodies, _textStyle);
            y += 19f;
            GUI.Label(new Rect(x, y, w, 18f), _hudLineSolver, _textStyle);
            y += 19f;
            GUI.Label(new Rect(x, y, w, 18f), _hudLineFreeze, _textStyle);
            y += 19f;
            GUI.Label(new Rect(x, y, w, 18f), _hudLineLimbs, _textStyle);
            y += 23f;
            GUI.Label(new Rect(x, y, w, 17f), _hudLineKeys, _dimStyle);
        }
    }
}
