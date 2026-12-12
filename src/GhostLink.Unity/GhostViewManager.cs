using System;
using System.Collections.Generic;
using GhostLink;
using UnityEngine;

#if GHOSTLINK_IL2CPP
using Il2CppInterop.Runtime.Attributes;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
#endif

namespace GhostLink.Client
{
    /// <summary>
    /// 远端玩家呈现层 v0.5.0：
    /// 1) 真实游戏角色模型渲染：进入存档后直接从本地主角（Aava/Marco）纯视觉克隆 SkinnedMeshRenderer、
    ///    附着装备 MeshRenderer 与纯 Transform 骨骼层级（零脚本、零碰撞体、零物理干扰），
    ///    每帧由 15 关键关节点实时驱动真实人物模型的行走、攀爬、抓点、绳降与坠落动作；
    /// 2) 兜底关节模型：若尚未进入存档或克隆不可用，自动使用 15 关节立体攀岩骨架/胶囊；
    /// 3) 实时队友状态 HUD：右上角常驻精简状态条 + 头顶 3D 名牌，随时观测每位队友的实时动作、状态与距离。
    /// </summary>
    public sealed class GhostViewManager : MonoBehaviour, IGhostSink
    {
        private sealed class Ghost
        {
            public uint Id;
            public string Name;
            public GameObject Root;

            // 真实游戏角色模型（优先）
            public GameObject RealModelRoot;
            public Transform[] RealBones15;
            public Quaternion HipsToBaseRot = Quaternion.identity;
            public bool HasRealModel;
            public float NextModelBuildAttempt;

            // 兜底：胶囊 + 简化关节骨架
            public GameObject FallbackCapsule;
            public GameObject RigRoot;
            public Transform Head, Torso, Backpack, Pelvis;
            public Transform LeftUpperArm, LeftForearm, LeftHand;
            public Transform RightUpperArm, RightForearm, RightHand;
            public Transform LeftThigh, LeftShin, LeftFoot;
            public Transform RightThigh, RightShin, RightFoot;
            public Material PrimaryMat, AccentMat, GearMat;

            public readonly Vector3[] SmoothJoints = new Vector3[SkeletonPose.JointCount];
            public bool HasSkeleton;
            public bool SkeletonInitialized;
            public bool HasPose;
            public bool Stale;
            public bool SceneMismatch;
            public PlayerFlags Flags;
            public Vector3 HeadWorldPos;
            public Vector3 RootWorldPos;
            public float RttMs;
        }

        private static readonly Color[] Palette = new Color[]
        {
            new Color(0.28f, 0.78f, 1.00f),
            new Color(1.00f, 0.56f, 0.28f),
            new Color(0.45f, 0.92f, 0.52f),
            new Color(1.00f, 0.44f, 0.70f),
            new Color(0.95f, 0.84f, 0.30f),
            new Color(0.68f, 0.56f, 1.00f),
            new Color(0.36f, 0.95f, 0.88f),
            new Color(1.00f, 0.48f, 0.48f)
        };

        // 骨骼链驱动顺序（先父后子，确保每段 Aim 精准）
        private static readonly int[,] BoneChains = new int[,]
        {
            { 1, 2 },   // Chest -> Head
            { 3, 4 },   // LeftUpperArm -> LeftLowerArm
            { 4, 5 },   // LeftLowerArm -> LeftHand
            { 6, 7 },   // RightUpperArm -> RightLowerArm
            { 7, 8 },   // RightLowerArm -> RightHand
            { 9, 10 },  // LeftUpperLeg -> LeftLowerLeg
            { 10, 11 }, // LeftLowerLeg -> LeftFoot
            { 12, 13 }, // RightUpperLeg -> RightLowerLeg
            { 13, 14 }  // RightLowerLeg -> RightFoot
        };

        private readonly Dictionary<uint, Ghost> _ghosts = new Dictionary<uint, Ghost>();
        private ClientConfig _client;
        private Action<string> _info;
        private Action<string> _warn;
        private Transform _root;
        private bool _visible = true;
        private GUIStyle _style;
        private GUIStyle _shadowStyle;
        private int _generation = -1;
        private SceneTag _localScene;
        private bool _hasLocalScene;

#if GHOSTLINK_IL2CPP
        [HideFromIl2Cpp]
#endif
        public void Setup(ClientConfig client, Action<string> info = null, Action<string> warn = null)
        {
            _client = client;
            _info = info ?? delegate (string s) { };
            _warn = warn ?? delegate (string s) { };
            if (_root == null)
            {
                GameObject root = new GameObject("GhostLink_Ghosts");
                root.transform.SetParent(transform, false);
                _root = root.transform;
            }
        }

#if GHOSTLINK_IL2CPP
        [HideFromIl2Cpp]
#endif
        public void SetLocalScene(SceneTag scene)
        {
            _localScene = scene;
            _hasLocalScene = true;
        }

#if GHOSTLINK_IL2CPP
        [HideFromIl2Cpp]
#endif
        public void ClearLocalScene()
        {
            _hasLocalScene = false;
        }

#if GHOSTLINK_IL2CPP
        [HideFromIl2Cpp]
#endif
        public bool IsPeerVisibleInScene(uint peerId)
        {
            Ghost g;
            if (!_ghosts.TryGetValue(peerId, out g)) return false;
            return g.HasPose && !g.SceneMismatch;
        }

        // ------------------------------------------------------------- IGhostSink

#if GHOSTLINK_IL2CPP
        [HideFromIl2Cpp]
#endif
        public void OnPeerJoined(RemotePeer peer)
        {
            if (peer == null || _ghosts.ContainsKey(peer.Id)) return;
            if (_root == null) Setup(_client, _info, _warn);

            float height = _client != null ? Mathf.Max(0.5f, _client.ghostHeight) : 1.8f;
            float radius = _client != null ? Mathf.Max(0.05f, _client.ghostRadius) : 0.22f;

            Ghost g = new Ghost();
            g.Id = peer.Id;
            g.Name = peer.Name;

            GameObject rootGo = new GameObject("Ghost_" + peer.Name + "_" + peer.Id.ToString("x4"));
            rootGo.transform.SetParent(_root, false);
            g.Root = rootGo;
            rootGo.SetActive(false);

            Color primary = Palette[_ghosts.Count % Palette.Length];
            Color accent = Color.Lerp(primary, Color.white, 0.45f);
            Color gear = Color.Lerp(primary, new Color(0.16f, 0.18f, 0.22f), 0.65f);

            g.PrimaryMat = CreateUnlitMaterial(primary);
            g.AccentMat = CreateUnlitMaterial(accent);
            g.GearMat = CreateUnlitMaterial(gear);

            // 1) 回退胶囊
            GameObject fallback = CreatePart(PrimitiveType.Capsule, "FallbackBody", rootGo.transform, g.PrimaryMat);
            fallback.transform.localScale = new Vector3(radius * 2f, height * 0.5f, radius * 2f);
            fallback.transform.localPosition = new Vector3(0f, height * 0.5f, 0f);
            g.FallbackCapsule = fallback;

            // 2) 回退 15 关节攀岩骨架（在真实游戏模型尚未构建前自动顶上）
            GameObject rig = new GameObject("ClimberRig");
            rig.transform.SetParent(rootGo.transform, false);
            rig.SetActive(false);
            g.RigRoot = rig;

            g.Head = CreatePart(PrimitiveType.Sphere, "Head", rig.transform, g.AccentMat).transform;
            g.Head.localScale = new Vector3(0.21f, 0.24f, 0.22f);
            g.Torso = CreatePart(PrimitiveType.Capsule, "Torso", rig.transform, g.PrimaryMat).transform;
            g.Pelvis = CreatePart(PrimitiveType.Sphere, "Pelvis", rig.transform, g.GearMat).transform;
            g.Pelvis.localScale = new Vector3(0.27f, 0.19f, 0.20f);
            g.Backpack = CreatePart(PrimitiveType.Cube, "Backpack", rig.transform, g.GearMat).transform;
            g.Backpack.localScale = new Vector3(0.26f, 0.36f, 0.16f);

            g.LeftUpperArm = CreatePart(PrimitiveType.Capsule, "LUpperArm", rig.transform, g.PrimaryMat).transform;
            g.LeftForearm = CreatePart(PrimitiveType.Capsule, "LForearm", rig.transform, g.AccentMat).transform;
            g.LeftHand = CreatePart(PrimitiveType.Sphere, "LHand", rig.transform, g.AccentMat).transform;
            g.LeftHand.localScale = Vector3.one * 0.105f;

            g.RightUpperArm = CreatePart(PrimitiveType.Capsule, "RUpperArm", rig.transform, g.PrimaryMat).transform;
            g.RightForearm = CreatePart(PrimitiveType.Capsule, "RForearm", rig.transform, g.AccentMat).transform;
            g.RightHand = CreatePart(PrimitiveType.Sphere, "RHand", rig.transform, g.AccentMat).transform;
            g.RightHand.localScale = Vector3.one * 0.105f;

            g.LeftThigh = CreatePart(PrimitiveType.Capsule, "LThigh", rig.transform, g.GearMat).transform;
            g.LeftShin = CreatePart(PrimitiveType.Capsule, "LShin", rig.transform, g.PrimaryMat).transform;
            g.LeftFoot = CreatePart(PrimitiveType.Sphere, "LFoot", rig.transform, g.GearMat).transform;
            g.LeftFoot.localScale = new Vector3(0.11f, 0.08f, 0.18f);

            g.RightThigh = CreatePart(PrimitiveType.Capsule, "RThigh", rig.transform, g.GearMat).transform;
            g.RightShin = CreatePart(PrimitiveType.Capsule, "RShin", rig.transform, g.PrimaryMat).transform;
            g.RightFoot = CreatePart(PrimitiveType.Sphere, "RFoot", rig.transform, g.GearMat).transform;
            g.RightFoot.localScale = new Vector3(0.11f, 0.08f, 0.18f);

            _ghosts[peer.Id] = g;
            TryBuildRealGameModel(g);
        }

#if GHOSTLINK_IL2CPP
        [HideFromIl2Cpp]
#endif
        public void OnPeerLeft(RemotePeer peer)
        {
            if (peer == null) return;
            Ghost g;
            if (!_ghosts.TryGetValue(peer.Id, out g)) return;
            DestroyGhost(g);
            _ghosts.Remove(peer.Id);
        }

#if GHOSTLINK_IL2CPP
        [HideFromIl2Cpp]
#endif
        public void OnPeerPose(RemotePeer peer, PeerPose pose)
        {
            if (peer == null) return;
            Ghost g;
            if (!_ghosts.TryGetValue(peer.Id, out g) || g.Root == null) return;

            g.Name = peer.Name;
            g.RttMs = peer.RttMs;
            g.HasPose = pose.HasData && !pose.Stale;
            if (!g.HasPose)
            {
                g.Root.SetActive(false);
                g.SkeletonInitialized = false;
                return;
            }
            g.Stale = pose.Stale;
            g.Flags = pose.Flags;

            bool ignoreFilter = _client != null && _client.ignoreSceneFilter;
            bool sameScene = ignoreFilter || (_hasLocalScene && (!pose.HasScene || pose.Scene.SameScene(_localScene)));
            g.SceneMismatch = !sameScene;

            bool shouldShow = _visible && sameScene;
            if (g.Root.activeSelf != shouldShow)
            {
                g.Root.SetActive(shouldShow);
            }
            if (!sameScene)
            {
                g.SkeletonInitialized = false;
                return;
            }

            // 如果之前在主菜单还没克隆出真实角色模型，进入存档后自动升级为真实游戏角色模型
            if (!g.HasRealModel && Time.unscaledTime >= g.NextModelBuildAttempt)
            {
                g.NextModelBuildAttempt = Time.unscaledTime + 1.5f;
                TryBuildRealGameModel(g);
            }

            Vector3 rootPos = new Vector3(pose.Pos.X, pose.Pos.Y, pose.Pos.Z);
            Quaternion rootRot = new Quaternion(pose.Rot.X, pose.Rot.Y, pose.Rot.Z, pose.Rot.W);
            g.RootWorldPos = rootPos;

            g.Root.transform.position = rootPos;
            g.Root.transform.rotation = Quaternion.identity;

            SkeletonPose skel;
            if (pose.Ext != null && Tlv.TryReadSkeleton(pose.Ext, out skel))
            {
                g.HasSkeleton = true;
                UpdateSmoothJoints(g, skel);

                if (g.HasRealModel && g.RealModelRoot != null)
                {
                    if (g.FallbackCapsule.activeSelf) g.FallbackCapsule.SetActive(false);
                    if (g.RigRoot.activeSelf) g.RigRoot.SetActive(false);
                    if (!g.RealModelRoot.activeSelf) g.RealModelRoot.SetActive(true);
                    UpdateRealGameModel(g, rootPos, rootRot);
                }
                else
                {
                    if (g.FallbackCapsule.activeSelf) g.FallbackCapsule.SetActive(false);
                    if (!g.RigRoot.activeSelf) g.RigRoot.SetActive(true);
                    UpdateClimberRig(g, rootPos, rootRot);
                }
            }
            else
            {
                g.HasSkeleton = false;
                g.SkeletonInitialized = false;
                if (g.RealModelRoot != null && g.RealModelRoot.activeSelf) g.RealModelRoot.SetActive(false);
                if (g.RigRoot.activeSelf) g.RigRoot.SetActive(false);
                if (!g.FallbackCapsule.activeSelf) g.FallbackCapsule.SetActive(true);
                g.FallbackCapsule.transform.localRotation = rootRot;
                float height = _client != null ? Mathf.Max(0.5f, _client.ghostHeight) : 1.8f;
                g.HeadWorldPos = rootPos + Vector3.up * height;
            }
        }

        // ------------------------------------------------------------- 真实游戏模型纯视觉克隆

#if GHOSTLINK_IL2CPP
        [HideFromIl2Cpp]
#endif
        private void TryBuildRealGameModel(Ghost g)
        {
#if GHOSTLINK_IL2CPP
            try
            {
                GameObject mc;
                Transform[] src15;
                if (!CairnBridge.TryGetLocalModelSource(out mc, out src15) || mc == null || src15 == null || src15[0] == null)
                {
                    return;
                }

                var srcSmrs = mc.GetComponentsInChildren<SkinnedMeshRenderer>(false);
                if (srcSmrs == null || srcSmrs.Count == 0)
                {
                    return;
                }

                // 找到骨骼层级根（Hips 的父节点，避免把整个玩法控制器层级搬进来）
                Transform skelSrcRoot = src15[0].parent != null ? src15[0].parent : src15[0];
                // 如果有更高一层的纯骨架容器且不是 MC 根节点，再上提一层
                if (skelSrcRoot.parent != null && skelSrcRoot.parent != mc.transform)
                {
                    string pn = skelSrcRoot.parent.name.ToLowerInvariant();
                    if (pn.Contains("rig") || pn.Contains("armature") || pn.Contains("skel") || pn.Contains("root") || pn.Contains("aava") || pn.Contains("model"))
                    {
                        skelSrcRoot = skelSrcRoot.parent;
                    }
                }

                GameObject modelRoot = new GameObject("RealGameModel");
                modelRoot.transform.SetParent(g.Root.transform, false);
                modelRoot.SetActive(false);

                // 1) 递归克隆纯 Transform 骨骼树（零脚本、零碰撞、零物理）
                var boneMap = new Dictionary<IntPtr, Transform>(256);
                CloneTransformTree(skelSrcRoot, modelRoot.transform, boneMap);

                // 确保所有被 SkinnedMeshRenderer 引用的外部骨骼也被映射
                int meshCount = 0;
                for (int i = 0; i < srcSmrs.Count; i++)
                {
                    SkinnedMeshRenderer src = srcSmrs[i];
                    if (src == null || !src.enabled || !src.gameObject.activeInHierarchy || src.sharedMesh == null) continue;
                    string lower = src.name.ToLowerInvariant();
                    if (lower.Contains("shadow") || lower.Contains("proxy") || lower.Contains("debug") ||
                        lower.Contains("rope") || lower.Contains("taping") || lower.Contains("vfx") || lower.Contains("collider"))
                    {
                        continue;
                    }

                    var srcBones = src.bones;
                    if (srcBones == null || srcBones.Length == 0) continue;

                    GameObject meshGo = new GameObject("Mesh_" + src.name);
                    meshGo.layer = src.gameObject.layer;
                    meshGo.transform.SetParent(modelRoot.transform, false);
                    meshGo.transform.localPosition = Vector3.zero;
                    meshGo.transform.localRotation = Quaternion.identity;
                    meshGo.transform.localScale = Vector3.one;

                    SkinnedMeshRenderer dst = meshGo.AddComponent<SkinnedMeshRenderer>();
                    dst.sharedMesh = src.sharedMesh;
                    dst.sharedMaterials = src.sharedMaterials;
                    dst.renderingLayerMask = src.renderingLayerMask;
                    dst.updateWhenOffscreen = true;
                    dst.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
                    dst.receiveShadows = true;

                    var dstBones = new Il2CppReferenceArray<Transform>(srcBones.Length);
                    for (int b = 0; b < srcBones.Length; b++)
                    {
                        Transform sb = srcBones[b];
                        if (sb != null && boneMap.TryGetValue(sb.Pointer, out Transform mapped))
                        {
                            dstBones[b] = mapped;
                        }
                        else if (sb != null)
                        {
                            // 若某骨骼不在 skelSrcRoot 子树中，补一个静态挂点防止空引用
                            GameObject extra = new GameObject(sb.name);
                            extra.transform.SetParent(modelRoot.transform, false);
                            extra.transform.localPosition = skelSrcRoot.InverseTransformPoint(sb.position);
                            extra.transform.localRotation = Quaternion.Inverse(skelSrcRoot.rotation) * sb.rotation;
                            extra.transform.localScale = sb.localScale;
                            boneMap[sb.Pointer] = extra.transform;
                            dstBones[b] = extra.transform;
                        }
                    }
                    dst.bones = dstBones;

                    Transform srcRootBone = src.rootBone;
                    if (srcRootBone != null && boneMap.TryGetValue(srcRootBone.Pointer, out Transform mappedRoot))
                    {
                        dst.rootBone = mappedRoot;
                    }
                    else if (boneMap.TryGetValue(src15[0].Pointer, out Transform mappedHips))
                    {
                        dst.rootBone = mappedHips;
                    }
                    meshCount++;
                }

                // 2) 同步克隆挂在骨骼上的静态装备（登山包、岩钉袋、冰镐等 MeshRenderer）
                var srcMrs = mc.GetComponentsInChildren<MeshRenderer>(false);
                int propCount = 0;
                if (srcMrs != null)
                {
                    for (int i = 0; i < srcMrs.Count; i++)
                    {
                        MeshRenderer mr = srcMrs[i];
                        if (mr == null || !mr.enabled || !mr.gameObject.activeInHierarchy) continue;
                        string lower = mr.name.ToLowerInvariant();
                        if (lower.Contains("shadow") || lower.Contains("proxy") || lower.Contains("debug") ||
                            lower.Contains("collider") || lower.Contains("trigger") || lower.Contains("ui") ||
                            lower.Contains("cursor") || lower.Contains("arrow") || lower.Contains("highlight"))
                        {
                            continue;
                        }
                        MeshFilter mf = mr.GetComponent<MeshFilter>();
                        if (mf == null || mf.sharedMesh == null) continue;

                        Transform srcParent = mr.transform.parent;
                        if (srcParent == null || !boneMap.TryGetValue(srcParent.Pointer, out Transform clonedParent)) continue;

                        GameObject propGo = new GameObject("Prop_" + mr.name);
                        propGo.layer = mr.gameObject.layer;
                        propGo.transform.SetParent(clonedParent, false);
                        propGo.transform.localPosition = mr.transform.localPosition;
                        propGo.transform.localRotation = mr.transform.localRotation;
                        propGo.transform.localScale = mr.transform.localScale;

                        MeshFilter dstMf = propGo.AddComponent<MeshFilter>();
                        dstMf.sharedMesh = mf.sharedMesh;
                        MeshRenderer dstMr = propGo.AddComponent<MeshRenderer>();
                        dstMr.sharedMaterials = mr.sharedMaterials;
                        dstMr.renderingLayerMask = mr.renderingLayerMask;
                        dstMr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
                        dstMr.receiveShadows = true;
                        propCount++;
                    }
                }

                // 3) 建立 15 关键关节点映射并标定骨盆初始朝向基准
                Transform[] dst15 = new Transform[SkeletonPose.JointCount];
                int mappedJoints = 0;
                for (int i = 0; i < SkeletonPose.JointCount; i++)
                {
                    if (src15[i] != null && boneMap.TryGetValue(src15[i].Pointer, out Transform tb))
                    {
                        dst15[i] = tb;
                        mappedJoints++;
                    }
                }

                if (meshCount == 0 || dst15[0] == null || mappedJoints < 5)
                {
                    UnityEngine.Object.Destroy(modelRoot);
                    return;
                }

                // 计算 Hips 骨骼在当前标准姿态下的局部坐标系偏移（兼容任意 Maya/Blender 骨骼朝向约定）
                Transform hips = dst15[0];
                Transform chest = dst15[1];
                Transform lSh = dst15[3];
                Transform rSh = dst15[6];
                Quaternion hipsToBase = Quaternion.identity;
                if (chest != null && lSh != null && rSh != null)
                {
                    Vector3 restUp = hips.InverseTransformDirection((chest.position - hips.position).normalized);
                    Vector3 restRight = hips.InverseTransformDirection((rSh.position - lSh.position).normalized);
                    Vector3 restFwd = Vector3.Cross(restRight, restUp);
                    if (restUp.sqrMagnitude > 1e-4f && restFwd.sqrMagnitude > 1e-4f)
                    {
                        hipsToBase = Quaternion.Inverse(Quaternion.LookRotation(restFwd.normalized, restUp.normalized));
                    }
                }

                g.RealModelRoot = modelRoot;
                g.RealBones15 = dst15;
                g.HipsToBaseRot = hipsToBase;
                g.HasRealModel = true;

                if (_info != null)
                {
                    _info("已为队友 " + g.Name + " 构建真实游戏角色模型（蒙皮网格 " + meshCount + " 个，装备 " + propCount + " 个，骨骼 " + boneMap.Count + " 根，映射关节点 " + mappedJoints + "/15）");
                }
            }
            catch (Exception e)
            {
                if (_warn != null) _warn("构建真实角色模型失败，继续使用关节骨架：" + e.Message);
            }
#endif
        }

#if GHOSTLINK_IL2CPP
        [HideFromIl2Cpp]
        private static void CloneTransformTree(Transform src, Transform parent, Dictionary<IntPtr, Transform> map)
        {
            GameObject go = new GameObject(src.name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = src.localPosition;
            go.transform.localRotation = src.localRotation;
            go.transform.localScale = src.localScale;
            map[src.Pointer] = go.transform;

            int count = src.childCount;
            for (int i = 0; i < count; i++)
            {
                Transform child = src.GetChild(i);
                if (child == null) continue;
                string lower = child.name.ToLowerInvariant();
                if (lower.Contains("collider") || lower.Contains("trigger") || lower.Contains("audio") ||
                    lower.Contains("vfx") || lower.Contains("camera") || lower.Contains("sensor"))
                {
                    continue;
                }
                CloneTransformTree(child, go.transform, map);
            }
        }
#endif

#if GHOSTLINK_IL2CPP
        [HideFromIl2Cpp]
#endif
        private static void UpdateRealGameModel(Ghost g, Vector3 rootPos, Quaternion rootRot)
        {
            Transform[] bones = g.RealBones15;
            Transform hips = bones[0];
            if (hips == null) return;

            Vector3 hipsWorld = rootPos + g.SmoothJoints[0];
            Vector3 chestWorld = rootPos + g.SmoothJoints[1];
            Vector3 headWorld = rootPos + g.SmoothJoints[2];
            Vector3 lShWorld = rootPos + g.SmoothJoints[3];
            Vector3 rShWorld = rootPos + g.SmoothJoints[6];

            // 1) 定位骨盆并对齐真实躯干 3D 朝向（无论站立、贴墙攀爬、悬垂还是坠落）
            hips.position = hipsWorld;
            Vector3 up = chestWorld - hipsWorld;
            Vector3 right = rShWorld - lShWorld;
            if (up.sqrMagnitude > 1e-4f)
            {
                up.Normalize();
                Vector3 fwd = right.sqrMagnitude > 1e-4f ? Vector3.Cross(right.normalized, up) : (rootRot * Vector3.forward);
                if (fwd.sqrMagnitude > 1e-4f)
                {
                    hips.rotation = Quaternion.LookRotation(fwd.normalized, up) * g.HipsToBaseRot;
                }
            }

            // 2) 按层级顺序驱动胸->头、四肢上下段骨骼，直接对齐远端实时关节点世界坐标
            int chainCount = BoneChains.GetLength(0);
            for (int i = 0; i < chainCount; i++)
            {
                int pIdx = BoneChains[i, 0];
                int cIdx = BoneChains[i, 1];
                Transform bp = bones[pIdx];
                Transform bc = bones[cIdx];
                if (bp == null || bc == null) continue;

                Vector3 curDir = bc.position - bp.position;
                Vector3 targetDir = (rootPos + g.SmoothJoints[cIdx]) - bp.position;
                if (curDir.sqrMagnitude > 1e-5f && targetDir.sqrMagnitude > 1e-5f)
                {
                    Quaternion delta = Quaternion.FromToRotation(curDir.normalized, targetDir.normalized);
                    bp.rotation = delta * bp.rotation;
                }
            }

            g.HeadWorldPos = headWorld + Vector3.up * 0.18f;
        }

        // ------------------------------------------------------------- 兜底关节骨架

#if GHOSTLINK_IL2CPP
        [HideFromIl2Cpp]
#endif
        private static void UpdateSmoothJoints(Ghost g, SkeletonPose skel)
        {
            float dt = Mathf.Clamp(Time.unscaledDeltaTime, 0.001f, 0.1f);
            float blend = 1f - Mathf.Exp(-20f * dt);

            for (int i = 0; i < SkeletonPose.JointCount; i++)
            {
                Vec3 j = skel.Joints[i];
                Vector3 targetLocal = new Vector3(j.X, j.Y, j.Z);
                if (!g.SkeletonInitialized || (targetLocal - g.SmoothJoints[i]).sqrMagnitude > 25f)
                {
                    g.SmoothJoints[i] = targetLocal;
                }
                else
                {
                    g.SmoothJoints[i] = Vector3.Lerp(g.SmoothJoints[i], targetLocal, blend);
                }
            }
            g.SkeletonInitialized = true;
        }

#if GHOSTLINK_IL2CPP
        [HideFromIl2Cpp]
#endif
        private static void UpdateClimberRig(Ghost g, Vector3 rootPos, Quaternion rootRot)
        {
            Vector3 hips = g.SmoothJoints[0];
            Vector3 chest = g.SmoothJoints[1];
            Vector3 head = g.SmoothJoints[2];
            Vector3 lSh = g.SmoothJoints[3];
            Vector3 lEl = g.SmoothJoints[4];
            Vector3 lHa = g.SmoothJoints[5];
            Vector3 rSh = g.SmoothJoints[6];
            Vector3 rEl = g.SmoothJoints[7];
            Vector3 rHa = g.SmoothJoints[8];
            Vector3 lHi = g.SmoothJoints[9];
            Vector3 lKn = g.SmoothJoints[10];
            Vector3 lFo = g.SmoothJoints[11];
            Vector3 rHi = g.SmoothJoints[12];
            Vector3 rKn = g.SmoothJoints[13];
            Vector3 rFo = g.SmoothJoints[14];

            g.Head.localPosition = head + Vector3.up * 0.06f;
            g.Pelvis.localPosition = hips;
            PlaceSegment(g.Torso, hips, chest, 0.145f);

            Vector3 torsoUp = (chest - hips);
            if (torsoUp.sqrMagnitude < 1e-4f) torsoUp = Vector3.up;
            else torsoUp.Normalize();

            Vector3 shoulderRight = rSh - lSh;
            Vector3 backDir = shoulderRight.sqrMagnitude > 1e-4f
                ? Vector3.Cross(shoulderRight.normalized, torsoUp).normalized
                : -(rootRot * Vector3.forward);
            g.Backpack.localPosition = Vector3.Lerp(hips, chest, 0.62f) + backDir * 0.17f;
            if (backDir.sqrMagnitude > 1e-4f)
            {
                g.Backpack.localRotation = Quaternion.LookRotation(-backDir, torsoUp);
            }

            PlaceSegment(g.LeftUpperArm, lSh, lEl, 0.052f);
            PlaceSegment(g.LeftForearm, lEl, lHa, 0.044f);
            g.LeftHand.localPosition = lHa;

            PlaceSegment(g.RightUpperArm, rSh, rEl, 0.052f);
            PlaceSegment(g.RightForearm, rEl, rHa, 0.044f);
            g.RightHand.localPosition = rHa;

            PlaceSegment(g.LeftThigh, lHi, lKn, 0.068f);
            PlaceSegment(g.LeftShin, lKn, lFo, 0.054f);
            g.LeftFoot.localPosition = lFo;

            PlaceSegment(g.RightThigh, rHi, rKn, 0.068f);
            PlaceSegment(g.RightShin, rKn, rFo, 0.054f);
            g.RightFoot.localPosition = rFo;

            g.HeadWorldPos = rootPos + head + Vector3.up * 0.18f;
        }

#if GHOSTLINK_IL2CPP
        [HideFromIl2Cpp]
#endif
        private static void PlaceSegment(Transform seg, Vector3 a, Vector3 b, float radius)
        {
            Vector3 delta = b - a;
            float len = delta.magnitude;
            seg.localPosition = (a + b) * 0.5f;
            if (len > 0.005f)
            {
                seg.localRotation = Quaternion.FromToRotation(Vector3.up, delta / len);
                seg.localScale = new Vector3(radius * 2f, Mathf.Max(radius, len * 0.52f), radius * 2f);
            }
            else
            {
                seg.localScale = new Vector3(radius * 2f, radius, radius * 2f);
            }
        }

#if GHOSTLINK_IL2CPP
        [HideFromIl2Cpp]
#endif
        private static GameObject CreatePart(PrimitiveType type, string name, Transform parent, Material mat)
        {
            GameObject go = GameObject.CreatePrimitive(type);
            go.name = name;
            Collider col = go.GetComponent<Collider>();
            if (col != null)
            {
                col.enabled = false;
                UnityEngine.Object.Destroy(col);
            }
            go.transform.SetParent(parent, false);
            Renderer r = go.GetComponent<Renderer>();
            if (r != null)
            {
                if (mat != null) r.sharedMaterial = mat;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                r.receiveShadows = false;
            }
            return go;
        }

#if GHOSTLINK_IL2CPP
        [HideFromIl2Cpp]
#endif
        private static Material CreateUnlitMaterial(Color color)
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (shader == null) shader = Shader.Find("HDRP/Unlit");
            if (shader == null) shader = Shader.Find("Unlit/Color");
            if (shader == null) shader = Shader.Find("Sprites/Default");
            if (shader == null) return null;

            Material m = new Material(shader);
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", color);
            if (m.HasProperty("_UnlitColor")) m.SetColor("_UnlitColor", color);
            if (m.HasProperty("_Color")) m.SetColor("_Color", color);
            return m;
        }

        // ------------------------------------------------------------- 每帧驱动

#if GHOSTLINK_IL2CPP
        [HideFromIl2Cpp]
#endif
        public void Tick(NetworkSession session)
        {
            if (session == null) return;

            if (session.Generation != _generation)
            {
                ClearAll();
                _generation = session.Generation;
            }

            double now = session.NowMs;
            IReadOnlyList<RemotePeer> peers = session.Peers;
            for (int i = 0; i < peers.Count; i++)
            {
                RemotePeer p = peers[i];
                if (!_ghosts.ContainsKey(p.Id))
                {
                    OnPeerJoined(p);
                }
                PeerPose pose = p.SamplePose(now, session.Config);
                OnPeerPose(p, pose);
            }
        }

#if GHOSTLINK_IL2CPP
        [HideFromIl2Cpp]
#endif
        public void ToggleVisible()
        {
            _visible = !_visible;
            foreach (KeyValuePair<uint, Ghost> kv in _ghosts)
            {
                Ghost g = kv.Value;
                if (g.Root != null)
                {
                    g.Root.SetActive(_visible && g.HasPose && !g.SceneMismatch);
                }
            }
        }

#if GHOSTLINK_IL2CPP
        [HideFromIl2Cpp]
#endif
        public void ClearAll()
        {
            foreach (KeyValuePair<uint, Ghost> kv in _ghosts)
            {
                DestroyGhost(kv.Value);
            }
            _ghosts.Clear();
        }

        // ------------------------------------------------------------- 3D 名牌 + 常驻队友实时状态 HUD

        private void OnGUI()
        {
            if (_ghosts.Count == 0) return;

            try
            {
                DrawTeammateStatusHud();
                DrawWorldNameplates();
            }
            catch (Exception)
            {
            }
        }

#if GHOSTLINK_IL2CPP
        [HideFromIl2Cpp]
#endif
        private void DrawTeammateStatusHud()
        {
            int count = _ghosts.Count;
            float w = 290f;
            float h = 34f + count * 24f;
            float x = Screen.width - w - 16f;
            float y = 16f;

            GUI.Box(new Rect(x, y, w, h), "队友实时状态 (" + count + "人)");

            Camera cam = Camera.main;
            int row = 0;
            foreach (KeyValuePair<uint, Ghost> kv in _ghosts)
            {
                Ghost g = kv.Value;
                string status;
                if (!g.HasPose)
                {
                    status = "主菜单/等待进档";
                }
                else if (g.SceneMismatch)
                {
                    status = "不同场景/世界";
                }
                else
                {
                    string state = FormatStateTag(g.Flags);
                    if (string.IsNullOrEmpty(state)) state = "在线";
                    string distStr = cam != null
                        ? (" " + Vector3.Distance(cam.transform.position, g.HeadWorldPos).ToString("0") + "m")
                        : "";
                    string modelTag = g.HasRealModel ? "" : " (骨架)";
                    status = "[" + state + "]" + distStr + modelTag;
                }

                string line = "● " + g.Name + "  " + status + "  " + g.RttMs.ToString("0") + "ms";
                GUI.Label(new Rect(x + 10f, y + 28f + row * 24f, w - 20f, 22f), line);
                row++;
            }
        }

#if GHOSTLINK_IL2CPP
        [HideFromIl2Cpp]
#endif
        private void DrawWorldNameplates()
        {
            if (!_visible || _client == null || !_client.showNameplates) return;
            Camera cam = Camera.main;
            if (cam == null) return;

            if (_style == null)
            {
                _style = new GUIStyle(GUI.skin.label);
                _style.fontSize = 13;
                _style.fontStyle = FontStyle.Bold;
                _style.alignment = TextAnchor.MiddleCenter;
                _style.normal.textColor = Color.white;

                _shadowStyle = new GUIStyle(_style);
                _shadowStyle.normal.textColor = new Color(0f, 0f, 0f, 0.85f);
            }

            foreach (KeyValuePair<uint, Ghost> kv in _ghosts)
            {
                Ghost g = kv.Value;
                if (g.Root == null || !g.Root.activeInHierarchy) continue;

                Vector3 world = g.HeadWorldPos + Vector3.up * 0.25f;
                Vector3 sp = cam.WorldToScreenPoint(world);
                if (sp.z <= 0.1f) continue;

                float dist = Vector3.Distance(cam.transform.position, g.HeadWorldPos);
                string tag = FormatStateTag(g.Flags);
                string text = g.Name + (tag.Length > 0 ? " [" + tag + "]" : "") + "  " + dist.ToString("0") + "m";
                if (g.Stale) text += "  [延迟]";

                Rect rect = new Rect(sp.x - 120f, Screen.height - sp.y - 16f, 240f, 24f);
                GUI.Label(new Rect(rect.x + 1f, rect.y + 1f, rect.width, rect.height), text, _shadowStyle);
                GUI.Label(rect, text, _style);
            }
        }

#if GHOSTLINK_IL2CPP
        [HideFromIl2Cpp]
#endif
        public static string FormatStateTag(PlayerFlags flags)
        {
            if ((flags & PlayerFlags.Falling) != 0) return "坠落";
            if ((flags & PlayerFlags.Resting) != 0) return "休整";
            if ((flags & PlayerFlags.Roped) != 0) return "绳降";
            if ((flags & PlayerFlags.Climbing) != 0)
            {
                return (flags & PlayerFlags.Gripping) != 0 ? "攀爬·抓点" : "攀爬";
            }
            if ((flags & PlayerFlags.Grounded) != 0) return "行走";
            return "";
        }

#if GHOSTLINK_IL2CPP
        [HideFromIl2Cpp]
#endif
        private void DestroyGhost(Ghost g)
        {
            if (g.Root != null)
            {
                UnityEngine.Object.Destroy(g.Root);
                g.Root = null;
            }
            if (g.PrimaryMat != null) { UnityEngine.Object.Destroy(g.PrimaryMat); g.PrimaryMat = null; }
            if (g.AccentMat != null) { UnityEngine.Object.Destroy(g.AccentMat); g.AccentMat = null; }
            if (g.GearMat != null) { UnityEngine.Object.Destroy(g.GearMat); g.GearMat = null; }
        }

        private void OnDestroy()
        {
            foreach (KeyValuePair<uint, Ghost> kv in _ghosts)
            {
                DestroyGhost(kv.Value);
            }
            _ghosts.Clear();
        }
    }
}
