using System;
using GhostLink;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace GhostLink.Client
{
    /// <summary>
    /// 本地玩家绑定器：
    /// 优先通过 CairnBridge 直接绑定孤山独影原生的 PawnManager（支持行走/攀爬/坠落/休整全模式与 15 骨骼姿态），
    /// 并通过 CairnSceneManager 实现跨流式子区域的 World 级场景共享。
    /// 若用户手动指定 ByName 或在非 Cairn 环境中，自动回退到通用名称/CharacterController/Player 标签绑定。
    /// </summary>
    public sealed class LocalPlayerBinder : ILocalPlayerSource, ISceneProvider, IDisposable
    {
        private readonly ClientConfig _client;

        private Transform _target;
        private bool _usingCairnNative;
        private string _nativeDescription = "";
        private Vector3 _lastPos;
        private float _lastTime = -1f;
        private Vector3 _velocity;

        private ushort _sceneHash;
        private ushort _visit;
        private bool _sceneInitialized;
        private string _lastCanonicalScene = "";
        private int _lastSceneHandle = int.MinValue;
        private bool _sceneWasLoaded;
        private string _sceneDisplayName = "等待进入游戏";

        public LocalPlayerBinder(ClientConfig client)
        {
            _client = client;
        }

        public void Dispose()
        {
        }

        public string SceneDisplayName
        {
            get { return _sceneDisplayName; }
        }

        public string CanonicalSceneKey
        {
            get { return _lastCanonicalScene; }
        }

        /// <summary>
        /// 场景标签：
        /// - 在 Cairn 下使用 CairnBridge 的规范场景键（同一大世界所有流式子区域共享同一 SceneId）；
        /// - 仅在真正切换大世界/独立场景时自增 visit，跨子区域边界不清空快照、不闪烁。
        /// </summary>
        public bool TryGetScene(out SceneTag scene)
        {
            string canonicalKey;
            string displayName;
            bool isLoading;
            if (CairnBridge.TryGetSceneIdentity(out canonicalKey, out displayName, out isLoading))
            {
                _sceneDisplayName = displayName;
                if (!_sceneInitialized || !string.Equals(canonicalKey, _lastCanonicalScene, StringComparison.Ordinal))
                {
                    _visit++;
                    _sceneHash = StableHash.Fnv1a16(canonicalKey);
                    _lastCanonicalScene = canonicalKey;
                    _sceneInitialized = true;
                }
                scene = new SceneTag(_sceneHash, _visit);
                return true;
            }

            if (CairnBridge.IsInMainMenu())
            {
                _sceneDisplayName = "主菜单";
                scene = default(SceneTag);
                return false;
            }

            Scene active = SceneManager.GetActiveScene();
            bool loaded = active.IsValid() && active.isLoaded;
            int handle = active.handle;

            if (loaded)
            {
                _sceneDisplayName = "场景: " + active.name;
            }
            else
            {
                _sceneDisplayName = "加载中";
            }

            if (!_sceneInitialized || handle != _lastSceneHandle || (loaded && !_sceneWasLoaded))
            {
                _visit++;
                _sceneHash = StableHash.Fnv1a16(active.name);
                _lastSceneHandle = handle;
                _lastCanonicalScene = "unity:" + active.name;
                _sceneInitialized = true;
            }
            _sceneWasLoaded = loaded;

            scene = new SceneTag(_sceneHash, _visit);
            return loaded;
        }

        public bool HasTarget
        {
            get
            {
                if (_usingCairnNative)
                {
                    return _target != null && _target.gameObject.activeInHierarchy && !CairnBridge.IsInMainMenu();
                }
                return _target != null && _target.gameObject.activeInHierarchy;
            }
        }

        public Transform Target
        {
            get { return _target; }
        }

        public string TargetDescription
        {
            get
            {
                if (!HasTarget) return "未绑定";
                if (_usingCairnNative && !string.IsNullOrEmpty(_nativeDescription))
                {
                    return _nativeDescription;
                }
                return Describe(_target);
            }
        }

        public bool TryAutoBind(out string reason)
        {
            reason = string.Empty;

            if (CairnBridge.IsInMainMenu())
            {
                _target = null;
                _usingCairnNative = false;
                reason = "当前在主菜单，进入存档后自动绑定角色";
                return false;
            }

            // 1) 用户手动指定名称/路径模式
            if (_client != null && string.Equals(_client.bindMode, "ByName", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrEmpty(_client.localPlayerNameHint))
            {
                Transform[] all = FindAll<Transform>();
                Transform match = null;
                int count = 0;
                foreach (Transform candidate in all)
                {
                    if (candidate == null || !candidate.gameObject.activeInHierarchy || candidate.root.name.StartsWith("GhostLink")) continue;
                    if (candidate.name.Equals(_client.localPlayerNameHint, StringComparison.OrdinalIgnoreCase)
                        || Describe(candidate).Equals(_client.localPlayerNameHint, StringComparison.OrdinalIgnoreCase))
                    { match = candidate; count++; }
                }
                if (count == 1)
                {
                    Bind(match, false);
                    reason = Describe(match);
                    return true;
                }
                reason = count > 1 ? "名称匹配多个对象，请填写完整路径" : "未找到指定玩家对象：" + _client.localPlayerNameHint;
                return false;
            }

            // 2) Cairn 原生 PawnManager 绑定（同时覆盖行走/攀爬/悬垂/坠落，并提取 15 骨骼）
            CairnBridge.SampleResult sample;
            if (CairnBridge.TrySampleLocalPlayer(out sample) && sample.RootTransform != null)
            {
                Bind(sample.RootTransform, true);
                _nativeDescription = sample.Description;
                reason = sample.Description + "（原生角色绑定）";
                return true;
            }

            // 3) 通用回退：CharacterController
            CharacterController[] controllers = FindAll<CharacterController>();
            if (controllers.Length == 1 && controllers[0] != null)
            {
                Bind(controllers[0].transform, false);
                reason = Describe(controllers[0].transform) + "（场景内唯一角色控制器）";
                return true;
            }

            if (controllers.Length > 1)
            {
                Camera cam = Camera.main;
                Vector3 origin = cam != null ? cam.transform.position : Vector3.zero;
                Transform best = null;
                float bestDist = float.MaxValue;
                for (int i = 0; i < controllers.Length; i++)
                {
                    if (controllers[i] == null) continue;
                    float d = Vector3.Distance(origin, controllers[i].transform.position);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        best = controllers[i].transform;
                    }
                }
                if (best != null && bestDist < 60f)
                {
                    Bind(best, false);
                    reason = Describe(best) + "（" + controllers.Length + " 个候选中距相机最近，" + bestDist.ToString("0.0") + "m）";
                    return true;
                }
                reason = "存在 " + controllers.Length + " 个角色控制器，但都不在相机 60m 内；按 F9 手动指定最近的一个";
                return false;
            }

            // 4) 兜底：标签为 Player 的对象
            try
            {
                GameObject tagged = GameObject.FindGameObjectWithTag("Player");
                if (tagged != null)
                {
                    Bind(tagged.transform, false);
                    reason = Describe(tagged.transform) + "（标签 Player）";
                    return true;
                }
            }
            catch (Exception)
            {
            }

            reason = "等待进入游戏存档（未检测到本地角色）";
            return false;
        }

        /// <summary>F9：优先重新触发 Cairn 原生绑定，否则绑定距相机最近的角色控制器。</summary>
        public bool BindNearestToCamera(out string reason)
        {
            reason = string.Empty;

            CairnBridge.SampleResult sample;
            if (CairnBridge.TrySampleLocalPlayer(out sample) && sample.RootTransform != null)
            {
                Bind(sample.RootTransform, true);
                _nativeDescription = sample.Description;
                reason = sample.Description + "（原生角色绑定）";
                return true;
            }

            CharacterController[] controllers = FindAll<CharacterController>();
            if (controllers.Length == 0)
            {
                reason = "场景内未找到本地角色或 CharacterController";
                return false;
            }

            Camera cam = Camera.main;
            Vector3 origin = cam != null ? cam.transform.position : Vector3.zero;
            Transform best = null;
            float bestDist = float.MaxValue;
            for (int i = 0; i < controllers.Length; i++)
            {
                if (controllers[i] == null) continue;
                float d = Vector3.Distance(origin, controllers[i].transform.position);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = controllers[i].transform;
                }
            }

            if (best == null)
            {
                reason = "候选对象均已销毁";
                return false;
            }

            Bind(best, false);
            reason = Describe(best) + "（" + bestDist.ToString("0.0") + "m，" + controllers.Length + " 个候选）";
            return true;
        }

        public void SetNameHint(string name)
        {
            _client.bindMode = string.IsNullOrWhiteSpace(name) ? "Auto" : "ByName";
            _client.localPlayerNameHint = name == null ? "" : name.Trim();
            _target = null;
            _usingCairnNative = false;
            _nativeDescription = "";
            _lastTime = -1f;
            _velocity = Vector3.zero;
        }

        public string[] DescribeCandidates()
        {
            var result = new System.Collections.Generic.List<string>();
            foreach (var t in FindAll<Transform>())
            {
                if (t == null || t.root.name.StartsWith("GhostLink")) continue;
                string lower = t.name.ToLowerInvariant();
                if (lower.Contains("player") || lower.Contains("aava") || lower.Contains("marco") ||
                    lower.Contains("pawn") || t.GetComponent<CharacterController>() != null)
                {
                    result.Add(Describe(t));
                }
                if (result.Count >= 40) break;
            }
            return result.ToArray();
        }

        private void Bind(Transform t, bool cairnNative)
        {
            _target = t;
            _usingCairnNative = cairnNative;
            _lastTime = -1f;
            _velocity = Vector3.zero;
        }

        /// <summary>ILocalPlayerSource 兼容接口。</summary>
        public bool TryGetPose(out Vec3 pos, out Quat rot, out Vec3 vel, out PlayerFlags flags)
        {
            byte[] ignored;
            return TryGetPoseWithExt(out pos, out rot, out vel, out flags, out ignored);
        }

        /// <summary>完整采样：位置、朝向、速度、状态位 + 15 关节骨骼 TLV 扩展块。</summary>
        public bool TryGetPoseWithExt(out Vec3 pos, out Quat rot, out Vec3 vel, out PlayerFlags flags, out byte[] ext)
        {
            pos = Vec3.Zero;
            rot = Quat.Identity;
            vel = Vec3.Zero;
            flags = PlayerFlags.None;
            ext = null;

            if (_usingCairnNative)
            {
                CairnBridge.SampleResult sample;
                if (!CairnBridge.TrySampleLocalPlayer(out sample))
                {
                    _target = null;
                    _usingCairnNative = false;
                    _lastTime = -1f;
                    _velocity = Vector3.zero;
                    return false;
                }

                _target = sample.RootTransform;
                _nativeDescription = sample.Description;

                Vector3 p = sample.Position;
                Quaternion q = sample.Rotation;
                Vector3 v = sample.HasVelocity ? sample.Velocity : ComputeFallbackVelocity(p);

                pos = new Vec3(p.x, p.y, p.z);
                rot = new Quat(q.x, q.y, q.z, q.w);
                vel = new Vec3(v.x, v.y, v.z);
                flags = sample.Flags;
                if (sample.Skeleton != null)
                {
                    ext = Tlv.BuildSkeleton(sample.Skeleton);
                }
                return true;
            }

            if (!HasTarget)
            {
                _lastTime = -1f;
                _velocity = Vector3.zero;
                return false;
            }

            Vector3 tp = _target.position;
            Quaternion tq = _target.rotation;
            Vector3 tv = ComputeFallbackVelocity(tp);

            pos = new Vec3(tp.x, tp.y, tp.z);
            rot = new Quat(tq.x, tq.y, tq.z, tq.w);
            vel = new Vec3(tv.x, tv.y, tv.z);
            return true;
        }

        public bool TryTeleportTo(Vec3 targetPos, Quat targetRot, out string message)
        {
            Vector3 p = new Vector3(targetPos.X, targetPos.Y, targetPos.Z);
            Quaternion q = new Quaternion(targetRot.X, targetRot.Y, targetRot.Z, targetRot.W);
            return CairnBridge.TryTeleportTo(p, q, out message);
        }

        private Vector3 ComputeFallbackVelocity(Vector3 p)
        {
            float now = Time.unscaledTime;
            if (_lastTime >= 0f)
            {
                float dt = now - _lastTime;
                if (dt > 1e-4f && dt < 0.5f)
                {
                    Vector3 instant = (p - _lastPos) / dt;
                    _velocity = Vector3.Lerp(_velocity, instant, 0.35f);
                }
                else if (dt >= 0.5f)
                {
                    _velocity = Vector3.zero;
                }
            }
            _lastPos = p;
            _lastTime = now;
            return _velocity;
        }

        private static T[] FindAll<T>() where T : UnityEngine.Object
        {
#if GHOSTLINK_IL2CPP
            var raw = UnityEngine.Object.FindObjectsOfType<T>();
            if (raw == null) return new T[0];
            T[] arr = new T[raw.Count];
            for (int i = 0; i < raw.Count; i++) arr[i] = raw[i];
            return arr;
#elif UNITY_2023_1_OR_NEWER
            return UnityEngine.Object.FindObjectsByType<T>(FindObjectsSortMode.None);
#else
            return UnityEngine.Object.FindObjectsOfType<T>();
#endif
        }

        private static string Describe(Transform t)
        {
            if (t == null) return "<null>";
            string path = t.name;
            Transform p = t.parent;
            int guard = 0;
            while (p != null && guard < 64)
            {
                path = p.name + "/" + path;
                p = p.parent;
                guard++;
            }
            return path;
        }
    }
}
