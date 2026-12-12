using System;
using System.Net;

namespace GhostLink
{
    public struct Snapshot
    {
        public double RecvMs;
        public Vec3 Pos;
        public Quat Rot;
        public Vec3 Vel;
        public PlayerFlags Flags;
        public byte[] Ext;
        public SceneTag Scene;
        public bool HasScene;
    }

    public struct PeerPose
    {
        public bool HasData;
        public bool Stale;
        public bool Extrapolated;
        public Vec3 Pos;
        public Quat Rot;
        public Vec3 Vel;
        public PlayerFlags Flags;
        public double SourceAgeMs;
        public SceneTag Scene;
        public bool HasScene;
        public byte[] Ext;
    }

    /// <summary>
    /// 定长快照环形缓冲，按接收时间排序，提供延迟插值采样。
    /// 不做跨机对时：只用本机接收时刻打戳，因此不要求两端时钟同步。
    /// 场景切换时由会话层清空本缓冲，避免插值跨越两个场景产生"穿越地表"的拖影。
    /// </summary>
    public sealed class SnapshotBuffer
    {
        private readonly Snapshot[] _items;
        private int _count;

        public SnapshotBuffer(int capacity)
        {
            if (capacity < 4)
            {
                capacity = 4;
            }
            _items = new Snapshot[capacity];
        }

        public int Count
        {
            get { return _count; }
        }

        public void Clear()
        {
            _count = 0;
        }

        public void Push(in Snapshot s)
        {
            if (_count == _items.Length)
            {
                Array.Copy(_items, 1, _items, 0, _count - 1);
                _count--;
            }
            _items[_count++] = s;
        }

        public PeerPose Sample(double nowMs, double delayMs, double maxExtrapolateMs, double staleMs)
        {
            PeerPose r = default(PeerPose);
            if (_count == 0)
            {
                r.Rot = Quat.Identity;
                return r;
            }

            Snapshot newest = _items[_count - 1];
            r.HasData = true;
            r.SourceAgeMs = nowMs - newest.RecvMs;
            r.Stale = r.SourceAgeMs > staleMs;
            r.Scene = newest.Scene;
            r.HasScene = newest.HasScene;
            r.Ext = newest.Ext;

            double renderTime = nowMs - delayMs;

            // 早于最早快照：冻结在最早
            if (renderTime <= _items[0].RecvMs)
            {
                r.Pos = _items[0].Pos;
                r.Rot = _items[0].Rot;
                r.Vel = _items[0].Vel;
                r.Flags = _items[0].Flags;
                return r;
            }

            // 晚于最新快照：有限外推
            if (renderTime >= newest.RecvMs)
            {
                double dt = renderTime - newest.RecvMs;
                if (dt > maxExtrapolateMs)
                {
                    dt = maxExtrapolateMs;
                }
                r.Pos = newest.Pos + newest.Vel * (float)(dt / 1000.0);
                r.Rot = newest.Rot;
                r.Vel = newest.Vel;
                r.Flags = newest.Flags;
                r.Extrapolated = true;
                return r;
            }

            for (int i = _count - 2; i >= 0; i--)
            {
                Snapshot a = _items[i];
                Snapshot b = _items[i + 1];
                if (renderTime >= a.RecvMs && renderTime <= b.RecvMs)
                {
                    double span = b.RecvMs - a.RecvMs;
                    float t = span <= 1e-6 ? 1f : (float)((renderTime - a.RecvMs) / span);
                    r.Pos = Vec3.Lerp(a.Pos, b.Pos, t);
                    r.Rot = Quat.Slerp(a.Rot, b.Rot, t);
                    r.Vel = Vec3.Lerp(a.Vel, b.Vel, t);
                    r.Flags = t < 0.5f ? a.Flags : b.Flags;
                    return r;
                }
            }

            r.Pos = newest.Pos;
            r.Rot = newest.Rot;
            r.Vel = newest.Vel;
            r.Flags = newest.Flags;
            return r;
        }
    }

    /// <summary>
    /// 远端玩家（对端）。由 NetworkSession 维护，外部只读。
    /// 丢失统计口径：以 stateSeq 的间隔推算"应有"包数，与本端实收包数对比；
    /// 反向的上行丢失率由对端在 Pong 中回传（ReportedLoss）。
    /// </summary>
    public sealed class RemotePeer
    {
        public uint Id;
        public string Name;
        public IPEndPoint Endpoint;
        public ushort Features;
        public ushort ProtocolVersion;

        public double FirstSeenMs;
        public double LastRecvMs;
        public float RttMs;

        public int PacketsReceived;
        public int StatePackets;
        public long BytesReceived;

        /// <summary>对端回传的、我方上行状态包的丢失率（0–1）。</summary>
        public float ReportedLoss;

        /// <summary>本端观测到的、对端下行状态包的丢失率（0–1）。</summary>
        public float MeasuredLoss;

        public SceneTag Scene;
        public bool HasScene;

        internal ushort LastStateSeq;
        internal bool HasStateSeq;
        internal int StatesExpected;
        internal int StatesReceived;
        internal readonly SnapshotBuffer Buffer;

        public RemotePeer(int capacity)
        {
            Buffer = new SnapshotBuffer(capacity);
            Name = "peer";
        }

        public PeerPose SamplePose(double nowMs, NetConfig cfg)
        {
            return Buffer.Sample(nowMs, cfg.interpDelayMs, cfg.maxExtrapolateMs, cfg.staleMs);
        }

        public double AgeMs(double nowMs)
        {
            return nowMs - LastRecvMs;
        }

        /// <summary>当前缓存的快照数量（诊断用：场景切换后应回落为 1）。</summary>
        public int BufferedSnapshots
        {
            get { return Buffer.Count; }
        }

        internal void ResetLossWindow()
        {
            StatesExpected = 0;
            StatesReceived = 0;
        }

        internal void RecomputeMeasuredLoss()
        {
            MeasuredLoss = StatesExpected > 0
                ? (float)Math.Max(0.0, 1.0 - (double)StatesReceived / StatesExpected)
                : 0f;
        }

        public override string ToString()
        {
            return Name + "#" + Id.ToString("x8") + " @" + (Endpoint == null ? "?" : Endpoint.ToString());
        }
    }
}
