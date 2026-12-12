namespace GhostLink
{
    /// <summary>
    /// 本端姿态来源。Unity 侧实现负责从游戏对象读取位置/朝向/速度；
    /// 仿真或单元测试可实现为任意轨迹生成器。
    /// </summary>
    public interface ILocalPlayerSource
    {
        bool TryGetPose(out Vec3 pos, out Quat rot, out Vec3 vel, out PlayerFlags flags);
    }

    /// <summary>
    /// 场景来源（可选实现）。实现后，状态包会携带 (sceneId, visit)，
    /// 接收方可据此区分"同场景/跨场景/重进同一场景"，并在切换时清空插值缓冲。
    /// 单场景游戏无需实现此接口。
    /// </summary>
    public interface ISceneProvider
    {
        bool TryGetScene(out SceneTag scene);
    }

    /// <summary>
    /// 远端玩家呈现出口。每帧按对端逐一回调，实现方只负责放置/更新表现对象，
    /// 不做任何网络逻辑，因此替换渲染方案（占位体、预制体、骨骼同步）不影响核心层。
    /// </summary>
    public interface IGhostSink
    {
        void OnPeerJoined(RemotePeer peer);

        void OnPeerLeft(RemotePeer peer);

        void OnPeerPose(RemotePeer peer, PeerPose pose);
    }
}
